namespace BreadAndPowder.Sim;

public enum SimEventKind
{
    WagonDestroyed,
    SquadHungry,
    SquadStarving,
    SquadDied,
    DropArrived,
    DropAccepted,
    DropReturned,
    DropWagonDestroyed,
    CampStarted,
    CampCompleted,
    UpgradeStarted,
    UpgradeCompleted,
    RoadDestroyed,
    RoadCompleted,
    BattleStarted,
    SquadRouted,
    BuildingDestroyed,
    BuildingCaptured,
    RoadCaptured,
    RecruitQueued,
    RecruitCompleted,
    RecruitCancelled,
    ExtractorCompleted,
    ExtractorDepleted,
    MatchWon,
}

public sealed record SimEvent(
    long Tick,
    SimEventKind Kind,
    Faction Faction,
    string Subject,
    Hex Position);
