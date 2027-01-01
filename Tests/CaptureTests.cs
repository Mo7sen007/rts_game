using BreadAndPowder.Sim;
using System;
using System.Linq;
using Xunit;

namespace BreadAndPowder.Tests;

public sealed class CaptureTests
{
    private static Hex H(int col, int row) => Hex.FromOddROffset(col, row);

    private static void StepUntil(Simulation sim, Func<bool> condition, int maxTicks = 2000)
    {
        for (int i = 0; i < maxTicks && !condition(); i++)
            sim.Step();
        Assert.True(condition(), "condition was not reached in time");
    }

    [Fact]
    public void Capture_BuildingOccupiedByAttackersFallsAfterSixtySecondsAndCapitalCaptureWins()
    {
        var sim = TestData.MakeSimulation(
            new[] { new string('G', 8), new string('G', 8), new string('G', 8) },
            typedSquads: new[] { ("Blue", 3, 1, "pikeman") },
            sites: new[] { new TestSite("town", "enemy", "Enemy Capital", 4, 1) });

        Squad attacker = sim.Squads.Single(s => s.Owner == Faction.Player);
        Building capital = sim.Buildings.Single(b => b.Owner == Faction.Enemy);

        Assert.True(sim.IssueGroupMove(new[] { attacker.Id }, capital.Position, Faction.Player));
        StepUntil(sim, () => attacker.Position == capital.Position, 100);

        // The capital is occupied and the capture timer has started.
        Assert.True(sim.CaptureProgressTicks(Faction.Enemy) > 0);
        while (sim.CaptureProgressTicks(Faction.Enemy) < sim.Balance.Ai.CaptureTicks - 1)
            sim.Step();
        Assert.Null(sim.Winner);
        Assert.Equal(sim.Balance.Ai.CaptureTicks - 1, sim.CaptureProgressTicks(Faction.Enemy));

        sim.Step();
        Assert.Equal(Faction.Player, sim.Winner);
        Assert.Equal(Faction.Player, capital.Owner);
        Assert.Contains(sim.Events, e => e.Kind == SimEventKind.MatchWon);
        Assert.Contains(sim.Events, e => e.Kind == SimEventKind.BuildingCaptured);
    }

    [Fact]
    public void Capture_NonCapitalBuildingChangesOwnerAfterSixtySeconds()
    {
        var sim = TestData.MakeSimulation(
            new[] { new string('G', 10), new string('G', 10), new string('G', 10) },
            typedSquads: new[] { ("Blue", 3, 1, "pikeman") });

        sim.GetEconomy(Faction.Enemy).AddTimber(200);
        Assert.True(sim.TryPlaceBuilding("depot", H(6, 1), Faction.Enemy, out Building? depot, out _));
        for (int i = 0; i < depot!.Def.BuildTicks; i++) sim.Step();
        Assert.True(depot.IsComplete);

        Squad attacker = sim.Squads.Single(s => s.Owner == Faction.Player);
        Assert.True(sim.IssueGroupMove(new[] { attacker.Id }, depot.Position, Faction.Player));
        StepUntil(sim, () => attacker.Position == depot.Position, 100);

        for (int i = 0; i < sim.Balance.Ai.CaptureTicks; i++)
            sim.Step();

        Assert.Equal(Faction.Player, depot!.Owner);
        Assert.Null(sim.Winner); // only a capital ends the match
        Assert.Equal(0, depot.CaptureProgressTicks);
    }

    [Fact]
    public void Capture_ContestedAndLeavingResetsProgress()
    {
        var sim = TestData.MakeSimulation(
            new[] { new string('G', 8), new string('G', 8), new string('G', 8) },
            typedSquads: new[] { ("Blue", 3, 1, "pikeman") },
            typedEnemySquads: new[] { ("Red", 5, 1, "pikeman") },
            sites: new[] { new TestSite("town", "enemy", "Enemy Capital", 4, 1) });

        Squad attacker = sim.Squads.Single(s => s.Owner == Faction.Player);
        Squad defender = sim.Squads.Single(s => s.Owner == Faction.Enemy);
        Building capital = sim.Buildings.Single(b => b.Owner == Faction.Enemy);

        // The defender occupies the capital first.
        Assert.True(sim.IssueGroupMove(new[] { defender.Id }, capital.Position,
            Faction.Enemy, SquadMoveMode.Move));
        StepUntil(sim, () => defender.Position == capital.Position, 100);

        // The attacker cannot make progress while a defender holds the hex.
        Assert.True(sim.IssueGroupMove(new[] { attacker.Id }, capital.Position,
            Faction.Player, SquadMoveMode.Move));
        for (int i = 0; i < 40; i++) sim.Step();
        Assert.Equal(0, capital.CaptureProgressTicks);

        // With the defender gone, the attacker can take the hex and progress.
        defender.SetHealth(0);
        sim.Step();
        Assert.True(sim.IssueGroupMove(new[] { attacker.Id }, capital.Position,
            Faction.Player, SquadMoveMode.Move));
        StepUntil(sim, () => attacker.Position == capital.Position, 100);
        for (int i = 0; i < 20; i++) sim.Step();
        Assert.True(capital.CaptureProgressTicks > 0);

        // The attacker now leaves too: progress is reset to zero.
        Assert.True(sim.IssueGroupMove(new[] { attacker.Id }, H(0, 0), Faction.Player));
        StepUntil(sim, () => attacker.Position != capital.Position, 100);
        sim.Step();
        Assert.Equal(0, capital.CaptureProgressTicks);
    }

    [Fact]
    public void Capture_EnemyFarmChangesOwnerAfterSixtySeconds()
    {
        var sim = TestData.MakeSimulation(
            new[] { new string('G', 8) },
            typedSquads: new[] { ("Blue", 3, 0, "pikeman") },
            sites: new[] { new TestSite("farm", "enemy", "Enemy Farm", 5, 0) });

        Squad attacker = sim.Squads.Single(s => s.Owner == Faction.Player);
        Extractor farm = sim.Extractors.Single(e => e.Def.Key == "farm");
        Assert.Equal(Faction.Enemy, farm.Owner);
        Assert.True(farm.IsComplete);

        Assert.True(sim.IssueGroupMove(new[] { attacker.Id }, farm.Position, Faction.Player));
        StepUntil(sim, () => attacker.Position == farm.Position, 100);
        Assert.True(farm.CaptureProgressTicks > 0);
        Assert.Equal(Faction.Player, farm.CapturingFaction);

        for (int i = 0; i < sim.Balance.Ai.CaptureTicks; i++)
            sim.Step();

        Assert.Equal(Faction.Player, farm.Owner);
        Assert.Equal(0, farm.CaptureProgressTicks);
        Assert.Contains(sim.Events, e => e.Kind == SimEventKind.BuildingCaptured && e.Position == farm.Position);
    }

    [Fact]
    public void Capture_EnemyLoggingPostChangesOwnerAfterSixtySeconds()
    {
        var sim = TestData.MakeSimulation(
            new[] { "GGGFFGG" },
            typedSquads: new[] { ("Blue", 0, 0, "pikeman") },
            sites: new[] { new TestSite("lumber", "enemy", "Enemy Pines", 4, 0) });

        Squad attacker = sim.Squads.Single(s => s.Owner == Faction.Player);
        Extractor post = sim.Extractors.Single(e => e.Def.Key == "lumber");
        Assert.Equal(Faction.Enemy, post.Owner);
        Assert.True(post.IsComplete);

        Assert.True(sim.IssueGroupMove(new[] { attacker.Id }, post.Position, Faction.Player));
        StepUntil(sim, () => attacker.Position == post.Position, 100);
        Assert.True(post.CaptureProgressTicks > 0);

        for (int i = 0; i < sim.Balance.Ai.CaptureTicks; i++)
            sim.Step();

        Assert.Equal(Faction.Player, post.Owner);
        Assert.Equal(ResourceType.Timber, post.Def.Resource);
        Assert.Equal(0, post.CaptureProgressTicks);
    }

    [Fact]
    public void Capture_EnemyIronMineChangesOwnerAfterSixtySeconds()
    {
        var sim = TestData.MakeSimulation(
            new[] { new string('G', 10) },
            typedSquads: new[] { ("Blue", 2, 0, "pikeman") },
            sites: new[] { new TestSite("iron", "neutral", "Enemy Vein", 6, 0, 10000) });

        Assert.True(sim.TryPlaceExtractor("iron", H(6, 0), Faction.Enemy,
            out Extractor? mine, out BuildRejection rejection), rejection.ToString());
        Assert.NotNull(mine);
        StepUntil(sim, () => mine!.IsComplete, 1000);
        Assert.Equal(Faction.Enemy, mine!.Owner);

        Squad attacker = sim.Squads.Single(s => s.Owner == Faction.Player);
        Assert.True(sim.IssueGroupMove(new[] { attacker.Id }, mine.Position, Faction.Player));
        StepUntil(sim, () => attacker.Position == mine.Position, 100);
        Assert.True(mine.CaptureProgressTicks > 0);

        for (int i = 0; i < sim.Balance.Ai.CaptureTicks; i++)
            sim.Step();

        Assert.Equal(Faction.Player, mine.Owner);
        Assert.True(mine.RemainingReserve > 9000, $"reserve {mine.RemainingReserve}");
        Assert.Equal(0, mine.CaptureProgressTicks);
    }

    [Fact]
    public void Capture_ExtractorDefenderOnHexBlocksProgressUntilRemoved()
    {
        var sim = TestData.MakeSimulation(
            new[] { new string('G', 10) },
            typedSquads: new[] { ("Blue", 2, 0, "pikeman") },
            typedEnemySquads: new[] { ("Red", 8, 0, "pikeman") },
            sites: new[] { new TestSite("farm", "enemy", "Enemy Farm", 5, 0) });

        Extractor farm = sim.Extractors.Single(e => e.Def.Key == "farm");
        Squad attacker = sim.Squads.Single(s => s.Owner == Faction.Player);
        Squad defender = sim.Squads.Single(s => s.Owner == Faction.Enemy);

        Assert.True(sim.IssueGroupMove(new[] { defender.Id }, farm.Position,
            Faction.Enemy, SquadMoveMode.Move));
        StepUntil(sim, () => defender.Position == farm.Position, 100);

        // The defender fights the attacker off the hex: no capture progress.
        Assert.True(sim.IssueGroupMove(new[] { attacker.Id }, farm.Position,
            Faction.Player, SquadMoveMode.Move));
        for (int i = 0; i < 40; i++) sim.Step();
        Assert.Equal(0, farm.CaptureProgressTicks);
        Assert.Equal(Faction.Enemy, farm.Owner);

        // With the defender gone, the attacker can take the hex and progress.
        defender.SetHealth(0);
        sim.Step();
        Assert.True(sim.IssueGroupMove(new[] { attacker.Id }, farm.Position,
            Faction.Player, SquadMoveMode.Move));
        StepUntil(sim, () => attacker.Position == farm.Position, 100);
        for (int i = 0; i < 20; i++) sim.Step();
        Assert.True(farm.CaptureProgressTicks > 0);
        Assert.Equal(Faction.Player, farm.CapturingFaction);
    }
}
