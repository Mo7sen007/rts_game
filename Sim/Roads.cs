namespace BreadAndPowder.Sim;

public enum RoadKind
{
    Road,
    Bridge,
}

public enum RoadSegmentState
{
    UnderConstruction,
    Active,
    Destroyed,
}

public enum RoadWorkKind
{
    Build,
    Repair,
    Skip,
}

public enum RoadRejection
{
    None,
    TooShort,
    InvalidStep,
    OutOfBounds,
    NotEnoughTimber,
    NothingToBuild,
}

/// <summary>One road or bridge segment on a hex edge. Static neutral roads live in HexMap.</summary>
public sealed class RoadSegment
{
    public HexEdge Edge { get; }
    public Faction Owner { get; internal set; }
    public RoadKind Kind { get; }
    /// <summary>Timber price of the original build; repairs cost a fraction of it.</summary>
    public int BuildCost { get; internal set; }
    public int BuildTicksTotal { get; internal set; }
    public int BuildTicksRemaining { get; internal set; }
    public RoadSegmentState State { get; internal set; }
    /// <summary>True for the one segment its project is building right now.</summary>
    public bool IsCurrentWork { get; internal set; }
    public bool IsRepair { get; internal set; }
    public int SabotageProgress { get; internal set; }
    public int SabotageTicks { get; }

    public double BuildProgress => BuildTicksTotal <= 0
        ? 1.0
        : 1.0 - (double)BuildTicksRemaining / BuildTicksTotal;
    public double SabotageFraction => SabotageTicks <= 0
        ? 0.0
        : Math.Clamp((double)SabotageProgress / SabotageTicks, 0.0, 1.0);
    public bool IsSabotaged => SabotageProgress > 0;

    internal RoadSegment(HexEdge edge, Faction owner, RoadKind kind, int buildCost, int sabotageTicks)
    {
        Edge = edge;
        Owner = owner;
        Kind = kind;
        BuildCost = buildCost;
        SabotageTicks = sabotageTicks;
    }
}

public sealed class RoadWorkItem
{
    public HexEdge Edge { get; }
    public RoadWorkKind Kind { get; }
    public int Cost { get; }
    public int Ticks { get; }

    internal RoadWorkItem(HexEdge edge, RoadWorkKind kind, int cost, int ticks)
    {
        Edge = edge;
        Kind = kind;
        Cost = cost;
        Ticks = ticks;
    }
}

/// <summary>An ordered road order: segments are built or repaired one at a time from the start.</summary>
public sealed class RoadProject
{
    public int Id { get; }
    public Faction Owner { get; }
    public IReadOnlyList<RoadWorkItem> Items { get; }
    public int CurrentIndex { get; internal set; }
    public int Paid { get; }

    public bool IsComplete => CurrentIndex >= Items.Count;
    public int SegmentsTotal => Items.Count;
    public int SegmentsDone => Math.Min(CurrentIndex, Items.Count);

    internal RoadProject(int id, Faction owner, IReadOnlyList<RoadWorkItem> items, int paid)
    {
        Id = id;
        Owner = owner;
        Items = items;
        Paid = paid;
    }
}

public sealed class RoadPlanStep
{
    public Hex From { get; }
    public Hex To { get; }
    public HexEdge Edge { get; }
    public RoadWorkKind Kind { get; }
    public RoadKind SegmentKind { get; }
    public int Cost { get; }
    public int Ticks { get; }

    internal RoadPlanStep(Hex from, Hex to, RoadWorkKind kind, RoadKind segmentKind, int cost, int ticks)
    {
        From = from;
        To = to;
        Edge = new HexEdge(from, to);
        Kind = kind;
        SegmentKind = segmentKind;
        Cost = cost;
        Ticks = ticks;
    }
}

/// <summary>What a road drag would build or repair, with costs and blockers.</summary>
public sealed class RoadPreview
{
    public Faction Owner { get; }
    public IReadOnlyList<Hex> Path { get; }
    public IReadOnlyList<RoadPlanStep> Steps { get; }
    public int TotalCost { get; }
    public int TotalTicks { get; }
    public int WorkSegments { get; }
    public int RepairSegments { get; }
    public bool Legal { get; }
    public RoadRejection Rejection { get; }

    internal RoadPreview(
        Faction owner,
        IReadOnlyList<Hex> path,
        IReadOnlyList<RoadPlanStep> steps,
        int totalCost,
        int totalTicks,
        int workSegments,
        int repairSegments,
        bool legal,
        RoadRejection rejection)
    {
        Owner = owner;
        Path = path;
        Steps = steps;
        TotalCost = totalCost;
        TotalTicks = totalTicks;
        WorkSegments = workSegments;
        RepairSegments = repairSegments;
        Legal = legal;
        Rejection = rejection;
    }
}

/// <summary>
/// All roads that can change during play: player and enemy segments, which can
/// be under construction, active or destroyed. Pre-built neutral map roads are
/// always active and are read from HexMap. Revision bumps whenever an active
/// road appears or disappears.
/// </summary>
public sealed class RoadNetwork
{
    private readonly HexMap _map;
    private readonly Dictionary<HexEdge, RoadSegment> _segments = new();
    private readonly List<RoadProject> _projects = new();

    public long Revision { get; private set; }
    /// <summary>Bumped only when active road topology changes (built/destroyed), not on ownership changes.</summary>
    public long TopologyRevision { get; private set; }
    public IReadOnlyDictionary<HexEdge, RoadSegment> Segments => _segments;
    public IReadOnlyList<RoadProject> Projects => _projects;

    public RoadNetwork(HexMap map)
    {
        _map = map;
    }

    public bool HasStaticRoad(Hex a, Hex b) => _map.HasRoad(a, b);

    public bool HasActiveRoad(Hex a, Hex b)
    {
        if (_map.HasRoad(a, b)) return true;
        return HasActiveSegment(a, b);
    }

    public bool HasActiveRoad(HexEdge edge) => HasActiveRoad(edge.A, edge.B);

    /// <summary>Checks only dynamic segments, for callers that already know the edge is not a static map road.</summary>
    internal bool HasActiveSegment(Hex a, Hex b) =>
        _segments.TryGetValue(new HexEdge(a, b), out RoadSegment? segment) &&
        segment.State == RoadSegmentState.Active;

    public RoadSegment? SegmentAt(HexEdge edge) =>
        _segments.TryGetValue(edge, out RoadSegment? segment) ? segment : null;

    internal void Put(RoadSegment segment) => _segments[segment.Edge] = segment;

    internal void AddProject(RoadProject project) => _projects.Add(project);

    internal void Touch() => Revision++;

    /// <summary>Marks a change that affects paths and supply reach (not just ownership).</summary>
    internal void TouchTopology()
    {
        Revision++;
        TopologyRevision++;
    }
}
