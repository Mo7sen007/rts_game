using BreadAndPowder.Sim;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace BreadAndPowder.Tests;

public sealed class Milestone3Tests
{
    private static Balance Balance => TestData.Balance;

    private static Hex H(int col, int row) => Hex.FromOddROffset(col, row);

    private static string[] GrassMap(int width, int height) =>
        Enumerable.Repeat(new string('G', width), height).ToArray();

    private static Building BuildAndComplete(Simulation sim, string key, Hex target)
    {
        Assert.True(
            sim.TryPlaceBuilding(key, target, Faction.Player, out Building? building,
                out BuildRejection rejection),
            rejection.ToString());
        Assert.NotNull(building);
        for (int i = 0; i < building!.Def.BuildTicks; i++) sim.Step();
        return building;
    }

    private static bool CreateRoute(
        Simulation sim,
        RouteEndpoint source,
        int destinationId,
        int wagons = 1,
        CutPolicy cutPolicy = CutPolicy.Detour,
        IReadOnlyList<Hex>? waypoints = null)
    {
        return sim.TryCreateShipment(
            Faction.Player, source, destinationId, wagons, ShipmentPriority.Normal,
            cutPolicy, waypoints ?? Array.Empty<Hex>(), out _, out _);
    }

    [Fact]
    public void Simulation_SeedsStartingTownsAndEnemyFrontBuildings()
    {
        var sim = new Simulation(Balance, TestData.MainMap);

        Assert.Equal(3, sim.Buildings.Count);
        Assert.Equal(new[] { 1, 2, 3 }, sim.Buildings.Select(b => b.Id));

        Building playerTown = sim.Buildings.Single(b =>
            b.Owner == Faction.Player && b.Def.Key == "town");
        Assert.Equal("town", playerTown.Def.Key);
        Assert.True(playerTown.IsComplete);
        Assert.Equal(300, playerTown.FoodStock);
        Assert.True(playerTown.IsLinked);
        Assert.NotEmpty(playerTown.FieldHexes);
        Assert.Same(playerTown, sim.BuildingAt(playerTown.Position));
        Assert.Equal(SupplyCellState.Linked, sim.Supply.Overlay[playerTown.Position]);
        Assert.Equal(200, sim.GetEconomy(Faction.Player).Timber);

        // The enemy front depot starts empty and needs its incoming shipments.
        Building frontDepot = sim.Buildings.Single(b =>
            b.Owner == Faction.Enemy && b.Def.Key == "depot");
        Assert.Equal(H(24, 14), frontDepot.Position);
        Assert.Equal(0, frontDepot.FoodStock);
        Assert.True(frontDepot.IsLinked);
        Assert.Single(sim.Buildings, b => b.Owner == Faction.Enemy && b.Def.Key == "town");
    }

    [Fact]
    public void Placement_DeductsTimberAndStartsConstruction()
    {
        var sim = TestData.MakeSimulation(GrassMap(10, 10));
        Hex target = H(2, 2);

        BuildPreview preview = sim.PreviewBuilding("depot", target, Faction.Player)!;
        Assert.True(preview.Legal);
        Assert.False(preview.Linked); // a new building needs a route before it links
        Assert.NotEmpty(preview.FieldHexes);
        Assert.Equal(60, preview.TimberCost);
        Assert.Equal(300, preview.BuildTicks);

        Assert.True(sim.TryPlaceBuilding(
            "depot", target, Faction.Player, out Building? building, out BuildRejection rejection));
        Assert.Equal(BuildRejection.None, rejection);
        Assert.NotNull(building);
        Assert.Equal(140, sim.GetEconomy(Faction.Player).Timber);
        Assert.False(building!.IsComplete);
        Assert.Equal(300, building.ConstructionRemainingTicks);
        Assert.Equal(0, building.FoodStock);
        Assert.Empty(building.FieldHexes);
        Assert.Same(building, sim.BuildingAt(target));
        Assert.False(building.HasIncomingRoute);

        Assert.False(sim.TryPlaceBuilding(
            "depot", target, Faction.Player, out _, out rejection));
        Assert.Equal(BuildRejection.OccupiedByBuilding, rejection);
    }

    [Fact]
    public void Construction_CompletesOnTheExactTickAndStartsEmpty()
    {
        var sim = TestData.MakeSimulation(GrassMap(10, 10));
        Hex target = H(2, 2);
        Assert.True(sim.TryPlaceBuilding(
            "depot", target, Faction.Player, out Building? building, out _));

        for (int i = 0; i < 299; i++) sim.Step();
        Assert.False(building!.IsComplete);
        Assert.Equal(1, building.ConstructionRemainingTicks);
        Assert.Equal(0, building.FoodStock);

        sim.Step();
        Assert.True(building.IsComplete);
        Assert.Equal(0, building.FoodStock);
        Assert.False(building.IsLinked); // no incoming shipment yet
        Assert.False(building.HasIncomingRoute);
        Assert.Empty(building.FieldHexes);
    }

    [Fact]
    public void FieldReach_IsABudgetThatShrinksWithStock()
    {
        HexMap map = TestData.MakeMap(GrassMap(30, 20));
        var supply = new SupplySystem(map, Balance);
        BuildingDef warehouse = Balance.Buildings["warehouse"];

        // Reach is scaled by supply.reachScalePermille (400): warehouse 16 -> 6.4 hexes.
        HashSet<Hex> full = supply.ComputeField(warehouse, H(10, 10), warehouse.FoodStock);
        Assert.Contains(H(16, 10), full);   // 6 grass steps (budget 6.4)
        Assert.DoesNotContain(H(17, 10), full); // 7 grass steps

        HashSet<Hex> half = supply.ComputeField(warehouse, H(10, 10), warehouse.FoodStock / 2);
        Assert.Contains(H(13, 10), half);   // 3 steps, budget 3.2
        Assert.DoesNotContain(H(14, 10), half); // 4 steps

        HashSet<Hex> empty = supply.ComputeField(warehouse, H(10, 10), 0);
        Assert.Empty(empty);
    }

    [Fact]
    public void FieldReach_RoadEdgesExtendBeyondOpenGroundReach()
    {
        var road = new List<int[]>();
        for (int col = 0; col <= 20; col++) road.Add(new[] { col, 10 });
        var roads = new List<List<int[]>> { road };

        HexMap map = TestData.MakeMap(GrassMap(30, 20), roads: roads);
        var supply = new SupplySystem(map, Balance);
        BuildingDef depot = Balance.Buildings["depot"]; // reach 10 -> scaled 4.0: budget 4 000 at full stock

        HashSet<Hex> field = supply.ComputeField(depot, H(0, 10), depot.FoodStock);
        Assert.Contains(H(6, 10), field);    // 6 road steps * 0.6 = 3.6 (open ground would only reach 4)
        Assert.DoesNotContain(H(7, 10), field); // 7 * 0.6 = 4.2, over budget
    }

    [Fact]
    public void Supply_IsNoLongerCutByEnemyAdjacency()
    {
        var sim = TestData.MakeSimulation(
            new[] { "GGGGGGGGG" },
            enemySquads: new[] { ("Blocker", 4, 0) });

        // Enemy adjacency used to cut links; links now come from shipments.
        Assert.True(sim.Supply.Overlay.ContainsKey(H(0, 0)));
        Assert.True(sim.Supply.Overlay.ContainsKey(H(8, 0)));
        Assert.Equal(SupplyCellState.Linked, sim.Supply.Overlay[H(8, 0)]);

        BuildPreview preview = sim.PreviewBuilding("depot", H(1, 0), Faction.Player)!;
        Assert.True(preview.Legal);
        Assert.False(preview.Linked);
        Assert.NotEmpty(preview.FieldHexes);
    }

    [Fact]
    public void Overlay_MarksStockOnlyFieldsHatchedAndLinkedFieldsSolid()
    {
        var sim = TestData.MakeSimulation(new[] { new string('G', 40) });
        Building town = sim.Buildings.Single(b => b.Def.Key == "town");
        Building depot = BuildAndComplete(sim, "depot", H(2, 0));
        town.ConsumeFood(290); // 10 food left in town
        depot.AddFood(depot.Def.FoodStock);
        sim.Supply.Recompute(sim.Buildings);
        Assert.False(depot.IsLinked);
        Assert.Equal(SupplyCellState.Unlinked, sim.Supply.Overlay[H(2, 0)]);
        Assert.Equal(SupplyCellState.Linked, sim.Supply.Overlay[H(39, 0)]);

        // An incoming shipment from the town links the depot.
        Assert.True(CreateRoute(sim, RouteEndpoint.FromBuilding(town.Id), depot.Id));
        Assert.True(depot.IsLinked);
        Assert.True(depot.HasIncomingRoute);
        Assert.Equal(SupplyCellState.Linked, sim.Supply.Overlay[H(2, 0)]);

        // Pausing the only route unlinks the depot but leaves the route in place.
        Shipment shipment = sim.Shipments.Single();
        Assert.True(sim.SetShipmentPaused(Faction.Player, shipment.Id, true, out _));
        Assert.False(depot.IsLinked);
        Assert.True(depot.HasIncomingRoute);
        Assert.Equal(SupplyCellState.Unlinked, sim.Supply.Overlay[H(2, 0)]);

        // Resuming links it again.
        Assert.True(sim.SetShipmentPaused(Faction.Player, shipment.Id, false, out _));
        Assert.True(depot.IsLinked);
        Assert.Equal(SupplyCellState.Linked, sim.Supply.Overlay[H(2, 0)]);
    }

    [Fact]
    public void Preview_MatchesTheCompletedBuildingField()
    {
        var sim = TestData.MakeSimulation(GrassMap(30, 20));
        Hex target = H(10, 10);
        BuildPreview preview = sim.PreviewBuilding("warehouse", target, Faction.Player)!;

        Assert.True(preview.Legal);
        Assert.False(preview.Linked);
        Assert.NotEmpty(preview.FieldHexes);

        Building building = BuildAndComplete(sim, "warehouse", target);
        building.AddFood(building.Def.FoodStock);
        sim.Supply.Recompute(sim.Buildings);

        Hex[] previewField = preview.FieldHexes.OrderBy(h => h.Q).ThenBy(h => h.R).ToArray();
        Hex[] actualField = building.FieldHexes.OrderBy(h => h.Q).ThenBy(h => h.R).ToArray();

        Assert.Equal(previewField, actualField);
        Assert.Equal(building.IsLinked, preview.Linked);
        Assert.Equal(650, building.FoodStock);
    }

    [Fact]
    public void Placement_RejectsInvalidHexesAndTypes()
    {
        var sim = new Simulation(Balance, TestData.MainMap);

        AssertRejected(sim, "depot", H(4, 10), BuildRejection.OccupiedByBuilding);
        AssertRejected(sim, "depot", H(7, 13), BuildRejection.OccupiedBySite);
        AssertRejected(sim, "depot", H(6, 10), BuildRejection.OccupiedBySquad);
        AssertRejected(sim, "depot", H(16, 0), BuildRejection.Impassable);
        AssertRejected(sim, "depot", new Hex(999, 999), BuildRejection.OutOfBounds);
        AssertRejected(sim, "camp", H(5, 9), BuildRejection.NotBuildable);

        Assert.Null(sim.PreviewBuilding("castle", H(5, 9), Faction.Player));
        Assert.False(sim.TryPlaceBuilding(
            "castle", H(5, 9), Faction.Player, out Building? building,
            out BuildRejection rejection));
        Assert.Null(building);
        Assert.Equal(BuildRejection.UnknownType, rejection);
    }

    private static void AssertRejected(
        Simulation sim,
        string key,
        Hex target,
        BuildRejection expected)
    {
        BuildPreview? preview = sim.PreviewBuilding(key, target, Faction.Player);
        Assert.NotNull(preview);
        Assert.False(preview!.Legal);
        Assert.Equal(expected, preview.Rejection);

        Assert.False(sim.TryPlaceBuilding(
            key, target, Faction.Player, out Building? building,
            out BuildRejection rejection));
        Assert.Equal(expected, rejection);
        Assert.Null(building);
    }

    [Fact]
    public void Placement_RequiresTimber()
    {
        var sim = TestData.MakeSimulation(GrassMap(12, 12));

        Assert.True(sim.TryPlaceBuilding(
            "warehouse", H(1, 1), Faction.Player, out _, out _));
        Assert.Equal(50, sim.GetEconomy(Faction.Player).Timber);

        BuildPreview preview = sim.PreviewBuilding("warehouse", H(5, 5), Faction.Player)!;
        Assert.False(preview.Legal);
        Assert.Equal(BuildRejection.NotEnoughTimber, preview.Rejection);
        AssertRejected(sim, "warehouse", H(5, 5), BuildRejection.NotEnoughTimber);
    }

    [Fact]
    public void BuildingIdsAndFieldsAreDeterministic()
    {
        var first = TestData.MakeSimulation(GrassMap(20, 20));
        var second = TestData.MakeSimulation(GrassMap(20, 20));

        Building firstBuilding = BuildAndComplete(first, "warehouse", H(5, 5));
        Building secondBuilding = BuildAndComplete(second, "warehouse", H(5, 5));
        firstBuilding.AddFood(firstBuilding.Def.FoodStock);
        secondBuilding.AddFood(secondBuilding.Def.FoodStock);
        first.Supply.Recompute(first.Buildings);
        second.Supply.Recompute(second.Buildings);

        Assert.Equal(firstBuilding.Id, secondBuilding.Id);
        Assert.Equal(
            firstBuilding.FieldHexes.OrderBy(h => h.Q).ThenBy(h => h.R),
            secondBuilding.FieldHexes.OrderBy(h => h.Q).ThenBy(h => h.R));

        Assert.Equal(
            first.Supply.Overlay.OrderBy(pair => pair.Key.Q).ThenBy(pair => pair.Key.R)
                .Select(pair => (pair.Key, pair.Value)),
            second.Supply.Overlay.OrderBy(pair => pair.Key.Q).ThenBy(pair => pair.Key.R)
                .Select(pair => (pair.Key, pair.Value)));
    }
}
