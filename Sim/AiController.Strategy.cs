using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using BreadAndPowder.Protocol;

namespace BreadAndPowder.Sim;

public sealed partial class AiController
{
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
            if (building.Def.IsWarehouseTier)
                metrics.Warehouses++;
            if (building.Def.IsDepotTier)
                metrics.Depots++;
            if (building.IsComplete && building.Def.IsSiegeWorkshop)
                metrics.HasWorkshop = true;
            if (building.IsComplete &&
                building.Def.IsSupplyBuilding &&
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
                if (!building.Def.IsSupplyBuilding) continue;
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
                if (!dest.Def.CanReceiveExtractorShipment) continue;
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
            if (!dest.Def.IsSupplyBuilding) continue;
            if (HasIncomingShipment(sim, dest.Id)) continue;
            if (!TrySpend(15)) return;

            Building? bestSource = null;
            PathResult? bestPath = null;
            int bestCost = int.MaxValue;
            foreach (Building source in sim.Buildings)
            {
                if (source.Owner != Owner ||
                    !source.IsComplete ||
                    !source.Def.CanSourceBuildingShipment ||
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
        int roadStepTicks = MovementCosts.WagonRoadStepTicks(sim.Balance);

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
                    !building.Def.IsDepot)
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
            if (building.Owner == Owner && building.Def.IsSiegeWorkshop)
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
}
