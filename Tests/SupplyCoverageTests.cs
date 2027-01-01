using BreadAndPowder.Sim;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Xunit;

namespace BreadAndPowder.Tests;

public sealed class SupplyCoverageTests
{
    private static Balance Balance => TestData.Balance;

    private static Hex H(int col, int row) => Hex.FromOddROffset(col, row);

    private static string[] GrassRow(int width) => new[] { new string('G', width) };

    private static string[] GrassMap(int width, int height) =>
        Enumerable.Repeat(new string('G', width), height).ToArray();

    private static void StepUntil(Simulation sim, Func<bool> condition, int maxTicks = 3000)
    {
        for (int i = 0; i < maxTicks && !condition(); i++)
            sim.Step();
        Assert.True(condition(), "condition was not reached in time");
    }

    private static Building CompleteBuilding(Simulation sim, string key, Hex target)
    {
        Assert.True(sim.TryPlaceBuilding(key, target, Faction.Player, out Building? building, out BuildRejection rejection),
            rejection.ToString());
        for (int i = 0; i < building!.Def.BuildTicks; i++) sim.Step();
        Assert.True(building.IsComplete);
        return building;
    }

    // ----------------------------------------------------------- balance

    [Fact]
    public void Balance_LoadsSupplyBandAndFocusTuning()
    {
        Assert.Equal(50, Balance.Supply.FieldBandPermille);
        Assert.Equal(400, Balance.Supply.ReachScalePermille); // all coverage reduced by 60%

        ViewRules view = Balance.View;
        Assert.Equal(240, view.UnfocusedRouteAlphaPermille);
        Assert.Equal(920, view.FocusedRouteAlphaPermille);
        Assert.Equal(380, view.UnfocusedRoadAlphaPermille);
        Assert.Equal(1000, view.FocusedRoadAlphaPermille);
        Assert.Equal(600, view.UnfocusedRoadWidthPermille);
        Assert.Equal(1000, view.FocusedRoadWidthPermille);
        Assert.Equal(500, view.LostHexMarkAlphaPermille);
        Assert.False(view.AutoSlowOnBattle);
        Assert.Equal(4, view.AutoSlowSeconds);
    }

    [Fact]
    public void Balance_DefaultsSupplyAndFocusTuningWhenMissing()
    {
        JsonObject root = JsonNode.Parse(TestData.ReadFile("balance.json"))!.AsObject();
        root.Remove("supply");
        root.Remove("view");

        Balance balance = Balance.LoadFromJson(root.ToJsonString());
        Assert.Equal(50, balance.Supply.FieldBandPermille);
        Assert.Equal(1000, balance.Supply.ReachScalePermille); // unscaled default
        Assert.Equal(2, balance.Supply.ReleaseBands); // hysteresis default
        Assert.Equal(240, balance.View.UnfocusedRouteAlphaPermille);
        Assert.Equal(500, balance.View.LostHexMarkAlphaPermille);
        Assert.False(balance.View.AutoSlowOnBattle);
        Assert.Equal(4, balance.View.AutoSlowSeconds);
    }

    [Fact]
    public void Balance_RejectsInvalidSupplyBandAndFocusTuning()
    {
        JsonObject badBand = JsonNode.Parse(TestData.ReadFile("balance.json"))!.AsObject();
        badBand["supply"]!["fieldBandPermille"] = 0;
        Assert.Throws<InvalidDataException>(() => Balance.LoadFromJson(badBand.ToJsonString()));

        JsonObject hugeBand = JsonNode.Parse(TestData.ReadFile("balance.json"))!.AsObject();
        hugeBand["supply"]!["fieldBandPermille"] = 501;
        Assert.Throws<InvalidDataException>(() => Balance.LoadFromJson(hugeBand.ToJsonString()));

        JsonObject tinyReach = JsonNode.Parse(TestData.ReadFile("balance.json"))!.AsObject();
        tinyReach["supply"]!["reachScalePermille"] = 10;
        Assert.Throws<InvalidDataException>(() => Balance.LoadFromJson(tinyReach.ToJsonString()));

        JsonObject hugeReach = JsonNode.Parse(TestData.ReadFile("balance.json"))!.AsObject();
        hugeReach["supply"]!["reachScalePermille"] = 3001;
        Assert.Throws<InvalidDataException>(() => Balance.LoadFromJson(hugeReach.ToJsonString()));

        JsonObject badRelease = JsonNode.Parse(TestData.ReadFile("balance.json"))!.AsObject();
        badRelease["supply"]!["releaseBands"] = 21;
        Assert.Throws<InvalidDataException>(() => Balance.LoadFromJson(badRelease.ToJsonString()));

        JsonObject badAutoSlow = JsonNode.Parse(TestData.ReadFile("balance.json"))!.AsObject();
        badAutoSlow["view"]!["autoSlowSeconds"] = 31;
        Assert.Throws<InvalidDataException>(() => Balance.LoadFromJson(badAutoSlow.ToJsonString()));

        JsonObject badAlpha = JsonNode.Parse(TestData.ReadFile("balance.json"))!.AsObject();
        badAlpha["view"]!["unfocusedRouteAlphaPermille"] = 1001;
        Assert.Throws<InvalidDataException>(() => Balance.LoadFromJson(badAlpha.ToJsonString()));

        JsonObject badWidth = JsonNode.Parse(TestData.ReadFile("balance.json"))!.AsObject();
        badWidth["view"]!["unfocusedRoadWidthPermille"] = 50;
        Assert.Throws<InvalidDataException>(() => Balance.LoadFromJson(badWidth.ToJsonString()));

        JsonObject badMark = JsonNode.Parse(TestData.ReadFile("balance.json"))!.AsObject();
        badMark["view"]!["lostHexMarkAlphaPermille"] = -1;
        Assert.Throws<InvalidDataException>(() => Balance.LoadFromJson(badMark.ToJsonString()));
    }

    // ----------------------------------------------------------- effective stock bands

    [Fact]
    public void EffectiveStock_RoundsToTheNearestBandWithAtLeastOneBandWhenPositive()
    {
        var sim = TestData.MakeSimulation(GrassRow(10));
        SupplySystem supply = sim.Supply;
        BuildingDef town = Balance.Buildings["town"];        // 1025 capacity, band 51
        BuildingDef depot = Balance.Buildings["depot"];      // 275 capacity, band 13
        BuildingDef camp = Balance.Buildings["camp"];        // 125 capacity, band 6
        BuildingDef drop = Balance.Buildings["drop_point"];  // 75 capacity, band 3

        Assert.Equal(0, supply.EffectiveStock(town, 0));
        Assert.Equal(51, supply.EffectiveStock(town, 1));    // any positive stock = at least one band
        Assert.Equal(51, supply.EffectiveStock(town, 19));
        Assert.Equal(51, supply.EffectiveStock(town, 21));
        Assert.Equal(51, supply.EffectiveStock(town, 59));
        Assert.Equal(51, supply.EffectiveStock(town, 60));
        Assert.Equal(102, supply.EffectiveStock(town, 77));
        Assert.Equal(306, supply.EffectiveStock(town, 299));
        Assert.Equal(306, supply.EffectiveStock(town, 300));
        Assert.Equal(306, supply.EffectiveStock(town, 310));
        Assert.Equal(510, supply.EffectiveStock(town, 500));
        Assert.Equal(1020, supply.EffectiveStock(town, 1025)); // never above capacity

        Assert.Equal(273, supply.EffectiveStock(depot, 275));
        Assert.Equal(104, supply.EffectiveStock(depot, 100));
        Assert.Equal(24, supply.EffectiveStock(camp, 26));
        Assert.Equal(24, supply.EffectiveStock(camp, 25));
        Assert.Equal(27, supply.EffectiveStock(drop, 26));
        Assert.Equal(39, supply.EffectiveStock(drop, 40));
    }

    [Fact]
    public void Recompute_ReusesCachedFieldsWithinTheSameHeldBand()
    {
        var sim = TestData.MakeSimulation(GrassRow(26));
        Building town = sim.Buildings.Single(b => b.Def.Key == "town");
        sim.Supply.Recompute(sim.Buildings);
        long settled = sim.Supply.FieldsComputed;

        // Repeated unchanged recomputes should not run Dijkstra again.
        sim.Supply.Recompute(sim.Buildings);
        town.ConsumeFood(1); // same held band
        sim.Supply.Recompute(sim.Buildings);
        Assert.Equal(settled, sim.Supply.FieldsComputed);

        // Crossing a band must invalidate and recompute the effective field.
        town.ConsumeFood(town.FoodStock - 10);
        sim.Supply.Recompute(sim.Buildings);
        Assert.True(sim.Supply.FieldsComputed > settled);
    }

    // ----------------------------------------------------------- full vs effective coverage

    [Fact]
    public void FullCoverage_StaysConstantWhileTheBandedEffectiveFieldShrinks()
    {
        // Coverage is scaled to 40%: town reach 22 -> 8.8 hexes full, 11 * effectiveStock budget.
        var sim = TestData.MakeSimulation(GrassRow(26)); // town at (25,0), 300 food
        Building town = sim.Buildings.Single(b => b.Def.Key == "town");
        HashSet<Hex> fullAtStart = town.FullFieldHexes.ToHashSet();
        HashSet<Hex> effectiveAtStart = town.FieldHexes.ToHashSet();

        // At 300 food (band 306 -> budget 2627) the effective field is 2 hexes; full reach is 8.
        Assert.Contains(H(17, 0), fullAtStart);       // 8 steps out: full coverage edge
        Assert.DoesNotContain(H(16, 0), fullAtStart); // 9 steps out
        Assert.Contains(H(23, 0), effectiveAtStart);  // 2 steps out: effective edge
        Assert.DoesNotContain(H(22, 0), effectiveAtStart);
        Assert.Equal(SupplyCellState.Lost, sim.Supply.Overlay[H(22, 0)]);
        Assert.False(sim.Supply.Overlay.ContainsKey(H(16, 0)));

        // Stock staying inside the same 5% band does not move any boundary.
        town.AddFood(20); // 320 food -> band 306
        sim.Supply.Recompute(sim.Buildings);
        Assert.Equal(effectiveAtStart, town.FieldHexes.ToHashSet());
        Assert.Equal(fullAtStart, town.FullFieldHexes.ToHashSet());

        // Dropping bands is absorbed by hysteresis: raw band 255, held field 306.
        town.ConsumeFood(70); // 250 food -> raw band 255
        Assert.Equal(255, sim.Supply.EffectiveStock(town.Def, town.FoodStock));
        sim.Supply.Recompute(sim.Buildings);
        Assert.Equal(fullAtStart, town.FullFieldHexes.ToHashSet());
        Assert.Equal(effectiveAtStart, town.FieldHexes.ToHashSet());

        // A deeper drop releases the held band one step at a time, so the
        // effective field shrinks without ever collapsing to the raw band.
        town.ConsumeFood(90); // 160 food -> raw band 153
        Assert.Equal(153, sim.Supply.EffectiveStock(town.Def, town.FoodStock));
        sim.Supply.Recompute(sim.Buildings); // 306 -> 255
        sim.Supply.Recompute(sim.Buildings); // 255 -> 204
        Assert.Equal(fullAtStart, town.FullFieldHexes.ToHashSet());
        Assert.True(town.FieldHexes.Count < effectiveAtStart.Count);
        Assert.Contains(H(24, 0), town.FieldHexes);       // 1 step out
        Assert.DoesNotContain(H(23, 0), town.FieldHexes); // 2 steps out
        Assert.Equal(SupplyCellState.Lost, sim.Supply.Overlay[H(23, 0)]);
        Assert.Equal(SupplyCellState.Linked, sim.Supply.Overlay[H(24, 0)]);

        // Every effective hex is inside full coverage.
        Assert.All(town.FieldHexes, hex => Assert.Contains(hex, town.FullFieldHexes));

        // Emptying the building keeps full coverage as lost cells only.
        town.ConsumeFood(town.FoodStock);
        sim.Supply.Recompute(sim.Buildings);
        Assert.Empty(town.FieldHexes);
        Assert.Equal(fullAtStart, town.FullFieldHexes.ToHashSet());
        Assert.Equal(SupplyCellState.Lost, sim.Supply.Overlay[H(25, 0)]);
        Assert.Equal(SupplyCellState.Lost, sim.Supply.Overlay[H(20, 0)]);
        Assert.False(sim.Supply.Overlay.ContainsKey(H(16, 0)));
    }

    [Fact]
    public void Overlay_PrefersLinkedEffectiveThenUnlinkedEffectiveThenLost()
    {
        var sim = TestData.MakeSimulation(GrassRow(26)); // town at (25,0), 300 food
        Building town = sim.Buildings.Single(b => b.Def.Key == "town");
        Building depot = CompleteBuilding(sim, "depot", H(20, 0));
        depot.AddFood(275);
        sim.Supply.Recompute(sim.Buildings);

        // Town: effective linked at cols 23..25, lost full-only at cols 17..22.
        // Depot (unlinked, full 275 food): effective at cols 17..24 (reach 3 hexes).
        Assert.False(depot.IsLinked);
        Assert.False(sim.Supply.Overlay.ContainsKey(H(15, 0)));              // outside both
        Assert.Equal(SupplyCellState.Lost, sim.Supply.Overlay[H(16, 0)]);    // depot full coverage only
        Assert.Equal(SupplyCellState.Unlinked, sim.Supply.Overlay[H(17, 0)]); // depot effective only
        Assert.Equal(SupplyCellState.Unlinked, sim.Supply.Overlay[H(18, 0)]); // depot effective beats town lost
        Assert.Equal(SupplyCellState.Unlinked, sim.Supply.Overlay[H(22, 0)]);
        Assert.Equal(SupplyCellState.Linked, sim.Supply.Overlay[H(23, 0)]);   // town linked effective beats unlinked
        Assert.Equal(SupplyCellState.Linked, sim.Supply.Overlay[H(24, 0)]);
        Assert.Equal(SupplyCellState.Linked, sim.Supply.Overlay[H(25, 0)]);

        // Linking the depot turns its effective cells solid linked.
        Assert.True(sim.TryCreateShipment(
            Faction.Player, RouteEndpoint.FromBuilding(town.Id), depot.Id, 1,
            ShipmentPriority.Normal, CutPolicy.Detour, Array.Empty<Hex>(), out _, out _));
        Assert.True(depot.IsLinked);
        Assert.Equal(SupplyCellState.Linked, sim.Supply.Overlay[H(17, 0)]);
        Assert.Equal(SupplyCellState.Linked, sim.Supply.Overlay[H(18, 0)]);
        Assert.Equal(SupplyCellState.Linked, sim.Supply.Overlay[H(22, 0)]);
    }

    [Fact]
    public void Overlay_IsComputedPerFaction()
    {
        var sim = TestData.MakeSimulation(
            GrassRow(30),
            sites: new[] { new TestSite("town", "enemy", "Enemy Town", 1, 0) });

        // Enemy town (1,0) with 300 food: linked effective at cols 1..3, full-only lost at cols 4..9.
        Assert.Equal(SupplyCellState.Linked, sim.Supply.OverlayFor(Faction.Enemy)[H(1, 0)]);
        Assert.Equal(SupplyCellState.Linked, sim.Supply.OverlayFor(Faction.Enemy)[H(3, 0)]);
        Assert.Equal(SupplyCellState.Lost, sim.Supply.OverlayFor(Faction.Enemy)[H(4, 0)]);
        Assert.Equal(SupplyCellState.Lost, sim.Supply.OverlayFor(Faction.Enemy)[H(7, 0)]);
        Assert.DoesNotContain(H(10, 0), sim.Supply.OverlayFor(Faction.Enemy).Keys); // 9 steps: beyond enemy reach
        Assert.DoesNotContain(H(29, 0), sim.Supply.OverlayFor(Faction.Enemy).Keys);

        // Player town (29,0): linked effective at 27..29, full-only lost at 21..26.
        // The two overlays never mix.
        Assert.Equal(SupplyCellState.Linked, sim.Supply.Overlay[H(29, 0)]);
        Assert.Equal(SupplyCellState.Linked, sim.Supply.Overlay[H(27, 0)]);
        Assert.Equal(SupplyCellState.Lost, sim.Supply.Overlay[H(24, 0)]); // within full, beyond effective
        Assert.DoesNotContain(H(20, 0), sim.Supply.Overlay.Keys);       // 9 steps: beyond player reach
        Assert.DoesNotContain(H(1, 0), sim.Supply.Overlay.Keys);        // enemy town does not leak in
    }

    // ----------------------------------------------------------- stability at the edge

    [Fact]
    public void EdgeSquad_KeepsSupportThroughTheFirstBandDrop()
    {
        // Town at (9,0). At 383 food (raw band 408) the scaled town covers 3
        // hexes; the squad at (6,0) sits on that edge.
        var sim = TestData.MakeSimulation(
            new[] { new string('G', 10) },
            squads: new[] { ("Edge", 6, 0) });
        Building town = sim.Buildings.Single(b => b.Def.Key == "town");
        Squad squad = sim.Squads.Single();
        squad.SetCarriedFood(2);
        town.AddFood(83); // 300 -> 383
        sim.Supply.Recompute(sim.Buildings);
        Assert.Equal(408, sim.Supply.EffectiveStock(town.Def, town.FoodStock));
        Assert.Contains(H(6, 0), town.FieldHexes);

        // 29 ticks: no meal yet, still supported.
        for (int i = 0; i < 29; i++) sim.Step();
        Assert.True(squad.IsSupported);
        Assert.Equal(383, town.FoodStock);

        // Tick 30: the meal drops raw stock to the 357 band, but hysteresis
        // keeps the unlocked 408 field, so the edge does not flicker.
        sim.Step();
        Assert.Equal(382, town.FoodStock);
        Assert.Equal(357, sim.Supply.EffectiveStock(town.Def, town.FoodStock));
        Assert.Contains(H(6, 0), town.FieldHexes);
        Assert.Equal(SupplyCellState.Linked, sim.Supply.Overlay[H(6, 0)]);
        Assert.True(squad.IsSupported);

        // Sustained eating eventually releases the held bands: the squad loses
        // the edge once stock is well below the original tier.
        for (int i = 0; i < 6000 && squad.IsSupported; i++)
            sim.Step();
        Assert.False(squad.IsSupported);
        Assert.InRange(town.FoodStock, 120, 300);
        Assert.DoesNotContain(H(6, 0), town.FieldHexes);
        Assert.Contains(H(6, 0), town.FullFieldHexes); // still within full coverage
        Assert.Equal(SupplyCellState.Lost, sim.Supply.Overlay[H(6, 0)]);
    }

    [Fact]
    public void EdgeSquad_StaysSupportedWhileStockStaysInsideItsBand()
    {
        // Town at (9,0), squad 2 hexes out at (7,0). A 2-step grass field needs budget >= 2000.
        var sim = TestData.MakeSimulation(
            new[] { new string('G', 10) },
            squads: new[] { ("NearEdge", 7, 0) });
        Building town = sim.Buildings.Single(b => b.Def.Key == "town");
        Squad squad = sim.Squads.Single();
        squad.SetCarriedFood(1);
        town.ConsumeFood(40); // 260 food -> raw band 255 (2+ hexes)
        sim.Supply.Recompute(sim.Buildings);
        Assert.Equal(255, sim.Supply.EffectiveStock(town.Def, town.FoodStock));

        sim.Step(); // eat counter 1, supported
        Assert.True(squad.IsSupported);
        Assert.Equal(260, town.FoodStock);

        for (int i = 0; i < 29; i++) sim.Step(); // tick 30: meal -> 259, raw band 255
        Assert.Equal(259, town.FoodStock);
        Assert.Equal(255, sim.Supply.EffectiveStock(town.Def, town.FoodStock));
        Assert.Contains(H(7, 0), town.FieldHexes);
        sim.Step();
        Assert.True(squad.IsSupported);
        Assert.Equal(squad.MaxCarriedFood, squad.CarriedFood);

        // More meals inside the same band (and the next band down, 200: budget 2200 >= 2000) keep support.
        for (int i = 0; i < 30 * 2; i++) sim.Step();
        Assert.InRange(town.FoodStock, 220, 259);
        Assert.True(squad.IsSupported);
        Assert.Contains(H(7, 0), town.FieldHexes);

        // Dropping to 160 (raw band 160) still holds 240 for a beat: the
        // released band is one step above raw, and 2 hexes remain covered.
        town.ConsumeFood(town.FoodStock - 160);
        Assert.Equal(153, sim.Supply.EffectiveStock(town.Def, town.FoodStock));
        sim.Supply.Recompute(sim.Buildings);
        Assert.Contains(H(7, 0), town.FieldHexes);
        Assert.True(squad.IsSupported);

        // Going down to 80 (raw band 80) releases the held bands one at a
        // time; after two recomputes the field is down to 1 hex and the edge
        // squad loses support.
        town.ConsumeFood(town.FoodStock - 80);
        Assert.Equal(102, sim.Supply.EffectiveStock(town.Def, town.FoodStock));
        sim.Supply.Recompute(sim.Buildings);
        sim.Supply.Recompute(sim.Buildings);
        Assert.DoesNotContain(H(7, 0), town.FieldHexes);
        Assert.Equal(SupplyCellState.Lost, sim.Supply.Overlay[H(7, 0)]);
        sim.Step();
        Assert.False(squad.IsSupported);
    }

    [Fact]
    public void Coverage_RaisesImmediatelyAndReleasesHeldBandsGradually()
    {
        // Town at (25,0), 300 food. Raw band 306 gives a 2-hex effective field.
        var sim = TestData.MakeSimulation(GrassRow(26));
        Building town = sim.Buildings.Single(b => b.Def.Key == "town");
        sim.Supply.Recompute(sim.Buildings);
        Assert.Contains(H(23, 0), town.FieldHexes);       // 2 steps out
        Assert.DoesNotContain(H(22, 0), town.FieldHexes); // 3 steps out
        int startCount = town.FieldHexes.Count;

        // A short dip (one band) does not shrink the field.
        town.ConsumeFood(40); // 260 -> raw band 255
        sim.Supply.Recompute(sim.Buildings);
        Assert.Equal(startCount, town.FieldHexes.Count);

        // Refilling above the next band raises the field immediately.
        town.AddFood(300); // 560 -> raw band 561
        sim.Supply.Recompute(sim.Buildings);
        Assert.Contains(H(21, 0), town.FieldHexes); // 4 steps out
        int raisedCount = town.FieldHexes.Count;
        Assert.True(raisedCount > startCount);

        // A big drop releases at most one band per recompute, never snapping
        // straight down to the raw band.
        town.ConsumeFood(town.FoodStock - 160);
        sim.Supply.Recompute(sim.Buildings);
        sim.Supply.Recompute(sim.Buildings);
        Assert.True(town.FieldHexes.Count < raisedCount);
        int rawCount = sim.Supply.ComputeField(town.Def, town.Position, 160).Count;
        Assert.True(town.FieldHexes.Count > rawCount);
    }

    [Fact]
    public void DropPoint_WithReducedReachCoversOnlyItsOwnHex()
    {
        var sim = TestData.MakeSimulation(
            new[] { new string('G', 20) },
            squads: new[] { ("Builder", 10, 0) });
        Assert.True(sim.TryStartDropRequest(H(10, 0), Faction.Player, out _, out _));
        StepUntil(sim, () => sim.BuildingAt(H(10, 0)) is { Def.Key: "drop_point" }, 600);

        Building dropPoint = sim.BuildingAt(H(10, 0))!;
        Assert.Equal(26, dropPoint.FoodStock);
        // The builder squad is adjacent, so camp conversion starts on the same tick (15 timber spent).
        Assert.True(dropPoint.IsUpgrading);
        Assert.Equal(4, dropPoint.TimberStock);

        // Drop point reach 1 scaled to 40% = 0.4 hexes: full budget 400 < 1000, so even at
        // full stock only its own hex is covered; a neighbour is never in its field.
        Assert.Equal(new[] { H(10, 0) }, dropPoint.FieldHexes.OrderBy(h => h.Q).ToArray());
        Assert.Equal(new[] { H(10, 0) }, dropPoint.FullFieldHexes.OrderBy(h => h.Q).ToArray());

        // Drop points are local-stock: their own hex is unlinked effective.
        Assert.Equal(SupplyCellState.Unlinked, sim.Supply.Overlay[H(10, 0)]);
        // The town at (19,0) (260 food left: 3 effective, 8 full hexes) marks (11,0) lost; (9,0) is outside all coverage.
        Assert.Equal(SupplyCellState.Lost, sim.Supply.Overlay[H(11, 0)]);
        Assert.False(sim.Supply.Overlay.ContainsKey(H(9, 0)));
    }

    [Fact]
    public void RoadExtendsBothFullAndEffectiveCoverage()
    {
        var sim = TestData.MakeSimulation(GrassMap(24, 3)); // town at (23,2), unbuilt area on row 0
        BuildingDef warehouse = Balance.Buildings["warehouse"]; // reach 16 -> scaled 6.4, capacity 520

        // Road along row 0 from (0,0) to (10,0): 10 segments at 5 timber each.
        var road = new List<Hex>();
        for (int col = 0; col <= 10; col++) road.Add(H(col, 0));
        Assert.True(sim.TryBuildRoad(Faction.Player, road, out _, out _));
        Assert.Equal(150, sim.GetEconomy(Faction.Player).Timber);
        for (int i = 0; i < 200; i++) sim.Step();
        Assert.True(sim.Roads.HasActiveRoad(H(9, 0), H(10, 0)));

        var supply = new SupplySystem(sim.Map, Balance, sim.Roads);

        // Full stock (budget 6400): 10 road steps (6000) fit, 11 road steps (6600) do not.
        HashSet<Hex> full = supply.ComputeField(warehouse, H(0, 0), warehouse.FoodStock);
        Assert.Contains(H(10, 0), full);
        Assert.DoesNotContain(H(11, 0), full);

        // Half stock: effective stock 256, budget 2520 = 4 road steps (2400); 5 steps (3000) do not fit.
        int halfStock = supply.EffectiveStock(warehouse, 250);
        Assert.Equal(256, halfStock);
        HashSet<Hex> half = supply.ComputeField(warehouse, H(0, 0), halfStock);
        Assert.Contains(H(4, 0), half);
        Assert.DoesNotContain(H(5, 0), half);
        Assert.All(half, hex => Assert.Contains(hex, full));

        // Topped up to full stock, the effective field equals the full coverage again.
        HashSet<Hex> fullEffective = supply.ComputeField(
            warehouse, H(0, 0), supply.EffectiveStock(warehouse, warehouse.FoodStock));
        Assert.Contains(H(10, 0), fullEffective);
        Assert.DoesNotContain(H(11, 0), fullEffective);

        // Sanity: without the road, half stock (budget 3200) only reaches 3 grass steps.
        var noRoads = new SupplySystem(sim.Map, Balance);
        HashSet<Hex> withoutRoad = noRoads.ComputeField(warehouse, H(0, 0), 256);
        Assert.Contains(H(2, 0), withoutRoad);
        Assert.DoesNotContain(H(3, 0), withoutRoad);
    }
}
