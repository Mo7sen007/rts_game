using BreadAndPowder.Net;
using BreadAndPowder.Protocol;
using BreadAndPowder.Sim;
using System;
using System.Linq;
using Xunit;

namespace BreadAndPowder.Tests;

public sealed class RefactorGuardTests
{
    private static Balance Balance => TestData.Balance;

    private static Hex H(int col, int row) => Hex.FromOddROffset(col, row);

    [Fact]
    public void SimulationAssembly_DoesNotReferenceGodotOrNetOrGame()
    {
        string[] refs = typeof(Simulation).Assembly.GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty).ToArray();
        Assert.DoesNotContain(refs, n => n.Contains("Godot", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(refs, n => n.StartsWith("BreadAndPowder.Game", StringComparison.Ordinal));
        Assert.DoesNotContain(refs, n => n.StartsWith("BreadAndPowder.Net", StringComparison.Ordinal));
    }

    [Fact]
    public void NetAndProtocol_DoNotReferenceSimulation()
    {
        string[] netRefs = typeof(RelayServerCore).Assembly.GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty).ToArray();
        Assert.DoesNotContain(netRefs, n => n.StartsWith("BreadAndPowder.Sim", StringComparison.Ordinal));

        string[] protocolRefs = typeof(GameInfo).Assembly.GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty).ToArray();
        Assert.DoesNotContain(protocolRefs, n => n.StartsWith("BreadAndPowder.Sim", StringComparison.Ordinal));
        Assert.DoesNotContain(protocolRefs, n => n.Contains("Godot", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void GoldenScenario_StateHashesRemainStableAcrossRefactors()
    {
        var sim = TestData.MakeSimulation(
            new[]
            {
                "GGGGGGGGGGGGGGGGGGGGGGGG",
                "GGGGGGGGGGGGGGGGGGGGGGGG",
                "GGGGGGGGGGGGGGGGGGGGGGGG",
                "GGGGGGGGGGGGGGGGGGGGGGGG",
                "GGGGGGGGGGGGGGGGGGGGGGGG",
                "GGGGGGGGGGGGGGGGGGGGGGGG",
            },
            typedSquads: new[] { ("Blue", 3, 3, "pikeman"), ("Bows", 2, 4, "archer") },
            typedEnemySquads: new[] { ("Red", 20, 1, "pikeman"), ("Riders", 19, 0, "cavalry") },
            sites: new[]
            {
                new TestSite("town", "enemy", "Enemy Capital", 0, 0),
                new TestSite("farm", "neutral", "Neutral Farm", 8, 2),
                new TestSite("iron", "neutral", "Vein", 14, 3, 2000),
            });
        var ai = new AiController(Faction.Enemy, AiProfile.Builder, 1234);
        sim.RegisterAiController(ai);
        Squad blue = sim.Squads.Single(s => s.Name == "Blue");
        ulong hash200 = 0;
        ulong hash400 = 0;
        for (int tick = 1; tick <= 400; tick++)
        {
            if (tick == 5)
            {
                sim.SubmitCommand(Commands.GroupMove(
                    Faction.Player, new[] { blue.Id }, H(12, 2), SquadMoveMode.AttackMove));
            }
            if (tick == 120)
            {
                Building town = sim.Buildings.Single(b => b.Owner == Faction.Player && b.Def.Key == "town");
                sim.SubmitCommand(Commands.Recruit(Faction.Player, town.Id, SquadType.Pikeman));
            }
            sim.Step();
            if (tick == 200) hash200 = sim.ComputeStateHash();
            if (tick == 400) hash400 = sim.ComputeStateHash();
        }
        Assert.Equal(15346557522726447478UL, hash200);
        Assert.Equal(12227783264367252726UL, hash400);
    }

    [Fact]
    public void BuildingRoles_AreCentralizedOnDefinitionFlags()
    {
        Balance b = Balance;
        Assert.True(b.Buildings["town"].IsCapital);
        Assert.True(b.Buildings["town"].IsSettlement);
        Assert.True(b.Buildings["town"].CanReceiveExtractorShipment);
        Assert.True(b.Buildings["town"].IsDropSource);
        Assert.True(b.Buildings["settlement"].IsWarehouseTier);
        Assert.False(b.Buildings["settlement"].IsWarehouse);
        Assert.True(b.Buildings["warehouse"].IsWarehouse);
        Assert.True(b.Buildings["warehouse"].IsSupplyBuilding);
        Assert.True(b.Buildings["depot"].IsSupplyBuilding);
        Assert.True(b.Buildings["depot"].IsDropSource);
        Assert.False(b.Buildings["depot"].CanReceiveExtractorShipment);
        Assert.True(b.Buildings["depot"].CanReceiveBuildingShipment);
        Assert.True(b.Buildings["camp"].IsDepotTier);
        Assert.False(b.Buildings["camp"].IsDropSource);
        Assert.True(b.Buildings["camp"].IsFeedingBuilding);
        Assert.True(b.Buildings["siege_workshop"].IsSiegeWorkshop);
        Assert.False(b.Buildings["siege_workshop"].IsFeedingBuilding);
        Assert.True(b.Buildings["drop_point"].IsDropPoint);
        Assert.True(b.Buildings["drop_point"].IsFeedingBuilding);
        Assert.False(b.Buildings["drop_point"].CanReceiveBuildingShipment);
    }

    [Fact]
    public void DamageBreakdown_MatchesPreviewAndNamesFactors()
    {
        var sim = TestData.MakeSimulation(
            new[] { new string('G', 8) },
            typedSquads: new[] { ("Pike", 0, 0, "pikeman") },
            typedEnemySquads: new[] { ("Cav", 1, 0, "cavalry") });
        Squad pike = sim.Squads.Single(s => s.Name == "Pike");
        Squad cav = sim.Squads.Single(s => s.Name == "Cav");

        var factors = new System.Collections.Generic.List<BreadAndPowder.Sim.DamageFactor>();
        var breakdown = sim.ComputeDamageBreakdown(pike, cav, 1, 1000, factors: factors);
        int preview = sim.PreviewDamageMilli(pike.Id, cav.Id, out CombatAttackKind kind);

        Assert.Equal(preview, breakdown.FinalMilliPermille);
        Assert.Equal(kind, breakdown.Kind);
        Assert.Contains(factors, f => f.Key == "Counter");
    }

    [Fact]
    public void SectionHashes_AreDeterministicAndSensitiveToState()
    {
        var a = TestData.MakeSimulation(new[] { new string('G', 8) },
            typedSquads: new[] { ("Blue", 1, 0, "pikeman") });
        var b = TestData.MakeSimulation(new[] { new string('G', 8) },
            typedSquads: new[] { ("Blue", 1, 0, "pikeman") });

        var sectionsA = a.ComputeSectionHashes();
        var sectionsB = b.ComputeSectionHashes();
        Assert.Equal(7, sectionsA.Count);
        foreach (string key in sectionsA.Keys)
            Assert.Equal(sectionsA[key], sectionsB[key]);

        a.Step();
        var after = a.ComputeSectionHashes();
        Assert.Contains(sectionsA, kv => kv.Value != after[kv.Key]);
    }

    [Fact]
    public void CommandOutcomes_RecordAcceptedAndRejectedCommands()
    {
        var sim = TestData.MakeSimulation(new[] { "G~GG", "GGGG" },
            typedSquads: new[] { ("Blue", 0, 0, "pikeman") });
        Squad blue = sim.Squads.Single();

        sim.SubmitCommand(Commands.GroupMove(
            Faction.Player, new[] { blue.Id }, H(3, 0), SquadMoveMode.AttackMove));
        sim.SubmitCommand(Commands.GroupMove(
            Faction.Player, new[] { blue.Id }, H(1, 0), SquadMoveMode.AttackMove));
        sim.Step();
        sim.Step();

        Assert.Equal((1, 1), sim.CommandOutcomes[CommandKind.GroupMove]);
    }
}
