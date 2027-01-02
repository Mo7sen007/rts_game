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

public sealed partial class GameRoot
{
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
            _hoveredRoadEdge);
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

        _shipmentView?.SetFocus(_hoveredShipmentId, focusedShipments);
        _roadView?.SetFocus(focusedRoads);
        _world3D?.SetFocusedRoads(focusedRoads);
    }
}
