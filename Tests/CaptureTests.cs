using BreadAndPowder.Sim;
using Xunit;

namespace BreadAndPowder.Tests;

public sealed class CaptureTests
{
    private static Hex H(int col, int row) => Hex.FromOddROffset(col, row);

    [Fact]
    public void Capture_ProgressesWhenOnlyAttackersHoldTownRingAndWinsAfterConfiguredTime()
    {
        var sim = TestData.MakeSimulation(
            new[] { new string('G', 8), new string('G', 8), new string('G', 8) },
            typedSquads: new[] { ("Blue", 3, 1, "pikeman") },
            sites: new[] { new TestSite("town", "enemy", "Enemy Town", 4, 1) });

        for (int i = 0; i < sim.Balance.Ai.CaptureTicks - 1; i++)
            sim.Step();
        Assert.Null(sim.Winner);
        Assert.Equal(sim.Balance.Ai.CaptureTicks - 1, sim.CaptureProgressTicks(Faction.Enemy));

        sim.Step();
        Assert.Equal(Faction.Player, sim.Winner);
        Assert.Contains(sim.Events, e => e.Kind == SimEventKind.MatchWon);
    }

    [Fact]
    public void Capture_ContestedPausesAndLeavingDrains()
    {
        var sim = TestData.MakeSimulation(
            new[] { new string('G', 8), new string('G', 8), new string('G', 8) },
            typedSquads: new[] { ("Blue", 3, 1, "pikeman") },
            typedEnemySquads: new[] { ("Red", 5, 1, "pikeman") },
            sites: new[] { new TestSite("town", "enemy", "Enemy Town", 4, 1) });

        for (int i = 0; i < 20; i++) sim.Step();
        Assert.Equal(0, sim.CaptureProgressTicks(Faction.Enemy));

        Squad attacker = sim.Squads.Single(s => s.Owner == Faction.Player);
        Assert.True(sim.IssueMoveOrder(attacker.Id, H(0, 0)));
        for (int i = 0; i < 10; i++) sim.Step();
        Assert.Equal(0, sim.CaptureProgressTicks(Faction.Enemy));
    }
}
