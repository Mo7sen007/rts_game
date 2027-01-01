using BreadAndPowder.Sim;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace BreadAndPowder.Tests;

public sealed class Milestone1Tests
{
    private static Balance TestBalance => TestData.Balance;
    private static HexMap TestMap => TestData.MainMap;

    [Fact]
    public void Balance_LoadsTickRateAndTerrainCosts()
    {
        Balance balance = TestBalance;

        Assert.Equal(10, balance.TicksPerSecond);
        Assert.Equal(1000, balance.CostScale);

        AssertCost(balance, 'G', move: 1000, supply: 1000, passable: true);
        AssertCost(balance, 'F', move: 1700, supply: 1200, passable: true);
        AssertCost(balance, 'H', move: 1400, supply: 1200, passable: true);
        AssertCost(balance, 'M', move: 2000, supply: 1500, passable: true);
        AssertCost(balance, 'S', move: 2000, supply: 1600, passable: true);
        AssertCost(balance, '~', move: 1000, supply: 1000, passable: false);

        Assert.Equal(600, balance.Road.SupplyCost);
        Assert.Equal(5, balance.Road.TerrainCost('G'));
        Assert.Equal(8, balance.Road.TerrainCost('F'));
        Assert.Equal(8, balance.Road.TerrainCost('H'));
        Assert.Equal(12, balance.Road.TerrainCost('S'));
        Assert.Equal(15, balance.Road.TerrainCost('M'));
        Assert.Equal(30, balance.Road.BridgeCost);
        Assert.Equal(20, balance.Road.BuildTicksPerSegment);
        Assert.Equal(30, balance.Road.RepairTicksPerSegment);
        Assert.Equal(400, balance.Road.RepairCostPermille);
        Assert.Equal(50, balance.Road.SabotageTicks);
        Assert.Equal(100, balance.Road.BridgeSabotageTicks);
        Assert.Equal(1, balance.Road.GuardRadius);
        Assert.Equal(300, balance.Road.SquadSpeedBonusPermille);
        Assert.Equal(769, balance.Road.SquadMoveCost);
    }

    private static void AssertCost(Balance balance, char code, int move, int supply, bool passable)
    {
        TerrainDef terrain = balance.Terrain[code];
        Assert.Equal(move, terrain.MoveCost);
        Assert.Equal(supply, terrain.SupplyCost);
        Assert.Equal(passable, terrain.Passable);
    }

    [Fact]
    public void Balance_LoadsTheSupplyLadder()
    {
        Balance balance = TestBalance;

        AssertBuilding(balance, "town", reach: 22, stock: 1025, waste: 0, timber: 0,
            buildTicks: 0, upgrade: null);
        AssertBuilding(balance, "settlement", reach: 20, stock: 775, waste: 0, timber: 250,
            buildTicks: 600, upgrade: null);
        AssertBuilding(balance, "warehouse", reach: 16, stock: 650, waste: 0, timber: 150,
            buildTicks: 600, upgrade: "settlement");
        AssertBuilding(balance, "depot", reach: 10, stock: 275, waste: 100, timber: 60,
            buildTicks: 300, upgrade: "warehouse");
        AssertBuilding(balance, "camp", reach: 5, stock: 125, waste: 250, timber: 15,
            buildTicks: 150, upgrade: "depot");
        AssertBuilding(balance, "drop_point", reach: 1, stock: 75, waste: 350, timber: 0,
            buildTicks: 0, upgrade: null);

        Assert.True(balance.Buildings["town"].IsStarting);
        Assert.Equal('T', balance.Buildings["town"].Letter);
        Assert.Equal('N', balance.Buildings["settlement"].Letter);
        Assert.Equal('W', balance.Buildings["warehouse"].Letter);
        Assert.Equal('D', balance.Buildings["depot"].Letter);
        Assert.Equal('C', balance.Buildings["camp"].Letter);
        Assert.Equal('X', balance.Buildings["drop_point"].Letter);

        Assert.False(balance.Buildings["town"].Buildable);
        Assert.True(balance.Buildings["warehouse"].Buildable);
        Assert.True(balance.Buildings["depot"].Buildable);
        Assert.False(balance.Buildings["camp"].Buildable);
        Assert.False(balance.Buildings["drop_point"].Buildable);
        Assert.True(balance.Buildings["siege_workshop"].Buildable);
        Assert.Equal(new[] { "warehouse", "depot", "siege_workshop" },
            balance.BuildableBuildings.Select(b => b.Key));
        Assert.Equal(200, balance.Economy.StartingTimber);
        Assert.Equal(300, balance.Economy.TownStartingFood);

        ExtractorDef farm = balance.Extractors["farm"];
        Assert.Equal('P', farm.Letter);
        Assert.Equal(ResourceType.Food, farm.Resource);
        Assert.Equal(120, farm.ProductionPerMinute);
        Assert.Equal(120, farm.BufferCapacity);
        Assert.Equal(60, farm.StartingBuffer);

        ExtractorDef lumber = balance.Extractors["lumber"];
        Assert.Equal('L', lumber.Letter);
        Assert.Equal(ResourceType.Timber, lumber.Resource);
        Assert.Equal(90, lumber.ProductionPerMinute);
    }

    private static void AssertBuilding(
        Balance balance, string key, int reach, int stock, int waste, int timber,
        int buildTicks, string? upgrade)
    {
        BuildingDef building = balance.Buildings[key];
        Assert.Equal(reach, building.Reach);
        Assert.Equal(stock, building.FoodStock);
        Assert.Equal(waste, building.WastePermille);
        Assert.Equal(timber, building.TimberCost);
        Assert.Equal(buildTicks, building.BuildTicks);
        Assert.Equal(upgrade, building.UpgradesTo);
    }

    [Fact]
    public void Balance_LoadsSquadAndLogisticsRules()
    {
        SquadRules squads = TestBalance.Squads;
        Assert.Equal(30, squads.EatFoodEveryTicks);
        Assert.Equal(10, squads.CarriedFood);
        Assert.Equal(1000, squads.SpeedPermillePerSecond);
        Assert.Equal(200, squads.SuppliedSpeedBonusPermille);
        Assert.Equal(250, squads.HungrySpeedPenaltyPermille);
        Assert.Equal(450, squads.HungryTicks);
        Assert.Equal(20, squads.StarveDamagePermille);
        Assert.Equal(50, squads.StarveDamageEveryTicks);
        Assert.Equal(1000, squads.MaxHealthPermille);

        LogisticsRules logistics = TestBalance.Logistics;
        Assert.Equal(60, logistics.WagonCapacity);
        Assert.Equal(2000, logistics.WagonRoadSpeedPermillePerSecond);
        Assert.Equal(800, logistics.WagonOffroadSpeedPermillePerSecond);
        Assert.Equal(30, logistics.LoadTicks);
        Assert.Equal(10, logistics.UnloadTicks);
        Assert.Equal(40, logistics.DropOffFood);
        Assert.Equal(30, logistics.DropOffTimber);
        Assert.Equal(350, logistics.DropOffLossPermille);
        Assert.Equal(200, logistics.DropOffWaitTicks);
        Assert.Equal(1, logistics.LootFoodPerTick);
        Assert.Equal(70, logistics.DropWagonCapacity);
        Assert.Equal(1, logistics.DropAcceptRadius);
        Assert.Equal(1, logistics.CampBuildRadius);

        RouteRules routes = TestBalance.Routes;
        Assert.Equal(6, routes.WagonPool);
        Assert.Equal(2, routes.WagonsPerWarehouse);
        Assert.Equal(40, routes.ExtraWagonTimberCost);
        Assert.Equal(150, routes.WagonRespawnTicks);
        Assert.Equal(1, routes.MinWagonsPerRoute);
        Assert.Equal(3, routes.MaxWagonsPerRoute);

        Assert.Equal(200, TestBalance.Alerts.StockLowPermille);
        Assert.Equal(300, TestBalance.Alerts.StockRearmPermille);
    }

    [Fact]
    public void Map_IsThirtyByTwentyWithSixHundredUniqueHexes()
    {
        HexMap map = TestMap;

        Assert.Equal("Two Fords", map.Name);
        Assert.Equal(30, map.Width);
        Assert.Equal(20, map.Height);
        Assert.Equal(600, map.Tiles.Count);
        Assert.Equal(600, map.Tiles.Select(t => t.Coord).Distinct().Count());
        Assert.All(map.Tiles, tile => Assert.NotNull(tile.Terrain));
    }

    [Fact]
    public void Map_StartingSitesArePresentAndOnPassableGround()
    {
        HexMap map = TestMap;

        MapSite playerTown = map.Sites.Single(
            s => s.Kind == MapSiteKind.Town && s.Owner == Faction.Player);
        Assert.Equal("Miller's Rest", playerTown.Name);
        Assert.Equal(4, playerTown.Col);
        Assert.Equal(10, playerTown.Row);

        MapSite enemyTown = map.Sites.Single(
            s => s.Kind == MapSiteKind.Town && s.Owner == Faction.Enemy);
        Assert.Equal("Ashford", enemyTown.Name);

        Assert.Equal(2, map.Sites.Count(s => s.Kind == MapSiteKind.Farm));
        Assert.Equal(2, map.Sites.Count(s => s.Kind == MapSiteKind.LumberCamp));
        Assert.All(map.Sites, site => Assert.True(map.IsPassable(site.Position)));
    }

    [Fact]
    public void Map_EveryLandHexIsReachableFromThePlayerTown()
    {
        HexMap map = TestMap;
        MapSite town = map.Sites.Single(
            s => s.Kind == MapSiteKind.Town && s.Owner == Faction.Player);

        HashSet<Hex> land = map.Tiles
            .Where(t => t.Terrain.Passable)
            .Select(t => t.Coord)
            .ToHashSet();

        var reachable = new HashSet<Hex> { town.Position };
        var frontier = new Queue<Hex>();
        frontier.Enqueue(town.Position);
        while (frontier.Count > 0)
        {
            Hex current = frontier.Dequeue();
            foreach (Hex direction in Hex.Directions)
            {
                Hex next = current + direction;
                if (land.Contains(next) && reachable.Add(next))
                    frontier.Enqueue(next);
            }
        }

        Assert.Equal(land.Count, reachable.Count);
    }

    [Fact]
    public void Hex_NeighborsAreAtDistanceOne()
    {
        foreach (Hex start in new[] { new Hex(0, 0), new Hex(4, 10), new Hex(-3, 7) })
        {
            Assert.Equal(6, Hex.Directions
                .Select(d => start + d)
                .Distinct()
                .Count());

            Assert.All(Hex.Directions, direction =>
                Assert.Equal(1, start.DistanceTo(start + direction)));

            Assert.Equal(0, start.DistanceTo(start));
        }
    }

    [Fact]
    public void Hex_DistanceIsSymmetric()
    {
        var coords = new[]
        {
            new Hex(0, 0), new Hex(1, 0), new Hex(4, 10), new Hex(-3, 7),
            new Hex(12, 3), new Hex(-8, 15),
        };

        foreach (Hex a in coords)
        foreach (Hex b in coords)
            Assert.Equal(a.DistanceTo(b), b.DistanceTo(a));
    }

    [Fact]
    public void Hex_OffsetConversionRoundTrips()
    {
        for (int row = 0; row < 20; row++)
        for (int col = 0; col < 30; col++)
        {
            Hex axial = Hex.FromOddROffset(col, row);
            var (roundTripCol, roundTripRow) = axial.ToOddROffset();
            Assert.Equal(col, roundTripCol);
            Assert.Equal(row, roundTripRow);
        }
    }

    [Fact]
    public void Simulation_AdvancesExactlyOneTickPerStep()
    {
        var sim = new Simulation(TestBalance, TestMap);

        Assert.Equal(0, sim.TickCount);
        for (int i = 0; i < 10; i++) sim.Step();
        Assert.Equal(10, sim.TickCount);
    }

    [Fact]
    public void Simulation_RandomIsSeededAndStable()
    {
        var a = new Simulation(TestBalance, TestMap, seed: 424242);
        var b = new Simulation(TestBalance, TestMap, seed: 424242);
        var c = new Simulation(TestBalance, TestMap, seed: 424243);

        for (int i = 0; i < 32; i++)
            Assert.Equal(a.Random.NextULong(), b.Random.NextULong());

        Assert.NotEqual(a.Random.NextULong(), c.Random.NextULong());

        var range = new Simulation(TestBalance, TestMap, seed: 7);
        for (int i = 0; i < 500; i++)
        {
            int value = range.Random.NextInt(5, 9);
            Assert.InRange(value, 5, 8);
        }
    }

    [Fact]
    public void Fix_UsesFixedPointPermilleMath()
    {
        Fix value = Fix.FromPermille(1500);

        Assert.Equal(1.5, value.ToDouble(), 10);
        Assert.Equal(3.0, value.Multiply(Fix.FromInt(2)).ToDouble(), 10);
        Assert.Equal(0.75, value.Divide(Fix.FromInt(2)).ToDouble(), 10);
        Assert.Equal(2.5, (Fix.FromInt(2) + Fix.FromPermille(500)).ToDouble(), 10);
        Assert.Equal(1, Fix.FromPermille(1999).FloorToInt());
    }
}
