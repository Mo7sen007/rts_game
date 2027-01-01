namespace BreadAndPowder.Sim;

public enum AlertKind
{
    RoadDestroyed,
    ShipmentBlocked,
    StockLow,
    ArmyHungry,
    BattleStarted,
    SquadRouted,
    BuildingDestroyed,
    BuildingCaptured,
    RoadCaptured,
}

/// <summary>A player-facing alert. The UI shows the latest and can jump to its hex.</summary>
public sealed record Alert(int Id, long Tick, AlertKind Kind, Faction Faction, string Text, Hex Position);
