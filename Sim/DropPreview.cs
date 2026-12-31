namespace BreadAndPowder.Sim;

public enum DropRejection
{
    None,
    OutOfBounds,
    Impassable,
    OccupiedByBuilding,
    OccupiedBySite,
    OccupiedByEnemySquad,
    PendingDrop,
    NoFoodSource,
    SourceNotUsable,
    NotEnoughTimber,
    NoPath,
}

public sealed class DropPreview
{
    public BuildingDef DropPointDef { get; }
    public Hex Target { get; }
    public Faction Owner { get; }
    public Building? Source { get; }
    public PathResult? Path { get; }
    public bool Legal { get; }
    public DropRejection Rejection { get; }
    public int FoodCost { get; }
    public int TimberCost { get; }
    public int RetainedFood { get; }
    public int RetainedTimber { get; }
    public int EtaTicks { get; }

    internal DropPreview(
        BuildingDef dropPointDef,
        Hex target,
        Faction owner,
        Building? source,
        PathResult? path,
        bool legal,
        DropRejection rejection,
        int foodCost,
        int timberCost,
        int retainedFood,
        int retainedTimber,
        int etaTicks)
    {
        DropPointDef = dropPointDef;
        Target = target;
        Owner = owner;
        Source = source;
        Path = path;
        Legal = legal;
        Rejection = rejection;
        FoodCost = foodCost;
        TimberCost = timberCost;
        RetainedFood = retainedFood;
        RetainedTimber = retainedTimber;
        EtaTicks = etaTicks;
    }
}
