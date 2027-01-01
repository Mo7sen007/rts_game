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
        int EditingShipment, HexEdge? HoveredRoad, bool GuardMode, HexEdge? GuardEdge) _lastFocusKey;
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

    // Guard road mode
    private bool _guardMode;
    private HexEdge? _guardHoverEdge;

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

    // ------------------------------------------------------------- menu / lobby (Stage 3)

    private void InitMenu()
    {
        _menuView = new MenuView { Name = "MenuView" };
        AddChild(_menuView);
        _menuView.SinglePlayerRequested += mapKey =>
        {
            _menuView.HideAll();
            BuildWorld(mapKey, null, null, null);
        };
        _menuView.HostRequested += (name, address, mapKey) =>
            StartOnlineFromMenu(isHost: true, name, address, null, mapKey);
        _menuView.JoinRequested += (name, address, code, mapKey) =>
            StartOnlineFromMenu(isHost: false, name, address, code, mapKey);
        _menuView.ReadyPressed += () => _netTransport?.Send(NetMessage.Of(NetMsg.Ready));
        _menuView.SidePressed += slot =>
        {
            NetMessage message = NetMessage.Of(NetMsg.SidePick);
            message.Slot = slot;
            _netTransport?.Send(message);
        };
        _menuView.MapChanged += mapKey =>
        {
            if (_sim is not null || !_lobbyIsHost) return;
            _netTransport?.Send(new NetMessage
            {
                Type = NetMsg.SetMap,
                MapKey = mapKey,
                MapHash = HashOfMapFile(mapKey),
            });
        };
        _menuView.LeavePressed += LeaveLobby;
        _menuView.ShowMenu();
    }

    private void StartOnlineFromMenu(
        bool isHost, string name, string address, string? roomCode, string mapKey)
    {
        _netTransport?.Dispose();
        _netTransport = null;
        _netClient = null;
        _lobbyIsHost = isHost;
        _netName = name.Length > 0 ? name : "Player";
        (_netServerHost, _netServerPort) = ParseServerSpec(address);
        _netLagMs = int.TryParse(OS.GetEnvironment("BP_LAG_MS"), out int lag)
            ? Math.Max(0, lag)
            : 0;
        string balanceHash = BalanceHashFile();
        string mapHash = HashOfMapFile(mapKey);

        try
        {
            _netTransport = OpenTransport(_netServerHost, _netServerPort, _netLagMs);
        }
        catch (Exception ex)
        {
            _menuView?.SetStatus($"Could not connect to {_netServerHost}:{_netServerPort} ({ex.Message}).");
            return;
        }

        _balanceHash = balanceHash;
        _mapHash = mapHash;
        _mapKey = mapKey;
        _netTransport.Send(NetMessage.Hello(
            _netName, GameInfo.Version, balanceHash, mapHash, mapKey));
        if (isHost)
        {
            int delay = int.TryParse(OS.GetEnvironment("BP_CMD_DELAY"), out int parsedDelay)
                ? Math.Clamp(parsedDelay, 0, 20)
                : GameInfo.DefaultCommandDelayTicks;
            _netTransport.Send(new NetMessage
            {
                Type = NetMsg.CreateRoom,
                GameVersion = GameInfo.Version,
                BalanceHash = balanceHash,
                MapHash = mapHash,
                MapKey = mapKey,
                Seed = 0, // server assigns at match start
                CommandDelay = delay,
            });
            _menuView?.ShowLobbyWaiting("Creating room...");
        }
        else
        {
            string code = (roomCode ?? string.Empty).Trim().ToUpperInvariant();
            if (code.Length == 0)
            {
                _menuView?.SetStatus("Enter a room code to join.");
                return;
            }
            _netTransport.Send(new NetMessage
            {
                Type = NetMsg.JoinRoom,
                RoomCode = code,
                MapKey = mapKey,
                MapHash = mapHash,
            });
            _netTransport.Send(NetMessage.Of(NetMsg.Ready));
            _menuView?.ShowLobbyWaiting($"Joining room {code}...");
        }
    }

    private void LeaveLobby()
    {
        _netTransport?.Dispose();
        _netTransport = null;
        _netClient = null;
        _netSlot = -1;
        _earlyTicks.Clear();
        _menuView?.ShowMenu();
        _menuView?.SetStatus("Left the room.");
    }

    private void PollPreGame()
    {
        if (_netTransport is null) return;
        while (_netTransport.TryReceive(out NetMessage message))
        {
            switch (message.Type)
            {
                case NetMsg.RoomCreated:
                    _netRoomCode = message.RoomCode;
                    _netSlot = message.Slot;
                    _menuView?.SetStatus(
                        $"Room {message.RoomCode} created - waiting for the opponent. Press Ready when set.");
                    break;
                case NetMsg.LobbyState:
                    _netSlot = message.Slot;
                    _netRoomCode = message.RoomCode;
                    _menuView?.SetLobby(
                        message.RoomCode,
                        message.PlayerNames.ToArray(),
                        message.Ready.ToArray(),
                        message.MapKey,
                        _lobbyIsHost,
                        message.Slot);
                    break;
                case NetMsg.Start:
                    _netSlot = message.Slot;
                    _netRoomCode = message.RoomCode;
                    _menuView?.HideAll();
                    // BuildWorld takes long enough for the relay to start
                    // broadcasting ticks. Leave those messages queued for the
                    // new LockstepClientCore; draining (and discarding) them
                    // here would permanently stall the lockstep at tick 0.
                    BuildWorld(message.MapKey, message.Seed, message, null);
                    return;
                case NetMsg.Tick:
                    // Defensive: if a tick overtakes Start, keep it for the
                    // lockstep client that BuildWorld creates.
                    _earlyTicks.Add(message);
                    break;
                case NetMsg.Error:
                    _menuView?.SetStatus(message.Message);
                    break;
            }
        }
    }

    private void OnNetLobbyState(NetMessage message)
    {
        if (message.Reason != "rematch") return;
        // Both players asked for a rematch: return to the lobby on the same
        // connection (the world is rebuilt when the next Start arrives).
        _sharedTransport = _netTransport;
        _pendingSlot = _netSlot;
        _pendingRoomCode = _netRoomCode;
        _pendingIsHost = _lobbyIsHost;
        _pendingServerHost = _netServerHost;
        _pendingServerPort = _netServerPort;
        _pendingLagMs = _netLagMs;
        _pendingName = _netName;
        _keepTransport = true;
        GetTree().ReloadCurrentScene();
    }

    // ------------------------------------------------------------- reconnect (Stage 3)

    private void BeginReconnect()
    {
        _reconnecting = true;
        _reconnectElapsed = 0;
        _reconnectNextTryAt = 0;
        _reconnectWaiting = false;
        _reconnectStart = null;
        _reconnectLog = null;
        _reconnectEarlyTicks.Clear();
        ShowNotice("Connection lost - reconnecting (90 s grace)...", NoticeColor, 6.0);
    }

    private void UpdateReconnect(double delta)
    {
        _reconnectElapsed += delta;
        if (_reconnectElapsed > 95)
        {
            _netTransport?.Dispose();
            _netTransport = null;
            _netClient = null;
            _reconnecting = false;
            GetTree().ReloadCurrentScene();
            return;
        }

        if (_reconnectWaiting)
        {
            PollReconnectTransport();
            return;
        }
        if (_reconnectElapsed < _reconnectNextTryAt) return;
        TryStartReconnectAttempt();
    }

    private void TryStartReconnectAttempt()
    {
        _netTransport?.Dispose();
        _reconnectStart = null;
        _reconnectLog = null;
        try
        {
            IMessageTransport transport = new TcpClientTransport(
                _netServerHost, _netServerPort, connectTimeoutMs: 3000);
            if (_netLagMs > 0)
                transport = new TimedLagTransport(transport, _netLagMs);
            _netTransport = transport;
            transport.Send(NetMessage.Hello(
                _netName, GameInfo.Version, _balanceHash, _mapHash, _mapKey));
            transport.Send(new NetMessage
            {
                Type = NetMsg.Reconnect,
                RoomCode = _netRoomCode,
                Slot = _netSlot,
                Name = _netName,
            });
            _reconnectWaiting = true;
            _reconnectWaitUntil = _reconnectElapsed + 6;
        }
        catch (Exception ex)
        {
            _reconnectNextTryAt = _reconnectElapsed + 2;
            ShowNotice($"Reconnect failed ({ex.Message}) - retrying...", NoticeColor, 3.0);
        }
    }

    private void PollReconnectTransport()
    {
        if (_netTransport is null)
        {
            _reconnectWaiting = false;
            return;
        }
        while (_netTransport.TryReceive(out NetMessage message))
        {
            switch (message.Type)
            {
                case NetMsg.Start:
                    _reconnectStart = message;
                    break;
                case NetMsg.LogReplay:
                    _reconnectLog = new List<GameCommand>(message.Commands);
                    _reconnectLogTick = message.Tick;
                    break;
                case NetMsg.Tick:
                    _reconnectEarlyTicks.Add(message);
                    break;
                case NetMsg.Error:
                    _reconnectWaiting = false;
                    _reconnectNextTryAt = _reconnectElapsed + 2;
                    ShowNotice($"Reconnect rejected: {message.Message}", NoticeColor, 4.0);
                    return;
            }

            if (_reconnectStart is not null && _reconnectLog is not null)
                break; // queue any following ticks for the rebuilt client
        }

        if (_reconnectStart is not null && _reconnectLog is not null)
        {
            _sharedTransport = _netTransport;
            _pendingStart = _reconnectStart;
            _pendingLog = _reconnectLog;
            _pendingLogTick = _reconnectLogTick;
            _pendingEarlyTicks = _reconnectEarlyTicks.Count > 0
                ? new List<NetMessage>(_reconnectEarlyTicks)
                : null;
            _pendingServerHost = _netServerHost;
            _pendingServerPort = _netServerPort;
            _pendingLagMs = _netLagMs;
            _pendingName = _netName;
            _keepTransport = true;
            _reconnecting = false;
            GetTree().ReloadCurrentScene();
            return;
        }

        if (_reconnectElapsed >= _reconnectWaitUntil)
        {
            _reconnectWaiting = false;
            _reconnectNextTryAt = _reconnectElapsed + 2;
            _netTransport?.Dispose();
            _netTransport = null;
        }
    }

    // ------------------------------------------------------------- online (Stage 2)

    private static string PlayerName(NetMessage start, int slot) =>
        slot < start.PlayerNames.Count && start.PlayerNames[slot].Length > 0
            ? start.PlayerNames[slot]
            : slot == 0 ? "Player" : "Opponent";

    /// <summary>
    /// Connects to the relay and waits (Stage 2 has no lobby yet) for the Start
    /// message carrying the shared seed, side assignment and command delay.
    /// </summary>
    private static string HashOfResFile(string resPath) =>
        Hashes.Sha256Hex(FileAccess.GetFileAsBytes(resPath));

    private static string BalanceHashFile() => HashOfResFile("res://data/balance.json");

    private static string HashOfMapFile(string mapKey) =>
        HashOfResFile($"res://data/maps/{mapKey}.json");

    private static (string Host, int Port) ParseServerSpec(string spec)
    {
        if (string.IsNullOrWhiteSpace(spec)) spec = "127.0.0.1:5055";
        string[] parts = spec.Split(':');
        string host = parts[0].Trim().Length > 0 ? parts[0].Trim() : "127.0.0.1";
        int port = parts.Length > 1 && int.TryParse(parts[^1], out int parsed) ? parsed : 5055;
        return (host, port);
    }

    private IMessageTransport OpenTransport(string host, int port, int lagMs)
    {
        IMessageTransport transport = new TcpClientTransport(host, port);
        return lagMs > 0 ? new TimedLagTransport(transport, lagMs) : transport;
    }

    /// <summary>Legacy env-driven handshake (BP_NET_ROLE): blocking until Start.</summary>
    private NetMessage ConnectOnline(string preferredMapKey)
    {
        (string host, int port) = ParseServerSpec(OS.GetEnvironment("BP_SERVER") ?? string.Empty);
        _netServerHost = host;
        _netServerPort = port;
        _netLagMs = int.TryParse(OS.GetEnvironment("BP_LAG_MS"), out int lagParsed)
            ? Math.Max(0, lagParsed)
            : 0;
        string balanceHash = BalanceHashFile();
        string mapHash = HashOfMapFile(preferredMapKey);
        _balanceHash = balanceHash;
        _mapHash = mapHash;
        _mapKey = preferredMapKey;

        IMessageTransport transport = OpenTransport(host, port, _netLagMs);
        _netTransport = transport;

        string name = (OS.GetEnvironment("BP_NAME") ?? string.Empty).Trim();
        if (name.Length == 0) name = _netRole == "host" ? "Host" : "Guest";
        _netName = name;
        transport.Send(NetMessage.Hello(name, GameInfo.Version, balanceHash, mapHash, preferredMapKey));

        if (_netRole == "host")
        {
            ulong seed = ulong.TryParse(OS.GetEnvironment("BP_SEED"), out ulong parsedSeed)
                ? parsedSeed
                : 0;
            int delay = int.TryParse(OS.GetEnvironment("BP_CMD_DELAY"), out int parsedDelay)
                ? Math.Clamp(parsedDelay, 0, 20)
                : GameInfo.DefaultCommandDelayTicks;
            transport.Send(new NetMessage
            {
                Type = NetMsg.CreateRoom,
                GameVersion = GameInfo.Version,
                BalanceHash = balanceHash,
                MapHash = mapHash,
                MapKey = preferredMapKey,
                Seed = seed,
                CommandDelay = delay,
            });
        }
        else
        {
            string roomCode = (OS.GetEnvironment("BP_ROOM") ?? string.Empty).Trim().ToUpperInvariant();
            if (roomCode.Length == 0)
                throw new InvalidOperationException("BP_ROOM must contain the 4-character room code to join.");
            transport.Send(new NetMessage
            {
                Type = NetMsg.JoinRoom,
                RoomCode = roomCode,
                MapKey = preferredMapKey,
                MapHash = mapHash,
            });
            transport.Send(NetMessage.Of(NetMsg.Ready));
        }

        NetMessage? start = null;
        long deadline = System.Environment.TickCount64 + 30000;
        while (start is null && System.Environment.TickCount64 < deadline)
        {
            while (transport.TryReceive(out NetMessage message))
            {
                switch (message.Type)
                {
                    case NetMsg.RoomCreated:
                        GD.Print($"[net] room code {message.RoomCode} - waiting for the opponent to join.");
                        transport.Send(NetMessage.Of(NetMsg.Ready));
                        break;
                    case NetMsg.Start:
                        start = message;
                        break;
                    case NetMsg.Tick:
                        _earlyTicks.Add(message);
                        break;
                    case NetMsg.Error:
                        throw new InvalidOperationException(
                            $"online connect failed: {message.Message}");
                }
                if (start is not null)
                    break; // leave following tick messages queued
            }
            if (start is null) Thread.Sleep(10);
        }

        return start ?? throw new TimeoutException(
            "timed out waiting for the relay to start the match (is the second client connected?)");
    }

    /// <summary>Adapter letting the lockstep client drive the simulation.</summary>
    private sealed class SimHostAdapter : ISimHost
    {
        private readonly Simulation _sim;
        public SimHostAdapter(Simulation sim) => _sim = sim;
        public long TickCount => _sim.TickCount;
        public bool IsFinished => _sim.Winner is not null;
        public void ScheduleAt(long tick, GameCommand command) => _sim.ScheduleCommandAt(tick, command);
        public void Step() => _sim.Step();
        public ulong ComputeHash() => _sim.ComputeStateHash();
    }

    private void AfterSimStep()
    {
        _recorder?.CaptureTick();
        if (_sim is null) return;
        _combatFx?.AddStrikes(_sim.StrikesThisTick);
        _combatFx?.AddBuildingStrikes(_sim.BuildingStrikesThisTick);
        _combatAudio?.AddStrikes(_sim.StrikesThisTick);
        _combatAudio?.AddBuildingStrikes(_sim, _sim.BuildingStrikesThisTick);
    }

    private void OnNetDesync(NetMessage message)
    {
        if (_sim is null || _recorder is null) return;
        ulong remoteHash = _netSlot == 0 ? message.HashB : message.HashA;
        string directory = ProjectSettings.GlobalizePath("user://replays");
        string path = System.IO.Path.Combine(directory,
            $"desync-{_mapKey}-{_sim.Seed}-{message.Tick}.json");
        DesyncReport.Save(path, _recorder.Replay, message.Tick,
            _sim.ComputeStateHash(), remoteHash, "state hash mismatch");
        _netMatchResult = "desync";
        SaveReplayNow(manual: true);
        _hud?.SetVictory("DESYNC");
        ShowNotice($"Desync at tick {message.Tick} - diagnostic saved to {path}",
            NoticeColor, 6.0);
    }

    private void OnNetMatchEnd(NetMessage message)
    {
        _netMatchResult = message.WinnerSlot == _netSlot ? "victory" : "defeat";
        SaveReplayNow(manual: true);
        _hud?.SetVictory(_netMatchResult == "victory" ? "VICTORY" : "DEFEAT");
        ShowNotice(
            message.Reason == "surrender" ? "Match ended by surrender." : "Opponent disconnected.",
            ConfirmColor, 4.0);
    }

    public override void _ExitTree()
    {
        if (!_keepTransport)
            _netTransport?.Dispose();
        _keepTransport = false;
    }

    public override void _Process(double delta)
    {
        if (_sim is null)
        {
            PollPreGame();
            return;
        }
        if (_projection is null || _hud is null || _clock is null)
            return;

        int steps;
        if (_netClient is not null)
        {
            // Online: the simulation advances only as far as server ticks that
            // have arrived. Ping every 2 s for the HUD readout.
            if (!_reconnecting && _netTransport is not null && !_netTransport.IsConnected &&
                _netClient.MatchEndMessage is null && !_netClient.Desynced)
            {
                BeginReconnect();
            }

            if (_reconnecting)
            {
                UpdateReconnect(delta);
                steps = 0;
            }
            else
            {
                steps = _netClient.Poll();
            }
            _netPingTimer += delta;
            if (_netPingTimer >= 2.0)
            {
                _netPingTimer = 0;
                if (!_reconnecting)
                    _netClient.SendPing();
            }
        }
        else
        {
            steps = _clock.Advance(delta);
            for (int i = 0; i < steps; i++)
            {
                _sim.Step();
                AfterSimStep();
            }
        }

        // Keep drop-source rings live while food is delivered or eaten.
        if (_dropMode && steps > 0)
            RefreshDropSources();

        if (_middlePanning && !Input.IsMouseButtonPressed(MouseButton.Middle))
            _middlePanning = false;

        if (_leftDown && !Input.IsMouseButtonPressed(MouseButton.Left))
        {
            _leftDown = false;
            _boxSelecting = false;
            _selectionBox?.HideRect();
        }

        PanFromKeyboard(delta);
        UpdateHover();
        UpdateSquadHover();
        UpdateRouteHover();
        UpdateAutoSlow(delta);

        if (steps > 0)
        {
            PruneSelection();
            RefreshSelectionPanel();
            if (_draft is { Phase: DraftPhase.Drafting })
                RefreshDraftPreview();
            if (_hovered is not null && !IsAnyModal)
                RefreshHoverPanel();
        }

        HandleEvents();

        if (_buildDef is not null)
            UpdateBuildPreview();
        else if (_extractorDef is not null)
            UpdateExtractorPreview();
        else if (_dropMode)
            UpdateDropPreview();
        else if (_roadMode)
            UpdateRoadPreview();
        else if (_draft is not null)
        {
            UpdateDraftOverlay();
            UpdateDraftTooltip();
        }
        else if (_guardMode)
            UpdateGuardPreview();
        else if (_rallyMode)
            UpdateRallyPreview();

        UpdateNotice(delta);
        UpdateViewFocus();
        _hud.SetClockState(_clock.IsPaused, _clock.SpeedIndex);
        if (_netClient is not null)
            _hud.SetClockState(_netClient.Paused, 0);

        // HUD text only changes on sim ticks or camera moves; refreshing it at
        // render rate was measurable during fights.
        bool hudDirty = steps > 0 ||
                        _sim.TickCount != _lastHudTick ||
                        _projection.ViewRevision != _lastHudViewRev;
        if (hudDirty)
        {
            _lastHudTick = _sim.TickCount;
            _lastHudViewRev = _projection.ViewRevision;
            RefreshTopBar();
            RefreshToolbar();
            RefreshAlert();
            RefreshDebugText();
            if (_netClient is not null)
            {
                _hud.SetNetText(
                    $"online · ping {(_netClient.PingMs >= 0 ? _netClient.PingMs + " ms" : "?")} · " +
                    $"tick {_sim.TickCount}/{_netClient.ServerTick}" +
                    (_netClient.Paused ? " · PAUSED" : string.Empty) +
                    (_netSlot >= 0 && _netSlot < _netClient.PausesLeft.Count
                        ? $" · pauses {_netClient.PausesLeft[_netSlot]}"
                        : string.Empty));
            }
        }
        UpdateBattleHover();
        _hud.MoveTooltip(GetViewport().GetMousePosition());
        MaybeTakeScreenshot();
        UpdatePerfReport(delta);
        UpdateCaptureAndVictory();
    }

    /// <summary>Detects the route or road segment under the cursor so it can be brightened.</summary>
    private void UpdateRouteHover()
    {
        if (_sim is null || _projection is null || IsAnyModal || IsPointerOverHud())
        {
            _hoveredShipmentId = 0;
            _hoveredRoadEdge = null;
            return;
        }

        Vector2 mouse = GetViewport().GetMousePosition();
        if (mouse == _lastRouteHoverScreen &&
            _sim.TickCount == _lastRouteHoverTick &&
            _projection.ViewRevision == _lastRouteHoverViewRev)
            return;
        _lastRouteHoverScreen = mouse;
        _lastRouteHoverTick = _sim.TickCount;
        _lastRouteHoverViewRev = _projection.ViewRevision;
        _hoveredShipmentId = PickShipmentAt(mouse);
        _hoveredRoadEdge = NearestRoadEdge(mouse, _projection.ScreenHexRadius * 0.62f);
    }

    /// <summary>
    /// A route/road is focused when it is selected, hovered, being edited, or
    /// attached to the selected building. Everything else is drawn faded.
    /// </summary>
    private void UpdateViewFocus()
    {
        if (_sim is null) return;

        var key = (_sim.TickCount, _selectedShipmentId, _hoveredShipmentId,
            _selectedBuildingId, _draft?.EditingShipmentId ?? 0,
            _hoveredRoadEdge, _guardMode, _guardHoverEdge);
        if (_hasFocusKey && key == _lastFocusKey) return;
        _hasFocusKey = true;
        _lastFocusKey = key;

        HashSet<int> focusedShipments = _focusedShipmentsScratch;
        HashSet<HexEdge> focusedRoads = _focusedRoadsScratch;
        focusedShipments.Clear();
        focusedRoads.Clear();
        if (_selectedShipmentId > 0) focusedShipments.Add(_selectedShipmentId);
        if (_hoveredShipmentId > 0) focusedShipments.Add(_hoveredShipmentId);
        if (_draft is { EditingShipmentId: > 0 }) focusedShipments.Add(_draft.EditingShipmentId);

        if (_selectedBuildingId > 0)
        {
            foreach (Shipment shipment in _sim.Shipments)
            {
                bool related = shipment.DestinationBuildingId == _selectedBuildingId ||
                               (!shipment.Source.IsExtractor &&
                                shipment.Source.BuildingId == _selectedBuildingId);
                if (related) focusedShipments.Add(shipment.Id);
            }
        }

        foreach (int id in focusedShipments)
        {
            Shipment? shipment = _sim.GetShipment(id);
            if (shipment is null) continue;
            foreach (HexEdge edge in shipment.CommittedRoadEdges)
                focusedRoads.Add(edge);
        }
        if (_hoveredRoadEdge is { } hoverEdge) focusedRoads.Add(hoverEdge);
        if (_guardMode && _guardHoverEdge is { } guardEdge) focusedRoads.Add(guardEdge);

        _shipmentView?.SetFocus(_hoveredShipmentId, focusedShipments);
        _roadView?.SetFocus(focusedRoads);
        _world3D?.SetFocusedRoads(focusedRoads);
    }

    // ------------------------------------------------------------- camera

    private void FitCameraToMap()
    {
        if (_projection is null) return;
        _projection.FitToMap();
        _fitZoom = _projection.FitZoom;
    }

    private void OnViewportResized()
    {
        _projection?.OnViewportResized();
        _fitZoom = _projection?.FitZoom ?? _fitZoom;
    }

    private void ZoomAtMouse(float factor)
    {
        _projection?.ZoomAtScreen(GetViewport().GetMousePosition(), factor);
    }

    private void PanFromKeyboard(double delta)
    {
        if (_projection is null) return;

        Vector2 direction = Vector2.Zero;
        if (Input.IsPhysicalKeyPressed(Key.A) || Input.IsPhysicalKeyPressed(Key.Left))
            direction.X -= 1f;
        if (Input.IsPhysicalKeyPressed(Key.D) || Input.IsPhysicalKeyPressed(Key.Right))
            direction.X += 1f;
        if (Input.IsPhysicalKeyPressed(Key.W) || Input.IsPhysicalKeyPressed(Key.Up))
            direction.Y -= 1f;
        if (Input.IsPhysicalKeyPressed(Key.S) || Input.IsPhysicalKeyPressed(Key.Down))
            direction.Y += 1f;

        if (direction == Vector2.Zero) return;

        direction = direction.Normalized();
        _projection.PanByPixels(direction * (950f * (float)delta));
    }

    /// <summary>The hex under the mouse cursor, using the tilted camera ray.</summary>

    /// <summary>All player actions enter the sim through the command queue.</summary>
    private void Submit(GameCommand command)
    {
        if (_netClient is not null)
            _netClient.SubmitLocal(command);
        else
            _sim?.SubmitCommand(command);
        ShowOrderMarker(command);
    }

    /// <summary>Immediate optimistic marker so a delayed command still feels responsive.</summary>
    private void ShowOrderMarker(GameCommand command)
    {
        if (_orderMarkerView is null || _sim is null) return;

        Hex? target = null;
        bool attack = false;
        Color color = TokenArt.Gold;
        switch (command.KindValue)
        {
            case CommandKind.GroupMove:
                if (command.Hexes.Length > 0) target = ToHex(command.Hexes[0]);
                attack = command.Values.Length > 0 &&
                         command.Values[0] == (int)SquadMoveMode.AttackMove;
                color = attack ? TokenArt.Danger : TokenArt.Gold;
                break;
            case CommandKind.FocusSquad:
                if (command.Values.Length > 0)
                    target = _sim.GetSquad(command.Values[0])?.Position;
                attack = true;
                color = TokenArt.Danger;
                break;
            case CommandKind.AttackBuilding:
                if (command.Values.Length > 0)
                    target = _sim.GetBuilding(command.Values[0])?.Position;
                attack = true;
                color = TokenArt.Danger;
                break;
            case CommandKind.Retreat:
                if (command.Ids.Length > 0)
                    target = _sim.GetSquad(command.Ids[0])?.Position;
                break;
            case CommandKind.GuardRoad:
            case CommandKind.SetRally:
            case CommandKind.PlaceBuilding:
            case CommandKind.PlaceExtractor:
            case CommandKind.DropRequest:
                if (command.Hexes.Length > 0) target = ToHex(command.Hexes[0]);
                color = TokenArt.Good;
                break;
            case CommandKind.BuildRoad:
                if (command.Hexes.Length > 0) target = ToHex(command.Hexes[^1]);
                color = TokenArt.Good;
                break;
            case CommandKind.CombineSquads:
            case CommandKind.SplitSquads:
                if (command.Ids.Length > 0)
                    target = _sim.GetSquad(command.Ids[0])?.Position;
                color = TokenArt.Good;
                break;
            case CommandKind.DestroyRoad:
                if (command.Hexes.Length > 0) target = ToHex(command.Hexes[0]);
                color = TokenArt.Danger;
                break;
            case CommandKind.Recruit:
            case CommandKind.CancelRecruit:
            case CommandKind.Upgrade:
                if (command.Values.Length > 0)
                    target = _sim.GetBuilding(command.Values[0])?.Position;
                break;
        }

        if (target is { } hex)
            _orderMarkerView.Add(hex, color, attack);
    }

    private static Hex ToHex(HexDto hex) => new(hex.Q, hex.R);

    // ------------------------------------------------------------- clock / HUD

    private void TogglePause()
    {
        if (_clock is null || _hud is null) return;
        if (_netClient is not null)
        {
            if (_netClient.Paused)
                _netClient.SendPauseRequest(false, 0);
            else
                _netClient.SendPauseRequest(true, 60);
            return;
        }

        _clock.TogglePause();
        _hud.SetClockState(_clock.IsPaused, _clock.SpeedIndex);
        ShowNotice(_clock.IsPaused ? "Paused — orders still work." : "Resumed.", ConfirmColor, 1.6);
        RefreshDebugText();
    }

    private void SelectSpeed(int index)
    {
        if (_clock is null || _hud is null) return;
        if (_netClient is not null)
        {
            ShowNotice("Speed controls are disabled in online play.", NoticeColor, 1.8);
            return;
        }
        if (!_clock.SetSpeedIndex(index)) return;
        CancelAutoSlow();

        _clock.SetPaused(false);
        _hud.SetClockState(_clock.IsPaused, _clock.SpeedIndex);
        RefreshDebugText();
    }

    private void StepSpeed(int direction)
    {
        if (_clock is null || _hud is null) return;
        if (_netClient is not null)
        {
            ShowNotice("Speed controls are disabled in online play.", NoticeColor, 1.8);
            return;
        }
        if (!_clock.StepSpeed(direction)) return;
        CancelAutoSlow();

        _clock.SetPaused(false);
        _hud.SetClockState(_clock.IsPaused, _clock.SpeedIndex);
        ShowNotice($"Simulation speed {_clock.Speed}\u00d7", ConfirmColor, 1.2);
        RefreshDebugText();
    }

    /// <summary>Optional: drop to 1x for a few seconds when a player battle starts.</summary>
    private void MaybeAutoSlow()
    {
        if (_netClient is not null) return;
        if (!_autoSlowEnabled || _sim is null || _clock is null) return;
        if (_clock.SpeedIndex == 0 || _autoSlowRestoreIndex > 0) return;

        int seconds = _sim.Balance.View.AutoSlowSeconds;
        if (seconds <= 0) return;

        _autoSlowRestoreIndex = _clock.SpeedIndex;
        _clock.SetSpeedIndex(0);
        _clock.SetPaused(false);
        _autoSlowRemaining = seconds;
        _hud?.SetClockState(_clock.IsPaused, _clock.SpeedIndex);
        ShowNotice($"Contact! Auto-slow {_clock.Speed}\u00d7 for {seconds}s", TokenArt.Warning, 2.5);
    }

    private void UpdateAutoSlow(double delta)
    {
        if (_autoSlowRemaining <= 0) return;

        _autoSlowRemaining -= delta;
        if (_autoSlowRemaining > 0) return;

        _autoSlowRemaining = 0;
        if (_autoSlowRestoreIndex > 0 && _clock is not null)
            _clock.SetSpeedIndex(_autoSlowRestoreIndex);
        _autoSlowRestoreIndex = -1;
        if (_clock is not null && _hud is not null)
            _hud.SetClockState(_clock.IsPaused, _clock.SpeedIndex);
    }

    /// <summary>A manual speed change wins over the temporary battle slow-down.</summary>
    private void CancelAutoSlow()
    {
        _autoSlowRemaining = 0;
        _autoSlowRestoreIndex = -1;
    }

    private void ToggleAutoSlow()
    {
        _autoSlowEnabled = !_autoSlowEnabled;
        if (!_autoSlowEnabled) CancelAutoSlow();
        ShowNotice(
            $"Auto-slow on battle: {(_autoSlowEnabled ? "ON" : "OFF")}",
            ConfirmColor, 2.0);
    }

    private void ToggleRangeRings()
    {
        _rangesVisible = !_rangesVisible;
        _squadView?.SetRangesVisible(_rangesVisible);
        ShowNotice(
            _rangesVisible ? "Attack ranges shown." : "Attack ranges hidden.",
            NoticeColor, 1.6);
    }

    private void ToggleSupplyFields()
    {
        if (_supplyView is null) return;
        _supplyView.ToggleFields();
        ShowNotice(_supplyView.ShowFields ? "Supply fields shown." : "Supply fields hidden.", NoticeColor, 1.4);
        RefreshHoverPanel();
    }

    private void RefreshTopBar()
    {
        if (_hud is null || _sim is null) return;
        _hud.SetResources(
            _sim.GetEconomy(_localFaction).Timber,
            _sim.GetTotalFood(_localFaction),
            _sim.GetEconomy(_localFaction).Iron);
        _hud.SetWagonPool(
            _sim.WagonsInUse(_localFaction),
            _sim.WagonPoolCapacity(_localFaction),
            _sim.CanBuyExtraWagon(_localFaction));
        _hud.SetSquadCount(
            _sim.SquadCount(_localFaction),
            _sim.SquadLimit(_localFaction));
    }

    private void RefreshAlert()
    {
        if (_hud is null || _sim is null) return;
        _hud.SetAlert(_sim.LatestAlert);
    }

    private void UpdatePerfReport(double delta)
    {
        if (!_perfEnabled || _sim is null) return;

        _perfTimer += delta;
        if (_perfTimer < 2.0) return;
        _perfTimer = 0;

        long now = System.GC.GetAllocatedBytesForCurrentThread();
        long samples = Math.Max(1, _sim.PerfSamples);
        string phaseText = string.Empty;
        if (_sim.AiControllerFor(_enemyFaction) is { } ai)
        {
            var phases = new System.Text.StringBuilder();
            for (int i = 0; i < ai.PhaseMaxMs.Length; i++)
            {
                if (ai.PhaseSamples[i] <= 0) continue;
                if (phases.Length > 0) phases.Append(' ');
                phases.Append(i).Append(':')
                    .Append((ai.PhaseTotalMs[i] / ai.PhaseSamples[i]).ToString("0.00"))
                    .Append('/')
                    .Append(ai.PhaseMaxMs[i].ToString("0.0"));
            }
            if (phases.Length > 0)
                phaseText = $" · ai phases avg/max [{phases}]";
        }

        GD.Print(
            $"Perf: ai {_sim.PerfAiMs / samples:0.000}ms avg (max {_sim.PerfAiMaxMs:0.0}ms) combat {_sim.PerfCombatMs / samples:0.000}ms " +
            $"battles {_sim.PerfBattlesMs / samples:0.000}ms supply {_sim.PerfSupplyMs / samples:0.000}ms per tick " +
            $"(samples {samples}) · alloc {(now - _perfAllocBytes) / 1024} KiB/2s{phaseText}");
        _perfAllocBytes = now;
    }

    private string AiPerfLine()
    {
        if (_sim is null || !_sim.PerfEnabled) return string.Empty;
        long samples = Math.Max(1, _sim.PerfSamples);
        return $"perf/tick ai {_sim.PerfAiMs / samples:0.000}ms (max {_sim.PerfAiMaxMs:0.0}ms) combat {_sim.PerfCombatMs / samples:0.000}ms " +
               $"battles {_sim.PerfBattlesMs / samples:0.000}ms supply {_sim.PerfSupplyMs / samples:0.000}ms\n";
    }

    private void RefreshDebugText()
    {
        if (_hud is null || _sim is null || _projection is null || _clock is null) return;
        if (!_hud.DebugVisible) return;

        string aiLine = string.Empty;
        if (_sim.AiControllerFor(_enemyFaction) is { } ai)
        {
            aiLine =
                $"ai enemy {ai.Profile}/{ai.Stance}  ·  tasks {ai.LastTasks.Count}  ·  " +
                $"ops {ai.OpsThisTick} (max {ai.MaxOpsObserved})  ·  failed {ai.FailedCommands}\n";
        }

        Vector2 view = GetViewportRect().Size;
        _hud.SetDebugText(
            $"tick {_sim.TickCount}  ·  {_sim.TickCount / (double)_sim.Balance.TicksPerSecond:0.0}s\n" +
            $"seed {_sim.Balance.Seed}\n" +
            aiLine +
            AiPerfLine() +
            $"zoom {_projection.Zoom:0.00}\u00d7  ·  fit {_projection.FitZoom:0.00}\u00d7\n" +
            $"speed {_clock.Speed}\u00d7  ·  {(_clock.IsPaused ? "paused" : "running")}  ·  {_clock.PendingTicks:0.00} ticks queued\n" +
            $"wagons {_sim.WagonsInUse(_localFaction)}/{_sim.WagonPoolCapacity(_localFaction)}  ·  " +
            $"shipments {_sim.Shipments.Count(s => s.Owner == _localFaction)}  ·  " +
            $"roads {_sim.Roads.Segments.Count}\n" +
            $"viewport {view.X:0}\u00d7{view.Y:0}");
    }

    private void OnBuyWagon()
    {
        if (_sim is null) return;
        int cost = _sim.Balance.Routes.ExtraWagonTimberCost;
        if (!_sim.CanBuyExtraWagon(_localFaction))
        {
            ShowNotice(
                $"Not enough timber for an extra wagon (need {cost}, have {_sim.GetEconomy(_localFaction).Timber}).",
                NoticeColor);
            return;
        }

        Submit(Commands.BuyWagon(_localFaction));
        ShowNotice($"Extra wagon ordered for {cost} timber.", ConfirmColor, 2.0);
        RefreshTopBar();
        RefreshToolbar();
        RefreshDebugText();
    }

    private void JumpToLatestAlert()
    {
        if (_sim is null || _projection is null) return;
        Alert? alert = _sim.LatestAlert;
        if (alert is null)
        {
            ShowNotice("No alerts.", NoticeColor, 1.5);
            return;
        }

        _projection.FocusOn(alert.Position);
        ShowNotice("Jumped to latest alert.", ConfirmColor, 1.4);
    }

    // ------------------------------------------------------------- hover / tooltip

    private bool IsAnyModal => _buildDef is not null || _extractorDef is not null || _dropMode || _roadMode || _draft is not null || _guardMode || _rallyMode;

    private bool IsPlacementMode => _buildDef is not null || _extractorDef is not null || _dropMode;

    private void UpdateHover()
    {
        if (_sim is null || _projection is null) return;
        if (_debugHoverLock is not null) return;

        Vector2 mouse = GetViewport().GetMousePosition();
        if (mouse == _lastHoverScreen &&
            _sim.TickCount == _lastHoverTick &&
            _projection.ViewRevision == _lastHoverViewRev)
            return;
        _lastHoverScreen = mouse;
        _lastHoverTick = _sim.TickCount;
        _lastHoverViewRev = _projection.ViewRevision;

        Hex coord = _projection.ScreenToHex(mouse);
        Hex? hovered = _sim.Map.Contains(coord) ? coord : null;

        if (hovered == _hovered) return;
        _hovered = hovered;
        _world3D?.SetHover(hovered);
        RefreshHoverPanel();

        if (OS.GetEnvironment("BP_DEBUG_INPUT") == "1")
        {
            TerrainDef? terrain = hovered is { } h ? _sim.Map.TerrainAt(h) : null;
            GD.Print($"Input: screen={mouse} " +
                     $"hex={coord} hovered={hovered} terrain={terrain?.Code}");
        }
    }

    /// <summary>Feeds the hovered squad (any faction) to the range-ring overlay.</summary>
    private void UpdateSquadHover()
    {
        if (_sim is null || _squadView is null)
        {
            _hoveredSquadId = 0;
            return;
        }

        int id = 0;
        if (!IsAnyModal && !IsPointerOverHud())
        {
            Vector2 mouse = GetViewport().GetMousePosition();
            if (mouse == _lastSquadHoverScreen &&
                _sim.TickCount == _lastSquadHoverTick &&
                _projection is not null &&
                _projection.ViewRevision == _lastSquadHoverViewRev)
                return;
            _lastSquadHoverScreen = mouse;
            _lastSquadHoverTick = _sim.TickCount;
            _lastSquadHoverViewRev = _projection?.ViewRevision ?? -1;
            id = PickSquadAt(mouse)?.Id ?? 0;
        }

        if (id == _hoveredSquadId) return;
        _hoveredSquadId = id;
        _squadView.SetHovered(id);
        RefreshHoverPanel();
    }

    /// <summary>
    /// Shows the battle explanation while the cursor is over a banner, taking
    /// priority over the terrain tooltip. Restored when the cursor leaves.
    /// </summary>
    private void UpdateBattleHover()
    {
        if (_sim is null || _hud is null || _combatView is null ||
            IsAnyModal || IsPointerOverHud())
        {
            ClearBattleHover();
            return;
        }

        Battle? battle = _combatView.PickBattle(GetViewport().GetMousePosition());
        if (battle is null)
        {
            ClearBattleHover();
            return;
        }

        _hud.SetTooltip("Battle", ExplainBattle(battle), TokenArt.Gold);
        _battleHoverShown = true;
    }

    private void ClearBattleHover()
    {
        if (!_battleHoverShown) return;
        _battleHoverShown = false;
        RefreshHoverPanel();
    }

    private string ExplainBattle(Battle battle)
    {
        if (_sim is null) return string.Empty;

        var lines = new List<string>
        {
            $"You {battle.PlayerCount} squads · {battle.PlayerHealth / 10} HP   vs   " +
            $"Enemy {battle.EnemyCount} squads · {battle.EnemyHealth / 10} HP",
        };

        int total = battle.PlayerHealth + battle.EnemyHealth;
        if (total > 0)
        {
            float fraction = (float)battle.PlayerHealth / total;
            lines.Add(fraction > 0.55f
                ? "You are ahead on strength."
                : fraction < 0.45f
                    ? "The enemy is ahead on strength."
                    : "Evenly matched on strength.");
        }

        var modifiers = new List<string>();
        foreach (int id in battle.ParticipantIds)
        {
            Squad? squad = _sim.GetSquad(id);
            if (squad is null) continue;

            string side = squad.Owner == _localFaction ? "Your" : "Enemy";
            string unit = squad.Def.Name.ToLowerInvariant();

            Squad? target = squad.CombatTargetId > 0 ? _sim.GetSquad(squad.CombatTargetId) : null;
            if (target is not null)
            {
                if (squad.Def.Counters == target.Type)
                    AddUnique(modifiers,
                        $"{side} {unit} counter {target.Def.Name.ToLowerInvariant()} (+60% damage)");
                else if (target.Def.Counters == squad.Type)
                    AddUnique(modifiers,
                        $"{side} {unit} are countered by {target.Def.Name.ToLowerInvariant()} (-30% damage)");
            }

            TerrainDef? terrain = _sim.Map.TerrainAt(squad.Position);
            if (terrain is not null && terrain.DefensePermille != 0)
            {
                int percent = Math.Abs(terrain.DefensePermille) / 10;
                AddUnique(modifiers, terrain.DefensePermille > 0
                    ? $"{side} {unit} on {terrain.Name.ToLowerInvariant()} (+{percent}% defence)"
                    : $"{side} {unit} in {terrain.Name.ToLowerInvariant()} (-{percent}% defence)");
            }
            if (terrain is not null &&
                squad.Def.FavoredTerrain == terrain.Code &&
                squad.Def.FavoredTerrainDamagePermille > 1000)
            {
                int percent = (squad.Def.FavoredTerrainDamagePermille - 1000) / 10;
                AddUnique(modifiers,
                    $"{side} {unit} on favoured {terrain.Name.ToLowerInvariant()} (+{percent}% damage)");
            }
            if (squad.SlowTicksRemaining > 0)
                AddUnique(modifiers, $"{side} {unit} are slowed (-20% speed)");
            if (squad.Type == SquadType.Pikeman && _sim.IsBraced(squad))
                AddUnique(modifiers, $"{side} {unit} are braced");
            if (squad.Type == SquadType.Cavalry &&
                squad.ChargeCooldownTicks <= 0 &&
                squad.ChargeHexesMoved >= _sim.Balance.Combat.ChargeMinHexes)
                AddUnique(modifiers, $"{side} {unit} are charging (2.5x first hit)");

            if (squad.IsStarving)
                AddUnique(modifiers, $"{side} {unit} are starving (-40% damage)");
            else if (squad.IsHungry)
                AddUnique(modifiers, $"{side} {unit} are hungry (-25% damage)");
            else if (squad.IsSupported)
                AddUnique(modifiers, $"{side} {unit} are supplied (+20% damage, -10% taken)");

            if (HasTownWallBonus(squad))
                AddUnique(modifiers, $"{side} {unit} are behind town walls (-25% damage taken)");

            if (squad.IsRetreating)
                AddUnique(modifiers, $"{side} {unit} are retreating (-25% damage taken, faster)");
        }

        foreach (string modifier in modifiers)
        {
            if (lines.Count >= 6) break;
            lines.Add(modifier);
        }

        return string.Join("\n", lines);
    }

    private static void AddUnique(List<string> list, string value)
    {
        if (!list.Contains(value)) list.Add(value);
    }

    private bool HasTownWallBonus(Squad squad)
    {
        if (_sim is null) return false;

        int radius = _sim.Balance.Combat.TownWallRadius;
        foreach (Building building in _sim.Buildings)
        {
            if (!building.IsComplete ||
                building.Owner != squad.Owner ||
                !building.Def.IsSettlement)
                continue;
            if (squad.Position.DistanceTo(building.Position) <= radius) return true;
        }
        return false;
    }

    private void RefreshHoverPanel()
    {        if (_sim is null || _hud is null) return;
        if (IsAnyModal) return;

        if (IsPointerOverHud())
        {
            _hud.HideTooltip();
            return;
        }

        if (_hovered is not { } coord)
        {
            _hud.HideTooltip();
            return;
        }

        TerrainDef? terrain = _sim.Map.TerrainAt(coord);
        if (terrain is null)
        {
            _hud.HideTooltip();
            return;
        }

        var details = new StringBuilder();
        details.Append($"Move {FormatCost(terrain.MoveCost)}\u00d7  ·  supply {FormatCost(terrain.SupplyCost)}\u00d7");
        var (col, row) = coord.ToOddROffset();
        details.Append($"  ·  hex {col},{row}");
        if (!terrain.Passable)
            details.Append("\nImpassable to squads and convoys (bridges can span it).");

        var favoredOnTerrain = new List<string>();
        foreach (SquadTypeDef def in _sim.Balance.SquadTypes.Values
                     .OrderBy(d => d.Type))
        {
            if (def.FavoredTerrain != terrain.Code ||
                def.FavoredTerrainDamagePermille <= 1000)
                continue;
            favoredOnTerrain.Add(
                $"{def.Name} +{(def.FavoredTerrainDamagePermille - 1000) / 10}% damage");
        }
        if (favoredOnTerrain.Count > 0)
            details.Append($"\nFavours: {string.Join(", ", favoredOnTerrain)}");

        MapSite? site = _sim.Map.SiteAt(coord);
        Building? building = _sim.BuildingAt(coord);
        Extractor? extractor = _sim.ExtractorAt(coord);

        if (building is not null)
        {
            details.Append($"\n{OwnerLabel(building.Owner)} {building.Def.Name}");
            if (building.IsComplete)
            {
                details.Append($"  ·  food {building.FoodStock}/{building.Def.FoodStock}");
                if (building.Def.IsSettlement)
                    details.Append("  ·  linked");
                else if (building.Def.Key == "drop_point")
                    details.Append("  ·  one-off drop");
                else if (building.IsLinked)
                    details.Append("  ·  linked");
                else if (building.HasIncomingRoute)
                    details.Append("  ·  incoming shipment blocked or paused");
                else
                    details.Append("  ·  needs route");
            }
            else
            {
                double seconds = building.ConstructionRemainingTicks /
                                 (double)_sim.Balance.TicksPerSecond;
                details.Append($"\nUnder construction  ·  {seconds:0.0}s left");
            }

            if (building.Def.Key == "drop_point")
                details.Append($"\nLocal timber {building.TimberStock}");

            if (building.IsUpgrading && building.UpgradeToDef is not null)
            {
                double seconds = building.UpgradeRemainingTicks /
                                 (double)_sim.Balance.TicksPerSecond;
                details.Append($"\nUpgrading to {building.UpgradeToDef.Name}  ·  {seconds:0.0}s left");
                if (building.UpgradeRequiresSquad && !HasFriendlySquadNear(building, building.Owner))
                    details.Append("  ·  needs a squad nearby");
            }
            else if (building.Owner == _localFaction)
            {
                UpgradePreview? upgrade = _sim.PreviewUpgrade(building.Id, _localFaction);
                if (upgrade is not null)
                {
                    string prompt = $"U: upgrade to {upgrade.Target.Name}  ·  " +
                                    $"{upgrade.TimberCost} timber  ·  {FormatTicks(upgrade.Ticks)}";
                    if (!upgrade.Legal)
                        prompt += $"  ·  {UpgradeRejectionText(upgrade.Rejection, upgrade.Target)}";
                    details.Append($"\n{prompt}");
                }
                else if (building.Def.Key == "drop_point" && building.IsComplete)
                {
                    details.Append("\nCamp: move a friendly squad within 1 hex");
                }
            }
        }

        if (building is not null && building.CaptureProgressTicks > 0)
        {
            double left = Math.Max(0,
                (_sim.Balance.Ai.CaptureTicks - building.CaptureProgressTicks) /
                (double)_sim.Balance.TicksPerSecond);
            details.Append($"\nBeing captured by {OwnerLabel(building.CapturingFaction)}" +
                           $"  ·  {left:0.0}s left");
        }

        if (extractor is not null)
        {
            details.Append($"\n{OwnerLabel(extractor.Owner)} {extractor.Def.Name}");
            if (!extractor.IsComplete)
            {
                string displayName = extractor.Def.Resource switch
                {
                    ResourceType.Food => extractor.Def.Name,
                    ResourceType.Timber => "Logging post",
                    _ => extractor.Def.Name,
                };
                details.Append($"\nUnder construction  ·  {displayName} starts empty");
                double seconds = extractor.ConstructionRemainingTicks /
                                 (double)_sim.Balance.TicksPerSecond;
                details.Append($"  ·  {seconds:0.0}s left");
            }
            else
            {
                details.Append($"  ·  {ResourceLabel(extractor.Def.Resource)} ");
                details.Append($"{extractor.Buffer}/{extractor.Def.BufferCapacity}");
                details.Append($"  ·  {extractor.Def.ProductionPerMinute}/min");
                if (extractor.HasFiniteReserve)
                    details.Append($"  ·  {extractor.RemainingReserve} left in the vein");
                if (extractor.IsDepleted)
                    details.Append("  ·  DEPLETED");
                bool hasRoute = _sim.Shipments.Any(s => s.Source.IsExtractor && s.Source.ExtractorId == extractor.Id);
                if (!hasRoute)
                    details.Append("  ·  needs route");
            }
        }

        if (extractor is not null && extractor.CaptureProgressTicks > 0)
        {
            double left = Math.Max(0,
                (_sim.Balance.Ai.CaptureTicks - extractor.CaptureProgressTicks) /
                (double)_sim.Balance.TicksPerSecond);
            details.Append($"\nBeing captured by {OwnerLabel(extractor.CapturingFaction)}" +
                           $"  ·  {left:0.0}s left");
        }

        if (site is not null && building is null && extractor is null)
        {
            details.Append($"\n{OwnerLabel(site.Owner)} {KindLabel(site.Kind)} — {site.Name}");
            if (site.Kind == MapSiteKind.IronDeposit)
            {
                if (site.Reserve >= 0)
                    details.Append($"  ·  {site.Reserve} iron");
                details.Append("  ·  build an Iron Mine (9) here");
            }
        }

        // Road segments touching this hex.
        foreach (RoadSegment segment in _sim.Roads.Segments.Values
                     .Where(s => s.Edge.A == coord || s.Edge.B == coord)
                     .OrderBy(s => s.Edge.A).ThenBy(s => s.Edge.B))
        {
            string owner = OwnerLabel(segment.Owner);
            if (segment.State == RoadSegmentState.UnderConstruction)
            {
                string what = segment.IsRepair ? "Road repair" : "Road under construction";
                string when = segment.IsCurrentWork ? "in progress" : "queued";
                details.Append($"\n{what} {(int)(segment.BuildProgress * 100)}%  ·  {when} ({owner})");
            }
            else if (segment.State == RoadSegmentState.Destroyed)
            {
                details.Append($"\nDestroyed road ({owner}) — drag the Road tool here to repair (40%)");
            }
            else if (segment.IsSabotaged)
            {
                details.Append($"\nRoad {segment.SabotageProgress}/{segment.SabotageTicks} toward destruction" +
                               (_sim.IsEdgeGuarded(segment.Edge) ? "  ·  guarded" : string.Empty));
            }
        }

        AppendSupplyCoverage(details, coord);

        foreach (ShipmentWagon wagon in _sim.WagonsAt(coord))
            details.Append($"\n{ShipmentWagonSummary(wagon)}");

        foreach (DropWagon dropWagon in _sim.DropWagonsAt(coord))
            details.Append($"\n{DropWagonSummary(dropWagon)}");

        DropWagon? pendingDrop = _sim.DropWagons.FirstOrDefault(d =>
            d.Target == coord && d.Phase != DropWagonPhase.Returning);
        if (pendingDrop is not null && pendingDrop.Phase == DropWagonPhase.Outbound)
        {
            details.Append($"\nDrop inbound  ·  {pendingDrop.FoodCargo} food  ·  " +
                           $"{pendingDrop.TimberCargo} timber  ·  " +
                           $"ETA {FormatTicks(EstimateDropEtaTicks(pendingDrop))}");
        }

        LootCrate? crate = _sim.LootAt(coord);
        if (crate is not null)
            details.Append($"\nLoot crate  ·  food {crate.Food}  ·  timber {crate.Timber}");

        List<Squad> squadsHere = _sim.Squads
            .Where(s => s.IsAlive &&
                        (s.Position == coord || (s.IsMoving && s.Path[0] == coord)))
            .ToList();
        foreach (Squad squad in squadsHere)
            details.Append($"\n{SquadSummary(squad)}");

        AppendAdvantagePreview(details, squadsHere);

        _hud.SetTooltip(terrain.Name, details.ToString(), TokenArt.TerrainColor(terrain));
    }

    /// <summary>
    /// While hovering an enemy squad with one or more own squads selected,
    /// forecasts which side is favoured in a duel.
    /// </summary>
    private void AppendAdvantagePreview(StringBuilder details, List<Squad> squadsHere)
    {
        if (_sim is null) return;

        Squad? hoveredEnemy = null;
        foreach (Squad squad in _sim.Squads)
        {
            if (!squad.IsAlive ||
                squad.Owner == _localFaction ||
                squad.Owner == Faction.Neutral)
                continue;
            if (squad.Id == _hoveredSquadId || squadsHere.Contains(squad))
            {
                hoveredEnemy = squad;
                break;
            }
        }
        if (hoveredEnemy is null) return;

        Squad? own = null;
        int bestDistance = int.MaxValue;
        foreach (int id in _selectedIds)
        {
            Squad? selected = _sim.GetSquad(id);
            if (selected is null || !selected.IsAlive || selected.Owner != _localFaction)
                continue;
            int distance = selected.Position.DistanceTo(hoveredEnemy.Position);
            if (distance < bestDistance ||
                (distance == bestDistance && (own is null || selected.Id < own.Id)))
            {
                bestDistance = distance;
                own = selected;
            }
        }
        if (own is null) return;

        CombatAdvantagePreview preview = _sim.PreviewAdvantage(own.Id, hoveredEnemy.Id);
        string verdict = preview.Side switch
        {
            CombatAdvantageSide.Attacker => "ADVANTAGE — your squad",
            CombatAdvantageSide.Defender => "DISADVANTAGE — enemy favoured",
            _ => "EVEN",
        };
        details.Append($"\n{own.Def.Name} vs {hoveredEnemy.Def.Name}: {verdict}");
        if (preview.Side != CombatAdvantageSide.Even)
        {
            details.Append(
                $"  (~{Math.Max(0, preview.AttackerTicksToRout) / 10.0:0.0}s vs " +
                $"~{Math.Max(0, preview.DefenderTicksToRout) / 10.0:0.0}s to destroy)");
        }
        int shown = 0;
        foreach (string reason in preview.Reasons)
        {
            if (shown >= 3) break;
            details.Append($"\n  · {reason}");
            shown++;
        }
    }

    /// <summary>
    /// Explains whether a hex is inside effective or only full supply coverage,
    /// so the player can tell if troops placed there need a building/drop.
    /// </summary>
    private void AppendSupplyCoverage(StringBuilder details, Hex coord)
    {
        if (_sim is null) return;

        if (_sim.Supply.OverlayFor(_localFaction).TryGetValue(coord, out SupplyCellState state))
        {
            switch (state)
            {
                case SupplyCellState.Linked:
                    details.Append("\nSupply coverage: effective now · linked");
                    break;
                case SupplyCellState.Unlinked:
                    details.Append("\nSupply coverage: effective now · running on local stock (unlinked)");
                    break;
                case SupplyCellState.Lost:
                    Building? source = FindCoverageBuilding(coord);
                    if (source is not null)
                        details.Append(
                            $"\nSupply coverage: within {source.Def.Name} full reach, lost while stock is low " +
                            $"({source.FoodStock}/{source.Def.FoodStock})");
                    else
                        details.Append("\nSupply coverage: within full reach, lost while stock is low");
                    break;
            }
            return;
        }

        details.Append("\nSupply coverage: outside — carried rations only");
    }

    private Building? FindCoverageBuilding(Hex coord)
    {
        if (_sim is null) return null;

        Building? best = null;
        int bestDistance = int.MaxValue;
        foreach (Building building in _sim.Buildings)
        {
            if (building.Owner != _localFaction || !building.IsComplete) continue;
            if (!building.FullFieldHexes.Contains(coord)) continue;
            int distance = building.Position.DistanceTo(coord);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = building;
            }
        }
        return best;
    }

    private string SquadSummary(Squad squad)
    {
        int tps = _sim?.Balance.TicksPerSecond ?? 10;
        string state;
        if (squad.IsRouting)
            state = "routing to the rear";
        else if (squad.IsRetreating)
            state = "retreating";
        else if (squad.IsStarving)
            state = "starving";
        else if (squad.IsHungry)
        {
            int remainingTicks = Math.Max(0, squad.HungryTicks - squad.TicksWithoutFood);
            int seconds = (remainingTicks + tps - 1) / tps;
            state = $"hungry {seconds}s";
        }
        else
            state = squad.IsSupported ? "supplied from field" : "supplied";

        if (squad.IsGuarding) state += ", guarding";

        return $"{squad.Name} ({SquadOwnerLabel(squad.Owner)}, {squad.Def.Name}, {state}, " +
               $"food {squad.CarriedFood}/{squad.MaxCarriedFood}" +
               $" ({squad.CarriedFood * 10}s), " +
               $"{squad.HealthPermille / 10}/{squad.MaxHealthPermille / 10} HP)";
    }

    private string ShipmentWagonSummary(ShipmentWagon wagon)
    {
        Shipment? shipment = _sim?.GetShipment(wagon.ShipmentId);
        string state = wagon.State switch
        {
            ShipmentWagonState.AtSource => "waiting at source",
            ShipmentWagonState.Loading => "loading",
            ShipmentWagonState.Outbound => "outbound",
            ShipmentWagonState.Unloading => "unloading",
            ShipmentWagonState.Returning => "returning",
            _ => "moving",
        };
        if (wagon.TimerTotalTicks > 0 &&
            wagon.State is ShipmentWagonState.Loading or ShipmentWagonState.Unloading)
        {
            int tps = _sim?.Balance.TicksPerSecond ?? 10;
            state += $" ({wagon.TimerTicks / (double)tps:0.0}s left)";
        }

        string name = shipment?.Name ?? "shipment";
        return $"{OwnerLabel(wagon.Owner)} wagon  ·  {name}  ·  " +
               $"{ResourceLabel(wagon.CargoType)} {wagon.Cargo}/{wagon.Capacity}  ·  {state}";
    }

    private string DropWagonSummary(DropWagon wagon)
    {
        int tps = _sim?.Balance.TicksPerSecond ?? 10;
        string state = wagon.Phase switch
        {
            DropWagonPhase.Outbound =>
                $"outbound, ETA {FormatTicks(EstimateDropEtaTicks(wagon))}",
            DropWagonPhase.Waiting =>
                $"waiting {(wagon.WaitTicksRemaining + tps - 1) / tps}s",
            DropWagonPhase.Returning => "returning",
            _ => "moving",
        };

        return $"{OwnerLabel(wagon.Owner)} drop wagon  ·  {state}  ·  " +
               $"food {wagon.FoodCargo}  ·  timber {wagon.TimberCargo}";
    }

    private int EstimateDropEtaTicks(DropWagon wagon)
    {
        if (_sim is null || !wagon.IsMoving) return 0;
        return _sim.EstimateWagonTravelTicks(wagon.Position, wagon.Path);
    }

    private bool HasFriendlySquadNear(Building building, Faction owner)
    {
        if (_sim is null) return false;
        int radius = _sim.Balance.Logistics.CampBuildRadius;
        return _sim.Squads.Any(s =>
            s.IsAlive && s.Owner == owner &&
            s.Position.DistanceTo(building.Position) <= radius);
    }

    private static string ExtractorTerrainLabel(ResourceType resource) => resource switch
    {
        ResourceType.Food => "grass",
        ResourceType.Timber => "forest",
        _ => "iron vein",
    };

    private static string ExtractorDisplayName(ExtractorDef def) => def.Resource switch
    {
        ResourceType.Food => def.Name,
        ResourceType.Timber => "Logging post",
        _ => def.Name,
    };

    private static string ResourceLabel(ResourceType resource) => resource switch
    {
        ResourceType.Food => "food",
        ResourceType.Timber => "timber",
        _ => "iron",
    };

    private string FormatCost(int cost)
    {
        if (_sim is null) return cost.ToString(CultureInfo.InvariantCulture);
        float value = cost / (float)_sim.Balance.CostScale;
        return value.ToString("0.0", CultureInfo.InvariantCulture);
    }

    private string OwnerLabel(Faction owner) =>
        owner == _localFaction ? "Your" : owner == _enemyFaction ? "Enemy" : "Neutral";

    private string SquadOwnerLabel(Faction owner) =>
        owner == _localFaction ? "yours" : owner == _enemyFaction ? "enemy" : "neutral";

    private static string KindLabel(MapSiteKind kind) => kind switch
    {
        MapSiteKind.Town => "capital",
        MapSiteKind.Farm => "farm",
        MapSiteKind.LumberCamp => "lumber camp",
        MapSiteKind.IronDeposit => "iron vein",
        _ => "site",
    };

    // ------------------------------------------------------------- input

    public override void _UnhandledInput(InputEvent @event)
    {
        if (_projection is null || _sim is null || _hud is null || _clock is null) return;

        if (@event is InputEventKey key && key.Pressed && !key.Echo)
        {
            switch (key.Keycode)
            {
                case Key.Escape:
                    if (IsAnyModal)
                        CancelActiveModal();
                    else if (_hud.HelpVisible)
                        _hud.SetHelpVisible(false);
                    else
                        SetSelection(new HashSet<int>());
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.Space:
                    TogglePause();
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.H:
                    _hud.ToggleHelp();
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.F3:
                    _hud.ToggleDebug();
                    RefreshDebugText();
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.F6:
                    ToggleAutoSlow();
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.F7:
                    ToggleRangeRings();
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.F8:
                    SaveReplayNow();
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.F9:
                    if (_netClient is not null)
                    {
                        _netClient.SendSurrender();
                        ShowNotice("Surrender sent.", NoticeColor, 2.0);
                    }
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.Tab:
                    ToggleSupplyFields();
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.Minus:
                case Key.KpSubtract:
                    StepSpeed(-1);
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.Equal:
                case Key.Plus:
                case Key.KpAdd:
                    StepSpeed(1);
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.B:
                    ToggleBuildMode();
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.Key1:
                    OnToolbarSelected(0);
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.Key2:
                    OnToolbarSelected(1);
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.Key3:
                    OnToolbarSelected(2);
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.Key4:
                    OnToolbarSelected(3);
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.Key5:
                    OnToolbarSelected(4);
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.Key6:
                    OnToolbarSelected(5);
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.Key7:
                    OnToolbarSelected(6);
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.Key8:
                    OnToolbarSelected(7);
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.Key9:
                    OnToolbarSelected(8);
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.U:
                    TryUpgradeHoveredBuilding();
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.R:
                    OrderRetreat();
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.C:
                    OrderCombine();
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.V:
                    OrderSplit();
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.X:
                    OrderDestroyRoad();
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.Home:
                    FitCameraToMap();
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.G:
                    JumpToLatestAlert();
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.Enter:
                case Key.KpEnter:
                    if (_draft is not null)
                    {
                        OnDraftAction("confirm");
                        GetViewport().SetInputAsHandled();
                        return;
                    }
                    break;
            }
        }

        if (@event is InputEventMouseButton mouseButton)
        {
            if (mouseButton.ButtonIndex == MouseButton.Middle)
            {
                _middlePanning = mouseButton.Pressed;
                GetViewport().SetInputAsHandled();
                return;
            }

            if (mouseButton.ButtonIndex == MouseButton.Left)
            {
                if (mouseButton.Pressed)
                    HandleLeftPress(mouseButton.ShiftPressed);
                else
                    HandleLeftRelease();
                GetViewport().SetInputAsHandled();
                return;
            }

            if (mouseButton.ButtonIndex == MouseButton.Right && mouseButton.Pressed)
            {
                HandleRightPress(mouseButton.CtrlPressed);
                GetViewport().SetInputAsHandled();
                return;
            }

            if (!mouseButton.Pressed) return;

            if (mouseButton.ButtonIndex == MouseButton.WheelUp)
            {
                ZoomAtMouse(1.12f);
                GetViewport().SetInputAsHandled();
            }
            else if (mouseButton.ButtonIndex == MouseButton.WheelDown)
            {
                ZoomAtMouse(1f / 1.12f);
                GetViewport().SetInputAsHandled();
            }
        }
        else if (@event is InputEventMouseMotion mouseMotion)
        {
            if (_middlePanning)
            {
                _projection.PanScreenDrag(mouseMotion.Position - mouseMotion.Relative, mouseMotion.Position);
                GetViewport().SetInputAsHandled();
            }
            else if (_roadMode && _roadDragging)
            {
                UpdateRoadDrag();
                GetViewport().SetInputAsHandled();
            }
            else if (_draft is { DraggingWaypoint: true })
            {
                UpdateWaypointDrag();
                GetViewport().SetInputAsHandled();
            }
            else if (_leftDown)
            {
                UpdateLeftDrag();
                GetViewport().SetInputAsHandled();
            }
        }
    }

    private void HandleLeftPress(bool shift)
    {
        if (IsPointerOverHud()) return;

        if (_rallyMode)
        {
            PlaceRallyPointAtMouse();
            return;
        }
        if (_extractorDef is not null)
        {
            PlaceExtractorAtMouse(shift);
            return;
        }
        if (_dropMode)
        {
            if (_dropSourceId == 0)
                TryPickDropSource();
            else
                PlaceDropRequestAtMouse(shift);
            return;
        }
        if (_buildDef is not null)
        {
            PlaceBuildingAtMouse(shift);
            return;
        }
        if (_roadMode)
        {
            BeginRoadDrag(shift);
            return;
        }
        if (_draft is not null)
        {
            if (_draft.Phase == DraftPhase.PickSource)
                TryPickDraftSource();
            else if (_draft.Phase == DraftPhase.PickDestination)
                TryPickDraftDestination();
            else
                BeginDraftWaypointDrag();
            return;
        }
        if (_guardMode)
        {
            TryPickGuardEdge();
            return;
        }

        BeginLeftDrag(shift);
    }

    private void HandleLeftRelease()
    {
        if (_roadMode && _roadDragging)
        {
            EndRoadDrag();
            return;
        }
        if (_draft is { DraggingWaypoint: true })
        {
            EndWaypointDrag();
            return;
        }
        if (_leftDown)
            EndLeftDrag();
    }

    private void HandleRightPress(bool attackMove)
    {
        if (_sim is null) return;

        if (_roadMode)
        {
            CancelActiveModal();
            ShowNotice("Road tool closed.", ConfirmColor, 1.2);
            return;
        }

        if (_draft is not null)
        {
            if (_draft.Phase == DraftPhase.Drafting && _draft.Waypoints.Count > 0)
            {
                _draft.Waypoints.RemoveAt(_draft.Waypoints.Count - 1);
                _draft.ActiveWaypointHex = null;
                RefreshDraftPreview();
                ShowNotice("Waypoint removed.", ConfirmColor, 1.2);
            }
            else
            {
                CancelActiveModal();
            }
            return;
        }

        if (_guardMode)
        {
            CancelActiveModal();
            return;
        }

        if (_rallyMode)
        {
            CancelActiveModal();
            return;
        }

        if (IsPlacementMode)
        {
            CancelActiveModal();
            ShowNotice("Placement cancelled.", ConfirmColor, 1.2);
            return;
        }

        IssueMoveOrder(attackMove);
    }

    private bool IsPointerOverHud() =>
        _hud?.IsPointerOverHud(GetViewport().GetMousePosition()) == true;

    // ------------------------------------------------------------- selection

    private void BeginLeftDrag(bool additive)
    {
        if (IsPointerOverHud()) return;

        _leftDown = true;
        _boxSelecting = false;
        _dragAdditive = additive;
        _dragStartScreen = GetViewport().GetMousePosition();
        _dragCurrentScreen = _dragStartScreen;
        _selectionBox?.HideRect();
    }

    private void UpdateLeftDrag()
    {
        _dragCurrentScreen = GetViewport().GetMousePosition();

        if (!_boxSelecting &&
            _dragStartScreen.DistanceTo(_dragCurrentScreen) > DragThreshold)
            _boxSelecting = true;

        if (_boxSelecting)
            _selectionBox?.ShowRect(RectFromPoints(_dragStartScreen, _dragCurrentScreen));
    }

    private void EndLeftDrag()
    {
        if (!_leftDown) return;
        _leftDown = false;

        if (!_boxSelecting &&
            _dragStartScreen.DistanceTo(GetViewport().GetMousePosition()) > DragThreshold)
        {
            _dragCurrentScreen = GetViewport().GetMousePosition();
            _boxSelecting = true;
        }

        if (_boxSelecting)
        {
            _boxSelecting = false;
            _selectionBox?.HideRect();
            CompleteBoxSelection(RectFromPoints(_dragStartScreen, _dragCurrentScreen));
        }
        else
        {
            HandleClickSelection(_dragAdditive);
        }
    }

    private void CompleteBoxSelection(Rect2 screenRect)
    {
        if (_sim is null || _squadView is null) return;

        var picked = _dragAdditive
            ? new HashSet<int>(_selectedIds)
            : new HashSet<int>();

        foreach (Squad squad in _sim.Squads)
        {
            if (squad.Owner != _localFaction || !squad.IsAlive) continue;
            Vector2 screen = _squadView.VisualWorldPosition(squad);
            if (screenRect.HasPoint(screen)) picked.Add(squad.Id);
        }

        SetSelection(picked);
    }

    private void HandleClickSelection(bool additive)
    {
        if (_sim is null || _projection is null || _squadView is null) return;

        Vector2 mouse = GetViewport().GetMousePosition();

        // Pick between a building and a squad by distance relative to each
        // token's own hit size, so a squad standing on a building hex stays
        // clickable without making the building unclickable.
        Building? pickedBuilding = null;
        float bestBuilding = float.MaxValue;
        foreach (Building building in _sim.Buildings)
        {
            float score = BuildingView.PickScore(_projection, building, mouse);
            if (score <= 1f && score < bestBuilding)
            {
                bestBuilding = score;
                pickedBuilding = building;
            }
        }

        Squad? pickedSquad = null;
        float bestSquad = float.MaxValue;
        const float squadPickRadius = 21f;
        foreach (Squad squad in _sim.Squads)
        {
            if (squad.Owner != _localFaction || !squad.IsAlive) continue;
            float score = _squadView.VisualWorldPosition(squad).DistanceTo(mouse) / squadPickRadius;
            if (score <= 1f && score < bestSquad)
            {
                bestSquad = score;
                pickedSquad = squad;
            }
        }

        if (OS.GetEnvironment("BP_DEBUG_INPUT") == "1")
        {
            GD.Print($"Input: click screen={mouse} " +
                     $"squad={pickedSquad?.Name ?? "none"} " +
                     $"building={pickedBuilding?.Def.Name ?? "none"}");
        }

        bool squadWins = pickedSquad is not null &&
                         (pickedBuilding is null || bestSquad <= bestBuilding);
        if (!squadWins)
        {
            if (pickedBuilding is not null)
            {
                SelectBuilding(pickedBuilding.Id);
                return;
            }

            int pickedShipment = PickShipmentAt(mouse);
            if (pickedShipment > 0)
            {
                SelectShipment(pickedShipment);
                return;
            }

            if (!additive)
                SetSelection(new HashSet<int>());
            return;
        }

        var next = additive
            ? new HashSet<int>(_selectedIds)
            : new HashSet<int>();

        // Clicking a merged stack selects every squad on that hex.
        var stackIds = new HashSet<int>();
        foreach (Squad other in _sim.Squads)
        {
            if (!other.IsAlive || other.Owner != pickedSquad!.Owner) continue;
            if (other.Position != pickedSquad.Position) continue;
            stackIds.Add(other.Id);
        }
        stackIds.Add(pickedSquad!.Id);

        if (additive && stackIds.All(next.Contains))
        {
            foreach (int id in stackIds) next.Remove(id);
        }
        else
        {
            foreach (int id in stackIds) next.Add(id);
        }

        SetSelection(next);
    }

    private int PickShipmentAt(Vector2 mouse)
    {
        if (_sim is null || _projection is null) return 0;

        int bestId = 0;
        float bestDistance = 11f;
        foreach (Shipment shipment in _sim.Shipments.OrderBy(s => s.Id))
        {
            if (shipment.Path.Count == 0) continue;
            Vector2 previous = _projection.HexToScreen(shipment.SourcePosition, ShipmentView.RouteLift);
            foreach (Hex hex in shipment.Path)
            {
                Vector2 current = _projection.HexToScreen(hex, ShipmentView.RouteLift);
                float distance = DistanceToSegment(mouse, previous, current);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    bestId = shipment.Id;
                }
                previous = current;
            }
        }
        return bestId;
    }

    private static float DistanceToSegment(Vector2 point, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float lengthSq = ab.LengthSquared();
        if (lengthSq <= 0.0001f) return point.DistanceTo(a);
        float t = Mathf.Clamp((point - a).Dot(ab) / lengthSq, 0f, 1f);
        return point.DistanceTo(a + ab * t);
    }

    /// <summary>Enemy building under the cursor, for right-click siege orders.</summary>
    private Building? PickEnemyBuildingAt(Vector2 screen)
    {
        if (_sim is null || _projection is null) return null;

        Building? best = null;
        float bestScore = 1f;
        foreach (Building building in _sim.Buildings)
        {
            if (building.Owner != _enemyFaction || !building.IsComplete) continue;
            float score = BuildingView.PickScore(_projection, building, screen);
            if (score <= 1f && score < bestScore)
            {
                bestScore = score;
                best = building;
            }
        }
        return best;
    }

    /// <summary>Enemy extractor (farm / logging post / iron mine) under the cursor, for capture orders.</summary>
    private Extractor? PickEnemyExtractorAt(Vector2 screen)
    {
        if (_sim is null || _projection is null) return null;

        Extractor? best = null;
        float bestScore = 1f;
        foreach (Extractor extractor in _sim.Extractors)
        {
            if (extractor.Owner == _localFaction || !extractor.IsComplete) continue;
            float score = LogisticsView.PickScore(_projection, extractor, screen);
            if (score <= 1f && score < bestScore)
            {
                bestScore = score;
                best = extractor;
            }
        }
        return best;
    }

    /// <summary>Enemy squad token under the cursor, for right-click focus orders.</summary>
    private Squad? PickEnemySquadAt(Vector2 screen) => PickSquadAt(screen, _enemyFaction);

    /// <summary>Squad token under the cursor, optionally restricted to one faction.</summary>
    private Squad? PickSquadAt(Vector2 screen, Faction? owner = null)
    {
        if (_sim is null || _squadView is null) return null;

        Squad? best = null;
        float bestDistance = 30f;
        foreach (Squad squad in _sim.Squads)
        {
            if (!squad.IsAlive) continue;
            if (owner is { } faction && squad.Owner != faction) continue;
            float distance = _squadView.VisualWorldPosition(squad).DistanceTo(screen);
            if (distance < bestDistance ||
                (Mathf.IsEqualApprox(distance, bestDistance) &&
                 (best is null || squad.Id < best.Id)))
            {
                bestDistance = distance;
                best = squad;
            }
        }
        return best;
    }

    private void OrderRetreat()
    {
        if (_sim is null) return;

        if (_selectedIds.Count == 0)
        {
            ShowNotice("Select a squad first.", NoticeColor, 1.6);
            return;
        }

        GameCommand command = Commands.Retreat(_localFaction, _selectedIds);
        int issued = _sim.PreviewAcceptedCount(command);
        if (issued == 0)
        {
            ShowNotice("No squad could retreat.", NoticeColor, 1.8);
            return;
        }

        Submit(command);
        ShowNotice(
            issued == 1 ? "Squad retreating." : $"{issued} squads retreating.",
            ConfirmColor,
            1.6);
        RefreshSelectionPanel();
    }

    private void OrderCombine()
    {
        if (_sim is null) return;

        if (_selectedIds.Count < 2)
        {
            ShowNotice("Select at least two squads to combine.", NoticeColor, 1.6);
            return;
        }

        GameCommand command = Commands.CombineSquads(_localFaction, _selectedIds);
        int accepted = _sim.PreviewAcceptedCount(command);
        if (accepted == 0)
        {
            ShowNotice("Those squads are already combined here.", NoticeColor, 1.8);
            return;
        }

        Submit(command);
        ShowNotice($"Combined {accepted} squads into one group.", ConfirmColor, 1.6);
        _squadView?.QueueRedraw();
        RefreshSelectionPanel();
    }

    private void OrderSplit()
    {
        if (_sim is null) return;

        if (_selectedIds.Count == 0)
        {
            ShowNotice("Select a combined group first.", NoticeColor, 1.6);
            return;
        }

        GameCommand command = Commands.SplitSquads(_localFaction, _selectedIds);
        int accepted = _sim.PreviewAcceptedCount(command);
        if (accepted == 0)
        {
            ShowNotice("Selected squads are not combined.", NoticeColor, 1.6);
            return;
        }

        Submit(command);
        ShowNotice($"Split {accepted} squads.", ConfirmColor, 1.6);
        _squadView?.QueueRedraw();
        RefreshSelectionPanel();
    }

    private void OrderDestroyRoad()
    {
        if (_sim is null) return;

        HexEdge? hovered = _hoveredRoadEdge
            ?? NearestRoadEdge(GetViewport().GetMousePosition());
        if (hovered is not { } edge)
        {
            ShowNotice("Hover a road segment to destroy it.", NoticeColor, 1.8);
            return;
        }

        RoadSegment? segment = _sim.Roads.SegmentAt(edge);
        if (segment is null || segment.State != RoadSegmentState.Active)
        {
            ShowNotice("Only an active, player-built road can be destroyed.", NoticeColor, 1.8);
            return;
        }

        if (_selectedIds.Count == 0)
        {
            ShowNotice("Select a squad standing on the road first.", NoticeColor, 1.8);
            return;
        }

        bool holdEdge = false;
        foreach (int id in _selectedIds)
        {
            Squad? squad = _sim.GetSquad(id);
            if (squad is null || !squad.IsAlive) continue;
            if (squad.Position == edge.A || squad.Position == edge.B)
            {
                holdEdge = true;
                break;
            }
        }
        if (!holdEdge)
        {
            ShowNotice("Move a selected squad onto that road first.", NoticeColor, 1.8);
            return;
        }

        GameCommand command = Commands.DestroyRoad(_localFaction, edge);
        if (_sim.PreviewAcceptedCount(command) == 0)
        {
            ShowNotice("That road cannot be destroyed.", NoticeColor, 1.8);
            return;
        }

        Submit(command);
        ShowNotice("Road demolition ordered.", ConfirmColor, 1.6);
        RefreshHoverPanel();
    }

    private void SelectBuilding(int buildingId)
    {        _selectedBuildingId = buildingId;
        _selectedShipmentId = 0;
        _shipmentView?.SetSelectedShipment(0);
        _selectedIds.Clear();
        _squadView?.SetSelected(_selectedIds);
        RefreshSelectionPanel();
    }

    private void SelectShipment(int shipmentId)
    {
        _selectedShipmentId = shipmentId;
        _selectedBuildingId = 0;
        _selectedIds.Clear();
        _squadView?.SetSelected(_selectedIds);
        _shipmentView?.SetSelectedShipment(shipmentId);
        RefreshSelectionPanel();
    }

    private void IssueMoveOrder(bool attackMove)
    {
        if (_sim is null || _projection is null) return;
        if (IsPointerOverHud()) return;

        Hex target = _projection.ScreenToHex(GetViewport().GetMousePosition());
        if (!_sim.Map.Contains(target)) return;

        if (_selectedIds.Count == 0)
        {
            ShowNotice("Select a squad first.", NoticeColor, 1.8);
            return;
        }

        if (_selectedIds.All(id =>
            {
                Squad? selected = _sim.GetSquad(id);
                return selected is null || selected.IsRouting || selected.IsRetreating;
            }))
        {
            ShowNotice("Retreating squads cannot be controlled until they arrive.", NoticeColor, 2.0);
            return;
        }

        Squad? focus = PickEnemySquadAt(GetViewport().GetMousePosition());
        if (focus is not null)
        {
            GameCommand focusCommand = Commands.FocusSquad(_localFaction, _selectedIds, focus.Id);
            int focusAccepted = _sim.PreviewAcceptedCount(focusCommand);
            if (focusAccepted == 0)
            {
                ShowNotice("No squad accepted the focus order.", NoticeColor, 1.8);
                return;
            }
            Submit(focusCommand);
            string focusNoun = focusAccepted == 1 ? "squad" : "squads";
            ShowNotice($"Focusing {focus.Name} · {focusAccepted} {focusNoun}.", ConfirmColor, 1.5);
            RefreshSelectionPanel();
            return;
        }

        Building? buildingTarget = PickEnemyBuildingAt(GetViewport().GetMousePosition());
        if (buildingTarget is not null)
        {
            if (attackMove)
            {
                // Ctrl + right-click keeps the old siege/destroy order.
                GameCommand siegeCommand = Commands.AttackBuilding(
                    _localFaction, _selectedIds, buildingTarget.Id);
                int siegeAccepted = _sim.PreviewAcceptedCount(siegeCommand);
                if (siegeAccepted == 0)
                {
                    ShowNotice("No squad accepted the attack order.", NoticeColor, 1.8);
                    return;
                }
                Submit(siegeCommand);
                string siegeNoun = siegeAccepted == 1 ? "squad" : "squads";
                ShowNotice($"Attacking {buildingTarget.Def.Name} · {siegeAccepted} {siegeNoun}.",
                    ConfirmColor, 1.5);
                RefreshSelectionPanel();
                return;
            }

            // Plain right-click occupies the building hex for capture.
            GameCommand captureCommand = Commands.GroupMove(
                _localFaction, _selectedIds, buildingTarget.Position, SquadMoveMode.AttackMove);
            int captureAccepted = _sim.PreviewAcceptedCount(captureCommand);
            if (captureAccepted == 0)
            {
                ShowNotice("No squad could move onto that building.", NoticeColor, 1.8);
                return;
            }
            Submit(captureCommand);
            string captureNoun = captureAccepted == 1 ? "squad" : "squads";
            ShowNotice($"Capture order · {captureAccepted} {captureNoun} moving onto " +
                       $"{buildingTarget.Def.Name}. Hold the hex for 60 s.", ConfirmColor, 1.8);
            RefreshSelectionPanel();
            return;
        }

        Extractor? extractorTarget = PickEnemyExtractorAt(GetViewport().GetMousePosition());
        if (extractorTarget is not null)
        {
            // Extractors have no HP/siege mode: plain and Ctrl+right-click both
            // send the capture occupation order (instead of a plain ground move).
            GameCommand captureCommand = Commands.GroupMove(
                _localFaction, _selectedIds, extractorTarget.Position, SquadMoveMode.AttackMove);
            int captureAccepted = _sim.PreviewAcceptedCount(captureCommand);
            if (captureAccepted == 0)
            {
                ShowNotice("No squad could move onto that extractor.", NoticeColor, 1.8);
                return;
            }
            Submit(captureCommand);
            string captureNoun = captureAccepted == 1 ? "squad" : "squads";
            string captureName = extractorTarget.Def.Resource == ResourceType.Timber
                ? "Logging post"
                : extractorTarget.Def.Name;
            double captureSeconds = _sim.Balance.Ai.CaptureTicks / (double)_sim.Balance.TicksPerSecond;
            ShowNotice($"Capture order · {captureAccepted} {captureNoun} moving onto " +
                       $"{captureName}. Hold the hex for {captureSeconds:0}s.", ConfirmColor, 1.8);
            RefreshSelectionPanel();
            return;
        }

        SquadMoveMode mode = attackMove ? SquadMoveMode.AttackMove : SquadMoveMode.Move;
        GameCommand command = Commands.GroupMove(_localFaction, _selectedIds, target, mode);
        int accepted = _sim.PreviewAcceptedCount(command);
        if (accepted == 0)
        {
            ShowNotice("No squad accepted the order.", NoticeColor, 1.8);
            return;
        }
        Submit(command);
        _squadView?.QueueRedraw();
        string noun = accepted == 1 ? "squad" : "squads";
        string order = attackMove ? "Attack-move" : "Move (hold fire)";
        ShowNotice($"{order} order sent · {accepted} {noun}", ConfirmColor, 1.4);
        RefreshSelectionPanel();
    }

    private void SetSelection(HashSet<int> ids)
    {
        _selectedIds.Clear();
        foreach (int id in ids) _selectedIds.Add(id);
        _selectedBuildingId = 0;
        _selectedShipmentId = 0;
        _shipmentView?.SetSelectedShipment(0);

        _squadView?.SetSelected(_selectedIds);
        RefreshSelectionPanel();
    }

    private void RefreshSelectionPanel()
    {
        if (_hud is null || _sim is null) return;

        if (_draft is not null)
        {
            _hud.SetSelection(string.Empty, string.Empty);
            _hud.HideShipmentCard();
            return;
        }

        if (_selectedShipmentId > 0)
        {
            Shipment? shipment = _sim.GetShipment(_selectedShipmentId);
            if (shipment is not null)
            {
                _hud.SetSelection(string.Empty, string.Empty);
                _hud.SetShipmentCard(BuildShipmentCard(shipment));
                return;
            }
            _selectedShipmentId = 0;
            _shipmentView?.SetSelectedShipment(0);
        }
        _hud.HideShipmentCard();

        if (_selectedBuildingId > 0)
        {
            Building? building = _sim.GetBuilding(_selectedBuildingId);
            if (building is not null)
            {
                if (building.Owner == _localFaction && building.Def.IsSettlement)
                {
                    _hud.SetTownCard(BuildTownCard(building));
                    return;
                }

                _hud.HideTownCard();
                _hud.SetBuildingCard(BuildBuildingCard(building));
                return;
            }
            _selectedBuildingId = 0;
        }
        _hud.HideTownCard();

        List<Squad> selected = _selectedIds
            .OrderBy(id => id)
            .Select(id => _sim.GetSquad(id))
            .Where(squad => squad is not null && squad.IsAlive)
            .Select(squad => squad!)
            .ToList();

        if (selected.Count == 0)
        {
            _hud.SetSelection(string.Empty, string.Empty);
            return;
        }

        if (selected.Count == 1)
        {
            Squad squad = selected[0];
            _hud.SetSelection(
                squad.Name.ToUpperInvariant(),
                SquadCardLine(squad, includeName: false),
                "Guard road",
                squad.IsInGroup
                    ? "Combined group. V splits them; R retreats."
                    : "Patrols this road stretch. R retreats; select more squads to combine (C).");
            _hud.SetRetreatAvailable(!squad.IsRouting && !squad.IsRetreating);
            return;
        }

        IEnumerable<string> lines = selected.Select(squad => SquadCardLine(squad, includeName: true));
        _hud.SetSelection(
            $"{selected.Count} SQUADS",
            string.Join("\n", lines),
            "Guard road",
            "Guard road patrols the selected stretch. C combines · V splits · R retreats.");
        _hud.SetRetreatAvailable(selected.Any(squad => !squad.IsRouting && !squad.IsRetreating));
    }

    private ShipmentCardModel BuildShipmentCard(Shipment shipment)
    {
        bool editable = shipment.Owner == _localFaction;
        string title = editable ? "YOUR SHIPMENT" : "ENEMY SHIPMENT";
        string wagonWord = shipment.WagonCount == 1 ? "wagon" : "wagons";
        string route = $"{shipment.SourceLabel} \u2192 {shipment.DestinationLabel}  ·  " +
                       $"{ResourceLabel(shipment.CargoType)}  ·  {shipment.WagonCount} {wagonWord}";
        if (shipment.RespawningWagons > 0)
            route += $"  ·  {shipment.RespawningWagons} replacing";

        (string status, Color color) = shipment.Warning switch
        {
            ShipmentWarning.None => ("Running", TokenArt.Good),
            ShipmentWarning.Paused => ("Paused \u2014 wagons hold; destination is not linked", NoticeColor),
            ShipmentWarning.BlockedCut => ("BLOCKED \u2014 road cut, waiting for repair", TokenArt.Danger),
            ShipmentWarning.BlockedNoPath => ("BLOCKED \u2014 no detour available", TokenArt.Danger),
            ShipmentWarning.SourceEmpty => ("STARVED \u2014 source has nothing to load", TokenArt.Warning),
            ShipmentWarning.DestinationFull => ("Destination is full \u2014 wagons wait at the source", TokenArt.Warning),
            ShipmentWarning.DestinationNearlyFull =>
                ("Running \u2014 destination nearly full, partial loads", TokenArt.Good),
            _ => ("Running", TokenArt.Good),
        };
        if (shipment.Warning == ShipmentWarning.None && shipment.RespawningWagons > 0 && shipment.WagonsAlive == 0)
            status = "All wagons lost \u2014 replacements on the way";

        int maxWagons = _sim!.Balance.Routes.MaxWagonsPerRoute;
        int minWagons = Math.Max(1, _sim.Balance.Routes.MinWagonsPerRoute);
        bool canDecrease = editable && shipment.WagonCount > minWagons;
        bool canIncrease = editable && shipment.WagonCount < maxWagons && _sim.FreeWagons(shipment.Owner) > 0;

        return new ShipmentCardModel(
            title,
            shipment.Name,
            route,
            status,
            color,
            editable,
            shipment.WagonCount,
            canDecrease,
            canIncrease,
            $"Priority: {shipment.Priority}",
            shipment.CutPolicy == CutPolicy.Detour ? "If road cut: Detour" : "If road cut: Wait",
            shipment.IsPaused ? "Resume" : "Pause");
    }

    private void OnShipmentAction(string action)
    {
        if (_sim is null || _hud is null || _selectedShipmentId == 0 || _draft is not null) return;

        Shipment? shipment = _sim.GetShipment(_selectedShipmentId);
        if (shipment is null || shipment.Owner != _localFaction) return;

        switch (action)
        {
            case "wagons-":
                if (shipment.WagonCount > 1)
                {
                    Submit(Commands.UpdateShipment(_localFaction, shipment.Id,
                        shipment.WagonCount - 1, shipment.Priority, shipment.CutPolicy,
                        shipment.Waypoints));
                }
                break;

            case "wagons+":
                Submit(Commands.UpdateShipment(_localFaction, shipment.Id,
                    shipment.WagonCount + 1, shipment.Priority, shipment.CutPolicy,
                    shipment.Waypoints));
                break;

            case "priority":
            {
                ShipmentPriority next = shipment.Priority switch
                {
                    ShipmentPriority.Low => ShipmentPriority.Normal,
                    ShipmentPriority.Normal => ShipmentPriority.High,
                    _ => ShipmentPriority.Low,
                };
                Submit(Commands.UpdateShipment(_localFaction, shipment.Id,
                    shipment.WagonCount, next, shipment.CutPolicy, shipment.Waypoints));
                break;
            }

            case "policy":
            {
                CutPolicy next = shipment.CutPolicy == CutPolicy.Detour ? CutPolicy.Wait : CutPolicy.Detour;
                Submit(Commands.UpdateShipment(_localFaction, shipment.Id,
                    shipment.WagonCount, shipment.Priority, next, shipment.Waypoints));
                break;
            }

            case "pause":
                Submit(Commands.PauseShipment(_localFaction, shipment.Id, !shipment.IsPaused));
                break;

            case "edit":
                BeginEditShipment(shipment);
                return;

            case "delete":
                Submit(Commands.DeleteShipment(_localFaction, shipment.Id));
                _selectedShipmentId = 0;
                _shipmentView?.SetSelectedShipment(0);
                ShowNotice("Shipment delete ordered — wagons return when applied.", ConfirmColor, 2.0);
                break;
        }

        RefreshTopBar();
        RefreshToolbar();
        RefreshAlert();
        RefreshSelectionPanel();
    }

    private BuildingCardModel BuildBuildingCard(Building building)
    {
        Balance bal = _sim!.Balance;
        string owner = building.Owner == _localFaction ? "YOUR"
            : building.Owner == _enemyFaction ? "ENEMY" : "NEUTRAL";
        string title = $"{owner} {building.Def.Name.ToUpperInvariant()}";
        bool complete = building.IsComplete;
        string link;
        if (complete)
        {
            if (building.Def.IsSettlement) link = "linked";
            else if (building.Def.Key == "drop_point") link = "one-off drop";
            else if (building.IsLinked) link = "linked";
            else if (building.HasIncomingRoute) link = "incoming shipment blocked or paused";
            else link = "needs route";
        }
        else
        {
            link = "not built yet";
        }

        string subtitle = complete
            ? $"HP {building.Health} / {building.MaxHealth}  ·  Food {building.FoodStock} / {building.Def.FoodStock}  ·  {link}"
            : $"Under construction (invulnerable)  ·  starts empty  ·  {link}";
        float stockFraction = complete && building.Def.FoodStock > 0
            ? Mathf.Clamp((float)building.FoodStock / building.Def.FoodStock, 0f, 1f)
            : 0f;

        string? progressLabel = null;
        float progressFraction = 0f;
        Color progressColor = TokenArt.Warning;

        if (!complete)
        {
            float progress = ConstructionProgress(building);
            double seconds = building.ConstructionRemainingTicks / (double)bal.TicksPerSecond;
            progressLabel = $"Construction  {Mathf.RoundToInt(progress * 100f)}%  ·  {seconds:0.0}s left";
            progressFraction = progress;
            progressColor = TokenArt.Warning;
        }
        else if (building.IsUpgrading && building.UpgradeToDef is not null)
        {
            double seconds = building.UpgradeRemainingTicks / (double)bal.TicksPerSecond;
            progressLabel = $"Upgrading to {building.UpgradeToDef.Name}  ·  " +
                            $"{Mathf.RoundToInt((float)building.UpgradeProgress * 100f)}%  ·  {seconds:0.0}s left";
            progressFraction = (float)building.UpgradeProgress;
            progressColor = TokenArt.Gold;
        }

        var notes = new List<string>();
        if (building.Def.Key == "drop_point")
        {
            int campCost = bal.Buildings.TryGetValue("camp", out BuildingDef? campDef) ? campDef.TimberCost : 15;
            notes.Add($"Local timber {building.TimberStock} / {campCost} for a camp");
            if (complete)
            {
                if (building.IsUpgrading)
                {
                    notes.Add("Squad building camp  ·  pauses if the squad leaves");
                }
                else
                {
                    DropWagon? waiting = _sim.DropWagons.FirstOrDefault(d =>
                        d.Phase == DropWagonPhase.Waiting && d.DropPointBuildingId == building.Id);
                    if (waiting is not null)
                        notes.Add($"Drop wagon waiting for a squad  ·  {FormatTicks(waiting.WaitTicksRemaining)} left");

                    if (building.TimberStock >= campCost)
                        notes.Add("Move a friendly squad within 1 hex to build a Camp");
                    else
                        notes.Add("Needs local timber and a nearby squad to become a Camp");
                }
            }
        }
        else if (building.Def.Key == "camp" && complete && !building.IsUpgrading)
        {
            notes.Add("Feeds nearby squads within 1 hex");
        }
        else if (building.Def.Key == "siege_workshop")
        {
            notes.Add("Unlocks catapult recruiting at your capital or towns");
        }
        else if (complete && building.Def.Key is "warehouse" or "depot" or "camp" && !building.HasIncomingRoute)
        {
            notes.Add("Create a shipment from a town or warehouse to link this field");
        }

        string? actionText = null;
        bool actionEnabled = false;
        string? actionReason = null;
        if (building.Owner == _localFaction)
        {
            UpgradePreview? preview = _sim.PreviewUpgrade(building.Id, _localFaction);
            if (preview is not null)
            {
                actionText = $"Upgrade to {preview.Target.Name}  ·  {preview.TimberCost} timber  ·  {FormatTicks(preview.Ticks)}";
                actionEnabled = preview.Legal;
                if (!preview.Legal)
                    actionReason = UpgradeRejectionText(preview.Rejection, preview.Target);
            }
        }

        return new BuildingCardModel(
            title,
            subtitle,
            stockFraction,
            progressLabel,
            progressFraction,
            progressColor,
            string.Join("\n", notes),
            actionText,
            actionEnabled,
            actionReason);
    }

    private static float ConstructionProgress(Building building)
    {
        if (building.Def.BuildTicks <= 0) return 1f;
        return 1f - (float)building.ConstructionRemainingTicks / building.Def.BuildTicks;
    }

    // ------------------------------------------------------------ recruiting UI

    private TownCardModel BuildTownCard(Building town)
    {
        Balance balance = _sim!.Balance;
        int count = _sim.SquadCount(_localFaction);
        int limit = _sim.SquadLimit(_localFaction);
        int secondsPerSquad = balance.Recruit.TicksPerSquad / balance.TicksPerSecond;

        string link = town.IsComplete ? "linked" : "not built yet";
        string subtitle =
            $"HP {town.Health}/{town.MaxHealth}  ·  Food {town.FoodStock}/{town.Def.FoodStock}  ·  {link}";

        string army =
            $"Army {count}/{limit}  ·  {_sim.QueuedSquads(_localFaction)} in training";

        var buttons = new List<RecruitButtonModel>();
        foreach (SquadType type in new[]
                 {
                     SquadType.Pikeman, SquadType.Cavalry,
                     SquadType.Archer, SquadType.Catapult,
                 })
        {
            SquadTypeDef def = balance.SquadTypes[type];
            RecruitPreview? preview = _sim.PreviewRecruit(town.Id, type, _localFaction);
            bool enabled = preview?.Legal == true;
            string reason = preview is null
                ? "Unavailable"
                : RecruitRejectionText(preview.Rejection, def, town);
            buttons.Add(new RecruitButtonModel(
                type,
                $"{def.Name}  ·  {def.FoodCost}f + {def.TimberCost}t" +
                (def.IronCost > 0 ? $" + {def.IronCost}i" : string.Empty) +
                $"  ·  {secondsPerSquad}s",
                enabled,
                reason));
        }

        string? progressLabel = null;
        float progress = 0f;
        RecruitOrder? current = town.CurrentRecruit;
        if (current is not null)
        {
            if (current.ReadyToDeploy)
            {
                progressLabel = $"{current.Name} ready · waiting for a free hex";
                progress = 1f;
            }
            else
            {
                int total = Math.Max(1, current.TotalTicks);
                double seconds = current.TicksRemaining / (double)balance.TicksPerSecond;
                progressLabel =
                    $"Training {current.Name}  ·  {Mathf.RoundToInt(100f * (1f - (float)current.TicksRemaining / total))}%  ·  {seconds:0.0}s left";
                progress = 1f - (float)current.TicksRemaining / total;
            }
        }

        var queued = town.RecruitQueue.Skip(1).Select(order => order.Name).ToList();
        string queue = queued.Count > 0
            ? "Queue: " + string.Join(", ", queued)
            : "Queue empty.";

        string rally = town.RallyPoint is { } rallyHex
            ? $"Rally: {(rallyHex.ToOddROffset().Col, rallyHex.ToOddROffset().Row)}"
            : "Rally: not set · new squads stay here";

        if (town.RecruitQueue.Count == 0 && !_sim.HasCompletedWorkshop(_localFaction))
            queue += "  ·  Build a Siege Workshop to unlock catapults.";
        else if (!_sim.HasCompletedWorkshop(_localFaction))
            queue += "  ·  Catapults need a Siege Workshop.";

        return new TownCardModel(
            $"YOUR {town.Def.Name.ToUpperInvariant()}",
            subtitle,
            army,
            progressLabel,
            progress,
            buttons,
            queue,
            town.RecruitQueue.Count > 0,
            rally,
            town.RallyPoint is not null);
    }

    private string RecruitRejectionText(
        RecruitRejection rejection,
        SquadTypeDef def,
        Building town)
    {
        return rejection switch
        {
            RecruitRejection.None => "Ready to recruit.",
            RecruitRejection.NotFound => "Capital or town not found.",
            RecruitRejection.WrongOwner => "That settlement is not yours.",
            RecruitRejection.NotTown => "Only capitals and towns can recruit.",
            RecruitRejection.NotComplete => "That settlement is not built yet.",
            RecruitRejection.LimitReached =>
                $"Army limit reached ({_sim?.SquadCount(_localFaction)}/{_sim?.SquadLimit(_localFaction)}).",
            RecruitRejection.NotEnoughFood =>
                $"It needs {def.FoodCost} food (has {town.FoodStock}).",
            RecruitRejection.NotEnoughTimber =>
                $"Need {def.TimberCost} timber (have {_sim?.GetEconomy(_localFaction).Timber}).",
            RecruitRejection.NotEnoughIron =>
                $"Need {def.IronCost} iron (have {_sim?.GetEconomy(_localFaction).Iron}).",
            RecruitRejection.RequiresWorkshop => "Build a completed Siege Workshop first.",
            _ => "Cannot recruit that unit.",
        };
    }

    private void OnRecruitPressed(SquadType type)
    {
        if (_sim is null || _selectedBuildingId == 0) return;

        Building? town = _sim.GetBuilding(_selectedBuildingId);
        if (town is null) return;

        RecruitPreview? preview = _sim.PreviewRecruit(_selectedBuildingId, type, _localFaction);
        SquadTypeDef previewDef = _sim.Balance.SquadTypes[type];
        if (preview is null || !preview.Legal)
        {
            ShowNotice(
                RecruitRejectionText(preview?.Rejection ?? RecruitRejection.UnknownType, previewDef, town),
                NoticeColor,
                2.2);
            RefreshSelectionPanel();
            return;
        }

        Submit(Commands.Recruit(_localFaction, _selectedBuildingId, type));
        int seconds = _sim.Balance.Recruit.TicksPerSquad / _sim.Balance.TicksPerSecond;
        ShowNotice($"{_sim.Balance.SquadTypes[type].Name} queued · {seconds}s", ConfirmColor, 1.4);
        RefreshTopBar();
        RefreshSelectionPanel();
    }

    private void OnRallyPressed()
    {
        if (_sim is null || _selectedBuildingId == 0) return;
        Building? town = _sim.GetBuilding(_selectedBuildingId);
        if (town is null || town.Owner != _localFaction || !town.Def.IsSettlement) return;
        EnterRallyMode(town.Id);
    }

    private void OnCancelRecruitPressed()
    {
        if (_sim is null || _selectedBuildingId == 0) return;
        Building? town = _sim.GetBuilding(_selectedBuildingId);
        if (town is null || town.RecruitQueue.Count == 0)
        {
            ShowNotice("Nothing queued to cancel.", NoticeColor, 1.5);
            return;
        }

        Submit(Commands.CancelRecruit(_localFaction, _selectedBuildingId));
        ShowNotice("Recruitment cancelled · costs refunded.", ConfirmColor, 1.6);
        RefreshTopBar();
        RefreshSelectionPanel();
    }

    // ------------------------------------------------------------ rally point

    private void EnterRallyMode(int townId)
    {
        if (_sim is null || _hud is null || _rallyView is null) return;

        Building? town = _sim.GetBuilding(townId);
        if (town is null || town.Owner != _localFaction || !town.Def.IsSettlement) return;

        CancelAllModes();
        _rallyMode = true;
        _rallyTownId = townId;
        _rallyView.SetMode(townId, null);
        ShowNotice("Choose a rally hex for new squads.", ConfirmColor, 1.4);
        UpdateRallyPreview();
    }

    private void UpdateRallyPreview()
    {
        if (_sim is null || _projection is null || _hud is null || !_rallyMode) return;

        Hex hex = _projection.ScreenToHex(GetViewport().GetMousePosition());
        bool legal = _sim.Map.Contains(hex) && _sim.Map.IsPassable(hex);
        _rallyView?.SetHover(hex);

        if (IsPointerOverHud())
        {
            _hud.HideTooltip();
            return;
        }

        _hud.SetTooltip(
            "Set rally point",
            legal
                ? "Left-click to send new squads from this town here.\n" +
                  "Right-click / Esc cancels."
                : "Choose a passable hex inside the map.\nRight-click / Esc cancels.",
            legal ? TokenArt.Gold : TokenArt.Danger);
    }

    private void PlaceRallyPointAtMouse()
    {
        if (_sim is null || _projection is null) return;

        Hex hex = _projection.ScreenToHex(GetViewport().GetMousePosition());
        if (!_sim.Map.Contains(hex) || !_sim.Map.IsPassable(hex))
        {
            ShowNotice("Cannot set a rally point on that hex.", NoticeColor, 1.8);
            return;
        }

        Submit(Commands.SetRally(_localFaction, _rallyTownId, hex));
        _rallyMode = false;
        _rallyTownId = 0;
        _rallyView?.SetMode(0, null);
        ShowNotice("Rally point set.", ConfirmColor, 1.4);
        RefreshSelectionPanel();
        RefreshHoverPanel();
    }

    private void OnSelectionAction()
    {
        if (_sim is null || _hud is null || _draft is not null) return;

        if (_selectedBuildingId > 0)
        {
            OnUpgradePressed();
            return;
        }

        if (_selectedIds.Count > 0)
            EnterGuardMode();
    }

    private void OnUpgradePressed()
    {
        if (_sim is null || _selectedBuildingId == 0) return;

        Building? building = _sim.GetBuilding(_selectedBuildingId);
        if (building is null) return;

        UpgradePreview? preview = _sim.PreviewUpgrade(building.Id, _localFaction);
        if (preview is null) return;

        if (!preview.Legal)
        {
            ShowNotice(UpgradeRejectionText(preview.Rejection, preview.Target), NoticeColor);
            RefreshSelectionPanel();
            return;
        }

        Submit(Commands.Upgrade(_localFaction, building.Id));
        ShowNotice($"Upgrade ordered · {preview.Target.Name}.", ConfirmColor, 1.8);
        RefreshTopBar();
        RefreshToolbar();
        RefreshSelectionPanel();
        RefreshHoverPanel();
    }

    private string SquadCardLine(Squad squad, bool includeName)
    {
        string state = SquadStateText(squad);
        string food = $"food {squad.CarriedFood}/{squad.MaxCarriedFood}";
        int hp = squad.HealthPermille / 10;
        int maxHp = squad.MaxHealthPermille / 10;
        string prefix = includeName ? $"{squad.Name} — " : string.Empty;
        return $"{prefix}{squad.Def.Name}  ·  {state}  ·  {food}  ·  {hp}/{maxHp} HP";
    }

    private string SquadStateText(Squad squad)
    {
        int tps = _sim?.Balance.TicksPerSecond ?? 10;
        if (squad.IsRetreating) return "Retreating";
        if (squad.IsGuarding) return "Guarding road";
        if (squad.IsStarving) return "Starving";
        if (squad.IsHungry)
        {
            int remainingTicks = Math.Max(0, squad.HungryTicks - squad.TicksWithoutFood);
            return $"Hungry, starves in {(remainingTicks + tps - 1) / tps}s";
        }
        return squad.IsSupported ? "Supplied from field" : "Supplied";
    }

    private void PruneSelection()
    {
        if (_sim is null) return;

        bool changed = false;
        if (_selectedBuildingId > 0 && _sim.GetBuilding(_selectedBuildingId) is null)
        {
            _selectedBuildingId = 0;
            changed = true;
        }
        if (_selectedShipmentId > 0 && _sim.GetShipment(_selectedShipmentId) is null)
        {
            _selectedShipmentId = 0;
            _shipmentView?.SetSelectedShipment(0);
            changed = true;
        }

        foreach (int id in _selectedIds.ToArray())
        {
            if (_sim.GetSquad(id) is { IsAlive: true }) continue;
            _selectedIds.Remove(id);
            changed = true;
        }

        if (!changed) return;
        _squadView?.SetSelected(_selectedIds);
        RefreshSelectionPanel();
    }

    // ------------------------------------------------------------- modal mode plumbing

    /// <summary>Resets every placement/draft/guard mode without refreshing the HUD.</summary>
    private void CancelAllModes()
    {
        _buildDef = null;
        _buildHover = null;
        _buildPreview = null;
        _lastPreviewTimber = -1;
        _supplyView?.SetGhost(null);
        _buildingView?.SetGhost(null);

        _extractorDef = null;
        _extractorHover = null;
        _extractorPreview = null;
        _lastExtractorTimber = -1;
        _logisticsView?.SetExtractorGhost(null);

        _dropMode = false;
        _dropSourceId = 0;
        _dropSourceIds.Clear();
        _logisticsView?.SetDropSources(_dropSourceIds, 0);
        _dropHover = null;
        _dropPreview = null;
        _dropPreviewTick = -1;
        _logisticsView?.SetDropGhost(null);

        _roadMode = false;
        _roadDragging = false;
        _roadKeepActive = false;
        _roadPath.Clear();
        _roadPreview = null;
        _roadView?.SetPreview(null);

        _draft = null;
        _hud?.HideDraft();
        _shipmentView?.SetDraft(null);

        _guardMode = false;
        _guardHoverEdge = null;
        _roadView?.SetGuardHighlight(null);

        _rallyMode = false;
        _rallyTownId = 0;
        _rallyView?.SetMode(0, null);

        _leftDown = false;
        _boxSelecting = false;
        _selectionBox?.HideRect();
    }

    private void CancelActiveModal()
    {
        int editingId = _draft?.EditingShipmentId ?? 0;

        CancelAllModes();
        RefreshToolbar();

        if (editingId > 0 && _sim?.GetShipment(editingId) is not null)
        {
            SelectShipment(editingId);
            RefreshHoverPanel();
            return;
        }

        RefreshSelectionPanel();
        RefreshHoverPanel();
    }

    // ------------------------------------------------------------- build tools / toolbar

    private string? ActiveToolKey
    {
        get
        {
            if (_dropMode) return "drop_point";
            if (_buildDef is not null) return _buildDef.Key;
            if (_extractorDef is not null) return _extractorDef.Key;
            if (_roadMode) return "road";
            if (_draft is { EditingShipmentId: 0 }) return "route";
            return null;
        }
    }

    private List<ToolbarItemSpec> BuildToolbarSpecs(Balance balance)
    {
        var specs = new List<ToolbarItemSpec>();
        int hotkey = 1;

        foreach (string key in new[] { "warehouse", "depot" })
        {
            if (!balance.Buildings.TryGetValue(key, out BuildingDef? def) || !def.Buildable)
                continue;
            specs.Add(new ToolbarItemSpec(
                key, (hotkey++).ToString(), def.Name,
                $"{def.TimberCost} timber · {FormatBuildTime(def)}", "Supply"));
        }

        string dropName = balance.Buildings.TryGetValue("drop_point", out BuildingDef? dropDef)
            ? dropDef.Name
            : "Drop point";
        specs.Add(new ToolbarItemSpec(
            "drop_point", (hotkey++).ToString(), dropName,
            $"{balance.Logistics.DropOffFood} food + {balance.Logistics.DropOffTimber} timber", "Supply"));

        specs.Add(new ToolbarItemSpec(
            "road", (hotkey++).ToString(), "Road",
            $"{balance.Road.MinTimberCost}\u2013{balance.Road.MaxTimberCost} timber / edge", "Supply"));

        specs.Add(new ToolbarItemSpec(
            "route", (hotkey++).ToString(), "Route",
            $"{balance.Routes.MinWagonsPerRoute}\u2013{balance.Routes.MaxWagonsPerRoute} wagons · pool {balance.Routes.WagonPool}", "Supply"));

        if (balance.Buildings.TryGetValue("siege_workshop", out BuildingDef? workshop) &&
            workshop.Buildable)
        {
            specs.Add(new ToolbarItemSpec(
                "siege_workshop", (hotkey++).ToString(), workshop.Name,
                $"{workshop.TimberCost} timber · {FormatBuildTime(workshop)} · needs Warehouse", "Military"));
        }

        foreach (string key in new[] { "farm", "lumber", "iron" })
        {
            if (!balance.Extractors.TryGetValue(key, out ExtractorDef? extractorDef))
                continue;
            string terrain = extractorDef.Resource switch
            {
                ResourceType.Food => "Grass only",
                ResourceType.Timber => "Forest only",
                _ => "Iron vein only",
            };
            string name = extractorDef.Resource switch
            {
                ResourceType.Food => extractorDef.Name,
                ResourceType.Timber => "Logging post",
                _ => extractorDef.Name,
            };
            specs.Add(new ToolbarItemSpec(
                key, (hotkey++).ToString(), name,
                $"{extractorDef.TimberCost} timber · {FormatTicks(extractorDef.BuildTicks)} · {terrain}", "Economy"));
        }

        return specs;
    }

    private bool CanUseTool(string key, out string reason)
    {
        reason = string.Empty;
        if (_sim is null) return false;

        BuildTool? tool = key switch
        {
            "warehouse" => BuildTool.Warehouse,
            "depot" => BuildTool.Depot,
            "siege_workshop" => BuildTool.SiegeWorkshop,
            "farm" => BuildTool.Farm,
            "lumber" => BuildTool.LumberCamp,
            "iron" => BuildTool.IronMine,
            "drop_point" => BuildTool.DropPoint,
            "road" => BuildTool.Road,
            "route" => BuildTool.Route,
            _ => null,
        };
        if (tool is null) return false;

        ToolAvailability status = BuildToolRules.Check(_sim, _localFaction, tool.Value);
        reason = status.Reason;
        return status.Available;
    }

    private void RefreshToolbar()
    {
        if (_hud is null || _sim is null || _toolbarSpecs is null) return;

        _hud.SetActiveTool(ActiveToolKey);
        for (int i = 0; i < _toolbarSpecs.Count; i++)
        {
            string key = _toolbarSpecs[i].Key;
            bool enabled = CanUseTool(key, out string reason);
            _hud.SetToolbarItem(i, enabled, enabled ? string.Empty : reason, !enabled);
        }
    }

    private void OnToolbarSelected(int index)
    {
        if (_toolbarSpecs is null || index < 0 || index >= _toolbarSpecs.Count) return;
        SelectTool(_toolbarSpecs[index].Key);
    }

    private void SelectTool(string key)
    {
        if (_sim is null || _hud is null) return;

        if (ActiveToolKey == key)
        {
            CancelActiveModal();
            return;
        }

        switch (key)
        {
            case "farm":
            case "lumber":
            case "iron":
            {
                if (!CanUseTool(key, out string reason))
                {
                    ShowNotice(reason, NoticeColor);
                    return;
                }
                EnterExtractorMode(key);
                return;
            }

            case "warehouse":
            case "depot":
            case "siege_workshop":
            {
                if (!_sim.Balance.Buildings.TryGetValue(key, out BuildingDef? def) || !def.Buildable)
                {
                    ShowNotice("That building is not available.", NoticeColor);
                    return;
                }
                if (!CanUseTool(key, out string reason))
                {
                    ShowNotice(reason, NoticeColor);
                    return;
                }
                EnterBuildMode(key);
                return;
            }

            case "drop_point":
            {
                if (!_sim.Balance.Buildings.ContainsKey("drop_point"))
                {
                    ShowNotice("Drop points are not available.", NoticeColor);
                    return;
                }
                if (!CanUseTool(key, out _))
                {
                    int timber = _sim.GetEconomy(_localFaction).Timber;
                    int timberCost = _sim.Balance.Logistics.DropOffTimber;
                    int foodCost = _sim.Balance.Logistics.DropOffFood;
                    ShowNotice(timber < timberCost
                        ? $"Not enough timber for a drop (need {timberCost}, have {timber})."
                        : $"No town or warehouse has {foodCost} food.", NoticeColor);
                    return;
                }
                EnterDropMode();
                return;
            }

            case "road":
            {
                if (!CanUseTool(key, out _))
                {
                    int have = _sim.GetEconomy(_localFaction).Timber;
                    int need = _sim.Balance.Road.MinTimberCost;
                    ShowNotice($"Not enough timber for a road (need {need}, have {have}).", NoticeColor);
                    return;
                }
                EnterRoadMode();
                return;
            }

            case "route":
            {
                if (!CanUseTool(key, out _))
                {
                    ShowNotice(
                        $"No free wagons ({_sim.WagonsInUse(_localFaction)}/{_sim.WagonPoolCapacity(_localFaction)}). Buy one or delete a route.",
                        NoticeColor);
                    return;
                }
                BeginRouteCreation();
                return;
            }
        }
    }

    private void ToggleBuildMode()
    {
        if (IsPlacementMode)
        {
            CancelActiveModal();
            return;
        }
        SelectTool(_lastToolKey ?? "warehouse");
    }

    private void EnterBuildMode(string? key)
    {
        if (_sim is null || _hud is null) return;

        BuildingDef? def;
        if (!string.IsNullOrWhiteSpace(key))
        {
            string normalized = key.Trim().ToLowerInvariant();
            if (!_sim.Balance.Buildings.TryGetValue(normalized, out def) || !def.Buildable)
            {
                ShowNotice("That building is not available.", NoticeColor);
                return;
            }
        }
        else
        {
            def = _sim.Balance.BuildableBuildings.FirstOrDefault();
        }

        if (def is null)
        {
            ShowNotice("No buildings are available.", NoticeColor);
            return;
        }

        CancelAllModes();
        _buildDef = def;
        _lastToolKey = def.Key;
        SetSelection(new HashSet<int>());

        UpdateBuildPreview();
        UpdateBuildInfo();
        RefreshToolbar();
        ShowNotice($"Build mode · {def.Name}", ConfirmColor, 1.2);
    }

    private void ExitPlacementMode()
    {
        CancelAllModes();
        RefreshToolbar();
        RefreshSelectionPanel();
        RefreshHoverPanel();
    }

    // -------------------------------------------------------- extractor tool

    private void EnterExtractorMode(string key)
    {
        if (_sim is null || _hud is null || _logisticsView is null) return;

        string normalized = key.Trim().ToLowerInvariant() switch
        {
            "logging_post" or "lumber_camp" => "lumber",
            "iron_mine" or "mine" => "iron",
            var k => k,
        };
        if (!_sim.Balance.Extractors.TryGetValue(normalized, out ExtractorDef? def))
        {
            ShowNotice("That extractor is not available.", NoticeColor);
            return;
        }

        CancelAllModes();
        _extractorDef = def;
        _lastToolKey = def.Key;
        SetSelection(new HashSet<int>());

        UpdateExtractorPreview();
        UpdateExtractorInfo();
        RefreshToolbar();
        string terrain = ExtractorTerrainLabel(def.Resource);
        ShowNotice($"{def.Name} mode · {terrain} only", ConfirmColor, 1.4);
    }

    private void UpdateExtractorPreview()
    {
        if (_sim is null || _projection is null || _hud is null || _extractorDef is null)
            return;

        if (_hud.IsPointerOverHud(GetViewport().GetMousePosition()))
        {
            ClearExtractorGhost();
            return;
        }

        Hex coord = _projection.ScreenToHex(GetViewport().GetMousePosition());
        if (!_sim.Map.Contains(coord))
        {
            ClearExtractorGhost();
            return;
        }

        int timber = _sim.GetEconomy(_localFaction).Timber;
        if (_extractorHover == coord &&
            _extractorPreview is not null &&
            _extractorPreview.Def.Key == _extractorDef.Key &&
            _lastExtractorTimber == timber)
            return;

        _extractorHover = coord;
        _lastExtractorTimber = timber;
        _extractorPreview = _sim.PreviewExtractor(_extractorDef.Key, coord, _localFaction);
        _logisticsView?.SetExtractorGhost(_extractorPreview);
        UpdateExtractorInfo();
    }

    private void ClearExtractorGhost()
    {
        _extractorHover = null;
        _extractorPreview = null;
        _lastExtractorTimber = -1;
        _logisticsView?.SetExtractorGhost(null);
        UpdateExtractorInfo();
    }

    private void PlaceExtractorAtMouse(bool keepActive)
    {
        if (_sim is null || _extractorDef is null) return;
        if (IsPointerOverHud()) return;

        UpdateExtractorPreview();
        if (_extractorPreview is null) return;

        if (!_extractorPreview.Legal)
        {
            ShowNotice(ExtractorRejectionText(_extractorPreview.Rejection, _extractorDef), NoticeColor);
            return;
        }

        ExtractorDef def = _extractorDef;
        Submit(Commands.PlaceExtractor(_localFaction, def.Key, _extractorPreview.Position));
        ShowNotice(
            $"{def.Name} ordered · {FormatTicks(def.BuildTicks)}",
            ConfirmColor,
            2.2);
        RefreshTopBar();
        RefreshToolbar();

        int timberNow = _sim.GetEconomy(_localFaction).Timber;
        bool canAffordAnother = timberNow >= def.TimberCost * 2;
        if (keepActive && canAffordAnother)
        {
            _lastExtractorTimber = -1;
            _extractorHover = null;
            _extractorPreview = null;
            UpdateExtractorPreview();
            return;
        }

        if (keepActive)
            ShowNotice($"Not enough timber for another {def.Name} (need {def.TimberCost}).", NoticeColor, 2.2);

        ExitPlacementMode();
    }

    private void UpdateExtractorInfo()
    {
        if (_hud is null) return;
        if (_sim is null || _extractorDef is null)
        {
            _hud.HideTooltip();
            return;
        }

        if (IsPointerOverHud())
        {
            _hud.HideTooltip();
            return;
        }

        string terrain = ExtractorTerrainLabel(_extractorDef.Resource);
        string titleOnly = ExtractorDisplayName(_extractorDef);
        string title = $"{titleOnly}  ·  {_extractorDef.TimberCost} timber  ·  {FormatTicks(_extractorDef.BuildTicks)}";

        if (_extractorPreview is null)
        {
            _hud.SetTooltip(title, $"Place on {terrain} to produce {ResourceLabel(_extractorDef.Resource)}.", BuildWarnColor);
            return;
        }

        if (!_extractorPreview.Legal)
        {
            _hud.SetTooltip(title, ExtractorRejectionText(_extractorPreview.Rejection, _extractorDef), TokenArt.Danger);
            return;
        }

        _hud.SetTooltip(
            title,
            $"Produces {ResourceLabel(_extractorDef.Resource)} · {_extractorDef.ProductionPerMinute}/min · buffer {_extractorDef.BufferCapacity}\n" +
            $"Auto-starts empty after construction\n" +
            "Left-click to place  ·  Shift-click for several\n" +
            "Esc / right-click cancels",
            BuildWarnColor);
    }

    private string ExtractorRejectionText(BuildRejection rejection, ExtractorDef def)
    {
        int timber = _sim?.GetEconomy(_localFaction).Timber ?? 0;
        string terrain = ExtractorTerrainLabel(def.Resource);
        return rejection switch
        {
            BuildRejection.None => "Ready to place.",
            BuildRejection.UnknownType => "Unknown extractor.",
            BuildRejection.OutOfBounds => "Outside the map.",
            BuildRejection.Impassable => "Cannot build on water.",
            BuildRejection.TerrainMismatch => def.Resource == ResourceType.Iron
                ? "Needs a neutral iron vein."
                : $"Needs a {terrain} hex.",
            BuildRejection.OccupiedByBuilding => "A building already occupies that hex.",
            BuildRejection.OccupiedBySite => "A site or extractor already occupies that hex.",
            BuildRejection.OccupiedBySquad => "A squad is standing there.",
            BuildRejection.PendingDrop => "A drop is already heading to that hex.",
            BuildRejection.TooCloseToExtractor =>
                "Too close to another farm or logging post (keep one hex between them).",
            BuildRejection.NotEnoughTimber =>
                $"Not enough timber (need {def.TimberCost}, have {timber}).",
            _ => "Cannot build there.",
        };
    }

    private void EnterDropMode()
    {
        if (_sim is null || _hud is null || _logisticsView is null) return;
        if (!_sim.Balance.Buildings.ContainsKey("drop_point"))
        {
            ShowNotice("Drop points are not available.", NoticeColor);
            return;
        }

        CancelAllModes();
        _dropMode = true;
        _dropSourceId = 0;
        RefreshDropSources();
        _lastToolKey = "drop_point";
        SetSelection(new HashSet<int>());

        UpdateDropPreview();
        UpdateDropInfo();
        RefreshToolbar();
        ShowNotice("Drop mode · choose a source", ConfirmColor, 1.4);
    }

    /// <summary>Completed town/warehouse/depot with enough food, highlighted as drop sources.</summary>
    private void RefreshDropSources()
    {
        if (_sim is null) return;

        int food = _sim.Balance.Logistics.DropOffFood;
        _dropSourceIds.Clear();
        foreach (Building building in _sim.Buildings)
        {
            if (building.Owner != _localFaction ||
                !building.IsComplete ||
                building.Def.Key is not ("town" or "settlement" or "warehouse" or "depot") ||
                building.FoodStock < food)
                continue;
            _dropSourceIds.Add(building.Id);
        }

        _logisticsView?.SetDropSources(_dropSourceIds, _dropSourceId);
    }

    /// <summary>Picks a highlighted drop source under the cursor; returns 0 for none.</summary>
    private int PickDropSourceAtMouse()
    {
        if (_sim is null || _projection is null) return 0;

        Vector2 mouse = GetViewport().GetMousePosition();
        int picked = 0;
        float best = 1f;
        foreach (int id in _dropSourceIds)
        {
            Building? building = _sim.GetBuilding(id);
            if (building is null) continue;
            float score = BuildingView.PickScore(_projection, building, mouse);
            if (score <= 1f && score < best)
            {
                best = score;
                picked = id;
            }
        }
        return picked;
    }

    private void TryPickDropSource()
    {
        if (_sim is null) return;

        int picked = PickDropSourceAtMouse();
        if (picked == 0)
        {
            ShowNotice(
                "Click one of your towns, warehouses or depots with 40 food (gold rings).",
                NoticeColor,
                2.4);
            return;
        }

        Building? building = _sim.GetBuilding(picked);
        if (building is null) return;

        _dropSourceId = picked;
        RefreshDropSources();
        _dropHover = null;
        _dropPreview = null;
        _dropPreviewTick = -1;
        _logisticsView?.SetDropGhost(null);
        ShowNotice(
            $"Dispatching from {building.Def.Name} · choose a target",
            ConfirmColor,
            1.6);
        UpdateDropPreview();
        UpdateDropInfo();
    }

    private void UpdateDropPreview()
    {
        if (_sim is null || _projection is null || _hud is null || !_dropMode) return;

        if (_dropSourceId == 0)
        {
            ClearDropGhost();
            return;
        }

        if (_hud.IsPointerOverHud(GetViewport().GetMousePosition()))
        {
            ClearDropGhost();
            return;
        }

        Hex coord = _projection.ScreenToHex(GetViewport().GetMousePosition());
        if (!_sim.Map.Contains(coord))
        {
            ClearDropGhost();
            return;
        }

        if (_dropHover == coord &&
            _dropPreview is not null &&
            _dropPreviewTick == _sim.TickCount)
        {
            return;
        }

        _dropHover = coord;
        _dropPreviewTick = _sim.TickCount;
        _dropPreview = _sim.PreviewDropRequest(coord, _localFaction, _dropSourceId);
        _logisticsView?.SetDropGhost(_dropPreview);
        UpdateDropInfo();
    }

    private void ClearDropGhost()
    {
        _dropHover = null;
        _dropPreview = null;
        _dropPreviewTick = -1;
        _logisticsView?.SetDropGhost(null);
        UpdateDropInfo();
    }

    private void PlaceDropRequestAtMouse(bool keepActive)
    {
        if (_sim is null || !_dropMode || _dropSourceId == 0) return;
        if (IsPointerOverHud()) return;

        // Clicking another highlighted source switches origin instead of dropping
        // on its hex (building hexes are not valid drop targets).
        int otherSource = PickDropSourceAtMouse();
        if (otherSource > 0 && otherSource != _dropSourceId)
        {
            _dropSourceId = otherSource;
            RefreshDropSources();
            _dropHover = null;
            _dropPreview = null;
            _dropPreviewTick = -1;
            _logisticsView?.SetDropGhost(null);
            Building? building = _sim.GetBuilding(otherSource);
            ShowNotice(
                building is null
                    ? "Source changed."
                    : $"Dispatching from {building.Def.Name}.",
                ConfirmColor,
                1.4);
            UpdateDropPreview();
            UpdateDropInfo();
            return;
        }

        UpdateDropPreview();
        if (_dropPreview is null) return;

        if (!_dropPreview.Legal)
        {
            ShowNotice(DropRejectionText(_dropPreview.Rejection), NoticeColor);
            return;
        }

        int etaTicks = _dropPreview.EtaTicks;
        Submit(Commands.DropRequest(_localFaction, _dropSourceId, _dropPreview.Target));
        ShowNotice(
            $"Drop wagon ordered · ETA {FormatTicks(etaTicks)}",
            ConfirmColor,
            2.5);
        RefreshTopBar();
        RefreshToolbar();
        RefreshDropSources();

        if (keepActive && CanUseTool("drop_point", out _))
        {
            _dropHover = null;
            _dropPreview = null;
            _dropPreviewTick = -1;
            _logisticsView?.SetDropGhost(null);
            UpdateDropPreview();
            UpdateDropInfo();
            return;
        }

        if (keepActive)
            ShowNotice("Not enough supplies for another drop.", NoticeColor, 2.2);

        ExitPlacementMode();
    }

    private void UpdateDropInfo()
    {
        if (_hud is null || _sim is null || !_dropMode) return;
        if (IsPointerOverHud())
        {
            _hud.HideTooltip();
            return;
        }

        int food = _sim.Balance.Logistics.DropOffFood;
        int timber = _sim.Balance.Logistics.DropOffTimber;
        int retainedFood = DeliveryRules.ApplyWaste(
            food, _sim.Balance.Buildings["drop_point"].WastePermille);
        int retainedTimber = DeliveryRules.ApplyWaste(
            timber, _sim.Balance.Buildings["drop_point"].WastePermille);

        string title = $"Drop point  ·  {food} food + {timber} timber";
        string basics = $"Arrives with {retainedFood} food · {retainedTimber} timber (35% lost)";

        if (_dropSourceId == 0)
        {
            _hud.SetTooltip(
                "Drop point · choose a source",
                "Click one of your towns, warehouses or depots with 40 food (gold rings).\n" +
                $"{basics}\nEsc / right-click cancels",
                TokenArt.Gold);
            return;
        }

        if (_dropPreview is null)
        {
            _hud.SetTooltip(
                title,
                $"{basics}\nFrom {SourceName(_dropSourceId)} · move over the map to choose a target.\n" +
                "Click another gold ring to change source.",
                BuildWarnColor);
            return;
        }

        if (!_dropPreview.Legal)
        {
            string reason = _dropPreview.Rejection == DropRejection.NoFoodSource && _dropSourceId > 0
                ? $"{SourceName(_dropSourceId)} has less than {food} food."
                : DropRejectionText(_dropPreview.Rejection);
            _hud.SetTooltip(title, $"{basics}\n{reason}", TokenArt.Danger);
            return;
        }

        string source = _dropPreview.Source?.Def.Name ?? "supply";
        int stock = _dropPreview.Source?.FoodStock ?? 0;
        _hud.SetTooltip(
            title,
            $"{basics}\nFrom {source} ({stock} food) · ETA {FormatTicks(_dropPreview.EtaTicks)}\n" +
            "Left-click to dispatch  ·  Shift-click for several\n" +
            "Click another gold ring to change source  ·  Esc / right-click cancels",
            TokenArt.Gold);
    }

    private string SourceName(int buildingId) =>
        _sim?.GetBuilding(buildingId)?.Def.Name ?? "supply";

    private string DropRejectionText(DropRejection rejection) => rejection switch
    {
        DropRejection.None => "Ready to dispatch.",
        DropRejection.OutOfBounds => "Outside the map.",
        DropRejection.Impassable => "Cannot drop on water.",
        DropRejection.OccupiedByBuilding => "A building is on that hex.",
        DropRejection.OccupiedBySite => "A farm or lumber site is on that hex.",
        DropRejection.OccupiedByEnemySquad => "An enemy squad is on that hex.",
        DropRejection.PendingDrop => "A drop is already heading there.",
        DropRejection.NoFoodSource => "No town, warehouse or depot has 40 food.",
        DropRejection.SourceNotUsable =>
            "That building cannot dispatch a drop (use a town, warehouse or depot).",
        DropRejection.NotEnoughTimber =>
            $"Not enough timber (need {_sim?.Balance.Logistics.DropOffTimber ?? 30}).",
        DropRejection.NoPath => "No convoy route to that hex.",
        _ => "Cannot drop there.",
    };

    private void TryUpgradeHoveredBuilding()
    {
        if (_sim is null || _hud is null || IsAnyModal) return;
        if (IsPointerOverHud()) return;
        if (_hovered is not { } coord) return;

        Building? building = _sim.BuildingAt(coord);
        if (building is null || building.Owner != _localFaction) return;

        UpgradePreview? preview = _sim.PreviewUpgrade(building.Id, _localFaction);
        if (preview is null)
        {
            if (building.IsUpgrading)
                ShowNotice("An upgrade is already in progress.", BuildWarnColor);
            else if (building.Def.Key == "drop_point")
                ShowNotice("A nearby squad will build a camp automatically.", BuildWarnColor);
            else
                ShowNotice("This building cannot be upgraded.", NoticeColor);
            return;
        }

        if (!preview.Legal)
        {
            ShowNotice(UpgradeRejectionText(preview.Rejection, preview.Target), NoticeColor);
            return;
        }

        Submit(Commands.Upgrade(_localFaction, building.Id));
        ShowNotice($"Upgrade ordered · {preview.Target.Name}.", ConfirmColor, 1.8);
        RefreshTopBar();
        RefreshToolbar();
        RefreshSelectionPanel();
        RefreshHoverPanel();
    }

    private string UpgradeRejectionText(UpgradeRejection rejection, BuildingDef target)
    {
        int timber = _sim?.GetEconomy(_localFaction).Timber ?? 0;
        return rejection switch
        {
            UpgradeRejection.None => "Ready to upgrade.",
            UpgradeRejection.NotFound => "Building not found.",
            UpgradeRejection.WrongOwner => "That building is not yours.",
            UpgradeRejection.NotComplete => "The building is still under construction.",
            UpgradeRejection.NoUpgrade => "This building cannot be upgraded.",
            UpgradeRejection.AlreadyUpgrading => "An upgrade is already in progress.",
            UpgradeRejection.NotEnoughTimber =>
                $"Not enough timber (need {target.TimberCost}, have {timber}).",
            _ => "Cannot upgrade.",
        };
    }

    private string FormatTicks(int ticks)
    {
        int tps = _sim?.Balance.TicksPerSecond ?? 10;
        if (ticks <= 0) return "now";
        double seconds = ticks / (double)tps;
        return $"{seconds:0.0}s";
    }

    private void UpdateBuildPreview()
    {
        if (_sim is null || _projection is null || _hud is null || _buildDef is null)
            return;

        if (_hud.IsPointerOverHud(GetViewport().GetMousePosition()))
        {
            ClearBuildGhost();
            return;
        }

        Hex coord = _projection.ScreenToHex(GetViewport().GetMousePosition());
        if (!_sim.Map.Contains(coord))
        {
            ClearBuildGhost();
            return;
        }

        int timber = _sim.GetEconomy(_localFaction).Timber;
        if (_buildHover == coord &&
            _buildPreview is not null &&
            _buildPreview.Def.Key == _buildDef.Key &&
            _lastPreviewTimber == timber)
        {
            return;
        }

        _buildHover = coord;
        _lastPreviewTimber = timber;
        _buildPreview = _sim.PreviewBuilding(_buildDef.Key, coord, _localFaction);
        _supplyView?.SetGhost(_buildPreview);
        _buildingView?.SetGhost(_buildPreview);
        UpdateBuildInfo();
    }

    private void ClearBuildGhost()
    {
        _buildHover = null;
        _buildPreview = null;
        _lastPreviewTimber = -1;
        _supplyView?.SetGhost(null);
        _buildingView?.SetGhost(null);
        UpdateBuildInfo();
    }

    private void PlaceBuildingAtMouse(bool keepActive)
    {
        if (_sim is null || _buildDef is null) return;
        if (IsPointerOverHud()) return;

        UpdateBuildPreview();
        if (_buildPreview is null) return;

        if (!_buildPreview.Legal)
        {
            ShowNotice(BuildRejectionText(_buildPreview.Rejection, _buildDef), NoticeColor);
            return;
        }

        BuildingDef placed = _buildDef;
        Submit(Commands.PlaceBuilding(_localFaction, placed.Key, _buildPreview.Position));
        string time = FormatBuildTime(placed);
        ShowNotice(
            placed.BuildTicks > 0
                ? $"{placed.Name} ordered · {time}"
                : $"{placed.Name} build ordered.",
            ConfirmColor,
            2.5);
        RefreshTopBar();
        RefreshToolbar();

        int timberNow = _sim.GetEconomy(_localFaction).Timber;
        bool canAffordAnother = timberNow >= placed.TimberCost * 2;
        if (keepActive && canAffordAnother)
        {
            _lastPreviewTimber = -1;
            _buildHover = null;
            _buildPreview = null;
            UpdateBuildPreview();
            return;
        }

        if (keepActive)
            ShowNotice($"Not enough timber for another {placed.Name} (need {placed.TimberCost}).", NoticeColor, 2.2);

        ExitPlacementMode();
    }

    private void UpdateBuildInfo()
    {
        if (_hud is null) return;
        if (_sim is null || _buildDef is null)
        {
            _hud.HideTooltip();
            return;
        }

        if (IsPointerOverHud())
        {
            _hud.HideTooltip();
            return;
        }

        string cost = $"{_buildDef.TimberCost} timber  ·  {FormatBuildTime(_buildDef)}";
        string title = $"{_buildDef.Name}  ·  {cost}";

        if (_buildPreview is null)
        {
            _hud.SetTooltip(title, "Move over the map to choose a hex.", BuildWarnColor);
            return;
        }

        if (!_buildPreview.Legal)
        {
            _hud.SetTooltip(title, BuildRejectionText(_buildPreview.Rejection, _buildDef), TokenArt.Danger);
            return;
        }

        _hud.SetTooltip(
            title,
            "Needs an incoming shipment from a town or warehouse to link\n" +
            "Ghost field shown at full stock · building starts empty\n" +
            "Left-click to place  ·  Shift-click to place several\n" +
            "Esc / right-click cancels",
            BuildWarnColor);
    }

    private string BuildRejectionText(BuildRejection rejection, BuildingDef def)
    {
        int timber = _sim?.GetEconomy(_localFaction).Timber ?? 0;
        return rejection switch
        {
            BuildRejection.None => "Ready to place.",
            BuildRejection.UnknownType => "Unknown building type.",
            BuildRejection.NotBuildable => "This building cannot be placed.",
            BuildRejection.OutOfBounds => "Outside the map.",
            BuildRejection.Impassable => "Cannot build on water.",
            BuildRejection.OccupiedByBuilding => "A building already occupies that hex.",
            BuildRejection.OccupiedBySite => "A farm or lumber site occupies that hex.",
            BuildRejection.OccupiedBySquad => "A squad is standing there.",
            BuildRejection.PendingDrop => "A drop is already heading to that hex.",
            BuildRejection.NotEnoughTimber =>
                $"Not enough timber (need {def.TimberCost}, have {timber}).",
            BuildRejection.TerrainMismatch => "Wrong terrain for that.",
            BuildRejection.RequiresWarehouse => "Requires a completed Warehouse.",
            BuildRejection.TooCloseToExtractor =>
                "Keep a hex between farms and logging posts.",
            _ => "Cannot build there.",
        };
    }

    private string FormatBuildTime(BuildingDef def)
    {
        if (def.BuildTicks <= 0) return "instant";
        int tps = _sim?.Balance.TicksPerSecond ?? 10;
        return $"{def.BuildTicks / tps} s";
    }

    // ------------------------------------------------------------- road tool

    private void EnterRoadMode()
    {
        if (_sim is null || _hud is null) return;

        CancelAllModes();
        SetSelection(new HashSet<int>());
        _lastToolKey = "road";
        _roadMode = true;
        _roadDragging = false;
        _roadKeepActive = false;
        _roadPath.Clear();
        _roadPreview = null;
        _roadView?.SetPreview(null);
        RefreshToolbar();
        UpdateRoadPreview();
    }

    private void BeginRoadDrag(bool keepActive)
    {
        if (_sim is null || _projection is null) return;
        Hex hex = _projection.ScreenToHex(GetViewport().GetMousePosition());
        if (!_sim.Map.Contains(hex)) return;

        _roadDragging = true;
        _roadKeepActive = keepActive;
        _roadPath.Clear();
        _roadPath.Add(hex);
        _roadPreview = null;
        _roadView?.SetPreview(null);
        UpdateRoadPreview();
    }

    private void UpdateRoadDrag()
    {
        if (!_roadDragging || _sim is null || _projection is null) return;

        Hex target = _projection.ScreenToHex(GetViewport().GetMousePosition());
        if (!_sim.Map.Contains(target)) return;

        Hex last = _roadPath[^1];
        if (target == last) return;

        if (_roadPath.Count >= 2 && target == _roadPath[^2])
        {
            _roadPath.RemoveAt(_roadPath.Count - 1);
        }
        else
        {
            List<Hex> line = Hex.Line(last, target);
            for (int i = 1; i < line.Count; i++)
            {
                Hex step = line[i];
                if (!_sim.Map.Contains(step)) break;
                if (step == _roadPath[^1]) continue;
                if (_roadPath.Count >= 2 && step == _roadPath[^2])
                {
                    _roadPath.RemoveAt(_roadPath.Count - 1);
                    continue;
                }
                _roadPath.Add(step);
            }
        }

        UpdateRoadPreview();
    }

    private void UpdateRoadPreview()
    {
        if (_hud is null || _sim is null || !_roadMode) return;
        if (_roadDragging && _roadPath.Count >= 2)
        {
            _roadPreview = _sim.PreviewRoad(_localFaction, _roadPath);
            _roadView?.SetPreview(_roadPreview);
        }

        if (IsPointerOverHud())
        {
            _hud.HideTooltip();
            return;
        }

        SetRoadTooltip();
    }

    private void SetRoadTooltip()
    {
        if (_hud is null || _sim is null) return;

        const string title = "Road tool";
        if (_roadDragging && _roadPath.Count >= 2 && _roadPreview is { } preview)
        {
            string stats = $"{preview.WorkSegments} segment{(preview.WorkSegments == 1 ? "" : "s")}";
            if (preview.RepairSegments > 0)
                stats += $" ({preview.RepairSegments} repair)";
            stats += $"  ·  {preview.TotalCost} timber  ·  {FormatTicks(preview.TotalTicks)}";

            if (preview.Legal)
                _hud.SetTooltip(title, $"{stats}\nRelease to build  ·  Esc / right-click cancels", TokenArt.Gold);
            else
                _hud.SetTooltip(title, $"{stats}\n{RoadRejectionText(preview.Rejection, preview)}", TokenArt.Danger);
            return;
        }

        _hud.SetTooltip(
            title,
            "Drag from a hex to lay a road along hex edges.\n" +
            "Cost by hex entered: grass 5 · forest 8 · hills 8 · swamp 12 · mountain 15 · bridge 30.\n" +
            "2 s per segment, built in order from the start. Destroyed roads repair at 40% (3 s each).\n" +
            "Esc / right-click cancels.",
            TokenArt.Gold);
    }

    private void EndRoadDrag()
    {
        if (!_roadDragging) return;
        _roadDragging = false;

        RoadPreview? preview = _roadPreview;
        if (preview is null || _roadPath.Count < 2)
        {
            _roadPath.Clear();
            _roadPreview = null;
            _roadView?.SetPreview(null);
            UpdateRoadPreview();
            return;
        }

        if (!preview.Legal)
        {
            ShowNotice(RoadRejectionText(preview.Rejection, preview), NoticeColor, 2.6);
            _roadPath.Clear();
            _roadPreview = null;
            _roadView?.SetPreview(null);
            UpdateRoadPreview();
            return;
        }

        int segments = preview.WorkSegments;
        int skipped = preview.Steps.Count(s => s.Kind == RoadWorkKind.Skip);
        string summary = preview.RepairSegments > 0 && preview.RepairSegments == segments
            ? $"Repair ordered · {segments} segment{(segments == 1 ? "" : "s")} · {preview.TotalCost} timber · {FormatTicks(preview.TotalTicks)}"
            : $"Road ordered · {segments} segment{(segments == 1 ? "" : "s")} · {preview.TotalCost} timber · {FormatTicks(preview.TotalTicks)}";
        if (skipped > 0)
            summary += $" · {skipped} existing skipped";

        Submit(Commands.BuildRoad(_localFaction, _roadPath.ToList()));
        ShowNotice(summary + " · ordered", ConfirmColor, 2.8);
        RefreshTopBar();
        RefreshToolbar();

        bool keepActive = _roadKeepActive && _sim is not null &&
                          _sim.GetEconomy(_localFaction).Timber >= _sim.Balance.Road.MinTimberCost;
        if (keepActive)
        {
            _roadPath.Clear();
            _roadPreview = null;
            _roadView?.SetPreview(null);
            UpdateRoadPreview();
            return;
        }

        if (_roadKeepActive)
            ShowNotice("Not enough timber for another road.", NoticeColor, 2.0);
        CancelActiveModal();
    }

    private string RoadRejectionText(RoadRejection rejection, RoadPreview preview)
    {
        int timber = _sim?.GetEconomy(_localFaction).Timber ?? 0;
        return rejection switch
        {
            RoadRejection.None => "Ready to build.",
            RoadRejection.TooShort => "Drag across at least one hex edge.",
            RoadRejection.InvalidStep => "A road must follow adjacent hexes.",
            RoadRejection.OutOfBounds => "Outside the map.",
            RoadRejection.NothingToBuild => "Every segment already exists here.",
            RoadRejection.NotEnoughTimber =>
                $"Not enough timber (need {preview.TotalCost}, have {timber}).",
            _ => "Cannot build a road there.",
        };
    }

    // ------------------------------------------------------------- route tool / draft

    private Hex? EndpointPosition(RouteEndpoint endpoint)
    {
        if (_sim is null) return null;
        if (endpoint.IsExtractor) return _sim.GetExtractor(endpoint.ExtractorId)?.Position;
        return _sim.GetBuilding(endpoint.BuildingId)?.Position;
    }

    private List<Hex> ValidSourceHexes()
    {
        var result = new List<Hex>();
        if (_sim is null) return result;

        foreach (Extractor extractor in _sim.Extractors)
        {
            if (_sim.IsValidShipmentSource(_localFaction, RouteEndpoint.FromExtractor(extractor.Id)))
                result.Add(extractor.Position);
        }
        foreach (Building building in _sim.Buildings)
        {
            if (_sim.IsValidShipmentSource(_localFaction, RouteEndpoint.FromBuilding(building.Id)))
                result.Add(building.Position);
        }
        return result;
    }

    private List<Building> ValidDestinationBuildings(RouteEndpoint source)
    {
        var result = new List<Building>();
        if (_sim is null) return result;

        foreach (Building building in _sim.Buildings)
        {
            if (_sim.IsValidShipmentDestination(_localFaction, source, building))
                result.Add(building);
        }
        return result;
    }

    private void BeginRouteCreation()
    {
        if (_sim is null || _hud is null) return;
        if (_sim.FreeWagons(_localFaction) < 1)
        {
            ShowNotice(
                $"No free wagons ({_sim.WagonsInUse(_localFaction)}/{_sim.WagonPoolCapacity(_localFaction)}).",
                NoticeColor);
            return;
        }

        CancelAllModes();
        SetSelection(new HashSet<int>());
        _lastToolKey = "route";
        _draft = new RouteDraft
        {
            EditingShipmentId = 0,
            Owner = _localFaction,
            Phase = DraftPhase.PickSource,
            Wagons = Math.Max(1, _sim.Balance.Routes.MinWagonsPerRoute),
        };
        RefreshToolbar();
        RefreshDraftPreview();
    }

    private void BeginEditShipment(Shipment shipment)
    {
        if (_sim is null || _hud is null) return;

        CancelAllModes();
        var draft = new RouteDraft
        {
            EditingShipmentId = shipment.Id,
            Owner = shipment.Owner,
            Source = shipment.Source,
            DestinationBuildingId = shipment.DestinationBuildingId,
            Phase = DraftPhase.Drafting,
            Wagons = shipment.WagonCount,
            Priority = shipment.Priority,
            CutPolicy = shipment.CutPolicy,
        };
        draft.Waypoints.AddRange(shipment.Waypoints);
        _draft = draft;
        RefreshToolbar();
        RefreshDraftPreview();
    }

    private void RefreshDraftPreview()
    {
        if (_draft is null || _sim is null) return;

        if (_draft.Phase == DraftPhase.Drafting)
            _draft.Preview = _sim.PreviewShipment(
                _draft.Owner, _draft.Source, _draft.DestinationBuildingId,
                _draft.Waypoints, _draft.Wagons, _draft.EditingShipmentId);
        else
            _draft.Preview = null;

        UpdateDraftOverlay();
        UpdateDraftPanel();
        UpdateDraftTooltip();
    }

    private void UpdateDraftOverlay()
    {
        if (_shipmentView is null) return;
        if (_draft is null)
        {
            _shipmentView.SetDraft(null);
            return;
        }

        List<Hex> highlights;
        Hex? sourceHex = null;
        if (_draft.Phase == DraftPhase.PickSource)
        {
            highlights = ValidSourceHexes();
        }
        else if (_draft.Phase == DraftPhase.PickDestination)
        {
            highlights = ValidDestinationBuildings(_draft.Source).Select(b => b.Position).ToList();
            sourceHex = EndpointPosition(_draft.Source);
        }
        else
        {
            highlights = new List<Hex>();
            sourceHex = _draft.Preview?.SourcePosition ?? EndpointPosition(_draft.Source);
        }

        _shipmentView.SetDraft(new RouteDraftOverlay(
            highlights,
            sourceHex,
            _draft.Phase == DraftPhase.Drafting ? _draft.Preview?.Path : null,
            _draft.Preview?.Legal ?? false,
            _draft.Waypoints.ToArray(),
            _draft.ActiveWaypointHex));
    }

    private void UpdateDraftPanel()
    {
        if (_hud is null || _sim is null || _draft is null) return;
        if (_draft.Phase != DraftPhase.Drafting || _draft.Preview is null)
        {
            _hud.HideDraft();
            return;
        }

        ShipmentPreview preview = _draft.Preview;
        bool editing = _draft.EditingShipmentId > 0;
        int minWagons = Math.Max(1, _sim.Balance.Routes.MinWagonsPerRoute);
        int maxWagons = _sim.Balance.Routes.MaxWagonsPerRoute;
        int ownedByThis = editing && _sim.GetShipment(_draft.EditingShipmentId) is { } current
            ? current.WagonCount
            : 0;
        int allowedMax = Math.Min(maxWagons, ownedByThis + _sim.FreeWagons(_draft.Owner));

        string stats = preview.Path.Count > 0
            ? $"Path {preview.Path.Count} hexes  ·  one-way {FormatTicks(preview.TravelTicks)}  ·  carries {ResourceLabel(preview.CargoType)}"
            : "No path";
        string? error = preview.Legal ? null : ShipmentRejectionText(preview.Rejection);

        _hud.SetDraft(new RouteDraftModel(
            editing ? "EDIT SHIPMENT" : "NEW SHIPMENT",
            $"{preview.SourceLabel} \u2192 {preview.DestinationLabel}",
            stats,
            _draft.Wagons,
            _draft.Wagons > minWagons,
            _draft.Wagons < allowedMax,
            $"Priority: {_draft.Priority}",
            _draft.CutPolicy == CutPolicy.Detour ? "If road cut: Detour" : "If road cut: Wait",
            "Drag on the map to add or move waypoints \u00b7 right-click removes the last one.",
            error,
            editing ? "Apply changes" : "Create shipment",
            preview.Legal));
    }

    private void UpdateDraftTooltip()
    {
        if (_hud is null || _sim is null || _draft is null) return;
        if (IsPointerOverHud())
        {
            _hud.HideTooltip();
            return;
        }

        if (_draft.Phase == DraftPhase.PickSource)
        {
            _hud.SetTooltip(
                "New shipment \u00b7 choose a source",
                "Click one of your farms, lumber camps, towns or warehouses (marked with gold rings).\n" +
                "Farms and lumber camps ship to a town or warehouse.\n" +
                "Towns and warehouses ship food to any supply building.\n" +
                "Esc / right-click cancels.",
                TokenArt.Gold);
            return;
        }

        if (_draft.Phase == DraftPhase.PickDestination)
        {
            string options = _draft.Source.IsExtractor
                ? "Click a completed town or warehouse."
                : "Click a completed town, warehouse, depot or camp (not the source).";
            _hud.SetTooltip(
                "New shipment \u00b7 choose a destination",
                $"{options}\nEsc / right-click cancels.",
                TokenArt.Gold);
            return;
        }

        ShipmentPreview? preview = _draft.Preview;
        if (preview is null)
        {
            _hud.HideTooltip();
            return;
        }

        string title = $"{preview.SourceLabel} \u2192 {preview.DestinationLabel}";
        string body = preview.Path.Count > 0 || preview.Legal
            ? $"Suggested path {preview.Path.Count} hexes  ·  one-way ETA {FormatTicks(preview.TravelTicks)}\n" +
              "Drag on the map to add or move waypoints  ·  right-click removes the last one\n" +
              "Enter confirms  ·  Esc cancels"
            : ShipmentRejectionText(preview.Rejection);

        _hud.SetTooltip(title, body, preview.Legal ? TokenArt.Gold : TokenArt.Danger);
    }

    private void TryPickDraftSource()
    {
        if (_sim is null || _projection is null || _draft is null) return;

        Vector2 mouse = GetViewport().GetMousePosition();
        RouteEndpoint picked = default;
        bool found = false;
        float bestScore = 1f;

        foreach (Extractor extractor in _sim.Extractors)
        {
            if (!_sim.IsValidShipmentSource(_localFaction, RouteEndpoint.FromExtractor(extractor.Id)))
                continue;
            Vector2 bottom = _projection.HexToScreen(extractor.Position, 0.10f);
            Vector2 top = _projection.HexToScreen(extractor.Position, 0.55f);
            float radius = Mathf.Max(24f, _projection.ScreenHexRadius * 0.55f);
            float score = BuildingView.SegmentDistance(mouse, bottom, top) / radius;
            if (score <= 1f && score < bestScore)
            {
                bestScore = score;
                picked = RouteEndpoint.FromExtractor(extractor.Id);
                found = true;
            }
        }

        foreach (Building building in _sim.Buildings)
        {
            if (!_sim.IsValidShipmentSource(_localFaction, RouteEndpoint.FromBuilding(building.Id)))
                continue;
            float score = BuildingView.PickScore(_projection, building, mouse);
            if (score <= 1f && score < bestScore)
            {
                bestScore = score;
                picked = RouteEndpoint.FromBuilding(building.Id);
                found = true;
            }
        }

        if (!found)
        {
            ShowNotice("Click one of your farms, lumber camps, towns or warehouses.", NoticeColor, 2.0);
            return;
        }

        _draft.Source = picked;
        _draft.Phase = DraftPhase.PickDestination;
        RefreshDraftPreview();
    }

    private void TryPickDraftDestination()
    {
        if (_sim is null || _projection is null || _draft is null) return;

        Vector2 mouse = GetViewport().GetMousePosition();
        Building? picked = null;
        float bestScore = 1f;

        // Route destinations include buildings under construction; their wagons
        // wait at the source until the destination becomes operational.
        foreach (Building building in ValidDestinationBuildings(_draft.Source))
        {
            float score = BuildingView.PickScore(_projection, building, mouse);
            if (score <= 1f && score < bestScore)
            {
                bestScore = score;
                picked = building;
            }
        }

        if (picked is null)
        {
            ShowNotice(
                _draft.Source.IsExtractor
                    ? "Click one of your completed towns or warehouses."
                    : "Click one of your completed towns, warehouses, depots or camps.",
                NoticeColor,
                2.0);
            return;
        }

        ShipmentPreview? probe = _sim.PreviewShipment(
            _localFaction, _draft.Source, picked.Id, Array.Empty<Hex>(), _draft.Wagons, _draft.EditingShipmentId);
        if (probe is null || probe.Rejection == ShipmentRejection.NoPath)
        {
            ShowNotice("No path to that destination.", NoticeColor, 2.0);
            return;
        }

        _draft.DestinationBuildingId = picked.Id;
        _draft.Phase = DraftPhase.Drafting;
        RefreshDraftPreview();
    }

    private void BeginDraftWaypointDrag()
    {
        if (_draft is null || _projection is null || _sim is null) return;

        Vector2 mouse = GetViewport().GetMousePosition();
        int grab = -1;
        float best = 22f;
        for (int i = 0; i < _draft.Waypoints.Count; i++)
        {
            float distance = _projection.HexToScreen(_draft.Waypoints[i], 0.12f).DistanceTo(mouse);
            if (distance < best)
            {
                best = distance;
                grab = i;
            }
        }

        Hex hex = _projection.ScreenToHex(mouse);
        if (grab < 0)
        {
            if (!_sim.Map.Contains(hex)) return;
            _draft.Waypoints.Add(hex);
            grab = _draft.Waypoints.Count - 1;
        }

        _draft.DraggingWaypoint = true;
        _draft.DragIndex = grab;
        _draft.LastDragHex = _draft.Waypoints[grab];
        _draft.ActiveWaypointHex = _draft.Waypoints[grab];
        RefreshDraftPreview();
    }

    private void UpdateWaypointDrag()
    {
        if (_draft is not { DraggingWaypoint: true } || _projection is null || _sim is null) return;

        Hex hex = _projection.ScreenToHex(GetViewport().GetMousePosition());
        if (!_sim.Map.Contains(hex) || hex == _draft.LastDragHex) return;

        _draft.Waypoints[_draft.DragIndex] = hex;
        _draft.LastDragHex = hex;
        _draft.ActiveWaypointHex = hex;
        RefreshDraftPreview();
        UpdateDraftTooltip();
    }

    private void EndWaypointDrag()
    {
        if (_draft is null) return;
        _draft.DraggingWaypoint = false;
        _draft.DragIndex = -1;
        _draft.ActiveWaypointHex = null;
        RefreshDraftPreview();
    }

    private void OnDraftAction(string action)
    {
        if (_draft is null || _sim is null) return;

        switch (action)
        {
            case "cancel":
                CancelActiveModal();
                return;

            case "confirm":
                ConfirmDraft();
                return;

            case "wagons-":
                if (_draft.Wagons > 1) _draft.Wagons--;
                break;

            case "wagons+":
            {
                int ownedByThis = _draft.EditingShipmentId > 0 &&
                                  _sim.GetShipment(_draft.EditingShipmentId) is { } current
                    ? current.WagonCount
                    : 0;
                int allowedMax = Math.Min(
                    _sim.Balance.Routes.MaxWagonsPerRoute,
                    ownedByThis + _sim.FreeWagons(_draft.Owner));
                if (_draft.Wagons < allowedMax) _draft.Wagons++;
                break;
            }

            case "priority":
                _draft.Priority = _draft.Priority switch
                {
                    ShipmentPriority.Low => ShipmentPriority.Normal,
                    ShipmentPriority.Normal => ShipmentPriority.High,
                    _ => ShipmentPriority.Low,
                };
                break;

            case "policy":
                _draft.CutPolicy = _draft.CutPolicy == CutPolicy.Detour ? CutPolicy.Wait : CutPolicy.Detour;
                break;
        }

        RefreshDraftPreview();
    }

    private void ConfirmDraft()
    {
        if (_draft is null || _sim is null) return;
        if (_draft.Phase != DraftPhase.Drafting || _draft.Preview is not { Legal: true })
        {
            ShowNotice("The shipment route is not valid yet.", NoticeColor);
            return;
        }

        if (_draft.EditingShipmentId > 0)
        {
            int id = _draft.EditingShipmentId;
            Submit(Commands.UpdateShipment(
                _localFaction, id, _draft.Wagons, _draft.Priority, _draft.CutPolicy,
                _draft.Waypoints));
            CancelAllModes();
            RefreshToolbar();
            SelectShipment(id);
            ShowNotice("Shipment update ordered.", ConfirmColor, 2.0);
        }
        else
        {
            Submit(Commands.CreateShipment(
                _localFaction, _draft.Source, _draft.DestinationBuildingId, _draft.Wagons,
                _draft.Priority, _draft.CutPolicy, _draft.Waypoints));
            string created = $"Shipment ordered · {_draft.Wagons} wagon{(_draft.Wagons == 1 ? "" : "s")}";
            CancelAllModes();
            RefreshToolbar();
            ShowNotice(created, ConfirmColor, 2.2);
        }

        RefreshTopBar();
        RefreshToolbar();
        RefreshAlert();
        RefreshHoverPanel();
        RefreshSelectionPanel();
    }

    private static string ShipmentRejectionText(ShipmentRejection rejection) => rejection switch
    {
        ShipmentRejection.None => "Ready.",
        ShipmentRejection.UnknownSource => "Pick a valid source.",
        ShipmentRejection.UnknownDestination => "Pick a valid destination.",
        ShipmentRejection.WrongOwner => "That endpoint belongs to the other side.",
        ShipmentRejection.SourceNotUsable => "The source must be a completed town or warehouse.",
        ShipmentRejection.DestinationNotUsable =>
            "Farms and lumber camps ship to a town or warehouse; town/warehouse shipments go to a town, warehouse, depot or camp.",
        ShipmentRejection.SameEndpoint => "Source and destination must differ.",
        ShipmentRejection.InvalidWaypoint => "A waypoint is outside the map.",
        ShipmentRejection.NoPath => "No path through those waypoints.",
        ShipmentRejection.InvalidWagons => "A shipment needs 1\u20133 wagons.",
        ShipmentRejection.NotEnoughWagons => "Not enough free wagons in the pool.",
        ShipmentRejection.NotFound => "Shipment not found.",
        _ => "Cannot create that shipment.",
    };

    // ------------------------------------------------------------- guard road mode

    private void EnterGuardMode()
    {
        if (_sim is null || _hud is null || _selectedIds.Count == 0) return;

        CancelAllModes();
        _guardMode = true;
        _guardHoverEdge = null;
        UpdateGuardPreview();
    }

    private IEnumerable<HexEdge> AllActiveRoadEdges()
    {
        if (_sim is null) yield break;
        foreach (HexEdge edge in _sim.Map.Roads) yield return edge;
        foreach (RoadSegment segment in _sim.Roads.Segments.Values)
        {
            if (segment.State == RoadSegmentState.Active)
                yield return segment.Edge;
        }
    }

    private HexEdge? NearestRoadEdge(Vector2 mouse, float maxDistance = -1f)
    {
        if (_sim is null || _projection is null) return null;

        HexEdge? best = null;
        float bestDistance = maxDistance > 0f ? maxDistance : _projection.ScreenHexRadius * 0.95f;
        foreach (HexEdge edge in AllActiveRoadEdges())
        {
            Vector2 a = _projection.HexToScreen(edge.A, 0.10f);
            Vector2 b = _projection.HexToScreen(edge.B, 0.10f);
            float distance = DistanceToSegment(mouse, a, b);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = edge;
            }
        }
        return best;
    }

    private void UpdateGuardPreview()
    {
        if (_hud is null || _sim is null || _projection is null || !_guardMode) return;

        if (IsPointerOverHud())
        {
            _guardHoverEdge = null;
            _roadView?.SetGuardHighlight(null);
            _hud.HideTooltip();
            return;
        }

        _guardHoverEdge = NearestRoadEdge(GetViewport().GetMousePosition());
        _roadView?.SetGuardHighlight(_guardHoverEdge);

        string body = _guardHoverEdge is not null
            ? "Click to patrol this road stretch with the selected squads.\n" +
              "Guarding stops enemies from destroying road segments within 1 hex of the guard.\n" +
              "Esc / right-click cancels."
            : "Move the cursor over a road segment and click to guard it.\nEsc / right-click cancels.";
        _hud.SetTooltip("Guard road", body, _guardHoverEdge is not null ? TokenArt.Gold : BuildWarnColor);
    }

    private void TryPickGuardEdge()
    {
        if (_sim is null || _projection is null || _selectedIds.Count == 0) return;

        HexEdge? edge = NearestRoadEdge(GetViewport().GetMousePosition());
        if (edge is null)
        {
            ShowNotice("Move over a road segment and click to guard it.", NoticeColor, 1.8);
            return;
        }

        GameCommand guardCommand = Commands.GuardRoad(_localFaction, _selectedIds, edge.Value);
        int count = _sim.PreviewAcceptedCount(guardCommand);
        if (count == 0)
        {
            ShowNotice("No squad accepted the guard order.", NoticeColor, 1.8);
            return;
        }
        Submit(guardCommand);
        ShowNotice($"Guard order sent · {count} squad{(count == 1 ? "" : "s")}", ConfirmColor, 2.0);
        CancelAllModes();
        RefreshToolbar();
        RefreshSelectionPanel();
        RefreshHoverPanel();
        _squadView?.QueueRedraw();
    }

    // ------------------------------------------------------------- events / notices

    private void UpdateCaptureAndVictory()
    {
        if (_sim is null || _hud is null) return;

        if (_sim.Winner is { } winner)
        {
            _hud.SetCapture(string.Empty, 0f, TokenArt.Gold);
            _hud.SetVictory(winner == _localFaction ? "VICTORY" : "DEFEAT");
            SaveReplayNow();
            return;
        }

        Building? captureBuilding = null;
        foreach (Building building in _sim.Buildings)
        {
            if (building.CaptureProgressTicks <= 0) continue;
            if (captureBuilding is null || building.Id < captureBuilding.Id)
                captureBuilding = building;
        }

        Extractor? captureExtractor = null;
        foreach (Extractor extractor in _sim.Extractors)
        {
            if (extractor.CaptureProgressTicks <= 0) continue;
            if (captureExtractor is null || extractor.Id < captureExtractor.Id)
                captureExtractor = extractor;
        }

        if (captureBuilding is null && captureExtractor is null)
        {
            _hud.SetCapture(string.Empty, 0f, TokenArt.Gold);
            return;
        }

        int progress;
        Faction owner;
        Faction capturer;
        string displayName;
        if (captureBuilding is not null)
        {
            progress = captureBuilding.CaptureProgressTicks;
            owner = captureBuilding.Owner;
            capturer = captureBuilding.CapturingFaction;
            displayName = captureBuilding.Def.Name;
        }
        else
        {
            progress = captureExtractor!.CaptureProgressTicks;
            owner = captureExtractor.Owner;
            capturer = captureExtractor.CapturingFaction;
            displayName = captureExtractor.Def.Resource == ResourceType.Timber
                ? "Logging post"
                : captureExtractor.Def.Name;
        }

        string ownerLabel = owner == _localFaction
            ? "YOUR"
            : OwnerLabel(owner).ToUpperInvariant();
        string name = $"{ownerLabel} {displayName.ToUpperInvariant()}";
        float fraction = (float)progress / _sim.Balance.Ai.CaptureTicks;
        Color color = capturer == _localFaction
            ? TokenArt.Gold
            : TokenArt.Danger;
        _hud.SetCapture(
            $"CAPTURING {name}  ·  {progress / (double)_sim.Balance.TicksPerSecond:0.0}s / " +
            $"{_sim.Balance.Ai.CaptureTicks / (double)_sim.Balance.TicksPerSecond:0.0}s",
            fraction,
            color);
    }

    private void RestartMatch()
    {
        if (_netClient is not null)
        {
            _netClient.SendRematchRequest();
            ShowNotice("Rematch requested - waiting for the opponent...", ConfirmColor, 3.0);
            RefreshDebugText();
            return;
        }

        if (!_replaySaved) SaveReplayNow(manual: true);
        GetTree().ReloadCurrentScene();
    }

    private void SaveReplayNow(bool manual = false)
    {
        if (_recorder is null || _sim is null) return;
        if (!manual && _replaySaved) return;

        string directory = ProjectSettings.GlobalizePath("user://replays");
        System.IO.Directory.CreateDirectory(directory);
        string result = _netMatchResult
            ?? (_sim.Winner == _localFaction ? "victory"
                : _sim.Winner == _enemyFaction ? "defeat"
                : manual ? "manual" : "incomplete");
        string path = System.IO.Path.Combine(directory,
            $"replay-{_mapKey}-{_sim.Seed}-{_sim.TickCount}.json");
        _recorder.Save(path, result);
        if (!manual) _replaySaved = true;
        ShowNotice($"Replay saved · {path}", ConfirmColor, 4.0);
    }

    private void HandleEvents()
    {
        if (_sim is null || _hud is null) return;

        while (_lastEventCount < _sim.Events.Count)
        {
            SimEvent simEvent = _sim.Events[_lastEventCount++];
            (string text, Color color) = simEvent.Kind switch
            {
                SimEventKind.WagonDestroyed when simEvent.Faction == _localFaction =>
                    ("A shipment wagon was lost — cargo dropped.", NoticeColor),
                SimEventKind.WagonDestroyed =>
                    ("Enemy wagon destroyed — cargo dropped.", ConfirmColor),
                SimEventKind.SquadHungry =>
                    ($"{simEvent.Subject} is hungry.", BuildWarnColor),
                SimEventKind.SquadStarving =>
                    ($"{simEvent.Subject} is starving!", NoticeColor),
                SimEventKind.SquadDied when simEvent.Faction == _localFaction =>
                    ($"{simEvent.Subject} was lost.", NoticeColor),
                SimEventKind.SquadDied =>
                    ($"Enemy {simEvent.Subject} was destroyed.", ConfirmColor),
                SimEventKind.BattleStarted =>
                    (BattleStartText(simEvent), BuildWarnColor),
                SimEventKind.RecruitCompleted =>
                    ($"{simEvent.Subject} ready at the town.", ConfirmColor),
                SimEventKind.BuildingDestroyed when simEvent.Faction == _localFaction =>
                    ($"{simEvent.Subject} was destroyed!", NoticeColor),
                SimEventKind.BuildingDestroyed =>
                    ($"Enemy {simEvent.Subject} destroyed.", ConfirmColor),
                SimEventKind.BuildingCaptured when simEvent.Faction == _localFaction =>
                    ($"Captured {simEvent.Subject}!", ConfirmColor),
                SimEventKind.BuildingCaptured =>
                    ($"Your {simEvent.Subject} was captured!", NoticeColor),
                SimEventKind.RoadCaptured when simEvent.Faction == _localFaction =>
                    ("Road captured — you can use it now.", ConfirmColor),
                SimEventKind.RoadCaptured =>
                    ("Enemy captured a road segment.", NoticeColor),
                SimEventKind.MatchWon =>
                    (simEvent.Faction == _localFaction ? "Victory!" : "Defeat!", TokenArt.Gold),
                SimEventKind.DropArrived =>
                    ("Drop point delivered — waiting for a friendly squad.", BuildWarnColor),
                SimEventKind.DropAccepted =>
                    ("Drop accepted — a nearby squad can build a camp.", ConfirmColor),
                SimEventKind.DropReturned =>
                    ("No squad met the drop — supplies returning.", BuildWarnColor),
                SimEventKind.DropWagonDestroyed when simEvent.Faction == _localFaction =>
                    ("A drop wagon was lost — cargo dropped.", NoticeColor),
                SimEventKind.DropWagonDestroyed =>
                    ("Enemy drop wagon destroyed — cargo dropped.", ConfirmColor),
                SimEventKind.CampStarted =>
                    ("Camp construction started.", ConfirmColor),
                SimEventKind.CampCompleted =>
                    ("Camp completed.", ConfirmColor),
                SimEventKind.UpgradeStarted =>
                    ($"Upgrading to {simEvent.Subject}.", ConfirmColor),
                SimEventKind.UpgradeCompleted =>
                    ($"Upgrade complete: {simEvent.Subject}.", ConfirmColor),
                SimEventKind.RoadDestroyed when simEvent.Faction == _localFaction =>
                    ("A road segment was destroyed!", NoticeColor),
                SimEventKind.RoadDestroyed =>
                    ("Enemy road segment destroyed.", ConfirmColor),
                SimEventKind.RoadCompleted when simEvent.Faction == _localFaction =>
                    ("Road complete.", ConfirmColor),
                _ => (string.Empty, NoticeColor),
            };

            if (text.Length > 0)
                ShowNotice(text, color, 3.0);

            if (simEvent.Kind == SimEventKind.BattleStarted)
                MaybeAutoSlow();

            switch (simEvent.Kind)
            {
                case SimEventKind.SquadDied:
                    _combatFx?.AddDeath(simEvent.Position, simEvent.Faction);
                    break;
                case SimEventKind.BuildingDestroyed:
                    _combatFx?.AddDeath(simEvent.Position, simEvent.Faction, big: true);
                    break;
            }
        }
    }

    private string BattleStartText(SimEvent simEvent)
    {
        Battle? battle = _sim?.Battles.FirstOrDefault(b => b.Center == simEvent.Position);
        if (battle is null) return "A battle has started.";

        Vector2 screen = _projection?.HexToScreen(battle.Center) ?? Vector2.Zero;
        Vector2 view = GetViewportRect().Size;
        bool offScreen = screen.X < 0f || screen.Y < 0f ||
                         screen.X > view.X || screen.Y > view.Y;
        string text = $"Battle: {battle.PlayerCount} vs {battle.EnemyCount}";
        return offScreen ? $"{text} (off-screen · G to jump)" : text;
    }

    private void ShowNotice(string text, Color color, double seconds = 2.5)
    {
        _hud?.SetNotice(text, color);
        _noticeTimer = seconds;
    }

    private void UpdateNotice(double delta)
    {
        if (_noticeTimer <= 0) return;

        _noticeTimer -= delta;
        if (_noticeTimer <= 0)
        {
            _noticeTimer = 0;
            _hud?.SetNotice(string.Empty, NoticeColor);
        }
    }

    private static Rect2 RectFromPoints(Vector2 a, Vector2 b)
    {
        var min = new Vector2(Mathf.Min(a.X, b.X), Mathf.Min(a.Y, b.Y));
        var max = new Vector2(Mathf.Max(a.X, b.X), Mathf.Max(a.Y, b.Y));
        return new Rect2(min, max - min);
    }

    private void MaybeTakeScreenshot()
    {
        if (_screenshotPath.Length == 0) return;

        _screenshotFrames++;
        if (_screenshotFrames < 10) return;

        Image image = GetViewport().GetTexture().GetImage();
        Error error = image.SavePng(_screenshotPath);
        if (error != Error.Ok)
            GD.PushError($"Screenshot failed: {error}");
        else
            GD.Print($"Screenshot saved to {_screenshotPath}");

        _screenshotPath = string.Empty;
        GetTree().Quit();
    }
}
