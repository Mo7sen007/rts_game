namespace BreadAndPowder.Protocol;

public static class GameInfo
{
    /// <summary>Bumped whenever protocol, command/replay or simulation behaviour changes.</summary>
    public const string Version = "0.6.4";

    public const int ReplayHashIntervalTicks = 50;
    public const int DefaultCommandDelayTicks = 3;
}
