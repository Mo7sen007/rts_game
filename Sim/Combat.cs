namespace BreadAndPowder.Sim;

/// <summary>The three Stage 1 unit types. Counters form a cycle: pike → horse → bow → pike.</summary>
public enum SquadType
{
    Pikeman,
    Cavalry,
    Archer,
    Catapult,
}

/// <summary>Per-type unit data from balance.json (costs are used by later stages).</summary>
public sealed class SquadTypeDef
{
    public SquadType Type { get; }
    public string Key { get; }
    public string Name { get; }
    public int FoodCost { get; }
    public int TimberCost { get; }
    /// <summary>Iron cost for stronger units and siege; ordinary infantry use 0.</summary>
    public int IronCost { get; }
    /// <summary>Multiplier on the base squad speed (1000 = normal).</summary>
    public int SpeedPermille { get; }
    /// <summary>Rations eaten per meal (cavalry eats double).</summary>
    public int MealSize { get; }
    /// <summary>Attack range in hexes (1 = adjacent melee).</summary>
    public int Range { get; }
    /// <summary>Damage multiplier while fighting in melee (archers halve it).</summary>
    public int MeleeDamagePermille { get; }
    /// <summary>Base damage in HP per second against squads.</summary>
    public int DamagePerSecond { get; }
    /// <summary>Base damage in HP per second against buildings (catapults); 0 uses melee damage × the building multiplier.</summary>
    public int BuildingDamagePerSecond { get; }
    /// <summary>Maximum squad hit points in health-permille (1000 = 100 HP).</summary>
    public int MaxHealthPermille { get; }
    /// <summary>Terrain code where this unit deals bonus damage, or null.</summary>
    public char? FavoredTerrain { get; }
    /// <summary>Damage multiplier while attacking from its favored terrain (1000 = no bonus).</summary>
    public int FavoredTerrainDamagePermille { get; }
    /// <summary>The type this unit counters, or null.</summary>
    public SquadType? Counters { get; }
    /// <summary>The type that counters this unit, or null. Derived from the cycle.</summary>
    public SquadType? CounteredBy { get; internal set; }

    internal SquadTypeDef(
        SquadType type,
        string key,
        string name,
        int foodCost,
        int timberCost,
        int ironCost,
        int speedPermille,
        int mealSize,
        int range,
        int meleeDamagePermille,
        int damagePerSecond,
        int buildingDamagePerSecond,
        int maxHealthPermille,
        char? favoredTerrain,
        int favoredTerrainDamagePermille,
        SquadType? counters)
    {
        Type = type;
        Key = key;
        Name = name;
        FoodCost = foodCost;
        TimberCost = timberCost;
        IronCost = ironCost;
        SpeedPermille = speedPermille;
        MealSize = mealSize;
        Range = range;
        MeleeDamagePermille = meleeDamagePermille;
        DamagePerSecond = damagePerSecond;
        BuildingDamagePerSecond = buildingDamagePerSecond;
        MaxHealthPermille = maxHealthPermille;
        FavoredTerrain = favoredTerrain;
        FavoredTerrainDamagePermille = favoredTerrainDamagePermille;
        Counters = counters;
    }
}

/// <summary>Combat tuning from balance.json.</summary>
public sealed class CombatRules
{
    /// <summary>Base damage in health points per second (100 HP per squad).</summary>
    public int DamagePerSecond { get; }
    /// <summary>Seeded per-attack damage variance, permille (100 = ±10%).</summary>
    public int DamageVariancePermille { get; }
    public int CounterDamagePermille { get; }
    public int CounteredDamagePermille { get; }
    public int SuppliedDamagePermille { get; }
    public int SuppliedDefensePermille { get; }
    public int HungryDamagePermille { get; }
    public int StarvingDamagePermille { get; }
    public int RoutHealthPermille { get; }
    /// <summary>Damage multiplier on a cavalry charge hit (2500 = 2.5x).</summary>
    public int ChargeDamagePermille { get; }
    /// <summary>Hexes a cavalry squad must move since its last attack to charge.</summary>
    public int ChargeMinHexes { get; }
    /// <summary>Cooldown before a cavalry squad can charge again.</summary>
    public int ChargeCooldownTicks { get; }
    /// <summary>Still ticks a pikeman needs to be braced.</summary>
    public int BraceStillTicks { get; }
    /// <summary>Damage multiplier on a braced pikeman's next hit after cancelling a charge (1500 = 1.5x).</summary>
    public int BraceDamagePermille { get; }
    /// <summary>Movement speed reduction applied by archer arrows to pikemen (200 = 20% slower).</summary>
    public int VolleySlowPermille { get; }
    /// <summary>How long volley pressure lasts (refreshed, never stacked).</summary>
    public int VolleySlowTicks { get; }
    /// <summary>Speed multiplier while retreating to a fallback (1300 = 30% faster).</summary>
    public int RetreatSpeedPermille { get; }
    /// <summary>Damage-taken multiplier while retreating (750 = 25% less).</summary>
    public int RetreatDamageTakenPermille { get; }
    /// <summary>How long a plain Move out of melee keeps its extra damage-taken penalty.</summary>
    public int MoveOutOfMeleeTicks { get; }
    public int MoveOutOfMeleeDamageTakenPermille { get; }
    /// <summary>Ticks between a squad's attacks; damage per hit scales so DPS is unchanged.</summary>
    public int AttackIntervalTicks { get; }
    /// <summary>Still ticks an archer needs after moving before its first ranged shot.</summary>
    public int ArcherStillTicksBeforeShot { get; }
    /// <summary>How far a routing squad with no fallback building searches for a flee hex.</summary>
    public int RoutFleeRadius { get; }
    public int RegenPerSecond { get; }
    /// <summary>Ticks out of combat before supplied healing starts.</summary>
    public int OutOfCombatTicks { get; }
    /// <summary>Hex radius used to group one battle cluster.</summary>
    public int BattleRadius { get; }
    /// <summary>How long a battle persists after the last attack.</summary>
    public int BattleLingerTicks { get; }
    /// <summary>Fraction of melee damage ordinary squads deal to buildings (250 = 25%).</summary>
    public int BuildingDamagePermille { get; }
    /// <summary>Damage-taken multiplier for defenders next to a friendly town (750 = 25% less).</summary>
    public int TownWallDefensePermille { get; }
    /// <summary>How close a defender must be to the town for its wall bonus.</summary>
    public int TownWallRadius { get; }

    internal CombatRules(
        int damagePerSecond,
        int damageVariancePermille,
        int counterDamagePermille,
        int counteredDamagePermille,
        int suppliedDamagePermille,
        int suppliedDefensePermille,
        int hungryDamagePermille,
        int starvingDamagePermille,
        int routHealthPermille,
        int chargeDamagePermille,
        int chargeMinHexes,
        int chargeCooldownTicks,
        int braceStillTicks,
        int braceDamagePermille,
        int volleySlowPermille,
        int volleySlowTicks,
        int retreatSpeedPermille,
        int retreatDamageTakenPermille,
        int moveOutOfMeleeTicks,
        int moveOutOfMeleeDamageTakenPermille,
        int attackIntervalTicks,
        int archerStillTicksBeforeShot,
        int routFleeRadius,
        int regenPerSecond,
        int outOfCombatTicks,
        int battleRadius,
        int battleLingerTicks,
        int buildingDamagePermille,
        int townWallDefensePermille,
        int townWallRadius)
    {
        DamagePerSecond = damagePerSecond;
        DamageVariancePermille = damageVariancePermille;
        CounterDamagePermille = counterDamagePermille;
        CounteredDamagePermille = counteredDamagePermille;
        SuppliedDamagePermille = suppliedDamagePermille;
        SuppliedDefensePermille = suppliedDefensePermille;
        HungryDamagePermille = hungryDamagePermille;
        StarvingDamagePermille = starvingDamagePermille;
        RoutHealthPermille = routHealthPermille;
        ChargeDamagePermille = chargeDamagePermille;
        ChargeMinHexes = chargeMinHexes;
        ChargeCooldownTicks = chargeCooldownTicks;
        BraceStillTicks = braceStillTicks;
        BraceDamagePermille = braceDamagePermille;
        VolleySlowPermille = volleySlowPermille;
        VolleySlowTicks = volleySlowTicks;
        RetreatSpeedPermille = retreatSpeedPermille;
        RetreatDamageTakenPermille = retreatDamageTakenPermille;
        MoveOutOfMeleeTicks = moveOutOfMeleeTicks;
        MoveOutOfMeleeDamageTakenPermille = moveOutOfMeleeDamageTakenPermille;
        AttackIntervalTicks = attackIntervalTicks;
        ArcherStillTicksBeforeShot = archerStillTicksBeforeShot;
        RoutFleeRadius = routFleeRadius;
        RegenPerSecond = regenPerSecond;
        OutOfCombatTicks = outOfCombatTicks;
        BattleRadius = battleRadius;
        BattleLingerTicks = battleLingerTicks;
        BuildingDamagePermille = buildingDamagePermille;
        TownWallDefensePermille = townWallDefensePermille;
        TownWallRadius = townWallRadius;
    }
}

/// <summary>Recruiting costs, queue timing and army caps.</summary>
public sealed class RecruitRules
{
    /// <summary>Training time per squad, in simulation ticks.</summary>
    public int TicksPerSquad { get; }
    public int BaseSquadLimit { get; }
    public int WarehouseSquadLimitBonus { get; }

    internal RecruitRules(int ticksPerSquad, int baseSquadLimit, int warehouseSquadLimitBonus)
    {
        TicksPerSquad = ticksPerSquad;
        BaseSquadLimit = baseSquadLimit;
        WarehouseSquadLimitBonus = warehouseSquadLimitBonus;
    }
}

public enum CombatAttackKind
{
    Melee,
    Arrow,
    Charge,
    Catapult,
}

/// <summary>One resolved attack against a building, for presentation.</summary>
public sealed class BuildingStrike
{
    public int AttackerId { get; }
    public int BuildingId { get; }
    public Faction AttackerOwner { get; }
    public CombatAttackKind Kind { get; }
    public Hex From { get; }
    public Hex To { get; }
    /// <summary>Damage in thousandths of a hit point.</summary>
    public int DamageMilliHp { get; }
    public bool BuildingDestroyed { get; internal set; }

    internal BuildingStrike(
        int attackerId,
        int buildingId,
        Faction attackerOwner,
        CombatAttackKind kind,
        Hex from,
        Hex to,
        int damageMilliHp)
    {
        AttackerId = attackerId;
        BuildingId = buildingId;
        AttackerOwner = attackerOwner;
        Kind = kind;
        From = from;
        To = to;
        DamageMilliHp = damageMilliHp;
    }
}

/// <summary>
/// One resolved attack in the current tick, kept for presentation. Damage is in
/// thousandths of a health-permille (so 4000 = 4 permille = 0.4 HP).
/// </summary>
public sealed class CombatStrike
{
    public int AttackerId { get; }
    public int TargetId { get; }
    public Faction AttackerOwner { get; }
    public Faction TargetOwner { get; }
    public SquadType AttackerType { get; }
    public SquadType TargetType { get; }
    public CombatAttackKind Kind { get; }
    public Hex From { get; }
    public Hex To { get; }
    public int DamageMilliPermille { get; }
    public bool TargetDied { get; internal set; }
    /// <summary>True when a braced pikeman cancelled this cavalry charge.</summary>
    public bool ChargeCancelled { get; }

    internal CombatStrike(
        int attackerId,
        int targetId,
        Faction attackerOwner,
        Faction targetOwner,
        SquadType attackerType,
        SquadType targetType,
        CombatAttackKind kind,
        Hex from,
        Hex to,
        int damageMilliPermille,
        bool chargeCancelled = false)
    {
        ChargeCancelled = chargeCancelled;
        AttackerId = attackerId;
        TargetId = targetId;
        AttackerOwner = attackerOwner;
        TargetOwner = targetOwner;
        AttackerType = attackerType;
        TargetType = targetType;
        Kind = kind;
        From = from;
        To = to;
        DamageMilliPermille = damageMilliPermille;
    }
}

/// <summary>
/// A group of engaged squads shown as one battle. Rebuilt every tick from
/// proximity and current attacks; the UI reads it but never mutates it.
/// </summary>
public sealed class Battle
{
    public IReadOnlyList<int> ParticipantIds { get; }
    public Hex Center { get; }
    public int PlayerHealth { get; }
    public int EnemyHealth { get; }
    public int PlayerCount { get; }
    public int EnemyCount { get; }

    internal Battle(
        IReadOnlyList<int> participantIds,
        Hex center,
        int playerHealth,
        int enemyHealth,
        int playerCount,
        int enemyCount)
    {
        ParticipantIds = participantIds;
        Center = center;
        PlayerHealth = playerHealth;
        EnemyHealth = enemyHealth;
        PlayerCount = playerCount;
        EnemyCount = enemyCount;
    }

    public int HealthFor(Faction faction) =>
        faction == Faction.Enemy ? EnemyHealth : PlayerHealth;

    public int CountFor(Faction faction) =>
        faction == Faction.Enemy ? EnemyCount : PlayerCount;
}

public enum CombatAdvantageSide
{
    Even,
    Attacker,
    Defender,
}

/// <summary>Read-only duel forecast for the hover advantage preview.</summary>
public sealed class CombatAdvantagePreview
{
    public CombatAdvantageSide Side { get; }
    public int AttackerDamageMilliPermille { get; }
    public int DefenderDamageMilliPermille { get; }
    public int AttackerTicksToRout { get; }
    public int DefenderTicksToRout { get; }
    public IReadOnlyList<string> Reasons { get; }

    internal CombatAdvantagePreview(
        CombatAdvantageSide side,
        int attackerDamageMilliPermille,
        int defenderDamageMilliPermille,
        int attackerTicksToRout,
        int defenderTicksToRout,
        IReadOnlyList<string> reasons)
    {
        Side = side;
        AttackerDamageMilliPermille = attackerDamageMilliPermille;
        DefenderDamageMilliPermille = defenderDamageMilliPermille;
        AttackerTicksToRout = attackerTicksToRout;
        DefenderTicksToRout = defenderTicksToRout;
        Reasons = reasons;
    }
}
