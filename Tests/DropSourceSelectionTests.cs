using BreadAndPowder.Sim;
using System.Linq;
using Xunit;

namespace BreadAndPowder.Tests;

public sealed class DropSourceSelectionTests
{
    private static Hex H(int col, int row) => Hex.FromOddROffset(col, row);

    private static Building Build(Simulation sim, string key, Hex target)
    {
        Assert.True(
            sim.TryPlaceBuilding(key, target, Faction.Player, out Building? building, out BuildRejection rejection),
            rejection.ToString());
        Assert.NotNull(building);
        for (int i = 0; i < building!.Def.BuildTicks; i++) sim.Step();
        Assert.True(building.IsComplete);
        return building;
    }

    private static (Simulation Sim, Building Town, Building Depot) Setup()
    {
        var sim = TestData.MakeSimulation(new[] { new string('G', 20) });
        Building town = sim.Buildings.Single(b => b.Def.Key == "town");
        Building depot = Build(sim, "depot", H(12, 0));
        depot.AddFood(100);
        return (sim, town, depot);
    }

    [Fact]
    public void DropSource_ChosenBuildingDispatchesTheWagon()
    {
        (Simulation sim, Building town, Building depot) = Setup();

        DropPreview townPreview = sim.PreviewDropRequest(H(5, 0), Faction.Player, town.Id)!;
        Assert.True(townPreview.Legal);
        Assert.Same(town, townPreview.Source);

        DropPreview depotPreview = sim.PreviewDropRequest(H(5, 0), Faction.Player, depot.Id)!;
        Assert.True(depotPreview.Legal);
        Assert.Same(depot, depotPreview.Source);

        Assert.True(sim.TryStartDropRequest(
            H(5, 0), Faction.Player, depot.Id, out DropRejection rejection, out DropWagon? wagon));
        Assert.Equal(DropRejection.None, rejection);
        Assert.NotNull(wagon);
        Assert.Equal(depot.Id, wagon!.SourceBuildingId);
        Assert.Equal(60, depot.FoodStock);
        Assert.Equal(300, town.FoodStock);
        Assert.Equal(110, sim.GetEconomy(Faction.Player).Timber); // 200 - 60 depot - 30 drop
    }

    [Fact]
    public void DropSource_DepotIsUsedByTheAutomaticSourcePickerToo()
    {
        (Simulation sim, Building town, Building depot) = Setup();

        // H(5,0) is 7 hexes from the depot and 14 from the town.
        DropPreview preview = sim.PreviewDropRequest(H(5, 0), Faction.Player)!;
        Assert.True(preview.Legal);
        Assert.Same(depot, preview.Source);
        Assert.True(preview.EtaTicks > 0);
    }

    [Fact]
    public void DropSource_RejectsEmptyOrForeignBuildings()
    {
        (Simulation sim, Building town, Building depot) = Setup();
        depot.ConsumeFood(depot.FoodStock);

        Assert.Equal(
            DropRejection.NoFoodSource,
            sim.PreviewDropRequest(H(5, 0), Faction.Player, depot.Id)!.Rejection);

        Assert.Equal(
            DropRejection.SourceNotUsable,
            sim.PreviewDropRequest(H(5, 0), Faction.Enemy, town.Id)!.Rejection);

        Assert.Equal(
            DropRejection.SourceNotUsable,
            sim.PreviewDropRequest(H(5, 0), Faction.Player, 9999)!.Rejection);
    }
}
