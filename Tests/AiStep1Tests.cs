using BreadAndPowder.Sim;
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Xunit;

namespace BreadAndPowder.Tests;

public sealed class AiStep1Tests
{
    private static Balance Balance => TestData.Balance;

    private static Hex H(int col, int row) => Hex.FromOddROffset(col, row);

    private static Simulation EnemyEconomySim(AiProfile profile = AiProfile.Builder)
    {
        var rows = new[] { new string('G', 20), new string('G', 20) };
        var sites = new[]
        {
            new TestSite("town", "enemy", "Enemy Town", 0, 0),
            new TestSite("farm", "enemy", "Enemy Farm", 2, 0),
            new TestSite("lumber", "enemy", "Enemy Lumber", 2, 1),
        };
        Simulation sim = TestData.MakeSimulation(rows, sites: sites);
        sim.RegisterAiController(new AiController(Faction.Enemy, profile, 4242));
        return sim;
    }

    private static Building Build(Simulation sim, string key, Hex target, Faction owner = Faction.Player)
    {
        Assert.True(
            sim.TryPlaceBuilding(key, target, owner, out Building? building, out BuildRejection rejection),
            rejection.ToString());
        Assert.NotNull(building);
        for (int i = 0; i < building!.Def.BuildTicks; i++) sim.Step();
        Assert.True(building.IsComplete);
        return building;
    }

    // ------------------------------------------------------------ balance

    [Fact]
    public void Balance_LoadsAiCadenceBudgetsAndProfiles()
    {
        AiRules ai = Balance.Ai;

        Assert.Equal(50, ai.StrategyTicks);
        Assert.Equal(200, ai.StanceMinTicks);
        Assert.Equal(1800, ai.FirstRaidTicks);
        Assert.Equal(4, ai.ThreatRadius);
        Assert.Equal(400, ai.MaxOpsPerTick);
        Assert.Equal(3, ai.MaxRoadCandidatesPerStrategy);
        Assert.Equal(20, ai.RoadHorizonTrips);
        Assert.Equal(128, ai.PathCacheSize);
        Assert.Equal(40, ai.TimberReserve);
        Assert.Equal(40, ai.FoodReserve);
        Assert.Equal(40, ai.IronReserve);
        Assert.Equal(18, ai.IronMineMaxDistance);

        Assert.Equal(3, ai.Profiles.Count);
        Assert.Equal(1400, ai.Profile(AiProfile.Builder).BuildRoad);
        Assert.Equal(1400, ai.Profile(AiProfile.Raider).Raid);
        Assert.Equal(1200, ai.Profile(AiProfile.Rusher).Siege);
        Assert.Equal(2, ai.Profile(AiProfile.Builder).TargetWarehouses);
        Assert.Equal(1, ai.Profile(AiProfile.Raider).TargetWarehouses);
    }

    [Fact]
    public void Balance_RejectsInvalidAiNumbers()
    {
        JsonObject bad = JsonNode.Parse(TestData.ReadFile("balance.json"))!.AsObject();
        bad["ai"]!["strategySeconds"] = 0;
        Assert.Throws<InvalidDataException>(() => Balance.LoadFromJson(bad.ToJsonString()));

        JsonObject badProfile = JsonNode.Parse(TestData.ReadFile("balance.json"))!.AsObject();
        badProfile["ai"]!["profiles"]!.AsObject().Remove("rusher");
        Assert.Throws<InvalidDataException>(() => Balance.LoadFromJson(badProfile.ToJsonString()));

        JsonObject badIron = JsonNode.Parse(TestData.ReadFile("balance.json"))!.AsObject();
        badIron["ai"]!["ironMineMaxDistance"] = 0;
        Assert.Throws<InvalidDataException>(() => Balance.LoadFromJson(badIron.ToJsonString()));
    }

    // ------------------------------------------------------------ economy

    [Fact]
    public void Ai_LinksExtractorsAndSupplyBuildingsThroughShipments()
    {
        Simulation sim = EnemyEconomySim();
        Building depot = Build(sim, "depot", H(5, 0), Faction.Enemy);

        // Strategy is chunked over 5 ticks (shipments execute on phase 4)
        // and commands take effect on the following tick.
        for (int i = 0; i < 6; i++) sim.Step();

        Assert.Contains(sim.Shipments, s =>
            s.Owner == Faction.Enemy &&
            s.Source.IsExtractor);
        Assert.Contains(sim.Shipments, s =>
            s.Owner == Faction.Enemy &&
            s.DestinationBuildingId == depot.Id &&
            !s.Source.IsExtractor);
        Assert.True(sim.FreeWagons(Faction.Enemy) < sim.WagonPoolCapacity(Faction.Enemy));
        Assert.All(sim.Shipments.Where(s => s.Owner == Faction.Enemy),
            s => Assert.True(s.WagonCount >= 1 && s.WagonCount <= 3));
    }

    [Fact]
    public void Ai_RecruitingAndBuildingSpendTheSameCostsAsAPlayer()
    {
        Simulation sim = EnemyEconomySim();
        sim.GetEconomy(Faction.Enemy).AddTimber(1000);
        Building town = sim.Buildings.Single(b => b.Owner == Faction.Enemy && b.Def.Key == "town");
        int timberBefore = sim.GetEconomy(Faction.Enemy).Timber;
        int foodBefore = town.FoodStock;

        for (int i = 0; i < 6; i++) sim.Step();

        // First strategy tick queues one squad and places one warehouse; the
        // commands are applied at the start of the next tick.
        Assert.InRange(timberBefore - sim.GetEconomy(Faction.Enemy).Timber, 20, 170);
        Assert.True(town.FoodStock < foodBefore);
        Assert.True(town.RecruitQueue.Count == 1 || sim.Squads.Any(s => s.Owner == Faction.Enemy));
        Assert.Contains(sim.Buildings, b => b.Owner == Faction.Enemy && b.Def.Key == "warehouse");

        for (int i = 0; i < 250; i++) sim.Step();
        Assert.Contains(sim.Squads, s => s.Owner == Faction.Enemy);
        Assert.True(sim.GetEconomy(Faction.Enemy).Timber >= 0);
    }

    [Fact]
    public void Ai_BuildsARoadWhenTheTimeSavingPaysForItself()
    {
        var rows = new[] { new string('G', 20) };
        var sites = new[]
        {
            new TestSite("town", "enemy", "Enemy Town", 0, 0),
            new TestSite("farm", "enemy", "Enemy Farm", 10, 0),
        };
        Simulation sim = TestData.MakeSimulation(rows, sites: sites);
        sim.GetEconomy(Faction.Enemy).AddTimber(1000);
        sim.RegisterAiController(new AiController(Faction.Enemy, AiProfile.Builder, 99));

        for (int i = 0; i < 400 && !sim.Roads.Projects.Any(p => p.Owner == Faction.Enemy); i++)
            sim.Step();

        Assert.Contains(sim.Roads.Projects, p => p.Owner == Faction.Enemy);

        for (int i = 0; i < 400; i++)
            sim.Step();

        Assert.Contains(sim.Roads.Segments.Values,
            s => s.Owner == Faction.Enemy && s.State == RoadSegmentState.Active);

        // The farm route is paved end to end.
        Assert.True(sim.Roads.HasActiveRoad(H(10, 0), H(9, 0)));
        Assert.True(sim.Roads.HasActiveRoad(H(1, 0), H(0, 0)));
    }

    // ------------------------------------------------------------ stance / budgets

    [Fact]
    public void Ai_StanceTurnsDefensiveWhenItsTownIsThreatened()
    {
        var rows = new[] { new string('G', 20), new string('G', 20) };
        var sites = new[] { new TestSite("town", "enemy", "Enemy Town", 0, 0) };
        Simulation sim = TestData.MakeSimulation(
            rows,
            squads: new[] { ("Raider", 2, 0) },
            sites: sites);
        AiController ai = new(Faction.Enemy, AiProfile.Builder, 7);
        sim.RegisterAiController(ai);

        sim.Step();

        Assert.Equal(AiStance.Defend, ai.Stance);
    }

    [Fact]
    public void Ai_StaysWithinItsOperationBudgetOnTheMainMap()
    {
        var sim = new Simulation(Balance, TestData.MainMap, seed: 7);
        AiController ai = new(Faction.Enemy, AiProfile.Builder, 1234);
        sim.RegisterAiController(ai);

        for (int i = 0; i < 600; i++) sim.Step();

        Assert.True(ai.MaxOpsObserved > 0);
        Assert.True(ai.MaxOpsObserved <= Balance.Ai.MaxOpsPerTick,
            $"observed {ai.MaxOpsObserved} ops, budget {Balance.Ai.MaxOpsPerTick}");
        Assert.True(ai.PathCacheCount <= Balance.Ai.PathCacheSize);
    }

    [Fact]
    public void Ai_IsDeterministicForTheSameSeed()
    {
        static (int Timber, int Shipments, string Roads) Run()
        {
            Simulation sim = EnemyEconomySim();
            for (int i = 0; i < 300; i++) sim.Step();
            string roads = string.Join(";",
                sim.Roads.Segments.Values
                    .OrderBy(s => s.Edge.A).ThenBy(s => s.Edge.B)
                    .Select(s => $"{s.Edge.A}>{s.Edge.B}:{s.State}"));
            return (sim.GetEconomy(Faction.Enemy).Timber, sim.Shipments.Count(s => s.Owner == Faction.Enemy), roads);
        }

        Assert.Equal(Run(), Run());
    }
}
