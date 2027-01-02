using BreadAndPowder.Net;
using BreadAndPowder.Protocol;
using BreadAndPowder.Sim;
using Godot;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;

namespace BreadAndPowder.Game;

/// <summary>
/// Owns the simulation and drives it at a fixed 10 Hz through a SimClock that
/// supports pause and 1x/2x/3x speed. This is the only layer that knows about
/// Godot; the simulation itself is plain C#.
/// </summary>
public sealed partial class GameRoot : Node2D
{
    private const float DragThreshold = 6f;

    private static readonly Color NoticeColor = Color.FromHtml("e3b0a4");
    private static readonly Color ConfirmColor = Color.FromHtml("c9d8b4");
    private static readonly Color BuildOkColor = TokenArt.Good;
    private static readonly Color BuildWarnColor = TokenArt.Warning;

    private enum DraftPhase
    {
        PickSource,
        PickDestination,
        Drafting,
    }

    private sealed class RouteDraft
    {
        public int EditingShipmentId;
        public Faction Owner = Faction.Player;
        public RouteEndpoint Source;
        public int DestinationBuildingId;
        public DraftPhase Phase = DraftPhase.PickSource;
        public readonly List<Hex> Waypoints = new();
        public int Wagons = 1;
        public ShipmentPriority Priority = ShipmentPriority.Normal;
        public CutPolicy CutPolicy = CutPolicy.Detour;
        public ShipmentPreview? Preview;
        public bool DraggingWaypoint;
        public int DragIndex = -1;
        public Hex LastDragHex;
        public Hex? ActiveWaypointHex;
    }

    private Simulation? _sim;
    private SimClock? _clock;
    private WorldView3D? _world3D;
    private MapProjection? _projection;
    private RoadView? _roadView;
    private SupplyView? _supplyView;
    private DepositView? _depositView;
    private BuildingView? _buildingView;
    private RallyView? _rallyView;
    private LogisticsView? _logisticsView;
    private ShipmentView? _shipmentView;
    private SquadView? _squadView;
    private CombatFxView? _combatFx;
    private CombatAudio? _combatAudio;
    private CombatView? _combatView;
    private OrderMarkerView? _orderMarkerView;
    private Hud? _hud;
    private SelectionBox? _selectionBox;

    private float _fitZoom = 1f;
    private Hex? _hovered;
    private bool _middlePanning;
    private int _hoveredShipmentId;
    private HexEdge? _hoveredRoadEdge;
    private bool _battleHoverShown;
    private int _hoveredSquadId;
    private Vector2 _lastHoverScreen = new(-100000f, -100000f);
    private long _lastHoverTick = -1;
    private int _lastHoverViewRev = -1;
    private Vector2 _lastSquadHoverScreen = new(-100000f, -100000f);
    private long _lastSquadHoverTick = -1;
    private int _lastSquadHoverViewRev = -1;
    private Vector2 _lastRouteHoverScreen = new(-100000f, -100000f);
    private long _lastRouteHoverTick = -1;
    private int _lastRouteHoverViewRev = -1;
    private readonly HashSet<int> _focusedShipmentsScratch = new();
    private readonly HashSet<HexEdge> _focusedRoadsScratch = new();
    private (long Tick, int SelectedShipment, int HoveredShipment, int SelectedBuilding,
        int EditingShipment, HexEdge? HoveredRoad) _lastFocusKey;
    private bool _hasFocusKey;
    private bool _rangesVisible = true;
    private bool _autoSlowEnabled;
    private double _autoSlowRemaining;
    private int _autoSlowRestoreIndex = -1;

    private BuildingDef? _buildDef;
    private string? _lastToolKey;
    private BuildPreview? _buildPreview;
    private Hex? _buildHover;
    private int _lastPreviewTimber = -1;
    private List<ToolbarItemSpec>? _toolbarSpecs;

    // Extractor placement (farm / logging post)
    private ExtractorDef? _extractorDef;
    private ExtractorPreview? _extractorPreview;
    private Hex? _extractorHover;
    private int _lastExtractorTimber = -1;

    private bool _dropMode;
    private int _dropSourceId;
    private readonly List<int> _dropSourceIds = new();
    private DropPreview? _dropPreview;
    private Hex? _dropHover;
    private long _dropPreviewTick = -1;

    // Road tool
    private bool _roadMode;
    private bool _roadDragging;
    private bool _roadKeepActive;
    private readonly List<Hex> _roadPath = new();
    private RoadPreview? _roadPreview;

    // Route draft
    private RouteDraft? _draft;


    // Rally point mode
    private bool _rallyMode;
    private int _rallyTownId;

    private readonly HashSet<int> _selectedIds = new();
    private int _selectedBuildingId;
    private int _selectedShipmentId;
    private bool _leftDown;
    private bool _boxSelecting;
    private bool _dragAdditive;
    private Vector2 _dragStartScreen;
    private Vector2 _dragCurrentScreen;
    private double _noticeTimer;
    private int _lastEventCount;

    private string _screenshotPath = string.Empty;
    private int _screenshotFrames;
    private Hex? _debugHoverLock;
    private long _lastHudTick = -1;
    private int _lastHudViewRev = -1;
    private bool _perfEnabled;
    private double _perfTimer;
    private long _perfAllocBytes;
    private string _mapKey = string.Empty;
    private string _mapHash = string.Empty;
    private string _balanceHash = string.Empty;
    private MatchRecorder? _recorder;
    private bool _replaySaved;

    // Online lockstep (Stage 2 env mode; lobby arrives in Stage 3)
    private Faction _localFaction = Faction.Player;
    private Faction _enemyFaction => _localFaction == Faction.Player ? Faction.Enemy : Faction.Player;
    private string? _netRole;
    private IMessageTransport? _netTransport;
    private LockstepClientCore? _netClient;
    private int _netSlot = -1;
    private double _netPingTimer;
    private string? _netMatchResult;
    private string _netServerHost = "127.0.0.1";
    private int _netServerPort = 5055;
    private int _netLagMs;
    private string _netName = "Player";
    private string _netRoomCode = string.Empty;
    private MenuView? _menuView;
    private bool _lobbyIsHost;
    private bool _reconnecting;
    private double _reconnectElapsed;
    private double _reconnectNextTryAt;
    private bool _reconnectWaiting;
    private double _reconnectWaitUntil;
    private NetMessage? _reconnectStart;
    private List<GameCommand>? _reconnectLog;
    private long _reconnectLogTick;
    private readonly List<NetMessage> _earlyTicks = new();
    private readonly List<NetMessage> _reconnectEarlyTicks = new();

    // Survive scene reloads for rematch (back to lobby) and reconnect rebuilds.
    private static IMessageTransport? _sharedTransport;
    private static NetMessage? _pendingStart;
    private static List<GameCommand>? _pendingLog;
    private static long _pendingLogTick;
    private static List<NetMessage>? _pendingEarlyTicks;
    private static int _pendingSlot = -1;
    private static string _pendingRoomCode = string.Empty;
    private static bool _pendingIsHost;
    private static string _pendingServerHost = "127.0.0.1";
    private static int _pendingServerPort = 5055;
    private static int _pendingLagMs;
    private static string _pendingName = "Player";
    private static bool _keepTransport;

    public override void _Ready()
    {
        _screenshotPath = OS.GetEnvironment("BP_SCREENSHOT");

        try
        {
            if (_pendingLog is not null && _pendingStart is not null)
            {
                // Reconnect rebuild: adopt the fresh transport, build the world
                // from the server seed and fast-forward through the command log.
                _netTransport = _sharedTransport;
                _sharedTransport = null;
                _netServerHost = _pendingServerHost;
                _netServerPort = _pendingServerPort;
                _netLagMs = _pendingLagMs;
                _netName = _pendingName;
                NetMessage start = _pendingStart;
                var rebuildLog = _pendingLog;
                long rebuildTick = _pendingLogTick;
                if (_pendingEarlyTicks is not null)
                {
                    _earlyTicks.AddRange(_pendingEarlyTicks);
                    _pendingEarlyTicks = null;
                }
                _pendingStart = null;
                _pendingLog = null;
                _keepTransport = false;
                BuildWorld(start.MapKey, start.Seed, start, (rebuildLog, rebuildTick));
                return;
            }

            if (_sharedTransport is not null)
            {
                // Rematch: back in the lobby on the same connection.
                _netTransport = _sharedTransport;
                _sharedTransport = null;
                _netSlot = _pendingSlot;
                _netRoomCode = _pendingRoomCode;
                _lobbyIsHost = _pendingIsHost;
                _netServerHost = _pendingServerHost;
                _netServerPort = _pendingServerPort;
                _netLagMs = _pendingLagMs;
                _netName = _pendingName;
                _keepTransport = false;
                InitMenu();
                _menuView?.ShowLobbyWaiting($"Room {_netRoomCode} - rematch lobby");
                return;
            }

            string roleEnv = (OS.GetEnvironment("BP_NET_ROLE") ?? string.Empty).Trim().ToLowerInvariant();
            if (roleEnv.Length > 0 || OS.GetEnvironment("BP_SKIP_MENU") == "1")
            {
                LoadGameLegacy();
                return;
            }

            InitMenu();
        }
        catch (Exception ex)
        {
            GD.PushError(ex.ToString());
            _hud = new Hud();
            AddChild(_hud);
            _hud.ShowFatal("Bread & Powder could not start.\n\n" + ex.Message);
            SetProcess(false);
        }
    }

    /// <summary>Env-driven entry (BP_NET_ROLE / BP_SKIP_MENU), used by smoke tests.</summary>
    private void LoadGameLegacy()
    {
        string mapKey = EnvMapKey();
        _netRole = (OS.GetEnvironment("BP_NET_ROLE") ?? string.Empty).Trim().ToLowerInvariant();
        if (_netRole is not ("host" or "join"))
        {
            if (_netRole!.Length > 0)
                throw new InvalidOperationException("BP_NET_ROLE must be 'host' or 'join'.");
            _netRole = null;
        }

        if (_netRole is null)
        {
            BuildWorld(mapKey, null, null, null);
            return;
        }

        NetMessage start = ConnectOnline(mapKey);
        BuildWorld(start.MapKey, start.Seed, start, null);
    }

    private static string EnvMapKey()
    {
        string mapKey = (OS.GetEnvironment("BP_MAP") ?? string.Empty).Trim().ToLowerInvariant();
        if (mapKey.Length == 0) mapKey = "iron_marches";
        if (mapKey.Any(ch => !char.IsLetterOrDigit(ch) && ch != '_' && ch != '-'))
            throw new InvalidOperationException($"Invalid BP_MAP name '{mapKey}'.");
        return mapKey;
    }

    private void BuildWorld(
        string mapKey,
        ulong? seed,
        NetMessage? startMessage,
        (List<GameCommand> Log, long Tick)? rebuild)
    {
        string balanceJson = FileAccess.GetFileAsString("res://data/balance.json");
        if (string.IsNullOrWhiteSpace(balanceJson))
            throw new InvalidOperationException("Could not read res://data/balance.json.");

        string mapPath = $"res://data/maps/{mapKey}.json";
        string mapJson = FileAccess.GetFileAsString(mapPath);
        if (string.IsNullOrWhiteSpace(mapJson))
            throw new InvalidOperationException($"Could not read {mapPath}.");

        Balance balance = Balance.LoadFromJson(balanceJson);
        HexMap map = HexMap.LoadFromJson(mapJson, balance);
        _mapKey = mapKey;
        _balanceHash = Hashes.Sha256Hex(FileAccess.GetFileAsBytes("res://data/balance.json"));
        _mapHash = Hashes.Sha256Hex(FileAccess.GetFileAsBytes(mapPath));

        if (startMessage is not null)
        {
            _netSlot = startMessage.Slot;
            _localFaction = _netSlot == 0 ? Faction.Player : Faction.Enemy;
            _netRoomCode = startMessage.RoomCode;
            _netName = PlayerName(startMessage, _netSlot);
        }

        _sim = new Simulation(balance, map, seed ?? startMessage?.Seed);
        if (startMessage is null && OS.GetEnvironment("BP_NO_AI") != "1")
        {
            AiProfile profile = (OS.GetEnvironment("BP_AI_PROFILE") ?? string.Empty)
                .Trim().ToLowerInvariant() switch
            {
                "raider" => AiProfile.Raider,
                "rusher" => AiProfile.Rusher,
                _ => AiProfile.Builder,
            };
            _sim.RegisterAiController(new AiController(
                _enemyFaction, profile, unchecked(balance.Seed * 2UL + 7919UL)));
        }
        if (OS.GetEnvironment("BP_PERF") == "1")
        {
            _sim.PerfEnabled = true;
            _perfEnabled = true;
            _perfAllocBytes = System.GC.GetAllocatedBytesForCurrentThread();
            GD.Print("Perf: enabled (BP_PERF=1); averages print every 2 s and appear in F3 debug text.");
        }
        _clock = new SimClock(balance.TicksPerSecond, balance.Clock.SpeedMultipliers, balance.Clock.MaxCatchUpSteps);
        _recorder = new MatchRecorder(
            _sim, GameInfo.Version, _mapKey, _mapHash, _balanceHash, _sim.Seed,
            commandDelay: startMessage?.CommandDelay ?? 0,
            players: startMessage is null
                ? new[]
                {
                    new ReplayPlayer { Name = "Player", Side = 0, Slot = 0, IsLocal = true },
                    new ReplayPlayer { Name = "AI", Side = 1, Slot = 1, IsLocal = false },
                }
                : new[]
                {
                    new ReplayPlayer
                    {
                        Name = PlayerName(startMessage, 0), Side = 0, Slot = 0,
                        IsLocal = _netSlot == 0,
                    },
                    new ReplayPlayer
                    {
                        Name = PlayerName(startMessage, 1), Side = 1, Slot = 1,
                        IsLocal = _netSlot == 1,
                    },
                });
        _autoSlowEnabled = balance.View.AutoSlowOnBattle;
        string autoSlowEnv = OS.GetEnvironment("BP_AUTOSLOW");
        if (autoSlowEnv == "1") _autoSlowEnabled = true;
        else if (autoSlowEnv == "0") _autoSlowEnabled = false;

        _world3D = new WorldView3D { Name = "World3D" };
        AddChild(_world3D);
        _projection = _world3D.Initialize(_sim, balance);
        _fitZoom = _projection.FitZoom;

        _supplyView = new SupplyView { Name = "SupplyView" };
        _supplyView.Initialize(_sim, _projection, _world3D);
        AddChild(_supplyView);

        _depositView = new DepositView { Name = "DepositView" };
        _depositView.Initialize(_sim, _projection);
        AddChild(_depositView);

        _roadView = new RoadView { Name = "RoadView" };
        _roadView.Initialize(_sim, _projection);
        AddChild(_roadView);

        _buildingView = new BuildingView { Name = "BuildingView" };
        _buildingView.Initialize(_sim, _projection);
        _buildingView.SetLocalFaction(_localFaction);
        AddChild(_buildingView);

        _rallyView = new RallyView { Name = "RallyView" };
        _rallyView.Initialize(_sim, _projection);
        AddChild(_rallyView);

        _logisticsView = new LogisticsView { Name = "LogisticsView" };
        _logisticsView.Initialize(_sim, _projection);
        _logisticsView.SetLocalFaction(_localFaction);
        AddChild(_logisticsView);

        _shipmentView = new ShipmentView { Name = "ShipmentView" };
        _shipmentView.Initialize(_sim, _projection);
        AddChild(_shipmentView);

        _combatFx = new CombatFxView { Name = "CombatFx" };
        _combatFx.Initialize(_projection);
        AddChild(_combatFx);

        _combatAudio = new CombatAudio { Name = "CombatAudio" };
        AddChild(_combatAudio);

        _squadView = new SquadView { Name = "SquadView" };
        _squadView.Initialize(_sim, _projection);
        AddChild(_squadView);

        _combatView = new CombatView { Name = "CombatView" };
        _combatView.Initialize(_sim, _projection);
        AddChild(_combatView);

        _orderMarkerView = new OrderMarkerView { Name = "OrderMarkerView" };
        _orderMarkerView.Initialize(_projection);
        AddChild(_orderMarkerView);

        if (rebuild is { } reconciliation)
        {
            // Reconnect rebuild: replay the server's command log from tick 0 so
            // this client lands exactly on the shared state, then resume.
            foreach (GameCommand command in reconciliation.Log)
                _sim.ScheduleCommandAt(command.Tick, command);
            for (long tick = 1; tick <= reconciliation.Tick; tick++)
            {
                _sim.Step();
                AfterSimStep();
            }
            GD.Print($"[net] rebuilt to tick {_sim.TickCount} from {reconciliation.Log.Count} logged commands.");
        }

        if (startMessage is not null && _netTransport is not null)
        {
            _netClient = new LockstepClientCore(
                new SimHostAdapter(_sim), _netTransport, _netSlot)
            {
                AfterStep = AfterSimStep,
                OnDesync = OnNetDesync,
                OnMatchEnd = OnNetMatchEnd,
                OnLobbyState = OnNetLobbyState,
            };
            GD.Print($"[net] online as slot {_netSlot} ({_localFaction}); " +
                     $"delay {startMessage.CommandDelay} ticks, seed {startMessage.Seed}.");
            if (_earlyTicks.Count > 0)
            {
                foreach (NetMessage earlyTick in _earlyTicks)
                    _netClient.Handle(earlyTick);
                _earlyTicks.Clear();
            }
        }

        var selectionLayer = new CanvasLayer { Name = "SelectionLayer", Layer = 5 };
        AddChild(selectionLayer);
        _selectionBox = new SelectionBox { Name = "SelectionBox" };
        selectionLayer.AddChild(_selectionBox);

        _hud = new Hud { Name = "Hud" };
        AddChild(_hud);
        _hud.ConfigureClock(_clock.SpeedMultipliers);
        _toolbarSpecs = BuildToolbarSpecs(balance);
        _hud.ConfigureToolbar(_toolbarSpecs);
        _hud.PausePressed += TogglePause;
        _hud.SpeedSelected += SelectSpeed;
        _hud.ToolbarSelected += OnToolbarSelected;
        _hud.SelectionActionPressed += OnSelectionAction;
        _hud.BuyWagonPressed += OnBuyWagon;
        _hud.DraftAction += OnDraftAction;
        _hud.ShipmentAction += OnShipmentAction;
        _hud.RetreatPressed += OrderRetreat;
        _hud.RestartPressed += RestartMatch;
        _hud.RecruitPressed += OnRecruitPressed;
        _hud.RallyPressed += OnRallyPressed;
        _hud.CancelRecruitPressed += OnCancelRecruitPressed;
        _hud.SetSelection(string.Empty, string.Empty);
        _hud.SetClockState(_clock.IsPaused, _clock.SpeedIndex);

        RefreshTopBar();
        RefreshToolbar();
        RefreshAlert();
        RefreshDebugText();
        RefreshHoverPanel();

        _lastEventCount = _sim.Events.Count;
        GD.Print($"Loaded '{map.Name}': {map.Width}x{map.Height}, {map.Tiles.Count} hexes, " +
                 $"{map.Sites.Count} sites, {map.Roads.Count} road edges, {map.StartingRoads.Count} owned roads, " +
                 $"{_sim.Squads.Count} squads, {_sim.Buildings.Count} buildings, " +
                 $"{_sim.Extractors.Count} extractors, {_sim.Shipments.Count} shipments, " +
                 $"{balance.TicksPerSecond} ticks/s, fit zoom {_fitZoom:0.00}x.");

        GetViewport().SizeChanged += OnViewportResized;

        string debugBuild = OS.GetEnvironment("BP_DEBUG_BUILD");
        if (!string.IsNullOrWhiteSpace(debugBuild))
        {
            string normalized = debugBuild.Trim().ToLowerInvariant();
            if (normalized is "farm" or "lumber" or "lumber_camp" or "logging_post" or "iron" or "iron_mine")
                EnterExtractorMode(normalized);
            else
                EnterBuildMode(debugBuild);
        }

        string debugHover = OS.GetEnvironment("BP_DEBUG_HOVER");
        if (!string.IsNullOrWhiteSpace(debugHover))
        {
            string[] parts = debugHover.Split(',');
            if (parts.Length == 2 &&
                int.TryParse(parts[0], out int hoverQ) &&
                int.TryParse(parts[1], out int hoverR))
            {
                _debugHoverLock = new Hex(hoverQ, hoverR);
                _world3D.SetHover(_debugHoverLock);
            }
        }

        if (OS.GetEnvironment("BP_DEBUG_COMBAT") == "1")
        {
            Squad? nearest = _sim.Squads
                .Where(s => s.Owner == _enemyFaction && s.IsAlive)
                .OrderBy(s => s.Id)
                .FirstOrDefault();
            if (nearest is not null)
            {
                Submit(Commands.FocusSquad(
                    _localFaction,
                    _sim.Squads.Where(s => s.Owner == _localFaction).Select(s => s.Id),
                    nearest.Id));
            }
        }

        string debugDrop = OS.GetEnvironment("BP_DEBUG_DROP");
        if (!string.IsNullOrWhiteSpace(debugDrop))
        {
            EnterDropMode();
            if (int.TryParse(debugDrop, out int dropSourceId) && dropSourceId > 0)
            {
                _dropSourceId = dropSourceId;
                RefreshDropSources();
                UpdateDropPreview();
                UpdateDropInfo();
            }
        }

        if (OS.GetEnvironment("BP_DEBUG_TOWN") == "1")
        {
            Building? town = _sim.Buildings
                .FirstOrDefault(b => b.Owner == _localFaction && b.Def.IsSettlement);
            if (town is not null)
                SelectBuilding(town.Id);
        }

        if (OS.GetEnvironment("BP_DEBUG_LAYOUT") == "1")
        {
            GD.Print($"Layout: zoom={_projection.Zoom:0.00} fit={_projection.FitZoom:0.00} viewport={GetViewportRect().Size}");
            if (_debugHoverLock is { } debugHoverHex)
                GD.Print($"Layout: hover {debugHoverHex} screen={_projection.HexToScreen(debugHoverHex)}");
            foreach (Squad squad in _sim.Squads)
                GD.Print($"Layout: squad {squad.Id} {squad.Name} hex={squad.Position} screen={_squadView.VisualWorldPosition(squad)}");
            foreach (MapSite site in map.Sites)
                GD.Print($"Layout: site {site.Name} hex={site.Position} screen={_projection.HexToScreen(site.Position)}");

            foreach (Building building in _sim.Buildings)
            {
                Vector2 basePoint = _projection.HexToScreen(building.Position, 0.10f);
                Vector2 badgePoint = BuildingView.BadgeScreen(_projection, building);
                GD.Print(
                    $"Layout: building {building.Def.Key} {building.Position} " +
                    $"base={basePoint} badge={badgePoint} " +
                    $"pickBase={BuildingView.PickScore(_projection, building, basePoint):0.00} " +
                    $"pickBadge={BuildingView.PickScore(_projection, building, badgePoint):0.00}");
            }

            int mismatches = 0;
            foreach (HexMapTile tile in map.Tiles)
            {
                Vector2 point = _projection.HexToScreen(tile.Coord, 0.05f);
                if (_projection.ScreenToHex(point) != tile.Coord) mismatches++;
            }
            GD.Print($"Layout: projection round-trip mismatches {mismatches}/{map.Tiles.Count}");

            var occupied = new HashSet<Hex>();
            foreach (Building building in _sim.Buildings) occupied.Add(building.Position);
            foreach (Extractor extractor in _sim.Extractors) occupied.Add(extractor.Position);
            var sampled = new Dictionary<char, int>();
            foreach (HexMapTile tile in map.Tiles)
            {
                char code = tile.Terrain.Code;
                sampled.TryGetValue(code, out int count);
                if (count >= 5 || occupied.Contains(tile.Coord)) continue;
                sampled[code] = count + 1;
                GD.Print($"Layout: terrain {code} {tile.Coord} screen={_projection.HexToScreen(tile.Coord, 0.02f)}");
            }

            var supplySamples = new Dictionary<SupplyCellState, int>();
            foreach ((Hex hex, SupplyCellState state) in _sim.Supply.OverlayFor(_localFaction))
            {
                supplySamples.TryGetValue(state, out int count);
                if (count >= 3) continue;
                supplySamples[state] = count + 1;
                GD.Print($"Layout: supply {state} {hex} screen={_projection.HexToScreen(hex, 0.02f)}");
            }
        }
    }

}
