using BreadAndPowder.Protocol;
using BreadAndPowder.Sim;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace BreadAndPowder.Tests;

public sealed class LockstepTests
{
    private static Hex H(int col, int row) => Hex.FromOddROffset(col, row);

    private static Simulation ArmySim()
    {
        return TestData.MakeSimulation(
            new[] { new string('G', 20) },
            typedSquads: new[] { ("Guard", 2, 0, "pikeman") });
    }

    [Fact]
    public void Command_IsQueuedUntilTheNextTick()
    {
        Simulation sim = ArmySim();
        Squad squad = sim.Squads.Single(s => s.Name == "Guard");

        sim.SubmitCommand(Commands.GroupMove(
            Faction.Player, new[] { squad.Id }, H(10, 0), SquadMoveMode.Move));

        Assert.Empty(squad.Path);
        Assert.Equal(0, squad.StepProgress);

        sim.Step();

        Assert.NotEmpty(squad.Path);
        Assert.Equal(SquadMoveMode.Move, squad.MoveMode);
        Assert.Single(sim.AppliedCommandsThisTick);
    }

    [Fact]
    public void Commands_ApplyInOwnerThenSequenceOrder()
    {
        Simulation sim = ArmySim();
        Squad squad = sim.Squads.Single(s => s.Name == "Guard");

        GameCommand later = Commands.GroupMove(
            Faction.Player, new[] { squad.Id }, H(8, 0), SquadMoveMode.Move);
        later.Sequence = 9;
        GameCommand earlier = Commands.GroupMove(
            Faction.Player, new[] { squad.Id }, H(4, 0), SquadMoveMode.Move);
        earlier.Sequence = 3;
        sim.ScheduleCommandAt(1, later);
        sim.ScheduleCommandAt(1, earlier);

        sim.Step();

        Assert.Equal(new[] { 3, 9 }, sim.AppliedCommandsThisTick.Select(c => c.Sequence));
        Assert.Equal(H(8, 0), squad.Path[^1]); // the higher sequence wins
    }

    [Fact]
    public void SameCommands_ProduceTheSameHashesEveryTick()
    {
        Simulation first = ArmySim();
        Simulation second = ArmySim();
        Squad a = first.Squads.Single(s => s.Name == "Guard");
        Squad b = second.Squads.Single(s => s.Name == "Guard");

        for (int tick = 1; tick <= 120; tick++)
        {
            if (tick == 1 || tick == 40)
            {
                var commandA = Commands.GroupMove(
                    Faction.Player, new[] { a.Id }, H(15, 0), SquadMoveMode.AttackMove);
                var commandB = Commands.GroupMove(
                    Faction.Player, new[] { b.Id }, H(15, 0), SquadMoveMode.AttackMove);
                commandA.Sequence = tick;
                commandB.Sequence = tick;
                first.ScheduleCommandAt(tick, commandA);
                second.ScheduleCommandAt(tick, commandB);
            }

            first.Step();
            second.Step();
            Assert.Equal(first.ComputeStateHash(), second.ComputeStateHash());
        }
    }

    [Fact]
    public void Replay_RebuildsAnAiMatchWithHashes()
    {
        var rows = new[] { new string('G', 20), new string('G', 20) };
        var sites = new[]
        {
            new TestSite("town", "enemy", "Enemy Town", 0, 0),
            new TestSite("farm", "enemy", "Enemy Farm", 3, 0),
        };
        var sim = TestData.MakeSimulation(rows, sites: sites);
        sim.RegisterAiController(new AiController(Faction.Enemy, AiProfile.Builder, 4242));
        var recorder = new MatchRecorder(
            sim, GameInfo.Version, "test", "map", "balance", sim.Seed);

        for (int i = 0; i < 600; i++)
        {
            sim.Step();
            recorder.CaptureTick();
        }

        string? keepPath = Environment.GetEnvironmentVariable("BP_REPLAY_OUT");
        string path = keepPath ?? Path.Combine(
            Path.GetTempPath(), $"bp-replay-{Guid.NewGuid():N}.json");
        recorder.Save(path, "test");
        ReplayFile saved = ReplayCodec.Load(path);
        ReplayVerifyResult result = ReplayVerifier.Verify(saved, TestData.Balance, sim.Map);
        if (keepPath is null) File.Delete(path);

        Assert.True(result.Success, $"{result.Message} at {result.Tick}");
        Assert.True(saved.Commands.Count > 0);
        Assert.True(saved.Hashes.Count > 1);
    }

    [Fact]
    public void Replay_DetectsAHashMismatch()
    {
        Simulation sim = ArmySim();
        var recorder = new MatchRecorder(
            sim, GameInfo.Version, "test", "map", "balance", sim.Seed);
        for (int i = 0; i < 60; i++)
        {
            sim.Step();
            recorder.CaptureTick();
        }

        ReplayFile replay = recorder.Replay;
        replay.EndedTick = sim.TickCount;
        replay.Hashes[^1].Hash ^= 0x1UL;
        ReplayVerifyResult result = ReplayVerifier.Verify(replay, TestData.Balance, sim.Map);

        Assert.False(result.Success);
        Assert.Equal("state hash mismatch", result.Message);
    }

    [Fact]
    public void Ai_IsDeterministicAcrossRoadInsertionOrder()
    {
        var rows = new[] { new string('G', 20), new string('G', 20) };
        var roads = new List<List<int[]>>
        {
            new() { new[] { 1, 0 }, new[] { 2, 0 }, new[] { 3, 0 } },
            new() { new[] { 3, 1 }, new[] { 4, 1 }, new[] { 5, 1 } },
        };
        var reversed = new List<List<int[]>>(roads);
        reversed.Reverse();

        var sites = new[] { new TestSite("town", "enemy", "Enemy Town", 0, 0) };
        var first = TestData.MakeSimulation(rows, roads: roads, sites: sites);
        var second = TestData.MakeSimulation(rows, roads: reversed, sites: sites);
        first.RegisterAiController(new AiController(Faction.Enemy, AiProfile.Builder, 777));
        second.RegisterAiController(new AiController(Faction.Enemy, AiProfile.Builder, 777));

        for (int tick = 1; tick <= 500; tick++)
        {
            first.Step();
            second.Step();
            if (tick % 50 == 0)
                Assert.Equal(first.ComputeStateHash(), second.ComputeStateHash());
        }
    }

    [Fact]
    public void HexLine_IsAdjacentAndEndpointExact()
    {
        foreach ((Hex from, Hex to) in new[]
                 {
                     (H(0, 0), H(10, 0)),
                     (H(0, 0), H(0, 10)),
                     (H(2, 2), H(17, 9)),
                     (H(17, 9), H(2, 2)),
                 })
        {
            List<Hex> line = Hex.Line(from, to);
            Assert.Equal(from, line[0]);
            Assert.Equal(to, line[^1]);
            for (int i = 1; i < line.Count; i++)
                Assert.Equal(1, line[i - 1].DistanceTo(line[i]));
        }
    }

    [Fact]
    public void BuildingCommand_AppliesOnTheNextTick()
    {
        Simulation sim = ArmySim();
        int before = sim.GetEconomy(Faction.Player).Timber;
        sim.SubmitCommand(Commands.PlaceBuilding(Faction.Player, "depot", H(6, 0)));

        Assert.DoesNotContain(sim.Buildings, b => b.Def.Key == "depot");
        sim.Step();

        Assert.Contains(sim.Buildings, b => b.Def.Key == "depot");
        Assert.True(sim.GetEconomy(Faction.Player).Timber < before);
    }

    [Fact]
    public void DesyncReport_ContainsSeedCommandsAndBothHashes()
    {
        Simulation sim = ArmySim();
        var recorder = new MatchRecorder(
            sim, GameInfo.Version, "test", "map", "balance", sim.Seed);
        sim.SubmitCommand(Commands.GroupMove(
            Faction.Player, new[] { sim.Squads.Single().Id }, H(10, 0), SquadMoveMode.Move));
        sim.Step();
        recorder.CaptureTick();

        string path = Path.Combine(Path.GetTempPath(), $"bp-desync-{Guid.NewGuid():N}.json");
        DesyncReport.Save(path, recorder.Replay, 50, 0x1111UL, 0x2222UL, "test mismatch");
        DesyncFile file = ProtocolJson.Deserialize<DesyncFile>(File.ReadAllText(path))!;
        File.Delete(path);

        Assert.Equal(50, file.Tick);
        Assert.Equal(0x1111UL, file.LocalHash);
        Assert.Equal(0x2222UL, file.RemoteHash);
        Assert.Equal(sim.Seed, file.Replay.Seed);
        Assert.NotEmpty(file.Replay.Commands);
    }
}
