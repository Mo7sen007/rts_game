namespace BreadAndPowder.Protocol;

public static class GameInfo
{
    /// <summary>Bumped whenever command/replay or simulation behaviour changes.</summary>
    public const string Version = "0.6.0";

    public const int ReplayHashIntervalTicks = 50;
    public const int DefaultCommandDelayTicks = 3;
}
