using BreadAndPowder.Sim;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace BreadAndPowder.Tests;

public sealed class Milestone4Tests
{
    private static Balance Balance => TestData.Balance;

    private static Hex H(int col, int row) => Hex.FromOddROffset(col, row);

    private static TestSite Farm(int col, int row, string owner = "player") =>
        new("farm", owner, "Farm", col, row);

    private static TestSite Lumber(int col, int row, string owner = "player") =>
        new("lumber", owner, "Lumber camp", col, row);

    private static void StepUntil(Simulation sim, Func<bool> condition, int maxTicks = 5000)
    {
        for (int i = 0; i < maxTicks && !condition(); i++)
            sim.Step();
        Assert.True(condition(), "condition was not reached in time");
    }

    private static Shipment AddShipment(
        Simulation sim,
        RouteEndpoint source,
        int destinationId,
        int wagons = 1,
        CutPolicy cutPolicy = CutPolicy.Detour,
        IReadOnlyList<Hex>? waypoints = null)
    {
        Assert.True(sim.TryCreateShipment(
            Faction.Player, source, destinationId, wagons, ShipmentPriority.Normal,
            cutPolicy, waypoints ?? Array.Empty<Hex>(), out Shipment? shipment, out ShipmentRejection rejection),
            rejection.ToString());
        return shipment!;
    }

    [Fact]
    public void MainMap_StartsWithExtractorsAndEnemyShipments()
    {
        var sim = new Simulation(Balance, TestData.MainMap);

        Assert.Equal(4, sim.Extractors.Count);
        Assert.Equal(2, sim.Extractors.Count(e => e.Owner == Faction.Player));
        Assert.Equal(2, sim.Extractors.Count(e => e.Owner == Faction.Enemy));
        Assert.All(sim.Extractors, e => Assert.Equal(60, e.Buffer));

        // Enemy logistics come from the map JSON: 4 routes using 5 of 6 wagons.
        Assert.Equal(4, sim.Shipments.Count);
        Assert.All(sim.Shipments, s => Assert.Equal(Faction.Enemy, s.Owner));
        Assert.Equal(5, sim.EnemyWagonCount());
        Assert.Equal(6, sim.WagonPoolCapacity(Faction.Enemy));
        Assert.Equal(1, sim.FreeWagons(Faction.Enemy));

        // No player wagons exist until the player creates a shipment.
        Assert.DoesNotContain(sim.EnumerateWagons(), w => w.Owner == Faction.Player);
        Assert.Equal(6, sim.WagonPoolCapacity(Faction.Player));
        Assert.Equal(6, sim.FreeWagons(Faction.Player));
    }

    [Fact]
    public void Extractor_ProducesIntoBufferAndStopsAtCapacityUntilHauled()
    {
        var sim = TestData.MakeSimulation(
            new[] { "GG~GG" },
            sites: new[] { Farm(0, 0) });
        Extractor extractor = sim.Extractors.Single();

        Assert.Equal(60, extractor.Buffer);
        for (int i = 0; i < 5; i++) sim.Step();
        Assert.Equal(61, extractor.Buffer);

        for (int i = 0; i < 5; i++) sim.Step();
        Assert.Equal(62, extractor.Buffer);

        for (int i = 0; i < 1000; i++) sim.Step();
        Assert.Equal(120, extractor.Buffer);
        for (int i = 0; i < 200; i++) sim.Step();
        Assert.Equal(120, extractor.Buffer);
    }

    [Fact]
    public void Shipment_LoadsForThreeSecondsThenMovesOffroadAndUnloadsOnArrival()
    {
        var sim = TestData.MakeSimulation(
            new[] { "GGG" },
            sites: new[] { Lumber(0, 0) });
        Extractor lumber = sim.Extractors.Single();
        Building town = sim.Buildings.Single(b => b.Def.Key == "town"); // at (2,0)
        Shipment shipment = AddShipment(
            sim, RouteEndpoint.FromExtractor(lumber.Id), town.Id);

        ShipmentWagon wagon = shipment.Wagons.Single();
        Assert.Equal(ShipmentWagonState.AtSource, wagon.State);
        Assert.Equal(200, sim.GetEconomy(Faction.Player).Timber);

        sim.Step(); // tick 1: loading starts, cargo leaves the buffer immediately
        Assert.Equal(ShipmentWagonState.Loading, wagon.State);
        Assert.Equal(60, wagon.Cargo);
        Assert.Equal(0, lumber.Buffer);
        Assert.Equal(0, wagon.StepProgress); // loading holds the wagon at the source

        for (int i = 0; i < 29; i++) sim.Step(); // tick 30: still loading
        Assert.Equal(ShipmentWagonState.Loading, wagon.State);
        Assert.Equal(1, wagon.TimerTicks);
        Assert.Equal(200, sim.GetEconomy(Faction.Player).Timber);

        sim.Step(); // tick 31: loading done (30 ticks = 3 s), outbound
        Assert.Equal(ShipmentWagonState.Outbound, wagon.State);
        Assert.True(wagon.IsMoving);

        // Off-road grass: 0.8 hexes/s, so two hexes take 25 ticks (2.5 s).
        for (int i = 0; i < 24; i++) sim.Step(); // tick 55
        Assert.Equal(ShipmentWagonState.Outbound, wagon.State);
        Assert.Equal(H(1, 0), wagon.Position);

        sim.Step(); // tick 56: arrives and delivers immediately
        Assert.Equal(ShipmentWagonState.Unloading, wagon.State);
        Assert.Equal(H(2, 0), wagon.Position);
        Assert.Equal(10, wagon.TimerTicks);
        Assert.Equal(260, sim.GetEconomy(Faction.Player).Timber); // stock changes on arrival
        Assert.Equal(0, wagon.Cargo);

        for (int i = 0; i < 9; i++) sim.Step();
        Assert.Equal(ShipmentWagonState.Unloading, wagon.State);
        Assert.Equal(260, sim.GetEconomy(Faction.Player).Timber);

        sim.Step(); // unload beat over
        Assert.Equal(ShipmentWagonState.Returning, wagon.State);
    }

    [Fact]
    public void Shipment_FoodDeliveryGrowsTownStockAndSupplyField()
    {
        var sim = TestData.MakeSimulation(
            new[] { new string('G', 40) },
            sites: new[] { Farm(5, 0) });
        Building town = sim.Buildings.Single(b => b.Owner == Faction.Player); // at (39,0)
        Extractor farm = sim.Extractors.Single();

        // Town full coverage is 8.8 hexes; at 100 food (120 band) the effective field is 1 hex.
        // Forget the seeded full-stock band first: this test checks raw stock-to-field mapping.
        town.ConsumeFood(200);
        sim.Supply.ResetHeldFields();
        sim.Supply.Recompute(sim.Buildings);
        Assert.Equal(100, town.FoodStock);
        Assert.Equal(SupplyCellState.Lost, sim.Supply.Overlay[H(37, 0)]); // 2 hexes: full only
        Assert.DoesNotContain(H(37, 0), town.FieldHexes);
        Assert.Contains(H(37, 0), town.FullFieldHexes);
        Assert.False(sim.Supply.Overlay.ContainsKey(H(30, 0))); // 9 hexes: beyond full coverage too

        AddShipment(sim, RouteEndpoint.FromExtractor(farm.Id), town.Id);

        // Three 60-food deliveries take the town to 280 food: 2 effective hexes.
        StepUntil(sim, () => town.FoodStock >= 280, 3000);
        Assert.True(town.FoodStock >= 280);
        Assert.Equal(SupplyCellState.Linked, sim.Supply.Overlay[H(37, 0)]); // now effective
        Assert.Equal(SupplyCellState.Linked, sim.Supply.Overlay[H(38, 0)]);
        Assert.Equal(SupplyCellState.Lost, sim.Supply.Overlay[H(36, 0)]);   // 3 hexes: still lost
    }

    [Fact]
    public void Shipment_SourceBuildingStockIsHauledToAnotherSupplyBuilding()
    {
        var sim = TestData.MakeSimulation(new[] { "GGGGGGGGGG" });
        Building town = sim.Buildings.Single(b => b.Def.Key == "town"); // at (9,0)
        Assert.True(sim.TryPlaceBuilding("depot", H(2, 0), Faction.Player, out Building? depot, out _));
        for (int i = 0; i < 300; i++) sim.Step();
        Assert.True(depot!.IsComplete);
        Assert.Equal(140, sim.GetEconomy(Faction.Player).Timber);

        AddShipment(sim, RouteEndpoint.FromBuilding(town.Id), depot.Id);

        // 7 off-road hexes each way; the town loses food to the wagon and the
        // depot receives it with its 10% depot waste.
        StepUntil(sim, () => depot.FoodStock > 0, 600);
        Assert.Equal(54, depot.FoodStock); // 60 loaded, 10% depot waste
        Assert.True(town.FoodStock < 300);
    }

    [Fact]
    public void Shipment_TimberIsOnlySpendableAfterReachingTownOrWarehouse()
    {
        var sim = TestData.MakeSimulation(
            new[] { "GGGGG" },
            sites: new[] { Lumber(0, 0) });
        Extractor lumber = sim.Extractors.Single();
        Building town = sim.Buildings.Single(b => b.Def.Key == "town");
        Shipment shipment = AddShipment(sim, RouteEndpoint.FromExtractor(lumber.Id), town.Id);

        for (int i = 0; i < 20; i++) sim.Step();
        Assert.Equal(200, sim.GetEconomy(Faction.Player).Timber); // riding on the wagon
        Assert.Equal(60, shipment.Wagons.Single().Cargo);

        StepUntil(sim, () => sim.GetEconomy(Faction.Player).Timber > 200, 400);
        Assert.Equal(260, sim.GetEconomy(Faction.Player).Timber);
    }

    [Fact]
    public void Squad_FeedsFromFieldAndGetsSpeedBonus()
    {
        // Town at (39,0) with 300 food covers 3 effective hexes: (36..39,0). The squad stands at the edge.
        var sim = TestData.MakeSimulation(
            new[] { new string('G', 40) },
            typedSquads: new[] { ("Fed", 36, 0, "archer") });
        Squad squad = sim.Squads.Single();
        Building town = sim.Buildings.Single(b => b.Def.Key == "town");
        town.AddFood(40); // keep the 3-hex edge under the larger capacity
        sim.Supply.Recompute(sim.Buildings);
        squad.SetCarriedFood(3);

        // One meal every 3 s (30 ticks): town 300 -> 299 food drops the band 320 -> 280,
        // which still covers 3 hexes (budget 3080), so the edge squad stays supported.
        for (int i = 0; i < 29; i++) sim.Step();
        Assert.Equal(3, squad.CarriedFood);
        sim.Step();

        Assert.Equal(339, town.FoodStock);
        Assert.Equal(squad.MaxCarriedFood, squad.CarriedFood);
        Assert.True(squad.IsSupported);
        Assert.Equal(SquadHungerState.Normal, squad.HungerState);

        Assert.True(sim.IssueMoveOrder(squad.Id, H(37, 0)));
        for (int i = 0; i < 8; i++) sim.Step();
        Assert.Equal(H(36, 0), squad.Position);
        Assert.Equal(960, squad.StepProgress);

        sim.Step();
        Assert.Equal(H(37, 0), squad.Position);
        Assert.False(squad.IsMoving);
    }

    [Fact]
    public void Squad_HungerPenaltyIsWaivedWhenHeadingToSupply()
    {
        var penaltySim = TestData.MakeSimulation(
            new[] { new string('G', 40) },
            typedSquads: new[] { ("Hungry", 0, 0, "archer") });
        Squad penaltySquad = penaltySim.Squads.Single();
        penaltySquad.SetCarriedFood(0);
        Assert.True(penaltySim.IssueMoveOrder(penaltySquad.Id, H(10, 0)));

        for (int i = 0; i < 10; i++) penaltySim.Step();
        Assert.Equal(H(0, 0), penaltySquad.Position);
        Assert.Equal(750, penaltySquad.StepProgress);
        Assert.True(penaltySquad.IsHungry);
        Assert.False(penaltySquad.IsHeadingToSupply);

        for (int i = 0; i < 4; i++) penaltySim.Step();
        Assert.Equal(H(1, 0), penaltySquad.Position);

        var supplySim = TestData.MakeSimulation(
            new[] { new string('G', 40) },
            typedSquads: new[] { ("Retreating", 0, 0, "archer") });
        Squad supplySquad = supplySim.Squads.Single();
        supplySquad.SetCarriedFood(0);
        // H(37,0) is 2 hexes from the town at (39,0): inside its 3-hex effective field at 300 food.
        Assert.True(supplySim.IssueMoveOrder(supplySquad.Id, H(37, 0)));
        Assert.True(supplySquad.IsHeadingToSupply);

        for (int i = 0; i < 10; i++) supplySim.Step();
        Assert.Equal(H(1, 0), supplySquad.Position);
        Assert.Equal(0, supplySquad.StepProgress);
        Assert.True(supplySquad.IsHungry);
    }

    [Fact]
    public void Squad_StarvesAndDiesOnSchedule()
    {
        var sim = TestData.MakeSimulation(
            new[] { new string('G', 40) },
            squads: new[] { ("Doomed", 0, 0) });
        // Empty the town so routing there cannot feed the squad; it still starves.
        Building town = sim.Buildings.Single(b => b.Def.Key == "town");
        town.ConsumeFood(town.FoodStock);
        Squad squad = sim.Squads.Single();
        int id = squad.Id;
        squad.SetCarriedFood(1);

        // Meal tick after 3 s empties the last ration.
        for (int i = 0; i < 30; i++) sim.Step();
        Assert.Equal(0, squad.CarriedFood);
        Assert.Equal(1, squad.TicksWithoutFood);
        Assert.True(squad.IsHungry);
        Assert.Contains(sim.Events, e => e.Kind == SimEventKind.SquadHungry);
        Assert.Contains(sim.Alerts, a => a.Kind == AlertKind.ArmyHungry);

        for (int i = 0; i < 448; i++) sim.Step();
        Assert.Equal(1000, squad.HealthPermille);

        sim.Step();
        Assert.Equal(980, squad.HealthPermille);
        Assert.Equal(450, squad.TicksWithoutFood);
        Assert.True(squad.IsStarving);

        for (int i = 0; i < 50; i++) sim.Step();
        Assert.Equal(960, squad.HealthPermille);

        int guard = 0;
        while (sim.GetSquad(id) is not null && guard++ < 6000)
            sim.Step();

        Assert.Null(sim.GetSquad(id));
        Assert.Empty(sim.Squads);
        Assert.Contains(sim.Events, e => e.Kind == SimEventKind.SquadHungry);
        Assert.Contains(sim.Events, e => e.Kind == SimEventKind.SquadStarving);
        Assert.Contains(sim.Events, e => e.Kind == SimEventKind.SquadDied);
    }

    [Fact]
    public void Raid_DestroysShipmentWagonDropsLootAndWagonReturnsAfterFifteenSeconds()
    {
        var sim = TestData.MakeSimulation(
            new[] { new string('G', 10) },
            sites: new[] { Farm(0, 0) },
            enemySquads: new[] { ("Raider", 5, 0) });
        Extractor farm = sim.Extractors.Single();
        Building town = sim.Buildings.Single(b => b.Def.Key == "town"); // at (9,0)
        Squad raider = sim.Squads.Single();
        raider.SetCarriedFood(0);

        Shipment shipment = AddShipment(sim, RouteEndpoint.FromExtractor(farm.Id), town.Id);
        Assert.Single(shipment.Wagons);

        // Wagon leaves the farm and drives into the raider's reach.
        StepUntil(sim, () => shipment.WagonsAlive == 0, 200);
        Assert.Empty(shipment.Wagons);
        Assert.Equal(1, shipment.RespawningWagons);
        Assert.Equal(1, shipment.WagonsAccountedFor);

        LootCrate crate = sim.LootCrates.Single();
        // The raider starts eating loot on the same tick the crate drops.
        Assert.Equal(60, crate.Food + raider.CarriedFood);
        Assert.True(crate.Food > 0);
        Assert.Contains(sim.Events, e =>
            e.Kind == SimEventKind.WagonDestroyed && e.Faction == Faction.Player);

        int crateFoodAtDrop = crate.Food;
        for (int i = 0; i < 5; i++) sim.Step();
        Assert.True(raider.CarriedFood > 0);
        Assert.True(crate.Food < crateFoodAtDrop);

        // 15 s later (150 ticks after destruction) the wagon is back at the source.
        long destroyedTick = sim.Events.Single(e => e.Kind == SimEventKind.WagonDestroyed).Tick;
        StepUntil(sim, () => shipment.WagonsAlive == 1, 200);
        Assert.True(sim.TickCount - destroyedTick >= 150);
        Assert.Equal(0, shipment.RespawningWagons);
        ShipmentWagon replacement = shipment.Wagons.Single();
        Assert.Equal(farm.Position, replacement.Position);
        Assert.Equal(ShipmentWagonState.AtSource, replacement.State);
    }

    [Fact]
    public void NewWarehouse_StartsEmptyAndIsFilledByFarmShipment()
    {
        var sim = TestData.MakeSimulation(
            new[] { new string('G', 12) },
            sites: new[] { Farm(0, 0) });
        Extractor farm = sim.Extractors.Single();
        Building town = sim.Buildings.Single(b => b.Def.Key == "town");

        Hex target = H(5, 0);
        Assert.True(sim.TryPlaceBuilding(
            "warehouse", target, Faction.Player, out Building? warehouse, out _));
        Assert.Equal(50, sim.GetEconomy(Faction.Player).Timber);
        Assert.Equal(0, warehouse!.FoodStock);

        for (int i = 0; i < 600; i++) sim.Step();
        Assert.True(warehouse.IsComplete);
        Assert.Equal(0, warehouse.FoodStock);
        Assert.False(warehouse.IsLinked);

        AddShipment(sim, RouteEndpoint.FromExtractor(farm.Id), warehouse.Id);

        StepUntil(sim, () => warehouse.FoodStock > 0, 1500);
        Assert.True(warehouse.FoodStock > 0);
        Assert.NotEmpty(warehouse.FieldHexes);
        // A farm shipment fills the warehouse but does not link it: only an
        // incoming shipment from the town or a warehouse links a building.
        Assert.False(warehouse.IsLinked);
        Assert.False(warehouse.HasIncomingRoute);
        Assert.True(town.FoodStock >= 300);

        AddShipment(sim, RouteEndpoint.FromBuilding(town.Id), warehouse.Id);
        Assert.True(warehouse.IsLinked);
        Assert.True(warehouse.HasIncomingRoute);
    }

    [Fact]
    public void Logistics_IsDeterministic()
    {
        var first = new Simulation(Balance, TestData.MainMap, seed: 42);
        var second = new Simulation(Balance, TestData.MainMap, seed: 42);

        for (int i = 0; i < 300; i++)
        {
            first.Step();
            second.Step();
        }

        Assert.Equal(
            first.Extractors.Select(e => (e.Id, e.Buffer)),
            second.Extractors.Select(e => (e.Id, e.Buffer)));
        Assert.Equal(
            first.EnumerateWagons().Select(w => (w.Id, w.ShipmentId, w.Position, w.State, w.Cargo, w.TimerTicks)),
            second.EnumerateWagons().Select(w => (w.Id, w.ShipmentId, w.Position, w.State, w.Cargo, w.TimerTicks)));
        Assert.Equal(
            first.Buildings.Select(b => (b.Id, b.FoodStock, b.IsLinked)),
            second.Buildings.Select(b => (b.Id, b.FoodStock, b.IsLinked)));
        Assert.Equal(
            first.Shipments.Select(s => (s.Id, s.Warning, s.PathCost)),
            second.Shipments.Select(s => (s.Id, s.Warning, s.PathCost)));
        Assert.Equal(
            first.GetEconomy(Faction.Player).Timber,
            second.GetEconomy(Faction.Player).Timber);
        Assert.Equal(
            first.GetEconomy(Faction.Enemy).Timber,
            second.GetEconomy(Faction.Enemy).Timber);
        Assert.Equal(first.Alerts.Count, second.Alerts.Count);
    }
}

internal static class SimulationTestExtensions
{
    public static int EnemyWagonCount(this Simulation sim) =>
        sim.EnumerateWagons().Count(w => w.Owner == Faction.Enemy);
}
