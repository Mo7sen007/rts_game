using BreadAndPowder.Sim;
using System;
using System.Linq;
using Xunit;

namespace BreadAndPowder.Tests;

public sealed class Milestone6Stage1Tests
{
    private static Balance Balance => TestData.Balance;

    private static Hex H(int col, int row) => Hex.FromOddROffset(col, row);

    private static (int Col, int Row) Offset(Hex hex)
    {
        (int col, int row) = hex.ToOddROffset();
        return (col, row);
    }

    private static Simulation Duel(
        string playerType,
        int playerCol,
        string enemyType,
        int enemyCol,
        string row = null!)
    {
        row ??= new string('G', 12);
        return TestData.MakeSimulation(
            new[] { row },
            typedSquads: new[] { ("Blue", playerCol, 0, playerType) },
            typedEnemySquads: new[] { ("Red", enemyCol, 0, enemyType) });
    }

    private static Squad Player(Simulation sim) =>
        sim.Squads.Single(s => s.Owner == Faction.Player);

    private static Squad Enemy(Simulation sim) =>
        sim.Squads.Single(s => s.Owner == Faction.Enemy);

    // ------------------------------------------------------------ balance

    [Fact]
    public void Balance_LoadsStageOneCombatNumbers()
    {
        CombatRules combat = Balance.Combat;

        Assert.Equal(4, combat.DamagePerSecond);
        Assert.Equal(100, combat.DamageVariancePermille);
        Assert.Equal(1600, combat.CounterDamagePermille);
        Assert.Equal(700, combat.CounteredDamagePermille);
        Assert.Equal(1200, combat.SuppliedDamagePermille);
        Assert.Equal(900, combat.SuppliedDefensePermille);
        Assert.Equal(750, combat.HungryDamagePermille);
        Assert.Equal(600, combat.StarvingDamagePermille);
        Assert.Equal(250, combat.RoutHealthPermille);
        Assert.Equal(1300, combat.RetreatSpeedPermille);
        Assert.Equal(750, combat.RetreatDamageTakenPermille);
        Assert.Equal(20, combat.MoveOutOfMeleeTicks);
        Assert.Equal(1250, combat.MoveOutOfMeleeDamageTakenPermille);
        Assert.Equal(15, combat.AttackIntervalTicks);
        Assert.Equal(10, combat.ArcherStillTicksBeforeShot);
        Assert.Equal(6, combat.RoutFleeRadius);
        Assert.Equal(2, combat.RegenPerSecond);
        Assert.Equal(20, combat.OutOfCombatTicks);
        Assert.Equal(3, combat.BattleRadius);

        Assert.Equal(1000, Balance.Squads.MaxHealthPermille);
        Assert.Equal(100, Balance.Squads.MaxHealthPermille / 10);

        SquadTypeDef pike = Balance.SquadTypes[SquadType.Pikeman];
        SquadTypeDef horse = Balance.SquadTypes[SquadType.Cavalry];
        SquadTypeDef bow = Balance.SquadTypes[SquadType.Archer];

        Assert.Equal(60, pike.FoodCost);
        Assert.Equal(20, pike.TimberCost);
        Assert.Equal(900, pike.SpeedPermille);
        Assert.Equal(1, pike.MeleeDamagePermille * 0 + 1); // melee units deal full damage
        Assert.Equal(1000, pike.MeleeDamagePermille);

        Assert.Equal(90, horse.FoodCost);
        Assert.Equal(30, horse.TimberCost);
        Assert.Equal(1600, horse.SpeedPermille);
        Assert.Equal(2, horse.MealSize);

        Assert.Equal(50, bow.FoodCost);
        Assert.Equal(40, bow.TimberCost);
        Assert.Equal(3, bow.Range);
        Assert.Equal(500, bow.MeleeDamagePermille);

        Assert.Equal(SquadType.Cavalry, pike.Counters);
        Assert.Equal(SquadType.Archer, horse.Counters);
        Assert.Equal(SquadType.Pikeman, bow.Counters);
        Assert.Equal(SquadType.Archer, pike.CounteredBy);
        Assert.Equal(SquadType.Pikeman, horse.CounteredBy);
        Assert.Equal(SquadType.Cavalry, bow.CounteredBy);

        Assert.Equal(150, Balance.Terrain['F'].DefensePermille);
        Assert.Equal(200, Balance.Terrain['H'].DefensePermille);
        Assert.Equal(300, Balance.Terrain['M'].DefensePermille);
        Assert.Equal(-100, Balance.Terrain['S'].DefensePermille);
        Assert.Equal(0, Balance.Terrain['G'].DefensePermille);
    }

    [Fact]
    public void MainMap_StartsWithAllThreeUnitTypesPerSide()
    {
        var sim = new Simulation(Balance, TestData.MainMap);

        Assert.Equal(6, sim.Squads.Count);
        Assert.Equal(3, sim.Squads.Count(s => s.Owner == Faction.Player));
        Assert.Equal(SquadType.Pikeman, sim.Squads.Single(s => s.Name == "1st Foot").Type);
        Assert.Equal(SquadType.Archer, sim.Squads.Single(s => s.Name == "2nd Foot").Type);
        Assert.Equal(SquadType.Cavalry, sim.Squads.Single(s => s.Name == "Ashford Riders").Type);
        Assert.Equal(SquadType.Pikeman, sim.Squads.Single(s => s.Name == "Ashford Guard").Type);
        Assert.Equal(SquadType.Cavalry, sim.Squads.Single(s => s.Name == "Hollow Riders").Type);
        Assert.Equal(SquadType.Archer, sim.Squads.Single(s => s.Name == "Hollow Bows").Type);
    }

    // ------------------------------------------------------------ damage rules

    [Fact]
    public void Damage_PikemenCounterCavalryAndCavalryIsPenalised()
    {
        var sim = Duel("pikeman", 0, "cavalry", 1);
        Squad pike = Player(sim);
        Squad horse = Enemy(sim);

        int pikeDamage = sim.PreviewDamageMilli(pike.Id, horse.Id, out CombatAttackKind pikeKind);
        int horseDamage = sim.PreviewDamageMilli(horse.Id, pike.Id, out CombatAttackKind horseKind);

        // Per hit * 1.2 supplied * 1.6 counter * 0.9 defender supplied
        // * 1.15 pikeman favoured terrain (plain grass).
        Assert.Equal(119232, pikeDamage);
        // 4000/tick * 1.2 supplied * 0.7 countered * 0.9 defender supplied.
        Assert.Equal(45360, horseDamage);
        Assert.Equal(CombatAttackKind.Melee, pikeKind);
        // Cavalry only reports Charge when an actual charge lands (Stage 2).
        Assert.Equal(CombatAttackKind.Melee, horseKind);

        Assert.True(pikeDamage > horseDamage);
    }

    [Fact]
    public void Damage_NoCounterMeansNeutralMultiplier()
    {
        var sim = Duel("archer", 0, "archer", 2);
        Squad blue = Player(sim);
        Squad red = Enemy(sim);

        Assert.Equal(64800, sim.PreviewDamageMilli(blue.Id, red.Id, out _));
        Assert.Equal(64800, sim.PreviewDamageMilli(red.Id, blue.Id, out _));
    }

    [Fact]
    public void Damage_ArchersShootAtRangeAndHalveInMelee()
    {
        var range = Duel("archer", 0, "archer", 3);
        Assert.Equal(64800, range.PreviewDamageMilli(Player(range).Id, Enemy(range).Id, out CombatAttackKind rangeKind));
        Assert.Equal(CombatAttackKind.Arrow, rangeKind);

        var melee = Duel("archer", 0, "archer", 1);
        Assert.Equal(32400, melee.PreviewDamageMilli(Player(melee).Id, Enemy(melee).Id, out CombatAttackKind meleeKind));
        Assert.Equal(CombatAttackKind.Melee, meleeKind);
    }

    [Fact]
    public void Damage_SupplyHungerAndRetreatModifiers()
    {
        var supplied = Duel("archer", 0, "archer", 2);
        Squad sBlue = Player(supplied);
        Squad sRed = Enemy(supplied);
        Assert.Equal(64800, supplied.PreviewDamageMilli(sBlue.Id, sRed.Id, out _));

        // A hungry attacker loses 25% damage but keeps the defender's fed bonus.
        sBlue.SetCarriedFood(0);
        Assert.Equal(SquadHungerState.Hungry, sBlue.HungerState);
        Assert.Equal(40500, supplied.PreviewDamageMilli(sBlue.Id, sRed.Id, out _));

        // A starving attacker loses 40%.
        sBlue.SetTicksWithoutFoodForTesting(Balance.Squads.HungryTicks);
        Assert.Equal(SquadHungerState.Starving, sBlue.HungerState);
        Assert.Equal(32400, supplied.PreviewDamageMilli(sBlue.Id, sRed.Id, out _));

        // A hungry defender no longer gets the 10% supplied defence.
        var hungryDefender = Duel("archer", 0, "archer", 2);
        Squad hBlue = Player(hungryDefender);
        Squad hRed = Enemy(hungryDefender);
        hRed.SetCarriedFood(0);
        Assert.Equal(72000, hungryDefender.PreviewDamageMilli(hBlue.Id, hRed.Id, out _));
    }

    [Fact]
    public void Damage_RetreatingSquadTakesLess()
    {
        var sim = TestData.MakeSimulation(
            new[] { new string('G', 6) },
            typedSquads: new[] { ("Blue", 1, 0, "archer") },
            typedEnemySquads: new[] { ("Red", 2, 0, "archer") });
        Squad blue = Player(sim);
        Squad red = Enemy(sim);

        int before = sim.PreviewDamageMilli(red.Id, blue.Id, out _);
        Assert.Equal(32400, before);
        Assert.Equal(1, sim.IssueRetreat(new[] { blue.Id }, Faction.Player));
        int after = sim.PreviewDamageMilli(red.Id, blue.Id, out _);

        Assert.True(blue.IsRetreating);
        Assert.Equal(before * 750 / 1000, after);
    }

    [Fact]
    public void Damage_TerrainDefenceAppliesToTheDefenderTile()
    {
        // Player archer at (0,0), enemy archer at (2,2) style distance is two
        // columns on the same row, so the enemy stands on the graded tile.
        int Mounted(string code)
        {
            string row = "GG" + code + new string('G', 9);
            var sim = TestData.MakeSimulation(
                new[] { row },
                typedSquads: new[] { ("Blue", 0, 0, "archer") },
                typedEnemySquads: new[] { ("Red", 2, 0, "archer") });
            return sim.PreviewDamageMilli(Player(sim).Id, Enemy(sim).Id, out _);
        }

        Assert.Equal(64800, Mounted("G"));
        Assert.Equal(55080, Mounted("F"));
        Assert.Equal(51840, Mounted("H"));
        Assert.Equal(45360, Mounted("M"));
        Assert.Equal(71280, Mounted("S"));
    }

    // ------------------------------------------------------------ health / fights

    [Fact]
    public void Combat_DamageKillsAtZeroHealthAndEmitsDeath()
    {
        var sim = Duel("pikeman", 0, "pikeman", 1);
        Squad blue = Player(sim);
        Squad red = Enemy(sim);
        Assert.Equal(1000, red.HealthPermille);

        red.SetHealth(4); // 0.4 HP, less than one tick of damage
        sim.Step();
        Assert.False(red.IsAlive);
        Assert.Null(sim.GetSquad(red.Id));
        Assert.Contains(sim.Events, e => e.Kind == SimEventKind.SquadDied);
        Assert.True(blue.IsAlive);

        int damage = sim.PreviewDamageMilli(blue.Id, red.Id, out _);
        Assert.Equal(0, damage); // dead squad can no longer be previewed
    }

    [Fact]
    public void Combat_UnitsAttackWithoutOrdersAndBothSidesLoseHealth()
    {
        var sim = Duel("pikeman", 0, "cavalry", 1);
        Squad pike = Player(sim);
        Squad horse = Enemy(sim);

        for (int i = 0; i < 31; i++) sim.Step(); // 31 = an attack tick (1, 16, 31)

        Assert.True(horse.HealthPermille < 1000);
        Assert.True(pike.HealthPermille < 1000);
        // Counter + 1.6x / 0.7x means the cavalry loses health much faster.
        Assert.True(horse.HealthPermille < pike.HealthPermille);
        Assert.NotEmpty(sim.StrikesThisTick);
        Assert.All(sim.StrikesThisTick, s => Assert.True(s.DamageMilliPermille > 0));
    }

    [Fact]
    public void Combat_SeededVarianceAndDeterminism()
    {
        static Simulation Run() => TestData.MakeSimulation(
            new[] { new string('G', 12) },
            typedSquads: new[] { ("Blue", 0, 0, "pikeman") },
            typedEnemySquads: new[] { ("Red", 1, 0, "cavalry") });

        var a = Run();
        var b = Run();
        for (int i = 0; i < 80; i++)
        {
            a.Step();
            b.Step();
        }

        Assert.Equal(a.Squads.Single(s => s.Id == 1).HealthPermille,
            b.Squads.Single(s => s.Id == 1).HealthPermille);
        Assert.Equal(a.Squads.Single(s => s.Id == 2).HealthPermille,
            b.Squads.Single(s => s.Id == 2).HealthPermille);
        Assert.Equal(
            a.StrikesThisTick.Select(s => s.DamageMilliPermille).ToArray(),
            b.StrikesThisTick.Select(s => s.DamageMilliPermille).ToArray());
    }

    [Fact]
    public void Combat_RoutAtQuarterHealthRunsToNearestFriendlyBuilding()
    {
        // Player pike is countered by the enemy archer and routs to the town at (3,0).
        var sim = TestData.MakeSimulation(
            new[] { new string('G', 4) },
            typedSquads: new[] { ("Blue", 1, 0, "pikeman") },
            typedEnemySquads: new[] { ("Red", 2, 0, "archer") });
        Squad blue = Player(sim);

        int guard = 0;
        while (!blue.IsRouting && guard++ < 400)
            sim.Step();

        Assert.True(blue.IsRouting);
        Assert.True(blue.HealthPermille <= Balance.Combat.RoutHealthPermille);
        Assert.NotEmpty(blue.Path);
        Assert.Equal(blue.Path[^1], H(3, 0));
        Assert.Contains(sim.Events, e => e.Kind == SimEventKind.SquadRouted);
        Assert.Contains(sim.Alerts, a => a.Kind == AlertKind.SquadRouted);

        // Uncontrollable while routing.
        Assert.False(sim.IssueMoveOrder(blue.Id, H(0, 0)));

        guard = 0;
        while (blue.IsRouting && guard++ < 200)
            sim.Step();

        Assert.False(blue.IsRouting);
        Assert.True(sim.IssueMoveOrder(blue.Id, H(0, 0)));
    }

    [Fact]
    public void Combat_RetreatOrderDisengagesAndStopsAttacking()
    {
        var sim = TestData.MakeSimulation(
            new[] { new string('G', 6) },
            typedSquads: new[] { ("Blue", 1, 0, "archer") },
            typedEnemySquads: new[] { ("Red", 2, 0, "archer") });
        Squad blue = Player(sim);
        Assert.Equal(1, sim.IssueRetreat(new[] { blue.Id }, Faction.Player));
        Assert.True(blue.IsRetreating);
        Assert.NotEmpty(blue.Path);
        Assert.Equal(blue.Path[^1], H(5, 0));

        // Uncontrollable while retreating.
        Assert.False(sim.IssueMoveOrder(blue.Id, H(0, 0)));
        Assert.False(sim.IssueFocusOrder(new[] { blue.Id }, Enemy(sim).Id));
        Assert.Equal(0, sim.IssueRetreat(new[] { blue.Id }, Faction.Player));

        sim.Step();
        Assert.DoesNotContain(sim.StrikesThisTick, s => s.AttackerId == blue.Id);
        Assert.Contains(sim.StrikesThisTick, s => s.TargetId == blue.Id);

        // Still retreating until it actually arrives at the fallback.
        int guard = 0;
        while (blue.IsRetreating && guard++ < 200) sim.Step();
        Assert.False(blue.IsRetreating);
        Assert.Equal(H(5, 0), blue.Position);
        Assert.True(sim.IssueMoveOrder(blue.Id, H(0, 0)));
    }

    [Fact]
    public void Combat_SuppliedSquadsHealOnlyOutOfCombat()
    {
        var calm = TestData.MakeSimulation(
            new[] { new string('G', 12) },
            typedSquads: new[] { ("Blue", 0, 0, "archer") });
        Squad fed = Player(calm);
        fed.SetHealth(600);
        for (int i = 0; i < 100; i++) calm.Step();
        Assert.True(fed.HealthPermille > 600);
        Assert.Equal(762, fed.HealthPermille);

        var hungrySim = TestData.MakeSimulation(
            new[] { new string('G', 12) },
            typedSquads: new[] { ("Blue", 0, 0, "archer") });
        Squad hungry = Player(hungrySim);
        hungry.SetHealth(600);
        hungry.SetCarriedFood(0);
        for (int i = 0; i < 100; i++) hungrySim.Step();
        Assert.Equal(600, hungry.HealthPermille);
    }

    // ------------------------------------------------------------ orders / UI data

    [Fact]
    public void FocusOrderTargetsTheChosenEnemyEvenWhenItIsNotNearest()
    {
        var sim = TestData.MakeSimulation(
            new[] { new string('G', 12), new string('G', 12) },
            typedSquads: new[] { ("Blue", 0, 0, "archer") },
            typedEnemySquads: new[]
            {
                ("Near", 2, 0, "archer"),
                ("Far", 2, 1, "archer"),
            });
        Squad blue = Player(sim);
        Squad near = sim.Squads.Single(s => s.Name == "Near");
        Squad far = sim.Squads.Single(s => s.Name == "Far");
        Assert.Equal(2, blue.Position.DistanceTo(near.Position));
        Assert.Equal(3, blue.Position.DistanceTo(far.Position));

        Assert.True(sim.IssueFocusOrder(new[] { blue.Id }, far.Id));
        Assert.Equal(far.Id, blue.FocusTargetId);
        sim.Step();
        CombatStrike shot = sim.StrikesThisTick.Single(s => s.AttackerId == blue.Id);
        Assert.Equal(far.Id, shot.TargetId);

        Assert.True(sim.IssueMoveOrder(blue.Id, H(0, 1)));
        Assert.Equal(0, blue.FocusTargetId);
    }

    [Fact]
    public void FocusOrderChasesATargetOutOfRange()
    {
        var sim = TestData.MakeSimulation(
            new[] { new string('G', 12) },
            typedSquads: new[] { ("Blue", 0, 0, "archer") },
            typedEnemySquads: new[] { ("Red", 8, 0, "archer") });
        Squad blue = Player(sim);
        Squad red = Enemy(sim);

        Assert.True(sim.IssueFocusOrder(new[] { blue.Id }, red.Id));
        Assert.True(blue.IsMoving);

        for (int i = 0; i < 10; i++) sim.Step();
        Assert.True(blue.Position.DistanceTo(red.Position) < 8);
    }

    [Fact]
    public void BattleClusterGroupsNearbySquadsAndStartsOnce()
    {
        Hex center = H(3, 1);
        (int c1, int r1) = Offset(center + new Hex(1, 0));
        (int c2, int r2) = Offset(center + new Hex(-1, 0));

        var sim = TestData.MakeSimulation(
            new[] { new string('G', 12), new string('G', 12), new string('G', 12) },
            typedSquads: new[]
            {
                ("Blue 1", c1, r1, "archer"),
                ("Blue 2", c2, r2, "archer"),
            },
            typedEnemySquads: new[] { ("Red", 3, 1, "pikeman") });

        sim.Step();

        Assert.Single(sim.Battles);
        Battle battle = sim.Battles[0];
        Assert.Equal(2, battle.PlayerCount);
        Assert.Equal(1, battle.EnemyCount);
        Assert.Equal(3, battle.ParticipantIds.Count);
        Assert.True(battle.PlayerHealth > 0);
        Assert.True(battle.EnemyHealth > 0);
        Assert.Contains(sim.Events, e => e.Kind == SimEventKind.BattleStarted);
        Assert.Contains(sim.Alerts, a => a.Kind == AlertKind.BattleStarted);

        int started = sim.Events.Count(e => e.Kind == SimEventKind.BattleStarted);
        for (int i = 0; i < 5; i++) sim.Step();
        Assert.Equal(started, sim.Events.Count(e => e.Kind == SimEventKind.BattleStarted));
    }

    // ------------------------------------------------------------ movement / economy

    [Fact]
    public void GroupMovePacesToSlowestAndCavalryRationsComeFromTheType()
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
                ("Pike", 0, 0, "pikeman"),
                ("Horse", 0, 1, "cavalry"),
                ("Bow", 0, 2, "archer"),
            });

        Assert.True(sim.IssueGroupMove(sim.Squads.Select(s => s.Id), H(5, 1)));

        // The group is capped to the pikemen's 0.9x speed, so cavalry and
        // archers do not run ahead.
        for (int i = 0; i < 5; i++) sim.Step();
        Assert.Equal(450, sim.Squads.Single(s => s.Name == "Pike").StepProgress);
        Assert.Equal(450, sim.Squads.Single(s => s.Name == "Horse").StepProgress);
        Assert.Equal(450, sim.Squads.Single(s => s.Name == "Bow").StepProgress);

        // One meal tick: cavalry eats two rations, the others one.
        for (int i = 5; i < 30; i++) sim.Step();
        Assert.Equal(5, sim.Squads.Single(s => s.Name == "Pike").CarriedFood);
        Assert.Equal(4, sim.Squads.Single(s => s.Name == "Horse").CarriedFood);
        Assert.Equal(5, sim.Squads.Single(s => s.Name == "Bow").CarriedFood);
    }
}
