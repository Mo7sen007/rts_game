using BreadAndPowder.Sim;
using System;
using System.Linq;
using Xunit;

namespace BreadAndPowder.Tests;

public sealed class AiBehaviorTests
{
    private static Balance Balance => TestData.Balance;

    private static Hex H(int col, int row) => Hex.FromOddROffset(col, row);

    [Fact]
    public void Ai_CapturesNeutralFarmThenAttacksAndWinsAgainstUndefendedPlayer()
    {
        var sim = TestData.MakeSimulation(
            new[] { new string('G', 14), new string('G', 14), new string('G', 14) },
            typedEnemySquads: new[] { ("Cinder Guard", 1, 0, "pikeman") },
            sites: new[]
            {
                new TestSite("town", "enemy", "Enemy Capital", 0, 0),
                new TestSite("farm", "neutral", "Neutral Farm", 3, 0),
            });
        AiController ai = new(Faction.Enemy, AiProfile.Builder, 42);
        sim.RegisterAiController(ai);

        bool farmCaptured = false;
        for (int i = 0; i < 3000 && sim.Winner is null; i++)
        {
            sim.Step();
            if (sim.Extractors.Any(e => e.Def.Key == "farm" && e.Position == H(3, 0) &&
                                        e.Owner == Faction.Enemy))
                farmCaptured = true;
        }

        Assert.True(farmCaptured, "AI never captured the neutral farm");
        Assert.Equal(Faction.Enemy, sim.Winner);
    }

    [Fact]
    public void Ai_RecallsMobileArmyWhenItsTownIsThreatened()
    {
        var sim = TestData.MakeSimulation(
            new[] { new string('G', 20), new string('G', 20) },
            typedSquads: new[] { ("Raider", 4, 0, "pikeman") },
            typedEnemySquads: new[] { ("Cinder Guard", 10, 0, "pikeman") },
            sites: new[] { new TestSite("town", "enemy", "Enemy Capital", 0, 0) });
        AiController ai = new(Faction.Enemy, AiProfile.Builder, 77);
        sim.RegisterAiController(ai);
        Squad guard = sim.Squads.Single(s => s.Owner == Faction.Enemy);

        for (int i = 0; i < 40; i++) sim.Step();

        Assert.Equal(AiStance.Defend, ai.Stance);
        Assert.True(guard.Position.ToOddROffset().Col < 10,
            $"guard did not move to defend: {guard.Position}");
    }

    [Fact]
    public void Ai_BuilderCanLeaveExpandOnceRaidWindowOpens()
    {
        // Water blocks the path to the player's far town, so the AI cannot just
        // win by marching; it stays alive while its stance evaluates after 180 s.
        var sim = TestData.MakeSimulation(
            new[] { "GGGGGGGGGGGGGGGGGG~G", "GGGGGGGGGGGGGGGGGG~G" },
            typedSquads: new[] { ("Scout", 15, 0, "pikeman") },
            typedEnemySquads: new[]
            {
                ("Cinder Guard", 1, 0, "pikeman"),
                ("Cinder Bows", 2, 0, "archer"),
            },
            sites: new[] { new TestSite("town", "enemy", "Enemy Capital", 0, 0) });
        AiController ai = new(Faction.Enemy, AiProfile.Builder, 91);
        sim.RegisterAiController(ai);

        for (int i = 0; i < Balance.Ai.FirstRaidTicks + 100 && sim.Winner is null; i++)
            sim.Step();

        Assert.NotEqual(AiStance.Expand, ai.Stance);
        Assert.NotEqual(AiStance.Defend, ai.Stance);
    }

    [Fact]
    public void Ai_ExpandsExtractorNetworkWhenLogisticsAreEstablished()
    {
        // Water isolates the player's far town so the AI must develop its economy.
        var rows = new[] { "GGGGGGGGGGGGGGGGGG~G", "GGGGGGGGGGGGGGGGGG~G" };
        var sites = new[]
        {
            new TestSite("town", "enemy", "Enemy Town", 0, 0),
            new TestSite("farm", "enemy", "Enemy Farm", 2, 0),
            new TestSite("lumber", "enemy", "Enemy Lumber", 2, 1),
        };
        Simulation sim = TestData.MakeSimulation(rows, sites: sites);
        AiController ai = new(Faction.Enemy, AiProfile.Builder, 4242);
        sim.RegisterAiController(ai);

        int initialFarms = sim.Extractors.Count(e => e.Owner == Faction.Enemy &&
                                                     e.Def.Resource == ResourceType.Food);
        for (int i = 0; i < 1800 && sim.Winner is null; i++) sim.Step();

        var farmCount = sim.Extractors.Count(e => e.Owner == Faction.Enemy &&
                                                   e.Def.Resource == ResourceType.Food);
        Assert.True(farmCount > initialFarms,
            $"AI never expanded its farm network: farms={farmCount} timber={sim.GetEconomy(Faction.Enemy).Timber} " +
            $"food={sim.Buildings.Where(b=>b.Owner==Faction.Enemy).Sum(b=>b.FoodStock)} " +
            $"extractors=[{string.Join(";", sim.Extractors.Where(e=>e.Owner==Faction.Enemy).Select(e=>$"{e.Def.Key}@{e.Position}"))}] " +
            $"buildings=[{string.Join(";", sim.Buildings.Where(b=>b.Owner==Faction.Enemy).Select(b=>$"{b.Def.Key}@{b.Position}"))}] " +
            $"shipments={sim.Shipments.Count(s=>s.Owner==Faction.Enemy)} freeWagons={sim.FreeWagons(Faction.Enemy)} " +
            $"tasks=[{string.Join(",", ai.LastTasks.Select(t=>t.Kind.ToString()))}] failed={ai.FailedCommands}");
        Assert.Contains(sim.Buildings, b => b.Owner == Faction.Enemy && b.Def.Key == "warehouse");
        Assert.Contains(sim.Buildings, b => b.Owner == Faction.Enemy && b.Def.Key == "depot");
    }
}
