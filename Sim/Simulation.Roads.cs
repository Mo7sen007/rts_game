using BreadAndPowder.Protocol;
using System;
using System.Diagnostics;
using System.Linq;

namespace BreadAndPowder.Sim;

public sealed partial class Simulation
{
    // ------------------------------------------------------------ road works

    private bool IsBridgeEdge(HexEdge edge) =>
        !Map.IsPassable(edge.A) || !Map.IsPassable(edge.B);

    private int RoadStepPrice(Hex entered, bool bridge)
    {
        if (bridge) return Balance.Road.BridgeCost;
        TerrainDef? terrain = Map.TerrainAt(entered);
        return terrain is null ? 0 : Balance.Road.TerrainCost(terrain.Code);
    }

    private RoadPlanStep PlanRoadStep(Faction owner, Hex from, Hex to, HexEdge edge)
    {
        if (Roads.HasStaticRoad(edge.A, edge.B))
            return new RoadPlanStep(from, to, RoadWorkKind.Skip, RoadKind.Road, 0, 0);

        RoadSegment? existing = Roads.SegmentAt(edge);
        if (existing is not null && existing.State != RoadSegmentState.Destroyed)
        {
            // Already active or already being built: nothing to pay.
            return new RoadPlanStep(from, to, RoadWorkKind.Skip, existing.Kind, 0, 0);
        }

        bool bridge = !Map.IsPassable(from) || !Map.IsPassable(to);
        RoadKind kind = bridge ? RoadKind.Bridge : RoadKind.Road;
        // Price is by the hex being entered: entering water is a bridge span (30);
        // leaving water onto land costs the land terrain's price.
        int price = RoadStepPrice(to, !Map.IsPassable(to));

        if (existing is not null && existing.State == RoadSegmentState.Destroyed && existing.Owner == owner)
        {
            int repairCost = (int)((long)existing.BuildCost * Balance.Road.RepairCostPermille / 1000);
            return new RoadPlanStep(from, to, RoadWorkKind.Repair, existing.Kind, repairCost, Balance.Road.RepairTicksPerSegment);
        }

        return new RoadPlanStep(from, to, RoadWorkKind.Build, kind, price, Balance.Road.BuildTicksPerSegment);
    }

    /// <summary>
    /// Describes what dragging a road along <paramref name="path"/> would build
    /// or repair. Cost is per segment by the hex being entered; a bridge costs
    /// the bridge price when either endpoint is water. Destroyed own segments
    /// are repaired at a fraction of their original build cost.
    /// </summary>
    public RoadPreview PreviewRoad(Faction owner, IReadOnlyList<Hex> path)
    {
        var steps = new List<RoadPlanStep>();
        RoadRejection rejection = RoadRejection.None;

        if (path.Count < 2)
        {
            rejection = RoadRejection.TooShort;
        }
        else
        {
            foreach (Hex hex in path)
            {
                if (!Map.Contains(hex))
                {
                    rejection = RoadRejection.OutOfBounds;
                    break;
                }
            }

            if (rejection == RoadRejection.None)
            {
                for (int i = 1; i < path.Count; i++)
                {
                    if (path[i - 1].DistanceTo(path[i]) != 1)
                    {
                        rejection = RoadRejection.InvalidStep;
                        break;
                    }
                }
            }
        }

        int totalCost = 0;
        int totalTicks = 0;
        int work = 0;
        int repairs = 0;

        if (rejection == RoadRejection.None)
        {
            for (int i = 1; i < path.Count; i++)
            {
                Hex from = path[i - 1];
                Hex to = path[i];
                RoadPlanStep step = PlanRoadStep(owner, from, to, new HexEdge(from, to));
                steps.Add(step);
                totalCost += step.Cost;
                totalTicks += step.Ticks;
                if (step.Kind != RoadWorkKind.Skip)
                {
                    work++;
                    if (step.Kind == RoadWorkKind.Repair) repairs++;
                }
            }

            if (work == 0)
                rejection = RoadRejection.NothingToBuild;
            else if (GetEconomy(owner).Timber < totalCost)
                rejection = RoadRejection.NotEnoughTimber;
        }

        return new RoadPreview(
            owner,
            path.ToArray(),
            steps,
            totalCost,
            totalTicks,
            work,
            repairs,
            rejection == RoadRejection.None,
            rejection);
    }

    internal bool TryBuildRoad(
        Faction owner,
        IReadOnlyList<Hex> path,
        out RoadProject? project,
        out RoadRejection rejection)
    {
        project = null;
        RoadPreview preview = PreviewRoad(owner, path);
        if (!preview.Legal)
        {
            rejection = preview.Rejection;
            return false;
        }

        if (!GetEconomy(owner).TrySpendTimber(preview.TotalCost))
        {
            rejection = RoadRejection.NotEnoughTimber;
            return false;
        }

        var items = new List<RoadWorkItem>();
        foreach (RoadPlanStep step in preview.Steps)
        {
            if (step.Kind == RoadWorkKind.Skip) continue;
            items.Add(new RoadWorkItem(step.Edge, step.Kind, step.Cost, step.Ticks));
        }

        project = new RoadProject(_nextRoadProjectId++, owner, items, preview.TotalCost);
        Roads.AddProject(project);

        bool topologyChanged = false;
        foreach (RoadWorkItem item in items)
        {
            bool bridge = IsBridgeEdge(item.Edge);
            RoadKind kind = bridge ? RoadKind.Bridge : RoadKind.Road;
            int sabotageTicks = bridge ? Balance.Road.BridgeSabotageTicks : Balance.Road.SabotageTicks;

            if (item.Kind == RoadWorkKind.Repair)
            {
                RoadSegment segment = Roads.SegmentAt(item.Edge)!;
                segment.State = RoadSegmentState.UnderConstruction;
                segment.IsRepair = true;
                segment.IsCurrentWork = false;
                segment.BuildTicksTotal = item.Ticks;
                segment.BuildTicksRemaining = item.Ticks;
                segment.SabotageProgress = 0;
                topologyChanged = true;
                _routeAffectingRoadEdges.Add(item.Edge);
            }
            else
            {
                var segment = new RoadSegment(item.Edge, owner, kind, item.Cost, sabotageTicks)
                {
                    State = RoadSegmentState.UnderConstruction,
                    IsRepair = false,
                    BuildTicksTotal = item.Ticks,
                    BuildTicksRemaining = item.Ticks,
                };
                Roads.Put(segment);
            }
        }

        if (topologyChanged)
            Roads.TouchTopology();
        MarkCurrentWork(project);
        rejection = RoadRejection.None;
        return true;
    }

    private void MarkCurrentWork(RoadProject project)
    {
        if (project.IsComplete) return;
        RoadSegment? segment = Roads.SegmentAt(project.Items[project.CurrentIndex].Edge);
        if (segment is not null) segment.IsCurrentWork = true;
    }

    /// <summary>True when an alive hostile squad is within <paramref name="radius"/> of either endpoint.</summary>
    private bool IsEnemyNearEdge(Faction owner, HexEdge edge, int radius)
    {
        foreach (Squad squad in _squads)
        {
            if (!squad.IsAlive || squad.Owner == owner || squad.Owner == Faction.Neutral) continue;
            if (squad.Position.DistanceTo(edge.A) <= radius ||
                squad.Position.DistanceTo(edge.B) <= radius)
                return true;
        }
        return false;
    }

    private bool TickRoadProjects()
    {
        bool changed = false;

        foreach (RoadProject project in Roads.Projects)
        {
            while (!project.IsComplete)
            {
                RoadWorkItem item = project.Items[project.CurrentIndex];
                RoadSegment? segment = Roads.SegmentAt(item.Edge);
                if (segment is null ||
                    segment.State != RoadSegmentState.UnderConstruction ||
                    segment.Owner != project.Owner)
                {
                    project.CurrentIndex++;
                    continue;
                }

                if (!segment.IsCurrentWork) segment.IsCurrentWork = true;

                // Repairs pause while any enemy squad is near the segment.
                if (segment.IsRepair && IsEnemyNearEdge(project.Owner, item.Edge, Balance.Road.GuardRadius))
                    break;

                segment.BuildTicksRemaining--;
                if (segment.BuildTicksRemaining > 0)
                    break;

                segment.BuildTicksRemaining = 0;
                segment.State = RoadSegmentState.Active;
                segment.IsCurrentWork = false;
                segment.IsRepair = false;
                segment.SabotageProgress = 0;
                Roads.TouchTopology();
                _newRoadEdgesThisStep.Add(item.Edge);
                _routeAffectingRoadEdges.Add(item.Edge);
                changed = true;

                project.CurrentIndex++;
                if (project.IsComplete)
                {
                    Hex position = Map.IsPassable(item.Edge.A) ? item.Edge.A : item.Edge.B;
                    Emit(SimEventKind.RoadCompleted, project.Owner, "road", position);
                }
                else
                {
                    MarkCurrentWork(project);
                }
                break;
            }
        }

        return changed;
    }

    // ------------------------------------------------------------ sabotage

    private bool TickSabotage()
    {
        bool changed = false;
        if (Roads.Segments.Count == 0) return false;

        if (_sortedRoadRevision != Roads.Revision)
        {
            _sortedRoadScratch.Clear();
            _sortedRoadScratch.AddRange(Roads.Segments.Values);
            _sortedRoadScratch.Sort(static (a, b) =>
            {
                int byA = a.Edge.A.CompareTo(b.Edge.A);
                return byA != 0 ? byA : a.Edge.B.CompareTo(b.Edge.B);
            });
            _sortedRoadRevision = Roads.Revision;
        }

        foreach (RoadSegment segment in _sortedRoadScratch)
        {
            if (segment.State != RoadSegmentState.Active) continue;
            if (segment.Owner == Faction.Neutral) continue;

            Faction? attacker = null;
            foreach (Squad squad in _squads)
            {
                if (!squad.IsAlive || squad.Owner == segment.Owner ||
                    squad.Owner == Faction.Neutral)
                    continue;
                if (squad.Position == segment.Edge.A || squad.Position == segment.Edge.B)
                {
                    attacker = squad.Owner;
                    break;
                }
            }

            if (attacker is null)
            {
                segment.SabotageProgress = 0;
                continue;
            }

            segment.SabotageProgress++;
            if (segment.SabotageProgress < segment.SabotageTicks)
                continue;

            // Roads are captured, not destroyed automatically. Wrecking a
            // road is a deliberate player command (see IssueDestroyRoad).
            Faction oldOwner = segment.Owner;
            segment.Owner = attacker.Value;
            segment.SabotageProgress = 0;
            segment.IsCurrentWork = false;
            segment.IsRepair = false;
            segment.BuildTicksRemaining = 0;
            Roads.Touch();
            changed = true;

            Hex at = Map.IsPassable(segment.Edge.A) ? segment.Edge.A : segment.Edge.B;
            Emit(SimEventKind.RoadCaptured, attacker.Value, "road", at);
            if (oldOwner == Faction.Player)
            {
                var (col, row) = at.ToOddROffset();
                AddAlert(AlertKind.RoadCaptured, $"Road captured near ({col},{row})", at);
            }
        }

        return changed;
    }

    /// <summary>
    /// Deliberately destroys an active dynamic road segment. Roads are never
    /// wrecked automatically; players can capture and use them instead.
    /// </summary>
    internal bool IssueDestroyRoad(Faction owner, HexEdge edge)
    {
        RoadSegment? segment = Roads.SegmentAt(edge);
        if (segment is null || segment.State != RoadSegmentState.Active)
            return false;

        Faction oldOwner = segment.Owner;
        segment.State = RoadSegmentState.Destroyed;
        segment.SabotageProgress = 0;
        segment.IsCurrentWork = false;
        segment.IsRepair = false;
        segment.BuildTicksRemaining = 0;
        Roads.TouchTopology();
        _routeAffectingRoadEdges.Add(edge);

        Hex at = Map.IsPassable(edge.A) ? edge.A : edge.B;
        Emit(SimEventKind.RoadDestroyed, owner, "road", at);
        if (oldOwner == Faction.Player)
        {
            var (col, row) = at.ToOddROffset();
            AddAlert(AlertKind.RoadDestroyed, $"Road destroyed near ({col},{row})", at);
        }
        return true;
    }


    // ------------------------------------------------------------ buildings

    /// <summary>
    /// Describes placing a building without changing state. Returns null for an
    /// unknown building type. The preview field assumes full stock and previews
    /// as unlinked: a new building needs an incoming shipment before it links.
    /// </summary>
    public BuildPreview? PreviewBuilding(
        string defKey,
        Hex target,
        Faction owner,
        bool includeField = true)
    {
        if (string.IsNullOrWhiteSpace(defKey)) return null;
        string key = defKey.Trim().ToLowerInvariant();
        if (!Balance.Buildings.TryGetValue(key, out BuildingDef? def))
            return null;

        BuildRejection rejection = ValidateBuildPlacement(def, target, owner);
        bool linked = false;
        HashSet<Hex> field = new();

        // AI site scoring only needs legality; field preview requires a
        // Dijkstra pass per candidate and was a visible strategy-tick spike.
        if (includeField && Map.IsPassable(target))
        {
            (linked, field) = Supply.Preview(def, target, owner, def.FoodStock);
        }

        return new BuildPreview(
            def,
            target,
            owner,
            rejection == BuildRejection.None,
            rejection,
            linked,
            field);
    }

    internal bool TryPlaceBuilding(
        string defKey,
        Hex target,
        Faction owner,
        out Building? building,
        out BuildRejection rejection)
    {
        building = null;
        BuildPreview? preview = PreviewBuilding(defKey, target, owner);
        if (preview is null)
        {
            rejection = BuildRejection.UnknownType;
            return false;
        }

        if (!preview.Legal)
        {
            rejection = preview.Rejection;
            return false;
        }

        if (!GetEconomy(owner).TrySpendTimber(preview.TimberCost))
        {
            rejection = BuildRejection.NotEnoughTimber;
            return false;
        }

        building = new Building(
            _nextBuildingId++,
            preview.Def,
            owner,
            target,
            complete: false);
        AddBuilding(building);
        RefreshLogistics(networkChanged: false, emitAlerts: false);
        rejection = BuildRejection.None;
        return true;
    }

    // ------------------------------------------------------------ extractors

    /// <summary>
    /// Describes placing a farm (grass only) or logging post (forest only)
    /// without changing state. Returns null for an unknown extractor type.
    /// </summary>
    public ExtractorPreview? PreviewExtractor(string key, Hex target, Faction owner)
    {
        ExtractorDef? def = ResolveExtractorDef(key);
        if (def is null) return null;

        BuildRejection rejection = ValidateExtractorPlacement(def, target, owner);
        return new ExtractorPreview(def, target, owner, rejection == BuildRejection.None, rejection);
    }

    internal bool TryPlaceExtractor(
        string key,
        Hex target,
        Faction owner,
        out Extractor? extractor,
        out BuildRejection rejection)
    {
        extractor = null;
        ExtractorPreview? preview = PreviewExtractor(key, target, owner);
        if (preview is null)
        {
            rejection = BuildRejection.UnknownType;
            return false;
        }

        if (!preview.Legal)
        {
            rejection = preview.Rejection;
            return false;
        }

        if (!GetEconomy(owner).TrySpendTimber(preview.TimberCost))
        {
            rejection = BuildRejection.NotEnoughTimber;
            return false;
        }

        MapSite? deposit = Map.SiteAt(target);
        int reserve = deposit is { Kind: MapSiteKind.IronDeposit } ? deposit.Reserve : -1;
        extractor = new Extractor(
            _nextExtractorId++, preview.Def, owner, target,
            complete: false, reserve: reserve);
        _extractors.Add(extractor);
        _extractorsById.Add(extractor.Id, extractor);
        _extractorsByHex.Add(extractor.Position, extractor);
        RefreshLogistics(networkChanged: false, emitAlerts: false);
        rejection = BuildRejection.None;
        return true;
    }

    private ExtractorDef? ResolveExtractorDef(string? key)
    {
        string normalized = (key ?? string.Empty).Trim().ToLowerInvariant();
        string resolved = normalized switch
        {
            "farm" => "farm",
            "lumber" or "lumber_camp" or "lumber_camp" or "logging_post" or "logging" => "lumber",
            "iron" or "iron_mine" or "mine" => "iron",
            _ => normalized,
        };
        return Balance.Extractors.TryGetValue(resolved, out ExtractorDef? def) ? def : null;
    }

    private BuildRejection ValidateExtractorPlacement(
        ExtractorDef def,
        Hex target,
        Faction owner)
    {
        if (!Map.Contains(target)) return BuildRejection.OutOfBounds;
        TerrainDef? terrain = Map.TerrainAt(target);
        if (terrain is null || !terrain.Passable) return BuildRejection.Impassable;

        MapSite? site = Map.SiteAt(target);
        if (def.Resource == ResourceType.Iron)
        {
            // Iron mines can only be built on a neutral iron vein, and the
            // vein hex itself is the valid building site.
            if (site is null || site.Kind != MapSiteKind.IronDeposit)
                return BuildRejection.TerrainMismatch;
        }
        else
        {
            bool terrainOk = def.Resource == ResourceType.Food
                ? terrain.Code == 'G'   // farms only on grass
                : terrain.Code == 'F';  // logging posts only in forest
            if (!terrainOk) return BuildRejection.TerrainMismatch;
        }

        if (BuildingAt(target) is not null) return BuildRejection.OccupiedByBuilding;
        if (def.Resource != ResourceType.Iron && site is not null)
            return BuildRejection.OccupiedBySite;
        if (ExtractorAt(target) is not null) return BuildRejection.OccupiedBySite;
        if (_dropWagons.Any(d => d.Target == target)) return BuildRejection.PendingDrop;
        if (_squads.Any(s => s.IsAlive && s.Position == target)) return BuildRejection.OccupiedBySquad;

        // Farms and logging posts claim their hex and all six neighbours:
        // no other farm/logging post may be placed within one hex.
        if (def.Resource is ResourceType.Food or ResourceType.Timber)
        {
            foreach (Extractor extractor in _extractors)
            {
                if (extractor.Def.Resource is not (ResourceType.Food or ResourceType.Timber))
                    continue;
                if (extractor.Position.DistanceTo(target) <= 1)
                    return BuildRejection.TooCloseToExtractor;
            }
        }

        if (!GetEconomy(owner).CanAfford(def.TimberCost)) return BuildRejection.NotEnoughTimber;
        return BuildRejection.None;
    }

    private BuildRejection ValidateBuildPlacement(
        BuildingDef def,
        Hex target,
        Faction owner)
    {
        if (!def.Buildable) return BuildRejection.NotBuildable;
        if (!Map.Contains(target)) return BuildRejection.OutOfBounds;
        if (!Map.IsPassable(target)) return BuildRejection.Impassable;
        if (BuildingAt(target) is not null) return BuildRejection.OccupiedByBuilding;
        if (Map.SiteAt(target) is not null) return BuildRejection.OccupiedBySite;
        if (ExtractorAt(target) is not null) return BuildRejection.OccupiedBySite;
        if (_dropWagons.Any(d => d.Target == target)) return BuildRejection.PendingDrop;
        if (_squads.Any(s => s.IsAlive && s.Position == target)) return BuildRejection.OccupiedBySquad;
        if (def.RequiresWarehouse && !HasCompletedWorkshopRequirement(owner))
            return BuildRejection.RequiresWarehouse;
        if (!GetEconomy(owner).CanAfford(def.TimberCost)) return BuildRejection.NotEnoughTimber;
        return BuildRejection.None;
    }

    private bool HasCompletedWorkshopRequirement(Faction owner)
    {
        foreach (Building building in _buildings)
        {
            if (building.Owner == owner &&
                building.IsComplete &&
                building.Def.IsWarehouse)
                return true;
        }
        return false;
    }

    private void AddBuilding(Building building)
    {
        _buildings.Add(building);
        _buildingsById.Add(building.Id, building);
        _buildingsByHex.Add(building.Position, building);
        building.LowStockArmed = building.IsComplete &&
            (long)building.FoodStock * 1000 >
            (long)building.Def.FoodStock * Balance.Alerts.StockRearmPermille;
    }

    private List<Hex> BuildCandidates(Hex target, int radius)
    {
        var result = new List<Hex>();
        for (int dq = -radius; dq <= radius; dq++)
        for (int dr = -radius; dr <= radius; dr++)
        {
            var candidate = new Hex(target.Q + dq, target.R + dr);
            if (candidate.DistanceTo(target) > radius) continue;
            if (Map.IsPassable(candidate)) result.Add(candidate);
        }

        result.Sort((a, b) =>
        {
            int distance = a.DistanceTo(target).CompareTo(b.DistanceTo(target));
            if (distance != 0) return distance;
            int q = a.Q.CompareTo(b.Q);
            return q != 0 ? q : a.R.CompareTo(b.R);
        });
        return result;
    }
}
