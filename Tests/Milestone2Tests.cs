using BreadAndPowder.Sim;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace BreadAndPowder.Tests;

public sealed class Milestone2Tests
{
    private static Balance Balance => TestData.Balance;

    private static Hex H(int col, int row) => Hex.FromOddROffset(col, row);

    [Fact]
    public void MainMap_LoadsRoadsAndStartingSquads()
    {
        HexMap map = TestData.MainMap;

        Assert.Equal(11, map.Roads.Count);
        Assert.True(map.HasRoad(H(14, 5), H(15, 5)));
        Assert.True(map.HasRoad(H(15, 5), H(14, 5)));
        Assert.True(map.HasRoad(H(16, 14), H(17, 14)));
        Assert.False(map.HasRoad(H(14, 5), H(16, 5)));

        // Enemy-owned roads come from the map as starting roads, not static neutral edges.
        Assert.Equal(2, map.StartingRoads.Count);
        Assert.All(map.StartingRoads, road => Assert.Equal(Faction.Enemy, road.Owner));

        Assert.Equal(6, map.StartingSquads.Count);
        Assert.Equal(3, map.StartingSquads.Count(s => s.Owner == Faction.Player));
        Assert.Equal(3, map.StartingSquads.Count(s => s.Owner == Faction.Enemy));
        Assert.All(map.StartingSquads, s => Assert.True(map.IsPassable(s.Position)));

        Assert.Equal("1st Foot", map.StartingSquads[0].Name);
        Assert.Equal(SquadType.Pikeman, map.StartingSquads[0].Type);
        Assert.Equal("2nd Foot", map.StartingSquads[1].Name);
        Assert.Equal(SquadType.Archer, map.StartingSquads[1].Type);
        Assert.Equal("Ashford Riders", map.StartingSquads[2].Name);
        Assert.Equal(SquadType.Cavalry, map.StartingSquads[2].Type);
        Assert.Equal("Ashford Guard", map.StartingSquads[3].Name);
        Assert.Equal("Hollow Riders", map.StartingSquads[4].Name);
        Assert.Equal("Hollow Bows", map.StartingSquads[5].Name);
    }

    [Fact]
    public void Simulation_SpawnsSquadsWithStableIds()
    {
        var sim = new Simulation(Balance, TestData.MainMap);

        Assert.Equal(6, sim.Squads.Count);
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6 }, sim.Squads.Select(s => s.Id));

        Squad first = sim.GetSquad(1)!;
        Assert.Equal("1st Foot", first.Name);
        Assert.Equal(Faction.Player, first.Owner);
        Assert.Equal(H(6, 10), first.Position);
        Assert.Equal('1', first.Badge);
        Assert.False(first.IsMoving);

        Assert.Equal(Faction.Enemy, sim.GetSquad(4)!.Owner);
        Assert.Null(sim.GetSquad(99));
    }

    [Fact]
    public void Pathfinder_FindsGrassPathAndCost()
    {
        HexMap map = TestData.MakeMap(new[] { "GGGGGGGG" });
        var pathfinder = new HexPathfinder(map, Balance);

        PathResult? result = pathfinder.FindPath(H(0, 0), H(5, 0));

        Assert.NotNull(result);
        Assert.Equal(5, result!.Path.Count);
        Assert.Equal(5000, result.Cost);
        Assert.Equal(H(5, 0), result.Path[^1]);
        Assert.DoesNotContain(H(0, 0), result.Path);
        Assert.All(result.Path, hex => Assert.True(map.IsPassable(hex)));
    }

    [Fact]
    public void Pathfinder_AvoidsWaterOrReturnsNoPath()
    {
        HexMap map = TestData.MakeMap(new[]
        {
            "GG~GG",
            "GG~GG",
            "GGGGG",
        });
        var pathfinder = new HexPathfinder(map, Balance);

        PathResult? around = pathfinder.FindPath(H(0, 0), H(4, 0));
        Assert.NotNull(around);
        Assert.All(around!.Path, hex => Assert.True(map.IsPassable(hex)));
        Assert.True(around.Cost > 4000);

        Assert.Null(pathfinder.FindPath(H(0, 0), H(2, 0)));
    }

    [Fact]
    public void Pathfinder_PrefersCheaperGrassDetourOverForest()
    {
        HexMap map = TestData.MakeMap(new[]
        {
            "GGGGG",
            "GFFFG",
            "GGGGG",
        });
        var pathfinder = new HexPathfinder(map, Balance);

        PathResult? result = pathfinder.FindPath(H(0, 1), H(4, 1));

        Assert.NotNull(result);
        Assert.Equal(5000, result!.Cost);
        Assert.All(result.Path, hex => Assert.NotEqual('F', map.TerrainAt(hex)!.Code));
    }

    [Fact]
    public void Pathfinder_UsesRoadCostOnRoadEdges()
    {
        var roads = new List<List<int[]>>
        {
            new()
            {
                new[] { 0, 0 }, new[] { 1, 0 }, new[] { 2, 0 },
                new[] { 3, 0 }, new[] { 4, 0 }, new[] { 5, 0 },
            },
        };
        HexMap map = TestData.MakeMap(new[] { "GGGGGG" }, roads: roads);
        var pathfinder = new HexPathfinder(map, Balance);

        PathResult? result = pathfinder.FindPath(H(0, 0), H(5, 0));

        Assert.NotNull(result);
        Assert.Equal(3845, result!.Cost); // 5 road steps at 769 each (30% faster squads)
        Assert.Equal(769, HexPathfinder.SquadStepCost(map, Balance, null, H(0, 0), H(1, 0)));
        Assert.Equal(769, HexPathfinder.SquadStepCost(map, Balance, null, H(1, 0), H(0, 0)));

        // Wagons: a road step is worth 400 route-cost units (0.5 s at 2.0 hexes/s).
        PathResult? wagon = pathfinder.FindWagonPath(H(0, 0), H(5, 0));
        Assert.NotNull(wagon);
        Assert.Equal(5, wagon!.Path.Count);
        Assert.Equal(2000, wagon.Cost);
    }

    [Fact]
    public void Pathfinder_IsDeterministicAndHandlesSameHex()
    {
        HexMap map = TestData.MainMap;
        var pathfinder = new HexPathfinder(map, Balance);

        PathResult? first = pathfinder.FindPath(H(5, 11), H(20, 10));
        PathResult? second = pathfinder.FindPath(H(5, 11), H(20, 10));

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(first!.Cost, second!.Cost);
        Assert.Equal(first.Path.ToArray(), second.Path.ToArray());

        PathResult? same = pathfinder.FindPath(H(5, 11), H(5, 11));
        Assert.NotNull(same);
        Assert.Empty(same!.Path);
        Assert.Equal(0, same.Cost);
    }

    [Fact]
    public void Squad_MovesOneGrassHexPerSecond()
    {
        var sim = TestData.MakeSimulation(
            new[] { new string('G', 40) },
            typedSquads: new[] { ("Testers", 0, 0, "archer") });
        Squad squad = sim.Squads.Single();

        Assert.True(sim.IssueMoveOrder(squad.Id, H(2, 0)));
        Assert.Equal(2, squad.Path.Count);
        Assert.Equal(1000, squad.CurrentStepCost);

        for (int i = 0; i < 9; i++) sim.Step();
        Assert.Equal(H(0, 0), squad.Position);
        Assert.Equal(900, squad.StepProgress);

        sim.Step();
        Assert.Equal(H(1, 0), squad.Position);
        Assert.Equal(0, squad.StepProgress);
        Assert.Equal(1000, squad.CurrentStepCost);

        for (int i = 0; i < 10; i++) sim.Step();
        Assert.Equal(H(2, 0), squad.Position);
        Assert.False(squad.IsMoving);
        Assert.Equal(0, squad.StepProgress);
        Assert.Equal(0, squad.CurrentStepCost);
    }

    [Fact]
    public void Squad_ForestAndRoadStepsTakeTheirCostInTicks()
    {
        var forestSim = TestData.MakeSimulation(
            new[] { "GF" + new string('G', 38) },
            typedSquads: new[] { ("Woodsmen", 0, 0, "archer") });
        Squad forestSquad = forestSim.Squads.Single();
        Assert.True(forestSim.IssueMoveOrder(forestSquad.Id, H(1, 0)));

        for (int i = 0; i < 16; i++) forestSim.Step();
        Assert.Equal(H(0, 0), forestSquad.Position);
        Assert.Equal(1600, forestSquad.StepProgress);

        forestSim.Step();
        Assert.Equal(H(1, 0), forestSquad.Position);
        Assert.False(forestSquad.IsMoving);

        var roads = new List<List<int[]>> { new() { new[] { 0, 0 }, new[] { 1, 0 } } };
        var roadSim = TestData.MakeSimulation(
            new[] { new string('G', 40) },
            typedSquads: new[] { ("Roadies", 0, 0, "archer") },
            roads: roads);
        Squad roadSquad = roadSim.Squads.Single();
        Assert.True(roadSim.IssueMoveOrder(roadSquad.Id, H(2, 0)));
        Assert.Equal(769, roadSquad.CurrentStepCost);

        for (int i = 0; i < 7; i++) roadSim.Step();
        Assert.Equal(H(0, 0), roadSquad.Position);
        Assert.Equal(700, roadSquad.StepProgress);

        roadSim.Step();
        Assert.Equal(H(1, 0), roadSquad.Position);
        Assert.Equal(31, roadSquad.StepProgress); // 800 progress - 769 road step
        Assert.Equal(1000, roadSquad.CurrentStepCost);

        for (int i = 0; i < 10; i++) roadSim.Step();
        Assert.Equal(H(2, 0), roadSquad.Position);
        Assert.False(roadSquad.IsMoving);
    }

    [Fact]
    public void GroupMove_AssignsDistinctSlotsAndIsOrderIndependent()
    {
        string[] rows = Enumerable.Repeat("GGGGGGG", 7).ToArray();
        var spawns = new[] { ("First", 0, 0), ("Second", 0, 2) };

        var first = TestData.MakeSimulation(rows, spawns);
        Hex target = H(3, 3);
        Assert.True(first.IssueGroupMove(new[] { 1, 2 }, target));

        Assert.All(first.Squads, s => Assert.True(s.IsMoving));
        Hex firstDest = first.GetSquad(1)!.Path[^1];
        Hex secondDest = first.GetSquad(2)!.Path[^1];
        Assert.NotEqual(firstDest, secondDest);
        Assert.True(firstDest == target || secondDest == target);
        Assert.True(firstDest.DistanceTo(target) <= 1);
        Assert.True(secondDest.DistanceTo(target) <= 1);

        var second = TestData.MakeSimulation(rows, spawns);
        Assert.True(second.IssueGroupMove(new[] { 2, 1 }, target));
        Assert.Equal(firstDest, second.GetSquad(1)!.Path[^1]);
        Assert.Equal(secondDest, second.GetSquad(2)!.Path[^1]);
    }

    [Fact]
    public void Simulation_DoesNotMoveEnemySquadsOnPlayerOrders()
    {
        var sim = new Simulation(Balance, TestData.MainMap);
        Squad enemy = sim.Squads.First(s => s.Owner == Faction.Enemy);

        Assert.False(sim.IssueMoveOrder(enemy.Id, H(20, 10)));
        Assert.False(enemy.IsMoving);
    }

    [Fact]
    public void MoveOrders_RequireAnExistingSelectedSquad()
    {
        var sim = new Simulation(Balance, TestData.MakeMap(new[] { "GGGGG" }), seed: 1);

        Assert.False(sim.IssueMoveOrder(1, H(0, 0)));
        Assert.False(sim.IssueGroupMove(Array.Empty<int>(), H(0, 0)));
    }

    [Fact]
    public void GroupMove_ReturnsFalseForWaterTarget()
    {
        string[] rows =
        {
            "GGGGG",
            "GGGGG",
            "GG~GG",
            "GGGGG",
            "GGGGG",
        };
        var sim = TestData.MakeSimulation(
            rows,
            squads: new[] { ("A", 0, 0), ("B", 0, 1) });

        Assert.False(sim.IssueGroupMove(new[] { 1, 2 }, H(2, 2)));
        Assert.All(sim.Squads, s => Assert.False(s.IsMoving));
    }
}
