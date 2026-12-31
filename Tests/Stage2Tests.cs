using BreadAndPowder.Sim;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Xunit;

namespace BreadAndPowder.Tests;

public sealed class Stage2Tests
{
    private static Hex H(int col, int row) => Hex.FromOddROffset(col, row);

    private static string[] GrassRow(int width) => new[] { new string('G', width) };

    // ----------------------------------------------------------- balance data

    [Fact]
    public void Balance_LoadsRoadCostsAndRoutePool()
    {
        Balance balance = TestData.Balance;

        Assert.Equal(5, balance.Road.MinTimberCost);
        Assert.Equal(15, balance.Road.MaxTimberCost);
        Assert.Equal(30, balance.Road.BridgeCost);
        Assert.Equal(6, balance.Routes.WagonPool);
        Assert.Equal(2, balance.Routes.WagonsPerWarehouse);
        Assert.Equal(40, balance.Routes.ExtraWagonTimberCost);
        Assert.Equal(1, balance.Routes.MinWagonsPerRoute);
        Assert.Equal(3, balance.Routes.MaxWagonsPerRoute);
    }

    [Fact]
    public void Balance_DefaultsRoadAndRoutesWhenMissing()
    {
        JsonObject root = JsonNode.Parse(TestData.ReadFile("balance.json"))!.AsObject();
        root.Remove("road");
        root.Remove("routes");

        Balance balance = Balance.LoadFromJson(root.ToJsonString());
        Assert.Equal(5, balance.Road.TerrainCost('G'));
        Assert.Equal(8, balance.Road.TerrainCost('F'));
        Assert.Equal(30, balance.Road.BridgeCost);
        Assert.Equal(6, balance.Routes.WagonPool);
        Assert.Equal(2, balance.Routes.WagonsPerWarehouse);
        Assert.Equal(40, balance.Routes.ExtraWagonTimberCost);
        Assert.Equal(15, balance.Routes.WagonRespawnTicks / balance.TicksPerSecond);
        Assert.Equal(1, balance.Routes.MinWagonsPerRoute);
        Assert.Equal(3, balance.Routes.MaxWagonsPerRoute);
    }

    [Fact]
    public void Balance_RejectsInvalidRoadCostsAndRoutePool()
    {
        JsonObject badBridge = JsonNode.Parse(TestData.ReadFile("balance.json"))!.AsObject();
        badBridge["road"]!["bridgeCost"] = 0;
        Assert.Throws<InvalidDataException>(() => Balance.LoadFromJson(badBridge.ToJsonString()));

        JsonObject badTerrainCost = JsonNode.Parse(TestData.ReadFile("balance.json"))!.AsObject();
        badTerrainCost["road"]!["terrainCosts"]!["G"] = 0;
        Assert.Throws<InvalidDataException>(() => Balance.LoadFromJson(badTerrainCost.ToJsonString()));

        JsonObject missingTerrainCost = JsonNode.Parse(TestData.ReadFile("balance.json"))!.AsObject();
        missingTerrainCost["road"]!["terrainCosts"]!.AsObject().Remove("S");
        Assert.Throws<InvalidDataException>(() => Balance.LoadFromJson(missingTerrainCost.ToJsonString()));

        JsonObject emptyPool = JsonNode.Parse(TestData.ReadFile("balance.json"))!.AsObject();
        emptyPool["routes"]!["wagonPool"] = 0;
        Assert.Throws<InvalidDataException>(() => Balance.LoadFromJson(emptyPool.ToJsonString()));

        JsonObject negativeWarehouseBonus = JsonNode.Parse(TestData.ReadFile("balance.json"))!.AsObject();
        negativeWarehouseBonus["routes"]!["wagonsPerWarehouse"] = -1;
        Assert.Throws<InvalidDataException>(() => Balance.LoadFromJson(negativeWarehouseBonus.ToJsonString()));

        JsonObject zeroMin = JsonNode.Parse(TestData.ReadFile("balance.json"))!.AsObject();
        zeroMin["routes"]!["minWagonsPerRoute"] = 0;
        Assert.Throws<InvalidDataException>(() => Balance.LoadFromJson(zeroMin.ToJsonString()));

        JsonObject inverted = JsonNode.Parse(TestData.ReadFile("balance.json"))!.AsObject();
        inverted["routes"]!["minWagonsPerRoute"] = 3;
        inverted["routes"]!["maxWagonsPerRoute"] = 2;
        Assert.Throws<InvalidDataException>(() => Balance.LoadFromJson(inverted.ToJsonString()));
    }

    // ----------------------------------------------------------- toolbar rules

    [Fact]
    public void Toolbar_FreshGameOffersAllFiveTools()
    {
        var sim = TestData.MakeSimulation(GrassRow(20));

        Assert.True(BuildToolRules.Check(sim, Faction.Player, BuildTool.Warehouse).Available);
        Assert.True(BuildToolRules.Check(sim, Faction.Player, BuildTool.Depot).Available);
        Assert.True(BuildToolRules.Check(sim, Faction.Player, BuildTool.DropPoint).Available);
        Assert.True(BuildToolRules.Check(sim, Faction.Player, BuildTool.Road).Available);
        Assert.True(BuildToolRules.Check(sim, Faction.Player, BuildTool.Route).Available);
    }

    [Fact]
    public void Toolbar_UnaffordableToolsGreyOutWithAReason()
    {
        var sim = TestData.MakeSimulation(GrassRow(20));
        Assert.True(sim.GetEconomy(Faction.Player).TrySpendTimber(140)); // 60 left

        ToolAvailability warehouse = BuildToolRules.Check(sim, Faction.Player, BuildTool.Warehouse);
        Assert.False(warehouse.Available);
        Assert.Equal("Need 150 timber (have 60)", warehouse.Reason);
        Assert.True(BuildToolRules.Check(sim, Faction.Player, BuildTool.Depot).Available);
        Assert.True(BuildToolRules.Check(sim, Faction.Player, BuildTool.DropPoint).Available);
        Assert.True(BuildToolRules.Check(sim, Faction.Player, BuildTool.Road).Available);

        Assert.True(sim.GetEconomy(Faction.Player).TrySpendTimber(60)); // 0 left
        ToolAvailability depot = BuildToolRules.Check(sim, Faction.Player, BuildTool.Depot);
        Assert.False(depot.Available);
        Assert.Equal("Need 60 timber (have 0)", depot.Reason);

        ToolAvailability road = BuildToolRules.Check(sim, Faction.Player, BuildTool.Road);
        Assert.False(road.Available);
        Assert.Equal("Need 5 timber (have 0)", road.Reason);

        ToolAvailability drop = BuildToolRules.Check(sim, Faction.Player, BuildTool.DropPoint);
        Assert.False(drop.Available);
        Assert.Equal("Need 30 timber (have 0)", drop.Reason);

        // Routes cost wagons, not timber, so they stay available.
        Assert.True(BuildToolRules.Check(sim, Faction.Player, BuildTool.Route).Available);
    }

    [Fact]
    public void Toolbar_RouteGreyedOutWhenEveryWagonIsAllocated()
    {
        var sim = TestData.MakeSimulation(GrassRow(20));
        Building town = sim.Buildings.Single();

        // Three depots, completed, then three routes of 2 wagons each: 6/6 used.
        var depots = new List<Building>();
        foreach (Hex site in new[] { H(2, 0), H(4, 0), H(6, 0) })
        {
            Assert.True(sim.TryPlaceBuilding("depot", site, Faction.Player, out Building? depot, out _));
            depots.Add(depot!);
        }
        for (int i = 0; i < 300; i++) sim.Step();

        foreach (Building depot in depots)
        {
            Assert.True(sim.TryCreateShipment(
                Faction.Player, RouteEndpoint.FromBuilding(town.Id), depot.Id, 2,
                ShipmentPriority.Normal, CutPolicy.Detour, Array.Empty<Hex>(),
                out _, out ShipmentRejection rejection), rejection.ToString());
        }

        Assert.Equal(6, sim.WagonsInUse(Faction.Player));
        Assert.Equal(0, sim.FreeWagons(Faction.Player));
        ToolAvailability route = BuildToolRules.Check(sim, Faction.Player, BuildTool.Route);
        Assert.False(route.Available);
        Assert.Equal("No free wagons (6/6)", route.Reason);

        // Deleting one route frees its two wagons again.
        int firstId = sim.Shipments.First().Id;
        Assert.True(sim.TryDeleteShipment(Faction.Player, firstId, out _));
        Assert.Equal(2, sim.FreeWagons(Faction.Player));
        Assert.True(BuildToolRules.Check(sim, Faction.Player, BuildTool.Route).Available);
    }

    [Fact]
    public void Toolbar_DropPointNeedsACompletedTownOrWarehouseWithFortyFood()
    {
        var sim = TestData.MakeSimulation(GrassRow(20));
        Building town = sim.Buildings.Single();
        town.ConsumeFood(290); // 10 food left

        ToolAvailability drop = BuildToolRules.Check(sim, Faction.Player, BuildTool.DropPoint);
        Assert.False(drop.Available);
        Assert.Equal("No 40-food source", drop.Reason);

        Assert.True(sim.TryPlaceBuilding("warehouse", H(5, 0), Faction.Player, out Building? warehouse, out _));
        warehouse!.AddFood(100);
        // Stock sitting in a building site does not count until it is complete.
        ToolAvailability buildingSite = BuildToolRules.Check(sim, Faction.Player, BuildTool.DropPoint);
        Assert.False(buildingSite.Available);
        Assert.Equal("No 40-food source", buildingSite.Reason);

        for (int i = 0; i < 600; i++) sim.Step();
        Assert.True(warehouse.IsComplete);
        Assert.False(BuildToolRules.Check(sim, Faction.Player, BuildTool.DropPoint).Available);

        warehouse.AddFood(100);
        Assert.True(BuildToolRules.Check(sim, Faction.Player, BuildTool.DropPoint).Available);
    }

    [Fact]
    public void Toolbar_EnemyStockAndTimberDoNotCountForThePlayer()
    {
        var sim = TestData.MakeSimulation(
            GrassRow(20),
            sites: new[] { new TestSite("town", "enemy", "Enemy Town", 1, 0) });

        Building playerTown = sim.Buildings.Single(b => b.Owner == Faction.Player);
        playerTown.ConsumeFood(300);

        ToolAvailability drop = BuildToolRules.Check(sim, Faction.Player, BuildTool.DropPoint);
        Assert.False(drop.Available);
        Assert.Equal("No 40-food source", drop.Reason);

        Assert.True(sim.GetEconomy(Faction.Player).TrySpendTimber(200));
        Assert.False(BuildToolRules.Check(sim, Faction.Player, BuildTool.Warehouse).Available);
        Assert.True(BuildToolRules.Check(sim, Faction.Enemy, BuildTool.Warehouse).Available);
        Assert.True(BuildToolRules.Check(sim, Faction.Enemy, BuildTool.DropPoint).Available);
    }

    // ----------------------------------------------------------- placement and cards

    [Fact]
    public void ShiftPlacement_KeepsPlacingUntilTimberRunsOut()
    {
        var sim = TestData.MakeSimulation(GrassRow(20));

        Assert.True(sim.TryPlaceBuilding("depot", H(2, 0), Faction.Player, out _, out _));
        Assert.True(sim.TryPlaceBuilding("depot", H(4, 0), Faction.Player, out _, out _));
        Assert.Equal(80, sim.GetEconomy(Faction.Player).Timber);
        Assert.True(sim.GetEconomy(Faction.Player).TrySpendTimber(50));
        Assert.Equal(30, sim.GetEconomy(Faction.Player).Timber);

        ToolAvailability depot = BuildToolRules.Check(sim, Faction.Player, BuildTool.Depot);
        Assert.False(depot.Available);
        Assert.Equal("Need 60 timber (have 30)", depot.Reason);

        BuildPreview preview = sim.PreviewBuilding("depot", H(6, 0), Faction.Player)!;
        Assert.False(preview.Legal);
        Assert.Equal(BuildRejection.NotEnoughTimber, preview.Rejection);

        // 30 timber is still enough for a drop point.
        Assert.True(BuildToolRules.Check(sim, Faction.Player, BuildTool.DropPoint).Available);
    }

    [Fact]
    public void ShiftPlacement_FourDepotsInARowDrainTheStartingTimber()
    {
        var sim = TestData.MakeSimulation(GrassRow(20));
        sim.GetEconomy(Faction.Player).AddTimber(40); // 240 timber

        int placed = 0;
        for (int col = 2; col < 12; col += 2)
        {
            if (!BuildToolRules.Check(sim, Faction.Player, BuildTool.Depot).Available) break;
            Assert.True(sim.TryPlaceBuilding("depot", H(col, 0), Faction.Player, out _, out _));
            placed++;
        }

        Assert.Equal(4, placed);
        Assert.Equal(0, sim.GetEconomy(Faction.Player).Timber);
        Assert.Equal(5, sim.Buildings.Count); // town + 4 depots
        Assert.False(BuildToolRules.Check(sim, Faction.Player, BuildTool.Depot).Available);
    }

    [Fact]
    public void BuildingCard_UpgradePreviewExplainsDisabledUpgradeButton()
    {
        var sim = TestData.MakeSimulation(GrassRow(20));
        Building town = sim.Buildings.Single();
        Assert.Null(sim.PreviewUpgrade(town.Id, Faction.Player));

        Assert.True(sim.TryPlaceBuilding("depot", H(5, 0), Faction.Player, out Building? depot, out _));
        Assert.Equal(140, sim.GetEconomy(Faction.Player).Timber);

        UpgradePreview early = sim.PreviewUpgrade(depot!.Id, Faction.Player)!;
        Assert.False(early.Legal);
        Assert.Equal(UpgradeRejection.NotComplete, early.Rejection);
        Assert.Equal("warehouse", early.Target.Key);
        Assert.Equal(150, early.TimberCost);
        Assert.Equal(600, early.Ticks);

        for (int i = 0; i < 300; i++) sim.Step();
        Assert.True(depot.IsComplete);

        UpgradePreview poor = sim.PreviewUpgrade(depot.Id, Faction.Player)!;
        Assert.False(poor.Legal);
        Assert.Equal(UpgradeRejection.NotEnoughTimber, poor.Rejection);

        sim.GetEconomy(Faction.Player).AddTimber(10); // 150 timber
        UpgradePreview affordable = sim.PreviewUpgrade(depot.Id, Faction.Player)!;
        Assert.True(affordable.Legal);

        Assert.True(sim.TryStartUpgrade(depot.Id, Faction.Player, out UpgradeRejection rejection));
        Assert.Equal(UpgradeRejection.None, rejection);
        Assert.Equal(0, sim.GetEconomy(Faction.Player).Timber);

        UpgradePreview during = sim.PreviewUpgrade(depot.Id, Faction.Player)!;
        Assert.False(during.Legal);
        Assert.Equal(UpgradeRejection.AlreadyUpgrading, during.Rejection);
    }

    [Fact]
    public void BuildingCard_EnemyBuildingsHaveNoUpgradeAction()
    {
        Simulation sim = new(TestData.Balance, TestData.MainMap, seed: 7);
        Building enemyTown = sim.Buildings.Single(b =>
            b.Owner == Faction.Enemy && b.Def.Key == "town");

        Assert.Null(sim.PreviewUpgrade(enemyTown.Id, Faction.Player));
        Assert.Equal(300, enemyTown.FoodStock);
    }
}
