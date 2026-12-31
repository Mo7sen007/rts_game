namespace BreadAndPowder.Sim;

public enum ShipmentPriority
{
    Low = 0,
    Normal = 1,
    High = 2,
}

public enum CutPolicy
{
    Detour,
    Wait,
}

public enum ShipmentWagonState
{
    AtSource,
    Loading,
    Outbound,
    Unloading,
    Returning,
}

public enum ShipmentWarning
{
    None,
    Paused,
    BlockedCut,
    BlockedNoPath,
    SourceEmpty,
    DestinationFull,
    DestinationNearlyFull,
}

public enum ShipmentRejection
{
    None,
    UnknownSource,
    UnknownDestination,
    WrongOwner,
    SourceNotUsable,
    DestinationNotUsable,
    SameEndpoint,
    InvalidWaypoint,
    NoPath,
    InvalidWagons,
    NotEnoughWagons,
    NotFound,
}

/// <summary>A shipment endpoint: either an extractor (farm/lumber) or a building.</summary>
public readonly record struct RouteEndpoint(int ExtractorId, int BuildingId)
{
    public bool IsExtractor => ExtractorId > 0;
    public static RouteEndpoint FromExtractor(int extractorId) => new(extractorId, 0);
    public static RouteEndpoint FromBuilding(int buildingId) => new(0, buildingId);
}

/// <summary>
/// One wagon belonging to a shipment. It cycles: wait at source, load 3 s,
/// drive the route to the destination, unload 3 s, drive back, repeat.
/// </summary>
public sealed class ShipmentWagon
{
    private readonly PathMover _mover;
    internal readonly List<Hex> Targets = new();

    public int Id { get; }
    public int ShipmentId { get; }
    public Faction Owner { get; }
    public ResourceType CargoType { get; }
    public int Capacity { get; }
    public Hex Position => _mover.Position;
    public IReadOnlyList<Hex> Path => _mover.Path;
    public int StepProgress => _mover.StepProgress;
    public int CurrentStepCost => _mover.CurrentStepCost;
    public bool IsMoving => _mover.IsMoving;
    public int Cargo { get; internal set; }
    public ShipmentWagonState State { get; internal set; } = ShipmentWagonState.AtSource;
    public int TimerTicks { get; internal set; }
    public int TimerTotalTicks { get; internal set; }
    /// <summary>Earliest tick a failed wagon leg may be re-routed.</summary>
    internal long NextLegRetryTick;

    public IReadOnlyList<Hex> TargetQueue => Targets;
    public Hex CurrentTarget => Targets.Count > 0 ? Targets[0] : Position;
    public bool IsLoaded => State is ShipmentWagonState.Loading
        or ShipmentWagonState.Outbound
        or ShipmentWagonState.Unloading;

    internal ShipmentWagon(
        int id,
        int shipmentId,
        Faction owner,
        Hex position,
        ResourceType cargoType,
        int capacity)
    {
        Id = id;
        ShipmentId = shipmentId;
        Owner = owner;
        CargoType = cargoType;
        Capacity = capacity;
        _mover = new PathMover(position);
    }

    internal void SetLegPath(IReadOnlyList<Hex> path, Func<Hex, Hex, int> progressCost) =>
        _mover.SetPath(path, progressCost);

    internal void ClearPath() => _mover.ClearPath();

    internal bool Advance(Func<Hex, Hex, int> progressCost, Func<Hex, Hex, int> speedForStep) =>
        _mover.Advance(progressCost, speedForStep);
}

/// <summary>
/// A player- or map-defined supply route. Wagons only ever move along
/// shipments; the player never drives them directly.
/// </summary>
public sealed class Shipment
{
    internal readonly List<ShipmentWagon> _wagons = new();
    internal readonly List<int> _respawnTicks = new();

    public int Id { get; }
    public string Name { get; internal set; }
    public Faction Owner { get; }
    public RouteEndpoint Source { get; }
    public int DestinationBuildingId { get; }
    public ResourceType CargoType { get; }
    public string SourceLabel { get; internal set; }
    public string DestinationLabel { get; internal set; }
    public Hex SourcePosition { get; internal set; }
    public Hex DestinationPosition { get; internal set; }
    public int WagonCount { get; internal set; }
    public ShipmentPriority Priority { get; internal set; }
    public CutPolicy CutPolicy { get; internal set; }
    public bool IsPaused { get; internal set; }
    public IReadOnlyList<Hex> Waypoints { get; internal set; }
    /// <summary>Current full path from source to destination through the waypoints.</summary>
    public IReadOnlyList<Hex> Path { get; internal set; }
    /// <summary>Road edges the current path relies on; a cut here blocks a "wait" shipment.</summary>
    public IReadOnlyList<HexEdge> CommittedRoadEdges { get; internal set; }
    public int PathCost { get; internal set; }
    public ShipmentWarning Warning { get; internal set; }
    public bool RouteBlockedCut { get; internal set; }
    public bool RouteBlockedNoPath { get; internal set; }
    internal bool BlockAlerted { get; set; }

    public bool IsRouteBlocked => RouteBlockedCut || RouteBlockedNoPath;
    public bool IsOperational => !IsPaused && !IsRouteBlocked;
    public IReadOnlyList<ShipmentWagon> Wagons => _wagons;
    public int WagonsAlive => _wagons.Count;
    public int RespawningWagons => _respawnTicks.Count;
    public int WagonsAccountedFor => _wagons.Count + _respawnTicks.Count;

    internal Shipment(
        int id,
        string name,
        Faction owner,
        RouteEndpoint source,
        int destinationBuildingId,
        ResourceType cargoType,
        string sourceLabel,
        string destinationLabel,
        Hex sourcePosition,
        Hex destinationPosition,
        int wagonCount,
        ShipmentPriority priority,
        CutPolicy cutPolicy,
        IReadOnlyList<Hex> waypoints)
    {
        Id = id;
        Name = name;
        Owner = owner;
        Source = source;
        DestinationBuildingId = destinationBuildingId;
        CargoType = cargoType;
        SourceLabel = sourceLabel;
        DestinationLabel = destinationLabel;
        SourcePosition = sourcePosition;
        DestinationPosition = destinationPosition;
        WagonCount = wagonCount;
        Priority = priority;
        CutPolicy = cutPolicy;
        Waypoints = waypoints;
        Path = Array.Empty<Hex>();
        CommittedRoadEdges = Array.Empty<HexEdge>();
    }
}

/// <summary>Result of asking what a new or edited shipment would look like.</summary>
public sealed class ShipmentPreview
{
    public Faction Owner { get; }
    public RouteEndpoint Source { get; }
    public int DestinationBuildingId { get; }
    public Hex SourcePosition { get; }
    public Hex DestinationPosition { get; }
    public string SourceLabel { get; }
    public string DestinationLabel { get; }
    public ResourceType CargoType { get; }
    public IReadOnlyList<Hex> Path { get; }
    public int PathCost { get; }
    public int TravelTicks { get; }
    public bool Legal { get; }
    public ShipmentRejection Rejection { get; }

    internal ShipmentPreview(
        Faction owner,
        RouteEndpoint source,
        int destinationBuildingId,
        Hex sourcePosition,
        Hex destinationPosition,
        string sourceLabel,
        string destinationLabel,
        ResourceType cargoType,
        IReadOnlyList<Hex> path,
        int pathCost,
        int travelTicks,
        bool legal,
        ShipmentRejection rejection)
    {
        Owner = owner;
        Source = source;
        DestinationBuildingId = destinationBuildingId;
        SourcePosition = sourcePosition;
        DestinationPosition = destinationPosition;
        SourceLabel = sourceLabel;
        DestinationLabel = destinationLabel;
        CargoType = cargoType;
        Path = path;
        PathCost = pathCost;
        TravelTicks = travelTicks;
        Legal = legal;
        Rejection = rejection;
    }
}
