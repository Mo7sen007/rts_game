using BreadAndPowder.Sim;
using System;
using System.Linq;
using Xunit;

namespace BreadAndPowder.Tests;

public sealed class Milestone5Tests
{
    private static Balance Balance => TestData.Balance;

    private static Hex H(int col, int row) => Hex.FromOddROffset(col, row);

    private static string[] GrassRow(int width) => new[] { new string('G', width) };

    private static void StepUntil(Simulation sim, Func<bool> condition, int maxTicks = 3000)
    {
        for (int i = 0; i < maxTicks && !condition(); i++)
            sim.Step();
        Assert.True(condition(), "condition was not reached in time");
    }

    private static (Simulation Sim, Squad Squad, Building Camp) BuildCamp(
        TestSite[]? sites = null)
    {
        var sim = TestData.MakeSimulation(
            GrassRow(40),
            squads: new[] { ("Builder", 10, 0) },
            sites: sites);

        Assert.True(sim.TryStartDropRequest(
            H(10, 0), Faction.Player, out DropRejection rejection, out _));
        Assert.Equal(DropRejection.None, rejection);

        StepUntil(sim, () =>
        {
            Building? building = sim.BuildingAt(H(10, 0));
            return building is { Def.Key: "camp", IsComplete: true, IsUpgrading: false };
        }, 1500);

        Building camp = sim.BuildingAt(H(10, 0))!;
        return (sim, sim.Squads.Single(), camp);
    }

    [Fact]
    public void DropPreview_AndDispatch_UseSourceResourcesAndSpecialWagon()
    {
        var sim = TestData.MakeSimulation(GrassRow(20));
        Building town = sim.Buildings.Single();

        DropPreview preview = sim.PreviewDropRequest(H(10, 0), Faction.Player)!;
        Assert.True(preview.Legal);
        Assert.Same(town, preview.Source);
        Assert.NotNull(preview.Path);
        Assert.True(preview.EtaTicks > 0);
        Assert.Equal(40, preview.FoodCost);
        Assert.Equal(30, preview.TimberCost);
        Assert.Equal(26, preview.RetainedFood);
        Assert.Equal(19, preview.RetainedTimber);
        Assert.Equal("drop_point", preview.DropPointDef.Key);

        Assert.True(sim.TryStartDropRequest(
            H(10, 0), Faction.Player, out DropRejection rejection, out DropWagon? wagon));
        Assert.Equal(DropRejection.None, rejection);
        Assert.NotNull(wagon);
        Assert.Equal(170, sim.GetEconomy(Faction.Player).Timber);
        Assert.Equal(260, town.FoodStock);
        Assert.Single(sim.DropWagons);
        Assert.Equal(40, wagon!.FoodCargo);
        Assert.Equal(30, wagon.TimberCargo);
        Assert.Equal(DropWagonPhase.Outbound, wagon.Phase);

        BuildPreview blocked = sim.PreviewBuilding("warehouse", H(10, 0), Faction.Player)!;
        Assert.Equal(BuildRejection.PendingDrop, blocked.Rejection);
        Assert.Equal(DropRejection.PendingDrop,
            sim.PreviewDropRequest(H(10, 0), Faction.Player)!.Rejection);
    }

    [Fact]
    public void DropArrival_AppliesWasteThenReturnsUnacceptedCargo()
    {
        var sim = TestData.MakeSimulation(GrassRow(20));
        Building town = sim.Buildings.Single();
        Assert.True(sim.TryStartDropRequest(
            H(10, 0), Faction.Player, out _, out _));

        StepUntil(sim, () => sim.DropWagons.Single().Phase == DropWagonPhase.Waiting, 300);
        Building dropPoint = sim.BuildingAt(H(10, 0))!;
        DropWagon wagon = sim.DropWagons.Single();

        Assert.Equal("drop_point", dropPoint.Def.Key);
        Assert.Equal(26, dropPoint.FoodStock);
        Assert.Equal(19, dropPoint.TimberStock);
        Assert.Equal(200, wagon.WaitTicksRemaining);
        Assert.Equal(260, town.FoodStock);
        Assert.Equal(170, sim.GetEconomy(Faction.Player).Timber);

        for (int i = 0; i < 200; i++) sim.Step();
        Assert.Null(sim.BuildingAt(H(10, 0)));

        StepUntil(sim, () => sim.DropWagons.Count == 0, 300);
        Assert.Equal(300, town.FoodStock);
        Assert.Equal(200, sim.GetEconomy(Faction.Player).Timber);
        Assert.Contains(sim.Events, e => e.Kind == SimEventKind.DropArrived);
        Assert.Contains(sim.Events, e => e.Kind == SimEventKind.DropReturned);
    }

    [Fact]
    public void AcceptedDrop_ConvertsToCampUsingLocalTimber()
    {
        (Simulation sim, Squad squad, Building camp) = BuildCamp();

        Assert.Equal("camp", camp.Def.Key);
        Assert.True(camp.IsComplete);
        Assert.InRange(camp.FoodStock, 20, 26);
        Assert.Equal(0, camp.TimberStock);
        Assert.NotEmpty(camp.FieldHexes);
        Assert.Empty(sim.DropWagons);
        Assert.Equal(170, sim.GetEconomy(Faction.Player).Timber);
        Assert.Contains(sim.Events, e => e.Kind == SimEventKind.CampStarted);
        Assert.Contains(sim.Events, e => e.Kind == SimEventKind.CampCompleted);
        Assert.Equal(10, squad.Position.ToOddROffset().Col);
    }

    [Fact]
    public void CampConversion_PausesWhenTheSquadLeaves()
    {
        var sim = TestData.MakeSimulation(
            GrassRow(40),
            squads: new[] { ("Builder", 10, 0) });
        Assert.True(sim.TryStartDropRequest(
            H(10, 0), Faction.Player, out _, out _));

        StepUntil(sim, () =>
        {
            Building? building = sim.BuildingAt(H(10, 0));
            return building is { IsUpgrading: true };
        }, 600);

        Building dropPoint = sim.BuildingAt(H(10, 0))!;
        Squad squad = sim.Squads.Single();
        Assert.Equal("drop_point", dropPoint.Def.Key);
        Assert.Equal(4, dropPoint.TimberStock);

        Assert.True(sim.IssueMoveOrder(squad.Id, H(0, 0)));
        for (int i = 0; i < 120; i++) sim.Step();
        int remaining = dropPoint.UpgradeRemainingTicks;
        Assert.True(remaining > 0);

        for (int i = 0; i < 50; i++) sim.Step();
        Assert.Equal(remaining, dropPoint.UpgradeRemainingTicks);
        Assert.Equal("drop_point", dropPoint.Def.Key);
    }

    [Fact]
    public void CampAndDepot_UpgradeInPlaceAndPreserveStock()
    {
        (Simulation sim, Squad squad, Building camp) = BuildCamp();

        Assert.True(sim.IssueMoveOrder(squad.Id, H(35, 0)));
        StepUntil(sim, () => squad.Position == H(35, 0), 700);
        int stock = camp.FoodStock;

        UpgradePreview depotPreview = sim.PreviewUpgrade(camp.Id, Faction.Player)!;
        Assert.Equal("depot", depotPreview.Target.Key);
        Assert.True(depotPreview.Legal);
        Assert.Equal(60, depotPreview.TimberCost);
        Assert.Equal(300, depotPreview.Ticks);

        Assert.True(sim.TryStartUpgrade(camp.Id, Faction.Player, out UpgradeRejection rejection));
        Assert.Equal(UpgradeRejection.None, rejection);
        Assert.Equal(110, sim.GetEconomy(Faction.Player).Timber);
        Assert.True(camp.IsUpgrading);
        Assert.Equal("camp", camp.Def.Key);
        Assert.Equal(UpgradeRejection.AlreadyUpgrading,
            sim.PreviewUpgrade(camp.Id, Faction.Player)!.Rejection);

        for (int i = 0; i < 299; i++) sim.Step();
        Assert.Equal("camp", camp.Def.Key);
        Assert.True(camp.IsUpgrading);

        sim.Step();
        Assert.Equal("depot", camp.Def.Key);
        Assert.False(camp.IsUpgrading);
        Assert.Equal(stock, camp.FoodStock);

        sim.GetEconomy(Faction.Player).AddTimber(40); // 150 timber
        UpgradePreview warehousePreview = sim.PreviewUpgrade(camp.Id, Faction.Player)!;
        Assert.Equal("warehouse", warehousePreview.Target.Key);
        Assert.True(warehousePreview.Legal);
        Assert.True(sim.TryStartUpgrade(camp.Id, Faction.Player, out _));

        for (int i = 0; i < 600; i++) sim.Step();
        Assert.Equal("warehouse", camp.Def.Key);
        Assert.False(camp.IsUpgrading);
        Assert.Equal(stock, camp.FoodStock);
        Assert.Equal(0, sim.GetEconomy(Faction.Player).Timber);
    }

    [Fact]
    public void Upgrade_RejectsWhenTimberIsInsufficient()
    {
        (Simulation sim, _, Building camp) = BuildCamp();

        Assert.True(sim.GetEconomy(Faction.Player).TrySpendTimber(120)); // 50 left
        UpgradePreview preview = sim.PreviewUpgrade(camp.Id, Faction.Player)!;
        Assert.False(preview.Legal);
        Assert.Equal(UpgradeRejection.NotEnoughTimber, preview.Rejection);
        Assert.False(sim.TryStartUpgrade(
            camp.Id, Faction.Player, out UpgradeRejection rejection));
        Assert.Equal(UpgradeRejection.NotEnoughTimber, rejection);
        Assert.False(camp.IsUpgrading);
    }

    [Fact]
    public void TownRoute_DeliversToCampWithWaste()
    {
        (Simulation sim, _, Building camp) = BuildCamp();
        Building town = sim.Buildings.Single(b => b.Def.Key == "town");
        int initial = camp.FoodStock;

        Assert.True(sim.TryCreateShipment(
            Faction.Player, RouteEndpoint.FromBuilding(town.Id), camp.Id, 1,
            ShipmentPriority.Normal, CutPolicy.Detour, Array.Empty<Hex>(), out _, out _));

        StepUntil(sim, () => camp.FoodStock > initial + 30, 2000);
        Assert.True(camp.FoodStock > initial + 30);
        Assert.True(camp.IsLinked);
    }

    [Fact]
    public void DropArrival_AcceptsBeforeAnAdjacentEnemyCanRaid()
    {
        var sim = TestData.MakeSimulation(
            GrassRow(20),
            squads: new[] { ("Builder", 10, 0) },
            enemySquads: new[] { ("Raider", 9, 0) });
        Assert.True(sim.TryStartDropRequest(
            H(10, 0), Faction.Player, out _, out _));

        StepUntil(sim, () =>
        {
            Building? building = sim.BuildingAt(H(10, 0));
            return building is { Def.Key: "drop_point" } && sim.DropWagons.Count == 0;
        }, 400);

        Assert.NotNull(sim.BuildingAt(H(10, 0)));
        Assert.Contains(sim.Events, e => e.Kind == SimEventKind.DropAccepted);
        Assert.DoesNotContain(sim.Events, e => e.Kind == SimEventKind.DropWagonDestroyed);
    }

    [Fact]
    public void DropWagon_IsRaidableAndDropsLoot()
    {
        var sim = TestData.MakeSimulation(
            GrassRow(20),
            enemySquads: new[] { ("Raider", 11, 0) });
        Assert.True(sim.TryStartDropRequest(
            H(10, 0), Faction.Player, out _, out _));

        StepUntil(sim, () => sim.DropWagons.Count == 0 && sim.LootCrates.Count > 0, 400);

        Assert.Empty(sim.DropWagons);
        Assert.Null(sim.BuildingAt(H(10, 0)));
        LootCrate loot = sim.LootCrates.Single();
        Assert.True(loot.Food > 0 || loot.Timber > 0);
        Assert.Contains(sim.Events, e => e.Kind == SimEventKind.DropWagonDestroyed);
        Assert.Equal(260, sim.Buildings.Single(b => b.Def.Key == "town").FoodStock);
        Assert.Equal(170, sim.GetEconomy(Faction.Player).Timber);
    }

    [Fact]
    public void DeliveryWaste_UsesIntegerFloorRounding()
    {
        Assert.Equal(26, DeliveryRules.ApplyWaste(40, 350));
        Assert.Equal(19, DeliveryRules.ApplyWaste(30, 350));
        Assert.Equal(45, DeliveryRules.ApplyWaste(60, 250));
        Assert.Equal(54, DeliveryRules.ApplyWaste(60, 100));
        Assert.Equal(60, DeliveryRules.ApplyWaste(60, 0));
        Assert.Equal(0, DeliveryRules.ApplyWaste(60, 1000));
    }

    [Fact]
    public void DropPreview_RejectsWaterOccupancyAndMissingResources()
    {
        var waterSim = TestData.MakeSimulation(new[] { "GG~GGGGGGG" });
        Assert.Equal(DropRejection.Impassable,
            waterSim.PreviewDropRequest(H(2, 0), Faction.Player)!.Rejection);

        var noPathSim = TestData.MakeSimulation(new[] { "GG~GGGGGGG" });
        Assert.Equal(DropRejection.NoPath,
            noPathSim.PreviewDropRequest(H(0, 0), Faction.Player)!.Rejection);

        var occupiedSim = TestData.MakeSimulation(GrassRow(20));
        Assert.Equal(DropRejection.OccupiedByBuilding,
            occupiedSim.PreviewDropRequest(H(19, 0), Faction.Player)!.Rejection);

        var enemySim = TestData.MakeSimulation(
            GrassRow(20),
            enemySquads: new[] { ("Raider", 10, 0) });
        Assert.Equal(DropRejection.OccupiedByEnemySquad,
            enemySim.PreviewDropRequest(H(10, 0), Faction.Player)!.Rejection);

        var noFoodSim = TestData.MakeSimulation(GrassRow(20));
        noFoodSim.Buildings.Single().ConsumeFood(300);
        Assert.Equal(DropRejection.NoFoodSource,
            noFoodSim.PreviewDropRequest(H(10, 0), Faction.Player)!.Rejection);

        var noTimberSim = TestData.MakeSimulation(GrassRow(20));
        Assert.True(noTimberSim.GetEconomy(Faction.Player).TrySpendTimber(200));
        Assert.Equal(DropRejection.NotEnoughTimber,
            noTimberSim.PreviewDropRequest(H(10, 0), Faction.Player)!.Rejection);
    }
}
