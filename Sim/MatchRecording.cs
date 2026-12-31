using BreadAndPowder.Protocol;

namespace BreadAndPowder.Sim;

/// <summary>
/// Captures a match as commands plus periodic state hashes. Commands include AI
/// actions, so playback never needs to re-run the AI.
/// </summary>
public sealed class MatchRecorder
{
    private readonly Simulation _sim;
    private long _lastCapturedTick = -1;

    public ReplayFile Replay { get; }

    public MatchRecorder(
        Simulation sim,
        string gameVersion,
        string mapKey,
        string mapHash,
        string balanceHash,
        ulong seed,
        int commandDelay = 0,
        IEnumerable<ReplayPlayer>? players = null)
    {
        _sim = sim;
        Replay = new ReplayFile
        {
            GameVersion = gameVersion,
            MapKey = mapKey,
            MapHash = mapHash,
            BalanceHash = balanceHash,
            Seed = seed,
            CommandDelay = commandDelay,
            StartedTick = sim.TickCount,
        };
        if (players is not null)
            Replay.Players.AddRange(players);
        RecordHash();
    }

    /// <summary>Call once after every simulation tick.</summary>
    public void CaptureTick()
    {
        if (_sim.TickCount == _lastCapturedTick) return;
        _lastCapturedTick = _sim.TickCount;

        foreach (GameCommand command in _sim.AppliedCommandsThisTick)
        {
            Replay.Commands.Add(new ReplayCommand
            {
                Tick = _sim.TickCount,
                Owner = command.Owner,
                Sequence = command.Sequence,
                Command = command.Clone(),
            });
        }

        if (_sim.TickCount % GameInfo.ReplayHashIntervalTicks == 0)
            RecordHash();
    }

    public void RecordHash()
    {
        Replay.Hashes.Add(new ReplayHash
        {
            Tick = _sim.TickCount,
            Hash = _sim.ComputeStateHash(),
        });
    }

    public void Save(string path, string result)
    {
        Replay.EndedTick = _sim.TickCount;
        Replay.Result = result;
        ReplayCodec.Save(path, Replay);
    }
}

public sealed record ReplayVerifyResult(
    bool Success,
    long Tick,
    ulong ExpectedHash,
    ulong ActualHash,
    string Message);

public static class ReplayVerifier
{
    /// <summary>
    /// Rebuilds a replay from tick 0 with recorded commands and checks every
    /// recorded hash. Does not run the AI.
    /// </summary>
    public static ReplayVerifyResult Verify(ReplayFile replay, Balance balance, HexMap map)
    {
        if (replay.FormatVersion != ReplayFile.CurrentFormatVersion)
            return Fail(0, 0, 0, "unsupported replay format");

        var sim = new Simulation(balance, map, replay.Seed);
        foreach (ReplayCommand entry in replay.Commands.OrderBy(c => c.Tick)
                     .ThenBy(c => c.Owner).ThenBy(c => c.Sequence))
        {
            sim.ScheduleCommandAt(entry.Tick, entry.Command);
        }

        var hashes = replay.Hashes
            .GroupBy(h => h.Tick)
            .ToDictionary(g => g.Key, g => g.Last().Hash);
        if (hashes.TryGetValue(0, out ulong initial) && sim.ComputeStateHash() != initial)
            return Fail(0, initial, sim.ComputeStateHash(), "initial state hash mismatch");

        long target = Math.Max(replay.EndedTick,
            replay.Commands.Count == 0 ? 0 : replay.Commands.Max(c => c.Tick));
        for (long tick = 1; tick <= target; tick++)
        {
            sim.Step();
            if (hashes.TryGetValue(sim.TickCount, out ulong expected))
            {
                ulong actual = sim.ComputeStateHash();
                if (actual != expected)
                    return Fail(sim.TickCount, expected, actual, "state hash mismatch");
            }
        }

        return new ReplayVerifyResult(true, sim.TickCount, 0, sim.ComputeStateHash(), "ok");
    }

    public static ReplayVerifyResult VerifyFile(
        string path, Balance balance, HexMap map)
    {
        ReplayFile replay = ReplayCodec.Load(path);
        return Verify(replay, balance, map);
    }

    private static ReplayVerifyResult Fail(
        long tick, ulong expected, ulong actual, string message) =>
        new(false, tick, expected, actual, message);
}
