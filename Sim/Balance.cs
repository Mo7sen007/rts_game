using System.Text.Json;

namespace BreadAndPowder.Sim;

public sealed class TerrainDef
{
    public char Code { get; }
    public string Name { get; }
    /// <summary>Movement cost in cost-scale units. 1000 = 1.0.</summary>
    public int MoveCost { get; }
    /// <summary>Supply-field cost in cost-scale units. 1000 = 1.0.</summary>
    public int SupplyCost { get; }
    public bool Passable { get; }
    /// <summary>Damage reduction while defending on this terrain (150 = 15% less).</summary>
    public int DefensePermille { get; }

    internal TerrainDef(
        char code,
        string name,
        int moveCost,
        int supplyCost,
        bool passable,
        int defensePermille)
    {
        Code = code;
        Name = name;
        MoveCost = moveCost;
        SupplyCost = supplyCost;
        Passable = passable;
        DefensePermille = defensePermille;
    }
}

public sealed class BuildingDef
{
    public string Key { get; }
    public char Letter { get; }
    public string Name { get; }
    public int Reach { get; }
    public int FoodStock { get; }
    public int WastePermille { get; }
    public int TimberCost { get; }
    public int BuildTicks { get; }
    public bool IsStarting { get; }
    public bool Buildable { get; }
    /// <summary>True for the starting capital (loses the game when captured).</summary>
    public bool IsCapital => Key == "town";
    /// <summary>True for capitals and towns upgraded from warehouses (both can recruit).</summary>
    public bool IsSettlement => Key is "town" or "settlement";
    public bool IsWarehouse => Key == "warehouse";
    /// <summary>Warehouses plus towns upgraded from them (logistics tier for AI targets).</summary>
    public bool IsWarehouseTier => Key is "warehouse" or "settlement";
    public bool IsDepotTier => Key is "depot" or "camp";
    public bool IsSupplyBuilding => Key is "warehouse" or "depot" or "camp";
    public bool IsSiegeWorkshop => Key == "siege_workshop";
    public bool IsDropPoint => Key == "drop_point";
    public bool IsCamp => Key == "camp";
    public bool IsDepot => Key == "depot";
    /// <summary>Destinations an extractor shipment may feed.</summary>
    public bool CanReceiveExtractorShipment => Key is "town" or "settlement" or "warehouse";
    /// <summary>Same set as extractor destinations; building-sourced shipments start here.</summary>
    public bool CanSourceBuildingShipment => CanReceiveExtractorShipment;
    /// <summary>Destinations a building-sourced shipment may feed.</summary>
    public bool CanReceiveBuildingShipment => Key is "town" or "settlement" or "warehouse" or "depot" or "camp";
    public bool IsDropSource => Key is "town" or "settlement" or "warehouse" or "depot";
    public bool IsFeedingBuilding => CanReceiveBuildingShipment || IsDropPoint;
    public string? UpgradesTo { get; }
    /// <summary>Structural hit points.</summary>
    public int MaxHealth { get; }
    /// <summary>Placement unlocks only after the owner completes a warehouse.</summary>
    public bool RequiresWarehouse { get; }

    internal BuildingDef(
        string key,
        char letter,
        string name,
        int reach,
        int foodStock,
        int wastePermille,
        int timberCost,
        int buildTicks,
        bool isStarting,
        bool buildable,
        string? upgradesTo,
        int maxHealth,
        bool requiresWarehouse)
    {
        Key = key;
        Letter = letter;
        Name = name;
        Reach = reach;
        FoodStock = foodStock;
        WastePermille = wastePermille;
        TimberCost = timberCost;
        BuildTicks = buildTicks;
        IsStarting = isStarting;
        Buildable = buildable;
        UpgradesTo = upgradesTo;
        MaxHealth = maxHealth;
        RequiresWarehouse = requiresWarehouse;
    }
}

public sealed class ExtractorDef
{
    public string Key { get; }
    public char Letter { get; }
    public string Name { get; }
    public ResourceType Resource { get; }
    public int ProductionPerMinute { get; }
    public int BufferCapacity { get; }
    public int StartingBuffer { get; }
    /// <summary>Timber paid to place a new extractor of this type.</summary>
    public int TimberCost { get; }
    /// <summary>Construction time for a player/AI-placed extractor, in ticks.</summary>
    public int BuildTicks { get; }
    /// <summary>Total units this deposit can yield, or -1 for an unlimited site.</summary>
    public int Reserve { get; }

    internal ExtractorDef(
        string key,
        char letter,
        string name,
        ResourceType resource,
        int productionPerMinute,
        int bufferCapacity,
        int startingBuffer,
        int timberCost,
        int buildTicks,
        int reserve = -1)
    {
        Key = key;
        Letter = letter;
        Name = name;
        Resource = resource;
        ProductionPerMinute = productionPerMinute;
        BufferCapacity = bufferCapacity;
        StartingBuffer = startingBuffer;
        TimberCost = timberCost;
        BuildTicks = buildTicks;
        Reserve = reserve;
    }
}

public sealed class EconomyRules
{
    public int StartingTimber { get; }
    public int TownStartingFood { get; }

    internal EconomyRules(int startingTimber, int townStartingFood)
    {
        StartingTimber = startingTimber;
        TownStartingFood = townStartingFood;
    }
}

public sealed class RoadRules
{
    /// <summary>Supply-field cost of using a road edge (0.6 = 600).</summary>
    public int SupplyCost { get; }
    /// <summary>Timber per segment keyed by the terrain code of the hex being entered.</summary>
    public IReadOnlyDictionary<char, int> TerrainCosts { get; }
    public int BridgeCost { get; }
    public int BuildTicksPerSegment { get; }
    public int RepairTicksPerSegment { get; }
    public int RepairCostPermille { get; }
    public int SabotageTicks { get; }
    public int BridgeSabotageTicks { get; }
    public int GuardRadius { get; }
    public int SquadSpeedBonusPermille { get; }
    /// <summary>Squad step cost on a road edge: 1000 * 1000 / (1000 + bonus).</summary>
    public int SquadMoveCost { get; }
    public int MinTimberCost { get; }
    public int MaxTimberCost { get; }

    internal RoadRules(
        int supplyCost,
        IReadOnlyDictionary<char, int> terrainCosts,
        int bridgeCost,
        int buildTicksPerSegment,
        int repairTicksPerSegment,
        int repairCostPermille,
        int sabotageTicks,
        int bridgeSabotageTicks,
        int guardRadius,
        int squadSpeedBonusPermille)
    {
        SupplyCost = supplyCost;
        TerrainCosts = terrainCosts;
        BridgeCost = bridgeCost;
        BuildTicksPerSegment = buildTicksPerSegment;
        RepairTicksPerSegment = repairTicksPerSegment;
        RepairCostPermille = repairCostPermille;
        SabotageTicks = sabotageTicks;
        BridgeSabotageTicks = bridgeSabotageTicks;
        GuardRadius = guardRadius;
        SquadSpeedBonusPermille = squadSpeedBonusPermille;
        SquadMoveCost = Math.Max(1, 1000 * 1000 / (1000 + squadSpeedBonusPermille));
        int min = int.MaxValue;
        int max = 0;
        foreach (int cost in terrainCosts.Values)
        {
            min = Math.Min(min, cost);
            max = Math.Max(max, cost);
        }
        MinTimberCost = terrainCosts.Count == 0 ? 0 : min;
        MaxTimberCost = terrainCosts.Count == 0 ? 0 : max;
    }

    public int TerrainCost(char terrainCode) =>
        TerrainCosts.TryGetValue(terrainCode, out int cost) ? cost : 0;
}

public sealed class RouteRules
{
    /// <summary>Total wagons available to all routes together at the start.</summary>
    public int WagonPool { get; }
    public int WagonsPerWarehouse { get; }
    public int ExtraWagonTimberCost { get; }
    public int WagonRespawnTicks { get; }
    public int MinWagonsPerRoute { get; }
    public int MaxWagonsPerRoute { get; }
    /// <summary>Bounded per-simulation path query cache used by routing/orders.</summary>
    public int PathCacheSize { get; }
    /// <summary>Maximum shipment route recomputes performed per simulation tick.</summary>
    public int ShipmentRouteUpdatesPerTick { get; }

    internal RouteRules(
        int wagonPool,
        int wagonsPerWarehouse,
        int extraWagonTimberCost,
        int wagonRespawnTicks,
        int minWagonsPerRoute,
        int maxWagonsPerRoute,
        int pathCacheSize,
        int shipmentRouteUpdatesPerTick)
    {
        WagonPool = wagonPool;
        WagonsPerWarehouse = wagonsPerWarehouse;
        ExtraWagonTimberCost = extraWagonTimberCost;
        WagonRespawnTicks = wagonRespawnTicks;
        MinWagonsPerRoute = minWagonsPerRoute;
        MaxWagonsPerRoute = maxWagonsPerRoute;
        PathCacheSize = pathCacheSize;
        ShipmentRouteUpdatesPerTick = shipmentRouteUpdatesPerTick;
    }
}

public sealed class AlertRules
{
    public int StockLowPermille { get; }
    public int StockRearmPermille { get; }

    internal AlertRules(int stockLowPermille, int stockRearmPermille)
    {
        StockLowPermille = stockLowPermille;
        StockRearmPermille = stockRearmPermille;
    }
}

/// <summary>
/// Supply field computation rules. The effective field is based on stock
/// quantized into bands so the boundary moves in coarse, readable steps
/// instead of after every single ration.
/// </summary>
public sealed class SupplyRules
{
    /// <summary>Effective-stock band as permille of a building's capacity (50 = 5%).</summary>
    public int FieldBandPermille { get; }
    /// <summary>
    /// Global scale on every building's reach (permille). 400 means all supply
    /// coverage is reduced to 40% of the reach values in the building list.
    /// </summary>
    public int ReachScalePermille { get; }
    /// <summary>
    /// How many stock bands must be lost before the effective field shrinks.
    /// One band is fieldBandPermille of capacity; 2 keeps a newly unlocked
    /// range stable through a meal or two instead of flip-flopping at an edge.
    /// </summary>
    public int ReleaseBands { get; }

    internal SupplyRules(int fieldBandPermille, int reachScalePermille, int releaseBands)
    {
        FieldBandPermille = fieldBandPermille;
        ReachScalePermille = reachScalePermille;
        ReleaseBands = releaseBands;
    }
}

public sealed class ClockRules
{
    public IReadOnlyList<int> SpeedMultipliers { get; }
    public int MaxCatchUpSteps { get; }

    internal ClockRules(IReadOnlyList<int> speedMultipliers, int maxCatchUpSteps)
    {
        SpeedMultipliers = speedMultipliers;
        MaxCatchUpSteps = maxCatchUpSteps;
    }
}

/// <summary>
/// Presentation tuning kept with the other numbers so view behaviour is data,
/// not magic constants. Values are permille (1000 = 1.0) where noted.
/// </summary>
public sealed class ViewRules
{
    public int CameraFitPaddingPermille { get; }
    public int TerrainLettersAtZoomPermille { get; }
    public int SharedHexSpread { get; }
    /// <summary>Strength of routes that are neither selected, hovered nor related to the selection.</summary>
    public int UnfocusedRouteAlphaPermille { get; }
    public int FocusedRouteAlphaPermille { get; }
    public int UnfocusedRoadAlphaPermille { get; }
    public int FocusedRoadAlphaPermille { get; }
    public int UnfocusedRoadWidthPermille { get; }
    public int FocusedRoadWidthPermille { get; }
    /// <summary>Strength of the crossed-hex marks drawn over coverage lost to low stock.</summary>
    public int LostHexMarkAlphaPermille { get; }
    /// <summary>Default for the optional "drop to 1x when a battle starts" toggle.</summary>
    public bool AutoSlowOnBattle { get; }
    public int AutoSlowSeconds { get; }

    internal ViewRules(
        int cameraFitPaddingPermille,
        int terrainLettersAtZoomPermille,
        int sharedHexSpread,
        int unfocusedRouteAlphaPermille,
        int focusedRouteAlphaPermille,
        int unfocusedRoadAlphaPermille,
        int focusedRoadAlphaPermille,
        int unfocusedRoadWidthPermille,
        int focusedRoadWidthPermille,
        int lostHexMarkAlphaPermille,
        bool autoSlowOnBattle,
        int autoSlowSeconds)
    {
        CameraFitPaddingPermille = cameraFitPaddingPermille;
        TerrainLettersAtZoomPermille = terrainLettersAtZoomPermille;
        SharedHexSpread = sharedHexSpread;
        UnfocusedRouteAlphaPermille = unfocusedRouteAlphaPermille;
        FocusedRouteAlphaPermille = focusedRouteAlphaPermille;
        UnfocusedRoadAlphaPermille = unfocusedRoadAlphaPermille;
        FocusedRoadAlphaPermille = focusedRoadAlphaPermille;
        UnfocusedRoadWidthPermille = unfocusedRoadWidthPermille;
        FocusedRoadWidthPermille = focusedRoadWidthPermille;
        LostHexMarkAlphaPermille = lostHexMarkAlphaPermille;
        AutoSlowOnBattle = autoSlowOnBattle;
        AutoSlowSeconds = autoSlowSeconds;
    }
}

public sealed class SquadRules
{
    public int EatFoodEveryTicks { get; }
    public int CarriedFood { get; }
    public int SpeedPermillePerSecond { get; }
    public int SuppliedSpeedBonusPermille { get; }
    public int HungrySpeedPenaltyPermille { get; }
    public int HungryTicks { get; }
    public int StarveDamagePermille { get; }
    public int StarveDamageEveryTicks { get; }
    public int MaxHealthPermille { get; }

    internal SquadRules(
        int eatFoodEveryTicks,
        int carriedFood,
        int speedPermillePerSecond,
        int suppliedSpeedBonusPermille,
        int hungrySpeedPenaltyPermille,
        int hungryTicks,
        int starveDamagePermille,
        int starveDamageEveryTicks,
        int maxHealthPermille)
    {
        EatFoodEveryTicks = eatFoodEveryTicks;
        CarriedFood = carriedFood;
        SpeedPermillePerSecond = speedPermillePerSecond;
        SuppliedSpeedBonusPermille = suppliedSpeedBonusPermille;
        HungrySpeedPenaltyPermille = hungrySpeedPenaltyPermille;
        HungryTicks = hungryTicks;
        StarveDamagePermille = starveDamagePermille;
        StarveDamageEveryTicks = starveDamageEveryTicks;
        MaxHealthPermille = maxHealthPermille;
    }
}

public sealed class LogisticsRules
{
    public int WagonCapacity { get; }
    /// <summary>Wagon speed on a road, in permille hexes per second (2000 = 2.0).</summary>
    public int WagonRoadSpeedPermillePerSecond { get; }
    /// <summary>Wagon off-road speed on grass, permille hexes per second (800 = 0.8).</summary>
    public int WagonOffroadSpeedPermillePerSecond { get; }
    public int LoadTicks { get; }
    public int UnloadTicks { get; }
    public int DropOffFood { get; }
    public int DropOffTimber { get; }
    public int DropOffLossPermille { get; }
    public int DropOffWaitTicks { get; }
    public int LootFoodPerTick { get; }
    public int DropWagonCapacity { get; }
    public int DropAcceptRadius { get; }
    public int CampBuildRadius { get; }

    internal LogisticsRules(
        int wagonCapacity,
        int wagonRoadSpeedPermillePerSecond,
        int wagonOffroadSpeedPermillePerSecond,
        int loadTicks,
        int unloadTicks,
        int dropOffFood,
        int dropOffTimber,
        int dropOffLossPermille,
        int dropOffWaitTicks,
        int lootFoodPerTick,
        int dropWagonCapacity,
        int dropAcceptRadius,
        int campBuildRadius)
    {
        WagonCapacity = wagonCapacity;
        WagonRoadSpeedPermillePerSecond = wagonRoadSpeedPermillePerSecond;
        WagonOffroadSpeedPermillePerSecond = wagonOffroadSpeedPermillePerSecond;
        LoadTicks = loadTicks;
        UnloadTicks = unloadTicks;
        DropOffFood = dropOffFood;
        DropOffTimber = dropOffTimber;
        DropOffLossPermille = dropOffLossPermille;
        DropOffWaitTicks = dropOffWaitTicks;
        LootFoodPerTick = lootFoodPerTick;
        DropWagonCapacity = dropWagonCapacity;
        DropAcceptRadius = dropAcceptRadius;
        CampBuildRadius = campBuildRadius;
    }
}

/// <summary>
/// Immutable balance data loaded from JSON. The simulation never reads files;
/// the game layer passes the JSON text in, and tests do the same.
/// </summary>
public sealed partial class Balance
{
    public int SchemaVersion { get; }
    /// <summary>Cost unit scale. Terrain costs are stored as permille (1000 = 1.0).</summary>
    public int CostScale { get; }
    public int TicksPerSecond { get; }
    public ulong Seed { get; }
    public IReadOnlyDictionary<char, TerrainDef> Terrain { get; }
    public IReadOnlyDictionary<string, BuildingDef> Buildings { get; }
    public IReadOnlyList<BuildingDef> BuildableBuildings { get; }
    public IReadOnlyDictionary<string, ExtractorDef> Extractors { get; }
    public SquadRules Squads { get; }
    public CombatRules Combat { get; }
    public RecruitRules Recruit { get; }
    public AiRules Ai { get; }
    public IReadOnlyDictionary<SquadType, SquadTypeDef> SquadTypes { get; }
    public LogisticsRules Logistics { get; }
    public EconomyRules Economy { get; }
    public RoadRules Road { get; }
    public RouteRules Routes { get; }
    public AlertRules Alerts { get; }
    public SupplyRules Supply { get; }
    public ClockRules Clock { get; }
    public ViewRules View { get; }

    private Balance(
        int schemaVersion,
        int costScale,
        int ticksPerSecond,
        ulong seed,
        IReadOnlyDictionary<char, TerrainDef> terrain,
        IReadOnlyDictionary<string, BuildingDef> buildings,
        IReadOnlyList<BuildingDef> buildableBuildings,
        IReadOnlyDictionary<string, ExtractorDef> extractors,
        SquadRules squads,
        CombatRules combat,
        RecruitRules recruit,
        AiRules ai,
        IReadOnlyDictionary<SquadType, SquadTypeDef> squadTypes,
        LogisticsRules logistics,
        EconomyRules economy,
        RoadRules road,
        RouteRules routes,
        AlertRules alerts,
        SupplyRules supply,
        ClockRules clock,
        ViewRules view)
    {
        SchemaVersion = schemaVersion;
        CostScale = costScale;
        TicksPerSecond = ticksPerSecond;
        Seed = seed;
        Terrain = terrain;
        Buildings = buildings;
        BuildableBuildings = buildableBuildings;
        Extractors = extractors;
        Squads = squads;
        Combat = combat;
        Recruit = recruit;
        Ai = ai;
        SquadTypes = squadTypes;
        Logistics = logistics;
        Economy = economy;
        Road = road;
        Routes = routes;
        Alerts = alerts;
        Supply = supply;
        Clock = clock;
        View = view;
    }
}
