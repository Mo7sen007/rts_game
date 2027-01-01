using BreadAndPowder.Sim;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace BreadAndPowder.Tests;

public sealed class Stage3Tests
{
    private static Balance Balance => TestData.Balance;

    private static Hex H(int col, int row) => Hex.FromOddROffset(col, row);

    private static string[] GrassRow(int width) => new[] { new string('G', width) };

    private static string[] GrassMap(int width, int height) =>
        Enumerable.Repeat(new string('G', width), height).ToArray();

    private static TestSite Farm(int col, int row, string owner = "player") =>
        new("farm", owner, "Farm", col, row);

    private static void StepUntil(Simulation sim, Func<bool> condition, int maxTicks = 6000)
    {
        for (int i = 0; i < maxTicks && !condition(); i++)
            sim.Step();
        Assert.True(condition(), "condition was not reached in time");
    }

    private static List<Hex> RowPath(int colFrom, int colTo, int row)
    {
        var path = new List<Hex>();
        int step = colFrom <= colTo ? 1 : -1;
        for (int col = colFrom; col != colTo + step; col += step)
            path.Add(H(col, row));
        return path;
    }

    // ============================================================ roads

    [Fact]
    public void RoadPreview_ChargesByEnteredHexTerrainAndBridgePrice()
    {
        var sim = TestData.MakeSimulation(new[] { "GFHSM~G", "GGGGGGG" });

        // Entering F, H, S, M then a water hex (bridge).
        RoadPreview preview = sim.PreviewRoad(Faction.Player, new[]
        {
            H(0, 0), H(1, 0), H(2, 0), H(3, 0), H(4, 0), H(5, 0),
        });

        Assert.True(preview.Legal);
        Assert.Equal(5, preview.Steps.Count);
        Assert.Equal(new[] { 8, 8, 12, 15, 30 }, preview.Steps.Select(s => s.Cost).ToArray());
        Assert.Equal(73, preview.TotalCost);
        Assert.Equal(100, preview.TotalTicks); // 5 segments * 2 s
        Assert.Equal(RoadWorkKind.Build, preview.Steps[^1].Kind);
        Assert.Equal(RoadKind.Bridge, preview.Steps[^1].SegmentKind);
        Assert.Equal(RoadKind.Road, preview.Steps[0].SegmentKind);

        // Entering grass costs 5.
        RoadPreview intoGrass = sim.PreviewRoad(Faction.Player, new[] { H(1, 0), H(0, 0) });
        Assert.True(intoGrass.Legal);
        Assert.Equal(5, intoGrass.TotalCost);
        Assert.Equal(20, intoGrass.TotalTicks);

        // Not enough timber: the 78-timber path is refused once only 55 remains.
        Hex[] longPath = { H(0, 0), H(1, 0), H(2, 0), H(3, 0), H(4, 0), H(5, 0), H(6, 0) };
        Assert.True(sim.TrySpendTimberForTest(145)); // 55 timber left
        RoadPreview rejected = sim.PreviewRoad(Faction.Player, longPath);
        Assert.False(rejected.Legal);
        Assert.Equal(RoadRejection.NotEnoughTimber, rejected.Rejection);
        Assert.Equal(78, rejected.TotalCost); // 73 + 5 for entering grass at (6,0)
    }

    [Fact]
    public void RoadPreview_RejectsShortInvalidAndOutOfBoundsPaths()
    {
        var sim = TestData.MakeSimulation(GrassRow(6));

        Assert.Equal(RoadRejection.TooShort,
            sim.PreviewRoad(Faction.Player, new[] { H(0, 0) }).Rejection);
        Assert.Equal(RoadRejection.InvalidStep,
            sim.PreviewRoad(Faction.Player, new[] { H(0, 0), H(2, 0) }).Rejection);
        Assert.Equal(RoadRejection.OutOfBounds,
            sim.PreviewRoad(Faction.Player, new[] { H(0, 0), new Hex(99, 99) }).Rejection);
    }

    [Fact]
    public void RoadOrder_ChargesUpfrontAndBuildsOneSegmentAtATimeFromTheStart()
    {
        var sim = TestData.MakeSimulation(GrassRow(6)); // town at (5,0)

        Hex[] path = { H(0, 0), H(1, 0), H(2, 0), H(3, 0) };
        RoadPreview preview = sim.PreviewRoad(Faction.Player, path);
        Assert.True(preview.Legal);
        Assert.Equal(3, preview.WorkSegments);
        Assert.Equal(15, preview.TotalCost);
        Assert.Equal(60, preview.TotalTicks);

        Assert.True(sim.TryBuildRoad(Faction.Player, path, out RoadProject? project, out RoadRejection rejection));
        Assert.Equal(RoadRejection.None, rejection);
        Assert.NotNull(project);
        Assert.Equal(185, sim.GetEconomy(Faction.Player).Timber);
        Assert.Equal(3, sim.Roads.Segments.Count);
        Assert.All(sim.Roads.Segments.Values, s => Assert.Equal(RoadSegmentState.UnderConstruction, s.State));

        RoadSegment first = sim.Roads.SegmentAt(new HexEdge(H(0, 0), H(1, 0)))!;
        RoadSegment second = sim.Roads.SegmentAt(new HexEdge(H(1, 0), H(2, 0)))!;
        RoadSegment third = sim.Roads.SegmentAt(new HexEdge(H(2, 0), H(3, 0)))!;
        Assert.True(first.IsCurrentWork);
        Assert.False(second.IsCurrentWork);
        Assert.False(sim.Roads.HasActiveRoad(H(0, 0), H(1, 0)));
        Assert.False(sim.Roads.HasActiveRoad(H(1, 0), H(2, 0)));

        for (int i = 0; i < 19; i++) sim.Step();
        Assert.Equal(1, first.BuildTicksRemaining);
        Assert.Equal(20, second.BuildTicksRemaining);
        Assert.Equal(RoadSegmentState.UnderConstruction, first.State);

        sim.Step(); // tick 20: first segment active, next one starts
        Assert.Equal(RoadSegmentState.Active, first.State);
        Assert.Equal(RoadSegmentState.UnderConstruction, second.State);
        Assert.True(second.IsCurrentWork);
        Assert.True(sim.Roads.HasActiveRoad(H(0, 0), H(1, 0)));
        Assert.False(sim.Roads.HasActiveRoad(H(1, 0), H(2, 0)));

        for (int i = 0; i < 20; i++) sim.Step();
        Assert.Equal(RoadSegmentState.Active, second.State);
        Assert.Equal(RoadSegmentState.UnderConstruction, third.State);
        Assert.False(project!.IsComplete);

        for (int i = 0; i < 20; i++) sim.Step();
        Assert.Equal(RoadSegmentState.Active, third.State);
        Assert.True(project.IsComplete);
        Assert.Contains(sim.Events, e => e.Kind == SimEventKind.RoadCompleted && e.Faction == Faction.Player);
    }

    [Fact]
    public void RoadOrder_RejectsWhenTimberIsShort()
    {
        var sim = TestData.MakeSimulation(GrassRow(6));
        Assert.True(sim.TrySpendTimberForTest(195)); // 5 timber left

        Assert.False(sim.TryBuildRoad(
            Faction.Player, new[] { H(0, 0), H(1, 0), H(2, 0) }, out RoadProject? project,
            out RoadRejection rejection));
        Assert.Equal(RoadRejection.NotEnoughTimber, rejection);
        Assert.Null(project);
        Assert.Equal(5, sim.GetEconomy(Faction.Player).Timber);
        Assert.Empty(sim.Roads.Segments);
    }

    [Fact]
    public void Sabotage_DestroysRoadAfterFiveSecondsAndBridgeAfterTenWithProgressAndAlert()
    {
        var sim = TestData.MakeSimulation(
            new[] { "GG~GGG" },
            enemySquads: new[] { ("Raider", 1, 0) }); // stands on (1,0)

        // (0,0)-(1,0) road (5 timber, 20 ticks), then (1,0)-(2,0) bridge (30 timber, 20 ticks).
        Assert.True(sim.TryBuildRoad(
            Faction.Player, new[] { H(0, 0), H(1, 0), H(2, 0) }, out _, out _));
        Assert.Equal(165, sim.GetEconomy(Faction.Player).Timber);

        RoadSegment road = sim.Roads.SegmentAt(new HexEdge(H(0, 0), H(1, 0)))!;
        RoadSegment bridge = sim.Roads.SegmentAt(new HexEdge(H(1, 0), H(2, 0)))!;
        Assert.Equal(RoadKind.Road, road.Kind);
        Assert.Equal(RoadKind.Bridge, bridge.Kind);
        Assert.Equal(50, road.SabotageTicks);
        Assert.Equal(100, bridge.SabotageTicks);

        for (int i = 0; i < 19; i++) sim.Step();
        Assert.Equal(RoadSegmentState.UnderConstruction, road.State);
        Assert.Equal(0, road.SabotageProgress); // construction cannot be sabotaged

        sim.Step(); // tick 20: road becomes active and sabotage starts
        Assert.Equal(RoadSegmentState.Active, road.State);
        Assert.Equal(1, road.SabotageProgress);
        Assert.Equal(RoadSegmentState.UnderConstruction, bridge.State);

        for (int i = 0; i < 19; i++) sim.Step(); // tick 39
        Assert.Equal(20, road.SabotageProgress);
        Assert.Equal(RoadSegmentState.UnderConstruction, bridge.State);

        sim.Step(); // tick 40: bridge becomes active and starts accumulating too
        Assert.Equal(RoadSegmentState.Active, bridge.State);
        Assert.Equal(21, road.SabotageProgress);
        Assert.Equal(1, bridge.SabotageProgress);
        Assert.Equal(50, road.SabotageTicks);

        StepUntil(sim, () => road.State == RoadSegmentState.Destroyed, 100);
        Assert.Equal(69, sim.TickCount); // 50 ticks of sabotage starting at tick 20
        Assert.Equal(30, bridge.SabotageProgress);
        Assert.Equal(RoadSegmentState.Active, bridge.State);
        Assert.Contains(sim.Alerts, a => a.Kind == AlertKind.RoadDestroyed && a.Position == H(0, 0));
        Assert.Contains(sim.Events, e => e.Kind == SimEventKind.RoadDestroyed && e.Faction == Faction.Player);

        // A bridge needs 10 s (100 ticks) of sabotage.
        StepUntil(sim, () => bridge.State == RoadSegmentState.Destroyed, 200);
        Assert.Equal(139, sim.TickCount); // 100 ticks starting at tick 40
        Assert.Equal(2, sim.Alerts.Count(a => a.Kind == AlertKind.RoadDestroyed));
    }

    [Fact]
    public void Repair_CostsFortyPercentTakesThreeSecondsPerSegmentAndPausesNearEnemies()
    {
        var sim = TestData.MakeSimulation(
            GrassMap(6, 2), // town at (5,1)
            enemySquads: new[] { ("Raider", 1, 0) });

        Assert.True(sim.TryBuildRoad(
            Faction.Player, new[] { H(0, 0), H(1, 0), H(2, 0) }, out _, out _));
        RoadSegment first = sim.Roads.SegmentAt(new HexEdge(H(0, 0), H(1, 0)))!;
        RoadSegment second = sim.Roads.SegmentAt(new HexEdge(H(1, 0), H(2, 0)))!;

        // Both segments are finished and then destroyed by the raider at (1,0).
        StepUntil(sim, () =>
            first.State == RoadSegmentState.Destroyed && second.State == RoadSegmentState.Destroyed, 300);
        Assert.Equal(190, sim.GetEconomy(Faction.Player).Timber); // 200 - 2 segments * 5

        sim.Step(); // let the second destruction's alert settle

        // Repair preview: 40% of the 5-timber price (floor) per destroyed segment, 3 s each.
        RoadPreview preview = sim.PreviewRoad(Faction.Player, new[] { H(0, 0), H(1, 0), H(2, 0) });
        Assert.True(preview.Legal);
        Assert.Equal(2, preview.RepairSegments);
        Assert.Equal(2, preview.WorkSegments);
        Assert.Equal(4, preview.TotalCost); // 2 + 2
        Assert.Equal(60, preview.TotalTicks); // 30 + 30
        Assert.All(preview.Steps, s => Assert.Equal(RoadWorkKind.Repair, s.Kind));

        Assert.True(sim.TryBuildRoad(
            Faction.Player, new[] { H(0, 0), H(1, 0), H(2, 0) }, out RoadProject? project, out _));
        Assert.Equal(186, sim.GetEconomy(Faction.Player).Timber); // 190 - 4 repair timber
        Assert.True(first.IsRepair);
        Assert.Equal(RoadSegmentState.UnderConstruction, first.State);
        Assert.Equal(30, first.BuildTicksRemaining);

        // The raider still stands next to the segment: repair is paused.
        for (int i = 0; i < 20; i++) sim.Step();
        Assert.Equal(30, first.BuildTicksRemaining);
        Assert.Equal(RoadSegmentState.UnderConstruction, first.State);

        // Pull the raider far away (it walks off along the row).
        Squad raider = sim.Squads.Single(s => s.Owner == Faction.Enemy);
        Assert.True(sim.IssueGroupMove(new[] { raider.Id }, H(4, 1), Faction.Enemy));
        StepUntil(sim, () => raider.Position == H(4, 1), 100);

        // Now the repair runs: 30 ticks for the first segment, then 30 for the second.
        StepUntil(sim, () => first.State == RoadSegmentState.Active, 60);
        Assert.Equal(RoadSegmentState.UnderConstruction, second.State);
        Assert.True(second.IsCurrentWork);

        StepUntil(sim, () => second.State == RoadSegmentState.Active, 60);
        Assert.True(project!.IsComplete);
        Assert.False(first.IsRepair);
        Assert.Equal(Faction.Player, first.Owner);
        Assert.Equal(5, first.BuildCost); // repair keeps the original build price for next time
        Assert.True(sim.Roads.HasActiveRoad(H(0, 0), H(1, 0)));
    }

    [Fact]
    public void GuardOrder_PatrolsTheStretchBetweenEndpoints()
    {
        var sim = TestData.MakeSimulation(
            GrassMap(8, 2),
            squads: new[] { ("Guard", 0, 0) });
        Squad guard = sim.Squads.Single(s => s.Owner == Faction.Player);

        Assert.True(sim.IssueGuardOrder(
            new[] { guard.Id }, new HexEdge(H(0, 0), H(1, 0)), Faction.Player));
        Assert.True(guard.IsGuarding);
        Assert.Equal(new[] { H(0, 0), H(1, 0) }, guard.GuardTargets.ToArray());

        var visited = new HashSet<Hex>();
        for (int i = 0; i < 60; i++)
        {
            sim.Step();
            visited.Add(guard.Position);
        }
        Assert.Contains(H(0, 0), visited);
        Assert.Contains(H(1, 0), visited);
    }

    [Fact]
    public void GuardOrder_StopsPatrollingToFightAndStillBlocksSabotage()
    {
        var sim = TestData.MakeSimulation(
            GrassMap(8, 2), // town at (7,1)
            squads: new[] { ("Guard", 0, 0) },
            enemySquads: new[] { ("Raider", 1, 0) });
        Squad guard = sim.Squads.Single(s => s.Owner == Faction.Player);
        Squad raider = sim.Squads.Single(s => s.Owner == Faction.Enemy);

        Assert.True(sim.TryBuildRoad(
            Faction.Player, new[] { H(0, 0), H(1, 0), H(2, 0) }, out _, out _));
        RoadSegment first = sim.Roads.SegmentAt(new HexEdge(H(0, 0), H(1, 0)))!;
        RoadSegment second = sim.Roads.SegmentAt(new HexEdge(H(1, 0), H(2, 0)))!;

        Assert.True(sim.IssueGuardOrder(
            new[] { guard.Id }, new HexEdge(H(0, 0), H(1, 0)), Faction.Player));
        Assert.True(guard.IsGuarding);
        Assert.True(sim.IsEdgeGuarded(new HexEdge(H(0, 0), H(1, 0))));

        // The raider is adjacent: the guard holds its ground and fights
        // instead of walking its patrol route through the enemy.
        for (int i = 0; i < 60; i++) sim.Step();
        Assert.Equal(H(0, 0), guard.Position);
        Assert.True(raider.HealthPermille < 1000);

        // 120 ticks after completion: the raider would have destroyed both segments
        // without the guard, but both are still active and un-progressed.
        for (int i = 0; i < 60; i++) sim.Step();
        Assert.Equal(RoadSegmentState.Active, first.State);
        Assert.Equal(RoadSegmentState.Active, second.State);
        Assert.Equal(0, first.SabotageProgress);
        Assert.Equal(0, second.SabotageProgress);

        // A normal move order ends the guard duty, and sabotage resumes.
        Assert.True(sim.IssueMoveOrder(guard.Id, H(7, 1)));
        Assert.False(guard.IsGuarding);
        StepUntil(sim, () => first.State == RoadSegmentState.Destroyed && second.State == RoadSegmentState.Destroyed, 400);
    }

    [Fact]
    public void GuardOrder_NeedsAPassableEndpoint()
    {
        // A bridge between two water hexes has no passable endpoint to patrol.
        var sim = TestData.MakeSimulation(
            new[] { "G~~G" },
            squads: new[] { ("Guard", 0, 0) });
        Squad guard = sim.Squads.Single();
        Assert.False(sim.IssueGuardOrder(
            new[] { guard.Id }, new HexEdge(H(1, 0), H(2, 0)), Faction.Player));
        Assert.False(guard.IsGuarding);
    }

    [Fact]
    public void Roads_ExtendSupplyFieldsAtSixtyPercentSupplyCost()
    {
        var sim = TestData.MakeSimulation(GrassMap(30, 20));
        sim.GetEconomy(Faction.Player).AddTimber(100); // 300 timber

        Assert.True(sim.TryPlaceBuilding("warehouse", H(0, 10), Faction.Player, out Building? warehouse, out _));
        Assert.True(sim.TryBuildRoad(Faction.Player, RowPath(0, 14, 10), out _, out _));

        // 14 road segments (14 s) and a 60 s warehouse.
        for (int i = 0; i < 600; i++) sim.Step();
        Assert.True(warehouse!.IsComplete);
        warehouse.AddFood(500);
        sim.Step();
        // The tick above may not have recomputed (stock changed outside the sim loop);
        // force a recompute by spending food through a recalc.
        sim.Supply.Recompute(sim.Buildings);

        // Reach is scaled to 40%: warehouse reach 16 -> 6.4, so a full warehouse has budget 6400:
        // 10 road steps (6000) fit, 11 road steps (6600) do not.
        Assert.Contains(H(10, 10), warehouse.FieldHexes);
        Assert.DoesNotContain(H(11, 10), warehouse.FieldHexes);
    }

    // ============================================================ wagons and paths

    [Fact]
    public void WagonPathfinding_PrefersRoadsAndCrossesWaterOnlyOnBridges()
    {
        var sim = TestData.MakeSimulation(new[] { "GGG~GGG" }, squads: new[] { ("S", 0, 0) });
        var pathfinder = new HexPathfinder(sim.Map, Balance, sim.Roads);

        // No bridge over (3,0) water: the only land route goes around if possible; a 1-row map has no way around.
        Assert.Null(pathfinder.FindWagonPath(H(0, 0), H(6, 0)));

        // Add bridges (2,0)-(3,0) and (3,0)-(4,0): now wagons can cross.
        Assert.True(sim.TryBuildRoad(Faction.Player, new[] { H(2, 0), H(3, 0), H(4, 0) }, out _, out _));
        for (int i = 0; i < 60; i++) sim.Step();
        PathResult? path = pathfinder.FindWagonPath(H(0, 0), H(6, 0));
        Assert.NotNull(path);
        Assert.Contains(H(3, 0), path!.Path);
        // 4 grass steps (1000 each) + 2 bridge road steps (400 each) = 4800.
        Assert.Equal(4800, path.Cost);
    }

    [Fact]
    public void Wagon_MovesTwoHexesPerSecondOnRoadsAndLoadsInThreeSeconds()
    {
        var sim = TestData.MakeSimulation(
            GrassRow(6),
            sites: new[] { Farm(0, 0) }); // town at (5,0)
        Building town = sim.Buildings.Single(b => b.Def.Key == "town");
        Extractor farm = sim.Extractors.Single();

        Assert.True(sim.TryBuildRoad(Faction.Player, RowPath(0, 5, 0), out _, out _));
        for (int i = 0; i < 100; i++) sim.Step(); // 5 segments * 20 ticks
        Assert.True(sim.Roads.HasActiveRoad(H(0, 0), H(1, 0)));
        Assert.True(sim.Roads.HasActiveRoad(H(4, 0), H(5, 0)));

        Assert.True(sim.TryCreateShipment(
            Faction.Player, RouteEndpoint.FromExtractor(farm.Id), town.Id, 1,
            ShipmentPriority.Normal, CutPolicy.Detour, Array.Empty<Hex>(), out Shipment? shipment, out _));
        ShipmentWagon wagon = shipment!.Wagons.Single();

        sim.Step(); // loading starts
        Assert.Equal(ShipmentWagonState.Loading, wagon.State);
        for (int i = 0; i < 29; i++) sim.Step();
        Assert.Equal(ShipmentWagonState.Loading, wagon.State);
        sim.Step();
        Assert.Equal(ShipmentWagonState.Outbound, wagon.State);
        Assert.Equal(H(0, 0), wagon.Position);

        // 2.0 hexes/s on a road = one hex every 5 ticks.
        for (int i = 0; i < 4; i++) sim.Step();
        Assert.Equal(H(0, 0), wagon.Position);
        sim.Step();
        Assert.Equal(H(1, 0), wagon.Position);

        for (int i = 0; i < 5; i++) sim.Step();
        Assert.Equal(H(2, 0), wagon.Position);
    }

    [Fact]
    public void Wagon_OffroadSpeedDependsOnTerrainMoveCost()
    {
        // Grass 1.0 -> 0.8 hex/s (12.5 ticks); forest 1.7 -> 0.8/1.7 hex/s.
        var grassSim = TestData.MakeSimulation(GrassRow(6), sites: new[] { Farm(0, 0) });
        Building grassTown = grassSim.Buildings.Single(b => b.Def.Key == "town");
        Assert.True(grassSim.TryCreateShipment(
            Faction.Player, RouteEndpoint.FromExtractor(grassSim.Extractors.Single().Id), grassTown.Id,
            1, ShipmentPriority.Normal, CutPolicy.Detour, Array.Empty<Hex>(), out Shipment? grassShip, out _));
        StepUntil(grassSim, () => grassShip!.Wagons.Single().State == ShipmentWagonState.Outbound, 60);
        ShipmentWagon grassWagon = grassShip!.Wagons.Single();
        for (int i = 0; i < 12; i++) grassSim.Step();
        Assert.Equal(H(0, 0), grassWagon.Position);
        grassSim.Step(); // 13th tick: 1040 progress >= 1000
        Assert.Equal(H(1, 0), grassWagon.Position);

        var forestSim = TestData.MakeSimulation(
            new[] { "GF" + new string('G', 6) },
            sites: new[] { Farm(0, 0) });
        Building forestTown = forestSim.Buildings.Single(b => b.Def.Key == "town");
        Assert.True(forestSim.TryCreateShipment(
            Faction.Player, RouteEndpoint.FromExtractor(forestSim.Extractors.Single().Id), forestTown.Id,
            1, ShipmentPriority.Normal, CutPolicy.Detour, Array.Empty<Hex>(), out Shipment? forestShip, out _));
        StepUntil(forestSim, () => forestShip!.Wagons.Single().State == ShipmentWagonState.Outbound, 60);
        ShipmentWagon forestWagon = forestShip!.Wagons.Single();
        for (int i = 0; i < 21; i++) forestSim.Step();
        Assert.Equal(H(0, 0), forestWagon.Position);
        forestSim.Step(); // 22nd tick: 1760 progress >= 1700
        Assert.Equal(H(1, 0), forestWagon.Position);
    }

    // ============================================================ shipments

    [Fact]
    public void ShipmentCreation_ValidatesEndpointsWagonsWaypointsAndPool()
    {
        var sim = TestData.MakeSimulation(
            GrassRow(12),
            sites: new[] { Farm(0, 0) });
        Building town = sim.Buildings.Single(b => b.Def.Key == "town"); // (11,0)
        Extractor farm = sim.Extractors.Single();

        // farm -> depot is not allowed; town -> town is the same endpoint.
        Assert.True(sim.TryPlaceBuilding("depot", H(5, 0), Faction.Player, out Building? depot, out _));
        Assert.Equal(ShipmentRejection.DestinationNotUsable,
            Create(sim, RouteEndpoint.FromExtractor(farm.Id), depot!.Id)); // extractor -> depot is not allowed
        Assert.Equal(ShipmentRejection.SameEndpoint,
            Create(sim, RouteEndpoint.FromBuilding(town.Id), town.Id));
        // A route may be queued before a depot finishes construction; its wagon
        // waits at the source until the destination becomes operational.
        Assert.Equal(ShipmentRejection.None,
            Create(sim, RouteEndpoint.FromBuilding(town.Id), depot.Id)); // under construction allowed

        // farm -> town is fine, but not with 0 or 4 wagons.
        Assert.Equal(ShipmentRejection.InvalidWagons,
            Create(sim, RouteEndpoint.FromExtractor(farm.Id), town.Id, wagons: 0));
        Assert.Equal(ShipmentRejection.InvalidWagons,
            Create(sim, RouteEndpoint.FromExtractor(farm.Id), town.Id, wagons: 4));

        // Waypoints must be on the map.
        Assert.Equal(ShipmentRejection.InvalidWaypoint,
            Create(sim, RouteEndpoint.FromExtractor(farm.Id), town.Id, waypoints: new[] { new Hex(99, 0) }));

        // A source owned by the other faction is rejected.
        Assert.False(sim.TryCreateShipment(Faction.Enemy, RouteEndpoint.FromBuilding(town.Id), town.Id, 1,
            ShipmentPriority.Normal, CutPolicy.Detour, Array.Empty<Hex>(), out _,
            out ShipmentRejection wrongOwner));
        Assert.Equal(ShipmentRejection.WrongOwner, wrongOwner);

        // Pool limit: the under-construction depot route already uses one wagon;
        // the next routes use 3 + 2, exhausting the six-wagon pool.
        Assert.Equal(ShipmentRejection.None,
            Create(sim, RouteEndpoint.FromExtractor(farm.Id), town.Id, wagons: 3));
        Assert.Equal(ShipmentRejection.None,
            Create(sim, RouteEndpoint.FromExtractor(farm.Id), town.Id, wagons: 2));
        Assert.Equal(6, sim.WagonsInUse(Faction.Player));
        Assert.Equal(ShipmentRejection.NotEnoughWagons,
            Create(sim, RouteEndpoint.FromExtractor(farm.Id), town.Id, wagons: 3));
        Assert.Equal(3, sim.Shipments.Count);
    }

    private static ShipmentRejection Create(
        Simulation sim,
        RouteEndpoint source,
        int destinationId,
        int wagons = 1,
        IReadOnlyList<Hex>? waypoints = null)
    {
        sim.TryCreateShipment(
            Faction.Player, source, destinationId, wagons, ShipmentPriority.Normal, CutPolicy.Detour,
            waypoints ?? Array.Empty<Hex>(), out _, out ShipmentRejection rejection);
        return rejection;
    }

    [Fact]
    public void Shipment_WagonPoolStartsAtSixGrowsByTwoPerWarehouseAndCanBeBought()
    {
        var sim = TestData.MakeSimulation(GrassRow(12));
        Assert.Equal(6, sim.WagonPoolCapacity(Faction.Player));
        Assert.Equal(6, sim.FreeWagons(Faction.Player));

        Assert.True(sim.TryPlaceBuilding("warehouse", H(5, 0), Faction.Player, out Building? warehouse, out _));
        Assert.Equal(6, sim.WagonPoolCapacity(Faction.Player)); // only counts once complete
        Assert.Equal(50, sim.GetEconomy(Faction.Player).Timber);

        for (int i = 0; i < 600; i++) sim.Step();
        Assert.True(warehouse!.IsComplete);
        Assert.Equal(8, sim.WagonPoolCapacity(Faction.Player));
        Assert.Equal(8, sim.FreeWagons(Faction.Player));

        Assert.True(sim.CanBuyExtraWagon(Faction.Player));
        Assert.True(sim.TryBuyExtraWagon(Faction.Player));
        Assert.Equal(9, sim.WagonPoolCapacity(Faction.Player));
        Assert.Equal(10, sim.GetEconomy(Faction.Player).Timber);
        Assert.False(sim.CanBuyExtraWagon(Faction.Player));
        Assert.False(sim.TryBuyExtraWagon(Faction.Player));
        Assert.Equal(9, sim.WagonPoolCapacity(Faction.Player));
    }

    [Fact]
    public void Shipment_PriorityDecidesWhoLoadsFirstAtASharedSource()
    {
        var sim = TestData.MakeSimulation(
            GrassRow(20),
            sites: new[] { Farm(0, 0) });
        Building town = sim.Buildings.Single(b => b.Def.Key == "town");
        Extractor farm = sim.Extractors.Single(); // starts with 60 in the buffer

        Assert.True(sim.TryCreateShipment(Faction.Player, RouteEndpoint.FromExtractor(farm.Id), town.Id,
            1, ShipmentPriority.Low, CutPolicy.Detour, Array.Empty<Hex>(), out Shipment? low, out _));
        Assert.True(sim.TryCreateShipment(Faction.Player, RouteEndpoint.FromExtractor(farm.Id), town.Id,
            1, ShipmentPriority.Normal, CutPolicy.Detour, Array.Empty<Hex>(), out Shipment? normal, out _));
        Assert.True(sim.TryCreateShipment(Faction.Player, RouteEndpoint.FromExtractor(farm.Id), town.Id,
            1, ShipmentPriority.High, CutPolicy.Detour, Array.Empty<Hex>(), out Shipment? high, out _));

        sim.Step();

        // Only 60 food existed: the high priority wagon took it all.
        Assert.Equal(60, high!.Wagons.Single().Cargo);
        Assert.Equal(ShipmentWagonState.Loading, high.Wagons.Single().State);
        Assert.Equal(0, normal!.Wagons.Single().Cargo);
        Assert.Equal(ShipmentWagonState.AtSource, normal.Wagons.Single().State);
        Assert.Equal(0, low!.Wagons.Single().Cargo);
        Assert.Equal(ShipmentWagonState.AtSource, low.Wagons.Single().State);
        Assert.Equal(ShipmentWarning.None, high.Warning);
        Assert.Equal(ShipmentWarning.SourceEmpty, normal.Warning);
        Assert.Equal(ShipmentWarning.SourceEmpty, low.Warning);
        Assert.Equal(0, farm.Buffer);
    }

    [Fact]
    public void Shipment_WarnWhenSourceIsEmptyOrDestinationIsFull()
    {
        var sim = TestData.MakeSimulation(
            GrassRow(10),
            sites: new[] { Farm(0, 0) });
        Building town = sim.Buildings.Single();
        Extractor farm = sim.Extractors.Single(); // 60 in buffer

        Assert.True(sim.TryCreateShipment(Faction.Player, RouteEndpoint.FromExtractor(farm.Id), town.Id,
            2, ShipmentPriority.Normal, CutPolicy.Detour, Array.Empty<Hex>(), out Shipment? shipment, out _));
        StepUntil(sim, () => shipment!.Warning == ShipmentWarning.SourceEmpty, 10);
        // Wagon 1 loaded all 60; wagon 2 waits because the farm buffer is empty.
        Assert.Equal(60, shipment!.Wagons[0].Cargo);
        Assert.Equal(0, shipment.Wagons[1].Cargo);
        Assert.Equal(ShipmentWagonState.AtSource, shipment.Wagons[1].State);

        // Destination full: top the town up so another full wagon cannot fit.
        var fullSim = TestData.MakeSimulation(
            GrassRow(10),
            sites: new[] { Farm(0, 0) });
        Building fullTown = fullSim.Buildings.Single();
        Extractor fullFarm = fullSim.Extractors.Single();
        for (int i = 0; i < 2000; i++) fullSim.Step(); // fill the farm buffer to 120
        Assert.Equal(120, fullFarm.Buffer);
        for (int i = 0; i < 2000; i++) fullSim.Step();
        fullTown.AddFood(500); // 300 + 500 = 800 / 800, no free space
        Assert.True(fullSim.TryCreateShipment(Faction.Player, RouteEndpoint.FromExtractor(fullFarm.Id), fullTown.Id,
            1, ShipmentPriority.Normal, CutPolicy.Detour, Array.Empty<Hex>(), out Shipment? fullShipment, out _));

        fullSim.Step();
        Assert.Equal(ShipmentWagonState.AtSource, fullShipment!.Wagons.Single().State);
        Assert.Equal(0, fullShipment.Wagons.Single().Cargo);
        Assert.Equal(ShipmentWarning.DestinationFull, fullShipment.Warning);
    }

    [Fact]
    public void Shipment_CanBeEditedPausedAndDeletedWithPoolAccounting()
    {
        var sim = TestData.MakeSimulation(
            GrassMap(12, 2), // town at (11,1)
            sites: new[] { Farm(0, 0) });
        Building town = sim.Buildings.Single();
        Extractor farm = sim.Extractors.Single();

        Assert.True(sim.TryCreateShipment(Faction.Player, RouteEndpoint.FromExtractor(farm.Id), town.Id,
            1, ShipmentPriority.Normal, CutPolicy.Detour, Array.Empty<Hex>(), out Shipment? shipment, out _));
        int id = shipment!.Id;
        Assert.Equal(1, shipment.WagonCount);
        Assert.Equal(1, sim.WagonsInUse(Faction.Player));

        // Edit: 1 -> 3 wagons, priority High, cut policy Wait, with a detour waypoint.
        Hex waypoint = H(6, 1);
        Assert.True(sim.TryUpdateShipment(Faction.Player, id, 3, ShipmentPriority.High, CutPolicy.Wait,
            new[] { waypoint }, out ShipmentRejection rejection), rejection.ToString());
        Assert.Equal(3, shipment.WagonCount);
        Assert.Equal(3, shipment.WagonsAlive);
        Assert.Equal(ShipmentPriority.High, shipment.Priority);
        Assert.Equal(CutPolicy.Wait, shipment.CutPolicy);
        Assert.Equal(new[] { waypoint }, shipment.Waypoints.ToArray());
        Assert.Contains(H(6, 1), shipment.Path);
        Assert.Equal(3, sim.WagonsInUse(Faction.Player));

        // 4 wagons is outside the 1-3 range and 0 is too: nothing changes.
        Assert.False(sim.TryUpdateShipment(Faction.Player, id, 4, ShipmentPriority.High, CutPolicy.Wait,
            new[] { waypoint }, out ShipmentRejection tooMany));
        Assert.Equal(ShipmentRejection.InvalidWagons, tooMany);
        Assert.False(sim.TryUpdateShipment(Faction.Player, id, 0, ShipmentPriority.High, CutPolicy.Wait,
            new[] { waypoint }, out ShipmentRejection tooFew));
        Assert.Equal(ShipmentRejection.InvalidWagons, tooFew);
        Assert.Equal(3, shipment.WagonCount);

        // Fill the rest of the pool: 3 + 2 + 1 = 6 used, 0 free.
        Assert.True(sim.TryCreateShipment(Faction.Player, RouteEndpoint.FromExtractor(farm.Id), town.Id,
            2, ShipmentPriority.Normal, CutPolicy.Detour, Array.Empty<Hex>(), out Shipment? second, out _));
        Assert.True(sim.TryCreateShipment(Faction.Player, RouteEndpoint.FromExtractor(farm.Id), town.Id,
            1, ShipmentPriority.Normal, CutPolicy.Detour, Array.Empty<Hex>(), out Shipment? third, out _));
        Assert.Equal(6, sim.WagonsInUse(Faction.Player));
        Assert.Equal(0, sim.FreeWagons(Faction.Player));

        // Re-applying the same wagon count is fine, but growing any route or adding one is not.
        Assert.True(sim.TryUpdateShipment(Faction.Player, id, 3, ShipmentPriority.High, CutPolicy.Wait,
            new[] { waypoint }, out _));
        Assert.False(sim.TryUpdateShipment(Faction.Player, second!.Id, 3, ShipmentPriority.Normal, CutPolicy.Detour,
            Array.Empty<Hex>(), out ShipmentRejection noWagons));
        Assert.Equal(ShipmentRejection.NotEnoughWagons, noWagons);
        Assert.Equal(ShipmentRejection.NotEnoughWagons,
            Create(sim, RouteEndpoint.FromExtractor(farm.Id), town.Id, wagons: 1));

        // Pause / resume.
        Assert.True(sim.SetShipmentPaused(Faction.Player, id, true, out _));
        Assert.True(shipment.IsPaused);
        Assert.Equal(ShipmentWarning.Paused, shipment.Warning);
        Assert.True(sim.SetShipmentPaused(Faction.Player, id, false, out _));
        Assert.False(shipment.IsPaused);

        // Wrong owner / missing shipment.
        Assert.False(sim.SetShipmentPaused(Faction.Enemy, id, true, out ShipmentRejection wrongOwner));
        Assert.Equal(ShipmentRejection.WrongOwner, wrongOwner);
        Assert.False(sim.TryDeleteShipment(Faction.Player, 999, out ShipmentRejection notFound));
        Assert.Equal(ShipmentRejection.NotFound, notFound);

        // Delete returns the wagons to the pool.
        Assert.True(sim.TryDeleteShipment(Faction.Player, id, out _));
        Assert.Null(sim.GetShipment(id));
        Assert.Equal(3, sim.WagonsInUse(Faction.Player)); // second (2) + third (1)
        Assert.Equal(3, sim.FreeWagons(Faction.Player));
        Assert.NotNull(third);
    }

    [Fact]
    public void Shipment_WaitPolicyBlocksOnACutRoadUnlinksTheDepotAndRepairRestoresIt()
    {
        var sim = TestData.MakeSimulation(
            GrassMap(24, 4), // town at (23,3)
            enemySquads: new[] { ("Saboteur", 10, 1) });
        sim.GetEconomy(Faction.Player).AddTimber(100); // 300 timber

        Assert.True(sim.TryPlaceBuilding("depot", H(0, 3), Faction.Player, out Building? depot, out _));
        Assert.True(sim.TryBuildRoad(Faction.Player, RowPath(23, 0, 3), out _, out _));
        for (int i = 0; i < 460; i++) sim.Step(); // 23 segments * 20 ticks
        Assert.True(depot!.IsComplete);
        Assert.Equal(23, sim.Roads.Segments.Count(s => s.Value.State == RoadSegmentState.Active));
        Assert.Equal(125, sim.GetEconomy(Faction.Player).Timber);

        Assert.True(sim.TryCreateShipment(Faction.Player, RouteEndpoint.FromBuilding(TownId(sim)), depot.Id,
            1, ShipmentPriority.Normal, CutPolicy.Wait, Array.Empty<Hex>(), out Shipment? shipment, out _));
        Assert.Equal(23, shipment!.CommittedRoadEdges.Count);
        Assert.Equal(23 * 400, shipment.PathCost);
        Assert.True(depot.IsLinked);
        Assert.True(shipment.IsOperational);

        sim.Step(); // loading starts: the wagon takes 60 food from the town
        ShipmentWagon wagon = shipment.Wagons.Single();
        Assert.Equal(ShipmentWagonState.Loading, wagon.State);
        Assert.Equal(60, wagon.Cargo);

        // Send the saboteur onto the road at (10,3). It walks the grass to the south,
        // then spends 5 s on the segment before it collapses.
        Squad saboteur = sim.Squads.Single(s => s.Owner == Faction.Enemy);
        Assert.True(sim.IssueGroupMove(new[] { saboteur.Id }, H(10, 3), Faction.Enemy));
        StepUntil(sim, () =>
            sim.Roads.SegmentAt(new HexEdge(H(9, 3), H(10, 3)))!.State == RoadSegmentState.Destroyed &&
            sim.Roads.SegmentAt(new HexEdge(H(10, 3), H(11, 3)))!.State == RoadSegmentState.Destroyed, 300);

        // The "wait" shipment froze mid-route, the depot lost its link, and an alert fired.
        Assert.True(shipment.RouteBlockedCut);
        Assert.Equal(ShipmentWarning.BlockedCut, shipment.Warning);
        Assert.False(shipment.RouteBlockedNoPath);
        Assert.False(depot.IsLinked);
        Assert.True(depot.HasIncomingRoute);
        Alert blockedAlert = sim.Alerts.Last(a => a.Kind == AlertKind.ShipmentBlocked);
        Assert.Contains(shipment.Name, blockedAlert.Text);
        Assert.Contains(blockedAlert.Position, new[] { H(9, 3), H(10, 3), H(11, 3) });

        Hex frozenAt = wagon.Position;
        int frozenSteps = 0;
        for (int i = 0; i < 20; i++)
        {
            sim.Step();
            if (wagon.Position == frozenAt) frozenSteps++;
        }
        Assert.Equal(20, frozenSteps);

        // The saboteur leaves the road and walks north off it.
        Assert.True(sim.IssueGroupMove(new[] { saboteur.Id }, H(10, 0), Faction.Enemy));
        StepUntil(sim, () => saboteur.Position == H(10, 0), 100);

        // Repair the two destroyed segments by dragging the road tool over them.
        RoadPreview repairPreview = sim.PreviewRoad(Faction.Player, RowPath(23, 0, 3));
        Assert.Equal(2, repairPreview.RepairSegments);
        Assert.Equal(4, repairPreview.TotalCost); // 40% of 5 each, rounded down
        Assert.Equal(60, repairPreview.TotalTicks);
        Assert.True(sim.TryBuildRoad(Faction.Player, RowPath(23, 0, 3), out RoadProject? repair, out _));
        Assert.Equal(121, sim.GetEconomy(Faction.Player).Timber);

        for (int i = 0; i < 30; i++) sim.Step();
        // One repaired segment is active, the other is still being repaired: still cut.
        Assert.True(shipment.RouteBlockedCut);
        Assert.False(depot.IsLinked);

        for (int i = 0; i < 29; i++) sim.Step();
        Assert.True(shipment.RouteBlockedCut); // 59 ticks total, one tick short
        sim.Step();
        Assert.True(repair!.IsComplete);
        Assert.False(shipment.RouteBlockedCut);
        Assert.Equal(ShipmentWarning.None, shipment.Warning);
        Assert.True(depot.IsLinked);

        // The wagon resumes and finishes the delivery: 60 food minus 10% depot waste.
        StepUntil(sim, () => depot.FoodStock > 0, 400);
        Assert.Equal(54, depot.FoodStock);
    }

    private static int TownId(Simulation sim) =>
        sim.Buildings.Single(b => b.Owner == Faction.Player && b.Def.Key == "town").Id;

    [Fact]
    public void Shipment_KeepsRunningWhenANewRoadCompletesAwayFromItsRoute()
    {
        var sim = TestData.MakeSimulation(GrassMap(14, 3)); // town at (13,2)
        sim.GetEconomy(Faction.Player).AddTimber(100);
        Assert.True(sim.TryPlaceBuilding("warehouse", H(0, 2), Faction.Player, out Building? warehouse, out _));
        for (int i = 0; i < 600; i++) sim.Step();
        Assert.True(warehouse!.IsComplete);

        int townId = TownId(sim);
        Assert.True(sim.TryCreateShipment(Faction.Player, RouteEndpoint.FromBuilding(townId), warehouse.Id,
            1, ShipmentPriority.Normal, CutPolicy.Detour, Array.Empty<Hex>(), out Shipment? shipment, out _));
        StepUntil(sim, () => shipment!.Wagons.Single().State == ShipmentWagonState.Outbound &&
                             shipment.Wagons.Single().Position != H(13, 2), 120);
        ShipmentWagon wagon = shipment!.Wagons.Single();

        // Build a road on row 0, far from the route. Every completed segment is a network change.
        Assert.True(sim.TryBuildRoad(Faction.Player, RowPath(0, 3, 0), out _, out _));
        long orderedAt = sim.TickCount;
        StepUntil(sim, () => sim.Roads.HasActiveRoad(H(2, 0), H(3, 0)), 120);
        Assert.True(sim.TickCount >= orderedAt + 60);

        // None of those completions may block a running shipment.
        Assert.False(shipment.RouteBlockedNoPath);
        Assert.False(shipment.RouteBlockedCut);
        Assert.NotEqual(ShipmentWarning.BlockedNoPath, shipment.Warning);
        Assert.DoesNotContain(sim.Alerts, a => a.Kind == AlertKind.ShipmentBlocked);

        // The wagon keeps moving and delivers.
        Hex position = wagon.Position;
        int guard = 0;
        while (wagon.Position == position && guard++ < 100) sim.Step();
        Assert.NotEqual(position, wagon.Position);
        StepUntil(sim, () => warehouse.FoodStock > 0, 500);
        Assert.Equal(60, warehouse.FoodStock);
    }

    [Fact]
    public void Shipment_ReRoutesOntoANewRoadBuiltOnItsRouteWithoutBlocking()
    {
        var sim = TestData.MakeSimulation(GrassMap(14, 3)); // town at (13,2)
        sim.GetEconomy(Faction.Player).AddTimber(100);
        Assert.True(sim.TryPlaceBuilding("warehouse", H(0, 2), Faction.Player, out Building? warehouse, out _));
        for (int i = 0; i < 600; i++) sim.Step();
        Assert.True(warehouse!.IsComplete);

        int townId = TownId(sim);
        Assert.True(sim.TryCreateShipment(Faction.Player, RouteEndpoint.FromBuilding(townId), warehouse.Id,
            1, ShipmentPriority.Normal, CutPolicy.Detour, Array.Empty<Hex>(), out Shipment? shipment, out _));
        int offroadCost = 13 * 1000;
        Assert.Equal(offroadCost, shipment!.PathCost);

        StepUntil(sim, () => shipment.Wagons.Single().State == ShipmentWagonState.Outbound &&
                             shipment.Wagons.Single().Position != H(13, 2), 120);

        // Build a road along the western half of the route while the wagon is driving.
        Assert.True(sim.TryBuildRoad(Faction.Player, RowPath(13, 8, 2), out _, out _));
        StepUntil(sim, () => sim.Roads.HasActiveRoad(H(8, 2), H(9, 2)), 140);

        Assert.False(shipment.RouteBlockedNoPath);
        Assert.False(shipment.RouteBlockedCut);
        Assert.NotEqual(ShipmentWarning.BlockedNoPath, shipment.Warning);
        Assert.DoesNotContain(sim.Alerts, a => a.Kind == AlertKind.ShipmentBlocked);

        // 5 road hops at 400 + 8 off-road grass hops at 1000.
        Assert.Equal(5 * 400 + 8 * 1000, shipment.PathCost);
        Assert.True(shipment.PathCost < offroadCost);

        StepUntil(sim, () => warehouse.FoodStock > 0, 500);
        Assert.Equal(60, warehouse.FoodStock);
    }

    [Fact]
    public void Shipment_PauseAndResumeMidRouteDoesNotBlockTheWagon()
    {
        var sim = TestData.MakeSimulation(
            GrassRow(10),
            sites: new[] { Farm(0, 0) });
        Building town = sim.Buildings.Single();
        Extractor farm = sim.Extractors.Single();

        Assert.True(sim.TryCreateShipment(Faction.Player, RouteEndpoint.FromExtractor(farm.Id), town.Id,
            1, ShipmentPriority.Normal, CutPolicy.Detour, Array.Empty<Hex>(), out Shipment? shipment, out _));
        StepUntil(sim, () => shipment!.Wagons.Single().State == ShipmentWagonState.Outbound &&
                             shipment.Wagons.Single().Position != H(0, 0), 120);

        Assert.True(sim.SetShipmentPaused(Faction.Player, shipment!.Id, true, out _));
        for (int i = 0; i < 10; i++) sim.Step();
        Assert.Equal(ShipmentWarning.Paused, shipment.Warning);

        Assert.True(sim.SetShipmentPaused(Faction.Player, shipment.Id, false, out _));
        Assert.False(shipment.RouteBlockedNoPath);
        Assert.False(shipment.RouteBlockedCut);
        Assert.NotEqual(ShipmentWarning.BlockedNoPath, shipment.Warning);
        Assert.DoesNotContain(sim.Alerts, a => a.Kind == AlertKind.ShipmentBlocked);

        StepUntil(sim, () => town.FoodStock > 300, 500);
        Assert.Equal(360, town.FoodStock);
    }

    [Fact]
    public void Shipment_DetourBlocksWhenABridgeIsDestroyedAndRecoversWhenRepaired()
    {
        // A water column at col 4 splits west and east; the only crossing is row 0's bridges.
        var sim = TestData.MakeSimulation(
            new[] { "GGGG~GGGG", "GGGG~GGGG", "GGGG~GGGG" }, // town at (8,2)
            enemySquads: new[] { ("Saboteur", 1, 1) });
        sim.GetEconomy(Faction.Player).AddTimber(80); // 280 timber

        Assert.True(sim.TryPlaceBuilding("warehouse", H(0, 1), Faction.Player, out Building? warehouse, out _));
        Assert.True(sim.TryBuildRoad(Faction.Player, RowPath(8, 0, 0), out _, out _));
        Assert.Equal(65, sim.GetEconomy(Faction.Player).Timber); // 280 - 150 - 65 (2 bridge spans included)
        for (int i = 0; i < 600; i++) sim.Step();
        Assert.True(warehouse!.IsComplete);

        int townId = TownId(sim);
        Assert.True(sim.TryCreateShipment(Faction.Player, RouteEndpoint.FromBuilding(townId), warehouse.Id,
            1, ShipmentPriority.Normal, CutPolicy.Detour, Array.Empty<Hex>(), out Shipment? shipment, out _));
        Assert.True(shipment!.PathCost > 0);
        int costBeforeCut = shipment.PathCost;
        Assert.True(sim.SetShipmentPaused(Faction.Player, shipment.Id, true, out _));

        // The saboteur steps onto (3,0), the land end of the bridge, and cuts it and the road beside it.
        Squad saboteur = sim.Squads.Single(s => s.Owner == Faction.Enemy);
        Assert.True(sim.IssueGroupMove(new[] { saboteur.Id }, H(3, 0), Faction.Enemy));
        StepUntil(sim, () =>
            sim.Roads.SegmentAt(new HexEdge(H(3, 0), H(4, 0)))!.State == RoadSegmentState.Destroyed &&
            sim.Roads.SegmentAt(new HexEdge(H(2, 0), H(3, 0)))!.State == RoadSegmentState.Destroyed, 300);

        // It retreats to (3,2), at least 2 hexes from the repair sites and the warehouse.
        Assert.True(sim.IssueGroupMove(new[] { saboteur.Id }, H(3, 2), Faction.Enemy));
        StepUntil(sim, () => saboteur.Position == H(3, 2), 150);

        // Resuming finds no path at all: the shipment is blocked with "no route" and an alert fires.
        Assert.True(sim.SetShipmentPaused(Faction.Player, shipment.Id, false, out _));
        Assert.True(shipment.RouteBlockedNoPath);
        Assert.False(shipment.RouteBlockedCut);
        Assert.Equal(ShipmentWarning.BlockedNoPath, shipment.Warning);
        Assert.False(shipment.IsOperational);
        Assert.Contains(sim.Alerts, a => a.Kind == AlertKind.ShipmentBlocked &&
                                         a.Text.Contains("no detour available"));

        // Wagons stay at the source while blocked.
        ShipmentWagon wagon = shipment.Wagons.Single();
        Assert.Equal(ShipmentWagonState.AtSource, wagon.State);
        for (int i = 0; i < 20; i++) sim.Step();
        Assert.Equal(ShipmentWagonState.AtSource, wagon.State);
        Assert.Equal(townId, shipment.Source.BuildingId);

        // Repair the destroyed segments (40% of 5 = 2 each, built into land), 3 s each.
        RoadPreview repair = sim.PreviewRoad(Faction.Player, RowPath(8, 0, 0));
        Assert.Equal(2, repair.RepairSegments);
        Assert.Equal(4, repair.TotalCost);
        Assert.Equal(60, repair.TotalTicks);
        Assert.True(sim.TryBuildRoad(Faction.Player, RowPath(8, 0, 0), out _, out _));
        StepUntil(sim, () => sim.Roads.SegmentAt(new HexEdge(H(3, 0), H(4, 0)))!.State == RoadSegmentState.Active &&
                             sim.Roads.SegmentAt(new HexEdge(H(2, 0), H(3, 0)))!.State == RoadSegmentState.Active, 100);

        // The route is restored and the wagon finishes the delivery (warehouse waste is 0).
        Assert.False(shipment.RouteBlockedNoPath);
        Assert.False(shipment.RouteBlockedCut);
        Assert.True(shipment.IsOperational);
        Assert.True(shipment.PathCost <= costBeforeCut);
        StepUntil(sim, () => warehouse.FoodStock > 0, 600);
        Assert.Equal(60, warehouse.FoodStock);
    }

    [Fact]
    public void Shipment_DetourReroutesAroundACutRoadAndStillDelivers()
    {
        var sim = TestData.MakeSimulation(
            GrassMap(24, 4), // town at (23,3)
            enemySquads: new[] { ("Saboteur", 12, 1) });
        sim.GetEconomy(Faction.Player).AddTimber(100); // 300 timber

        Assert.True(sim.TryPlaceBuilding("warehouse", H(0, 3), Faction.Player, out Building? warehouse, out _));
        Assert.True(sim.TryBuildRoad(Faction.Player, RowPath(23, 0, 3), out _, out _));
        for (int i = 0; i < 600; i++) sim.Step(); // road 460 ticks, warehouse 600 ticks
        Assert.True(warehouse!.IsComplete);
        Assert.Equal(35, sim.GetEconomy(Faction.Player).Timber);

        int townId = TownId(sim);
        Assert.True(sim.TryCreateShipment(Faction.Player, RouteEndpoint.FromBuilding(townId), warehouse.Id,
            1, ShipmentPriority.Normal, CutPolicy.Detour, Array.Empty<Hex>(), out Shipment? shipment, out _));
        int originalCost = 23 * 400;
        Assert.Equal(originalCost, shipment!.PathCost);

        // Pause while the road is cut: the wagons stay at the town.
        Assert.True(sim.SetShipmentPaused(Faction.Player, shipment.Id, true, out _));

        Squad saboteur = sim.Squads.Single(s => s.Owner == Faction.Enemy);
        Assert.True(sim.IssueGroupMove(new[] { saboteur.Id }, H(12, 3), Faction.Enemy));
        StepUntil(sim, () => sim.Roads.SegmentAt(new HexEdge(H(11, 3), H(12, 3)))!.State == RoadSegmentState.Destroyed &&
                             sim.Roads.SegmentAt(new HexEdge(H(12, 3), H(13, 3)))!.State == RoadSegmentState.Destroyed, 300);

        // The detour shipment is not blocked: it re-routed across the two broken
        // segments as ordinary slow off-road ground (no longer committed roads).
        Assert.False(shipment.RouteBlockedCut);
        Assert.False(shipment.RouteBlockedNoPath);
        Assert.Equal(21 * 400 + 2 * 1000, shipment.PathCost); // 21 road hops + 2 off-road hops
        Assert.True(shipment.PathCost > originalCost);
        Assert.Equal(21, shipment.CommittedRoadEdges.Count);
        Assert.DoesNotContain(new HexEdge(H(11, 3), H(12, 3)), shipment.CommittedRoadEdges);
        Assert.DoesNotContain(new HexEdge(H(12, 3), H(13, 3)), shipment.CommittedRoadEdges);

        // The saboteur retreats north, away from the detour.
        Assert.True(sim.IssueGroupMove(new[] { saboteur.Id }, H(12, 0), Faction.Enemy));
        StepUntil(sim, () => saboteur.Position == H(12, 0), 100);

        Assert.True(sim.SetShipmentPaused(Faction.Player, shipment.Id, false, out _));
        Assert.True(shipment.IsOperational);
        Assert.False(shipment.RouteBlockedNoPath);

        StepUntil(sim, () => warehouse.FoodStock > 0, 600);
        Assert.Equal(60, warehouse.FoodStock);
        Assert.DoesNotContain(sim.Alerts, a => a.Kind == AlertKind.ShipmentBlocked);
    }

    // ============================================================ enemy map logistics

    [Fact]
    public void MainMap_EnemyHasTwoRoutesToTheFrontOneShortExposedAndOneLongSafe()
    {
        var sim = new Simulation(Balance, TestData.MainMap);
        Building front = sim.Buildings.Single(b => b.Owner == Faction.Enemy && b.Def.Key == "depot");

        List<Shipment> toFront = sim.Shipments
            .Where(s => s.Owner == Faction.Enemy && s.DestinationBuildingId == front.Id)
            .OrderBy(s => s.Path.Count)
            .ToList();
        Assert.Equal(2, toFront.Count);

        Shipment shortRoute = toFront[0];
        Shipment longRoute = toFront[1];
        Assert.Equal("South Road Run", shortRoute.Name);
        Assert.Equal("East Loop Run", longRoute.Name);

        // Short: straight down the enemy road, 5 hops, waiting when cut.
        Assert.Equal(5, shortRoute.Path.Count);
        Assert.Equal(CutPolicy.Wait, shortRoute.CutPolicy);
        Assert.Equal(2, shortRoute.WagonCount);
        Assert.Equal(5 * 400, shortRoute.PathCost);

        // Long: hugs the eastern map edge, 15 hops, detours when cut.
        Assert.Equal(15, longRoute.Path.Count);
        Assert.True(longRoute.Path.Count > shortRoute.Path.Count + 5);
        Assert.Equal(CutPolicy.Detour, longRoute.CutPolicy);
        Assert.Equal(1, longRoute.WagonCount);
        Assert.Equal(15 * 400, longRoute.PathCost);
        Assert.Contains(H(29, 12), longRoute.Path);
        Assert.DoesNotContain(H(29, 12), shortRoute.Path);

        // The safe route stays well clear of the player's side of the lower ford.
        Assert.All(longRoute.Path, hex => Assert.True(hex.ToOddROffset().Col >= 24));

        // Enemy logistics actually run: the front depot fills from its routes.
        // Both wagons of the short high-priority route load together and arrive
        // together: 2 * (60 - 10% depot waste) = 108.
        Assert.True(front.IsLinked);
        StepUntil(sim, () => front.FoodStock > 0, 400);
        Assert.Equal(108, front.FoodStock);
        Assert.Contains(sim.EnumerateWagons(), w => w.Owner == Faction.Enemy && w.ShipmentId == shortRoute.Id);
    }

    [Fact]
    public void MainMap_CuttingEnemyRoadBlocksTheShortRouteButNotTheLongOne()
    {
        var sim = new Simulation(Balance, TestData.MainMap);
        Building front = sim.Buildings.Single(b => b.Owner == Faction.Enemy && b.Def.Key == "depot");
        Shipment shortRoute = sim.Shipments.Single(s => s.Name == "South Road Run");
        Shipment longRoute = sim.Shipments.Single(s => s.Name == "East Loop Run");

        // Combat now pulls attacked squads into a fight, so strip the enemy
        // defenders to isolate the road-cutting and logistics behaviour.
        foreach (Squad enemy in sim.Squads.Where(s => s.Owner == Faction.Enemy))
            enemy.SetHealth(0);
        sim.Step();

        // Destroy one segment of the short enemy road with an enemy-owned squad on (25,13)? Enemy road segments are
        // enemy-owned, so only a player squad can cut them. Place the player's 1st Foot there.
        Squad first = sim.Squads.Single(s => s.Name == "1st Foot");
        Assert.True(sim.IssueGroupMove(new[] { first.Id }, H(25, 13), Faction.Player));
        StepUntil(sim, () => sim.Roads.SegmentAt(new HexEdge(H(25, 13), H(25, 14)))!.State == RoadSegmentState.Destroyed, 1500);

        Assert.True(shortRoute.RouteBlockedCut);
        Assert.Equal(ShipmentWarning.BlockedCut, shortRoute.Warning);
        Assert.False(longRoute.RouteBlockedCut);
        Assert.False(longRoute.RouteBlockedNoPath);
        // The front depot stays linked through the other route.
        Assert.True(front.IsLinked);
        // Enemy roads are repaired by their owner only; the player's alert list stays clean.
        Assert.DoesNotContain(sim.Alerts, a => a.Kind == AlertKind.ShipmentBlocked);
    }

    // ============================================================ alerts

    [Fact]
    public void Alert_StockLowFiresOnCrossingTheLowMarkAndOnlyRearmsAboveTheHighMark()
    {
        var sim = TestData.MakeSimulation(GrassRow(10));
        Building town = sim.Buildings.Single(b => b.Def.Key == "town"); // 300/800

        sim.Step();
        Assert.DoesNotContain(sim.Alerts, a => a.Kind == AlertKind.StockLow);

        town.ConsumeFood(140); // 160 / 800 = 20%
        sim.Step();
        Alert first = Assert.Single(sim.Alerts, a => a.Kind == AlertKind.StockLow);
        Assert.Contains("Town", first.Text);
        Assert.Contains("160/800", first.Text);
        Assert.Equal(town.Position, first.Position);

        // Staying low does not re-alert.
        town.ConsumeFood(10);
        sim.Step();
        Assert.Single(sim.Alerts, a => a.Kind == AlertKind.StockLow);

        // Climbing above 30% (240) rearms the alert, and dropping low again fires a new one.
        town.AddFood(100); // 250
        sim.Step();
        town.ConsumeFood(90); // 160
        sim.Step();
        Assert.Equal(2, sim.Alerts.Count(a => a.Kind == AlertKind.StockLow));
    }

    [Fact]
    public void Alert_ArmyHungryFiresWhenASquadRunsOutOfFood()
    {
        var sim = TestData.MakeSimulation(
            new[] { new string('G', 10) },
            squads: new[] { ("Scouts", 0, 0) });
        Squad squad = sim.Squads.Single();
        squad.SetCarriedFood(1);

        for (int i = 0; i < 29; i++) sim.Step();
        Assert.DoesNotContain(sim.Alerts, a => a.Kind == AlertKind.ArmyHungry);

        sim.Step(); // 3 s: the last ration is eaten, the squad is hungry
        Alert alert = Assert.Single(sim.Alerts, a => a.Kind == AlertKind.ArmyHungry);
        Assert.Contains("Scouts", alert.Text);
        Assert.Equal(squad.Position, alert.Position);
        Assert.Same(alert, sim.LatestAlert);

        // Staying hungry does not repeat the alert.
        for (int i = 0; i < 60; i++) sim.Step();
        Assert.Single(sim.Alerts, a => a.Kind == AlertKind.ArmyHungry);
    }
}

internal static class Stage3TestExtensions
{
    public static bool TrySpendTimberForTest(this Simulation sim, int amount) =>
        sim.GetEconomy(Faction.Player).TrySpendTimber(amount);
}
