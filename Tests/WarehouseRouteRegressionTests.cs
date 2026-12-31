using BreadAndPowder.Sim;
using System;
using System.Linq;
using Xunit;

namespace BreadAndPowder.Tests;

public sealed class WarehouseRouteRegressionTests
{
    private static Hex H(int c, int r) => Hex.FromOddROffset(c, r);

    [Fact]
    public void TownToWarehouseRouteLoadsAndDeliversAfterWarehouseConstruction()
    {
        var sim = TestData.MakeSimulation(new[] { new string('G', 20) });
        Building town = sim.Buildings.Single(b => b.Owner == Faction.Player && b.Def.Key == "town");
        sim.GetEconomy(Faction.Player).AddTimber(100);
        Assert.True(sim.TryPlaceBuilding("warehouse", H(5, 0), Faction.Player, out Building? warehouse, out _));
        // Route before construction finishes: the wagon must wait, then start
        // automatically when the warehouse becomes operational.
        Assert.True(sim.TryCreateShipment(
            Faction.Player,
            RouteEndpoint.FromBuilding(town.Id),
            warehouse!.Id,
            1,
            ShipmentPriority.Normal,
            CutPolicy.Detour,
            Array.Empty<Hex>(),
            out Shipment? earlyShipment,
            out ShipmentRejection earlyRejection), earlyRejection.ToString());
        Assert.Equal(ShipmentWagonState.AtSource, earlyShipment!.Wagons.Single().State);

        for (int i = 0; i < warehouse.Def.BuildTicks; i++) sim.Step();
        Assert.True(warehouse.IsComplete);

        Shipment shipment = earlyShipment;
        Assert.Equal(ShipmentWarning.None, shipment.Warning);
        // The wagon can start as soon as the warehouse completes, so its first load
        // may already have consumed 60 food by this point.
        Assert.Equal(240, town.FoodStock);
        for (int i = 0; i < 600 && warehouse.FoodStock == 0; i++) sim.Step();

        Assert.True(warehouse.FoodStock > 0,
            $"state={shipment.Wagons.Single().State} cargo={shipment.Wagons.Single().Cargo} " +
            $"warning={shipment.Warning} blocked={shipment.IsRouteBlocked} town={town.FoodStock} warehouse={warehouse.FoodStock}");
    }
}
