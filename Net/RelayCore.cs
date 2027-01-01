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
            command.Kind > (int)CommandKind.DropRequest) return false;
        if (command.Ids is null || command.Ids.Length > NetLimits.MaxIdsPerCommand) return false;
        if (command.Values is null || command.Values.Length > NetLimits.MaxValuesPerCommand) return false;
        if (command.Hexes is null || command.Hexes.Length > NetLimits.MaxHexesPerCommand) return false;
        if (command.Key is null || command.Key.Length > NetLimits.MaxKeyLength) return false;
        return true;
    }
}

/// <summary>
/// Pure lockstep relay logic: rooms, command ordering/scheduling, tick
/// broadcast, ack pacing and state-hash comparison. It never runs the
/// simulation and performs no I/O, so tests can drive it in process.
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
        public int[] Slots = { -1, -1 };
        public string[] Names = { string.Empty, string.Empty };
        public bool Started;
        public bool Ended;
        public bool Desynced;
        public long CurrentTick;
        public int[] NextSequence = { 0, 0 };
        public long[] Acks = { 0, 0 };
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

    public int DroppedMessages { get; private set; }
    public int RoomCount => _rooms.Count;
    public List<DesyncInfo> Desyncs { get; } = new();

    public RelayServerCore(RelayOptions? options = null, Func<long>? clockMs = null)
    {
        _options = options ?? new RelayOptions();
        _clockMs = clockMs ?? (() => Environment.TickCount64);
    }

    /// <returns>New connection id, or -1 when the connection cap is reached.</returns>
    public int RegisterConnection()
    {
        if (_hellos.Count >= _options.MaxConnections) return -1;
        int id = ++_nextConnectionId;
        _hellos[id] = new HelloInfo();
        return id;
    }

    public IReadOnlyList<RelayOutput> Handle(int connectionId, NetMessage message)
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
            case NetMsg.Surrender:
                HandleSurrender(connectionId, outputs);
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
        var outputs = new List<RelayOutput>();
        foreach (Room room in _rooms.Values.OrderBy(r => r.Code, StringComparer.Ordinal))
        {
            if (!room.Started || room.Ended || room.Desynced) continue;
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
        var outputs = new List<RelayOutput>();
        _hellos.Remove(connectionId);

        if (!_connectionRoom.TryGetValue(connectionId, out string? code))
            return outputs;
        _connectionRoom.Remove(connectionId);
        if (!_rooms.TryGetValue(code, out Room? room))
            return outputs;

        int slot = SlotOf(room, connectionId) ?? -1;
        bool wasLive = room.Started && !room.Ended && !room.Desynced;
        _rooms.Remove(code);
        if (wasLive && slot >= 0)
        {
            int other = room.Slots[1 - slot];
            if (other >= 0)
            {
                outputs.Add(new RelayOutput(other, new NetMessage
                {
                    Type = NetMsg.MatchEnd,
                    WinnerSlot = 1 - slot,
                    Reason = "disconnect",
                    RoomCode = room.Code,
                }));
            }
        }
        return outputs;
    }

    /// <summary>Stamped command log for a room (used by reconnect in Stage 3).</summary>
    public IReadOnlyList<GameCommand> CommandLog(string roomCode)
    {
        if (!_rooms.TryGetValue(roomCode, out Room? room))
            return Array.Empty<GameCommand>();
        return room.Log
            .OrderBy(c => c.Tick).ThenBy(c => c.Owner).ThenBy(c => c.Sequence)
            .Select(c => c.Clone())
            .ToList();
    }

    public bool RoomExists(string roomCode) => _rooms.ContainsKey(roomCode);

    public ulong? RoomSeed(string roomCode) =>
        _rooms.TryGetValue(roomCode, out Room? room) ? room.Seed : null;

    // ------------------------------------------------------------ handlers

    private void HandleHello(int connId, HelloInfo hello, NetMessage message,
        List<RelayOutput> outputs)
    {
        string name = (message.Name ?? string.Empty).Trim();
        if (name.Length == 0 || name.Length > NetLimits.MaxNameLength ||
            string.IsNullOrEmpty(message.GameVersion) ||
            string.IsNullOrEmpty(message.BalanceHash) ||
            string.IsNullOrEmpty(message.MapHash) ||
            string.IsNullOrEmpty(message.MapKey))
        {
            Drop(connId, outputs, "hello requires name, version, balance hash, map hash and map key");
            return;
        }

        hello.Name = name;
        hello.GameVersion = message.GameVersion;
        hello.BalanceHash = message.BalanceHash;
        hello.MapHash = message.MapHash;
        hello.MapKey = message.MapKey;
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
        if (!MatchesHello(hello, message))
        {
            Error(connId, outputs, "version/balance/map mismatch with hello");
            return;
        }

        string code = NewRoomCode();
        var room = new Room
        {
            Code = code,
            GameVersion = hello.GameVersion,
            BalanceHash = hello.BalanceHash,
            MapHash = hello.MapHash,
            MapKey = hello.MapKey,
            Seed = message.Seed,
            CommandDelay = Math.Clamp(
                message.CommandDelay != 0 ? message.CommandDelay : _options.CommandDelayTicks,
                0, 20),
            Slots = new[] { connId, -1 },
            Names = new[] { hello.Name, string.Empty },
        };
        _rooms[code] = room;
        _connectionRoom[connId] = code;
        outputs.Add(new RelayOutput(connId, new NetMessage
        {
            Type = NetMsg.RoomCreated,
            RoomCode = code,
            Slot = 0,
        }));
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
        if (room.Slots[1] >= 0)
        {
            Error(connId, outputs, "room is full");
            return;
        }
        if (!MatchesRoom(hello, room, out string mismatch))
        {
            Error(connId, outputs, mismatch);
            return;
        }

        room.Slots[1] = connId;
        room.Names[1] = hello.Name;
        room.Started = true;
        _connectionRoom[connId] = room.Code;

        foreach (int slot in new[] { 0, 1 })
        {
            outputs.Add(new RelayOutput(room.Slots[slot], new NetMessage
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
            }));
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

    // ------------------------------------------------------------ helpers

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

    private static bool MatchesHello(HelloInfo hello, NetMessage message) =>
        NonEmptyEquals(hello.GameVersion, message.GameVersion) &&
        NonEmptyEquals(hello.BalanceHash, message.BalanceHash) &&
        NonEmptyEquals(hello.MapHash, message.MapHash) &&
        NonEmptyEquals(hello.MapKey, message.MapKey);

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
        if (!string.Equals(hello.MapHash, room.MapHash, StringComparison.OrdinalIgnoreCase))
        {
            mismatch = "map mismatch";
            return false;
        }
        mismatch = string.Empty;
        return true;
    }

    private static bool NonEmptyEquals(string a, string b) =>
        !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) &&
        string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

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
