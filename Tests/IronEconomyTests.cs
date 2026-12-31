using BreadAndPowder.Sim;
using System;
using System.Linq;
using Xunit;

namespace BreadAndPowder.Tests;

public sealed class IronEconomyTests
{
    private static Hex H(int col, int row) => Hex.FromOddROffset(col, row);

    [Fact]
    public void IronMine_CanOnlyBePlacedOnAVein()
    {
        var sim = TestData.MakeSimulation(
            new[] { new string('G', 12) },
            sites: new[] { new TestSite("iron", "neutral", "Test Vein", 2, 0, 20) });

        Assert.Equal(BuildRejection.TerrainMismatch,
            sim.PreviewExtractor("iron", H(5, 0), Faction.Player)!.Rejection);
        Assert.Equal(BuildRejection.TerrainMismatch,
            sim.PreviewExtractor("iron", H(0, 0), Faction.Player)!.Rejection); // no vein here

        ExtractorPreview preview = sim.PreviewExtractor("iron", H(2, 0), Faction.Player)!;
        Assert.True(preview.Legal, preview.Rejection.ToString());
        Assert.True(sim.TryPlaceExtractor("iron", H(2, 0), Faction.Player,
            out Extractor? mine, out BuildRejection rejection), rejection.ToString());
        Assert.NotNull(mine);
        Assert.Equal(20, mine!.RemainingReserve);
        Assert.Equal(140, sim.GetEconomy(Faction.Player).Timber); // 200 - 60

        // One mine per vein.
        Assert.Equal(BuildRejection.OccupiedBySite,
            sim.PreviewExtractor("iron", H(2, 0), Faction.Player)!.Rejection);
    }

    [Fact]
    public void IronMine_ProducesReserveIronAndDeliversItByWagon()
    {
        var sim = TestData.MakeSimulation(
            new[] { new string('G', 12) },
            sites: new[] { new TestSite("iron", "neutral", "Test Vein", 0, 0, 40) });
        Building town = sim.Buildings.Single(b => b.Def.Key == "town");
        Assert.True(sim.TryPlaceExtractor("iron", H(0, 0), Faction.Player, out Extractor? mine, out _));
        for (int i = 0; i < 400 && !mine!.IsComplete; i++) sim.Step();
        Assert.True(mine!.IsComplete);

        Assert.True(sim.TryCreateShipment(
            Faction.Player,
            RouteEndpoint.FromExtractor(mine.Id),
            town.Id,
            1,
            ShipmentPriority.Normal,
            CutPolicy.Detour,
            Array.Empty<Hex>(),
            out _,
            out ShipmentRejection rejection), rejection.ToString());

        for (int i = 0; i < 800 && sim.GetEconomy(Faction.Player).Iron == 0; i++)
            sim.Step();

        Assert.True(sim.GetEconomy(Faction.Player).Iron > 0);
        Assert.True(mine.RemainingReserve < 40);
    }

    [Fact]
    public void IronMine_StopsAtZeroReserveAndRaisesAnEvent()
    {
        var sim = TestData.MakeSimulation(
            new[] { new string('G', 6) },
            sites: new[] { new TestSite("iron", "neutral", "Small Vein", 1, 0, 3) });
        Assert.True(sim.TryPlaceExtractor("iron", H(1, 0), Faction.Player, out Extractor? mine, out _));
        for (int i = 0; i < 500; i++) sim.Step();

        Assert.True(mine!.IsComplete);
        Assert.True(mine.IsDepleted);
        Assert.Equal(0, mine.RemainingReserve);
        Assert.Equal(3, mine.Buffer);
        Assert.Contains(sim.Events, e => e.Kind == SimEventKind.ExtractorDepleted);
    }

    [Fact]
    public void Recruit_IronCostsArePaidAndRefunded()
    {
        var sim = TestData.MakeSimulation(new[] { new string('G', 10) });
        Building town = sim.Buildings.Single();
        FactionEconomy economy = sim.GetEconomy(Faction.Player);
        town.AddFood(400);
        economy.AddTimber(500);
        economy.AddIron(20);

        RecruitPreview preview = sim.PreviewRecruit(town.Id, SquadType.Cavalry, Faction.Player)!;
        Assert.True(preview.Legal);
        Assert.Equal(15, preview.IronCost);

        Assert.True(sim.TryEnqueueRecruit(town.Id, SquadType.Cavalry, Faction.Player, out _));
        Assert.Equal(5, economy.Iron);

        Assert.True(sim.CancelLastRecruit(town.Id, Faction.Player));
        Assert.Equal(20, economy.Iron);

        economy.TrySpendIron(20);
        Assert.Equal(RecruitRejection.NotEnoughIron,
            sim.PreviewRecruit(town.Id, SquadType.Cavalry, Faction.Player)!.Rejection);
    }
}
