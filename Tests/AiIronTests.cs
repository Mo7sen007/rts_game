using BreadAndPowder.Sim;
using System.Linq;
using Xunit;

namespace BreadAndPowder.Tests;

public sealed class AiIronTests
{
    [Fact]
    public void EnemyAi_BuildsAnIronMineAndHaulsIron()
    {
        var rows = new[] { new string('G', 20), new string('G', 20) };
        var sites = new[]
        {
            new TestSite("town", "enemy", "Enemy Town", 0, 0),
            new TestSite("farm", "enemy", "Enemy Farm", 2, 0),
            new TestSite("lumber", "enemy", "Enemy Lumber", 2, 1),
            new TestSite("iron", "neutral", "Enemy Vein", 8, 0, 200),
        };
        Simulation sim = TestData.MakeSimulation(rows, sites: sites);
        sim.RegisterAiController(new AiController(Faction.Enemy, AiProfile.Builder, 991));

        for (int i = 0; i < 4000; i++) sim.Step();

        Assert.Contains(sim.Extractors,
            e => e.Owner == Faction.Enemy && e.Def.Resource == ResourceType.Iron);
        Assert.True(sim.GetEconomy(Faction.Enemy).Iron > 0,
            $"iron={sim.GetEconomy(Faction.Enemy).Iron} " +
            $"extractors={sim.Extractors.Count(e => e.Owner == Faction.Enemy)} " +
            $"timber={sim.GetEconomy(Faction.Enemy).Timber}");
    }

    [Fact]
    public void EnemyAi_ExpandsToAContestedVeinOnIronMarches()
    {
        HexMap map = HexMap.LoadFromJson(
            TestData.ReadFile("maps/iron_marches.json"), TestData.Balance);
        var sim = new Simulation(TestData.Balance, map);
        sim.RegisterAiController(new AiController(Faction.Enemy, AiProfile.Builder, 12345));

        for (int i = 0; i < 6000; i++) sim.Step();

        Assert.Contains(sim.Extractors,
            e => e.Owner == Faction.Enemy && e.Def.Resource == ResourceType.Iron);
        Assert.True(sim.GetEconomy(Faction.Enemy).Iron > 0,
            $"iron={sim.GetEconomy(Faction.Enemy).Iron} tick={sim.TickCount}");
    }
}
