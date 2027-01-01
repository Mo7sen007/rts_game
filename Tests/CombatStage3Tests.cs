using BreadAndPowder.Sim;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Xunit;

namespace BreadAndPowder.Tests;

public sealed class CombatStage3Tests
{
    private static Balance Balance => TestData.Balance;

    private static Hex H(int col, int row) => Hex.FromOddROffset(col, row);

    private static string[] Row(int width) => new[] { new string('G', width) };

    private static Squad Player(Simulation sim, string name) =>
        sim.Squads.Single(s => s.Owner == Faction.Player && s.Name == name);

    private static Squad Enemy(Simulation sim, string name) =>
        sim.Squads.Single(s => s.Owner == Faction.Enemy && s.Name == name);

    // ------------------------------------------------------------ balance / terrain

    [Fact]
    public void Balance_LoadsStageThreeTerrainAndBattleNumbers()
    {
        Assert.Equal(30, Balance.Combat.BattleLingerTicks);
        SquadTypeDef pike = Balance.SquadTypes[SquadType.Pikeman];
        SquadTypeDef cav = Balance.SquadTypes[SquadType.Cavalry];
        SquadTypeDef bow = Balance.SquadTypes[SquadType.Archer];
        Assert.Equal('G', pike.FavoredTerrain);
        Assert.Equal(1150, pike.FavoredTerrainDamagePermille);
        Assert.Equal('F', cav.FavoredTerrain);
        Assert.Equal(1150, cav.FavoredTerrainDamagePermille);
        Assert.Equal('H', bow.FavoredTerrain);
        Assert.Equal(1200, bow.FavoredTerrainDamagePermille);
    }

    [Fact]
    public void FavoredTerrainMustExistInBalance()
    {
        JsonObject bad = JsonNode.Parse(TestData.ReadFile("balance.json"))!.AsObject();
        bad["squadTypes"]![0]!["favoredTerrain"] = "Z";
        Assert.Throws<InvalidDataException>(() => Balance.LoadFromJson(bad.ToJsonString()));
    }

    [Fact]
    public void ArcherOnHillsGetsTwentyPercentMoreDamage()
    {
        var grass = TestData.MakeSimulation(
            Row(6),
            typedSquads: new[] { ("Bow", 0, 0, "archer") },
            typedEnemySquads: new[] { ("Target", 2, 0, "archer") });
        var hills = TestData.MakeSimulation(
            new[] { new string('H', 1) + new string('G', 5) },
            typedSquads: new[] { ("Bow", 0, 0, "archer") },
            typedEnemySquads: new[] { ("Target", 2, 0, "archer") });

        int grassDamage = grass.PreviewDamageMilli(
            Player(grass, "Bow").Id, Enemy(grass, "Target").Id, out _);
        int hillDamage = hills.PreviewDamageMilli(
            Player(hills, "Bow").Id, Enemy(hills, "Target").Id, out _);

        Assert.Equal(64800, grassDamage);
        Assert.Equal(77760, hillDamage); // x1.20 from favoured hills
    }

    [Fact]
    public void CavalryInForestGetsFifteenPercentMoreDamage()
    {
        var grass = TestData.MakeSimulation(
            Row(6),
            typedSquads: new[] { ("Cav", 0, 0, "cavalry") },
            typedEnemySquads: new[] { ("Target", 1, 0, "archer") });
        var forest = TestData.MakeSimulation(
            new[] { new string('F', 1) + new string('G', 5) },
            typedSquads: new[] { ("Cav", 0, 0, "cavalry") },
            typedEnemySquads: new[] { ("Target", 1, 0, "archer") });

        int grassDamage = grass.PreviewDamageMilli(
            Player(grass, "Cav").Id, Enemy(grass, "Target").Id, out _);
        int forestDamage = forest.PreviewDamageMilli(
            Player(forest, "Cav").Id, Enemy(forest, "Target").Id, out _);

        Assert.Equal(103680, grassDamage);
        Assert.Equal(119232, forestDamage); // x1.15 from favoured forest
        Assert.True(grassDamage < forestDamage);
    }

    [Fact]
    public void PikemenBenefitFromPlainFieldsAndNotOtherTerrain()
    {
        var grass = TestData.MakeSimulation(
            Row(6),
            typedSquads: new[] { ("Pike", 0, 0, "pikeman") },
            typedEnemySquads: new[] { ("Target", 1, 0, "pikeman") });
        var swamp = TestData.MakeSimulation(
            new[] { new string('S', 1) + new string('G', 5) },
            typedSquads: new[] { ("Pike", 0, 0, "pikeman") },
            typedEnemySquads: new[] { ("Target", 1, 0, "pikeman") });

        int grassDamage = grass.PreviewDamageMilli(
            Player(grass, "Pike").Id, Enemy(grass, "Target").Id, out _);
        int swampDamage = swamp.PreviewDamageMilli(
            Player(swamp, "Pike").Id, Enemy(swamp, "Target").Id, out _);

        Assert.Equal(74520, grassDamage); // 64800 * 1.15 on plain grass
        Assert.Equal(64800, swampDamage); // no bonus on swamp
    }

    // ------------------------------------------------------------ engagement / guard

    [Fact]
    public void BeingAttackedPullsAPlainMoveSquadIntoTheFight()
    {
        var sim = TestData.MakeSimulation(
            Row(10),
            typedSquads: new[] { ("Blue", 0, 0, "pikeman") },
            typedEnemySquads: new[] { ("Red", 1, 0, "pikeman") });
        Squad blue = Player(sim, "Blue");
        Squad red = Enemy(sim, "Red");

        Assert.True(sim.IssueMoveOrder(blue.Id, H(6, 0)));
        Assert.Equal(SquadMoveMode.Move, blue.MoveMode);

        sim.Step();
        Assert.True(blue.HealthPermille < 1000); // red hit the moving squad
        Assert.Equal(red.Id, blue.EngageTargetId);
        Assert.False(blue.IsMoving); // stopped instead of walking on
        Assert.Equal(SquadMoveMode.Idle, blue.MoveMode);

        bool blueStruckBack = false;
        for (int i = 0; i < 20 && !blueStruckBack; i++)
        {
            sim.Step();
            blueStruckBack = sim.StrikesThisTick.Any(s => s.AttackerId == blue.Id);
        }
        Assert.True(blueStruckBack);
    }

    [Fact]
    public void BeingShotByAnArcherMakesAMeleeSquadEngageTheArcher()
    {
        var sim = TestData.MakeSimulation(
            Row(10),
            typedSquads: new[] { ("Pike", 0, 0, "pikeman") },
            typedEnemySquads: new[] { ("Bow", 3, 0, "archer") });
        Squad pike = Player(sim, "Pike");
        Squad bow = Enemy(sim, "Bow");

        sim.Step();
        Assert.True(pike.HealthPermille < 1000);
        Assert.Equal(bow.Id, pike.EngageTargetId);

        for (int i = 0; i < 60; i++) sim.Step();
        Assert.True(pike.Position != H(0, 0)); // chased the archer
        Assert.True(bow.HealthPermille < 1000); // and reached / struck it
    }

    [Fact]
    public void GuardingArcherStopsPatrolToShootInsteadOfWalkingPast()
    {
        var sim = TestData.MakeSimulation(
            new[] { new string('G', 8), new string('G', 8) },
            typedSquads: new[] { ("Guard", 0, 0, "archer") },
            typedEnemySquads: new[] { ("Target", 2, 0, "pikeman") });
        Squad guard = Player(sim, "Guard");
        Squad target = Enemy(sim, "Target");

        Assert.True(sim.IssueGuardOrder(
            new[] { guard.Id }, new HexEdge(H(0, 0), H(1, 0)), Faction.Player));
        Assert.True(guard.IsGuarding);

        bool fired = false;
        for (int i = 0; i < 40; i++)
        {
            sim.Step();
            if (sim.StrikesThisTick.Any(s =>
                    s.AttackerId == guard.Id && s.Kind == CombatAttackKind.Arrow))
                fired = true;
        }

        Assert.Equal(H(0, 0), guard.Position); // held instead of patrolling through the enemy
        Assert.True(fired); // guard archers actually shoot
        Assert.True(target.HealthPermille < 1000);
    }

    [Fact]
    public void GroupAttackMoveIntoEnemyOccupiedHexesOrdersEverySquad()
    {
        var sim = TestData.MakeSimulation(
            Row(12),
            typedSquads: new[]
            {
                ("A", 1, 0, "pikeman"),
                ("B", 2, 0, "pikeman"),
                ("C", 3, 0, "pikeman"),
            },
            typedEnemySquads: new[]
            {
                ("E1", 5, 0, "pikeman"),
                ("E2", 6, 0, "pikeman"),
                ("E3", 7, 0, "pikeman"),
            });
        int[] ids = sim.Squads.Where(s => s.Owner == Faction.Player).Select(s => s.Id).ToArray();

        Assert.True(sim.IssueGroupMove(ids, H(6, 0), Faction.Player, SquadMoveMode.AttackMove));
        Assert.All(ids, id => Assert.True(sim.GetSquad(id)!.IsMoving));
    }

    // ------------------------------------------------------------ archers / battles

    [Fact]
    public void ChasingArchersStopAtMaxRangeAndFireArrows()
    {
        var sim = TestData.MakeSimulation(
            Row(12),
            typedSquads: new[] { ("Bow", 0, 0, "archer") },
            typedEnemySquads: new[] { ("Target", 7, 0, "archer") });
        Squad bow = Player(sim, "Bow");
        Squad target = Enemy(sim, "Target");
        Assert.True(sim.IssueFocusOrder(new[] { bow.Id }, target.Id));

        bool arrow = false;
        for (int i = 0; i < 120; i++)
        {
            sim.Step();
            if (sim.StrikesThisTick.Any(s =>
                    s.AttackerId == bow.Id && s.Kind == CombatAttackKind.Arrow))
                arrow = true;
        }

        Assert.Equal(Balance.Combat.ArcherStillTicksBeforeShot, Balance.Combat.ArcherStillTicksBeforeShot);
        Assert.Equal(3, bow.Position.DistanceTo(target.Position)); // stopped at range 3
        Assert.False(bow.IsMoving);
        Assert.True(arrow);
    }

    [Fact]
    public void BattlePersistsBetweenAttackTicksAndStartsOnce()
    {
        var sim = TestData.MakeSimulation(
            Row(10),
            typedSquads: new[] { ("Blue", 0, 0, "pikeman") },
            typedEnemySquads: new[] { ("Red", 1, 0, "pikeman") });

        sim.Step(); // tick 1: first exchange
        Assert.Single(sim.Battles);
        int started = sim.Events.Count(e => e.Kind == SimEventKind.BattleStarted);
        Assert.Equal(1, started);

        bool sawQuietTick = false;
        for (int i = 0; i < 5; i++)
        {
            sim.Step();
            if (sim.StrikesThisTick.Count == 0) sawQuietTick = true;
            Assert.Single(sim.Battles); // still a battle between hits
        }
        Assert.True(sawQuietTick);
        Assert.Equal(started, sim.Events.Count(e => e.Kind == SimEventKind.BattleStarted));
    }

    [Fact]
    public void ArchersJoinTheBattleFromRange()
    {
        var sim = TestData.MakeSimulation(
            Row(10),
            typedSquads: new[] { ("Blue", 0, 0, "archer") },
            typedEnemySquads: new[] { ("Red", 3, 0, "archer") });

        sim.Step();
        Assert.Single(sim.Battles);
        Battle battle = sim.Battles[0];
        Assert.Equal(2, battle.ParticipantIds.Count);
        Assert.Equal(1, battle.PlayerCount);
        Assert.Equal(1, battle.EnemyCount);

        for (int i = 0; i < 5; i++)
        {
            sim.Step();
            Assert.Single(sim.Battles);
        }
    }

    // ------------------------------------------------------------ advantage preview

    [Fact]
    public void PreviewAdvantage_ReportsCounterAndTerrainAdvantage()
    {
        var duel = TestData.MakeSimulation(
            Row(8),
            typedSquads: new[] { ("Pike", 0, 0, "pikeman") },
            typedEnemySquads: new[] { ("Cav", 1, 0, "cavalry") });
        Squad pike = Player(duel, "Pike");
        Squad cav = Enemy(duel, "Cav");

        CombatAdvantagePreview pikeVsCav = duel.PreviewAdvantage(pike.Id, cav.Id);
        Assert.Equal(CombatAdvantageSide.Attacker, pikeVsCav.Side);
        Assert.Contains(pikeVsCav.Reasons, r => r.Contains("counter", StringComparison.OrdinalIgnoreCase));

        CombatAdvantagePreview cavVsPike = duel.PreviewAdvantage(cav.Id, pike.Id);
        Assert.Equal(CombatAdvantageSide.Defender, cavVsPike.Side);

        var flat = TestData.MakeSimulation(
            Row(6),
            typedSquads: new[] { ("Bow", 0, 0, "archer") },
            typedEnemySquads: new[] { ("Foe", 2, 0, "archer") });
        CombatAdvantagePreview even = flat.PreviewAdvantage(
            Player(flat, "Bow").Id, Enemy(flat, "Foe").Id);
        Assert.Equal(CombatAdvantageSide.Even, even.Side);

        var hills = TestData.MakeSimulation(
            new[] { new string('H', 1) + new string('G', 5) },
            typedSquads: new[] { ("Bow", 0, 0, "archer") },
            typedEnemySquads: new[] { ("Foe", 2, 0, "archer") });
        CombatAdvantagePreview hillAdv = hills.PreviewAdvantage(
            Player(hills, "Bow").Id, Enemy(hills, "Foe").Id);
        Assert.Equal(CombatAdvantageSide.Attacker, hillAdv.Side);
        Assert.Contains(hillAdv.Reasons, r => r.Contains("Hill", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void StateHashIncludesEngageTarget()
    {
        static Simulation Make() => TestData.MakeSimulation(
            Row(8),
            typedSquads: new[] { ("Blue", 0, 0, "pikeman") },
            typedEnemySquads: new[] { ("Red", 2, 0, "pikeman") });
        static Squad Blue(Simulation sim) => Player(sim, "Blue");
        static Squad Red(Simulation sim) => Enemy(sim, "Red");

        Simulation baseline = Make();
        Simulation same = Make();
        Assert.Equal(baseline.ComputeStateHash(), same.ComputeStateHash());

        Simulation engaged = Make();
        Blue(engaged).Engage(Red(engaged).Id);
        Assert.NotEqual(baseline.ComputeStateHash(), engaged.ComputeStateHash());
    }
}
