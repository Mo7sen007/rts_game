namespace BreadAndPowder.Sim;

/// <summary>Enemy strategic personalities. Same rules and costs; only weights differ.</summary>
public enum AiProfile
{
    Builder,
    Raider,
    Rusher,
}

public enum AiStance
{
    Expand,
    Defend,
    Raid,
    Siege,
}

public enum AiTaskKind
{
    Shipment,
    BuildRoad,
    RepairRoad,
    BuildBuilding,
    UpgradeBuilding,
    BuildExtractor,
    Recruit,
    Guard,
    Rally,
}

/// <summary>One scored candidate job from the latest strategy tick (debug/tests).</summary>
public sealed record AiTaskScore(
    AiTaskKind Kind,
    int Score,
    string Description,
    int BuildingId = 0,
    int DestinationId = 0,
    int ExtractorId = 0,
    int ShipmentId = 0,
    int SquadId = 0,
    int SquadTypeValue = -1,
    int Wagons = 0,
    bool HasTargetHex = false,
    Hex TargetHex = default);

/// <summary>Profile weight table from balance.json.</summary>
public sealed class AiProfileWeights
{
    public int Expand { get; }
    public int Defend { get; }
    public int Raid { get; }
    public int Siege { get; }
    public int Recruit { get; }
    public int BuildRoad { get; }
    public int RepairRoad { get; }
    public int Shipment { get; }
    public int BuildBuilding { get; }
    public int Upgrade { get; }
    public int Guard { get; }
    public int Pikeman { get; }
    public int Cavalry { get; }
    public int Archer { get; }
    public int Catapult { get; }
    public int TargetWarehouses { get; }

    internal AiProfileWeights(
        int expand, int defend, int raid, int siege, int recruit, int buildRoad,
        int repairRoad, int shipment, int buildBuilding, int upgrade, int guard,
        int pikeman, int cavalry, int archer, int catapult, int targetWarehouses)
    {
        Expand = expand;
        Defend = defend;
        Raid = raid;
        Siege = siege;
        Recruit = recruit;
        BuildRoad = buildRoad;
        RepairRoad = repairRoad;
        Shipment = shipment;
        BuildBuilding = buildBuilding;
        Upgrade = upgrade;
        Guard = guard;
        Pikeman = pikeman;
        Cavalry = cavalry;
        Archer = archer;
        Catapult = catapult;
        TargetWarehouses = targetWarehouses;
    }

    public int UnitWeight(SquadType type) => type switch
    {
        SquadType.Pikeman => Pikeman,
        SquadType.Cavalry => Cavalry,
        SquadType.Archer => Archer,
        SquadType.Catapult => Catapult,
        _ => 0,
    };
}

/// <summary>AI cadence, budgets and profile weights from balance.json.</summary>
public sealed class AiRules
{
    public int StrategyTicks { get; }
    public int TacticsTicks { get; }
    public int CaptureTicks { get; }
    public int FoodSafetyPermille { get; }
    public int RetreatRatioPermille { get; }
    public int ReinforcePermille { get; }
    public int SearchRadius { get; }
    public int ReinforceRadius { get; }
    public int RaidCandidatesPerTick { get; }
    public int RaidDefenderRadius { get; }
    public int RaidDefenderDiscountPermille { get; }
    public int StanceMinTicks { get; }
    public int FirstRaidTicks { get; }
    public int ThreatRadius { get; }
    public int MaxOpsPerTick { get; }
    public int MaxRoadCandidatesPerStrategy { get; }
    public int RoadHorizonTrips { get; }
    public int PathCacheSize { get; }
    public int TimberReserve { get; }
    public int FoodReserve { get; }
    /// <summary>Iron the AI tries to keep available for iron-gated units.</summary>
    public int IronReserve { get; }
    /// <summary>How far from its own buildings the AI will travel to mine a vein.</summary>
    public int IronMineMaxDistance { get; }
    public int JitterPermille { get; }
    public IReadOnlyDictionary<AiProfile, AiProfileWeights> Profiles { get; }

    internal AiRules(
        int strategyTicks,
        int tacticsTicks,
        int captureTicks,
        int foodSafetyPermille,
        int retreatRatioPermille,
        int reinforcePermille,
        int searchRadius,
        int reinforceRadius,
        int raidCandidatesPerTick,
        int raidDefenderRadius,
        int raidDefenderDiscountPermille,
        int stanceMinTicks,
        int firstRaidTicks,
        int threatRadius,
        int maxOpsPerTick,
        int maxRoadCandidatesPerStrategy,
        int roadHorizonTrips,
        int pathCacheSize,
        int timberReserve,
        int foodReserve,
        int ironReserve,
        int ironMineMaxDistance,
        int jitterPermille,
        IReadOnlyDictionary<AiProfile, AiProfileWeights> profiles)
    {
        StrategyTicks = strategyTicks;
        TacticsTicks = tacticsTicks;
        CaptureTicks = captureTicks;
        FoodSafetyPermille = foodSafetyPermille;
        RetreatRatioPermille = retreatRatioPermille;
        ReinforcePermille = reinforcePermille;
        SearchRadius = searchRadius;
        ReinforceRadius = reinforceRadius;
        RaidCandidatesPerTick = raidCandidatesPerTick;
        RaidDefenderRadius = raidDefenderRadius;
        RaidDefenderDiscountPermille = raidDefenderDiscountPermille;
        StanceMinTicks = stanceMinTicks;
        FirstRaidTicks = firstRaidTicks;
        ThreatRadius = threatRadius;
        MaxOpsPerTick = maxOpsPerTick;
        MaxRoadCandidatesPerStrategy = maxRoadCandidatesPerStrategy;
        RoadHorizonTrips = roadHorizonTrips;
        PathCacheSize = pathCacheSize;
        TimberReserve = timberReserve;
        FoodReserve = foodReserve;
        IronReserve = ironReserve;
        IronMineMaxDistance = ironMineMaxDistance;
        JitterPermille = jitterPermille;
        Profiles = profiles;
    }

    public AiProfileWeights Profile(AiProfile profile) => Profiles[profile];
}
