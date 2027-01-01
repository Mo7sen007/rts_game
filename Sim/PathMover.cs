namespace BreadAndPowder.Sim;

/// <summary>
/// Shared fixed-tick path follower for squads and wagons. Positions move only
/// when the accumulated progress reaches the next step's cost. Step costs and
/// per-tick speed are supplied by the caller so roads can change the pace.
/// </summary>
internal sealed class PathMover
{
    private readonly List<Hex> _path = new();

    public Hex Position { get; private set; }
    public IReadOnlyList<Hex> Path => _path;
    public int StepProgress { get; private set; }
    public int CurrentStepCost { get; private set; }
    public bool IsMoving => _path.Count > 0;

    public PathMover(Hex start) => Position = start;

    internal void SetPath(IReadOnlyList<Hex> path, Func<Hex, Hex, int> progressCost)
    {
        // Re-planning mid-step must not rewind the visual position to the
        // last completed hex. Carry the same fraction of progress onto the
        // new first step; this removes the "snap back" when a destination
        // changes or a wagon route is recalculated.
        int newCost = path.Count == 0 ? 0 : progressCost(Position, path[0]);
        int carry = 0;
        if (_path.Count > 0 && newCost > 0 && CurrentStepCost > 0)
            carry = (int)Math.Clamp(
                (long)StepProgress * newCost / CurrentStepCost, 0, newCost);

        _path.Clear();
        _path.AddRange(path);
        StepProgress = carry;
        CurrentStepCost = newCost;
    }

    internal void ClearPath()
    {
        _path.Clear();
        StepProgress = 0;
        CurrentStepCost = 0;
    }

    internal bool Advance(Func<Hex, Hex, int> progressCost, Func<Hex, Hex, int> speedForStep)
    {
        if (_path.Count == 0) return false;

        bool moved = false;
        StepProgress += speedForStep(Position, _path[0]);

        while (_path.Count > 0 && StepProgress >= CurrentStepCost)
        {
            StepProgress -= CurrentStepCost;
            Position = _path[0];
            _path.RemoveAt(0);
            moved = true;

            if (_path.Count == 0)
            {
                StepProgress = 0;
                CurrentStepCost = 0;
            }
            else
            {
                CurrentStepCost = progressCost(Position, _path[0]);
            }
        }

        return moved;
    }
}
