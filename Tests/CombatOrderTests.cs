using BreadAndPowder.Sim;
using System.Linq;
using Xunit;

namespace BreadAndPowder.Tests;

public sealed class CombatOrderTests
{
    private static Hex H(int col, int row) => Hex.FromOddROffset(col, row);

    private static string[] Row(int width) => new[] { new string('G', width) };

    [Fact]
    public void MoveOrderHoldsFireForArchers()
    {
        var sim = TestData.MakeSimulation(
            new[]
            {
                new string('G', 10),
                new string('G', 10),
                new string('G', 10),
            },
            typedSquads: new[] { ("Bow", 0, 0, "archer") },
            typedEnemySquads: new[] { ("Target", 3, 2, "pikeman") });
        Squad archer = sim.Squads.Single(s => s.Name == "Bow");
        Squad target = sim.Squads.Single(s => s.Name == "Target");

        Assert.True(sim.IssueMoveOrder(archer.Id, H(6, 0)));
        Assert.Equal(SquadMoveMode.Move, archer.MoveMode);

        for (int i = 0; i < 10; i++) sim.Step();

        Assert.Equal(0, archer.CombatTargetId);
        Assert.True(archer.IsMoving);
        Assert.Equal(1000, target.HealthPermille); // archer held fire at range 3
    }

    [Fact]
    public void AttackMoveStopsToFightThenResumes()
    {
        var sim = TestData.MakeSimulation(
            Row(10),
            typedSquads: new[] { ("Pike", 0, 0, "pikeman") },
            typedEnemySquads: new[] { ("Block", 2, 0, "pikeman") });
        Squad pike = sim.Squads.Single(s => s.Name == "Pike");
        Squad blocker = sim.Squads.Single(s => s.Name == "Block");

        Assert.True(sim.IssueGroupMove(new[] { pike.Id }, H(6, 0),
            Faction.Player, SquadMoveMode.AttackMove));
        Assert.Equal(SquadMoveMode.AttackMove, pike.MoveMode);

        // It reaches the hex next to the blocker and holds instead of walking past.
        for (int i = 0; i < 30; i++) sim.Step();
        Assert.Equal(H(1, 0), pike.Position);
        Assert.True(pike.HoldingForCombat);
        Assert.True(blocker.HealthPermille < 1000);

        // Once the blocker is gone the attack-move continues to its target.
        blocker.SetHealth(0); // remove the blocker so the attack-move resumes
        for (int i = 0; i < 200 && pike.Position != H(6, 0); i++) sim.Step();
        Assert.False(blocker.IsAlive);
        Assert.Equal(H(6, 0), pike.Position);
        Assert.False(pike.HoldingForCombat);
        Assert.Equal(SquadMoveMode.Idle, pike.MoveMode); // order ends on arrival
    }

    [Fact]
    public void SingleSquadMoveUsesItsOwnTypeSpeed()
    {
        var sim = TestData.MakeSimulation(
            new[]
            {
                new string('G', 12),
                new string('G', 12),
                new string('G', 12),
            },
            typedSquads: new[] { ("Horse", 0, 1, "cavalry") });
        Squad horse = sim.Squads.Single(s => s.Name == "Horse");

        Assert.True(sim.IssueMoveOrder(horse.Id, H(5, 1)));
        for (int i = 0; i < 5; i++) sim.Step();

        Assert.Equal(800, horse.StepProgress); // 1.6x speed, no group cap
    }

    [Fact]
    public void FocusOrderClearsAMoveOrder()
    {
        var sim = TestData.MakeSimulation(
            Row(10),
            typedSquads: new[] { ("Bow", 0, 0, "archer") },
            typedEnemySquads: new[] { ("Target", 2, 0, "pikeman") });
        Squad archer = sim.Squads.Single(s => s.Name == "Bow");
        Squad target = sim.Squads.Single(s => s.Name == "Target");

        Assert.True(sim.IssueMoveOrder(archer.Id, H(6, 0)));
        Assert.Equal(SquadMoveMode.Move, archer.MoveMode);

        Assert.True(sim.IssueFocusOrder(new[] { archer.Id }, target.Id));
        Assert.Equal(SquadMoveMode.Idle, archer.MoveMode);

        for (int i = 0; i < 10; i++) sim.Step();
        Assert.True(target.HealthPermille < 1000); // explicit focus overrides hold fire
    }
}
