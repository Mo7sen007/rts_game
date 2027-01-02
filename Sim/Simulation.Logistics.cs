using BreadAndPowder.Protocol;
using System;
using System.Diagnostics;
using System.Linq;

namespace BreadAndPowder.Sim;

public sealed partial class Simulation
{
    // ------------------------------------------------------------ shipments

    private IReadOnlyList<Shipment> ShipmentsInUpdateOrder()
    {
        if (_shipmentOrderDirty)
        {
            _shipmentOrderCache.Clear();
            _shipmentOrderCache.AddRange(_shipments);
            _shipmentOrderCache.Sort(static (a, b) =>
            {
                int byPriority = ((int)b.Priority).CompareTo((int)a.Priority);
                return byPriority != 0 ? byPriority : a.Id.CompareTo(b.Id);
            });
            _shipmentOrderDirty = false;
        }
        return _shipmentOrderCache;
    }

    private ShipmentRejection ValidateEndpoints(
        Faction owner,
        RouteEndpoint source,
        int destinationBuildingId,
        out Building? destination,
        out Extractor? extractor,
        out Building? sourceBuilding)
    {
        destination = null;
        extractor = null;
        sourceBuilding = null;

        if (source.IsExtractor)
        {
            extractor = GetExtractor(source.ExtractorId);
            if (extractor is null) return ShipmentRejection.UnknownSource;
        }
        else if (source.BuildingId > 0)
        {
            sourceBuilding = GetBuilding(source.BuildingId);
            if (sourceBuilding is null) return ShipmentRejection.UnknownSource;
        }
        else
        {
            return ShipmentRejection.UnknownSource;
        }

        destination = GetBuilding(destinationBuildingId);
        if (destination is null) return ShipmentRejection.UnknownDestination;

        if (source.IsExtractor)
        {
            if (extractor!.Owner != owner) return ShipmentRejection.WrongOwner;
        }
        else
        {
            if (sourceBuilding!.Owner != owner) return ShipmentRejection.WrongOwner;
            if (!sourceBuilding.IsComplete || !sourceBuilding.Def.CanSourceBuildingShipment)
                return ShipmentRejection.SourceNotUsable;
        }

        if (destination.Owner != owner) return ShipmentRejection.WrongOwner;
        if (!destination.Def.CanReceiveBuildingShipment)
            return ShipmentRejection.DestinationNotUsable;

        if (source.IsExtractor)
        {
            if (!destination.Def.CanReceiveExtractorShipment)
                return ShipmentRejection.DestinationNotUsable;
        }
        else
        {
            if (destination.Id == source.BuildingId)
                return ShipmentRejection.SameEndpoint;
        }

        return ShipmentRejection.None;
    }

    public bool IsValidShipmentSource(Faction owner, RouteEndpoint source)
    {
        if (source.IsExtractor)
        {
            Extractor? extractor = GetExtractor(source.ExtractorId);
            return extractor is not null && extractor.Owner == owner;
        }
        Building? building = GetBuilding(source.BuildingId);
        return building is not null &&
               building.Owner == owner &&
               building.IsComplete &&
               building.Def.CanSourceBuildingShipment;
    }

    public bool IsValidShipmentDestination(Faction owner, RouteEndpoint source, Building destination)
    {
        if (destination.Owner != owner) return false;
        if (!destination.Def.CanReceiveBuildingShipment) return false;
        if (source.IsExtractor)
            return destination.Def.CanReceiveExtractorShipment;
        return destination.Id != source.BuildingId;
    }

    /// <summary>All currently valid shipment sources for a faction, in spawn order.</summary>
    public IReadOnlyList<RouteEndpoint> ValidShipmentSources(Faction owner)
    {
        var result = new List<RouteEndpoint>();
        foreach (Extractor extractor in _extractors)
        {
            if (IsValidShipmentSource(owner, RouteEndpoint.FromExtractor(extractor.Id)))
                result.Add(RouteEndpoint.FromExtractor(extractor.Id));
        }
        foreach (Building building in _buildings)
        {
            if (IsValidShipmentSource(owner, RouteEndpoint.FromBuilding(building.Id)))
                result.Add(RouteEndpoint.FromBuilding(building.Id));
        }
        return result;
    }

    /// <summary>All currently valid destinations for a shipment source, in spawn order.</summary>
    public IReadOnlyList<Building> ValidShipmentDestinations(Faction owner, RouteEndpoint source)
    {
        var result = new List<Building>();
        foreach (Building building in _buildings)
        {
            if (IsValidShipmentDestination(owner, source, building))
                result.Add(building);
        }
        return result;
    }

    /// <summary>
    /// Describes a new or edited shipment: the fastest path through the given
    /// waypoints, its one-way ETA and whether wagons/pool allow it right now.
    /// </summary>
    public ShipmentPreview? PreviewShipment(
        Faction owner,
        RouteEndpoint source,
        int destinationBuildingId,
        IReadOnlyList<Hex> waypoints,
        int wagons,
        int editingShipmentId = 0)
    {
        ShipmentRejection rejection = ValidateEndpoints(
            owner, source, destinationBuildingId,
            out Building? destination, out Extractor? extractor, out Building? sourceBuilding);

        if (rejection is ShipmentRejection.UnknownSource or ShipmentRejection.UnknownDestination)
            return null;

        Hex sourcePosition;
        string sourceLabel;
        ResourceType cargoType;
        if (source.IsExtractor)
        {
            sourcePosition = extractor!.Position;
            sourceLabel = extractor.Def.Name;
            cargoType = extractor.Def.Resource;
        }
        else
        {
            sourcePosition = sourceBuilding!.Position;
            sourceLabel = sourceBuilding.Def.Name;
            cargoType = ResourceType.Food;
        }

        Hex destinationPosition = destination!.Position;
        var path = new List<Hex>();
        int pathCost = 0;

        if (rejection == ShipmentRejection.None)
        {
            foreach (Hex waypoint in waypoints)
            {
                if (!Map.Contains(waypoint))
                {
                    rejection = ShipmentRejection.InvalidWaypoint;
                    break;
                }
            }
        }

        if (rejection == ShipmentRejection.None)
        {
            var stops = new List<Hex> { sourcePosition };
            stops.AddRange(waypoints);
            stops.Add(destinationPosition);
            PathResult? via = FindCachedPathVia(stops, wagon: true);
            if (via is null)
            {
                rejection = ShipmentRejection.NoPath;
            }
            else
            {
                path.AddRange(via.Path);
                pathCost = via.Cost;
            }
        }

        if (rejection == ShipmentRejection.None)
        {
            if (wagons < Balance.Routes.MinWagonsPerRoute || wagons > Balance.Routes.MaxWagonsPerRoute)
            {
                rejection = ShipmentRejection.InvalidWagons;
            }
            else
            {
                int alreadyAllocated = 0;
                if (editingShipmentId > 0 && GetShipment(editingShipmentId) is { } editing)
                    alreadyAllocated = editing.WagonCount;
                if (wagons - alreadyAllocated > FreeWagons(owner))
                    rejection = ShipmentRejection.NotEnoughWagons;
            }
        }

        int travelTicks = EstimateWagonTravelTicks(sourcePosition, path);
        return new ShipmentPreview(
            owner,
            source,
            destinationBuildingId,
            sourcePosition,
            destinationPosition,
            sourceLabel,
            destination!.Def.Name,
            cargoType,
            path,
            rejection is ShipmentRejection.NoPath or ShipmentRejection.InvalidWaypoint ? 0 : pathCost,
            travelTicks,
            rejection == ShipmentRejection.None,
            rejection);
    }

    internal bool TryCreateShipment(
        Faction owner,
        RouteEndpoint source,
        int destinationBuildingId,
        int wagons,
        ShipmentPriority priority,
        CutPolicy cutPolicy,
        IReadOnlyList<Hex> waypoints,
        out Shipment? shipment,
        out ShipmentRejection rejection)
    {
        shipment = null;

        ShipmentPreview? preview = PreviewShipment(
            owner, source, destinationBuildingId, waypoints, wagons);
        if (preview is null)
        {
            rejection = ShipmentRejection.UnknownSource;
            return false;
        }
        if (!preview.Legal)
        {
            rejection = preview.Rejection;
            return false;
        }

        ValidateEndpoints(
            owner, source, destinationBuildingId,
            out Building? destination, out _, out _);

        string name = $"{preview.SourceLabel} \u2192 {preview.DestinationLabel}";
        shipment = BuildShipment(
            name,
            owner,
            source,
            destination!,
            preview.CargoType,
            preview.SourceLabel,
            preview.SourcePosition,
            wagons,
            priority,
            cutPolicy,
            waypoints);
        InitializeShipmentRoute(shipment);

        RefreshLogistics(networkChanged: false, emitAlerts: true);
        rejection = ShipmentRejection.None;
        return true;
    }

    private Shipment BuildShipment(
        string name,
        Faction owner,
        RouteEndpoint source,
        Building destination,
        ResourceType cargoType,
        string sourceLabel,
        Hex sourcePosition,
        int wagons,
        ShipmentPriority priority,
        CutPolicy cutPolicy,
        IReadOnlyList<Hex> waypoints)
    {
        var shipment = new Shipment(
            _nextShipmentId++,
            name,
            owner,
            source,
            destination.Id,
            cargoType,
            sourceLabel,
            destination.Def.Name,
            sourcePosition,
            destination.Position,
            wagons,
            priority,
            cutPolicy,
            waypoints.ToArray());
        _shipments.Add(shipment);
        _shipmentsById.Add(shipment.Id, shipment);
        _shipmentOrderDirty = true;

        for (int i = 0; i < wagons; i++)
            AddWagon(shipment);

        return shipment;
    }

    private ShipmentWagon AddWagon(Shipment shipment)
    {
        var wagon = new ShipmentWagon(
            _nextWagonId++,
            shipment.Id,
            shipment.Owner,
            shipment.SourcePosition,
            shipment.CargoType,
            Balance.Logistics.WagonCapacity);
        shipment._wagons.Add(wagon);
        return wagon;
    }

    private void RemoveOneWagon(Shipment shipment, ref bool supplyDirty)
    {
        if (shipment._respawnTicks.Count > 0)
        {
            shipment._respawnTicks.RemoveAt(shipment._respawnTicks.Count - 1);
            return;
        }
        if (shipment._wagons.Count == 0) return;

        // Prefer removing idle wagons, then returning, then the rest.
        ShipmentWagon? chosen = null;
        ShipmentWagonState[] preference =
        {
            ShipmentWagonState.AtSource,
            ShipmentWagonState.Returning,
            ShipmentWagonState.Outbound,
            ShipmentWagonState.Unloading,
            ShipmentWagonState.Loading,
        };
        foreach (ShipmentWagonState state in preference)
        {
            for (int i = shipment._wagons.Count - 1; i >= 0; i--)
            {
                if (shipment._wagons[i].State != state) continue;
                chosen = shipment._wagons[i];
                break;
            }
            if (chosen is not null) break;
        }
        if (chosen is null) return;

        if (chosen.Cargo > 0)
            ReturnWagonCargoToSource(shipment, chosen, ref supplyDirty);
        shipment._wagons.Remove(chosen);
    }

    private void ReturnWagonCargoToSource(Shipment shipment, ShipmentWagon wagon, ref bool supplyDirty)
    {
        if (wagon.Cargo <= 0)
        {
            wagon.Cargo = 0;
            return;
        }

        if (shipment.CargoType is ResourceType.Food or ResourceType.Timber or ResourceType.Iron)
        {
            if (shipment.Source.IsExtractor)
            {
                Extractor? extractor = GetExtractor(shipment.Source.ExtractorId);
                if (extractor is not null) extractor.AddBuffer(wagon.Cargo);
            }
            else
            {
                Building? building = GetBuilding(shipment.Source.BuildingId);
                if (building is not null)
                {
                    building.AddFood(wagon.Cargo);
                    supplyDirty = true;
                }
            }
        }
        wagon.Cargo = 0;
    }

    /// <summary>
    /// Edits wagon count, priority, cut policy and waypoints of an existing
    /// shipment. Endpoints stay fixed; delete and recreate to change them.
    /// </summary>
    internal bool TryUpdateShipment(
        Faction owner,
        int shipmentId,
        int wagons,
        ShipmentPriority priority,
        CutPolicy cutPolicy,
        IReadOnlyList<Hex> waypoints,
        out ShipmentRejection rejection)
    {
        Shipment? shipment = GetShipment(shipmentId);
        if (shipment is null)
        {
            rejection = ShipmentRejection.NotFound;
            return false;
        }
        if (shipment.Owner != owner)
        {
            rejection = ShipmentRejection.WrongOwner;
            return false;
        }

        ShipmentPreview? preview = PreviewShipment(
            owner, shipment.Source, shipment.DestinationBuildingId, waypoints, wagons,
            editingShipmentId: shipmentId);
        if (preview is null)
        {
            rejection = ShipmentRejection.UnknownSource;
            return false;
        }
        if (!preview.Legal)
        {
            rejection = preview.Rejection;
            return false;
        }

        bool supplyDirty = false;
        int delta = wagons - shipment.WagonCount;
        if (delta > 0)
        {
            for (int i = 0; i < delta; i++) AddWagon(shipment);
        }
        else if (delta < 0)
        {
            for (int i = 0; i < -delta; i++) RemoveOneWagon(shipment, ref supplyDirty);
        }

        shipment.WagonCount = wagons;
        shipment.Priority = priority;
        _shipmentOrderDirty = true;
        shipment.CutPolicy = cutPolicy;
        shipment.Waypoints = waypoints.ToArray();

        RebuildShipmentPathAfterEdit(shipment);
        RefreshLogistics(networkChanged: false, emitAlerts: true);
        rejection = ShipmentRejection.None;
        return true;
    }

    private void RebuildShipmentPathAfterEdit(Shipment shipment)
    {
        if (shipment.CutPolicy == CutPolicy.Detour)
        {
            UpdateShipmentRoute(shipment, recomputeWagonLegs: true);
            return;
        }

        if (ComputeShipmentPath(
                shipment.Waypoints, shipment.SourcePosition, shipment.DestinationPosition,
                out List<Hex> path, out List<HexEdge> committed, out int cost))
        {
            shipment.Path = path;
            shipment.CommittedRoadEdges = committed;
            shipment.PathCost = cost;
            shipment.RouteBlockedNoPath = false;
            RecomputeWagonLegs(shipment);
            UpdateShipmentRoute(shipment, recomputeWagonLegs: false);
        }
        else
        {
            shipment.RouteBlockedNoPath = true;
            shipment.RouteBlockedCut = false;
        }
    }

    internal bool SetShipmentPaused(
        Faction owner,
        int shipmentId,
        bool paused,
        out ShipmentRejection rejection)
    {
        Shipment? shipment = GetShipment(shipmentId);
        if (shipment is null)
        {
            rejection = ShipmentRejection.NotFound;
            return false;
        }
        if (shipment.Owner != owner)
        {
            rejection = ShipmentRejection.WrongOwner;
            return false;
        }

        if (shipment.IsPaused == paused)
        {
            rejection = ShipmentRejection.None;
            return true;
        }

        shipment.IsPaused = paused;
        if (!paused)
            RebuildShipmentPathAfterEdit(shipment);

        RefreshLogistics(networkChanged: false, emitAlerts: true);
        rejection = ShipmentRejection.None;
        return true;
    }

    internal bool TryDeleteShipment(Faction owner, int shipmentId, out ShipmentRejection rejection)
    {
        Shipment? shipment = GetShipment(shipmentId);
        if (shipment is null)
        {
            rejection = ShipmentRejection.NotFound;
            return false;
        }
        if (shipment.Owner != owner)
        {
            rejection = ShipmentRejection.WrongOwner;
            return false;
        }

        bool supplyDirty = false;
        foreach (ShipmentWagon wagon in shipment._wagons)
        {
            if (wagon.Cargo > 0)
                ReturnWagonCargoToSource(shipment, wagon, ref supplyDirty);
        }

        _shipments.Remove(shipment);
        _shipmentsById.Remove(shipment.Id);
        _shipmentOrderDirty = true;
        RefreshLogistics(networkChanged: false, emitAlerts: true);
        rejection = ShipmentRejection.None;
        return true;
    }

    // ------------------------------------------------------------ shipment routing

    private bool ComputeShipmentPath(
        IReadOnlyList<Hex> waypoints,
        Hex sourcePosition,
        Hex destinationPosition,
        out List<Hex> path,
        out List<HexEdge> committed,
        out int cost)
    {
        path = new List<Hex>();
        committed = new List<HexEdge>();
        cost = 0;

        var stops = new List<Hex>(waypoints.Count + 2) { sourcePosition };
        stops.AddRange(waypoints);
        stops.Add(destinationPosition);

        Hex at = sourcePosition;
        for (int i = 1; i < stops.Count; i++)
        {
            PathResult? leg = FindCachedPath(at, stops[i], wagon: true);
            if (leg is null) return false;

            foreach (Hex step in leg.Path)
            {
                path.Add(step);
                if (Roads.HasActiveRoad(at, step))
                    committed.Add(new HexEdge(at, step));
                at = step;
            }
            cost += leg.Cost;
        }

        return true;
    }

    private void InitializeShipmentRoute(Shipment shipment)
    {
        if (ComputeShipmentPath(
                shipment.Waypoints, shipment.SourcePosition, shipment.DestinationPosition,
                out List<Hex> path, out List<HexEdge> committed, out int cost))
        {
            shipment.Path = path;
            shipment.CommittedRoadEdges = committed;
            shipment.PathCost = cost;
        }
        else
        {
            shipment.RouteBlockedNoPath = true;
        }
    }

    private void QueueAllShipmentRouteUpdates()
    {
        foreach (Shipment shipment in _shipments)
            _pendingRouteUpdates.Add(shipment.Id);
    }

    /// <summary>
    /// Queues only shipments whose current path crosses an edge whose topology
    /// changed, plus routes that were already blocked. A cut road elsewhere
    /// cannot invalidate their route, so skipping them avoids a full A* sweep
    /// for every shipment when roads change hands.
    /// </summary>
    private void QueueAffectedShipmentRoutes(IReadOnlySet<HexEdge> changedEdges)
    {
        foreach (Shipment shipment in _shipments)
        {
            if (IsShipmentRouteAffected(shipment, changedEdges))
                _pendingRouteUpdates.Add(shipment.Id);
        }
    }

    private static bool IsShipmentRouteAffected(
        Shipment shipment, IReadOnlySet<HexEdge> changedEdges)
    {
        if (shipment.RouteBlockedCut || shipment.RouteBlockedNoPath)
            return true;

        foreach (HexEdge edge in shipment.CommittedRoadEdges)
        {
            if (changedEdges.Contains(edge))
                return true;
        }

        Hex previous = shipment.SourcePosition;
        foreach (Hex step in shipment.Path)
        {
            if (changedEdges.Contains(new HexEdge(previous, step)))
                return true;
            previous = step;
        }
        return false;
    }

    /// <summary>
    /// Recomputes at most routes.shipmentRouteUpdatesPerTick queued shipments,
    /// lowest id first, so a new road cannot cause a same-tick A* burst.
    /// </summary>
    private void ProcessPendingShipmentRouteUpdates()
    {
        int budget = Math.Max(1, Balance.Routes.ShipmentRouteUpdatesPerTick);
        int processed = 0;
        while (processed < budget && _pendingRouteUpdates.Count > 0)
        {
            int id = _pendingRouteUpdates.Min;
            _pendingRouteUpdates.Remove(id);
            if (_shipmentsById.TryGetValue(id, out Shipment? shipment))
                UpdateShipmentRoute(shipment, recomputeWagonLegs: true);
            processed++;
        }
    }

    private void UpdateShipmentRoute(Shipment shipment, bool recomputeWagonLegs)
    {
        if (shipment.CutPolicy == CutPolicy.Detour)
        {
            if (ComputeShipmentPath(
                    shipment.Waypoints, shipment.SourcePosition, shipment.DestinationPosition,
                    out List<Hex> path, out List<HexEdge> committed, out int cost))
            {
                shipment.Path = path;
                shipment.CommittedRoadEdges = committed;
                shipment.PathCost = cost;
                shipment.RouteBlockedNoPath = false;
                shipment.RouteBlockedCut = false;
                if (recomputeWagonLegs)
                    RecomputeWagonLegs(shipment);
            }
            else
            {
                shipment.RouteBlockedNoPath = true;
                shipment.RouteBlockedCut = false;
            }
            return;
        }

        // Wait policy: keep the committed route and wait for any cut road to be repaired.
        bool cut = false;
        foreach (HexEdge edge in shipment.CommittedRoadEdges)
        {
            if (Roads.HasActiveRoad(edge))
                continue;
            cut = true;
            break;
        }
        shipment.RouteBlockedCut = cut;
        if (!cut) shipment.RouteBlockedNoPath = false;
    }

    private void RecomputeWagonLegs(Shipment shipment)
    {
        foreach (ShipmentWagon wagon in shipment._wagons)
        {
            if (wagon.State is not (ShipmentWagonState.Outbound or ShipmentWagonState.Returning))
                continue;
            if (wagon.Targets.Count == 0) continue;
            if (!StartNextLeg(wagon))
                shipment.RouteBlockedNoPath = true;
        }
    }

    /// <summary>
    /// Starts the next leg toward the wagon's current target. Returns false
    /// only when no path to that target exists; true when a leg was assigned
    /// (or the wagon already stands on its final target).
    /// </summary>
    private bool StartNextLeg(ShipmentWagon wagon)
    {
        while (wagon.Targets.Count > 0 && wagon.Targets[0] == wagon.Position)
            wagon.Targets.RemoveAt(0);

        if (wagon.Targets.Count == 0)
        {
            wagon.ClearPath();
            return true;
        }

        PathResult? leg = FindCachedPath(wagon.Position, wagon.Targets[0], wagon: true);
        if (leg is null)
        {
            wagon.ClearPath();
            return false;
        }

        if (leg.Path.Count == 0)
        {
            wagon.ClearPath();
            return true;
        }

        wagon.SetLegPath(leg.Path, WagonProgressCost);
        return true;
    }

    // ------------------------------------------------------------ shipment warnings / links / refresh

    private int SourceCargoAvailable(Shipment shipment)
    {
        if (shipment.Source.IsExtractor)
            return GetExtractor(shipment.Source.ExtractorId)?.Buffer ?? 0;
        return GetBuilding(shipment.Source.BuildingId)?.FoodStock ?? 0;
    }

    private ShipmentWarning ComputeShipmentWarning(Shipment shipment)
    {
        if (shipment.IsPaused) return ShipmentWarning.Paused;
        if (shipment.RouteBlockedCut) return ShipmentWarning.BlockedCut;
        if (shipment.RouteBlockedNoPath) return ShipmentWarning.BlockedNoPath;

        foreach (ShipmentWagon wagon in shipment._wagons)
        {
            if (wagon.State != ShipmentWagonState.AtSource) continue;

            int available = SourceCargoAvailable(shipment);
            if (available <= 0) return ShipmentWarning.SourceEmpty;

            if (shipment.CargoType == ResourceType.Food)
            {
                Building? destination = GetBuilding(shipment.DestinationBuildingId);
                if (destination is not null)
                {
                    int wanted = Math.Min(wagon.Capacity, available);
                    int load = WagonLoad.Plan(
                        wagon.Capacity, available, destination.FoodFreeCapacity,
                        destination.Def.WastePermille);
                    if (load <= 0) return ShipmentWarning.DestinationFull;
                    if (load < wanted) return ShipmentWarning.DestinationNearlyFull;
                }
            }

            // The first waiting wagon can load; later wagons are not flagged.
            break;
        }

        return ShipmentWarning.None;
    }

    private void UpdateAllShipmentWarnings(bool emitAlerts)
    {
        foreach (Shipment shipment in _shipments)
        {
            shipment.Warning = ComputeShipmentWarning(shipment);

            if (shipment.Owner != Faction.Player) continue;
            bool blockedNow = shipment.IsRouteBlocked && !shipment.IsPaused;
            if (blockedNow && !shipment.BlockAlerted)
            {
                shipment.BlockAlerted = true;
                if (emitAlerts)
                {
                    string reason = shipment.RouteBlockedCut
                        ? "road cut, waiting for repair"
                        : "no detour available";
                    AddAlert(AlertKind.ShipmentBlocked,
                        $"Shipment blocked: {shipment.Name} \u2014 {reason}",
                        BlockedPosition(shipment));
                }
            }
            else if (!blockedNow)
            {
                shipment.BlockAlerted = false;
            }
        }
    }

    private Hex BlockedPosition(Shipment shipment)
    {
        foreach (HexEdge edge in shipment.CommittedRoadEdges)
        {
            if (Roads.HasActiveRoad(edge)) continue;
            return Map.IsPassable(edge.A) ? edge.A : edge.B;
        }
        return shipment.DestinationPosition;
    }

    /// <summary>
    /// A town is always linked. Any other supply building is linked only while
    /// it has an unblocked, active incoming shipment from a town or warehouse;
    /// HasIncomingRoute is true whenever such a shipment exists at all.
    /// </summary>
    private void UpdateBuildingLinks()
    {
        foreach (Building building in _buildings)
        {
            if (!building.IsComplete)
            {
                building.SetRouteState(false, false);
                continue;
            }

            if (building.Def.IsSettlement)
            {
                building.SetRouteState(true, true);
                continue;
            }

            if (building.Def.IsDropPoint)
            {
                building.SetRouteState(false, false);
                continue;
            }

            bool hasIncoming = false;
            bool linked = false;
            foreach (Shipment shipment in _shipments)
            {
                if (shipment.Owner != building.Owner) continue;
                if (shipment.DestinationBuildingId != building.Id) continue;
                if (shipment.Source.IsExtractor) continue;

                hasIncoming = true;
                if (!shipment.IsPaused && !shipment.IsRouteBlocked)
                {
                    linked = true;
                    break;
                }
            }

            building.SetRouteState(hasIncoming, linked);
        }
    }

    private void RefreshLogistics(bool networkChanged, bool emitAlerts)
    {
        if (networkChanged)
            QueueAllShipmentRouteUpdates();
        UpdateAllShipmentWarnings(emitAlerts);
        UpdateBuildingLinks();
        Supply.Recompute(_buildings);
    }

    // ------------------------------------------------------------ shipment wagons

    private int WagonProgressCost(Hex from, Hex to) =>
        HexPathfinder.WagonProgressCost(Map, Balance, Roads, from, to);

    private int WagonSpeedPerTick(Hex from, Hex to) =>
        HexPathfinder.WagonSpeedPerTick(Map, Balance, Roads, from, to);

    private void UpdateShipmentWagons(Shipment shipment, ref bool supplyDirty)
    {
        bool operational = !shipment.IsPaused && !shipment.IsRouteBlocked;

        foreach (ShipmentWagon wagon in shipment._wagons)
        {
            // A wagon that already reached the destination finishes unloading
            // even if the route was paused or a road was cut meanwhile.
            if (wagon.State == ShipmentWagonState.Unloading)
            {
                if (wagon.TimerTicks > 0) wagon.TimerTicks--;
                if (wagon.TimerTicks == 0)
                    StartReturn(shipment, wagon);
                continue;
            }

            if (!operational) continue;

            switch (wagon.State)
            {
                case ShipmentWagonState.AtSource:
                    TryStartLoading(shipment, wagon, ref supplyDirty);
                    break;

                case ShipmentWagonState.Loading:
                    if (wagon.TimerTicks > 0) wagon.TimerTicks--;
                    if (wagon.TimerTicks == 0)
                        StartOutbound(shipment, wagon);
                    break;

                case ShipmentWagonState.Outbound:
                    if (AdvanceWagonTravel(wagon))
                    {
                        // Deliver on arrival: the stock changes immediately and
                        // the unload timer is only a short visual beat.
                        DeliverWagonCargo(shipment, wagon, ref supplyDirty);
                        wagon.State = ShipmentWagonState.Unloading;
                        wagon.TimerTicks = Balance.Logistics.UnloadTicks;
                        wagon.TimerTotalTicks = Balance.Logistics.UnloadTicks;
                        if (wagon.TimerTicks <= 0)
                            StartReturn(shipment, wagon);
                    }
                    break;

                case ShipmentWagonState.Returning:
                    if (AdvanceWagonTravel(wagon))
                    {
                        ReturnWagonCargoToSource(shipment, wagon, ref supplyDirty);
                        wagon.State = ShipmentWagonState.AtSource;
                        wagon.TimerTicks = 0;
                        wagon.TimerTotalTicks = 0;
                    }
                    break;
            }
        }
    }

    private void TryStartLoading(Shipment shipment, ShipmentWagon wagon, ref bool supplyDirty)
    {
        int available = SourceCargoAvailable(shipment);
        if (available <= 0) return;

        int load;
        if (shipment.CargoType == ResourceType.Food)
        {
            Building? destination = GetBuilding(shipment.DestinationBuildingId);
            if (destination is null || !destination.IsComplete) return;
            load = WagonLoad.Plan(
                wagon.Capacity, available, destination.FoodFreeCapacity,
                destination.Def.WastePermille);
            if (load <= 0) return;
        }
        else
        {
            load = Math.Min(wagon.Capacity, available);
        }

        int taken;
        if (shipment.Source.IsExtractor)
        {
            Extractor? extractor = GetExtractor(shipment.Source.ExtractorId);
            if (extractor is null) return;
            taken = extractor.TakeBuffer(load);
        }
        else
        {
            Building? source = GetBuilding(shipment.Source.BuildingId);
            if (source is null) return;
            taken = source.ConsumeFood(load);
            if (taken > 0) supplyDirty = true;
        }

        if (taken <= 0) return;

        wagon.Cargo = taken;
        wagon.State = ShipmentWagonState.Loading;
        wagon.TimerTicks = Balance.Logistics.LoadTicks;
        wagon.TimerTotalTicks = Balance.Logistics.LoadTicks;
        if (wagon.TimerTicks <= 0)
            StartOutbound(shipment, wagon);
    }

    private void StartOutbound(Shipment shipment, ShipmentWagon wagon)
    {
        wagon.Targets.Clear();
        wagon.Targets.AddRange(shipment.Waypoints);
        wagon.Targets.Add(shipment.DestinationPosition);
        wagon.State = ShipmentWagonState.Outbound;
        wagon.TimerTicks = 0;
        wagon.TimerTotalTicks = 0;
        if (!StartNextLeg(wagon))
            shipment.RouteBlockedNoPath = true;
    }

    private void StartReturn(Shipment shipment, ShipmentWagon wagon)
    {
        wagon.Targets.Clear();
        for (int i = shipment.Waypoints.Count - 1; i >= 0; i--)
            wagon.Targets.Add(shipment.Waypoints[i]);
        wagon.Targets.Add(shipment.SourcePosition);
        wagon.State = ShipmentWagonState.Returning;
        wagon.TimerTicks = 0;
        wagon.TimerTotalTicks = 0;
        if (!StartNextLeg(wagon))
            shipment.RouteBlockedNoPath = true;
    }

    /// <summary>
    /// Advances a travelling wagon along its current leg. Returns true when it
    /// has reached the final target of its queue (destination or source).
    /// </summary>
    private bool AdvanceWagonTravel(ShipmentWagon wagon)
    {
        if (wagon.IsMoving)
            wagon.Advance(WagonProgressCost, WagonSpeedPerTick);

        while (!wagon.IsMoving && wagon.Targets.Count > 0 && wagon.Targets[0] == wagon.Position)
            wagon.Targets.RemoveAt(0);

        if (!wagon.IsMoving && wagon.Targets.Count > 0)
        {
            if (TickCount < wagon.NextLegRetryTick)
                return false;
            wagon.NextLegRetryTick = NextStaggeredPathRetryTick(wagon.Id);
            PathResult? leg = FindCachedPath(wagon.Position, wagon.Targets[0], wagon: true);
            if (leg is not null)
                wagon.SetLegPath(leg.Path, WagonProgressCost);
            return false;
        }

        return !wagon.IsMoving && wagon.Targets.Count == 0;
    }

    /// <summary>
    /// Transfers the wagon's cargo at the destination. Food fills the building
    /// up to capacity and anything that no longer fits rides back to the source.
    /// Called on the arrival tick so stock never waits for the unload timer.
    /// </summary>
    private void DeliverWagonCargo(Shipment shipment, ShipmentWagon wagon, ref bool supplyDirty)
    {
        if (wagon.Cargo <= 0) return;

        if (shipment.CargoType == ResourceType.Timber)
        {
            GetEconomy(shipment.Owner).AddTimber(wagon.Cargo);
            wagon.Cargo = 0;
            return;
        }

        if (shipment.CargoType == ResourceType.Iron)
        {
            GetEconomy(shipment.Owner).AddIron(wagon.Cargo);
            wagon.Cargo = 0;
            return;
        }

        Building? destination = GetBuilding(shipment.DestinationBuildingId);
        if (destination is null)
        {
            wagon.Cargo = 0;
            return;
        }

        int retained = DeliveryRules.ApplyWaste(wagon.Cargo, destination.Def.WastePermille);
        int added = destination.AddFood(retained);
        if (added > 0) supplyDirty = true;
        wagon.Cargo = retained - added; // anything that did not fit rides back to the source
    }

    private void TickWagonRespawns()
    {
        foreach (Shipment shipment in _shipments)
        {
            if (shipment._respawnTicks.Count == 0) continue;

            int respawnNow = 0;
            for (int i = 0; i < shipment._respawnTicks.Count; i++)
            {
                int remaining = shipment._respawnTicks[i] - 1;
                shipment._respawnTicks[i] = remaining;
                if (remaining <= 0) respawnNow++;
            }

            for (int i = 0; i < respawnNow; i++)
            {
                int done = shipment._respawnTicks.FindIndex(t => t <= 0);
                if (done < 0) break;
                shipment._respawnTicks.RemoveAt(done);
                AddWagon(shipment);
            }
        }
    }
}
