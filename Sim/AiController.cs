using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using BreadAndPowder.Protocol;

namespace BreadAndPowder.Sim;

/// <summary>
/// Deterministic opponent controller. It only ever calls the same public
/// commands a player can issue (build, road, shipment, recruit, rally,
/// upgrade, drop, move, focus, attack, retreat), so it pays the same costs
/// and follows the same rules.
///
/// Work is spread by cadence (strategy every few seconds) and bounded by an
/// operation budget counted in candidate/path operations — never wall-clock —
/// so decisions stay reproducible for a given seed. It manages economy,
/// logistics, expansion, recruiting, movement objectives, tactics, raids and
/// siege through the shared command layer.
/// </summary>
public sealed partial class AiController
{
    public Faction Owner { get; }
    public AiProfile Profile { get; }
    public AiStance Stance { get; private set; } = AiStance.Expand;
    public long StanceSinceTick { get; private set; }
    public int OpsThisTick { get; private set; }
    public long TotalOps { get; private set; }
    public int MaxOpsObserved { get; private set; }
    public int FailedCommands { get; private set; }
    public int PathCacheCount => _diagnosticSim?.PathCacheCount ?? 0;
    public IReadOnlyList<AiTaskScore> LastTasks => _lastTasks;
    public Hex? CurrentExpeditionTarget => _expeditionTarget;
    /// <summary>Debug-only timing of strategy phases (index 0-5).</summary>
    public double[] PhaseMaxMs { get; } = new double[6];
    public double[] PhaseTotalMs { get; } = new double[6];
    public long[] PhaseSamples { get; } = new long[6];

    private readonly SimRandom _random;
    private long _nextStrategyTick;
    private long _nextTacticsTick;
    private int _roadCursor;
    private int _raidCursor;
    private int _strategyPhase = -1;
    private Metrics _pendingMetrics;
    private readonly Dictionary<int, Hex> _requestedDrops = new();
    private readonly List<HexEdge> _raidScratch = new();
    private HexEdge? _raidEdge;
    private int _raidSquadId;
    private long _raidUntilTick;

    private Hex? _expeditionTarget;
    private long _expeditionUntilTick;
    private long _nextExpeditionOrderTick;
    private long _nextDefendOrderTick;
    private bool _expeditionOrderIssued;

    private Simulation? _diagnosticSim;

    private readonly List<AiTaskScore> _lastTasks = new();
    private readonly List<AiTaskPlan> _plans = new();
    private readonly List<Shipment> _shipmentScratch = new();
    private bool _roadOrderPending;


    private sealed class AiTaskPlan
    {
        public AiTaskKind Kind;
        public int Score;
        public int Sequence;
        public string Description = string.Empty;
        public int BuildingId;
        public int DestinationId;
        public int ExtractorId;
        public int ShipmentId;
        public SquadType SquadType;
        public int SquadTypeValue = -1;
        public int Wagons = 1;
        public ShipmentPriority Priority = ShipmentPriority.Normal;
        public RouteEndpoint Source;
        public string BuildingKey = string.Empty;
        public Hex TargetHex;
        public bool HasTargetHex;
        public List<Hex>? Path;
    }

    private struct Metrics
    {
        public Building? Town;
        public int Timber;
        public int Iron;
        public int IronMines;
        public int OwnFarms;
        public int OwnLumber;
        public int Warehouses;
        public int Depots;
        public bool HasWorkshop;
        public int OwnHealth;
        public int EnemyHealth;
        public int OwnCount;
        public int EnemyCount;
        public int NearestEnemyToTown;
        public int LowStockCount;
        public int MissingLinks;
        public int HighBufferExtractors;
    }

    public AiController(Faction owner, AiProfile profile, ulong seed)
    {
        if (owner == Faction.Neutral)
            throw new ArgumentOutOfRangeException(nameof(owner), "AI cannot control Neutral.");
        Owner = owner;
        Profile = profile;
        _random = new SimRandom(seed);
    }

    /// <summary>Called once per simulation tick by Simulation.Step().</summary>
    public void Tick(Simulation sim)
    {
        OpsThisTick = 0;
        AiRules rules = sim.Balance.Ai;

        if (_strategyPhase >= 0)
        {
            AdvanceStrategy(sim);
            return;
        }

        if (sim.TickCount < _nextStrategyTick)
        {
            CheckTownAttackOverride(sim);
            if (sim.TickCount >= _nextTacticsTick)
            {
                _nextTacticsTick = sim.TickCount + rules.TacticsTicks;
                RunTactics(sim);
            }
            return;
        }

        _nextStrategyTick = sim.TickCount + rules.StrategyTicks;
        BeginStrategy(sim);
        AdvanceStrategy(sim);
    }

}
