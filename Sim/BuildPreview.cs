namespace BreadAndPowder.Sim;

public enum BuildRejection
{
    None,
    UnknownType,
    NotBuildable,
    OutOfBounds,
    Impassable,
    OccupiedByBuilding,
    OccupiedBySite,
    OccupiedBySquad,
    PendingDrop,
    NotEnoughTimber,
    TerrainMismatch,
    RequiresWarehouse,
    TooCloseToExtractor,
}

/// <summary>
/// Result of asking "what would happen if I placed this building here?".
/// Used by the build-mode ghost and by the placement command.
/// </summary>
public sealed class BuildPreview
{
    public BuildingDef Def { get; }
    public Hex Position { get; }
    public Faction Owner { get; }
    public bool Legal { get; }
    public BuildRejection Rejection { get; }
    public bool Linked { get; }
    public IReadOnlyCollection<Hex> FieldHexes { get; }

    public int TimberCost => Def.TimberCost;
    public int BuildTicks => Def.BuildTicks;

    internal BuildPreview(
        BuildingDef def,
        Hex position,
        Faction owner,
        bool legal,
        BuildRejection rejection,
        bool linked,
        IReadOnlyCollection<Hex> fieldHexes)
    {
        Def = def;
        Position = position;
        Owner = owner;
        Legal = legal;
        Rejection = rejection;
        Linked = linked;
        FieldHexes = fieldHexes;
    }
}

/// <summary>
/// Result of asking "what would happen if I placed a farm/logging post here?".
/// Used by the extractor placement ghost and by the placement command.
/// </summary>
public sealed class ExtractorPreview
{
    public ExtractorDef Def { get; }
    public Hex Position { get; }
    public Faction Owner { get; }
    public bool Legal { get; }
    public BuildRejection Rejection { get; }

    public int TimberCost => Def.TimberCost;
    public int BuildTicks => Def.BuildTicks;

    internal ExtractorPreview(
        ExtractorDef def,
        Hex position,
        Faction owner,
        bool legal,
        BuildRejection rejection)
    {
        Def = def;
        Position = position;
        Owner = owner;
        Legal = legal;
        Rejection = rejection;
    }
}
