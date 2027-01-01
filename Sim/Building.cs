namespace BreadAndPowder.Sim;

/// <summary>
/// A dynamic building. Starting towns are seeded from the map; warehouses and
/// depots are placed by the player. Construction is automatic for now.
/// </summary>
public sealed class Building
{
    public int Id { get; }
    public BuildingDef Def { get; private set; }
    public Faction Owner { get; private set; }
    public Hex Position { get; }

    public int FoodStock { get; private set; }
    /// <summary>Local building timber, currently used by drop points for camps.</summary>
    public int TimberStock { get; private set; }
    /// <summary>Structural hit points. Full at construction completion.</summary>
    public int Health { get; private set; }
    public int MaxHealth => Def.MaxHealth;
    public bool IsDestroyed => Health <= 0;
    private int _damageMilliHp;
    internal int DamageMilliHp => _damageMilliHp;
    public int ConstructionRemainingTicks { get; private set; }
    public bool IsComplete => ConstructionRemainingTicks == 0;
    /// <summary>True while an unblocked, active incoming shipment links this building.</summary>
    public bool IsLinked { get; private set; }
    /// <summary>True while any active incoming shipment (from a town or warehouse) targets this building.</summary>
    public bool HasIncomingRoute { get; private set; }
    /// <summary>Hysteresis state for the low-stock alert.</summary>
    internal bool LowStockArmed { get; set; }

    /// <summary>Ticks an enemy squad has occupied this building without defenders.</summary>
    public int CaptureProgressTicks { get; private set; }
    /// <summary>Faction currently occupying this building for a capture.</summary>
    public Faction CapturingFaction { get; private set; } = Faction.Neutral;

    public BuildingDef? UpgradeToDef { get; private set; }
    public int UpgradeRemainingTicks { get; private set; }
    public int UpgradeTotalTicks { get; private set; }
    public bool UpgradeRequiresSquad { get; private set; }
    public bool IsUpgrading => UpgradeToDef is not null;

    private readonly List<RecruitOrder> _recruitQueue = new();
    /// <summary>Paid squad orders, oldest first.</summary>
    public IReadOnlyList<RecruitOrder> RecruitQueue => _recruitQueue;
    /// <summary>Newly spawned squads path to this hex; null means stay at the town.</summary>
    public Hex? RallyPoint { get; private set; }
    public RecruitOrder? CurrentRecruit => _recruitQueue.Count > 0 ? _recruitQueue[0] : null;

    private readonly HashSet<Hex> _fieldHexes = new();
    private readonly HashSet<Hex> _fullFieldHexes = new();
    /// <summary>Effective supply field: coverage at the current stock band.</summary>
    public IReadOnlyCollection<Hex> FieldHexes => _fieldHexes;
    /// <summary>Full potential coverage at full stock, independent of current stock.</summary>
    public IReadOnlyCollection<Hex> FullFieldHexes => _fullFieldHexes;

    internal Building(
        int id,
        BuildingDef def,
        Faction owner,
        Hex position,
        bool complete,
        int initialFoodStock = 0)
    {
        Id = id;
        Def = def;
        Owner = owner;
        Position = position;
        Health = def.MaxHealth;

        if (complete)
        {
            ConstructionRemainingTicks = 0;
            FoodStock = Math.Clamp(initialFoodStock, 0, def.FoodStock);
        }
        else if (def.BuildTicks == 0)
        {
            ConstructionRemainingTicks = 0;
            FoodStock = 0;
        }
        else
        {
            ConstructionRemainingTicks = def.BuildTicks;
            FoodStock = 0;
        }
    }

    internal void TickConstruction()
    {
        if (IsComplete) return;

        ConstructionRemainingTicks--;
        if (ConstructionRemainingTicks == 0)
            FoodStock = 0;
    }

    public int FoodFreeCapacity => Math.Max(0, Def.FoodStock - FoodStock);

    internal int AddFood(int amount)
    {
        if (amount <= 0) return 0;
        int added = Math.Min(amount, FoodFreeCapacity);
        FoodStock += added;
        return added;
    }

    internal int ConsumeFood(int amount)
    {
        if (amount <= 0) return 0;
        int consumed = Math.Min(amount, FoodStock);
        FoodStock -= consumed;
        return consumed;
    }

    internal int AddTimber(int amount)
    {
        if (amount <= 0) return 0;
        TimberStock += amount;
        return amount;
    }

    internal int TakeTimber(int requested)
    {
        int taken = Math.Min(requested, TimberStock);
        TimberStock -= taken;
        return taken;
    }

    internal void StartUpgrade(BuildingDef target, bool requiresSquad)
    {
        UpgradeToDef = target;
        UpgradeRemainingTicks = target.BuildTicks;
        UpgradeTotalTicks = target.BuildTicks;
        UpgradeRequiresSquad = requiresSquad;
    }

    /// <summary>
    /// Advances an upgrade. A squad-required conversion pauses while no
    /// friendly squad is nearby. Returns true when the upgrade completes.
    /// </summary>
    internal bool TickUpgrade(bool squadNear)
    {
        if (!IsUpgrading) return false;
        if (UpgradeRequiresSquad && !squadNear) return false;

        UpgradeRemainingTicks--;
        if (UpgradeRemainingTicks > 0) return false;

        int oldMax = Def.MaxHealth;
        int newMax = UpgradeToDef!.MaxHealth;
        if (oldMax > 0 && newMax != oldMax)
            Health = Math.Clamp((int)((long)Health * newMax / oldMax), 1, newMax);

        Def = UpgradeToDef!;
        FoodStock = Math.Min(FoodStock, Def.FoodStock);
        TimberStock = 0;
        UpgradeToDef = null;
        UpgradeRemainingTicks = 0;
        UpgradeTotalTicks = 0;
        UpgradeRequiresSquad = false;
        return true;
    }

    internal void SetCapturing(Faction faction) => CapturingFaction = faction;

    internal void AdvanceCapture(int maxTicks) =>
        CaptureProgressTicks = Math.Min(maxTicks, CaptureProgressTicks + 1);

    internal void ResetCaptureProgress()
    {
        CaptureProgressTicks = 0;
        CapturingFaction = Faction.Neutral;
    }

    /// <summary>Hands the building to a capturing faction, cancelling its orders and queues.</summary>
    internal void CaptureBy(Faction newOwner)
    {
        Owner = newOwner;
        CaptureProgressTicks = 0;
        CapturingFaction = Faction.Neutral;
        UpgradeToDef = null;
        UpgradeRemainingTicks = 0;
        UpgradeTotalTicks = 0;
        UpgradeRequiresSquad = false;
        _recruitQueue.Clear();
        RallyPoint = null;
        IsLinked = false;
        HasIncomingRoute = false;
        FoodStock = Math.Min(FoodStock, Def.FoodStock);
    }

    public double UpgradeProgress => UpgradeTotalTicks <= 0
        ? 0.0
        : 1.0 - (double)UpgradeRemainingTicks / UpgradeTotalTicks;

    /// <summary>
    /// Damage arrives in thousandths of a hit point so seeded damage variance
    /// survives integer math. Returns the whole HP actually removed.
    /// </summary>
    internal int ApplyDamage(int milliHp)
    {
        if (milliHp <= 0 || !IsComplete || IsDestroyed) return 0;
        _damageMilliHp += milliHp;
        int whole = _damageMilliHp / 1000;
        if (whole <= 0) return 0;
        _damageMilliHp -= whole * 1000;
        int before = Health;
        Health = Math.Max(0, Health - whole);
        return before - Health;
    }

    public float HealthFraction => MaxHealth <= 0
        ? 0f
        : Math.Clamp((float)Health / MaxHealth, 0f, 1f);

    internal void EnqueueRecruit(RecruitOrder order) => _recruitQueue.Add(order);

    internal RecruitOrder? RemoveLastRecruit()
    {
        if (_recruitQueue.Count == 0) return null;
        RecruitOrder order = _recruitQueue[^1];
        _recruitQueue.RemoveAt(_recruitQueue.Count - 1);
        return order;
    }

    internal void RemoveRecruitAt(int index)
    {
        if (index < 0 || index >= _recruitQueue.Count) return;
        _recruitQueue.RemoveAt(index);
    }

    internal void ClearRecruitQueue() => _recruitQueue.Clear();

    internal void SetRallyPoint(Hex? hex) => RallyPoint = hex;

    internal void TickRecruit()
    {
        if (_recruitQueue.Count == 0) return;
        RecruitOrder order = _recruitQueue[0];
        if (order.TicksRemaining > 0) order.TicksRemaining--;
    }

    internal void SetSupply(bool linked, HashSet<Hex> fieldHexes, HashSet<Hex> fullFieldHexes)
    {
        IsLinked = linked;
        _fieldHexes.Clear();
        _fieldHexes.UnionWith(fieldHexes);
        _fullFieldHexes.Clear();
        _fullFieldHexes.UnionWith(fullFieldHexes);
    }

    internal void SetRouteState(bool hasIncomingRoute, bool linked)
    {
        HasIncomingRoute = hasIncomingRoute;
        IsLinked = linked;
    }

    public override string ToString() =>
        $"{Def.Name} #{Id} ({Owner}) at {Position}" +
        (IsComplete ? string.Empty : $" [{ConstructionRemainingTicks} ticks left]");
}
