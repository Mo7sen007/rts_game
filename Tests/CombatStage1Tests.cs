using BreadAndPowder.Protocol;
using BreadAndPowder.Sim;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace BreadAndPowder.Tests;

public sealed class CombatStage1Tests
{
    private static Balance Balance => TestData.Balance;

    private static Hex H(int col, int row) => Hex.FromOddROffset(col, row);

    private static string[] Row(int width) => new[] { new string('G', width) };

    private static Squad Player(Simulation sim, string name) =>
        sim.Squads.Single(s => s.Owner == Faction.Player && s.Name == name);

    private static Squad Enemy(Simulation sim, string name) =>
        sim.Squads.Single(s => s.Owner == Faction.Enemy && s.Name == name);

    // ------------------------------------------------------------ attack pacing

    [Fact]
    public void AttacksLandEvery15TicksAtTheSameDamagePerSecond()
    {
        var sim = TestData.MakeSimulation(
            Row(10),
            typedSquads: new[] { ("Blue", 0, 0, "pikeman") },
            typedEnemySquads: new[] { ("Red", 1, 0, "pikeman") });
        Squad blue = Player(sim, "Blue");

        var attackTicks = new List<long>();
        for (int i = 0; i < 46; i++)
        {
            sim.Step();
            if (sim.StrikesThisTick.Any(s => s.AttackerId == blue.Id))
                attackTicks.Add(sim.TickCount);
        }

        Assert.True(attackTicks.Count >= 3);
        for (int i = 1; i < attackTicks.Count; i++)
            Assert.Equal(Balance.Combat.AttackIntervalTicks, attackTicks[i] - attackTicks[i - 1]);

        // One hit is 15 old per-tick hits, so DPS is unchanged:
        // 4 HP/s * 1.2 supplied * 0.9 defence = 4.32 HP/s -> 6.48 HP/hit,
        // times 1.15 because pikemen are favoured on plain grass.
        Assert.Equal(74520, sim.PreviewDamageMilli(blue.Id, Enemy(sim, "Red").Id, out _));
    }

    [Fact]
    public void MovingAwayAndBackDoesNotResetTheAttackCooldownEarly()
    {
        var sim = TestData.MakeSimulation(
            Row(12),
            typedSquads: new[] { ("Bow", 5, 0, "archer") },
            typedEnemySquads: new[] { ("Red", 2, 0, "pikeman") });
        Squad bow = Player(sim, "Bow");
        Squad red = Enemy(sim, "Red");

        sim.Step(); // tick 1: fires immediately because it has not moved
        Assert.Contains(sim.StrikesThisTick, s => s.AttackerId == bow.Id);
        Assert.Equal(Balance.Combat.AttackIntervalTicks, bow.AttackCooldownTicks);

        Assert.True(sim.IssueMoveOrder(bow.Id, H(9, 0)));
        sim.Step(); // tick 2: cooldown ticks down while moving
        Assert.Equal(14, bow.AttackCooldownTicks);
        Assert.True(bow.IsMoving);

        Assert.True(sim.IssueFocusOrder(new[] { bow.Id }, red.Id));
        sim.Step(); // tick 3: turned around; the timer keeps running
        Assert.Equal(13, bow.AttackCooldownTicks);
        Assert.DoesNotContain(sim.StrikesThisTick, s => s.AttackerId == bow.Id);

        var attackTicks = new List<long>();
        for (int i = 0; i < 20; i++)
        {
            sim.Step();
            if (sim.StrikesThisTick.Any(s => s.AttackerId == bow.Id))
                attackTicks.Add(sim.TickCount);
        }

        Assert.NotEmpty(attackTicks);
        // Absolute cadence: the next attack is tick 16, 15 ticks after tick 1.
        Assert.Equal(16, attackTicks[0]);
    }

    // ------------------------------------------------------------ archers

    [Fact]
    public void ArchersNeedTenStillTicksAfterMovingBeforeTheirFirstShot()
    {
        var sim = TestData.MakeSimulation(
            Row(12),
            typedSquads: new[] { ("Bow", 0, 0, "archer") },
            typedEnemySquads: new[] { ("Red", 4, 0, "pikeman") });
        Squad bow = Player(sim, "Bow");

        Assert.True(sim.IssueMoveOrder(bow.Id, H(2, 0)));
        int guard = 0;
        while (bow.IsMoving && guard++ < 100)
            sim.Step();

        Assert.Equal(H(2, 0), bow.Position);
        Assert.Equal(0, bow.StillTicks);

        // Nine still ticks: no shot yet.
        for (int i = 0; i < Balance.Combat.ArcherStillTicksBeforeShot - 1; i++)
        {
            sim.Step();
            Assert.DoesNotContain(sim.StrikesThisTick, s => s.AttackerId == bow.Id);
        }
        Assert.Equal(Balance.Combat.ArcherStillTicksBeforeShot - 1, bow.StillTicks);

        // The tenth still tick allows the first shot.
        sim.Step();
        Assert.Contains(sim.StrikesThisTick, s => s.AttackerId == bow.Id);
    }

    [Fact]
    public void ArchersDealMeleeDamageOnlyWhenTheirTargetIsAdjacent()
    {
        var sim = TestData.MakeSimulation(
            new[] { new string('G', 12), new string('G', 12) },
            typedSquads: new[] { ("Bow", 0, 0, "archer") },
            typedEnemySquads: new[]
            {
                ("Far", 3, 0, "archer"),
                ("Near", 0, 1, "archer"),
            });
        Squad bow = Player(sim, "Bow");
        Squad far = Enemy(sim, "Far");
        Squad near = Enemy(sim, "Near");
        Assert.True(sim.IssueFocusOrder(new[] { bow.Id }, far.Id));

        int farDamage = sim.PreviewDamageMilli(bow.Id, far.Id, out CombatAttackKind farKind);
        Assert.Equal(CombatAttackKind.Arrow, farKind);
        Assert.Equal(64800, farDamage); // full ranged damage despite the adjacent enemy

        int nearDamage = sim.PreviewDamageMilli(bow.Id, near.Id, out CombatAttackKind nearKind);
        Assert.Equal(CombatAttackKind.Melee, nearKind);
        Assert.Equal(32400, nearDamage); // archers still halve melee damage
    }

    // ------------------------------------------------------------ retreat / disengage

    [Fact]
    public void RetreatMovesThirtyPercentFasterUntilArrival()
    {
        string[] rows = Row(8);
        var retreat = TestData.MakeSimulation(rows,
            typedSquads: new[] { ("Blue", 1, 0, "archer") });
        var control = TestData.MakeSimulation(rows,
            typedSquads: new[] { ("Blue", 1, 0, "archer") });
        Squad retreating = Player(retreat, "Blue");
        Squad moving = Player(control, "Blue");

        Assert.Equal(1, retreat.IssueRetreat(new[] { retreating.Id }, Faction.Player));
        Assert.True(control.IssueMoveOrder(moving.Id, H(7, 0)));

        retreat.Step();
        control.Step();

        Assert.Equal(moving.StepProgress * 1300 / 1000, retreating.StepProgress);
        Assert.True(retreating.StepProgress > moving.StepProgress);
    }

    [Fact]
    public void PlainMoveOutOfMeleeAddsDamageTakenForTwoSeconds()
    {
        var sim = TestData.MakeSimulation(
            Row(10),
            typedSquads: new[] { ("Blue", 1, 0, "pikeman") },
            typedEnemySquads: new[] { ("Red", 2, 0, "pikeman") });
        Squad blue = Player(sim, "Blue");
        Squad red = Enemy(sim, "Red");
        int before = sim.PreviewDamageMilli(red.Id, blue.Id, out _);
        Assert.Equal(74520, before);

        Assert.True(sim.IssueMoveOrder(blue.Id, H(6, 0))); // plain Move while adjacent
        Assert.Equal(Balance.Combat.MoveOutOfMeleeTicks, blue.DisengagePenaltyTicks);
        Assert.Equal(93150, sim.PreviewDamageMilli(red.Id, blue.Id, out _));

        for (int i = 0; i < Balance.Combat.MoveOutOfMeleeTicks; i++)
            sim.Step();
        Assert.Equal(0, blue.DisengagePenaltyTicks);
        Assert.Equal(before, sim.PreviewDamageMilli(red.Id, blue.Id, out _));
    }

    [Fact]
    public void AttackMoveAndMoveNotInMeleeDoNotApplyTheDisengagePenalty()
    {
        var attackMove = TestData.MakeSimulation(
            Row(10),
            typedSquads: new[] { ("Blue", 1, 0, "pikeman") },
            typedEnemySquads: new[] { ("Red", 2, 0, "pikeman") });
        Squad blueA = Player(attackMove, "Blue");
        Assert.True(attackMove.IssueGroupMove(
            new[] { blueA.Id }, H(6, 0), Faction.Player, SquadMoveMode.AttackMove));
        Assert.Equal(0, blueA.DisengagePenaltyTicks);

        var away = TestData.MakeSimulation(
            Row(10),
            typedSquads: new[] { ("Blue", 0, 0, "pikeman") },
            typedEnemySquads: new[] { ("Red", 4, 0, "pikeman") });
        Squad blueB = Player(away, "Blue");
        Assert.True(away.IssueMoveOrder(blueB.Id, H(6, 0)));
        Assert.Equal(0, blueB.DisengagePenaltyTicks);
    }

    // ------------------------------------------------------------ rout

    [Fact]
    public void RoutTriggersFromHealthEvenWithoutBeingHitThisTick()
    {
        var sim = TestData.MakeSimulation(
            Row(8),
            typedSquads: new[] { ("Blue", 1, 0, "pikeman") });
        Squad blue = Player(sim, "Blue");
        blue.SetHealth(50); // 5 HP, below the 25% line, no combat at all
        Assert.Equal(0, blue.LastCombatTick);

        sim.Step();

        Assert.True(blue.IsRouting);
        Assert.Contains(sim.Events, e => e.Kind == SimEventKind.SquadRouted);
        Assert.Contains(sim.Alerts, a => a.Kind == AlertKind.SquadRouted);
    }

    [Fact]
    public void RoutFleesAwayFromNearestEnemyWhenNoBuildingIsReachable()
    {
        var sim = TestData.MakeSimulation(
            Row(12),
            typedSquads: new[] { ("Hunter", 0, 0, "pikeman") },
            typedEnemySquads: new[] { ("Flee", 2, 0, "pikeman") });
        Squad hunter = Player(sim, "Hunter");
        Squad enemy = Enemy(sim, "Flee");
        enemy.SetHealth(50);
        int before = enemy.Position.DistanceTo(hunter.Position);

        sim.Step();

        Assert.True(enemy.IsRouting);
        Assert.Equal(0, enemy.RoutBuildingId);
        Assert.NotEmpty(enemy.Path);
        Assert.True(enemy.Path[^1].DistanceTo(hunter.Position) > before);
    }

    // ------------------------------------------------------------ order messages

    [Fact]
    public void PreviewAcceptedCountReportsOnlySquadsThatAcceptTheOrder()
    {
        var sim = TestData.MakeSimulation(
            new[]
            {
                new string('G', 12),
                new string('G', 12),
                new string('G', 12),
            },
            typedSquads: new[]
            {
                ("Normal", 0, 0, "pikeman"),
                ("Retreating", 0, 1, "pikeman"),
                ("Routing", 0, 2, "pikeman"),
            },
            typedEnemySquads: new[] { ("Target", 3, 0, "archer") },
            sites: new[] { new TestSite("town", "enemy", "Enemy Town", 4, 1) });

        Squad normal = Player(sim, "Normal");
        Squad retreating = Player(sim, "Retreating");
        Squad routing = Player(sim, "Routing");
        Squad target = Enemy(sim, "Target");
        Building enemyTown = sim.Buildings.Single(b => b.Owner == Faction.Enemy && b.Def.Key == "town");

        Assert.Equal(1, sim.IssueRetreat(new[] { retreating.Id }, Faction.Player));
        routing.SetHealth(50);
        sim.Step();
        Assert.True(retreating.IsRetreating);
        Assert.True(routing.IsRouting);

        int[] all = { normal.Id, retreating.Id, routing.Id };

        GameCommand move = Commands.GroupMove(Faction.Player, all, H(8, 0), SquadMoveMode.Move);
        Assert.Equal(1, sim.PreviewAcceptedCount(move));
        Assert.True(sim.IssueGroupMove(all, H(8, 0), Faction.Player, SquadMoveMode.Move));

        GameCommand focus = Commands.FocusSquad(Faction.Player, all, target.Id);
        Assert.Equal(1, sim.PreviewAcceptedCount(focus));

        GameCommand attack = Commands.AttackBuilding(Faction.Player, all, enemyTown.Id);
        Assert.Equal(1, sim.PreviewAcceptedCount(attack));

        GameCommand retreat = Commands.Retreat(Faction.Player, all);
        Assert.Equal(1, sim.PreviewAcceptedCount(retreat));

        GameCommand blocked = Commands.GroupMove(
            Faction.Player, new[] { normal.Id }, new Hex(99, 99), SquadMoveMode.Move);
        Assert.Equal(0, sim.PreviewAcceptedCount(blocked));
    }

    // ------------------------------------------------------------ state hash / determinism

    [Fact]
    public void StateHashIncludesNewCombatState()
    {
        static Simulation Make() => TestData.MakeSimulation(
            Row(8),
            typedSquads: new[] { ("Blue", 1, 0, "archer") });
        static Squad First(Simulation sim) => sim.Squads.Single();

        Simulation baseline = Make();
        Simulation same = Make();
        Assert.Equal(baseline.ComputeStateHash(), same.ComputeStateHash());

        Simulation cooldown = Make();
        First(cooldown).StartAttackCooldown(5);
        Assert.NotEqual(baseline.ComputeStateHash(), cooldown.ComputeStateHash());

        Simulation still = Make();
        First(still).ResetStillTicks();
        Assert.NotEqual(baseline.ComputeStateHash(), still.ComputeStateHash());

        Simulation retreat = Make();
        First(retreat).BeginRetreat();
        Assert.NotEqual(baseline.ComputeStateHash(), retreat.ComputeStateHash());

        Simulation disengage = Make();
        First(disengage).BeginDisengagePenalty(20);
        Assert.NotEqual(baseline.ComputeStateHash(), disengage.ComputeStateHash());
    }

    [Fact]
    public void StageOneCombatRemainsDeterministic()
    {
        static Simulation Run()
        {
            var sim = TestData.MakeSimulation(
                new[] { new string('G', 12), new string('G', 12) },
                typedSquads: new[]
                {
                    ("A", 1, 0, "pikeman"),
                    ("B", 1, 1, "archer"),
                },
                typedEnemySquads: new[]
                {
                    ("C", 3, 0, "cavalry"),
                    ("D", 4, 1, "pikeman"),
                });
            sim.IssueGroupMove(
                sim.Squads.Where(s => s.Owner == Faction.Player).Select(s => s.Id),
                H(5, 1), Faction.Player, SquadMoveMode.AttackMove);
            for (int i = 0; i < 120; i++)
                sim.Step();
            sim.IssueRetreat(
                sim.Squads.Where(s => s.Owner == Faction.Player).Select(s => s.Id),
                Faction.Player);
            for (int i = 0; i < 120; i++)
                sim.Step();
            return sim;
        }

        Simulation a = Run();
        Simulation b = Run();
        Assert.Equal(a.ComputeStateHash(), b.ComputeStateHash());
    }
}
