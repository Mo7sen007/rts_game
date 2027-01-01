using BreadAndPowder.Sim;
using System.Linq;
using Xunit;

namespace BreadAndPowder.Tests;

public sealed class SettlementUpgradeTests
{
    private static Hex H(int col, int row) => Hex.FromOddROffset(col, row);

    private static string[] Row(int width) => new[] { new string('G', width) };

    [Fact]
    public void Warehouse_UpgradesToATownThatCanHoldResourcesAndRecruit()
    {
        var sim = TestData.MakeSimulation(Row(14));
        sim.GetEconomy(Faction.Player).AddTimber(500);

        Assert.True(sim.TryPlaceBuilding("warehouse", H(4, 0), Faction.Player,
            out Building? warehouse, out _));
        for (int i = 0; i < warehouse!.Def.BuildTicks; i++) sim.Step();
        Assert.True(warehouse.IsComplete);

        UpgradePreview preview = sim.PreviewUpgrade(warehouse.Id, Faction.Player)!;
        Assert.True(preview.Legal);
        Assert.Equal("settlement", preview.Target.Key);
        Assert.Equal("Town", preview.Target.Name);
        Assert.Equal(250, preview.TimberCost);
        Assert.Equal(600, preview.Ticks);

        Assert.True(sim.TryStartUpgrade(warehouse.Id, Faction.Player, out _));
        for (int i = 0; i < preview.Ticks; i++) sim.Step();

        Assert.Equal("settlement", warehouse.Def.Key);
        Assert.Equal("Town", warehouse.Def.Name);
        Assert.True(warehouse.Def.IsSettlement);
        Assert.False(warehouse.Def.IsCapital);

        // Towns process/store food and can recruit soldiers.
        warehouse.AddFood(200);
        RecruitPreview? recruit = sim.PreviewRecruit(
            warehouse.Id, SquadType.Pikeman, Faction.Player);
        Assert.NotNull(recruit);
        Assert.True(recruit!.Legal);
        Assert.True(sim.TryEnqueueRecruit(
            warehouse.Id, SquadType.Pikeman, Faction.Player, out _));
        Assert.Equal(1, sim.QueuedSquads(Faction.Player));
    }

    [Fact]
    public void Capital_IsStillTheOnlyBuildingWhoseCaptureEndsTheMatch()
    {
        var sim = TestData.MakeSimulation(Row(14),
            sites: new[] { new TestSite("town", "enemy", "Enemy Capital", 10, 0) });

        Building playerCapital = sim.Buildings.Single(
            b => b.Owner == Faction.Player && b.Def.IsCapital);
        Building enemyCapital = sim.Buildings.Single(
            b => b.Owner == Faction.Enemy && b.Def.IsCapital);
        Assert.True(playerCapital.Def.IsCapital);
        Assert.True(enemyCapital.Def.IsCapital);
        Assert.False(Balance.Buildings["settlement"].IsCapital);
    }

    private static Balance Balance => TestData.Balance;
}
