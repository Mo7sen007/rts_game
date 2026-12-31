namespace BreadAndPowder.Sim;

public enum DropWagonPhase
{
    Outbound,
    Waiting,
    Returning,
}

/// <summary>
/// Special one-shot wagon for a player-requested drop point. It carries both
/// food and timber, waits for a friendly squad, and returns its cargo if nobody
/// accepts the drop.
/// </summary>
public sealed class DropWagon
{
    public int Id { get; }
    public Faction Owner { get; }
    public int SourceBuildingId { get; }
    public Hex Target { get; }
    public int FoodCargo { get; private set; }
    public int TimberCargo { get; private set; }
    public int OriginalFood { get; }
    public int OriginalTimber { get; }
    public DropWagonPhase Phase { get; internal set; } = DropWagonPhase.Outbound;
    public int WaitTicksRemaining { get; internal set; }
    public int DropPointBuildingId { get; internal set; }

    private readonly PathMover _mover;

    public Hex Position => _mover.Position;
    public IReadOnlyList<Hex> Path => _mover.Path;
    public int StepProgress => _mover.StepProgress;
    public int CurrentStepCost => _mover.CurrentStepCost;
    public bool IsMoving => _mover.IsMoving;

    internal DropWagon(
        int id,
        Faction owner,
        int sourceBuildingId,
        Hex target,
        Hex start,
        int food,
        int timber)
    {
        Id = id;
        Owner = owner;
        SourceBuildingId = sourceBuildingId;
        Target = target;
        OriginalFood = food;
        OriginalTimber = timber;
        FoodCargo = food;
        TimberCargo = timber;
        _mover = new PathMover(start);
    }

    internal void SetPath(IReadOnlyList<Hex> path, Func<Hex, Hex, int> progressCost) =>
        _mover.SetPath(path, progressCost);

    internal void ClearPath() => _mover.ClearPath();

    internal bool Advance(Func<Hex, Hex, int> progressCost, Func<Hex, Hex, int> speedForStep) =>
        _mover.Advance(progressCost, speedForStep);

    internal void SetCargo(int food, int timber)
    {
        FoodCargo = Math.Max(0, food);
        TimberCargo = Math.Max(0, timber);
    }

    internal void RestoreOriginalCargo()
    {
        FoodCargo = OriginalFood;
        TimberCargo = OriginalTimber;
    }

    internal void ClearCargo()
    {
        FoodCargo = 0;
        TimberCargo = 0;
    }
}
