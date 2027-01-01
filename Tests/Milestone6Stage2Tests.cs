using BreadAndPowder.Sim;
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Xunit;

namespace BreadAndPowder.Tests;

public sealed class Milestone6Stage2Tests
{
    private static Balance Balance => TestData.Balance;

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

    private static void StepUntil(Simulation sim, Func<bool> condition, int maxTicks = 3000)
    {
        for (int i = 0; i < maxTicks && !condition(); i++)
            sim.Step();
        Assert.True(condition(), "condition was not reached in time");
    }

    // ------------------------------------------------------------ balance

    [Fact]
    public void Balance_LoadsBuildingHealthRecruitingAndCatapults()
    {
        Assert.Equal(600, Balance.Buildings["town"].MaxHealth);
        Assert.Equal(300, Balance.Buildings["warehouse"].MaxHealth);
        Assert.Equal(200, Balance.Buildings["depot"].MaxHealth);
        Assert.Equal(80, Balance.Buildings["camp"].MaxHealth);
        Assert.Equal(40, Balance.Buildings["drop_point"].MaxHealth);
        Assert.Equal(200, Balance.Buildings["siege_workshop"].MaxHealth);

        BuildingDef workshop = Balance.Buildings["siege_workshop"];
        Assert.True(workshop.Buildable);
        Assert.True(workshop.RequiresWarehouse);
        Assert.Equal(200, workshop.TimberCost);
        Assert.Equal(45 * Balance.TicksPerSecond, workshop.BuildTicks);

        Assert.Equal(100, Balance.Recruit.TicksPerSquad);
        Assert.Equal(8, Balance.Recruit.BaseSquadLimit);
        Assert.Equal(2, Balance.Recruit.WarehouseSquadLimitBonus);

        SquadTypeDef catapult = Balance.SquadTypes[SquadType.Catapult];
        Assert.Equal(40, catapult.FoodCost);
        Assert.Equal(120, catapult.TimberCost);
        Assert.Equal(500, catapult.SpeedPermille);
        Assert.Equal(4, catapult.Range);
        Assert.Equal(1, catapult.DamagePerSecond);
        Assert.Equal(20, catapult.BuildingDamagePerSecond);
        Assert.Equal(250, catapult.MaxHealthPermille);
        Assert.Null(catapult.Counters);

        Assert.Equal(250, Balance.Combat.BuildingDamagePermille);
        Assert.Equal(750, Balance.Combat.TownWallDefensePermille);
        Assert.Equal(1, Balance.Combat.TownWallRadius);
    }

    // ------------------------------------------------------------ recruiting

    [Fact]
    public void Recruit_QueuesPayFromTownAndTimberThenSpawnAfterTenSeconds()
    {
        var sim = TestData.MakeSimulation(new[] { new string('G', 20) });
        Building town = sim.Buildings.Single();

        RecruitPreview preview = sim.PreviewRecruit(town.Id, SquadType.Pikeman, Faction.Player)!;
        Assert.True(preview.Legal);
        Assert.Equal(60, preview.FoodCost);
        Assert.Equal(20, preview.TimberCost);
        Assert.Equal(100, preview.Ticks);

        Assert.True(sim.TryEnqueueRecruit(town.Id, SquadType.Pikeman, Faction.Player, out RecruitRejection rejection));
        Assert.Equal(RecruitRejection.None, rejection);
        Assert.Equal(240, town.FoodStock);
        Assert.Equal(180, sim.GetEconomy(Faction.Player).Timber);
        Assert.Single(town.RecruitQueue);

        for (int i = 0; i < 99; i++) sim.Step();
        Assert.Empty(sim.Squads);
        Assert.Single(town.RecruitQueue);

        sim.Step();
        Assert.Single(sim.Squads);
        Assert.Empty(town.RecruitQueue);
        Squad squad = sim.Squads.Single();
        Assert.Equal(SquadType.Pikeman, squad.Type);
        Assert.Equal("Pikemen 1", squad.Name);
        Assert.Equal(1, squad.Position.DistanceTo(town.Position));
        Assert.Contains(sim.Events, e => e.Kind == SimEventKind.RecruitCompleted);
    }

    [Fact]
    public void Recruit_CancelRefundsOnlyTheLastOrder()
    {
        var sim = TestData.MakeSimulation(new[] { new string('G', 20) });
        Building town = sim.Buildings.Single();
        Assert.True(sim.TryEnqueueRecruit(town.Id, SquadType.Pikeman, Faction.Player, out _));
        Assert.True(sim.TryEnqueueRecruit(town.Id, SquadType.Archer, Faction.Player, out _));
        Assert.Equal(2, town.RecruitQueue.Count);
        Assert.Equal(190, town.FoodStock); // 300 - 60 - 50
        Assert.Equal(140, sim.GetEconomy(Faction.Player).Timber); // 200 - 20 - 40

        Assert.True(sim.CancelLastRecruit(town.Id, Faction.Player));
        Assert.Single(town.RecruitQueue);
        Assert.Equal(240, town.FoodStock);
        Assert.Equal(180, sim.GetEconomy(Faction.Player).Timber);
        Assert.Equal(SquadType.Pikeman, town.RecruitQueue[0].Type);

        Assert.True(sim.CancelLastRecruit(town.Id, Faction.Player));
        Assert.Empty(town.RecruitQueue);
        Assert.Equal(300, town.FoodStock);
        Assert.Equal(200, sim.GetEconomy(Faction.Player).Timber);
        Assert.False(sim.CancelLastRecruit(town.Id, Faction.Player));
    }

    [Fact]
    public void Recruit_QueueHonoursTheSquadLimitAndWarehouseBonus()
    {
        var sim = TestData.MakeSimulation(new[] { new string('G', 30) });
        Building town = sim.Buildings.Single();
        town.AddFood(500); // 800 capacity
        sim.GetEconomy(Faction.Player).AddTimber(1000);

        Assert.Equal(8, sim.SquadLimit(Faction.Player));
        for (int i = 0; i < 8; i++)
            Assert.True(sim.TryEnqueueRecruit(town.Id, SquadType.Pikeman, Faction.Player, out _));

        RecruitPreview blocked = sim.PreviewRecruit(town.Id, SquadType.Pikeman, Faction.Player)!;
        Assert.Equal(RecruitRejection.LimitReached, blocked.Rejection);
        Assert.False(sim.TryEnqueueRecruit(town.Id, SquadType.Pikeman, Faction.Player, out RecruitRejection reason));
        Assert.Equal(RecruitRejection.LimitReached, reason);

        Build(sim, "warehouse", H(12, 0));
        Assert.Equal(10, sim.SquadLimit(Faction.Player));
        Assert.Equal(8, sim.SquadCount(Faction.Player));
        Assert.True(sim.TryEnqueueRecruit(town.Id, SquadType.Pikeman, Faction.Player, out _));
        Assert.Equal(9, sim.SquadCount(Faction.Player));
    }

    [Fact]
    public void Recruit_CatapultRequiresACompletedSiegeWorkshop()
    {
        var sim = TestData.MakeSimulation(new[] { new string('G', 30) });
        Building town = sim.Buildings.Single();
        town.AddFood(400);
        sim.GetEconomy(Faction.Player).AddTimber(1000);
        sim.GetEconomy(Faction.Player).AddIron(100);

        Assert.Equal(
            RecruitRejection.RequiresWorkshop,
            sim.PreviewRecruit(town.Id, SquadType.Catapult, Faction.Player)!.Rejection);

        Build(sim, "warehouse", H(12, 0));
        Build(sim, "siege_workshop", H(14, 0));
        RecruitPreview preview = sim.PreviewRecruit(town.Id, SquadType.Catapult, Faction.Player)!;
        Assert.True(preview.Legal);
        Assert.True(sim.TryEnqueueRecruit(town.Id, SquadType.Catapult, Faction.Player, out _));

        for (int i = 0; i < 100; i++) sim.Step();
        Squad catapult = sim.Squads.Single(s => s.Type == SquadType.Catapult);
        Assert.Equal(250, catapult.MaxHealthPermille);
        Assert.Equal(25, catapult.HealthPermille / 10);
    }

    [Fact]
    public void Recruit_RallyPointSendsNewSquadsThere()
    {
        var sim = TestData.MakeSimulation(new[] { new string('G', 20) });
        Building town = sim.Buildings.Single();
        Assert.True(sim.SetRallyPoint(town.Id, H(5, 0), Faction.Player));
        Assert.Equal(H(5, 0), town.RallyPoint);

        Assert.True(sim.TryEnqueueRecruit(town.Id, SquadType.Pikeman, Faction.Player, out _));
        for (int i = 0; i < 100; i++) sim.Step();

        Squad squad = sim.Squads.Single();
        Assert.True(squad.IsMoving);
        Assert.Equal(H(5, 0), squad.Path[^1]);

        Assert.False(sim.SetRallyPoint(town.Id, new Hex(999, 999), Faction.Player));
        Assert.False(sim.SetRallyPoint(town.Id, town.Position, Faction.Player)); // town site/building
        Assert.True(sim.SetRallyPoint(town.Id, null, Faction.Player));
        Assert.Null(town.RallyPoint);
    }

    [Fact]
    public void Balance_RejectsInvalidStageTwoNumbers()
    {
        JsonObject badRecruit = JsonNode.Parse(TestData.ReadFile("balance.json"))!.AsObject();
        badRecruit["recruit"]!["secondsPerSquad"] = 0;
        Assert.Throws<InvalidDataException>(() => Balance.LoadFromJson(badRecruit.ToJsonString()));

        JsonObject badHealth = JsonNode.Parse(TestData.ReadFile("balance.json"))!.AsObject();
        badHealth["buildings"]![0]!["maxHealth"] = 0;
        Assert.Throws<InvalidDataException>(() => Balance.LoadFromJson(badHealth.ToJsonString()));
    }

    [Fact]
    public void Toolbar_WorkshopNeedsWarehouseAndTimber()
    {
        var sim = TestData.MakeSimulation(new[] { new string('G', 30) });
        sim.GetEconomy(Faction.Player).AddTimber(1000);

        ToolAvailability locked = BuildToolRules.Check(sim, Faction.Player, BuildTool.SiegeWorkshop);
        Assert.False(locked.Available);
        Assert.Equal("Requires a completed Warehouse", locked.Reason);

        Build(sim, "warehouse", H(10, 0));
        Assert.True(BuildToolRules.Check(sim, Faction.Player, BuildTool.SiegeWorkshop).Available);
    }

    [Fact]
    public void Siege_RecruitingAndBombardmentAreDeterministic()
    {
        static (int TownFood, int SquadHealth, Hex SquadPosition) Run()
        {
            var sim = TestData.MakeSimulation(
                new[] { new string('G', 20) },
                typedSquads: new[] { ("Cat", 3, 0, "catapult") },
                sites: new[] { new TestSite("town", "enemy", "Enemy Town", 5, 0) });
            Building town = sim.Buildings.Single(b => b.Owner == Faction.Player);
            Assert.True(sim.TryEnqueueRecruit(town.Id, SquadType.Pikeman, Faction.Player, out _));
            for (int i = 0; i < 150; i++) sim.Step();
            Squad catapult = sim.Squads.Single(s => s.Type == SquadType.Catapult);
            Building enemyTown = sim.Buildings.Single(b => b.Owner == Faction.Enemy);
            return (town.FoodStock, enemyTown.Health, catapult.Position);
        }

        Assert.Equal(Run(), Run());
    }

    // ------------------------------------------------------------ siege

    [Fact]
    public void Siege_WorkshopRequiresACompletedWarehouse()
    {
        var sim = TestData.MakeSimulation(new[] { new string('G', 30) });
        Assert.Equal(
            BuildRejection.RequiresWarehouse,
            sim.PreviewBuilding("siege_workshop", H(5, 0), Faction.Player)!.Rejection);

        sim.GetEconomy(Faction.Player).AddTimber(1000);
        Build(sim, "warehouse", H(10, 0));
        BuildPreview preview = sim.PreviewBuilding("siege_workshop", H(5, 0), Faction.Player)!;
        Assert.True(preview.Legal);
        Assert.Equal(200, preview.TimberCost);
        Assert.Equal(45 * Balance.TicksPerSecond, preview.BuildTicks);

        int before = sim.GetEconomy(Faction.Player).Timber;
        Assert.True(sim.TryPlaceBuilding("siege_workshop", H(5, 0), Faction.Player, out Building? workshop, out _));
        Assert.Equal(before - 200, sim.GetEconomy(Faction.Player).Timber);
        Assert.Equal(200, workshop!.MaxHealth);
    }

    [Fact]
    public void Siege_MeleeDealsAQuarterDamageAndArchersCannotHitAtRange()
    {
        var sim = TestData.MakeSimulation(
            new[] { new string('G', 20) },
            typedSquads: new[] { ("Pike", 4, 0, "pikeman") },
            sites: new[] { new TestSite("town", "enemy", "Enemy Town", 5, 0) });
        Building town = sim.Buildings.Single(b => b.Def.Key == "town" && b.Owner == Faction.Enemy);

        sim.Step();
        Assert.Single(sim.BuildingStrikesThisTick);
        Assert.Equal(CombatAttackKind.Melee, sim.BuildingStrikesThisTick[0].Kind);
        // 4 HP/s * 25% * 1.2 supplied = 1.2 HP/s, paid every 15 ticks (1.8 HP/hit).
        Assert.InRange(sim.BuildingStrikesThisTick[0].DamageMilliHp, 1500, 2100);

        var archerSim = TestData.MakeSimulation(
            new[] { new string('G', 20) },
            typedSquads: new[] { ("Bow", 3, 0, "archer") },
            sites: new[] { new TestSite("town", "enemy", "Enemy Town", 5, 0) });
        archerSim.Step();
        Assert.Empty(archerSim.BuildingStrikesThisTick); // distance 2, archers only melee buildings
    }

    [Fact]
    public void Siege_CatapultBombardsBuildingsAndDealsOneDamageToSquads()
    {
        var sim = TestData.MakeSimulation(
            new[] { new string('G', 20) },
            typedSquads: new[] { ("Cat", 3, 0, "catapult") },
            typedEnemySquads: new[] { ("Target", 8, 0, "pikeman") },
            sites: new[] { new TestSite("town", "enemy", "Enemy Town", 5, 0) });
        Building town = sim.Buildings.Single(b => b.Def.Key == "town" && b.Owner == Faction.Enemy);
        Squad catapult = sim.Squads.Single(s => s.Type == SquadType.Catapult);
        Squad target = sim.Squads.Single(s => s.Name == "Target");

        sim.Step();
        BuildingStrike strike = sim.BuildingStrikesThisTick.Single();
        Assert.Equal(CombatAttackKind.Catapult, strike.Kind);
        // 20 HP/s * 1.2 supplied = 24 HP/s, paid every 15 ticks (36 HP/hit).
        Assert.InRange(strike.DamageMilliHp, 31500, 40500);
        Assert.Equal(catapult.Id, strike.AttackerId);

        // No counter applies; catapult hits squads for 1 HP/s (1.5 HP/hit).
        int damage = sim.PreviewDamageMilli(catapult.Id, target.Id, out _);
        Assert.InRange(damage, 15000, 18000);
    }

    [Fact]
    public void Siege_TownWallsReduceDamageForNearbyDefenders()
    {
        // Town at (5,1). Target adjacent in one sim, far away in the other.
        string[] rows = { new string('G', 6), new string('G', 6) };
        var near = TestData.MakeSimulation(
            rows,
            typedSquads: new[] { ("Defender", 4, 1, "archer") },
            typedEnemySquads: new[] { ("Attacker", 2, 1, "archer") });
        int nearDamage = near.PreviewDamageMilli(
            near.Squads.Single(s => s.Owner == Faction.Enemy).Id,
            near.Squads.Single(s => s.Owner == Faction.Player).Id,
            out _);

        var far = TestData.MakeSimulation(
            rows,
            typedSquads: new[] { ("Defender", 0, 0, "archer") },
            typedEnemySquads: new[] { ("Attacker", 2, 0, "archer") });
        int farDamage = far.PreviewDamageMilli(
            far.Squads.Single(s => s.Owner == Faction.Enemy).Id,
            far.Squads.Single(s => s.Owner == Faction.Player).Id,
            out _);

        Assert.Equal(farDamage * 750 / 1000, nearDamage);
    }

    [Fact]
    public void Siege_DestroyingABuildingRemovesItAndClearsOrders()
    {
        var sim = TestData.MakeSimulation(
            new[] { new string('G', 20) },
            typedSquads: new[] { ("Cat", 3, 0, "catapult") },
            sites: new[] { new TestSite("town", "enemy", "Enemy Town", 5, 0) });
        Building town = sim.Buildings.Single(b => b.Def.Key == "town" && b.Owner == Faction.Enemy);
        Squad catapult = sim.Squads.Single();

        Assert.True(sim.IssueBuildingAttackOrder(new[] { catapult.Id }, town.Id, Faction.Player));
        Assert.Equal(town.Id, catapult.FocusBuildingId);
        town.ApplyDamage(599000); // 1 HP left

        StepUntil(sim, () => sim.GetBuilding(town.Id) is null, 200);

        Assert.Null(sim.GetBuilding(town.Id));
        Assert.Null(sim.BuildingAt(H(5, 0)));
        Assert.Equal(0, catapult.FocusBuildingId);
        Assert.Contains(sim.Events, e => e.Kind == SimEventKind.BuildingDestroyed);
    }

    [Fact]
    public void Siege_CatapultRoutsAtQuarterOfItsOwnMaxHealth()
    {
        var sim = TestData.MakeSimulation(
            new[] { new string('G', 20) },
            typedSquads: new[] { ("Cat", 3, 0, "catapult") },
            typedEnemySquads: new[] { ("Pike", 4, 0, "pikeman") });
        Squad catapult = sim.Squads.Single(s => s.Type == SquadType.Catapult);

        catapult.SetHealth(200); // 20 of 25 HP: hurt, but above the 25% rout line
        sim.Step();
        Assert.False(catapult.IsRouting);

        catapult.SetHealth(50); // 5 HP: below a quarter of 25 HP
        sim.Step();
        Assert.True(catapult.IsRouting);
    }

    [Fact]
    public void Siege_IncompleteBuildingsAreInvulnerable()
    {
        var sim = TestData.MakeSimulation(new[] { new string('G', 20) });
        Assert.True(sim.TryPlaceBuilding("warehouse", H(5, 0), Faction.Player, out Building? warehouse, out _));
        Assert.False(warehouse!.IsComplete);
        Assert.Equal(0, warehouse.ApplyDamage(100000));
        Assert.Equal(warehouse.MaxHealth, warehouse.Health);
    }
}
