using BreadAndPowder.Sim;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace BreadAndPowder.Tests;

public sealed class CombatStage2Tests
{
    private static Balance Balance => TestData.Balance;

    private static Hex H(int col, int row) => Hex.FromOddROffset(col, row);

    private static string[] Row(int width) => new[] { new string('G', width) };

    private static Squad Player(Simulation sim, string name) =>
        sim.Squads.Single(s => s.Owner == Faction.Player && s.Name == name);

    private static Squad Enemy(Simulation sim, string name) =>
        sim.Squads.Single(s => s.Owner == Faction.Enemy && s.Name == name);

    /// <summary>Asserts an actual hit is a preview base times a permille multiplier with +/-10% variance.</summary>
    private static void AssertHit(int actual, long baseMilli, int multiplierPermille = 1000)
    {
        long low = baseMilli * multiplierPermille * 900 / 1_000_000 - 4;
        long high = baseMilli * multiplierPermille * 1100 / 1_000_000 + 4;
        Assert.InRange(actual, low, high);
    }

    // ------------------------------------------------------------ balance

    [Fact]
    public void Balance_LoadsStageTwoRoleNumbers()
    {
        CombatRules combat = Balance.Combat;
        Assert.Equal(2500, combat.ChargeDamagePermille);
        Assert.Equal(3, combat.ChargeMinHexes);
        Assert.Equal(100, combat.ChargeCooldownTicks);
        Assert.Equal(10, combat.BraceStillTicks);
        Assert.Equal(1500, combat.BraceDamagePermille);
        Assert.Equal(200, combat.VolleySlowPermille);
        Assert.Equal(20, combat.VolleySlowTicks);
    }

    // ------------------------------------------------------------ charge

    [Fact]
    public void CavalryChargesAfterThreeHexesAndDealsTwoAndAHalfOnFirstHit()
    {
        var sim = TestData.MakeSimulation(
            Row(12),
            typedSquads: new[] { ("Cav", 0, 0, "cavalry") },
            typedEnemySquads: new[] { ("Archer", 4, 0, "archer") });
        Squad cav = Player(sim, "Cav");
        Squad archer = Enemy(sim, "Archer");
        Assert.True(sim.IssueFocusOrder(new[] { cav.Id }, archer.Id));

        CombatStrike? first = null;
        int guard = 0;
        while (first is null && guard++ < 150)
        {
            sim.Step();
            first = sim.StrikesThisTick.FirstOrDefault(s => s.AttackerId == cav.Id);
        }
        Assert.NotNull(first);
        Assert.Equal(H(3, 0), cav.Position);
        Assert.Equal(CombatAttackKind.Charge, first!.Kind);
        Assert.False(first.ChargeCancelled);
        Assert.Equal(Balance.Combat.ChargeCooldownTicks, cav.ChargeCooldownTicks);
        Assert.Equal(0, cav.ChargeHexesMoved);

        // Base preview cav -> archer (counters archer) = 103680; charge = x2.5,
        // then seeded +/-10% variance.
        int basePreview = sim.PreviewDamageMilli(cav.Id, archer.Id, out _);
        Assert.Equal(103680, basePreview);
        AssertHit(first.DamageMilliPermille, basePreview, 2500);

        // The next hit is a normal melee hit, not another charge.
        CombatStrike? second = null;
        guard = 0;
        while (second is null && guard++ < 40)
        {
            sim.Step();
            second = sim.StrikesThisTick.FirstOrDefault(s => s.AttackerId == cav.Id);
        }
        Assert.NotNull(second);
        Assert.Equal(CombatAttackKind.Melee, second!.Kind);
        Assert.False(second.ChargeCancelled);
        AssertHit(second.DamageMilliPermille, basePreview);
    }

    [Fact]
    public void CavalryThatMovedLessThanThreeHexesDoesNotCharge()
    {
        var sim = TestData.MakeSimulation(
            Row(10),
            typedSquads: new[] { ("Cav", 0, 0, "cavalry") },
            typedEnemySquads: new[] { ("Archer", 2, 0, "archer") });
        Squad cav = Player(sim, "Cav");
        Squad archer = Enemy(sim, "Archer");
        Assert.True(sim.IssueFocusOrder(new[] { cav.Id }, archer.Id));

        CombatStrike? first = null;
        int guard = 0;
        while (first is null && guard++ < 100)
        {
            sim.Step();
            first = sim.StrikesThisTick.FirstOrDefault(s => s.AttackerId == cav.Id);
        }
        Assert.NotNull(first);
        Assert.Equal(H(1, 0), cav.Position); // moved one hex before contact
        Assert.Equal(CombatAttackKind.Melee, first!.Kind);
        Assert.Equal(0, cav.ChargeCooldownTicks);
        int basePreview = sim.PreviewDamageMilli(cav.Id, archer.Id, out _);
        AssertHit(first.DamageMilliPermille, basePreview);
    }

    [Fact]
    public void ChargeCooldownBlocksAnotherChargeUntilItExpiresAndNewDistanceIsMoved()
    {
        var sim = TestData.MakeSimulation(
            Row(12),
            typedSquads: new[] { ("Cav", 1, 0, "cavalry") },
            typedEnemySquads: new[] { ("Archer", 2, 0, "archer") });
        Squad cav = Player(sim, "Cav");

        // Enough movement, but the 10 s charge cooldown is still running.
        for (int i = 0; i < Balance.Combat.ChargeMinHexes; i++) cav.AddChargeHexMoved();
        cav.StartChargeCooldown(50);

        List<CombatStrike> CavStrikes()
        {
            var hits = new List<CombatStrike>();
            int guard = 0;
            while (hits.Count == 0 && guard++ < 40)
            {
                sim.Step();
                CombatStrike? hit = sim.StrikesThisTick.FirstOrDefault(s => s.AttackerId == cav.Id);
                if (hit is not null) hits.Add(hit);
            }
            return hits;
        }

        CombatStrike first = CavStrikes().Single();
        Assert.Equal(CombatAttackKind.Melee, first.Kind); // cooldown blocked the charge
        Assert.Equal(0, cav.ChargeHexesMoved); // approach was still consumed

        // Cooldown still > 0: move 3 hexes again, still no charge.
        for (int i = 0; i < Balance.Combat.ChargeMinHexes; i++) cav.AddChargeHexMoved();
        CombatStrike second = CavStrikes().Single();
        Assert.Equal(CombatAttackKind.Melee, second.Kind);
        Assert.Equal(0, cav.ChargeHexesMoved);

        // Keep refreshing movement; once the cooldown expires, the charge lands.
        bool sawCharge = false;
        for (int round = 0; round < 6 && !sawCharge; round++)
        {
            for (int i = 0; i < Balance.Combat.ChargeMinHexes; i++) cav.AddChargeHexMoved();
            CombatStrike hit = CavStrikes().Single();
            sawCharge = hit.Kind == CombatAttackKind.Charge;
        }
        Assert.True(sawCharge);
        Assert.Equal(Balance.Combat.ChargeCooldownTicks, cav.ChargeCooldownTicks);
    }

    // ------------------------------------------------------------ brace

    [Fact]
    public void BracedPikemanCancelsChargeAndDealsOneAndAHalfOnNextHit()
    {
        var sim = TestData.MakeSimulation(
            Row(12),
            typedSquads: new[] { ("Cav", 0, 0, "cavalry") },
            typedEnemySquads: new[] { ("Pike", 4, 0, "pikeman") });
        Squad cav = Player(sim, "Cav");
        Squad pike = Enemy(sim, "Pike");
        Assert.True(sim.IsBraced(pike));
        Assert.True(sim.IssueFocusOrder(new[] { cav.Id }, pike.Id));

        CombatStrike? charge = null;
        int guard = 0;
        while (charge is null && guard++ < 150)
        {
            sim.Step();
            charge = sim.StrikesThisTick.FirstOrDefault(s => s.AttackerId == cav.Id);
        }
        Assert.NotNull(charge);
        Assert.Equal(CombatAttackKind.Melee, charge!.Kind); // cancelled
        Assert.True(charge.ChargeCancelled);
        Assert.Equal(Balance.Combat.ChargeCooldownTicks, cav.ChargeCooldownTicks);
        Assert.True(pike.BraceBonusArmed); // armed after all strikes were computed

        int cavBase = sim.PreviewDamageMilli(cav.Id, pike.Id, out _);
        Assert.Equal(45360, cavBase); // cavalry is countered by pikemen
        AssertHit(charge.DamageMilliPermille, cavBase);

        // The pikeman's next hit deals 1.5x, then the bonus is consumed.
        CombatStrike? braceHit = null;
        guard = 0;
        while (braceHit is null && guard++ < 40)
        {
            sim.Step();
            braceHit = sim.StrikesThisTick.FirstOrDefault(s => s.AttackerId == pike.Id);
        }
        Assert.NotNull(braceHit);
        int pikeBase = sim.PreviewDamageMilli(pike.Id, cav.Id, out _);
        Assert.Equal(119232, pikeBase); // counter cavalry + favoured on grass
        AssertHit(braceHit!.DamageMilliPermille, pikeBase, 1500);
        Assert.False(pike.BraceBonusArmed);
    }

    [Fact]
    public void NonBracedPikemanDoesNotCancelACharge()
    {
        var sim = TestData.MakeSimulation(
            Row(12),
            typedSquads: new[] { ("Cav", 0, 0, "cavalry") },
            typedEnemySquads: new[] { ("Pike", 4, 0, "pikeman") });
        Squad cav = Player(sim, "Cav");
        Squad pike = Enemy(sim, "Pike");
        Assert.True(sim.IssueFocusOrder(new[] { cav.Id }, pike.Id));

        CombatStrike? charge = null;
        int guard = 0;
        while (charge is null && guard++ < 150)
        {
            // Keep the pikeman unbraced while the cavalry closes in.
            pike.ResetStillTicks();
            sim.Step();
            charge = sim.StrikesThisTick.FirstOrDefault(s => s.AttackerId == cav.Id);
        }
        Assert.NotNull(charge);
        Assert.Equal(CombatAttackKind.Charge, charge!.Kind);
        Assert.False(charge.ChargeCancelled);
        Assert.False(pike.BraceBonusArmed);

        int cavBase = sim.PreviewDamageMilli(cav.Id, pike.Id, out _);
        AssertHit(charge.DamageMilliPermille, cavBase, 2500);
    }

    [Fact]
    public void PikemanBracesAfterOneStillSecond()
    {
        var sim = TestData.MakeSimulation(
            Row(8),
            typedEnemySquads: new[] { ("Pike", 4, 0, "pikeman") });
        Squad pike = Enemy(sim, "Pike");

        pike.ResetStillTicks();
        Assert.False(sim.IsBraced(pike));

        for (int i = 0; i < Balance.Combat.BraceStillTicks - 1; i++)
            sim.Step();
        Assert.False(sim.IsBraced(pike));

        sim.Step();
        Assert.True(sim.IsBraced(pike));
    }

    // ------------------------------------------------------------ volley pressure

    [Fact]
    public void ArcherArrowsSlowPikemenByTwentyPercentForTwoSecondsAndDoNotStack()
    {
        var sim = TestData.MakeSimulation(
            new[] { new string('G', 12), new string('G', 12) },
            typedSquads: new[]
            {
                ("Bow 1", 0, 0, "archer"),
                ("Bow 2", 0, 1, "archer"),
            },
            typedEnemySquads: new[] { ("Pike", 2, 0, "pikeman") });
        Squad pike = Enemy(sim, "Pike");

        sim.Step();
        Assert.Equal(2, sim.StrikesThisTick.Count(
            s => s.TargetId == pike.Id && s.Kind == CombatAttackKind.Arrow));
        Assert.Equal(Balance.Combat.VolleySlowTicks, pike.SlowTicksRemaining);
        Assert.Equal(20, pike.SlowTicksRemaining); // refreshed, not stacked to 40

        // One slow is exactly -20% movement speed, not -36%.
        var control = TestData.MakeSimulation(
            Row(12),
            typedEnemySquads: new[] { ("Pike", 2, 0, "pikeman") });
        Squad controlPike = Enemy(control, "Pike");
        Assert.True(sim.IssueGroupMove(new[] { pike.Id }, H(8, 0), Faction.Enemy, SquadMoveMode.AttackMove));
        Assert.True(control.IssueGroupMove(new[] { controlPike.Id }, H(8, 0), Faction.Enemy, SquadMoveMode.AttackMove));
        sim.Step();
        control.Step();
        Assert.Equal(controlPike.StepProgress * 800 / 1000, pike.StepProgress);
    }

    [Fact]
    public void VolleySlowExpiresAfterTwoSeconds()
    {
        var sim = TestData.MakeSimulation(
            Row(12),
            typedSquads: new[] { ("Bow", 0, 0, "archer") },
            typedEnemySquads: new[] { ("Pike", 2, 0, "pikeman") });
        Squad pike = Enemy(sim, "Pike");
        Squad archer = Player(sim, "Bow");

        sim.Step();
        Assert.Equal(20, pike.SlowTicksRemaining);
        archer.StartAttackCooldown(1000); // prevent a refresh

        for (int i = 0; i < Balance.Combat.VolleySlowTicks - 1; i++)
            sim.Step();
        Assert.Equal(1, pike.SlowTicksRemaining);

        sim.Step();
        Assert.Equal(0, pike.SlowTicksRemaining);
    }

    [Fact]
    public void ArcherArrowsDoNotSlowOtherUnitTypes()
    {
        var sim = TestData.MakeSimulation(
            Row(12),
            typedSquads: new[] { ("Bow", 0, 0, "archer") },
            typedEnemySquads: new[] { ("OtherBow", 2, 0, "archer") });
        Squad other = Enemy(sim, "OtherBow");

        sim.Step();
        Assert.NotEmpty(sim.StrikesThisTick);
        Assert.Equal(0, other.SlowTicksRemaining);
    }

    // ------------------------------------------------------------ AI / hash

    [Fact]
    public void AiCavalryDoesNotTargetOrChargeABracedPikeman()
    {
        var rows = new[]
        {
            new string('G', 20),
            new string('G', 20),
            new string('G', 20),
            new string('G', 20),
        };
        var sites = new[] { new TestSite("town", "enemy", "Enemy Town", 0, 0) };
        var sim = TestData.MakeSimulation(
            rows,
            typedSquads: new[]
            {
                ("Pike", 5, 3, "pikeman"),
                ("Bow", 8, 1, "archer"),
            },
            typedEnemySquads: new[] { ("Cav", 3, 1, "cavalry") },
            sites: sites);
        sim.RegisterAiController(new AiController(Faction.Enemy, AiProfile.Builder, 4242));
        Squad cav = Enemy(sim, "Cav");
        Squad pike = Player(sim, "Pike");
        Squad bow = Player(sim, "Bow");
        Assert.True(sim.IsBraced(pike));

        bool focusedPike = false;
        bool focusedBow = false;
        bool chargeOnPike = false;
        bool cavStruckPike = false;
        for (int i = 0; i < 60; i++)
        {
            sim.Step();
            if (cav.FocusTargetId == pike.Id) focusedPike = true;
            if (cav.FocusTargetId == bow.Id) focusedBow = true;
            if (sim.StrikesThisTick.Any(s => s.AttackerId == cav.Id && s.TargetId == pike.Id))
            {
                cavStruckPike = true;
                if (sim.StrikesThisTick.Any(s =>
                        s.AttackerId == cav.Id && s.TargetId == pike.Id &&
                        s.Kind == CombatAttackKind.Charge))
                    chargeOnPike = true;
            }
        }

        Assert.False(focusedPike);
        Assert.False(chargeOnPike);
        Assert.False(cavStruckPike);
        Assert.True(focusedBow); // the AI picks the archer instead
    }

    [Fact]
    public void StateHashIncludesStageTwoCombatState()
    {
        static Simulation Make() => TestData.MakeSimulation(
            new[] { new string('G', 8), new string('G', 8) },
            typedSquads: new[] { ("Cav", 1, 0, "cavalry"), ("Pike", 1, 1, "pikeman") });
        static Squad Cav(Simulation sim) => sim.Squads.Single(s => s.Type == SquadType.Cavalry);
        static Squad Pike(Simulation sim) => sim.Squads.Single(s => s.Type == SquadType.Pikeman);

        Simulation baseline = Make();
        Simulation same = Make();
        Assert.Equal(baseline.ComputeStateHash(), same.ComputeStateHash());

        Simulation moved = Make();
        Cav(moved).AddChargeHexMoved();
        Assert.NotEqual(baseline.ComputeStateHash(), moved.ComputeStateHash());

        Simulation cooldown = Make();
        Cav(cooldown).StartChargeCooldown(50);
        Assert.NotEqual(baseline.ComputeStateHash(), cooldown.ComputeStateHash());

        Simulation brace = Make();
        Pike(brace).ArmBraceBonus();
        Assert.NotEqual(baseline.ComputeStateHash(), brace.ComputeStateHash());

        Simulation slow = Make();
        Pike(slow).ApplySlow(20);
        Assert.NotEqual(baseline.ComputeStateHash(), slow.ComputeStateHash());
    }
}
