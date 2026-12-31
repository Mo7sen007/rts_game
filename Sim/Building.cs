namespace BreadAndPowder.Sim;

/// <summary>
/// A dynamic building. Starting towns are seeded from the map; warehouses and
/// depots are placed by the player. Construction is automatic for now.
/// </summary>
public sealed class Building
{
    public int Id { get; }
    public BuildingDef Def { get; private set; }
    public Faction Owner { get; }
    public Hex Position { get; }

    public int FoodStock { get; private set; }
    /// <summary>Local building timber, currently used by drop points for camps.</summary>
    public int TimberStock { get; private set; }
    public int ConstructionRemainingTicks { get; private set; }
    public bool IsComplete => ConstructionRemainingTicks == 0;
    /// <summary>True while an unblocked, active incoming shipment links this building.</summary>
    public bool IsLinked { get; private set; }
    /// <summary>True while any active incoming shipment (from a town or warehouse) targets this building.</summary>
    public bool HasIncomingRoute { get; private set; }
    /// <summary>Hysteresis state for the low-stock alert.</summary>
    internal bool LowStockArmed { get; set; }

    public BuildingDef? UpgradeToDef { get; private set; }
    public int UpgradeRemainingTicks { get; private set; }
    public int UpgradeTotalTicks { get; private set; }
    public bool UpgradeRequiresSquad { get; private set; }
    public bool IsUpgrading => UpgradeToDef is not null;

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

        Def = UpgradeToDef!;
        FoodStock = Math.Min(FoodStock, Def.FoodStock);
        TimberStock = 0;
        UpgradeToDef = null;
        UpgradeRemainingTicks = 0;
        UpgradeTotalTicks = 0;
        UpgradeRequiresSquad = false;
        return true;
    }

    public double UpgradeProgress => UpgradeTotalTicks <= 0
        ? 0.0
        : 1.0 - (double)UpgradeRemainingTicks / UpgradeTotalTicks;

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
