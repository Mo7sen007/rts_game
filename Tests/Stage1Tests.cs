using BreadAndPowder.Sim;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Xunit;

namespace BreadAndPowder.Tests;

public sealed class Stage1Tests
{
    private static readonly int[] Speeds = { 1, 2, 3 };

    private static Hex H(int col, int row) => Hex.FromOddROffset(col, row);

    private static string[] GrassRow(int width) => new[] { new string('G', width) };

    // ----------------------------------------------------------- balance data

    [Fact]
    public void Balance_LoadsClockAndViewRules()
    {
        Balance balance = TestData.Balance;

        Assert.Equal(new[] { 1, 2, 3 }, balance.Clock.SpeedMultipliers);
        Assert.Equal(8, balance.Clock.MaxCatchUpSteps);

        Assert.Equal(930, balance.View.CameraFitPaddingPermille);
        Assert.Equal(1150, balance.View.TerrainLettersAtZoomPermille);
        Assert.Equal(15, balance.View.SharedHexSpread);
    }

    [Fact]
    public void Balance_FallsBackToDefaultClockAndViewRulesWhenSectionsAreMissing()
    {
        JsonObject root = JsonNode.Parse(TestData.ReadFile("balance.json"))!.AsObject();
        root.Remove("clock");
        root.Remove("view");

        Balance balance = Balance.LoadFromJson(root.ToJsonString());
        Assert.Equal(new[] { 1 }, balance.Clock.SpeedMultipliers);
        Assert.Equal(8, balance.Clock.MaxCatchUpSteps);
        Assert.Equal(930, balance.View.CameraFitPaddingPermille);
    }

    [Fact]
    public void Balance_RejectsInvalidClockAndViewRules()
    {
        JsonObject zeroSpeed = JsonNode.Parse(TestData.ReadFile("balance.json"))!.AsObject();
        zeroSpeed["clock"]!["speedMultipliers"] = new JsonArray(1, 0, 3);
        Assert.Throws<InvalidDataException>(() => Balance.LoadFromJson(zeroSpeed.ToJsonString()));

        JsonObject emptySpeeds = JsonNode.Parse(TestData.ReadFile("balance.json"))!.AsObject();
        emptySpeeds["clock"]!["speedMultipliers"] = new JsonArray();
        Assert.Throws<InvalidDataException>(() => Balance.LoadFromJson(emptySpeeds.ToJsonString()));

        JsonObject badCatchUp = JsonNode.Parse(TestData.ReadFile("balance.json"))!.AsObject();
        badCatchUp["clock"]!["maxCatchUpSteps"] = 0;
        Assert.Throws<InvalidDataException>(() => Balance.LoadFromJson(badCatchUp.ToJsonString()));

        JsonObject badPadding = JsonNode.Parse(TestData.ReadFile("balance.json"))!.AsObject();
        badPadding["view"]!["cameraFitPaddingPermille"] = 100;
        Assert.Throws<InvalidDataException>(() => Balance.LoadFromJson(badPadding.ToJsonString()));

        JsonObject badLetterZoom = JsonNode.Parse(TestData.ReadFile("balance.json"))!.AsObject();
        badLetterZoom["view"]!["terrainLettersAtZoomPermille"] = 50;
        Assert.Throws<InvalidDataException>(() => Balance.LoadFromJson(badLetterZoom.ToJsonString()));

        JsonObject badSpread = JsonNode.Parse(TestData.ReadFile("balance.json"))!.AsObject();
        badSpread["view"]!["sharedHexSpread"] = -1;
        Assert.Throws<InvalidDataException>(() => Balance.LoadFromJson(badSpread.ToJsonString()));
    }

    // ----------------------------------------------------------- clock

    [Fact]
    public void Clock_RunsAtBaseSpeedAndStepsWholeFixedTicks()
    {
        var clock = new SimClock(10, Speeds, 8);

        Assert.False(clock.IsPaused);
        Assert.Equal(1, clock.Speed);
        Assert.Equal(0, clock.SpeedIndex);

        Assert.Equal(2, clock.Advance(0.25));
        Assert.Equal(0.5, clock.PendingTicks, 9);

        Assert.Equal(3, clock.Advance(0.25));
        Assert.Equal(0.0, clock.PendingTicks, 9);

        Assert.Equal(0, clock.Advance(0.04));
    }

    [Fact]
    public void Clock_PauseStopsTicksAndDoesNotAccumulateBacklog()
    {
        var clock = new SimClock(10, Speeds, 8);
        Assert.Equal(0, clock.Advance(0.05));
        Assert.Equal(0.5, clock.PendingTicks, 9);

        clock.SetPaused(true);
        Assert.True(clock.IsPaused);
        Assert.Equal(0, clock.Advance(5.0));
        Assert.Equal(0.5, clock.PendingTicks, 9);

        clock.TogglePause();
        Assert.False(clock.IsPaused);
        // Only the fractional tick from before the pause completes; no burst.
        Assert.Equal(1, clock.Advance(0.05));
        Assert.Equal(0.0, clock.PendingTicks, 9);
    }

    [Fact]
    public void Clock_SpeedMultipliersScaleTicksWithoutChangingTickRate()
    {
        var clock = new SimClock(10, Speeds, 8);

        Assert.True(clock.SetSpeedIndex(1));
        Assert.Equal(2, clock.Speed);
        Assert.Equal(4, clock.Advance(0.2));

        Assert.True(clock.SetSpeedIndex(2));
        Assert.Equal(3, clock.Speed);
        Assert.Equal(6, clock.Advance(0.2));

        clock.SetPaused(true);
        Assert.Equal(0, clock.Advance(1.0));
    }

    [Fact]
    public void Clock_CapsCatchUpStepsAndDropsBacklog()
    {
        var clock = new SimClock(10, Speeds, 8);

        Assert.Equal(8, clock.Advance(5.0));
        Assert.Equal(0.0, clock.PendingTicks, 9);

        Assert.Equal(2, clock.Advance(0.25));
    }

    [Fact]
    public void Clock_StepSpeedClampsAtEndsAndRejectsUnknownIndexes()
    {
        var clock = new SimClock(10, Speeds, 8);

        Assert.False(clock.StepSpeed(-1));
        Assert.Equal(0, clock.SpeedIndex);

        Assert.True(clock.StepSpeed(1));
        Assert.True(clock.StepSpeed(1));
        Assert.Equal(2, clock.SpeedIndex);
        Assert.Equal(3, clock.Speed);

        Assert.False(clock.StepSpeed(1));
        Assert.Equal(2, clock.SpeedIndex);

        Assert.True(clock.StepSpeed(-1));
        Assert.Equal(1, clock.SpeedIndex);

        Assert.False(clock.SetSpeedIndex(-1));
        Assert.False(clock.SetSpeedIndex(3));
        Assert.Equal(1, clock.SpeedIndex);

        Assert.True(clock.SetSpeedIndex(0));
        Assert.Equal(1, clock.Speed);
    }

    // ----------------------------------------------------------- food total

    [Fact]
    public void GetTotalFood_SumsOnlyCompletedOwnedBuildings()
    {
        Simulation sim = new(TestData.Balance, TestData.MainMap, seed: 7);

        Assert.Equal(300, sim.GetTotalFood(Faction.Player));
        Assert.Equal(300, sim.GetTotalFood(Faction.Enemy));
        Assert.Equal(0, sim.GetTotalFood(Faction.Neutral));

        var town = sim.Buildings.Single(b => b.Owner == Faction.Player && b.Def.Key == "town");
        Assert.Equal(100, town.ConsumeFood(100));
        Assert.Equal(200, sim.GetTotalFood(Faction.Player));
        Assert.Equal(300, sim.GetTotalFood(Faction.Enemy));
    }

    [Fact]
    public void GetTotalFood_CountsCompletedBuildingsButNotSitesUnderConstruction()
    {
        var sim = TestData.MakeSimulation(GrassRow(20));
        Building town = sim.Buildings.Single();
        Assert.Equal(300, sim.GetTotalFood(Faction.Player));

        Assert.True(sim.TryPlaceBuilding("depot", H(6, 0), Faction.Player, out Building? depot, out _));
        Assert.False(depot!.IsComplete);
        Assert.Equal(300, sim.GetTotalFood(Faction.Player));

        for (int i = 0; i < 300; i++) sim.Step();
        Assert.True(depot.IsComplete);
        Assert.Equal(300, sim.GetTotalFood(Faction.Player));

        town.ConsumeFood(150);
        depot.AddFood(40);
        Assert.Equal(190, sim.GetTotalFood(Faction.Player));
    }
}
