namespace BreadAndPowder.Protocol;

/// <summary>Wire message kinds for the lockstep relay (JSON, length-framed).</summary>
public static class NetMsg
{
    public const string Hello = "hello";
    public const string Welcome = "welcome";
    public const string CreateRoom = "create_room";
    public const string RoomCreated = "room_created";
    public const string JoinRoom = "join_room";
    public const string Start = "start";
    public const string Command = "command";
    public const string CommandAccepted = "command_accepted";
    public const string Tick = "tick";
    public const string Ack = "ack";
    public const string Ping = "ping";
    public const string Pong = "pong";
    public const string StateHash = "state_hash";
    public const string Desync = "desync";
    public const string Surrender = "surrender";
    public const string MatchEnd = "match_end";
    public const string Error = "error";
    public const string LobbyState = "lobby_state";
    public const string Ready = "ready";
    public const string SidePick = "side_pick";
    public const string SetMap = "set_map";
    public const string PauseRequest = "pause_request";
    public const string PauseState = "pause_state";
    public const string Reconnect = "reconnect";
    public const string LogReplay = "log_replay";
    public const string RematchRequest = "rematch_request";
}

/// <summary>
/// One relay message. Optional fields stay null/empty when unused so a single
/// DTO can carry every message kind; unknown fields are ignored.
/// Slot 0 is the west Player faction, slot 1 is the east Enemy faction.
/// </summary>
public sealed class NetMessage
{
    public string Type { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string GameVersion { get; set; } = string.Empty;
    public string BalanceHash { get; set; } = string.Empty;
    public string MapHash { get; set; } = string.Empty;
    public string MapKey { get; set; } = string.Empty;
    public string RoomCode { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public int Slot { get; set; } = -1;
    public int CommandDelay { get; set; }
    public ulong Seed { get; set; }
    public long Tick { get; set; }
    public ulong Hash { get; set; }
    public ulong HashA { get; set; }
    public ulong HashB { get; set; }
    public long ClientTimeMs { get; set; }
    public long ServerTimeMs { get; set; }
    public int WinnerSlot { get; set; } = -1;
    /// <summary>Lobby: 1 per slot when that player is ready.</summary>
    public List<int> Ready { get; set; } = new();
    /// <summary>Pause state: whether the room is paused, and by which slot.</summary>
    public bool Paused { get; set; }
    public int PauseSlot { get; set; } = -1;
    public int PauseSeconds { get; set; }
    /// <summary>Remaining voluntary pauses per slot (lobby/pause messages).</summary>
    public List<int> PausesLeft { get; set; } = new();
    /// <summary>Slot that disconnected (pause_state), or -1.</summary>
    public int DisconnectedSlot { get; set; } = -1;
    /// <summary>Lobby state: whether the match has started.</summary>
    public bool Started { get; set; }
    public List<string> PlayerNames { get; set; } = new();
    public List<GameCommand> Commands { get; set; } = new();
    public GameCommand? Command { get; set; }

    public static NetMessage Hello(string name, string gameVersion, string balanceHash,
        string mapHash, string mapKey) => new()
    {
        Type = NetMsg.Hello,
        Name = name,
        GameVersion = gameVersion,
        BalanceHash = balanceHash,
        MapHash = mapHash,
        MapKey = mapKey,
    };

    public static NetMessage Of(string type) => new() { Type = type };
}
