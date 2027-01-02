using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using BreadAndPowder.Protocol;

namespace BreadAndPowder.Sim;

/// <summary>
/// Deterministic opponent controller. It only ever calls the same public
/// commands a player can issue (build, road, shipment, recruit, rally,
/// upgrade, drop, move, focus, attack, retreat), so it pays the same costs
/// and follows the same rules.
///
/// Work is spread by cadence (strategy every few seconds) and bounded by an
/// operation budget counted in candidate/path operations — never wall-clock —
/// so decisions stay reproducible for a given seed. It manages economy,
/// logistics, expansion, recruiting, movement objectives, tactics, raids and
/// siege through the shared command layer.
/// </summary>
public sealed class AiController
{
    public Faction Owner { get; }
    public AiProfile Profile { get; }
    public AiStance Stance { get; private set; } = AiStance.Expand;
    public long StanceSinceTick { get; private set; }
    public int OpsThisTick { get; private set; }
    public long TotalOps { get; private set; }
    public int MaxOpsObserved { get; private set; }
    public int FailedCommands { get; private set; }
    public int PathCacheCount => _pathCache.Count;
    public IReadOnlyList<AiTaskScore> LastTasks => _lastTasks;
    public Hex? CurrentExpeditionTarget => _expeditionTarget;
    /// <summary>Debug-only timing of strategy phases (index 0-5).</summary>
    public double[] PhaseMaxMs { get; } = new double[6];
    public double[] PhaseTotalMs { get; } = new double[6];
    public long[] PhaseSamples { get; } = new long[6];

    private readonly SimRandom _random;
    private long _nextStrategyTick;
    private long _nextTacticsTick;
    private int _roadCursor;
    private int _raidCursor;
    private int _strategyPhase = -1;
    private Metrics _pendingMetrics;
    private readonly Dictionary<int, Hex> _requestedDrops = new();
    private readonly List<HexEdge> _raidScratch = new();
    private HexEdge? _raidEdge;
    private int _raidSquadId;
    private long _raidUntilTick;

    private Hex? _expeditionTarget;
    private long _expeditionUntilTick;
    private long _nextExpeditionOrderTick;
    private long _nextDefendOrderTick;
    private bool _expeditionOrderIssued;

    private Simulation? _pathSim;
    private HexPathfinder? _pathfinder;
    private readonly Dictionary<PathKey, PathResult?> _pathCache = new();
    private readonly Queue<PathKey> _pathInsertion = new();

    private readonly List<AiTaskScore> _lastTasks = new();
    private readonly List<AiTaskPlan> _plans = new();
    private readonly List<Shipment> _shipmentScratch = new();
    private bool _roadOrderPending;

    private readonly record struct PathKey(
        Hex From, Hex To, bool Wagon, long Revision, bool HasBanned, Hex BannedA, Hex BannedB);

    private sealed class AiTaskPlan
    {
        public AiTaskKind Kind;
        public int Score;
        public int Sequence;
        public string Description = string.Empty;
        public int BuildingId;
        public int DestinationId;
        public int ExtractorId;
        public int ShipmentId;
        public SquadType SquadType;
        public int SquadTypeValue = -1;
        public int Wagons = 1;
        public ShipmentPriority Priority = ShipmentPriority.Normal;
        public RouteEndpoint Source;
        public string BuildingKey = string.Empty;
        public Hex TargetHex;
        public bool HasTargetHex;
        public List<Hex>? Path;
    }

    private struct Metrics
    {
        public Building? Town;
        public int Timber;
        public int Iron;
        public int IronMines;
        public int OwnFarms;
        public int OwnLumber;
        public int Warehouses;
        public int Depots;
        public bool HasWorkshop;
        public int OwnHealth;
        public int EnemyHealth;
        public int OwnCount;
        public int EnemyCount;
        public int NearestEnemyToTown;
        public int LowStockCount;
        public int MissingLinks;
        public int HighBufferExtractors;
    }

    public AiController(Faction owner, AiProfile profile, ulong seed)
    {
        if (owner == Faction.Neutral)
            throw new ArgumentOutOfRangeException(nameof(owner), "AI cannot control Neutral.");
        Owner = owner;
        Profile = profile;
        _random = new SimRandom(seed);
    }

    /// <summary>Called once per simulation tick by Simulation.Step().</summary>
    public void Tick(Simulation sim)
    {
        OpsThisTick = 0;
        AiRules rules = sim.Balance.Ai;

        if (_strategyPhase >= 0)
        {
            AdvanceStrategy(sim);
            return;
        }

        if (sim.TickCount < _nextStrategyTick)
        {
            CheckTownAttackOverride(sim);
            if (sim.TickCount >= _nextTacticsTick)
            {
                _nextTacticsTick = sim.TickCount + rules.TacticsTicks;
                RunTactics(sim);
            }
            return;
        }

        _nextStrategyTick = sim.TickCount + rules.StrategyTicks;
        BeginStrategy(sim);
        AdvanceStrategy(sim);
    }

    // ------------------------------------------------------------ strategy

    private void BeginStrategy(Simulation sim)
    {
        AiRules rules = sim.Balance.Ai;
        simMaxOps = rules.MaxOpsPerTick;
        _pendingMetrics = ComputeMetrics(sim);
        UpdateStance(sim, _pendingMetrics);
        _plans.Clear();
        _strategyPhase = 0;
    }

    /// <summary>
    /// Runs one strategy phase per tick (shipments, roads, buildings,
    /// recruit/guard/rally, execute) so a strategy burst never lands in a
    /// single tick. Phases advance by tick count only, keeping decisions
    /// deterministic and seed-replayable.
    /// </summary>
    private void AdvanceStrategy(Simulation sim)
    {
        AiRules rules = sim.Balance.Ai;
        simMaxOps = rules.MaxOpsPerTick;
        AiProfileWeights weights = rules.Profile(Profile);
        Metrics metrics = _pendingMetrics;
        int measuredPhase = _strategyPhase;
        long phaseStart = Stopwatch.GetTimestamp();

        switch (_strategyPhase)
        {
            case 0:
                GenerateShipmentTasks(sim, metrics, weights);
                _strategyPhase = 1;
                break;
            case 1:
                GenerateRoadTasks(sim, metrics, weights);
                _strategyPhase = 2;
                break;
            case 2:
                GenerateBuildingTasks(sim, metrics, weights);
                GenerateExtractorTasks(sim, metrics, weights);
                GenerateIronMineTask(sim, metrics, weights);
                _strategyPhase = 3;
                break;
            case 3:
                GenerateRecruitTask(sim, metrics, weights);
                GenerateRallyTask(sim, metrics, weights);
                _strategyPhase = 4;
                break;
            default:
                for (int i = 0; i < _plans.Count; i++)
                    _plans[i].Sequence = i;
                _plans.Sort(ComparePlans);
                ExecutePlans(sim, metrics, rules);
                PublishSnapshot();
                _strategyPhase = -1;
                break;
        }

        if (measuredPhase >= 0 && measuredPhase < PhaseMaxMs.Length)
        {
            double ms = (Stopwatch.GetTimestamp() - phaseStart) * 1000.0 / Stopwatch.Frequency;
            PhaseTotalMs[measuredPhase] += ms;
            PhaseSamples[measuredPhase]++;
            if (ms > PhaseMaxMs[measuredPhase]) PhaseMaxMs[measuredPhase] = ms;
        }
    }

    private Metrics ComputeMetrics(Simulation sim)
    {
        var metrics = new Metrics
        {
            Timber = sim.GetEconomy(Owner).Timber,
            Iron = sim.GetEconomy(Owner).Iron,
            NearestEnemyToTown = int.MaxValue,
        };

        foreach (Building building in sim.Buildings)
        {
            if (building.Owner != Owner) continue;
            if (building.Def.IsSettlement && building.IsComplete &&
                (metrics.Town is null || building.Id < metrics.Town.Id))
                metrics.Town = building;
            // Count warehouses under construction too, or the AI would pour
            // timber into duplicates while the first one is still building.
            if (building.Def.Key is "warehouse" or "settlement")
                metrics.Warehouses++;
            if (building.Def.Key is "depot" or "camp")
                metrics.Depots++;
            if (building.IsComplete && building.Def.Key == "siege_workshop")
                metrics.HasWorkshop = true;
            if (building.IsComplete &&
                building.Def.Key is "warehouse" or "depot" or "camp" &&
                building.Def.FoodStock > 0 &&
                building.FoodStock * 4 < building.Def.FoodStock)
                metrics.LowStockCount++;
        }

        foreach (Squad squad in sim.Squads)
        {
            if (!squad.IsAlive) continue;
            if (squad.Owner == Owner)
            {
                metrics.OwnCount++;
                metrics.OwnHealth += squad.HealthPermille;
            }
            else if (squad.Owner != Faction.Neutral)
            {
                metrics.EnemyCount++;
                metrics.EnemyHealth += squad.HealthPermille;
                if (metrics.Town is not null)
                {
                    OpsThisTick++;
                    TotalOps++;
                    int distance = squad.Position.DistanceTo(metrics.Town.Position);
                    if (distance < metrics.NearestEnemyToTown)
                        metrics.NearestEnemyToTown = distance;
                }
            }
        }

        foreach (Extractor extractor in sim.Extractors)
        {
            if (extractor.Owner != Owner) continue;
            if (extractor.Def.BufferCapacity > 0 &&
                extractor.Buffer * 4 > extractor.Def.BufferCapacity * 3)
                metrics.HighBufferExtractors++;
            if (extractor.Def.Resource == ResourceType.Iron)
                metrics.IronMines++;
            else if (extractor.Def.Resource == ResourceType.Food)
                metrics.OwnFarms++;
            else if (extractor.Def.Resource == ResourceType.Timber)
                metrics.OwnLumber++;
            if (!HasOutgoingShipment(sim, extractor.Id))
                metrics.MissingLinks++;
        }

        if (metrics.Town is not null)
        {
            foreach (Building building in sim.Buildings)
            {
                if (building.Owner != Owner || !building.IsComplete) continue;
                if (building.Def.Key is not ("warehouse" or "depot" or "camp")) continue;
                if (!HasIncomingShipment(sim, building.Id))
                    metrics.MissingLinks++;
            }
        }

        return metrics;
    }

    private void UpdateStance(Simulation sim, Metrics metrics)
    {
        AiProfileWeights weights = sim.Balance.Ai.Profile(Profile);
        bool attacked = IsTownAttacked(sim, metrics);
        long now = sim.TickCount;

        if (!attacked && now - StanceSinceTick < sim.Balance.Ai.StanceMinTicks)
            return;

        int warehouseNeed = Math.Max(0, weights.TargetWarehouses - metrics.Warehouses);
        int depotNeed = Math.Max(0, 2 - metrics.Depots);
        int expandBase = 500 +
                         Math.Min(metrics.MissingLinks, 4) * 100 +
                         metrics.LowStockCount * 100 +
                         warehouseNeed * 250 +
                         depotNeed * 120 +
                         (metrics.HighBufferExtractors > 0 ? 100 : 0) +
                         (metrics.Timber > 250 ? 100 : 0);
        int defendBase = 0;
        int threatReach = sim.Balance.Ai.ThreatRadius + 2;
        if (metrics.NearestEnemyToTown <= threatReach)
            defendBase += 1200 + (threatReach - metrics.NearestEnemyToTown) * 200;
        if (metrics.OwnHealth < metrics.EnemyHealth)
            defendBase += 500;
        if (metrics.Town is not null && metrics.Town.Health < metrics.Town.MaxHealth)
            defendBase += 400;

        int raidBase = 0;
        if (sim.TickCount >= sim.Balance.Ai.FirstRaidTicks && metrics.EnemyCount > 0)
        {
            raidBase = 1600;
            if (metrics.OwnHealth > metrics.EnemyHealth) raidBase += 500;
            if (metrics.OwnCount >= 2) raidBase += 300;
        }
        int siegeBase = metrics.HasWorkshop &&
                        metrics.EnemyCount > 0 &&
                        metrics.OwnHealth * 1000 > metrics.EnemyHealth * 1050
            ? 1400 + metrics.OwnCount * 100
            : 0;

        AiStance chosen = AiStance.Expand;
        int bestScore = weights.Expand * expandBase;
        int defendScore = weights.Defend * defendBase;
        if (defendScore > bestScore)
        {
            chosen = AiStance.Defend;
            bestScore = defendScore;
        }
        int raidScore = weights.Raid * raidBase;
        if (raidScore > bestScore)
        {
            chosen = AiStance.Raid;
            bestScore = raidScore;
        }
        int siegeScore = weights.Siege * siegeBase;
        if (siegeScore > bestScore)
            chosen = AiStance.Siege;

        if (chosen != Stance)
        {
            Stance = chosen;
            StanceSinceTick = now;
        }
    }

    private bool IsTownAttacked(Simulation sim, Metrics metrics)
    {
        if (metrics.Town is null) return false;
        return metrics.NearestEnemyToTown <= sim.Balance.Ai.ThreatRadius ||
               metrics.Town.Health < metrics.Town.MaxHealth;
    }

    private void CheckTownAttackOverride(Simulation sim)
    {
        if (Stance == AiStance.Defend) return;

        Building? town = null;
        foreach (Building building in sim.Buildings)
        {
            if (building.Owner == Owner &&
                building.IsComplete &&
                building.Def.IsSettlement &&
                (town is null || building.Id < town.Id))
                town = building;
        }
        if (town is null) return;

        int radius = sim.Balance.Ai.ThreatRadius;
        foreach (Squad squad in sim.Squads)
        {
            if (!squad.IsAlive || squad.Owner == Owner || squad.Owner == Faction.Neutral) continue;
            OpsThisTick++;
            TotalOps++;
            if (squad.Position.DistanceTo(town.Position) <= radius)
            {
                Stance = AiStance.Defend;
                StanceSinceTick = sim.TickCount;
                return;
            }
        }
    }

    // ------------------------------------------------------------ shipment tasks

    private void GenerateShipmentTasks(Simulation sim, Metrics metrics, AiProfileWeights weights)
    {
        // Extractor -> town/warehouse.
        foreach (Extractor extractor in sim.Extractors)
        {
            if (extractor.Owner != Owner) continue;
            if (HasOutgoingShipment(sim, extractor.Id)) continue;
            if (!TrySpend(15)) return;

            Building? bestDest = null;
            PathResult? bestPath = null;
            int bestCost = int.MaxValue;
            foreach (Building dest in sim.Buildings)
            {
                if (dest.Owner != Owner || !dest.IsComplete) continue;
                if (dest.Def.Key is not ("town" or "settlement" or "warehouse")) continue;
                PathResult? path = CachedPath(sim, extractor.Position, dest.Position, wagon: true);
                if (path is null) continue;
                if (path.Cost < bestCost || (path.Cost == bestCost && bestDest is not null && dest.Id < bestDest.Id))
                {
                    bestCost = path.Cost;
                    bestPath = path;
                    bestDest = dest;
                }
            }
            if (bestDest is null || bestPath is null) continue;
            if (sim.FreeWagons(Owner) < 1) continue;

            if (!TrySpend(25)) return;
            int travelTicks = sim.EstimateWagonTravelTicks(extractor.Position, bestPath.Path);

            int bufferPermille = extractor.Def.BufferCapacity <= 0
                ? 0
                : extractor.Buffer * 1000 / extractor.Def.BufferCapacity;
            int score = weights.Shipment * (600 + bufferPermille / 2) / 1000 -
                        travelTicks / 10 + Jitter(sim);
            _plans.Add(new AiTaskPlan
            {
                Kind = AiTaskKind.Shipment,
                Score = score,
                Description = $"Ship {extractor.Def.Name} to {bestDest.Def.Name}",
                ExtractorId = extractor.Id,
                DestinationId = bestDest.Id,
                Source = RouteEndpoint.FromExtractor(extractor.Id),
                Wagons = 1,
                Priority = bufferPermille > 800 ? ShipmentPriority.High : ShipmentPriority.Normal,
                TargetHex = bestDest.Position,
                HasTargetHex = true,
            });
        }

        // Town/warehouse -> depot/camp/warehouse with no incoming route.
        foreach (Building dest in sim.Buildings)
        {
            if (dest.Owner != Owner || !dest.IsComplete) continue;
            if (dest.Def.Key is not ("warehouse" or "depot" or "camp")) continue;
            if (HasIncomingShipment(sim, dest.Id)) continue;
            if (!TrySpend(15)) return;

            Building? bestSource = null;
            PathResult? bestPath = null;
            int bestCost = int.MaxValue;
            foreach (Building source in sim.Buildings)
            {
                if (source.Owner != Owner ||
                    !source.IsComplete ||
                    source.Def.Key is not ("town" or "settlement" or "warehouse") ||
                    source.FoodStock <= 0 ||
                    source.Id == dest.Id)
                    continue;
                PathResult? path = CachedPath(sim, source.Position, dest.Position, wagon: true);
                if (path is null) continue;
                if (path.Cost < bestCost || (path.Cost == bestCost && bestSource is not null && source.Id < bestSource.Id))
                {
                    bestCost = path.Cost;
                    bestPath = path;
                    bestSource = source;
                }
            }
            if (bestSource is null || bestPath is null) continue;

            int wagons = dest.Def.FoodStock > 0 && dest.FoodStock * 5 < dest.Def.FoodStock &&
                         sim.FreeWagons(Owner) >= 2
                ? 2
                : 1;
            if (sim.FreeWagons(Owner) < wagons) continue;
            if (!TrySpend(25)) return;
            int travelTicks = sim.EstimateWagonTravelTicks(bestSource.Position, bestPath.Path);

            int deficit = dest.Def.FoodStock <= 0
                ? 0
                : 1000 - dest.FoodStock * 1000 / dest.Def.FoodStock;
            int score = weights.Shipment * (600 + deficit / 2) / 1000 -
                        travelTicks / 10 + Jitter(sim);
            _plans.Add(new AiTaskPlan
            {
                Kind = AiTaskKind.Shipment,
                Score = score,
                Description = $"Ship food {bestSource.Def.Name} to {dest.Def.Name}",
                BuildingId = bestSource.Id,
                DestinationId = dest.Id,
                Source = RouteEndpoint.FromBuilding(bestSource.Id),
                Wagons = wagons,
                Priority = deficit > 800 ? ShipmentPriority.High : ShipmentPriority.Normal,
                TargetHex = dest.Position,
                HasTargetHex = true,
            });
        }

        if (sim.FreeWagons(Owner) <= 0 &&
            sim.CanBuyExtraWagon(Owner) &&
            metrics.MissingLinks > 0 &&
            TrySpend(5))
        {
            int cost = sim.Balance.Routes.ExtraWagonTimberCost;
            int score = weights.Shipment * 800 / 1000 - cost * 10 + Jitter(sim);
            _plans.Add(new AiTaskPlan
            {
                Kind = AiTaskKind.BuyWagon,
                Score = score,
                Description = "Buy an extra wagon",
            });
        }
    }

    // ------------------------------------------------------------ road tasks

    private void GenerateRoadTasks(Simulation sim, Metrics metrics, AiProfileWeights weights)
    {
        // Repairs for destroyed segments on our own committed routes.
        foreach (RoadSegment segment in sim.Roads.Segments.Values
                     .OrderBy(s => s.Edge.A).ThenBy(s => s.Edge.B))
        {
            if (segment.Owner != Owner || segment.State != RoadSegmentState.Destroyed) continue;
            if (!TrySpend(2)) return;

            bool committed = false;
            bool blocked = false;
            foreach (Shipment shipment in sim.Shipments)
            {
                if (shipment.Owner != Owner) continue;
                foreach (HexEdge edge in shipment.CommittedRoadEdges)
                {
                    if (edge.Equals(segment.Edge))
                    {
                        committed = true;
                        if (shipment.Warning == ShipmentWarning.BlockedCut ||
                            shipment.RouteBlockedCut)
                            blocked = true;
                    }
                }
            }
            if (!committed) continue;

            if (!TrySpend(10)) return;
            var path = new List<Hex> { segment.Edge.A, segment.Edge.B };
            RoadPreview repair = sim.PreviewRoad(Owner, path);
            if (!repair.Legal) continue;

            int score = weights.RepairRoad * (blocked ? 3000 : 1500) / 1000 -
                        repair.TotalCost * 20 - repair.TotalTicks / 5 + Jitter(sim);
            _plans.Add(new AiTaskPlan
            {
                Kind = AiTaskKind.RepairRoad,
                Score = score,
                Description = $"Repair road {segment.Edge.A} - {segment.Edge.B}",
                Path = path,
                TargetHex = segment.Edge.B,
                HasTargetHex = true,
            });
        }

        // New roads that make an existing shipment faster.
        _shipmentScratch.Clear();
        foreach (Shipment shipment in sim.Shipments)
            if (shipment.Owner == Owner && shipment.Path.Count > 0)
                _shipmentScratch.Add(shipment);
        _shipmentScratch.Sort(static (a, b) => a.Id.CompareTo(b.Id));
        if (_shipmentScratch.Count == 0) return;

        int candidates = Math.Min(sim.Balance.Ai.MaxRoadCandidatesPerStrategy, _shipmentScratch.Count);
        int tps = sim.Balance.TicksPerSecond;
        int roadStepTicks = (1000 * tps + sim.Balance.Logistics.WagonRoadSpeedPermillePerSecond - 1) /
                             sim.Balance.Logistics.WagonRoadSpeedPermillePerSecond;

        for (int i = 0; i < candidates; i++)
        {
            if (!TrySpend(25)) return;
            int index = (_roadCursor + i) % _shipmentScratch.Count;
            Shipment shipment = _shipmentScratch[index];

            int currentTicks = sim.EstimateWagonTravelTicks(shipment.SourcePosition, shipment.Path);
            int roadTicks = shipment.Path.Count * roadStepTicks;
            int savings = currentTicks - roadTicks;
            if (savings <= 0) continue;

            var path = new List<Hex>(shipment.Path.Count + 1) { shipment.SourcePosition };
            path.AddRange(shipment.Path);
            RoadPreview preview = sim.PreviewRoad(Owner, path);
            if (!preview.Legal || preview.WorkSegments == 0) continue;

            int importance = 1000;
            Building? dest = sim.GetBuilding(shipment.DestinationBuildingId);
            if (dest is not null && dest.Def.FoodStock > 0 && dest.FoodStock * 4 < dest.Def.FoodStock)
                importance *= 2;
            if (shipment.Source.IsExtractor &&
                sim.GetExtractor(shipment.Source.ExtractorId) is { } extractor &&
                extractor.Def.BufferCapacity > 0 &&
                extractor.Buffer * 4 > extractor.Def.BufferCapacity * 3)
                importance *= 2;
            foreach (HexEdge edge in shipment.CommittedRoadEdges)
            {
                if (!sim.Map.IsPassable(edge.A) || !sim.Map.IsPassable(edge.B))
                {
                    importance *= 2;
                    break;
                }
            }

            int horizon = Math.Max(1, sim.Balance.Ai.RoadHorizonTrips);
            long roadScore = (long)weights.BuildRoad * savings * importance * horizon / 1000000 -
                             (long)preview.TotalCost * 20 - preview.TotalTicks / 5 + Jitter(sim);
            int score = (int)Math.Clamp(roadScore, int.MinValue, int.MaxValue);
            _plans.Add(new AiTaskPlan
            {
                Kind = AiTaskKind.BuildRoad,
                Score = score,
                Description = $"Road for {shipment.SourceLabel} to {shipment.DestinationLabel} (+{savings} ticks)",
                ShipmentId = shipment.Id,
                DestinationId = shipment.DestinationBuildingId,
                Path = path,
                TargetHex = shipment.DestinationPosition,
                HasTargetHex = true,
            });
        }
        _roadCursor = (_roadCursor + candidates) % _shipmentScratch.Count;
    }

    // ------------------------------------------------------------ building tasks

    /// <summary>
    /// Build an Iron Mine on the nearest free vein when iron is below reserve.
    /// The normal extractor shipment task then links it to a town/warehouse.
    /// </summary>
    private void GenerateIronMineTask(Simulation sim, Metrics metrics, AiProfileWeights weights)
    {
        AiRules rules = sim.Balance.Ai;
        if (metrics.Town is null || metrics.Iron >= rules.IronReserve) return;
        if (metrics.IronMines >= 2) return;
        if (!sim.Balance.Extractors.TryGetValue("iron", out ExtractorDef? def)) return;
        int timber = sim.GetEconomy(Owner).Timber;
        if (timber - def.TimberCost < rules.TimberReserve && weights.Expand < 1200) return;

        MapSite? best = null;
        int bestDistance = int.MaxValue;
        foreach (MapSite site in sim.Map.Sites)
        {
            if (site.Kind != MapSiteKind.IronDeposit) continue;
            if (sim.ExtractorAt(site.Position) is not null) continue;
            if (sim.BuildingAt(site.Position) is not null) continue;

            int distance = int.MaxValue;
            foreach (Building building in sim.Buildings)
            {
                if (building.Owner != Owner || !building.IsComplete) continue;
                distance = System.Math.Min(distance, building.Position.DistanceTo(site.Position));
            }
            if (distance > rules.IronMineMaxDistance) continue;
            if (distance < bestDistance ||
                (distance == bestDistance && best is not null && site.Position.CompareTo(best.Position) < 0))
            {
                best = site;
                bestDistance = distance;
            }
        }

        if (best is null) return;
        if (!TrySpend(10)) return;
        ExtractorPreview? preview = sim.PreviewExtractor("iron", best.Position, Owner);
        if (preview is null || !preview.Legal) return;

        int score = weights.Expand * 1200 / 1000 - bestDistance * 15 - def.TimberCost * 5 +
                    Jitter(sim);
        _plans.Add(new AiTaskPlan
        {
            Kind = AiTaskKind.BuildExtractor,
            Score = score,
            Description = $"Build Iron Mine at {best.Position}",
            BuildingKey = "iron",
            TargetHex = best.Position,
            HasTargetHex = true,
        });
    }

    private void GenerateBuildingTasks(Simulation sim, Metrics metrics, AiProfileWeights weights)
    {
        if (metrics.Town is null) return;

        string? key = null;
        bool forward = false;
        int targetDepots = Math.Min(3, 1 + metrics.Warehouses);
        if (metrics.Warehouses < 1)
        {
            key = "warehouse";
        }
        else if (metrics.Depots < targetDepots)
        {
            key = "depot";
            forward = true;
        }
        else if (metrics.Warehouses < weights.TargetWarehouses)
        {
            key = "warehouse";
        }
        else if (!HasAnyWorkshop(sim))
        {
            key = "siege_workshop";
        }

        if (key is not null)
        {
            if (TrySpend(40) &&
                TryFindBuildingSite(sim, metrics.Town, key, out Hex site, out int siteScore, forward))
            {
                BuildingDef def = sim.Balance.Buildings[key];
                int baseValue = forward ? 1100 : 1500;
                int score = weights.BuildBuilding * baseValue / 1000 -
                            def.TimberCost * 10 - siteScore + Jitter(sim);
                _plans.Add(new AiTaskPlan
                {
                    Kind = AiTaskKind.BuildBuilding,
                    Score = score,
                    Description = $"Build {def.Name} at {site}",
                    BuildingId = metrics.Town.Id,
                    BuildingKey = key,
                    TargetHex = site,
                    HasTargetHex = true,
                });
            }
        }

        // Upgrade a depot into a warehouse when below target.
        if (metrics.Warehouses < weights.TargetWarehouses)
        {
            foreach (Building building in sim.Buildings)
            {
                if (building.Owner != Owner ||
                    !building.IsComplete ||
                    building.IsUpgrading ||
                    building.Def.Key != "depot")
                    continue;
                if (!TrySpend(5)) return;
                UpgradePreview? preview = sim.PreviewUpgrade(building.Id, Owner);
                if (preview is null || !preview.Legal) continue;
                int score = weights.Upgrade * 1200 / 1000 - preview.TimberCost * 10 + Jitter(sim);
                _plans.Add(new AiTaskPlan
                {
                    Kind = AiTaskKind.UpgradeBuilding,
                    Score = score,
                    Description = $"Upgrade {building.Def.Name} to {preview.Target.Name}",
                    BuildingId = building.Id,
                    TargetHex = building.Position,
                    HasTargetHex = true,
                });
                break;
            }
        }
    }

    private bool HasAnyWorkshop(Simulation sim)
    {
        foreach (Building building in sim.Buildings)
            if (building.Owner == Owner && building.Def.Key == "siege_workshop")
                return true;
        return false;
    }

    private Hex ForwardReference(Simulation sim)
    {
        foreach (Building building in sim.Buildings)
        {
            if (building.Owner != Owner && building.Owner != Faction.Neutral &&
                building.Def.IsCapital && building.IsComplete)
                return building.Position;
        }
        return Hex.FromOddROffset(sim.Map.Width / 2, sim.Map.Height / 2);
    }

    private static int TerrainSitePenalty(TerrainDef? terrain) => terrain?.Code switch
    {
        'G' => 0,
        'H' => 5,
        'F' => 15,
        'S' => 25,
        'M' => 40,
        _ => 50,
    };

    private bool TryFindBuildingSite(
        Simulation sim,
        Building town,
        string key,
        out Hex bestHex,
        out int bestScore,
        bool forward = false)
    {
        bestHex = default;
        bestScore = int.MaxValue;
        Hex reference = forward ? ForwardReference(sim) : town.Position;
        Building anchor = town;
        if (forward)
        {
            int bestToReference = town.Position.DistanceTo(reference);
            foreach (Building building in sim.Buildings)
            {
                if (building.Owner != Owner || !building.IsComplete) continue;
                int distance = building.Position.DistanceTo(reference);
                if (distance < bestToReference ||
                    (distance == bestToReference && building.Id < anchor.Id))
                {
                    bestToReference = distance;
                    anchor = building;
                }
            }
        }

        int maxRadius = forward ? 10 : 7;
        int minDistance = forward ? 3 : 0;
        var candidates = new List<(Hex Hex, int Score)>();

        for (int dq = -maxRadius; dq <= maxRadius; dq++)
        for (int dr = -maxRadius; dr <= maxRadius; dr++)
        {
            var hex = new Hex(anchor.Position.Q + dq, anchor.Position.R + dr);
            int distance = hex.DistanceTo(anchor.Position);
            if (distance > maxRadius || distance < minDistance) continue;
            if (!sim.Map.Contains(hex) || !sim.Map.IsPassable(hex)) continue;
            if (sim.BuildingAt(hex) is not null) continue;
            if (sim.Map.SiteAt(hex) is not null) continue;
            if (sim.ExtractorAt(hex) is not null) continue;
            bool squadThere = false;
            foreach (Squad other in sim.Squads)
                if (other.IsAlive && other.Position == hex) { squadThere = true; break; }
            if (squadThere) continue;

            TerrainDef? terrain = sim.Map.TerrainAt(hex);
            int score;
            if (forward)
            {
                score = hex.DistanceTo(reference) * 25 + TerrainSitePenalty(terrain);
            }
            else
            {
                score = hex.DistanceTo(town.Position) * 10 + TerrainSitePenalty(terrain);
                foreach (Extractor extractor in sim.Extractors)
                {
                    if (extractor.Owner != Owner) continue;
                    score += Math.Min(20, hex.DistanceTo(extractor.Position)) * 2;
                }
            }
            candidates.Add((hex, score));
        }

        candidates.Sort(static (a, b) =>
        {
            int s = a.Score.CompareTo(b.Score);
            return s != 0 ? s : a.Hex.CompareTo(b.Hex);
        });

        int previews = Math.Min(6, candidates.Count);
        for (int i = 0; i < previews; i++)
        {
            if (!TrySpend(10)) break;
            if (forward && CachedPath(sim, anchor.Position, candidates[i].Hex, wagon: true) is null)
                continue;
            BuildPreview? preview = sim.PreviewBuilding(key, candidates[i].Hex, Owner, includeField: false);
            if (preview is null || !preview.Legal) continue;
            bestHex = candidates[i].Hex;
            bestScore = candidates[i].Score;
            return true;
        }
        return false;
    }

    // ------------------------------------------------------------ extractor tasks

    private void GenerateExtractorTasks(
        Simulation sim, Metrics metrics, AiProfileWeights weights)
    {
        if (metrics.Town is null) return;
        // Wait for a logistics building before expanding the extractor network.
        if (metrics.Warehouses + metrics.Depots <= 0) return;

        int target = 2 + (metrics.Warehouses + metrics.Depots) / 2;
        if (metrics.OwnFarms < target &&
            TryFindExtractorSite(sim, "farm", metrics.Town, out Hex farmHex, out int farmScore))
        {
            AddExtractorPlan(sim, "farm", farmHex, farmScore, weights);
        }
        if (metrics.OwnLumber < target &&
            TryFindExtractorSite(sim, "lumber", metrics.Town, out Hex lumberHex, out int lumberScore))
        {
            AddExtractorPlan(sim, "lumber", lumberHex, lumberScore, weights);
        }
    }

    private void AddExtractorPlan(
        Simulation sim, string key, Hex hex, int siteScore, AiProfileWeights weights)
    {
        if (!sim.Balance.Extractors.TryGetValue(key, out ExtractorDef? def)) return;
        int score = weights.Expand * 400 / 1000 - def.TimberCost * 5 - siteScore / 2 + Jitter(sim);
        _plans.Add(new AiTaskPlan
        {
            Kind = AiTaskKind.BuildExtractor,
            Score = score,
            Description = $"Build {def.Name} at {hex}",
            BuildingKey = key,
            TargetHex = hex,
            HasTargetHex = true,
        });
    }

    private bool TryFindExtractorSite(
        Simulation sim,
        string key,
        Building town,
        out Hex bestHex,
        out int bestScore)
    {
        bestHex = default;
        bestScore = int.MaxValue;
        if (!sim.Balance.Extractors.TryGetValue(key, out ExtractorDef? def)) return false;
        int neededTerrain = def.Resource == ResourceType.Food ? 'G' : 'F';
        int maxDistance = 12;
        var candidates = new List<(Hex Hex, int Score)>();
        foreach (HexMapTile tile in sim.Map.Tiles)
        {
            if (tile.Terrain.Code != neededTerrain || !tile.Terrain.Passable) continue;
            Hex hex = tile.Coord;
            int distance = hex.DistanceTo(town.Position);
            if (distance > maxDistance) continue;
            if (sim.BuildingAt(hex) is not null) continue;
            if (sim.Map.SiteAt(hex) is not null) continue;
            if (sim.ExtractorAt(hex) is not null) continue;
            bool tooClose = false;
            if (def.Resource is ResourceType.Food or ResourceType.Timber)
            {
                foreach (Extractor existing in sim.Extractors)
                {
                    if (existing.Def.Resource is not (ResourceType.Food or ResourceType.Timber))
                        continue;
                    if (existing.Position.DistanceTo(hex) <= 1)
                    {
                        tooClose = true;
                        break;
                    }
                }
            }
            if (tooClose) continue;
            bool squadThere = false;
            foreach (Squad other in sim.Squads)
                if (other.IsAlive && other.Position == hex) { squadThere = true; break; }
            if (squadThere) continue;
            int score = distance * 12 + TerrainSitePenalty(tile.Terrain);
            candidates.Add((hex, score));
        }

        candidates.Sort(static (a, b) =>
        {
            int s = a.Score.CompareTo(b.Score);
            return s != 0 ? s : a.Hex.CompareTo(b.Hex);
        });

        int previews = Math.Min(6, candidates.Count);
        for (int i = 0; i < previews; i++)
        {
            if (!TrySpend(10)) break;
            ExtractorPreview? preview = sim.PreviewExtractor(key, candidates[i].Hex, Owner);
            if (preview is null || !preview.Legal) continue;
            bestHex = candidates[i].Hex;
            bestScore = candidates[i].Score;
            return true;
        }
        return false;
    }

    // ------------------------------------------------------------ recruit task

    private void GenerateRecruitTask(Simulation sim, Metrics metrics, AiProfileWeights weights)
    {
        Building? town = metrics.Town;
        if (town is null || town.RecruitQueue.Count > 0) return;
        if (sim.SquadCount(Owner) >= sim.SquadLimit(Owner)) return;

        int bestScore = int.MinValue;
        SquadType bestType = SquadType.Pikeman;
        bool found = false;

        foreach (SquadType type in new[]
                 {
                     SquadType.Pikeman, SquadType.Cavalry,
                     SquadType.Archer, SquadType.Catapult,
                 })
        {
            if (!TrySpend(5)) return;
            RecruitPreview? preview = sim.PreviewRecruit(town.Id, type, Owner);
            if (preview is null || !preview.Legal) continue;

            int count = 0;
            foreach (Squad squad in sim.Squads)
                if (squad.IsAlive && squad.Owner == Owner && squad.Type == type) count++;
            foreach (RecruitOrder order in town.RecruitQueue)
                if (order.Type == type) count++;

            SquadTypeDef def = sim.Balance.SquadTypes[type];
            int score = weights.Recruit * weights.UnitWeight(type) / 1000 -
                        count * 150 - def.FoodCost / 2 - def.TimberCost / 2 + Jitter(sim);

            // Counter the dominant enemy type by remaining health.
            SquadType? dominant = null;
            int dominantHealth = 0;
            foreach (SquadType candidate in new[]
                     {
                         SquadType.Pikeman, SquadType.Cavalry,
                         SquadType.Archer, SquadType.Catapult,
                     })
            {
                int health = 0;
                foreach (Squad enemy in sim.Squads)
                    if (enemy.IsAlive && enemy.Owner != Owner && enemy.Type == candidate)
                        health += enemy.HealthPermille;
                if (health > dominantHealth)
                {
                    dominantHealth = health;
                    dominant = candidate;
                }
            }
            if (dominant is { } threat && def.Counters == threat)
                score += 400;
            if (type == SquadType.Catapult && Stance is AiStance.Siege or AiStance.Raid)
                score += 300;
            if (!found || score > bestScore)
            {
                found = true;
                bestScore = score;
                bestType = type;
            }
        }

        if (!found) return;
        _plans.Add(new AiTaskPlan
        {
            Kind = AiTaskKind.Recruit,
            Score = bestScore,
            Description = $"Recruit {sim.Balance.SquadTypes[bestType].Name}",
            BuildingId = town.Id,
            SquadType = bestType,
            SquadTypeValue = (int)bestType,
            TargetHex = town.Position,
            HasTargetHex = true,
        });
    }

    // ------------------------------------------------------------ rally task

    private void GenerateRallyTask(Simulation sim, Metrics metrics, AiProfileWeights weights)
    {
        Building? town = metrics.Town;
        if (town is null || town.RallyPoint is not null) return;

        var center = Hex.FromOddROffset(sim.Map.Width / 2, sim.Map.Height / 2);
        Hex? best = null;
        int bestDistance = int.MaxValue;
        foreach (Hex direction in Hex.Directions)
        {
            Hex candidate = town.Position + direction;
            if (!TrySpend(1)) return;
            if (!sim.Map.Contains(candidate) || !sim.Map.IsPassable(candidate)) continue;
            if (sim.BuildingAt(candidate) is not null) continue;
            if (sim.Map.SiteAt(candidate) is not null) continue;
            int distance = candidate.DistanceTo(center);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = candidate;
            }
        }
        if (best is null) return;

        _plans.Add(new AiTaskPlan
        {
            Kind = AiTaskKind.Rally,
            Score = 100,
            Description = "Set rally point",
            BuildingId = town.Id,
            TargetHex = best.Value,
            HasTargetHex = true,
        });
    }

    // ------------------------------------------------------------ execution

    private void ExecutePlans(Simulation sim, Metrics metrics, AiRules rules)
    {
        _roadOrderPending = false;
        foreach (AiTaskPlan plan in _plans)
        {
            if (plan.Score <= 0) continue;
            if (!TrySpend(10)) break;

            bool ok;
            switch (plan.Kind)
            {
                case AiTaskKind.Shipment:
                    sim.SubmitCommand(Commands.CreateShipment(
                        Owner, plan.Source, plan.DestinationId, plan.Wagons, plan.Priority,
                        CutPolicy.Detour, Array.Empty<Hex>()));
                    ok = true;
                    break;
                case AiTaskKind.BuildRoad:
                    ok = ExecuteRoad(sim, plan, critical: false);
                    break;
                case AiTaskKind.RepairRoad:
                    ok = ExecuteRoad(sim, plan, critical: true);
                    break;
                case AiTaskKind.BuildBuilding:
                    ok = ExecuteBuilding(sim, plan, rules);
                    break;
                case AiTaskKind.BuildExtractor:
                    ok = ExecuteExtractor(sim, plan, rules);
                    break;
                case AiTaskKind.UpgradeBuilding:
                    sim.SubmitCommand(Commands.Upgrade(Owner, plan.BuildingId));
                    ok = true;
                    break;
                case AiTaskKind.Recruit:
                    ok = ExecuteRecruit(sim, plan, metrics, rules);
                    break;
                case AiTaskKind.Rally:
                    sim.SubmitCommand(Commands.SetRally(Owner, plan.BuildingId, plan.TargetHex));
                    ok = true;
                    break;
                case AiTaskKind.BuyWagon:
                    ok = ExecuteBuyWagon(sim, rules);
                    break;
                default:
                    ok = false;
                    break;
            }
            if (!ok) FailedCommands++;
        }
    }

    private bool ExecuteRoad(Simulation sim, AiTaskPlan plan, bool critical)
    {
        if (plan.Path is null || _roadOrderPending) return false;
        if (HasActiveOwnRoadProject(sim)) return false;

        RoadPreview preview = sim.PreviewRoad(Owner, plan.Path);
        if (!preview.Legal) return false;

        int reserve = critical ? sim.Balance.Ai.TimberReserve / 2 : sim.Balance.Ai.TimberReserve;
        int timber = sim.GetEconomy(Owner).Timber;
        if (timber - preview.TotalCost < reserve && plan.Score < 8000) return false;

        sim.SubmitCommand(Commands.BuildRoad(Owner, plan.Path));
        _roadOrderPending = true;
        return true;
    }

    private bool ExecuteExtractor(Simulation sim, AiTaskPlan plan, AiRules rules)
    {
        if (!sim.Balance.Extractors.TryGetValue(plan.BuildingKey, out ExtractorDef? def))
            return false;
        int timber = sim.GetEconomy(Owner).Timber;
        int reserve = rules.TimberReserve / 2;
        if (timber - def.TimberCost < reserve && plan.Score < 8000)
            return false;
        sim.SubmitCommand(Commands.PlaceExtractor(Owner, plan.BuildingKey, plan.TargetHex));
        return true;
    }

    private bool ExecuteBuilding(Simulation sim, AiTaskPlan plan, AiRules rules)
    {
        if (!sim.Balance.Buildings.TryGetValue(plan.BuildingKey, out BuildingDef? def))
            return false;
        int timber = sim.GetEconomy(Owner).Timber;
        if (timber - def.TimberCost < rules.TimberReserve && plan.Score < 8000)
            return false;
        sim.SubmitCommand(Commands.PlaceBuilding(Owner, plan.BuildingKey, plan.TargetHex));
        return true;
    }

    private bool ExecuteRecruit(Simulation sim, AiTaskPlan plan, Metrics metrics, AiRules rules)
    {
        if (metrics.Town is null || plan.BuildingId != metrics.Town.Id) return false;
        RecruitPreview? preview = sim.PreviewRecruit(plan.BuildingId, plan.SquadType, Owner);
        if (preview is null || !preview.Legal) return false;

        int army = sim.SquadCount(Owner);
        if (army >= 3)
        {
            if (metrics.Town.FoodStock - preview.FoodCost < rules.FoodReserve) return false;
            if (sim.GetEconomy(Owner).Timber - preview.TimberCost < rules.TimberReserve) return false;
        }
        sim.SubmitCommand(Commands.Recruit(Owner, plan.BuildingId, plan.SquadType));
        return true;
    }

    private bool ExecuteBuyWagon(Simulation sim, AiRules rules)
    {
        int cost = sim.Balance.Routes.ExtraWagonTimberCost;
        if (sim.GetEconomy(Owner).Timber - cost < rules.TimberReserve) return false;
        sim.SubmitCommand(Commands.BuyWagon(Owner));
        return true;
    }

    private bool HasActiveOwnRoadProject(Simulation sim)
    {
        foreach (RoadProject project in sim.Roads.Projects)
            if (project.Owner == Owner && !project.IsComplete)
                return true;
        return false;
    }

    private void PublishSnapshot()
    {
        _lastTasks.Clear();
        foreach (AiTaskPlan plan in _plans)
        {
            _lastTasks.Add(new AiTaskScore(
                plan.Kind,
                plan.Score,
                plan.Description,
                plan.BuildingId,
                plan.DestinationId,
                plan.ExtractorId,
                plan.ShipmentId,
                0,
                plan.SquadTypeValue,
                plan.Wagons,
                plan.HasTargetHex,
                plan.TargetHex));
        }
    }

    private static int ComparePlans(AiTaskPlan a, AiTaskPlan b)
    {
        int byScore = b.Score.CompareTo(a.Score);
        if (byScore != 0) return byScore;
        int byKind = ((int)a.Kind).CompareTo((int)b.Kind);
        if (byKind != 0) return byKind;
        int byBuilding = a.BuildingId.CompareTo(b.BuildingId);
        if (byBuilding != 0) return byBuilding;
        int byDest = a.DestinationId.CompareTo(b.DestinationId);
        if (byDest != 0) return byDest;
        return a.TargetHex.CompareTo(b.TargetHex);
    }

    // ------------------------------------------------------------ tactics

    private void RunTactics(Simulation sim)
    {
        if (sim.Winner is not null) return;
        AiRules rules = sim.Balance.Ai;

        foreach (Squad squad in sim.Squads)
        {
            if (!squad.IsAlive || squad.Owner != Owner) continue;
            if (squad.IsRouting || squad.IsRetreating) continue;
            if (!TrySpend(1)) return;

            if (squad.HungerState != SquadHungerState.Normal)
            {
                HandleHungry(sim, squad);
                continue;
            }

            Battle? battle = FindBattle(sim, squad.Id);
            if (battle is not null)
            {
                int mine = Owner == Faction.Player ? battle.PlayerHealth : battle.EnemyHealth;
                int theirs = Owner == Faction.Player ? battle.EnemyHealth : battle.PlayerHealth;
                if (theirs > 0 && mine * 1000 < theirs * rules.RetreatRatioPermille)
                {
                    sim.SubmitCommand(Commands.Retreat(Owner, new[] { squad.Id }));
                    continue;
                }
            }

            // Do not pull a capturing squad off the structure hex just to chase
            // a distant target; it still auto-fights enemies inside its range.
            if (IsOnCapturableStructure(sim, squad.Position)) continue;

            FocusCounterTarget(sim, squad);
        }

        ReinforceBattles(sim);
        if (Stance == AiStance.Defend)
        {
            DefendTown(sim);
            return;
        }
        RunExpedition(sim);
        RunRaids(sim);
        RunSiege(sim);
    }

    private Battle? FindBattle(Simulation sim, int squadId)
    {
        foreach (Battle battle in sim.Battles)
            foreach (int id in battle.ParticipantIds)
                if (id == squadId)
                    return battle;
        return null;
    }

    private void FocusCounterTarget(Simulation sim, Squad squad)
    {
        int radius = sim.Balance.Ai.SearchRadius;
        Squad? best = null;
        int bestScore = int.MinValue;

        // Cavalry should not charge braced pikemen. If it is already chasing
        // one, clear the focus with a hold-position attack-move.
        if (squad.Type == SquadType.Cavalry &&
            squad.FocusTargetId > 0 &&
            sim.GetSquad(squad.FocusTargetId) is { IsAlive: true } currentFocus &&
            sim.IsBraced(currentFocus))
        {
            sim.SubmitCommand(Commands.GroupMove(
                Owner, new[] { squad.Id }, squad.Position, SquadMoveMode.AttackMove));
        }

        foreach (Squad enemy in sim.Squads)
        {
            if (!enemy.IsAlive || enemy.Owner == Owner || enemy.Owner == Faction.Neutral) continue;
            if (squad.Type == SquadType.Cavalry && sim.IsBraced(enemy)) continue;
            int distance = squad.Position.DistanceTo(enemy.Position);
            if (distance > radius) continue;

            int score = -distance * 40;
            if (squad.Def.Counters == enemy.Type) score += 1000;
            else if (enemy.Def.Counters == squad.Type) score -= 800;
            if (distance <= squad.Def.Range) score += 200;
            if (enemy.MaxHealthPermille > 0)
                score += (enemy.MaxHealthPermille - enemy.HealthPermille) * 1000 /
                         enemy.MaxHealthPermille / 4;

            if (score > bestScore ||
                (score == bestScore && best is not null && enemy.Id < best.Id))
            {
                bestScore = score;
                best = enemy;
            }
        }

        if (best is null) return;
        if (best.Id == squad.FocusTargetId || best.Id == squad.CombatTargetId) return;
        sim.SubmitCommand(Commands.FocusSquad(Owner, new[] { squad.Id }, best.Id));
    }

    private void ReinforceBattles(Simulation sim)
    {
        AiRules rules = sim.Balance.Ai;
        foreach (Battle battle in sim.Battles)
        {
            int mine = Owner == Faction.Player ? battle.PlayerHealth : battle.EnemyHealth;
            int theirs = Owner == Faction.Player ? battle.EnemyHealth : battle.PlayerHealth;
            if (theirs <= 0 || mine * 1000 < theirs * rules.ReinforcePermille) continue;

            int committed = 0;
            foreach (Squad squad in sim.Squads)
            {
                if (committed >= 2) break;
                if (!squad.IsAlive ||
                    squad.Owner != Owner ||
                    squad.IsRouting ||
                    squad.IsRetreating ||
                    squad.IsMoving)
                    continue;
                if (FindBattle(sim, squad.Id) is not null) continue;
                if (squad.Position.DistanceTo(battle.Center) > rules.ReinforceRadius) continue;
                if (squad.Type == SquadType.Cavalry &&
                    BracedPikemanNear(sim, battle.Center, rules.SearchRadius))
                    continue;
                if (IsTownReserve(sim, squad)) continue;
                if (!CanReachAndFeed(sim, squad, battle.Center, 0)) continue;
                if (!TrySpend(10)) return;
                sim.SubmitCommand(Commands.GroupMove(
                    Owner, new[] { squad.Id }, battle.Center, SquadMoveMode.AttackMove));
                committed++;
            }
        }
    }

    private bool IsTownReserve(Simulation sim, Squad squad)
    {
        Building? town = OwnTown(sim);
        if (town is null) return false;
        if (squad.Position.DistanceTo(town.Position) > 2) return false;
        int threat = int.MaxValue;
        foreach (Squad enemy in sim.Squads)
        {
            if (!enemy.IsAlive || enemy.Owner == Owner || enemy.Owner == Faction.Neutral) continue;
            threat = Math.Min(threat, enemy.Position.DistanceTo(town.Position));
        }
        return threat <= sim.Balance.Ai.ThreatRadius + 2;
    }

    private Building? OwnTown(Simulation sim)
    {
        Building? town = null;
        foreach (Building building in sim.Buildings)
        {
            if (building.Owner == Owner &&
                building.IsComplete &&
                building.Def.IsSettlement &&
                (town is null || building.Id < town.Id))
                town = building;
        }
        return town;
    }

    // ------------------------------------------------------------ movement objectives

    private bool IsOnCapturableStructure(Simulation sim, Hex position)
    {
        if (sim.ExtractorAt(position) is { IsComplete: true } extractor &&
            extractor.Owner != Owner)
            return true;
        if (sim.BuildingAt(position) is { IsComplete: true, IsDestroyed: false } building &&
            building.Owner != Owner && building.Owner != Faction.Neutral)
            return true;
        return false;
    }

    private bool IsCapturableTarget(Simulation sim, Hex position)
    {
        if (sim.ExtractorAt(position) is { IsComplete: true } extractor &&
            extractor.Owner != Owner && !extractor.IsDepleted)
            return true;
        if (sim.BuildingAt(position) is { IsComplete: true, IsDestroyed: false } building &&
            building.Owner != Owner && building.Owner != Faction.Neutral &&
            building.Def.Key != "drop_point")
            return true;
        return false;
    }

    private bool IsOnRaid(Simulation sim, Squad squad) =>
        _raidSquadId == squad.Id && sim.TickCount < _raidUntilTick;

    private Hex? PickExpeditionTarget(Simulation sim, Building town)
    {
        var candidates = new List<(int Distance, int Kind, int Id, Hex Position)>();
        foreach (Extractor extractor in sim.Extractors)
        {
            if (extractor.Owner == Owner || !extractor.IsComplete || extractor.IsDepleted)
                continue;
            if (!sim.Map.IsPassable(extractor.Position)) continue;
            candidates.Add((town.Position.DistanceTo(extractor.Position), 0,
                extractor.Id, extractor.Position));
        }
        foreach (Building building in sim.Buildings)
        {
            if (building.Owner == Owner || building.Owner == Faction.Neutral ||
                !building.IsComplete || building.IsDestroyed ||
                building.Def.Key == "drop_point")
                continue;
            if (!sim.Map.IsPassable(building.Position)) continue;
            candidates.Add((town.Position.DistanceTo(building.Position), 1,
                building.Id, building.Position));
        }
        if (candidates.Count == 0) return null;

        candidates.Sort(static (a, b) =>
        {
            int byDistance = a.Distance.CompareTo(b.Distance);
            if (byDistance != 0) return byDistance;
            int byKind = a.Kind.CompareTo(b.Kind);
            if (byKind != 0) return byKind;
            return a.Id.CompareTo(b.Id);
        });

        foreach ((_, _, _, Hex position) in candidates)
        {
            if (CachedPath(sim, town.Position, position, wagon: false) is null)
                continue;
            return position;
        }
        return null;
    }

    private void RunExpedition(Simulation sim)
    {
        if (Stance is AiStance.Defend or AiStance.Siege) return;
        Building? town = OwnTown(sim);
        if (town is null) return;

        long now = sim.TickCount;
        if (_expeditionTarget is { } current && !IsCapturableTarget(sim, current))
        {
            _expeditionTarget = null;
            _expeditionOrderIssued = false;
        }
        if (_expeditionTarget is null || now >= _expeditionUntilTick)
        {
            Hex? chosen = PickExpeditionTarget(sim, town);
            if (chosen != _expeditionTarget) _expeditionOrderIssued = false;
            _expeditionTarget = chosen;
            _expeditionUntilTick = now + sim.Balance.Ai.CaptureTicks * 2;
        }
        if (_expeditionTarget is not { } target) return;

        var available = new List<Squad>();
        foreach (Squad squad in sim.Squads)
        {
            if (!squad.IsAlive || squad.Owner != Owner ||
                squad.IsRouting || squad.IsRetreating)
                continue;
            if (squad.HungerState != SquadHungerState.Normal) continue;
            if (IsOnRaid(sim, squad)) continue;
            available.Add(squad);
        }
        if (available.Count == 0) return;

        bool anyAtTarget = false;
        bool anyBusy = false;
        foreach (Squad squad in available)
        {
            if (squad.Position == target) anyAtTarget = true;
            if (squad.IsMoving || squad.CombatTargetId > 0 ||
                squad.FocusTargetId > 0 || squad.EngageTargetId > 0)
                anyBusy = true;
        }
        if (anyAtTarget) return;
        if (_expeditionOrderIssued && anyBusy) return;
        if (now < _nextExpeditionOrderTick) return;

        var ids = new List<int>(available.Count);
        foreach (Squad squad in available) ids.Add(squad.Id);
        if (!TrySpend(10 + ids.Count)) return;
        GameCommand command = Commands.GroupMove(
            Owner, ids, target, SquadMoveMode.AttackMove);
        _nextExpeditionOrderTick = now + sim.Balance.Ai.TacticsTicks * 10;
        if (sim.PreviewAcceptedCount(command) == 0) return;
        sim.SubmitCommand(command);
        _expeditionOrderIssued = true;
    }

    private void DefendTown(Simulation sim)
    {
        Building? town = OwnTown(sim);
        if (town is null) return;

        int radius = sim.Balance.Ai.ThreatRadius + 2;
        Squad? nearest = null;
        int bestDistance = int.MaxValue;
        foreach (Squad enemy in sim.Squads)
        {
            if (!enemy.IsAlive || enemy.Owner == Owner || enemy.Owner == Faction.Neutral)
                continue;
            int distance = enemy.Position.DistanceTo(town.Position);
            if (distance > radius) continue;
            if (distance < bestDistance ||
                (distance == bestDistance && nearest is not null && enemy.Id < nearest.Id))
            {
                bestDistance = distance;
                nearest = enemy;
            }
        }
        Hex target = nearest?.Position ?? town.Position;
        if (nearest is null && town.Health >= town.MaxHealth) return;
        long now = sim.TickCount;
        if (now < _nextDefendOrderTick) return;

        var need = new List<int>();
        foreach (Squad squad in sim.Squads)
        {
            if (!squad.IsAlive || squad.Owner != Owner ||
                squad.IsRouting || squad.IsRetreating)
                continue;
            if (squad.HungerState != SquadHungerState.Normal) continue;
            if (squad.Position == target) continue;
            if (squad.IsMoving && squad.Path.Count > 0 && squad.Path[^1] == target)
                continue;
            need.Add(squad.Id);
        }
        if (need.Count == 0) return;
        if (!TrySpend(10 + need.Count)) return;
        _expeditionTarget = null;
        _expeditionOrderIssued = false;
        _nextDefendOrderTick = now + sim.Balance.Ai.TacticsTicks * 10;
        sim.SubmitCommand(Commands.GroupMove(
            Owner, need, target, SquadMoveMode.AttackMove));
    }

    // ------------------------------------------------------------ hunger

    private bool HandleHungry(Simulation sim, Squad squad)
    {
        if (_requestedDrops.TryGetValue(squad.Id, out Hex requested))
        {
            foreach (DropWagon wagon in sim.DropWagons)
                if (wagon.Owner == Owner && wagon.Target == requested)
                    return true;
            _requestedDrops.Remove(squad.Id);
        }

        // A squad holding a capture must stay on the structure hex until the
        // capture completes; a requested supply drop can refill it meanwhile.
        if (IsOnCapturableStructure(sim, squad.Position))
        {
            if (TryRequestDrop(sim, squad, out Hex holdTarget))
                StoreDropRequest(squad.Id, holdTarget);
            return true;
        }

        Building? feed = NearestFeedingBuilding(sim, squad, squad.Position, out int travelTicks);
        int foodBudget = FoodTicksLeft(sim, squad) * sim.Balance.Ai.FoodSafetyPermille / 1000;
        // Once out of food a squad still has the hunger grace window to reach
        // a feeding building before starvation damage begins.
        int returnBudget = Math.Max(foodBudget, sim.Balance.Squads.HungryTicks);
        if (feed is not null && travelTicks <= returnBudget)
        {
            bool alreadyHeading = squad.IsMoving &&
                                  squad.Path.Count > 0 &&
                                  squad.Path[^1] == feed.Position;
            if (!alreadyHeading && !squad.IsHeadingToSupply)
                sim.SubmitCommand(Commands.GroupMove(
                    Owner, new[] { squad.Id }, feed.Position, SquadMoveMode.AttackMove));
            return true;
        }

        return TryRequestDrop(sim, squad, out Hex target) &&
               StoreDropRequest(squad.Id, target);
    }

    private bool StoreDropRequest(int squadId, Hex target)
    {
        _requestedDrops[squadId] = target;
        return true;
    }

    private bool TryRequestDrop(Simulation sim, Squad squad, out Hex usedTarget)
    {
        usedTarget = squad.Position;
        int foodCost = sim.Balance.Logistics.DropOffFood;

        var targets = new List<Hex> { squad.Position };
        foreach (Hex direction in Hex.Directions)
            targets.Add(squad.Position + direction);

        foreach (Hex target in targets)
        {
            if (!TrySpend(10)) return false;

            Building? bestSource = null;
            int bestCost = int.MaxValue;
            foreach (Building source in sim.Buildings)
            {
                if (source.Owner != Owner ||
                    !source.IsComplete ||
                    source.Def.Key is not ("town" or "settlement" or "warehouse" or "depot") ||
                    source.FoodStock < foodCost)
                    continue;
                PathResult? path = CachedPath(sim, source.Position, target, wagon: true);
                if (path is null) continue;
                if (path.Cost < bestCost ||
                    (path.Cost == bestCost && bestSource is not null && source.Id < bestSource.Id))
                {
                    bestCost = path.Cost;
                    bestSource = source;
                }
            }
            if (bestSource is null) continue;

            DropPreview? preview = sim.PreviewDropRequest(target, Owner, bestSource.Id);
            if (preview is null || !preview.Legal) continue;
            if (!TrySpend(15)) return false;
            sim.SubmitCommand(Commands.DropRequest(Owner, bestSource.Id, target));
            usedTarget = target;
            return true;
        }
        return false;
    }

    private int FoodTicksLeft(Simulation sim, Squad squad)
    {
        if (squad.HungerState == SquadHungerState.Normal &&
            squad.IsSupported)
            return int.MaxValue / 4;
        int meal = Math.Max(1, squad.Def.MealSize);
        int meals = (squad.CarriedFood + meal - 1) / meal;
        return meals * sim.Balance.Squads.EatFoodEveryTicks;
    }

    private int EstimateSquadTicks(Simulation sim, Squad squad, int pathCost)
    {
        int tps = sim.Balance.TicksPerSecond;
        int speed = Math.Max(1, sim.Balance.Squads.SpeedPermillePerSecond / tps);
        speed = Math.Max(1, speed * squad.Def.SpeedPermille / 1000);
        if (squad.IsSupported)
            speed = Math.Max(1, speed * (1000 + sim.Balance.Squads.SuppliedSpeedBonusPermille) / 1000);
        else if (squad.IsOutOfFood && !squad.IsHeadingToSupply)
            speed = Math.Max(1, speed * (1000 - sim.Balance.Squads.HungrySpeedPenaltyPermille) / 1000);
        return (pathCost + speed - 1) / speed;
    }

    private bool IsFeedingHex(Simulation sim, Hex hex)
    {
        foreach (Building building in sim.Buildings)
        {
            if (building.Owner != Owner ||
                !building.IsComplete ||
                building.FoodStock <= 0)
                continue;
            if (building.FieldHexes.Contains(hex)) return true;
        }
        return false;
    }

    private Building? NearestFeedingBuilding(
        Simulation sim,
        Squad squad,
        Hex from,
        out int travelTicks)
    {
        travelTicks = int.MaxValue;
        Building? best = null;
        foreach (Building building in sim.Buildings)
        {
            if (building.Owner != Owner ||
                !building.IsComplete ||
                building.FoodStock <= 0 ||
                building.Def.Key is not ("town" or "settlement" or "warehouse" or "depot" or "camp" or "drop_point"))
                continue;
            PathResult? path = CachedPath(sim, from, building.Position, wagon: false);
            if (path is null) continue;
            int ticks = EstimateSquadTicks(sim, squad, path.Cost);
            if (ticks < travelTicks ||
                (ticks == travelTicks && best is not null && building.Id < best.Id))
            {
                travelTicks = ticks;
                best = building;
            }
        }
        return best;
    }

    private bool CanReachAndFeed(Simulation sim, Squad squad, Hex destination, int extraTicks)
    {
        PathResult? path = CachedPath(sim, squad.Position, destination, wagon: false);
        if (path is null) return false;
        int travel = EstimateSquadTicks(sim, squad, path.Cost);
        int need = travel + extraTicks;

        if (!IsFeedingHex(sim, destination))
        {
            Building? feed = NearestFeedingBuilding(sim, squad, destination, out int backTicks);
            if (feed is null) return false;
            need += backTicks;
        }

        int budget = FoodTicksLeft(sim, squad) * sim.Balance.Ai.FoodSafetyPermille / 1000;
        return need <= budget;
    }

    // ------------------------------------------------------------ raids

    private void RunRaids(Simulation sim)
    {
        if (Stance != AiStance.Raid) return;
        if (sim.TickCount < sim.Balance.Ai.FirstRaidTicks) return;
        if (!TrySpend(5)) return;

        _raidScratch.Clear();
        foreach (RoadSegment segment in sim.Roads.Segments.Values
                     .OrderBy(s => s.Edge.A).ThenBy(s => s.Edge.B))
        {
            if (segment.Owner == Owner ||
                segment.Owner == Faction.Neutral ||
                segment.State != RoadSegmentState.Active)
                continue;
            _raidScratch.Add(segment.Edge);
        }
        if (_raidScratch.Count == 0) return;
        _raidScratch.Sort(static (a, b) =>
        {
            int byA = a.A.CompareTo(b.A);
            return byA != 0 ? byA : a.B.CompareTo(b.B);
        });

        RoadSegment? bestSegment = null;
        int bestScore = 2000;
        int evaluations = Math.Min(sim.Balance.Ai.RaidCandidatesPerTick, _raidScratch.Count);
        for (int i = 0; i < evaluations; i++)
        {
            if (!TrySpend(30)) break;
            int index = (_raidCursor + i) % _raidScratch.Count;
            HexEdge edge = _raidScratch[index];
            RoadSegment? segment = sim.Roads.SegmentAt(edge);
            if (segment is null) continue;
            int score = ScoreRaidTarget(sim, segment);
            if (score > bestScore)
            {
                bestScore = score;
                bestSegment = segment;
            }
        }
        _raidCursor = (_raidCursor + evaluations) % _raidScratch.Count;
        if (bestSegment is null) return;

        if (_raidSquadId > 0 &&
            sim.GetSquad(_raidSquadId) is { IsAlive: true } &&
            sim.TickCount < _raidUntilTick &&
            _raidEdge == bestSegment.Edge)
            return;

        Hex endpoint = ChooseEndpoint(sim, bestSegment.Edge);
        Squad? squad = NearestAvailableSquad(sim, endpoint, bestSegment.SabotageTicks);
        if (squad is null) return;
        if (!TrySpend(15)) return;
        sim.SubmitCommand(Commands.GroupMove(
            Owner, new[] { squad.Id }, endpoint, SquadMoveMode.AttackMove));
        _raidEdge = bestSegment.Edge;
        _raidSquadId = squad.Id;
        _raidUntilTick = sim.TickCount + 900;
    }

    private int ScoreRaidTarget(Simulation sim, RoadSegment segment)
    {
        int value = 0;
        foreach (Shipment shipment in sim.Shipments)
        {
            if (shipment.Owner != segment.Owner) continue;
            bool uses = false;
            foreach (HexEdge edge in shipment.CommittedRoadEdges)
                if (edge.Equals(segment.Edge)) { uses = true; break; }
            if (!uses) continue;

            int weight = 1;
            Building? dest = sim.GetBuilding(shipment.DestinationBuildingId);
            if (dest is not null && dest.Def.FoodStock > 0 &&
                dest.FoodStock * 4 < dest.Def.FoodStock)
                weight = 2;

            int current = sim.EstimateWagonTravelTicks(shipment.SourcePosition, shipment.Path);
            PathResult? alt = CachedWagonPathAvoiding(
                sim, shipment.SourcePosition, shipment.DestinationPosition, segment.Edge);
            if (alt is null)
            {
                value += 20000 * weight;
            }
            else
            {
                int altTicks = sim.EstimateWagonTravelTicks(shipment.SourcePosition, alt.Path);
                value += Math.Max(0, altTicks - current) * 20 * weight;
            }
        }

        int discount = sim.Balance.Ai.RaidDefenderDiscountPermille;
        int radius = sim.Balance.Ai.RaidDefenderRadius;
        foreach (Squad enemy in sim.Squads)
        {
            if (!enemy.IsAlive || enemy.Owner == Owner || enemy.Owner == Faction.Neutral) continue;
            if (enemy.Position.DistanceTo(segment.Edge.A) <= radius ||
                enemy.Position.DistanceTo(segment.Edge.B) <= radius)
                value -= discount;
        }
        return value;
    }

    private Hex ChooseEndpoint(Simulation sim, HexEdge edge)
    {
        bool aPassable = sim.Map.IsPassable(edge.A);
        bool bPassable = sim.Map.IsPassable(edge.B);
        if (aPassable && !bPassable) return edge.A;
        if (bPassable && !aPassable) return edge.B;
        return edge.A;
    }

    private Squad? NearestAvailableSquad(Simulation sim, Hex endpoint, int extraTicks)
    {
        Squad? best = null;
        int bestDistance = int.MaxValue;
        foreach (Squad squad in sim.Squads)
        {
            if (!squad.IsAlive ||
                squad.Owner != Owner ||
                squad.IsRouting ||
                squad.IsRetreating)
                continue;
            if (IsTownReserve(sim, squad)) continue;
            if (squad.Type == SquadType.Cavalry &&
                BracedPikemanNear(sim, endpoint, sim.Balance.Ai.SearchRadius))
                continue;
            if (!CanReachAndFeed(sim, squad, endpoint, extraTicks)) continue;
            int distance = squad.Position.DistanceTo(endpoint);
            if (distance < bestDistance ||
                (distance == bestDistance && best is not null && squad.Id < best.Id))
            {
                bestDistance = distance;
                best = squad;
            }
        }
        return best;
    }

    // ------------------------------------------------------------ siege

    private void RunSiege(Simulation sim)
    {
        if (Stance != AiStance.Siege) return;

        Hex? townHex = null;
        foreach (MapSite site in sim.Map.Sites)
        {
            if (site.Kind == MapSiteKind.Town && site.Owner != Owner && site.Owner != Faction.Neutral)
            {
                townHex = site.Position;
                break;
            }
        }
        if (townHex is not { } target) return;

        Building? townBuilding = sim.BuildingAt(target);
        foreach (Squad squad in sim.Squads)
        {
            if (!squad.IsAlive ||
                squad.Owner != Owner ||
                squad.IsRouting ||
                squad.IsRetreating)
                continue;
            if (squad.Type == SquadType.Cavalry &&
                BracedPikemanNear(sim, target, sim.Balance.Ai.SearchRadius))
                continue;
            if (!TrySpend(5)) return;

            if (squad.Type == SquadType.Catapult && townBuilding is not null)
            {
                if (squad.FocusBuildingId == townBuilding.Id)
                    continue;
                sim.SubmitCommand(Commands.AttackBuilding(Owner, new[] { squad.Id }, townBuilding.Id));
                continue;
            }

            bool alreadyHeading = squad.IsMoving &&
                                  squad.Path.Count > 0 &&
                                  squad.Path[^1] == target;
            if (alreadyHeading) continue;
            if (!CanReachAndFeed(sim, squad, target, 0)) continue;
            sim.SubmitCommand(Commands.GroupMove(
                Owner, new[] { squad.Id }, target, SquadMoveMode.AttackMove));
        }
    }

    // ------------------------------------------------------------ helpers

    private bool BracedPikemanNear(Simulation sim, Hex hex, int radius)
    {
        foreach (Squad enemy in sim.Squads)
        {
            if (!enemy.IsAlive || enemy.Owner == Owner || enemy.Owner == Faction.Neutral) continue;
            if (!sim.IsBraced(enemy)) continue;
            if (enemy.Position.DistanceTo(hex) <= radius) return true;
        }
        return false;
    }

    private bool HasOutgoingShipment(Simulation sim, int extractorId)
    {
        foreach (Shipment shipment in sim.Shipments)
            if (shipment.Owner == Owner && shipment.Source.IsExtractor &&
                shipment.Source.ExtractorId == extractorId)
                return true;
        return false;
    }

    private bool HasIncomingShipment(Simulation sim, int buildingId)
    {
        foreach (Shipment shipment in sim.Shipments)
            if (shipment.Owner == Owner && shipment.DestinationBuildingId == buildingId)
                return true;
        return false;
    }

    private PathResult? CachedPath(Simulation sim, Hex from, Hex to, bool wagon) =>
        CachedPathCore(sim, from, to, wagon, banned: null);

    private PathResult? CachedWagonPathAvoiding(Simulation sim, Hex from, Hex to, HexEdge banned) =>
        CachedPathCore(sim, from, to, wagon: true, banned);

    private PathResult? CachedPathCore(Simulation sim, Hex from, Hex to, bool wagon, HexEdge? banned)
    {
        if (!ReferenceEquals(_pathSim, sim))
        {
            _pathSim = sim;
            _pathfinder = new HexPathfinder(sim.Map, sim.Balance, sim.Roads);
            _pathCache.Clear();
            _pathInsertion.Clear();
        }

        var key = new PathKey(
            from, to, wagon, sim.Roads.TopologyRevision,
            banned.HasValue,
            banned?.A ?? default,
            banned?.B ?? default);
        if (_pathCache.TryGetValue(key, out PathResult? cached))
            return cached;

        PathResult? result = banned is { } bannedEdge
            ? _pathfinder!.FindWagonPathAvoiding(from, to, bannedEdge)
            : wagon
                ? _pathfinder!.FindWagonPath(from, to)
                : _pathfinder!.FindPath(from, to);
        _pathCache[key] = result;
        _pathInsertion.Enqueue(key);
        while (_pathCache.Count > sim.Balance.Ai.PathCacheSize && _pathInsertion.Count > 0)
        {
            PathKey oldest = _pathInsertion.Dequeue();
            _pathCache.Remove(oldest);
        }
        return result;
    }

    private bool TrySpend(int ops)
    {
        if (ops <= 0) return OpsThisTick < simMaxOps;
        if (OpsThisTick + ops > simMaxOps) return false;
        OpsThisTick += ops;
        TotalOps += ops;
        if (OpsThisTick > MaxOpsObserved)
            MaxOpsObserved = OpsThisTick;
        return true;
    }

    // Set from the active rules at the start of each strategy via RunStrategy's
    // thread through ThreadStatic-free explicit field (single-threaded sim).
    private int simMaxOps = int.MaxValue;

    private int Jitter(Simulation sim)
    {
        int permille = sim.Balance.Ai.JitterPermille;
        return permille <= 0 ? 0 : _random.NextInt(0, permille + 1);
    }
}
