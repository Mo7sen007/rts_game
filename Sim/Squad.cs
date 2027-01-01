namespace BreadAndPowder.Sim;

public enum SquadHungerState
{
    Normal,
    Hungry,
    Starving,
}

/// <summary>How a ground move order treats enemies met on the way.</summary>
public enum SquadMoveMode
{
    /// <summary>No ground order; normal auto-engagement.</summary>
    Idle,
    /// <summary>Walk only: no auto-attacks (archers hold fire).</summary>
    Move,
    /// <summary>Stop and fight enemies in range, then resume to the target.</summary>
    AttackMove,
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

    /// <summary>Unit type data (speed, range, counters, meal size, costs).</summary>
    public SquadTypeDef Def { get; }
    public SquadType Type => Def.Type;

    // ---------------------------------------------------------------- combat
    /// <summary>Current auto-acquired or focused target, for icons and focus lines.</summary>
    public int CombatTargetId { get; private set; }
    /// <summary>Player-ordered priority target; cleared when it dies or a move is ordered.</summary>
    public int FocusTargetId { get; private set; }
    /// <summary>Enemy that last attacked this squad; it engages/chases it when nothing is in range.</summary>
    public int EngageTargetId { get; private set; }
    /// <summary>Player-ordered building target (siege); cleared when it falls.</summary>
    public int FocusBuildingId { get; private set; }
    /// <summary>Simulation tick of the last attack dealt or taken.</summary>
    public long LastCombatTick { get; private set; }
    /// <summary>Earliest tick a failed/out-of-range focus chase may repath.</summary>
    internal long NextFocusPathTick;
    public bool IsRouting { get; private set; }
    public int RoutBuildingId { get; private set; }
    /// <summary>True until the squad routs once; re-armed by healing above the rout threshold.</summary>
    public bool RoutArmed { get; private set; } = true;
    /// <summary>True until a retreat order reaches its fallback building.</summary>
    public bool IsRetreating { get; private set; }
    /// <summary>Ticks remaining before the squad may attack again.</summary>
    public int AttackCooldownTicks { get; private set; }
    /// <summary>Consecutive ticks the squad has been stationary (archer shot setup).</summary>
    public int StillTicks { get; private set; }
    /// <summary>Ticks remaining of the plain-Move-out-of-melee damage-taken penalty.</summary>
    public int DisengagePenaltyTicks { get; private set; }
    /// <summary>Hex steps completed since this squad last attacked (cavalry charge buildup).</summary>
    public int ChargeHexesMoved { get; private set; }
    /// <summary>Ticks before this cavalry squad may charge again.</summary>
    public int ChargeCooldownTicks { get; private set; }
    /// <summary>True when a braced pikeman cancelled a charge and its next hit deals bonus damage.</summary>
    public bool BraceBonusArmed { get; private set; }
    /// <summary>Ticks remaining of archer volley slow (refreshed, never stacked).</summary>
    public int SlowTicksRemaining { get; private set; }

    // ---------------------------------------------------------------- orders
    /// <summary>Current ground-order behaviour; cleared when the path ends.</summary>
    public SquadMoveMode MoveMode { get; private set; } = SquadMoveMode.Idle;
    /// <summary>Speed cap from a group order (0 = no cap), so the group keeps pace.</summary>
    public int PaceLimit { get; private set; }
    /// <summary>True while an attack-move is waiting for an in-range fight to end.</summary>
    public bool HoldingForCombat { get; private set; }
    /// <summary>True while the current path is a combat chase toward a target.</summary>
    public bool IsChasingCombatTarget { get; private set; }

    private int _damageMilliCarry;
    internal int DamageMilliCarry => _damageMilliCarry;

    private readonly List<Hex> _guardTargets = new();
    public IReadOnlyList<Hex> GuardTargets => _guardTargets;
    public int GuardIndex { get; internal set; }
    /// <summary>True while this squad patrols a guarded stretch of road.</summary>
    public bool IsGuarding => _guardTargets.Count > 0;

    /// <summary>Shared group identifier for combined squads; 0 means independent.</summary>
    public int GroupId { get; private set; }
    public bool IsInGroup => GroupId > 0;

    public bool IsOutOfFood => CarriedFood <= 0 && !IsSupported;
    public bool IsStarving => IsOutOfFood && TicksWithoutFood >= HungryTicks;
    public bool IsHungry => IsOutOfFood && !IsStarving;
    public SquadHungerState HungerState => IsStarving
        ? SquadHungerState.Starving
        : IsHungry
            ? SquadHungerState.Hungry
            : SquadHungerState.Normal;

    private int _eatCounter;
    internal int EatCounter => _eatCounter;

    internal Squad(
        int id,
        string name,
        Faction owner,
        Hex position,
        SquadRules rules,
        SquadTypeDef def,
        int stillTicksReady)
    {
        Id = id;
        Name = name;
        Owner = owner;
        Def = def;
        _mover = new PathMover(position);
        CarriedFood = rules.CarriedFood;
        MaxCarriedFood = rules.CarriedFood;
        HealthPermille = def.MaxHealthPermille;
        MaxHealthPermille = def.MaxHealthPermille;
        HungryTicks = rules.HungryTicks;
        // Squads that have not moved yet are already "set" and may fire at once.
        StillTicks = stillTicksReady;
    }

    internal void SetPath(IReadOnlyList<Hex> path, Func<Hex, Hex, int> progressCost)
    {
        _mover.SetPath(path, progressCost);
        ClearMoveOrder();
        IsChasingCombatTarget = false;
    }

    /// <summary>Sets a path toward a focus/engage target (distinct from orders).</summary>
    internal void SetChasePath(IReadOnlyList<Hex> path, Func<Hex, Hex, int> progressCost)
    {
        _mover.SetPath(path, progressCost);
        ClearMoveOrder();
        IsChasingCombatTarget = true;
    }

    internal void ClearPath()
    {
        _mover.ClearPath();
        ClearMoveOrder();
        IsChasingCombatTarget = false;
    }

    internal void ClearCombatChase() => IsChasingCombatTarget = false;

    /// <summary>Starts a player group ground order with a shared pace cap.</summary>
    internal void BeginMoveOrder(SquadMoveMode mode, int paceLimit)
    {
        MoveMode = mode;
        PaceLimit = Math.Max(0, paceLimit);
        HoldingForCombat = false;
    }

    internal void SetHoldingForCombat(bool holding) => HoldingForCombat = holding;

    internal void ClearMoveOrder()
    {
        MoveMode = SquadMoveMode.Idle;
        PaceLimit = 0;
        HoldingForCombat = false;
    }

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

    internal void SetGroupId(int groupId) => GroupId = Math.Max(0, groupId);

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

    internal void EatFromCarry(int amount = 1)
    {
        if (amount <= 0) return;
        CarriedFood = Math.Max(0, CarriedFood - amount);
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

    /// <summary>
    /// Combat damage arrives in thousandths of a health-permille so the ±10%
    /// seeded variance is preserved without floating point (4000 = 0.4 HP).
    /// Fractions carry to the next hit.
    /// </summary>
    internal void ApplyCombatDamage(int milliPermille)
    {
        if (milliPermille <= 0) return;
        _damageMilliCarry += milliPermille;
        int whole = _damageMilliCarry / 1000;
        if (whole <= 0) return;
        _damageMilliCarry -= whole * 1000;
        HealthPermille = Math.Max(0, HealthPermille - whole);
    }

    internal void Heal(int permille)
    {
        if (permille <= 0 || !IsAlive) return;
        HealthPermille = Math.Min(MaxHealthPermille, HealthPermille + permille);
    }

    internal void MarkCombat(long tick)
    {
        LastCombatTick = tick;
    }

    internal void SetCombatTarget(int squadId) => CombatTargetId = squadId;

    internal void SetFocusTarget(int squadId)
    {
        FocusTargetId = squadId;
        FocusBuildingId = 0;
    }

    internal void SetFocusBuilding(int buildingId)
    {
        FocusBuildingId = buildingId;
        FocusTargetId = 0;
        CombatTargetId = 0;
    }

    internal void ClearFocusTarget() => FocusTargetId = 0;

    internal void Engage(int attackerId) => EngageTargetId = attackerId;

    internal void ClearEngageTarget() => EngageTargetId = 0;

    internal void ClearFocusBuilding() => FocusBuildingId = 0;

    internal void BeginRout(int buildingId)
    {
        GroupId = 0;
        IsRouting = true;
        RoutBuildingId = buildingId;
        RoutArmed = false;
        FocusTargetId = 0;
        FocusBuildingId = 0;
        CombatTargetId = 0;
        EngageTargetId = 0;
        ChargeHexesMoved = 0;
        ClearGuardOrder();
    }

    internal void ClearRout()
    {
        IsRouting = false;
        RoutBuildingId = 0;
    }

    internal void RearmRout() => RoutArmed = true;

    internal void BeginRetreat()
    {
        GroupId = 0;
        IsRetreating = true;
        FocusTargetId = 0;
        FocusBuildingId = 0;
        CombatTargetId = 0;
        EngageTargetId = 0;
        ChargeHexesMoved = 0;
        IsHeadingToSupply = false;
    }

    internal void ClearRetreat()
    {
        IsRetreating = false;
        DisengagePenaltyTicks = 0;
    }

    internal void TickAttackCooldown()
    {
        if (AttackCooldownTicks > 0) AttackCooldownTicks--;
    }

    internal void StartAttackCooldown(int ticks) =>
        AttackCooldownTicks = Math.Max(0, ticks);

    public bool CanAttack => AttackCooldownTicks <= 0;

    internal void ResetStillTicks() => StillTicks = 0;

    internal void TickStillTicks(int cap)
    {
        if (StillTicks < cap) StillTicks++;
    }

    internal void BeginDisengagePenalty(int ticks) =>
        DisengagePenaltyTicks = Math.Max(DisengagePenaltyTicks, Math.Max(0, ticks));

    internal void TickDisengagePenalty()
    {
        if (DisengagePenaltyTicks > 0) DisengagePenaltyTicks--;
    }

    internal void AddChargeHexMoved() => ChargeHexesMoved++;

    internal void ResetChargeHexes() => ChargeHexesMoved = 0;

    internal void TickChargeCooldown()
    {
        if (ChargeCooldownTicks > 0) ChargeCooldownTicks--;
    }

    internal void StartChargeCooldown(int ticks) =>
        ChargeCooldownTicks = Math.Max(0, ticks);

    internal void ArmBraceBonus() => BraceBonusArmed = true;

    internal void ConsumeBraceBonus() => BraceBonusArmed = false;

    internal void ApplySlow(int ticks) =>
        SlowTicksRemaining = Math.Max(SlowTicksRemaining, Math.Max(0, ticks));

    internal void TickSlow()
    {
        if (SlowTicksRemaining > 0) SlowTicksRemaining--;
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

    /// <summary>Test hook for jumping straight to hungry/starving states.</summary>
    internal void SetTicksWithoutFoodForTesting(int ticks) =>
        TicksWithoutFood = Math.Max(0, ticks);

    internal void SetHealth(int amount) =>
        HealthPermille = Math.Clamp(amount, 0, MaxHealthPermille);

    public override string ToString() => $"{Name} ({Owner}) at {Position}";
}
