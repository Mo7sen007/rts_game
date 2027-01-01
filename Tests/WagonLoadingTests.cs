using BreadAndPowder.Sim;
using System;
using Xunit;

namespace BreadAndPowder.Tests;

public sealed class WagonLoadingTests
{
    private static Hex H(int col, int row) => Hex.FromOddROffset(col, row);

    [Fact]
    public void Plan_LoadsOnlyWhatFitsAfterWaste()
    {
        // Full wagon, but the depot only has 10 free and loses 10% in transit:
        // 12 loaded -> 10 delivered, and the rest stays at the source.
        Assert.Equal(12, WagonLoad.Plan(60, 60, 10, 100));
        Assert.Equal(10, DeliveryRules.ApplyWaste(12, 100));

        Assert.Equal(60, WagonLoad.Plan(60, 60, 100, 0));
        Assert.Equal(60, WagonLoad.Plan(60, 60, 600, 0));
        Assert.Equal(30, WagonLoad.Plan(60, 30, 600, 0));
        Assert.Equal(0, WagonLoad.Plan(60, 60, 0, 0));
        Assert.Equal(0, WagonLoad.Plan(60, 0, 600, 0));
        // 100% waste can never deliver anything.
        Assert.Equal(0, WagonLoad.Plan(60, 60, 600, 1000));
    }

    [Fact]
    public void Shipment_NearlyFullDepotGetsAPartialLoadAndFillsUp()
    {
        var sim = TestData.MakeSimulation(new[] { new string('G', 20) });
        Building town = sim.Buildings.Single(b => b.Owner == Faction.Player && b.Def.Key == "town");
        sim.GetEconomy(Faction.Player).AddTimber(100);
        Assert.True(sim.TryPlaceBuilding("depot", H(5, 0), Faction.Player, out Building? depot, out _));
        for (int i = 0; i < 300; i++) sim.Step();
        Assert.True(depot!.IsComplete);

        depot.AddFood(240); // 35 free of 275
        Assert.True(sim.TryCreateShipment(
            Faction.Player,
            RouteEndpoint.FromBuilding(town.Id),
            depot.Id,
            1,
            ShipmentPriority.Normal,
            CutPolicy.Detour,
            Array.Empty<Hex>(),
            out Shipment? shipment,
            out ShipmentRejection rejection), rejection.ToString());

        Assert.Equal(ShipmentWarning.DestinationNearlyFull, shipment!.Warning);

        ShipmentWagon wagon = shipment.Wagons.Single();
        sim.Step();
        Assert.Equal(ShipmentWagonState.Loading, wagon.State);
        Assert.Equal(39, wagon.Cargo); // enough to fill 35 after the depot's 10% waste
        Assert.Equal(261, town.FoodStock);

        for (int i = 0; i < 800 && depot.FoodStock < 275; i++) sim.Step();

        Assert.Equal(275, depot.FoodStock);
        Assert.Equal(0, wagon.Cargo); // nothing rides back this time
    }

    [Fact]
    public void Shipment_UnloadingFinishesEvenIfTheRouteIsPaused()
    {
        var sim = TestData.MakeSimulation(
            new[] { "GGG" },
            sites: new[] { new TestSite("lumber", "player", "Timber Camp", 0, 0) });
        Building town = sim.Buildings.Single(b => b.Def.Key == "town");
        Extractor lumber = sim.Extractors.Single();
        Assert.True(sim.TryCreateShipment(
            Faction.Player,
            RouteEndpoint.FromExtractor(lumber.Id),
            town.Id,
            1,
            ShipmentPriority.Normal,
            CutPolicy.Detour,
            Array.Empty<Hex>(),
            out Shipment? shipment,
            out _));

        for (int i = 0; i < 80 && shipment!.Wagons.Single().State != ShipmentWagonState.Unloading; i++)
            sim.Step();
        ShipmentWagon wagon = shipment!.Wagons.Single();
        Assert.Equal(ShipmentWagonState.Unloading, wagon.State);
        Assert.Equal(260, sim.GetEconomy(Faction.Player).Timber); // delivered on arrival

        Assert.True(sim.SetShipmentPaused(Faction.Player, shipment.Id, true, out _));
        for (int i = 0; i < 20; i++) sim.Step();
        Assert.NotEqual(ShipmentWagonState.Unloading, wagon.State);
        Assert.Equal(ShipmentWagonState.Returning, wagon.State);
    }
}
