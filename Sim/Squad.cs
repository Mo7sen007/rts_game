namespace BreadAndPowder.Sim;

public enum SquadHungerState
{
    Normal,
    Hungry,
    Starving,
}

/// <summary>
/// A command squad: one token on the map, moving hex-to-hex along a planned
/// path. Food, hunger and health are updated by the simulation each tick.
/// </summary>
public sealed class Squad
{
    public int Id { get; }
    public string Name { get; }
    public Faction Owner { get; }

    private readonly PathMover _mover;

    public Hex Position => _mover.Position;
    public IReadOnlyList<Hex> Path => _mover.Path;
    public int StepProgress => _mover.StepProgress;
    public int CurrentStepCost => _mover.CurrentStepCost;
    public bool IsMoving => _mover.IsMoving;

    public char Badge => string.IsNullOrEmpty(Name) ? '?' : Name[0];

    public int CarriedFood { get; private set; }
    public int MaxCarriedFood { get; }
    public int HealthPermille { get; private set; }
    public int MaxHealthPermille { get; }
    public int TicksWithoutFood { get; private set; }
    public int HungryTicks { get; }
    public bool IsSupported { get; private set; }
    public bool IsHeadingToSupply { get; internal set; }
    public bool IsAlive => HealthPermille > 0;

    private readonly List<Hex> _guardTargets = new();
    public IReadOnlyList<Hex> GuardTargets => _guardTargets;
    public int GuardIndex { get; internal set; }
    /// <summary>True while this squad patrols a guarded stretch of road.</summary>
    public bool IsGuarding => _guardTargets.Count > 0;

    public bool IsOutOfFood => CarriedFood <= 0 && !IsSupported;
    public bool IsStarving => IsOutOfFood && TicksWithoutFood >= HungryTicks;
    public bool IsHungry => IsOutOfFood && !IsStarving;
    public SquadHungerState HungerState => IsStarving
        ? SquadHungerState.Starving
        : IsHungry
            ? SquadHungerState.Hungry
            : SquadHungerState.Normal;

    private int _eatCounter;

    internal Squad(int id, string name, Faction owner, Hex position, SquadRules rules)
    {
        Id = id;
        Name = name;
        Owner = owner;
        _mover = new PathMover(position);
        CarriedFood = rules.CarriedFood;
        MaxCarriedFood = rules.CarriedFood;
        HealthPermille = rules.MaxHealthPermille;
        MaxHealthPermille = rules.MaxHealthPermille;
        HungryTicks = rules.HungryTicks;
    }

    internal void SetPath(IReadOnlyList<Hex> path, Func<Hex, Hex, int> progressCost) =>
        _mover.SetPath(path, progressCost);

    internal void ClearPath() => _mover.ClearPath();

    internal bool Advance(Func<Hex, Hex, int> progressCost, Func<Hex, Hex, int> speedForStep) =>
        _mover.Advance(progressCost, speedForStep);

    internal void SetGuardOrder(IReadOnlyList<Hex> targets, int startIndex)
    {
        _guardTargets.Clear();
        _guardTargets.AddRange(targets);
        GuardIndex = _guardTargets.Count == 0 ? 0 : startIndex % _guardTargets.Count;
    }

    internal void ClearGuardOrder()
    {
        _guardTargets.Clear();
        GuardIndex = 0;
    }

    /// <summary>Returns true when this tick is a meal tick (every 10 s).</summary>
    internal bool TickEatCounter(int eatEveryTicks)
    {
        _eatCounter++;
        if (_eatCounter < eatEveryTicks) return false;
        _eatCounter = 0;
        return true;
    }

    internal void SetSupported(bool supported)
    {
        IsSupported = supported;
        if (supported) TicksWithoutFood = 0;
    }

    internal void EatFromField()
    {
        CarriedFood = MaxCarriedFood;
        TicksWithoutFood = 0;
    }

    internal void EatFromCarry()
    {
        if (CarriedFood > 0) CarriedFood--;
    }

    internal void UpdateHungerTimer()
    {
        if (IsOutOfFood) TicksWithoutFood++;
        else TicksWithoutFood = 0;
    }

    internal void ApplyStarvationDamage(int amount)
    {
        HealthPermille = Math.Max(0, HealthPermille - amount);
    }

    internal void AddCarriedFood(int amount)
    {
        if (amount <= 0) return;
        CarriedFood = Math.Min(MaxCarriedFood, CarriedFood + amount);
        if (CarriedFood > 0) TicksWithoutFood = 0;
    }

    /// <summary>Test/support hook for setting up hunger scenarios.</summary>
    internal void SetCarriedFood(int amount) =>
        CarriedFood = Math.Clamp(amount, 0, MaxCarriedFood);

    internal void SetHealth(int amount) =>
        HealthPermille = Math.Clamp(amount, 0, MaxHealthPermille);

    public override string ToString() => $"{Name} ({Owner}) at {Position}";
}
