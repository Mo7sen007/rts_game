using BreadAndPowder.Protocol;

namespace BreadAndPowder.Net;

public sealed class RelayOptions
{
    /// <summary>Server-stamped command delay in ticks (default 3 = 300 ms at 10 Hz).</summary>
    public int CommandDelayTicks { get; set; } = GameInfo.DefaultCommandDelayTicks;
    /// <summary>How far (ticks) the server may run ahead of the slowest ack.</summary>
    public int MaxLeadTicks { get; set; } = 50;
    public int MaxRooms { get; set; } = 64;
    public int MaxConnections { get; set; } = 256;
    /// <summary>Room tick rate assumed for pause durations (10 Hz).</summary>
    public int TicksPerSecond { get; set; } = 10;
    /// <summary>Voluntary pauses each player gets per match.</summary>
    public int PausesPerPlayer { get; set; } = 3;
    /// <summary>Maximum length of one voluntary pause, seconds.</summary>
    public int MaxPauseSeconds { get; set; } = 60;
    /// <summary>Grace period after a disconnect before forfeit, seconds.</summary>
    public int ReconnectGraceSeconds { get; set; } = 90;
    /// <summary>Match seed source (tests inject a deterministic counter).</summary>
    public Func<ulong>? SeedFactory { get; set; }
}

public readonly record struct RelayOutput(int ConnectionId, NetMessage Message);

public sealed record DesyncInfo(string RoomCode, long Tick, ulong HashA, ulong HashB);

/// <summary>Structural validation for client-supplied commands.</summary>
public static class CommandValidator
{
    public static bool IsValid(GameCommand? command)
    {
        if (command is null) return false;
        if (command.Kind < (int)CommandKind.GroupMove ||
            command.Kind > (int)CommandKind.DestroyRoad) return false;
        if (command.Ids is null || command.Ids.Length > NetLimits.MaxIdsPerCommand) return false;
        if (command.Values is null || command.Values.Length > NetLimits.MaxValuesPerCommand) return false;
        if (command.Hexes is null || command.Hexes.Length > NetLimits.MaxHexesPerCommand) return false;
        if (command.Key is null || command.Key.Length > NetLimits.MaxKeyLength) return false;
        return true;
    }
}

/// <summary>
/// Pure lockstep relay logic: lobby (ready/side/map), command ordering and
/// tick scheduling, ack pacing, pause budgets, disconnect grace with command
/// log retention for reconnect, rematch resets and state-hash comparison.
/// It never runs the simulation and performs no I/O, so tests drive it in
/// process. A room slot is -1 = empty, -2 = disconnected (match running).
/// </summary>
public sealed class RelayServerCore
{
    private sealed class HelloInfo
    {
        public string Name = string.Empty;
        public string GameVersion = string.Empty;
        public string BalanceHash = string.Empty;
        public string MapHash = string.Empty;
        public string MapKey = string.Empty;
    }

    private sealed class Room
    {
        public string Code = string.Empty;
        public string GameVersion = string.Empty;
        public string BalanceHash = string.Empty;
        public string MapHash = string.Empty;
        public string MapKey = string.Empty;
        public ulong Seed;
        public int CommandDelay;
        public int CreatorConn = -1;
        public int[] Slots = { -1, -1 };
        public string[] Names = { string.Empty, string.Empty };
        public bool[] Ready = { false, false };
        public int[] PausesLeft = { 3, 3 };
        public bool[] RematchRequested = { false, false };
        public bool Started;
        public bool Ended;
        public bool Desynced;
        public long CurrentTick;
        public int[] NextSequence = { 0, 0 };
        public long[] Acks = { 0, 0 };
        public bool Paused;
        public int PauseBy = -1;
        public int PauseRemainingTicks;
        public bool DisconnectPause;
        public int DisconnectedSlot = -1;
        public readonly Dictionary<long, List<GameCommand>> Pending = new();
        public readonly List<GameCommand> Log = new();
        public readonly Dictionary<long, ulong?[]> Hashes = new();
    }

    private const string CodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    private readonly RelayOptions _options;
    private readonly Func<long> _clockMs;
    private readonly Dictionary<int, HelloInfo> _hellos = new();
    private readonly Dictionary<int, string> _connectionRoom = new();
    private readonly Dictionary<string, Room> _rooms = new(StringComparer.OrdinalIgnoreCase);
    private int _nextConnectionId;
    private readonly object _gate = new();

    public int DroppedMessages { get; private set; }
    public int RoomCount
    {
        get { lock (_gate) return _rooms.Count; }
    }
    public List<DesyncInfo> Desyncs { get; } = new();

    public RelayServerCore(RelayOptions? options = null, Func<long>? clockMs = null)
    {
        _options = options ?? new RelayOptions();
        _clockMs = clockMs ?? (() => Environment.TickCount64);
    }

    /// <returns>New connection id, or -1 when the connection cap is reached.</returns>
    public int RegisterConnection()
    {
        lock (_gate) return RegisterConnectionCore();
    }

    private int RegisterConnectionCore()
    {
        if (_hellos.Count >= _options.MaxConnections) return -1;
        int id = ++_nextConnectionId;
        _hellos[id] = new HelloInfo();
        return id;
    }

    public IReadOnlyList<RelayOutput> Handle(int connectionId, NetMessage message)
    {
        lock (_gate) return HandleCore(connectionId, message);
    }

    private IReadOnlyList<RelayOutput> HandleCore(int connectionId, NetMessage message)
    {
        var outputs = new List<RelayOutput>();
        if (message is null || string.IsNullOrWhiteSpace(message.Type) ||
            !_hellos.TryGetValue(connectionId, out HelloInfo? hello))
        {
            DroppedMessages++;
            return outputs;
        }

        switch (message.Type)
        {
            case NetMsg.Hello:
                HandleHello(connectionId, hello, message, outputs);
                break;
            case NetMsg.CreateRoom:
                HandleCreateRoom(connectionId, hello, message, outputs);
                break;
            case NetMsg.JoinRoom:
                HandleJoinRoom(connectionId, hello, message, outputs);
                break;
            case NetMsg.Ready:
                HandleReady(connectionId, outputs);
                break;
            case NetMsg.SidePick:
                HandleSidePick(connectionId, message, outputs);
                break;
            case NetMsg.SetMap:
                HandleSetMap(connectionId, message, outputs);
                break;
            case NetMsg.Command:
                HandleCommand(connectionId, message, outputs);
                break;
            case NetMsg.Ack:
                if (RoomOf(connectionId) is { } ackRoom &&
                    SlotOf(ackRoom, connectionId) is { } ackSlot)
                {
                    ackRoom.Acks[ackSlot] = Math.Max(ackRoom.Acks[ackSlot], message.Tick);
                }
                break;
            case NetMsg.StateHash:
                HandleStateHash(connectionId, message, outputs);
                break;
            case NetMsg.Ping:
                outputs.Add(new RelayOutput(connectionId, new NetMessage
                {
                    Type = NetMsg.Pong,
                    ClientTimeMs = message.ClientTimeMs,
                    ServerTimeMs = _clockMs(),
                }));
                break;
            case NetMsg.PauseRequest:
                HandlePauseRequest(connectionId, message, outputs);
                break;
            case NetMsg.Surrender:
                HandleSurrender(connectionId, outputs);
                break;
            case NetMsg.RematchRequest:
                HandleRematchRequest(connectionId, outputs);
                break;
            case NetMsg.Reconnect:
                HandleReconnect(connectionId, hello, message, outputs);
                break;
            default:
                DroppedMessages++;
                break;
        }
        return outputs;
    }

    /// <summary>Advances every live room by one server tick (call at 10 Hz).</summary>
    public IReadOnlyList<RelayOutput> AdvanceTick()
    {
        lock (_gate) return AdvanceTickCore();
    }

    private IReadOnlyList<RelayOutput> AdvanceTickCore()
    {
        var outputs = new List<RelayOutput>();
        foreach (Room room in _rooms.Values.OrderBy(r => r.Code, StringComparer.Ordinal))
        {
            if (!room.Started || room.Ended || room.Desynced) continue;

            if (room.Paused)
            {
                if (room.PauseRemainingTicks > 0)
                    room.PauseRemainingTicks--;
                if (room.PauseRemainingTicks <= 0)
                {
                    if (room.DisconnectPause)
                    {
                        room.Ended = true;
                        int winner = 1 - room.DisconnectedSlot;
                        Broadcast(room, outputs, new NetMessage
                        {
                            Type = NetMsg.MatchEnd,
                            WinnerSlot = winner,
                            Reason = "forfeit",
                            RoomCode = room.Code,
                        });
                    }
                    else
                    {
                        room.Paused = false;
                        room.PauseBy = -1;
                        BroadcastPauseState(room, outputs);
                    }
                }
                continue;
            }

            if (room.Slots[0] < 0 || room.Slots[1] < 0) continue;

            long slowestAck = Math.Min(room.Acks[0], room.Acks[1]);
            if (room.CurrentTick - slowestAck > _options.MaxLeadTicks)
                continue; // a client is too far behind; hold the room

            room.CurrentTick++;
            var commands = new List<GameCommand>();
            if (room.Pending.TryGetValue(room.CurrentTick, out List<GameCommand>? due))
            {
                room.Pending.Remove(room.CurrentTick);
                commands = due
                    .OrderBy(c => c.Owner)
                    .ThenBy(c => c.Sequence)
                    .ToList();
            }

            Broadcast(room, outputs, new NetMessage
            {
                Type = NetMsg.Tick,
                Tick = room.CurrentTick,
                Commands = commands,
            });
        }
        return outputs;
    }

    public IReadOnlyList<RelayOutput> Disconnect(int connectionId)
    {
        lock (_gate) return DisconnectCore(connectionId);
    }

    private IReadOnlyList<RelayOutput> DisconnectCore(int connectionId)
    {
        var outputs = new List<RelayOutput>();
        _hellos.Remove(connectionId);

        if (!_connectionRoom.TryGetValue(connectionId, out string? code))
            return outputs;
        _connectionRoom.Remove(connectionId);
        if (!_rooms.TryGetValue(code, out Room? room))
            return outputs;

        int? slot = SlotOf(room, connectionId);
        if (slot is null) return outputs;

        if (!room.Started)
        {
            room.Slots[slot.Value] = -1;
            room.Names[slot.Value] = string.Empty;
            room.Ready[slot.Value] = false;
            if (connectionId == room.CreatorConn)
            {
                _rooms.Remove(code);
                int other = room.Slots[1 - slot.Value];
                if (other >= 0)
                    outputs.Add(new RelayOutput(other, new NetMessage
                    {
                        Type = NetMsg.Error,
                        Message = "host left the room",
                    }));
            }
            else
            {
                BroadcastLobbyState(room, outputs);
            }
            return outputs;
        }

        if (room.Ended || room.Desynced)
        {
            _rooms.Remove(code);
            return outputs;
        }

        // Match running: pause with a reconnect grace window instead of ending.
        room.Slots[slot.Value] = -2;
        room.DisconnectedSlot = slot.Value;
        room.Paused = true;
        room.PauseBy = slot.Value;
        room.DisconnectPause = true;
        room.PauseRemainingTicks = _options.ReconnectGraceSeconds * _options.TicksPerSecond;
        BroadcastPauseState(room, outputs);
        return outputs;
    }

    /// <summary>Stamped command log for a room (used by reconnect).</summary>
    public IReadOnlyList<GameCommand> CommandLog(string roomCode)
    {
        lock (_gate) return CommandLogCore(roomCode);
    }

    private IReadOnlyList<GameCommand> CommandLogCore(string roomCode)
    {
        if (!_rooms.TryGetValue(roomCode, out Room? room))
            return Array.Empty<GameCommand>();
        return room.Log
            .OrderBy(c => c.Tick).ThenBy(c => c.Owner).ThenBy(c => c.Sequence)
            .Select(c => c.Clone())
            .ToList();
    }

    public bool RoomExists(string roomCode)
    {
        lock (_gate) return _rooms.ContainsKey(roomCode);
    }

    public ulong? RoomSeed(string roomCode)
    {
        lock (_gate)
            return _rooms.TryGetValue(roomCode, out Room? room) ? room.Seed : null;
    }

    /// <summary>Thread-safe snapshot for the TCP host's desync file writer.</summary>
    public IReadOnlyList<DesyncInfo> DesyncSnapshot()
    {
        lock (_gate) return Desyncs.ToArray();
    }

    // ------------------------------------------------------------ handlers

    private void HandleHello(int connId, HelloInfo hello, NetMessage message,
        List<RelayOutput> outputs)
    {
        string name = (message.Name ?? string.Empty).Trim();
        if (name.Length == 0 || name.Length > NetLimits.MaxNameLength ||
            string.IsNullOrEmpty(message.GameVersion) ||
            string.IsNullOrEmpty(message.BalanceHash))
        {
            Drop(connId, outputs, "hello requires name, version and balance hash");
            return;
        }

        hello.Name = name;
        hello.GameVersion = message.GameVersion;
        hello.BalanceHash = message.BalanceHash;
        hello.MapHash = message.MapHash ?? string.Empty;
        hello.MapKey = message.MapKey ?? string.Empty;
        outputs.Add(new RelayOutput(connId, NetMessage.Of(NetMsg.Welcome)));
    }

    private void HandleCreateRoom(int connId, HelloInfo hello, NetMessage message,
        List<RelayOutput> outputs)
    {
        if (string.IsNullOrEmpty(hello.Name))
        {
            Drop(connId, outputs, "send hello first");
            return;
        }
        if (_connectionRoom.ContainsKey(connId))
        {
            Error(connId, outputs, "already in a room");
            return;
        }
        if (_rooms.Count >= _options.MaxRooms)
        {
            Error(connId, outputs, "server room limit reached");
            return;
        }

        string mapKey = FirstNonEmpty(message.MapKey, hello.MapKey);
        string mapHash = FirstNonEmpty(message.MapHash, hello.MapHash);
        if (mapKey.Length == 0 || mapHash.Length == 0)
        {
            Error(connId, outputs, "create_room requires a map key and hash");
            return;
        }
        if (!string.IsNullOrEmpty(message.GameVersion) &&
            !string.Equals(message.GameVersion, hello.GameVersion, StringComparison.Ordinal))
        {
            Error(connId, outputs, "game version mismatch");
            return;
        }
        if (!string.IsNullOrEmpty(message.BalanceHash) &&
            !string.Equals(message.BalanceHash, hello.BalanceHash, StringComparison.OrdinalIgnoreCase))
        {
            Error(connId, outputs, "balance.json mismatch");
            return;
        }

        string code = NewRoomCode();
        int preferred = message.Slot is 0 or 1 ? message.Slot : 0;
        var room = new Room
        {
            Code = code,
            GameVersion = hello.GameVersion,
            BalanceHash = hello.BalanceHash,
            MapHash = mapHash,
            MapKey = mapKey,
            Seed = message.Seed,
            CommandDelay = Math.Clamp(
                message.CommandDelay != 0 ? message.CommandDelay : _options.CommandDelayTicks,
                0, 20),
            CreatorConn = connId,
            Slots = preferred == 0 ? new[] { connId, -1 } : new[] { -1, connId },
            Names = preferred == 0
                ? new[] { hello.Name, string.Empty }
                : new[] { string.Empty, hello.Name },
            PausesLeft = new[] { _options.PausesPerPlayer, _options.PausesPerPlayer },
        };
        _rooms[code] = room;
        _connectionRoom[connId] = code;
        outputs.Add(new RelayOutput(connId, new NetMessage
        {
            Type = NetMsg.RoomCreated,
            RoomCode = code,
            Slot = preferred,
        }));
        BroadcastLobbyState(room, outputs);
    }

    private void HandleJoinRoom(int connId, HelloInfo hello, NetMessage message,
        List<RelayOutput> outputs)
    {
        if (string.IsNullOrEmpty(hello.Name))
        {
            Drop(connId, outputs, "send hello first");
            return;
        }
        string code = (message.RoomCode ?? string.Empty).Trim().ToUpperInvariant();
        if (code.Length == 0 || !_rooms.TryGetValue(code, out Room? room))
        {
            Error(connId, outputs, "room not found");
            return;
        }
        if (_connectionRoom.ContainsKey(connId))
        {
            Error(connId, outputs, "already in a room");
            return;
        }
        if (room.Started)
        {
            Error(connId, outputs, "match already started");
            return;
        }
        int freeSlot = room.Slots[0] < 0 ? 0 : room.Slots[1] < 0 ? 1 : -1;
        if (freeSlot < 0)
        {
            Error(connId, outputs, "room is full");
            return;
        }
        if (!MatchesRoom(hello, room, out string mismatch))
        {
            Error(connId, outputs, mismatch);
            return;
        }

        string joinMapHash = FirstNonEmpty(message.MapHash, hello.MapHash);
        string joinMapKey = FirstNonEmpty(message.MapKey, hello.MapKey);
        if (joinMapHash.Length > 0 &&
            !string.Equals(joinMapHash, room.MapHash, StringComparison.OrdinalIgnoreCase))
        {
            Error(connId, outputs, $"map mismatch (room uses {room.MapKey})");
            return;
        }
        if (joinMapKey.Length > 0 &&
            !string.Equals(joinMapKey, room.MapKey, StringComparison.OrdinalIgnoreCase))
        {
            Error(connId, outputs, $"map mismatch (room uses {room.MapKey})");
            return;
        }

        int chosen = message.Slot is 0 or 1 && room.Slots[message.Slot] < 0
            ? message.Slot
            : freeSlot;
        room.Slots[chosen] = connId;
        room.Names[chosen] = hello.Name;
        _connectionRoom[connId] = room.Code;

        outputs.Add(new RelayOutput(connId, new NetMessage
        {
            Type = NetMsg.RoomCreated,
            RoomCode = room.Code,
            Slot = chosen,
        }));
        BroadcastLobbyState(room, outputs);
    }

    private void HandleReady(int connId, List<RelayOutput> outputs)
    {
        Room? room = RoomOf(connId);
        int? slot = room is null ? null : SlotOf(room, connId);
        if (room is null || slot is null || room.Started) return;

        room.Ready[slot.Value] = true;
        BroadcastLobbyState(room, outputs);

        if (room.Slots[0] >= 0 && room.Slots[1] >= 0 &&
            room.Ready[0] && room.Ready[1])
        {
            StartMatch(room, outputs);
        }
    }

    private void HandleSidePick(int connId, NetMessage message, List<RelayOutput> outputs)
    {
        Room? room = RoomOf(connId);
        int? slot = room is null ? null : SlotOf(room, connId);
        if (room is null || slot is null || room.Started) return;
        if (message.Slot is not (0 or 1)) return;
        int desired = message.Slot;
        if (desired == slot.Value) return;
        if (room.Slots[desired] >= 0)
        {
            Error(connId, outputs, "side is taken");
            return;
        }

        room.Slots[desired] = connId;
        room.Names[desired] = room.Names[slot.Value];
        room.Slots[slot.Value] = -1;
        room.Names[slot.Value] = string.Empty;
        room.Ready[slot.Value] = false;
        room.Ready[desired] = false;
        if (connId == room.CreatorConn)
        {
            // Creator keeps creator rights regardless of chosen side.
        }
        BroadcastLobbyState(room, outputs);
    }

    private void HandleSetMap(int connId, NetMessage message, List<RelayOutput> outputs)
    {
        Room? room = RoomOf(connId);
        if (room is null || room.Started || connId != room.CreatorConn) return;
        if (string.IsNullOrEmpty(message.MapKey) || string.IsNullOrEmpty(message.MapHash))
        {
            Error(connId, outputs, "set_map requires a map key and hash");
            return;
        }
        room.MapKey = message.MapKey;
        room.MapHash = message.MapHash;
        BroadcastLobbyState(room, outputs);
    }

    private void StartMatch(Room room, List<RelayOutput> outputs)
    {
        if (room.Seed == 0)
            room.Seed = NextSeed();
        room.Started = true;
        room.Ended = false;
        room.Desynced = false;
        room.Paused = false;
        room.PauseBy = -1;
        room.DisconnectPause = false;
        room.DisconnectedSlot = -1;
        room.CurrentTick = 0;
        room.NextSequence = new[] { 0, 0 };
        room.Acks = new long[] { 0, 0 };
        room.Pending.Clear();
        room.Log.Clear();
        room.Hashes.Clear();

        foreach (int slot in new[] { 0, 1 })
        {
            outputs.Add(new RelayOutput(room.Slots[slot], StartMessage(room, slot)));
        }
    }

    private void HandleCommand(int connId, NetMessage message, List<RelayOutput> outputs)
    {
        Room? room = RoomOf(connId);
        int? slot = room is null ? null : SlotOf(room, connId);
        if (room is null || slot is null || !room.Started || room.Ended || room.Desynced ||
            !CommandValidator.IsValid(message.Command))
        {
            DroppedMessages++;
            return;
        }

        GameCommand stamped = message.Command!.Clone();
        stamped.Owner = slot.Value;
        stamped.Sequence = ++room.NextSequence[slot.Value];
        long target = Math.Max(room.CurrentTick + room.CommandDelay, room.CurrentTick + 1);
        stamped.Tick = target;
        if (!room.Pending.TryGetValue(target, out List<GameCommand>? list))
        {
            list = new List<GameCommand>();
            room.Pending[target] = list;
        }
        list.Add(stamped);
        room.Log.Add(stamped);

        outputs.Add(new RelayOutput(connId, new NetMessage
        {
            Type = NetMsg.CommandAccepted,
            Tick = stamped.Tick,
            Command = stamped.Clone(),
        }));
    }

    private void HandleStateHash(int connId, NetMessage message, List<RelayOutput> outputs)
    {
        Room? room = RoomOf(connId);
        int? slot = room is null ? null : SlotOf(room, connId);
        if (room is null || slot is null || message.Tick <= 0) return;

        if (!room.Hashes.TryGetValue(message.Tick, out ulong?[]? pair))
        {
            pair = new ulong?[2];
            room.Hashes[message.Tick] = pair;
        }
        pair[slot.Value] = message.Hash;

        if (pair[0] is { } hashA && pair[1] is { } hashB && hashA != hashB && !room.Desynced)
        {
            room.Desynced = true;
            Desyncs.Add(new DesyncInfo(room.Code, message.Tick, hashA, hashB));
            Broadcast(room, outputs, new NetMessage
            {
                Type = NetMsg.Desync,
                Tick = message.Tick,
                HashA = hashA,
                HashB = hashB,
                RoomCode = room.Code,
            });
        }
    }

    private void HandlePauseRequest(int connId, NetMessage message, List<RelayOutput> outputs)
    {
        Room? room = RoomOf(connId);
        int? slot = room is null ? null : SlotOf(room, connId);
        if (room is null || slot is null || !room.Started || room.Ended || room.Desynced)
            return;

        if (message.Paused)
        {
            if (room.Paused || room.PausesLeft[slot.Value] <= 0) return;
            int seconds = message.PauseSeconds <= 0
                ? _options.MaxPauseSeconds
                : Math.Clamp(message.PauseSeconds, 1, _options.MaxPauseSeconds);
            room.PausesLeft[slot.Value]--;
            room.Paused = true;
            room.PauseBy = slot.Value;
            room.DisconnectPause = false;
            room.PauseRemainingTicks = seconds * _options.TicksPerSecond;
            BroadcastPauseState(room, outputs, seconds);
        }
        else
        {
            if (!room.Paused || room.DisconnectPause) return;
            room.Paused = false;
            room.PauseBy = -1;
            room.PauseRemainingTicks = 0;
            BroadcastPauseState(room, outputs);
        }
    }

    private void HandleSurrender(int connId, List<RelayOutput> outputs)
    {
        Room? room = RoomOf(connId);
        int? slot = room is null ? null : SlotOf(room, connId);
        if (room is null || slot is null || !room.Started || room.Ended) return;

        room.Ended = true;
        Broadcast(room, outputs, new NetMessage
        {
            Type = NetMsg.MatchEnd,
            WinnerSlot = 1 - slot.Value,
            Reason = "surrender",
            RoomCode = room.Code,
        });
    }

    private void HandleRematchRequest(int connId, List<RelayOutput> outputs)
    {
        Room? room = RoomOf(connId);
        int? slot = room is null ? null : SlotOf(room, connId);
        if (room is null || slot is null || !room.Started) return;
        if (!room.Ended && !room.Desynced) return;

        room.RematchRequested[slot.Value] = true;
        if (!room.RematchRequested[0] || !room.RematchRequested[1]) return;

        room.Started = false;
        room.Ended = false;
        room.Desynced = false;
        room.Paused = false;
        room.PauseBy = -1;
        room.DisconnectPause = false;
        room.DisconnectedSlot = -1;
        room.PauseRemainingTicks = 0;
        room.CurrentTick = 0;
        room.Seed = NextSeed();
        room.Ready = new[] { false, false };
        room.RematchRequested = new[] { false, false };
        room.PausesLeft = new[] { _options.PausesPerPlayer, _options.PausesPerPlayer };
        room.NextSequence = new[] { 0, 0 };
        room.Acks = new long[] { 0, 0 };
        room.Pending.Clear();
        room.Log.Clear();
        room.Hashes.Clear();
        BroadcastLobbyState(room, outputs, reason: "rematch");
    }

    private void HandleReconnect(int connId, HelloInfo hello, NetMessage message,
        List<RelayOutput> outputs)
    {
        string code = (message.RoomCode ?? string.Empty).Trim().ToUpperInvariant();
        if (code.Length == 0 || !_rooms.TryGetValue(code, out Room? room) ||
            message.Slot is not (0 or 1))
        {
            Error(connId, outputs, "room not found for reconnect");
            return;
        }
        int slot = message.Slot;
        if (room.Slots[slot] != -2)
        {
            Error(connId, outputs, "slot is not disconnected");
            return;
        }
        string wantedName = FirstNonEmpty(message.Name, hello.Name);
        if (wantedName.Length > 0 && room.Names[slot].Length > 0 &&
            !string.Equals(wantedName, room.Names[slot], StringComparison.OrdinalIgnoreCase))
        {
            Error(connId, outputs, "name does not match the disconnected slot");
            return;
        }
        if (_connectionRoom.ContainsKey(connId))
        {
            Error(connId, outputs, "already in a room");
            return;
        }

        room.Slots[slot] = connId;
        _connectionRoom[connId] = room.Code;
        room.Acks[slot] = room.CurrentTick;
        if (room.DisconnectPause && room.DisconnectedSlot == slot)
        {
            room.DisconnectPause = false;
            room.DisconnectedSlot = -1;
            room.PauseRemainingTicks = 0;
            if (room.PauseBy == slot)
            {
                room.Paused = false;
                room.PauseBy = -1;
            }
        }

        outputs.Add(new RelayOutput(connId, StartMessage(room, slot)));
        outputs.Add(new RelayOutput(connId, new NetMessage
        {
            Type = NetMsg.LogReplay,
            RoomCode = room.Code,
            Tick = room.CurrentTick,
            Commands = room.Log
                .OrderBy(c => c.Tick).ThenBy(c => c.Owner).ThenBy(c => c.Sequence)
                .Select(c => c.Clone())
                .ToList(),
        }));
        BroadcastPauseState(room, outputs);
    }

    // ------------------------------------------------------------ helpers

    private NetMessage StartMessage(Room room, int slot) => new()
    {
        Type = NetMsg.Start,
        RoomCode = room.Code,
        Slot = slot,
        Seed = room.Seed,
        CommandDelay = room.CommandDelay,
        GameVersion = room.GameVersion,
        BalanceHash = room.BalanceHash,
        MapHash = room.MapHash,
        MapKey = room.MapKey,
        PlayerNames = new List<string>(room.Names),
        PausesLeft = new List<int>(room.PausesLeft),
    };

    private void BroadcastLobbyState(Room room, List<RelayOutput> outputs, string reason = "")
    {
        foreach (int slot in new[] { 0, 1 })
        {
            int conn = room.Slots[slot];
            if (conn < 0) continue;
            outputs.Add(new RelayOutput(conn, new NetMessage
            {
                Type = NetMsg.LobbyState,
                RoomCode = room.Code,
                Slot = slot,
                Reason = reason,
                MapKey = room.MapKey,
                MapHash = room.MapHash,
                BalanceHash = room.BalanceHash,
                GameVersion = room.GameVersion,
                CommandDelay = room.CommandDelay,
                Started = room.Started,
                PlayerNames = new List<string>(room.Names),
                Ready = new List<int> { room.Ready[0] ? 1 : 0, room.Ready[1] ? 1 : 0 },
                PausesLeft = new List<int>(room.PausesLeft),
            }));
        }
    }

    private void BroadcastPauseState(Room room, List<RelayOutput> outputs, int seconds = 0)
    {
        Broadcast(room, outputs, new NetMessage
        {
            Type = NetMsg.PauseState,
            RoomCode = room.Code,
            Paused = room.Paused,
            PauseSlot = room.Paused ? room.PauseBy : -1,
            PauseSeconds = room.Paused
                ? (seconds > 0 ? seconds : room.PauseRemainingTicks / Math.Max(1, _options.TicksPerSecond))
                : 0,
            DisconnectedSlot = room.DisconnectedSlot,
            PausesLeft = new List<int>(room.PausesLeft),
        });
    }

    private Room? RoomOf(int connId) =>
        _connectionRoom.TryGetValue(connId, out string? code) &&
        _rooms.TryGetValue(code, out Room? room)
            ? room
            : null;

    private static int? SlotOf(Room room, int connId)
    {
        if (room.Slots[0] == connId) return 0;
        if (room.Slots[1] == connId) return 1;
        return null;
    }

    private static void Broadcast(Room room, List<RelayOutput> outputs, NetMessage message)
    {
        foreach (int slot in room.Slots)
        {
            if (slot >= 0)
                outputs.Add(new RelayOutput(slot, message));
        }
    }

    private void Drop(int connId, List<RelayOutput> outputs, string reason)
    {
        DroppedMessages++;
        Error(connId, outputs, reason);
    }

    private static void Error(int connId, List<RelayOutput> outputs, string text) =>
        outputs.Add(new RelayOutput(connId, new NetMessage
        {
            Type = NetMsg.Error,
            Message = text,
        }));

    private static bool MatchesRoom(HelloInfo hello, Room room, out string mismatch)
    {
        if (!string.Equals(hello.GameVersion, room.GameVersion, StringComparison.Ordinal))
        {
            mismatch = "game version mismatch";
            return false;
        }
        if (!string.Equals(hello.BalanceHash, room.BalanceHash, StringComparison.OrdinalIgnoreCase))
        {
            mismatch = "balance.json mismatch";
            return false;
        }
        mismatch = string.Empty;
        return true;
    }

    private static string FirstNonEmpty(string? a, string? b) =>
        !string.IsNullOrEmpty(a) ? a : b ?? string.Empty;

    private ulong NextSeed() =>
        _options.SeedFactory?.Invoke() ?? (ulong)Random.Shared.NextInt64();

    private string NewRoomCode()
    {
        for (int attempt = 0; attempt < 64; attempt++)
        {
            var chars = new char[4];
            for (int i = 0; i < chars.Length; i++)
                chars[i] = CodeAlphabet[Random.Shared.Next(CodeAlphabet.Length)];
            string code = new(chars);
            if (!_rooms.ContainsKey(code)) return code;
        }
        throw new InvalidOperationException("could not allocate a room code");
    }
}
