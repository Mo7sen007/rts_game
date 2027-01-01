using BreadAndPowder.Sim;
using System;
using System.Linq;
using Xunit;

namespace BreadAndPowder.Tests;

public sealed class PathOptimizationTests
{
    private static Balance Balance => TestData.Balance;

    private static Hex H(int col, int row) => Hex.FromOddROffset(col, row);

    [Fact]
    public void Balance_DefinesPathCacheAndShipmentRouteUpdateBudget()
    {
        Assert.Equal(256, Balance.Routes.PathCacheSize);
        Assert.Equal(2, Balance.Routes.ShipmentRouteUpdatesPerTick);
    }

    [Fact]
    public void SimulationPathCache_ReusesRepeatedQueriesAndInvalidatesOnTopologyChange()
    {
        var sim = TestData.MakeSimulation(
            new[] { new string('G', 10) },
            typedSquads: new[] { ("Walker", 0, 0, "pikeman") });
        Squad squad = sim.Squads.Single();

        Assert.True(sim.IssueMoveOrder(squad.Id, H(5, 0)));
        long searches = sim.PathSearches;
        long misses = sim.PathCacheMisses;
        long hits = sim.PathCacheHits;
        Assert.True(searches > 0);
        Assert.Equal(searches, misses);
        Assert.Equal(0, hits);

        // Same query, same state: served from the cache without another A*.
        Assert.True(sim.IssueMoveOrder(squad.Id, H(5, 0)));
        Assert.Equal(searches, sim.PathSearches);
        Assert.Equal(misses, sim.PathCacheMisses);
        Assert.Equal(hits + 1, sim.PathCacheHits);

        // A topology revision invalidates cached routes.
        sim.Roads.TouchTopology();
        Assert.True(sim.IssueMoveOrder(squad.Id, H(5, 0)));
        Assert.Equal(searches + 1, sim.PathSearches);
        Assert.Equal(misses + 1, sim.PathCacheMisses);
        Assert.Equal(hits + 1, sim.PathCacheHits);
    }

    [Fact]
    public void NewRoad_SpreadsShipmentRouteRecomputesAcrossTicks()
    {
        var sim = new Simulation(Balance, TestData.MainMap, seed: 7);
        Assert.Equal(4, sim.Shipments.Count);
        Assert.Equal(0, sim.PendingRouteUpdateCount);

        // A short grass road in the empty south-west of Two Fords.
        Assert.True(sim.TryBuildRoad(
            Faction.Player, new[] { H(0, 12), H(1, 12), H(2, 12) }, out _, out _));

        // Tick 20 completes the first segment: all four shipments become dirty,
        // but only the per-tick budget is recomputed immediately.
        for (int i = 0; i < 20; i++) sim.Step();
        Assert.Equal(2, sim.PendingRouteUpdateCount);

        // Next tick drains the remaining queued routes.
        sim.Step();
        Assert.Equal(0, sim.PendingRouteUpdateCount);
    }
}
