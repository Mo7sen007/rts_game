using BreadAndPowder.Protocol;
using System.Collections.Generic;
using System.Linq;

namespace BreadAndPowder.Sim;

/// <summary>
/// Typed constructors for the primitive command envelope. All mutating game
/// actions are expressed here so UI, AI, network and replay share one path.
/// </summary>
public static class Commands
{
    private static int[] Ids(IEnumerable<int> ids) => ids.Distinct().ToArray();
    private static HexDto H(Hex hex) => new(hex.Q, hex.R);
    private static HexDto[] Hs(IEnumerable<Hex> hexes) => hexes.Select(H).ToArray();

    public static GameCommand GroupMove(
        Faction owner, IEnumerable<int> squadIds, Hex target, SquadMoveMode mode) => new()
    {
        Kind = (int)CommandKind.GroupMove,
        Owner = (int)owner,
        Ids = Ids(squadIds),
        Hexes = new[] { H(target) },
        Values = new[] { (int)mode },
    };

    public static GameCommand FocusSquad(Faction owner, IEnumerable<int> squadIds, int targetSquadId) => new()
    {
        Kind = (int)CommandKind.FocusSquad,
        Owner = (int)owner,
        Ids = Ids(squadIds),
        Values = new[] { targetSquadId },
    };

    public static GameCommand AttackBuilding(Faction owner, IEnumerable<int> squadIds, int buildingId) => new()
    {
        Kind = (int)CommandKind.AttackBuilding,
        Owner = (int)owner,
        Ids = Ids(squadIds),
        Values = new[] { buildingId },
    };

    public static GameCommand Retreat(Faction owner, IEnumerable<int> squadIds) => new()
    {
        Kind = (int)CommandKind.Retreat,
        Owner = (int)owner,
        Ids = Ids(squadIds),
    };

    public static GameCommand CombineSquads(Faction owner, IEnumerable<int> squadIds) => new()
    {
        Kind = (int)CommandKind.CombineSquads,
        Owner = (int)owner,
        Ids = Ids(squadIds),
    };

    public static GameCommand SplitSquads(Faction owner, IEnumerable<int> squadIds) => new()
    {
        Kind = (int)CommandKind.SplitSquads,
        Owner = (int)owner,
        Ids = Ids(squadIds),
    };

    public static GameCommand DestroyRoad(Faction owner, HexEdge edge) => new()
    {
        Kind = (int)CommandKind.DestroyRoad,
        Owner = (int)owner,
        Hexes = new[] { H(edge.A), H(edge.B) },
    };

    public static GameCommand GuardRoad(Faction owner, IEnumerable<int> squadIds, HexEdge edge) => new()
    {
        Kind = (int)CommandKind.GuardRoad,
        Owner = (int)owner,
        Ids = Ids(squadIds),
        Hexes = new[] { H(edge.A), H(edge.B) },
    };

    public static GameCommand SetRally(Faction owner, int townId, Hex? target) => new()
    {
        Kind = (int)CommandKind.SetRally,
        Owner = (int)owner,
        Values = new[] { townId, target is null ? 0 : 1 },
        Hexes = target is { } hex ? new[] { H(hex) } : System.Array.Empty<HexDto>(),
    };

    public static GameCommand Recruit(Faction owner, int townId, SquadType type) => new()
    {
        Kind = (int)CommandKind.Recruit,
        Owner = (int)owner,
        Values = new[] { townId, (int)type },
    };

    public static GameCommand CancelRecruit(Faction owner, int townId) => new()
    {
        Kind = (int)CommandKind.CancelRecruit,
        Owner = (int)owner,
        Values = new[] { townId },
    };

    public static GameCommand Upgrade(Faction owner, int buildingId) => new()
    {
        Kind = (int)CommandKind.Upgrade,
        Owner = (int)owner,
        Values = new[] { buildingId },
    };

    public static GameCommand BuyWagon(Faction owner) => new()
    {
        Kind = (int)CommandKind.BuyWagon,
        Owner = (int)owner,
    };

    public static GameCommand PlaceBuilding(Faction owner, string key, Hex target) => new()
    {
        Kind = (int)CommandKind.PlaceBuilding,
        Owner = (int)owner,
        Key = key,
        Hexes = new[] { H(target) },
    };

    public static GameCommand PlaceExtractor(Faction owner, string key, Hex target) => new()
    {
        Kind = (int)CommandKind.PlaceExtractor,
        Owner = (int)owner,
        Key = key,
        Hexes = new[] { H(target) },
    };

    public static GameCommand BuildRoad(Faction owner, IReadOnlyList<Hex> path) => new()
    {
        Kind = (int)CommandKind.BuildRoad,
        Owner = (int)owner,
        Hexes = Hs(path),
    };

    public static GameCommand CreateShipment(
        Faction owner,
        RouteEndpoint source,
        int destinationId,
        int wagons,
        ShipmentPriority priority,
        CutPolicy cutPolicy,
        IReadOnlyList<Hex> waypoints) => new()
    {
        Kind = (int)CommandKind.CreateShipment,
        Owner = (int)owner,
        Values = new[]
        {
            source.IsExtractor ? 1 : 0,
            source.IsExtractor ? source.ExtractorId : source.BuildingId,
            destinationId,
            wagons,
            (int)priority,
            (int)cutPolicy,
        },
        Hexes = Hs(waypoints),
    };

    public static GameCommand UpdateShipment(
        Faction owner,
        int shipmentId,
        int wagons,
        ShipmentPriority priority,
        CutPolicy cutPolicy,
        IReadOnlyList<Hex> waypoints) => new()
    {
        Kind = (int)CommandKind.UpdateShipment,
        Owner = (int)owner,
        Values = new[] { shipmentId, wagons, (int)priority, (int)cutPolicy },
        Hexes = Hs(waypoints),
    };

    public static GameCommand PauseShipment(Faction owner, int shipmentId, bool paused) => new()
    {
        Kind = (int)CommandKind.PauseShipment,
        Owner = (int)owner,
        Values = new[] { shipmentId, paused ? 1 : 0 },
    };

    public static GameCommand DeleteShipment(Faction owner, int shipmentId) => new()
    {
        Kind = (int)CommandKind.DeleteShipment,
        Owner = (int)owner,
        Values = new[] { shipmentId },
    };

    public static GameCommand DropRequest(Faction owner, int sourceBuildingId, Hex target) => new()
    {
        Kind = (int)CommandKind.DropRequest,
        Owner = (int)owner,
        Values = new[] { sourceBuildingId },
        Hexes = new[] { H(target) },
    };
}
