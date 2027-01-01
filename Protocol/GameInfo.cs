namespace BreadAndPowder.Protocol;

public static class GameInfo
{
    /// <summary>Bumped whenever command/replay or simulation behaviour changes.</summary>
    public const string Version = "0.5.0-lockstep-stage2";

    public const int ReplayHashIntervalTicks = 50;
    public const int DefaultCommandDelayTicks = 3;
}
