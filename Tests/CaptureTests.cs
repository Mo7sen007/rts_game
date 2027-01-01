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
}
