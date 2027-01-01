namespace BreadAndPowder.Protocol;

/// <summary>
/// Every player action that can change the simulation. A command is an intent:
/// the simulation validates and may reject it when it is applied.
/// </summary>
public enum CommandKind
{
    None = 0,
    GroupMove = 1,
    FocusSquad = 2,
    AttackBuilding = 3,
    Retreat = 4,
    GuardRoad = 5,
    SetRally = 6,
    Recruit = 7,
    CancelRecruit = 8,
    Upgrade = 9,
    BuyWagon = 10,
    PlaceBuilding = 11,
    PlaceExtractor = 12,
    BuildRoad = 13,
    CreateShipment = 14,
    UpdateShipment = 15,
    PauseShipment = 16,
    DeleteShipment = 17,
    DropRequest = 18,
    CombineSquads = 19,
    SplitSquads = 20,
    DestroyRoad = 21,
}

/// <summary>Plain axial coordinate used on the wire; the sim's Hex is internal.</summary>
public readonly record struct HexDto(int Q, int R)
{
    public override string ToString() => $"({Q},{R})";
}

/// <summary>
/// Stable, bounded command envelope. The server only stamps owner/tick/sequence
/// and relays this object; it never interprets the payload.
///
/// Values/Ids/Hexes meaning per kind:
/// - GroupMove: Ids = squad ids, Hexes = [target], Values = [mode]
/// - FocusSquad: Ids = squad ids, Values = [target squad id]
/// - AttackBuilding: Ids = squad ids, Values = [building id]
/// - Retreat: Ids = squad ids
/// - GuardRoad: Ids = squad ids, Hexes = [edge A, edge B]
/// - SetRally: Values = [town id, hasHex], Hexes = [hex] when hasHex != 0
/// - Recruit: Values = [town id, squad type]
/// - CancelRecruit: Values = [town id]
/// - Upgrade: Values = [building id]
/// - BuyWagon: no payload
/// - PlaceBuilding: Key = building key, Hexes = [target]
/// - PlaceExtractor: Key = extractor key, Hexes = [target]
/// - BuildRoad: Hexes = ordered road path
/// - CreateShipment: Values = [sourceIsExtractor, sourceId, destinationId,
///   wagons, priority, cutPolicy], Hexes = waypoints
/// - UpdateShipment: Values = [shipment id, wagons, priority, cutPolicy],
///   Hexes = waypoints
/// - PauseShipment: Values = [shipment id, paused]
/// - DeleteShipment: Values = [shipment id]
/// - DropRequest: Values = [source building id], Hexes = [target]
/// - CombineSquads: Ids = squad ids to combine into one moving group
/// - SplitSquads: Ids = squad ids whose combined groups should be split
/// - DestroyRoad: Hexes = [edge A, edge B] of an active dynamic road
/// </summary>
public sealed class GameCommand
{
    public int Kind { get; set; }
    public int Owner { get; set; }
    public int Sequence { get; set; }
    public long Tick { get; set; }
    public int[] Ids { get; set; } = Array.Empty<int>();
    public int[] Values { get; set; } = Array.Empty<int>();
    public HexDto[] Hexes { get; set; } = Array.Empty<HexDto>();
    public string Key { get; set; } = string.Empty;

    public CommandKind KindValue => (CommandKind)Kind;

    public GameCommand Clone() => new()
    {
        Kind = Kind,
        Owner = Owner,
        Sequence = Sequence,
        Tick = Tick,
        Ids = (int[])Ids.Clone(),
        Values = (int[])Values.Clone(),
        Hexes = (HexDto[])Hexes.Clone(),
        Key = Key,
    };

    public override string ToString() =>
        $"{KindValue} owner={Owner} seq={Sequence} tick={Tick}" +
        (Ids.Length > 0 ? $" ids=[{string.Join(',', Ids)}]" : string.Empty) +
        (Values.Length > 0 ? $" values=[{string.Join(',', Values)}]" : string.Empty) +
        (Hexes.Length > 0 ? $" hexes=[{string.Join(',', Hexes)}]" : string.Empty) +
        (Key.Length > 0 ? $" key={Key}" : string.Empty);
}

public sealed class ReplayPlayer
{
    public string Name { get; set; } = string.Empty;
    public int Side { get; set; }
    public int Slot { get; set; }
    public bool IsLocal { get; set; }
}

public sealed class ReplayCommand
{
    public long Tick { get; set; }
    public int Owner { get; set; }
    public int Sequence { get; set; }
    public GameCommand Command { get; set; } = new();
}

public sealed class ReplayHash
{
    public long Tick { get; set; }
    public ulong Hash { get; set; }
}

/// <summary>
/// Versioned replay file: config + commands + periodic hashes. Replaying only
/// needs the same sim/map/balance and these commands; AI is never re-run.
/// </summary>
public sealed class ReplayFile
{
    public const int CurrentFormatVersion = 1;

    public int FormatVersion { get; set; } = CurrentFormatVersion;
    public string GameVersion { get; set; } = string.Empty;
    public string MapKey { get; set; } = string.Empty;
    public string MapHash { get; set; } = string.Empty;
    public string BalanceHash { get; set; } = string.Empty;
    public ulong Seed { get; set; }
    public int CommandDelay { get; set; }
    public long StartedTick { get; set; }
    public long EndedTick { get; set; }
    public string Result { get; set; } = string.Empty;
    public List<ReplayPlayer> Players { get; set; } = new();
    public List<ReplayCommand> Commands { get; set; } = new();
    public List<ReplayHash> Hashes { get; set; } = new();
}
