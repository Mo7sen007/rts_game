using System;
using System.Collections.Generic;

namespace BreadAndPowder.Sim;

/// <summary>
/// Deterministic opponent controller. It only ever calls the same public
/// commands a player can issue (build, road, shipment, recruit, guard, rally,
/// upgrade, drop), so it pays the same costs and follows the same rules.
///
/// Work is spread by cadence (strategy every few seconds) and bounded by an
/// operation budget counted in candidate/path operations — never wall-clock —
/// so decisions stay reproducible for a given seed. Step 1 covers economy,
/// roads, shipments, buildings, basic recruiting and guards; combat tactics,
/// raids and siege arrive in later steps.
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

    private readonly SimRandom _random;
    private long _nextStrategyTick;
    private int _roadCursor;
    private int _strategyPhase = -1;
    private Metrics _pendingMetrics;

    private Simulation? _pathSim;
    private HexPathfinder? _pathfinder;
    private readonly Dictionary<PathKey, PathResult?> _pathCache = new();
    private readonly Queue<PathKey> _pathInsertion = new();

    private readonly List<AiTaskScore> _lastTasks = new();
    private readonly List<AiTaskPlan> _plans = new();
    private readonly List<Shipment> _shipmentScratch = new();
    private readonly Dictionary<HexEdge, int> _edgeUseScratch = new();

    private readonly record struct PathKey(Hex From, Hex To, bool Wagon, long Revision);

    private sealed class AiTaskPlan
    {
        public AiTaskKind Kind;
        public int Score;
        public string Description = string.Empty;
        public int BuildingId;
        public int DestinationId;
        public int ExtractorId;
        public int ShipmentId;
        public int SquadId;
        public SquadType SquadType;
        public int SquadTypeValue = -1;
        public int Wagons = 1;
        public ShipmentPriority Priority = ShipmentPriority.Normal;
        public RouteEndpoint Source;
        public string BuildingKey = string.Empty;
        public Hex TargetHex;
        public bool HasTargetHex;
        public HexEdge Edge;
        public List<Hex>? Path;
    }

    private struct Metrics
    {
        public Building? Town;
        public int Timber;
        public int Warehouses;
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
                _strategyPhase = 3;
                break;
            case 3:
                GenerateRecruitTask(sim, metrics, weights);
                GenerateGuardTask(sim, metrics, weights);
                GenerateRallyTask(sim, metrics, weights);
                _strategyPhase = 4;
                break;
            default:
                _plans.Sort(ComparePlans);
                ExecutePlans(sim, metrics, rules);
                PublishSnapshot();
                _strategyPhase = -1;
                break;
        }
    }

    private Metrics ComputeMetrics(Simulation sim)
    {
        var metrics = new Metrics
        {
            Timber = sim.GetEconomy(Owner).Timber,
            NearestEnemyToTown = int.MaxValue,
        };

        foreach (Building building in sim.Buildings)
        {
            if (building.Owner != Owner) continue;
            if (building.Def.Key == "town" && building.IsComplete &&
                (metrics.Town is null || building.Id < metrics.Town.Id))
                metrics.Town = building;
            // Count warehouses under construction too, or the AI would pour
            // timber into duplicates while the first one is still building.
            if (building.Def.Key == "warehouse")
                metrics.Warehouses++;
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

        int expandBase = 400 +
                         metrics.MissingLinks * 300 +
                         metrics.LowStockCount * 250 +
                         (metrics.Warehouses < weights.TargetWarehouses ? 600 : 0) +
                         (metrics.Timber > 250 ? 200 : 0);
        int defendBase = 0;
        int threatReach = sim.Balance.Ai.ThreatRadius + 2;
        if (metrics.NearestEnemyToTown <= threatReach)
            defendBase += 1200 + (threatReach - metrics.NearestEnemyToTown) * 200;
        if (metrics.OwnHealth < metrics.EnemyHealth)
            defendBase += 500;
        if (metrics.Town is not null && metrics.Town.Health < metrics.Town.MaxHealth)
            defendBase += 400;

        AiStance chosen = weights.Defend * defendBase > weights.Expand * expandBase
            ? AiStance.Defend
            : AiStance.Expand;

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
                building.Def.Key == "town" &&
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
            int bestCost = int.MaxValue;
            foreach (Building dest in sim.Buildings)
            {
                if (dest.Owner != Owner || !dest.IsComplete) continue;
                if (dest.Def.Key is not ("town" or "warehouse")) continue;
                PathResult? path = CachedPath(sim, extractor.Position, dest.Position, wagon: true);
                if (path is null) continue;
                if (path.Cost < bestCost || (path.Cost == bestCost && bestDest is not null && dest.Id < bestDest.Id))
                {
                    bestCost = path.Cost;
                    bestDest = dest;
                }
            }
            if (bestDest is null) continue;

            if (!TrySpend(25)) return;
            ShipmentPreview? preview = sim.PreviewShipment(
                Owner, RouteEndpoint.FromExtractor(extractor.Id), bestDest.Id,
                Array.Empty<Hex>(), 1);
            if (preview is null || !preview.Legal) continue;

            int bufferPermille = extractor.Def.BufferCapacity <= 0
                ? 0
                : extractor.Buffer * 1000 / extractor.Def.BufferCapacity;
            int score = weights.Shipment * (600 + bufferPermille / 2) / 1000 -
                        preview.TravelTicks / 10 + Jitter(sim);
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
            int bestCost = int.MaxValue;
            foreach (Building source in sim.Buildings)
            {
                if (source.Owner != Owner ||
                    !source.IsComplete ||
                    source.Def.Key is not ("town" or "warehouse") ||
                    source.FoodStock <= 0 ||
                    source.Id == dest.Id)
                    continue;
                PathResult? path = CachedPath(sim, source.Position, dest.Position, wagon: true);
                if (path is null) continue;
                if (path.Cost < bestCost || (path.Cost == bestCost && bestSource is not null && source.Id < bestSource.Id))
                {
                    bestCost = path.Cost;
                    bestSource = source;
                }
            }
            if (bestSource is null) continue;

            int wagons = dest.Def.FoodStock > 0 && dest.FoodStock * 5 < dest.Def.FoodStock &&
                         sim.FreeWagons(Owner) >= 2
                ? 2
                : 1;
            if (!TrySpend(25)) return;
            ShipmentPreview? preview = sim.PreviewShipment(
                Owner, RouteEndpoint.FromBuilding(bestSource.Id), dest.Id,
                Array.Empty<Hex>(), wagons);
            if (preview is null || !preview.Legal) continue;

            int deficit = dest.Def.FoodStock <= 0
                ? 0
                : 1000 - dest.FoodStock * 1000 / dest.Def.FoodStock;
            int score = weights.Shipment * (600 + deficit / 2) / 1000 -
                        preview.TravelTicks / 10 + Jitter(sim);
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
    }

    // ------------------------------------------------------------ road tasks

    private void GenerateRoadTasks(Simulation sim, Metrics metrics, AiProfileWeights weights)
    {
        // Repairs for destroyed segments on our own committed routes.
        foreach (RoadSegment segment in sim.Roads.Segments.Values)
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

    private void GenerateBuildingTasks(Simulation sim, Metrics metrics, AiProfileWeights weights)
    {
        if (metrics.Town is null) return;

        string? key = null;
        if (metrics.Warehouses < weights.TargetWarehouses)
            key = "warehouse";
        else if (!HasAnyWorkshop(sim))
            key = "siege_workshop";

        if (key is not null)
        {
            if (TrySpend(40) && TryFindBuildingSite(sim, metrics.Town, key, out Hex site, out int siteScore))
            {
                BuildingDef def = sim.Balance.Buildings[key];
                int score = weights.BuildBuilding * 1500 / 1000 - def.TimberCost * 10 - siteScore + Jitter(sim);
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

    private bool TryFindBuildingSite(
        Simulation sim,
        Building town,
        string key,
        out Hex bestHex,
        out int bestScore)
    {
        bestHex = default;
        bestScore = int.MaxValue;
        var candidates = new List<(Hex Hex, int Score)>();

        for (int dq = -7; dq <= 7; dq++)
        for (int dr = -7; dr <= 7; dr++)
        {
            var hex = new Hex(town.Position.Q + dq, town.Position.R + dr);
            if (hex.DistanceTo(town.Position) > 7) continue;
            if (!TrySpend(1)) break;
            if (!sim.Map.Contains(hex) || !sim.Map.IsPassable(hex)) continue;
            if (sim.BuildingAt(hex) is not null) continue;
            if (sim.Map.SiteAt(hex) is not null) continue;
            if (sim.ExtractorAt(hex) is not null) continue;
            bool squadThere = false;
            foreach (Squad other in sim.Squads)
                if (other.IsAlive && other.Position == hex) { squadThere = true; break; }
            if (squadThere) continue;

            int score = hex.DistanceTo(town.Position) * 10;
            foreach (Extractor extractor in sim.Extractors)
            {
                if (extractor.Owner != Owner) continue;
                score += Math.Min(20, hex.DistanceTo(extractor.Position)) * 2;
            }

            TerrainDef? terrain = sim.Map.TerrainAt(hex);
            score += terrain?.Code switch
            {
                'G' => 0,
                'H' => 5,
                'F' => 15,
                'S' => 25,
                'M' => 40,
                _ => 50,
            };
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
            BuildPreview? preview = sim.PreviewBuilding(key, candidates[i].Hex, Owner);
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

    // ------------------------------------------------------------ guard task

    private void GenerateGuardTask(Simulation sim, Metrics metrics, AiProfileWeights weights)
    {
        _edgeUseScratch.Clear();
        foreach (Shipment shipment in sim.Shipments)
        {
            if (shipment.Owner != Owner) continue;
            foreach (HexEdge edge in shipment.CommittedRoadEdges)
            {
                _edgeUseScratch.TryGetValue(edge, out int used);
                _edgeUseScratch[edge] = used + 1;
            }
        }

        HexEdge? bestEdge = null;
        int bestValue = int.MinValue;
        foreach ((HexEdge edge, int used) in _edgeUseScratch)
        {
            if (!TrySpend(1)) return;
            if (!sim.Roads.HasActiveRoad(edge)) continue;
            if (sim.IsEdgeGuarded(edge)) continue;

            int value = used * 1000;
            if (!sim.Map.IsPassable(edge.A) || !sim.Map.IsPassable(edge.B))
                value += 2000; // bridges are critical
            if (value > bestValue)
            {
                bestValue = value;
                bestEdge = edge;
            }
        }
        if (bestEdge is null) return;

        Squad? bestSquad = null;
        int bestDistance = int.MaxValue;
        foreach (Squad squad in sim.Squads)
        {
            if (!squad.IsAlive ||
                squad.Owner != Owner ||
                squad.IsRouting ||
                squad.IsGuarding)
                continue;

            // Keep the last town defender home when the town is threatened.
            if (metrics.Town is not null &&
                metrics.NearestEnemyToTown <= sim.Balance.Ai.ThreatRadius + 2 &&
                squad.Position.DistanceTo(metrics.Town.Position) <= 2)
                continue;

            int distance = Math.Min(
                squad.Position.DistanceTo(bestEdge.Value.A),
                squad.Position.DistanceTo(bestEdge.Value.B));
            if (distance < bestDistance ||
                (distance == bestDistance && bestSquad is not null && squad.Id < bestSquad.Id))
            {
                bestDistance = distance;
                bestSquad = squad;
            }
        }
        if (bestSquad is null) return;

        int score = weights.Guard * (1000 + bestValue / 10 - bestDistance * 25) / 1000 + Jitter(sim);
        _plans.Add(new AiTaskPlan
        {
            Kind = AiTaskKind.Guard,
            Score = score,
            Description = $"Guard road {bestEdge.Value.A} - {bestEdge.Value.B}",
            SquadId = bestSquad.Id,
            Edge = bestEdge.Value,
            TargetHex = bestEdge.Value.B,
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
        foreach (AiTaskPlan plan in _plans)
        {
            if (plan.Score <= 0) continue;
            if (!TrySpend(10)) break;

            bool ok = plan.Kind switch
            {
                AiTaskKind.Shipment => sim.TryCreateShipment(
                    Owner, plan.Source, plan.DestinationId, plan.Wagons, plan.Priority,
                    CutPolicy.Detour, Array.Empty<Hex>(), out _, out _),
                AiTaskKind.BuildRoad => ExecuteRoad(sim, plan, critical: false),
                AiTaskKind.RepairRoad => ExecuteRoad(sim, plan, critical: true),
                AiTaskKind.BuildBuilding => ExecuteBuilding(sim, plan, rules),
                AiTaskKind.UpgradeBuilding => sim.TryStartUpgrade(plan.BuildingId, Owner, out _),
                AiTaskKind.Recruit => ExecuteRecruit(sim, plan, metrics, rules),
                AiTaskKind.Guard => sim.IssueGuardOrder(new[] { plan.SquadId }, plan.Edge, Owner),
                AiTaskKind.Rally => sim.SetRallyPoint(plan.BuildingId, plan.TargetHex, Owner),
                _ => false,
            };
            if (!ok) FailedCommands++;
        }
    }

    private bool ExecuteRoad(Simulation sim, AiTaskPlan plan, bool critical)
    {
        if (plan.Path is null) return false;
        if (HasActiveOwnRoadProject(sim)) return false;

        RoadPreview preview = sim.PreviewRoad(Owner, plan.Path);
        if (!preview.Legal) return false;

        int reserve = critical ? sim.Balance.Ai.TimberReserve / 2 : sim.Balance.Ai.TimberReserve;
        int timber = sim.GetEconomy(Owner).Timber;
        if (timber - preview.TotalCost < reserve && plan.Score < 8000) return false;

        return sim.TryBuildRoad(Owner, plan.Path, out _, out _);
    }

    private bool ExecuteBuilding(Simulation sim, AiTaskPlan plan, AiRules rules)
    {
        if (!sim.Balance.Buildings.TryGetValue(plan.BuildingKey, out BuildingDef? def))
            return false;
        int timber = sim.GetEconomy(Owner).Timber;
        if (timber - def.TimberCost < rules.TimberReserve && plan.Score < 8000)
            return false;
        return sim.TryPlaceBuilding(plan.BuildingKey, plan.TargetHex, Owner, out _, out _);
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
        return sim.TryEnqueueRecruit(plan.BuildingId, plan.SquadType, Owner, out _);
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
                plan.SquadId,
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

    // ------------------------------------------------------------ helpers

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

    private PathResult? CachedPath(Simulation sim, Hex from, Hex to, bool wagon)
    {
        if (!ReferenceEquals(_pathSim, sim))
        {
            _pathSim = sim;
            _pathfinder = new HexPathfinder(sim.Map, sim.Balance, sim.Roads);
            _pathCache.Clear();
            _pathInsertion.Clear();
        }

        var key = new PathKey(from, to, wagon, sim.Roads.Revision);
        if (_pathCache.TryGetValue(key, out PathResult? cached))
            return cached;

        PathResult? result = wagon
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
