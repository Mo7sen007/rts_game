namespace BreadAndPowder.Sim;

public enum RecruitRejection
{
    None,
    NotFound,
    WrongOwner,
    NotTown,
    NotComplete,
    LimitReached,
    NotEnoughFood,
    NotEnoughTimber,
    NotEnoughIron,
    RequiresWorkshop,
    UnknownType,
}

/// <summary>One squad being trained at a town (paid when queued).</summary>
public sealed class RecruitOrder
{
    public SquadType Type { get; }
    public string Name { get; }
    public int TotalTicks { get; }
    public int TicksRemaining { get; internal set; }
    /// <summary>True once training finished but no free adjacent hex was available.</summary>
    public bool ReadyToDeploy => TicksRemaining <= 0;

    internal RecruitOrder(SquadType type, string name, int totalTicks)
    {
        Type = type;
        Name = name;
        TotalTicks = totalTicks;
        TicksRemaining = totalTicks;
    }
}

/// <summary>Result of asking whether a squad can be recruited now.</summary>
public sealed class RecruitPreview
{
    public Building Town { get; }
    public SquadType Type { get; }
    public int FoodCost { get; }
    public int TimberCost { get; }
    public int IronCost { get; }
    public int Ticks { get; }
    public bool Legal { get; }
    public RecruitRejection Rejection { get; }

    internal RecruitPreview(
        Building town,
        SquadType type,
        int foodCost,
        int timberCost,
        int ironCost,
        int ticks,
        bool legal,
        RecruitRejection rejection)
    {
        Town = town;
        Type = type;
        FoodCost = foodCost;
        TimberCost = timberCost;
        IronCost = ironCost;
        Ticks = ticks;
        Legal = legal;
        Rejection = rejection;
    }
}
