using BreadAndPowder.Sim;
using System.Linq;
using Xunit;

namespace BreadAndPowder.Tests;

public sealed class MapRegionTests
{
    private static Hex H(int col, int row) => Hex.FromOddROffset(col, row);

    [Fact]
    public void IronMarches_IsAFullRegionMapWithContestedIron()
    {
        HexMap map = HexMap.LoadFromJson(
            TestData.ReadFile("maps/iron_marches.json"), TestData.Balance);

        Assert.Equal("Iron Marches", map.Name);
        Assert.Equal(60, map.Width);
        Assert.Equal(40, map.Height);

        MapSite[] veins = map.Sites.Where(s => s.Kind == MapSiteKind.IronDeposit).ToArray();
        Assert.Equal(6, veins.Length);
        Assert.All(veins, v =>
        {
            Assert.Equal(Faction.Neutral, v.Owner);
            Assert.True(v.Reserve >= 1000, $"{v.Name} reserve {v.Reserve}");
        });

        MapSite[] towns = map.Sites.Where(s => s.Kind == MapSiteKind.Town).ToArray();
        Assert.Equal(2, towns.Length);
        foreach (MapSite vein in veins)
        {
            foreach (MapSite town in towns)
                Assert.True(town.Position.DistanceTo(vein.Position) > 10,
                    $"{vein.Name} is too close to {town.Name}");
        }

        // Home deposits are small; the contested veins are the long-term supply.
        Assert.All(map.Sites.Where(s => s.Owner == Faction.Player &&
                                        s.Kind is MapSiteKind.Farm or MapSiteKind.LumberCamp),
            s => Assert.InRange(s.Reserve, 1, 999));

        var sim = new Simulation(TestData.Balance, map);
        Assert.True(sim.Extractors.Count >= 8, $"{sim.Extractors.Count} extractors");
        Assert.True(sim.Shipments.Count >= 6, $"{sim.Shipments.Count} shipments");
        for (int i = 0; i < 100; i++) sim.Step();
        Assert.Null(sim.Winner);
    }

    [Fact]
    public void TwoFords_LoadsWithItsLegacyLayoutAndIronVeins()
    {
        HexMap map = HexMap.LoadFromJson(
            TestData.ReadFile("maps/two_fords.json"), TestData.Balance);
        Assert.Equal(30, map.Width);
        Assert.Equal(20, map.Height);
        Assert.Equal(2, map.Sites.Count(s => s.Kind == MapSiteKind.IronDeposit));
    }

    [Fact]
    public void IronMarches_HasMultipleLandRoutesAcrossTheRiver()
    {
        HexMap map = HexMap.LoadFromJson(
            TestData.ReadFile("maps/iron_marches.json"), TestData.Balance);

        // Three fords are walkable land through the river band.
        int crossings = 0;
        for (int row = 0; row < map.Height; row++)
        {
            if (map.TerrainAt(H(29, row))!.Passable && map.TerrainAt(H(30, row))!.Passable)
                crossings++;
        }
        Assert.True(crossings >= 3, $"only {crossings} passable river rows");
    }
}
