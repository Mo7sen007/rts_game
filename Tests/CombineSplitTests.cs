using BreadAndPowder.Net;
using BreadAndPowder.Protocol;
using BreadAndPowder.Sim;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace BreadAndPowder.Tests;

public sealed class CombineSplitTests
{
    private static Balance Balance => TestData.Balance;

    private static Hex H(int col, int row) => Hex.FromOddROffset(col, row);

    private static string[] Row(int width) => new[] { new string('G', width) };

    private static Squad Player(Simulation sim, string name) =>
        sim.Squads.Single(s => s.Owner == Faction.Player && s.Name == name);

    private static Squad Enemy(Simulation sim, string name) =>
        sim.Squads.Single(s => s.Owner == Faction.Enemy && s.Name == name);

    private static void SubmitAndStep(Simulation sim, GameCommand command)
    {
        sim.SubmitCommand(command);
        sim.Step();
    }

    private static void CombineAndConverge(Simulation sim, params int[] ids)
    {
        SubmitAndStep(sim, Commands.CombineSquads(Faction.Player, ids));
        for (int i = 0; i < 100; i++)
        {
            Squad first = sim.GetSquad(ids[0])!;
            bool allSame = true;
            foreach (int id in ids)
            {
                Squad squad = sim.GetSquad(id)!;
                if (squad.Position != first.Position) { allSame = false; break; }
            }
            if (allSame && !first.IsMoving) break;
            sim.Step();
        }
    }

    [Fact]
    public void CombinedGroupOccupiesOneHexAndMovesTogether()
    {
        var sim = TestData.MakeSimulation(
            Row(24),
            typedSquads: new[]
            {
                ("Pike", 2, 0, "pikeman"),
                ("Cav", 3, 0, "cavalry"),
            });
        Squad pike = Player(sim, "Pike");
        Squad cav = Player(sim, "Cav");

        GameCommand combine = Commands.CombineSquads(
            Faction.Player, new[] { pike.Id, cav.Id });
        Assert.Equal(2, sim.PreviewAcceptedCount(combine));
        CombineAndConverge(sim, pike.Id, cav.Id);

        Assert.True(pike.GroupId > 0);
        Assert.Equal(pike.GroupId, cav.GroupId);
        Assert.Equal(pike.Position, cav.Position);

        // Ordering the group through ONE member moves every member on the
        // same path, at the slowest member's pace and into the same hex.
        Assert.True(sim.IssueGroupMove(
            new[] { cav.Id }, H(18, 0), Faction.Player, SquadMoveMode.Move));

        for (int i = 0; i < 300 && (pike.IsMoving || cav.IsMoving); i++)
        {
            sim.Step();
            Assert.Equal(pike.Position, cav.Position);
            Assert.Equal(pike.StepProgress, cav.StepProgress);
        }

        Assert.False(pike.IsMoving);
        Assert.False(cav.IsMoving);
        Assert.Equal(H(18, 0), pike.Position);
        Assert.Equal(H(18, 0), cav.Position);
    }

    [Fact]
    public void CombineGathersSelectedSquadsFromAdjacentHexes()
    {
        var sim = TestData.MakeSimulation(
            Row(14),
            typedSquads: new[]
            {
                ("Archer", 1, 0, "archer"),
                ("Cav", 3, 0, "cavalry"),
            });
        Squad archer = Player(sim, "Archer");
        Squad cav = Player(sim, "Cav");

        GameCommand combine = Commands.CombineSquads(
            Faction.Player, new[] { archer.Id, cav.Id });
        Assert.Equal(2, sim.PreviewAcceptedCount(combine));
        SubmitAndStep(sim, combine);

        Assert.Equal(archer.GroupId, cav.GroupId);
        Assert.True(cav.IsMoving); // walks to the anchor hex
        for (int i = 0; i < 100 && cav.Position != archer.Position; i++)
            sim.Step();

        Assert.Equal(archer.Position, cav.Position);
        Assert.Equal(cav.Position, archer.Position);
    }

    [Fact]
    public void SplitReleasesEveryGroupMemberToIndependentOrders()
    {
        var sim = TestData.MakeSimulation(
            Row(20),
            typedSquads: new[]
            {
                ("Pike", 2, 0, "pikeman"),
                ("Cav", 3, 0, "cavalry"),
            });
        Squad pike = Player(sim, "Pike");
        Squad cav = Player(sim, "Cav");

        CombineAndConverge(sim, pike.Id, cav.Id);
        Assert.Equal(pike.GroupId, cav.GroupId);
        Assert.Equal(pike.Position, cav.Position);

        GameCommand split = Commands.SplitSquads(Faction.Player, new[] { pike.Id });
        Assert.Equal(2, sim.PreviewAcceptedCount(split));
        SubmitAndStep(sim, split);

        Assert.Equal(0, pike.GroupId);
        Assert.Equal(0, cav.GroupId);
        Assert.Equal(0, sim.PreviewAcceptedCount(split));

        // One squad moving no longer drags the other.
        Assert.True(sim.IssueGroupMove(
            new[] { cav.Id }, H(12, 0), Faction.Player, SquadMoveMode.Move));
        for (int i = 0; i < 30; i++) sim.Step();

        Assert.NotEqual(pike.Position, cav.Position);
        Assert.Equal(H(2, 0), pike.Position);
        Assert.True(cav.Position.DistanceTo(H(2, 0)) > 0);
    }

    [Fact]
    public void CombinedGroupTypeRulesStayIndependentArcherShootsCavalryCharges()
    {
        var sim = TestData.MakeSimulation(
            Row(16),
            typedSquads: new[]
            {
                ("Archer", 2, 0, "archer"),
                ("Cavalry", 3, 0, "cavalry"),
            },
            typedEnemySquads: new[]
            {
                ("Pike", 8, 0, "pikeman"),
            });
        Squad archer = Player(sim, "Archer");
        Squad cavalry = Player(sim, "Cavalry");
        Squad pike = Enemy(sim, "Pike");

        CombineAndConverge(sim, archer.Id, cavalry.Id);
        Assert.Equal(H(2, 0), archer.Position);
        Assert.Equal(archer.Position, cavalry.Position);

        // Attack-move the combined group toward the enemy. The formation
        // advances together and halts as soon as the archer (range 3) can
        // reach the pikeman; the cavalry cannot attack from that distance.
        Assert.True(sim.IssueGroupMove(
            new[] { archer.Id }, H(12, 0), Faction.Player, SquadMoveMode.AttackMove));

        CombatStrike? firstArcherShot = null;
        for (int i = 0; i < 80 && firstArcherShot is null; i++)
        {
            sim.Step();
            Assert.Equal(archer.Position, cavalry.Position);
            firstArcherShot = sim.StrikesThisTick.FirstOrDefault(
                s => s.AttackerId == archer.Id);
            Assert.DoesNotContain(sim.StrikesThisTick, s => s.AttackerId == cavalry.Id);
        }

        Assert.NotNull(firstArcherShot);
        Assert.Equal(CombatAttackKind.Arrow, firstArcherShot!.Kind);
        Assert.Equal(H(5, 0), archer.Position);
        Assert.Equal(archer.Position, cavalry.Position);
        Assert.Equal(3, archer.Position.DistanceTo(pike.Position));
        Assert.True(cavalry.ChargeHexesMoved >= Balance.Combat.ChargeMinHexes);

        // The pikeman walks into contact; the cavalry's stored charge is
        // still spent on its first hit while the archer keeps shooting.
        Assert.True(sim.IssueGroupMove(
            new[] { pike.Id }, H(6, 0), Faction.Enemy, SquadMoveMode.Move));

        CombatStrike? firstCavalryHit = null;
        for (int i = 0; i < 80 && firstCavalryHit is null; i++)
        {
            sim.Step();
            firstCavalryHit = sim.StrikesThisTick.FirstOrDefault(
                s => s.AttackerId == cavalry.Id);
        }

        Assert.NotNull(firstCavalryHit);
        Assert.Equal(CombatAttackKind.Charge, firstCavalryHit!.Kind);
        Assert.False(firstCavalryHit.ChargeCancelled);
        Assert.Equal(archer.Position, cavalry.Position);
    }

    [Fact]
    public void ReissuedMoveKeepsStepProgressInsteadOfSnappingBack()
    {
        var sim = TestData.MakeSimulation(
            Row(30),
            typedSquads: new[] { ("Pike", 0, 0, "pikeman") });
        Squad pike = Player(sim, "Pike");

        Assert.True(sim.IssueGroupMove(
            new[] { pike.Id }, H(20, 0), Faction.Player, SquadMoveMode.Move));
        for (int i = 0; i < 4; i++) sim.Step();
        int before = pike.StepProgress;
        Assert.True(before > 0);

        // Changing the destination mid-step must not reset the visible
        // interpolation to the last completed hex.
        Assert.True(sim.IssueGroupMove(
            new[] { pike.Id }, H(4, 0), Faction.Player, SquadMoveMode.Move));
        Assert.True(pike.StepProgress > 0);
    }

    [Fact]
    public void CombinedGroupsAreHashedAndSplitCommandsValidate()
    {
        var sim = TestData.MakeSimulation(
            Row(12),
            typedSquads: new[]
            {
                ("Pike", 2, 0, "pikeman"),
                ("Cav", 3, 0, "cavalry"),
            });
        Squad pike = Player(sim, "Pike");
        Squad cav = Player(sim, "Cav");
        ulong before = sim.ComputeStateHash();

        SubmitAndStep(sim, Commands.CombineSquads(
            Faction.Player, new[] { pike.Id, cav.Id }));
        Assert.Equal(pike.GroupId, cav.GroupId);
        Assert.True(pike.GroupId > 0);
        ulong combined = sim.ComputeStateHash();
        Assert.NotEqual(before, combined);

        SubmitAndStep(sim, Commands.SplitSquads(Faction.Player, new[] { pike.Id }));
        Assert.Equal(0, pike.GroupId);
        Assert.Equal(0, cav.GroupId);

        Assert.True(CommandValidator.IsValid(Commands.CombineSquads(
            Faction.Player, new[] { pike.Id, cav.Id })));
        Assert.True(CommandValidator.IsValid(Commands.SplitSquads(
            Faction.Player, new[] { pike.Id })));
    }
}
