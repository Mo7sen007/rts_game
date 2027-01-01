using BreadAndPowder.Sim;
using System.Linq;
using Xunit;

namespace BreadAndPowder.Tests;

public sealed class ExtractorPlacementTests
{
    private static Balance Balance => TestData.Balance;

    private static Hex H(int col, int row) => Hex.FromOddROffset(col, row);

    // Town auto-sits at the last column (5,0). Row: G F ~ G S G.
    private static Simulation Sim(params (string Name, int Col, int Row)[] squads) =>
        TestData.MakeSimulation(new[] { "GF~GSG" }, squads: squads);

    [Fact]
    public void Balance_LoadsExtractorCostsAndBuildTimes()
    {
        Assert.Equal(40, Balance.Extractors["farm"].TimberCost);
        Assert.Equal(200, Balance.Extractors["farm"].BuildTicks);
        Assert.Equal(40, Balance.Extractors["lumber"].TimberCost);
        Assert.Equal(200, Balance.Extractors["lumber"].BuildTicks);
        Assert.Equal(ResourceType.Food, Balance.Extractors["farm"].Resource);
        Assert.Equal(ResourceType.Timber, Balance.Extractors["lumber"].Resource);
    }

    [Fact]
    public void Preview_FarmsNeedGrassAndLoggingPostsNeedForest()
    {
        Simulation sim = Sim();

        Assert.True(sim.PreviewExtractor("farm", H(0, 0), Faction.Player)!.Legal);
        Assert.Equal(BuildRejection.TerrainMismatch,
            sim.PreviewExtractor("farm", H(1, 0), Faction.Player)!.Rejection);
        Assert.Equal(BuildRejection.Impassable,
            sim.PreviewExtractor("farm", H(2, 0), Faction.Player)!.Rejection);

        Assert.True(sim.PreviewExtractor("lumber", H(1, 0), Faction.Player)!.Legal);
        Assert.Equal(BuildRejection.TerrainMismatch,
            sim.PreviewExtractor("lumber", H(0, 0), Faction.Player)!.Rejection);
        Assert.Equal(BuildRejection.TerrainMismatch,
            sim.PreviewExtractor("lumber", H(3, 0), Faction.Player)!.Rejection);
        Assert.Equal(BuildRejection.TerrainMismatch,
            sim.PreviewExtractor("logging_post", H(3, 0), Faction.Player)!.Rejection);
    }

    [Fact]
    public void Preview_RejectsOccupiedHexes()
    {
        Simulation sim = Sim(("Watcher", 0, 0));
        Building town = sim.Buildings.Single();

        Assert.Equal(BuildRejection.OccupiedByBuilding,
            sim.PreviewExtractor("farm", H(5, 0), Faction.Player)!.Rejection); // town building/site
        Assert.Equal(BuildRejection.OccupiedBySquad,
            sim.PreviewExtractor("farm", H(0, 0), Faction.Player)!.Rejection);

        Assert.True(sim.TryPlaceBuilding("depot", H(3, 0), Faction.Player, out _, out _));
        Assert.Equal(BuildRejection.OccupiedByBuilding,
            sim.PreviewExtractor("farm", H(3, 0), Faction.Player)!.Rejection);
        _ = town;
    }

    [Fact]
    public void Place_FarmsAndLoggingPostsNeedOneEmptyHexBetweenThem()
    {
        Simulation sim = Sim();

        Assert.True(sim.TryPlaceExtractor("farm", H(0, 0), Faction.Player,
            out _, out BuildRejection rejection));
        Assert.Equal(BuildRejection.None, rejection);

        // A logging post on the neighbouring forest hex is too close.
        ExtractorPreview? touching = sim.PreviewExtractor("lumber", H(1, 0), Faction.Player);
        Assert.Equal(BuildRejection.TooCloseToExtractor, touching!.Rejection);
        Assert.False(sim.TryPlaceExtractor("lumber", H(1, 0), Faction.Player,
            out _, out BuildRejection tooClose));
        Assert.Equal(BuildRejection.TooCloseToExtractor, tooClose);

        // One empty hex between them is enough.
        ExtractorPreview? spaced = sim.PreviewExtractor("farm", H(3, 0), Faction.Player);
        Assert.True(spaced!.Legal);
        Assert.True(sim.TryPlaceExtractor("farm", H(3, 0), Faction.Player,
            out _, out _));
    }

    [Fact]
    public void Place_FarmCostsTimberBuildsThenProducesAndShips()
    {
        Simulation sim = Sim();
        Building town = sim.Buildings.Single();

        Assert.True(sim.TryPlaceExtractor("farm", H(3, 0), Faction.Player,
            out Extractor? farm, out BuildRejection rejection));
        Assert.Equal(BuildRejection.None, rejection);
        Assert.NotNull(farm);
        Assert.Equal(160, sim.GetEconomy(Faction.Player).Timber);
        Assert.False(farm!.IsComplete);
        Assert.Equal(0, farm.Buffer);

        Assert.False(sim.TryPlaceExtractor("farm", H(3, 0), Faction.Player, out _, out BuildRejection again));
        Assert.Equal(BuildRejection.OccupiedBySite, again);

        // Buildings cannot be placed on the new extractor hex either.
        Assert.Equal(BuildRejection.OccupiedBySite,
            sim.PreviewBuilding("warehouse", H(3, 0), Faction.Player)!.Rejection);

        for (int i = 0; i < 200; i++) sim.Step();
        Assert.True(farm.IsComplete);
        Assert.Contains(sim.Events, e => e.Kind == SimEventKind.ExtractorCompleted);

        for (int i = 0; i < 60; i++) sim.Step();
        Assert.True(farm.Buffer > 0);

        ShipmentPreview? preview = sim.PreviewShipment(
            Faction.Player, RouteEndpoint.FromExtractor(farm.Id), town.Id, System.Array.Empty<Hex>(), 1);
        Assert.NotNull(preview);
        Assert.True(preview!.Legal);
        Assert.True(sim.TryCreateShipment(
            Faction.Player, RouteEndpoint.FromExtractor(farm.Id), town.Id, 1,
            ShipmentPriority.Normal, CutPolicy.Detour, System.Array.Empty<Hex>(),
            out _, out ShipmentRejection shipmentRejection));
        Assert.Equal(ShipmentRejection.None, shipmentRejection);
    }

    [Fact]
    public void Place_LoggingPostOnForestProducesTimber()
    {
        Simulation sim = Sim();

        Assert.True(sim.TryPlaceExtractor("logging_post", H(1, 0), Faction.Player,
            out Extractor? post, out _));
        Assert.Equal("lumber", post!.Def.Key);

        for (int i = 0; i < 260; i++) sim.Step();

        Assert.True(post.IsComplete);
        Assert.True(post.Buffer > 0);
        Assert.Equal(ResourceType.Timber, post.Def.Resource);
    }

    [Fact]
    public void Toolbar_FarmAndLumberNeedTheirTimberCost()
    {
        Simulation sim = Sim();
        Assert.True(BuildToolRules.Check(sim, Faction.Player, BuildTool.Farm).Available);
        Assert.True(BuildToolRules.Check(sim, Faction.Player, BuildTool.LumberCamp).Available);

        Assert.True(sim.GetEconomy(Faction.Player).TrySpendTimber(170)); // 30 left
        ToolAvailability farm = BuildToolRules.Check(sim, Faction.Player, BuildTool.Farm);
        Assert.False(farm.Available);
        Assert.Equal("Need 40 timber (have 30)", farm.Reason);
        ToolAvailability lumber = BuildToolRules.Check(sim, Faction.Player, BuildTool.LumberCamp);
        Assert.False(lumber.Available);
        Assert.Equal("Need 40 timber (have 30)", lumber.Reason);
    }
}
