using System.Text.Json;

namespace BreadAndPowder.Sim;

public sealed partial class Balance
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static Balance LoadFromJson(string json)
    {
        BalanceFileDto dto;
        try
        {
            dto = JsonSerializer.Deserialize<BalanceFileDto>(json, JsonOptions)
                  ?? throw new InvalidDataException("balance.json: file is empty.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"balance.json: invalid JSON ({ex.Message})", ex);
        }

        Require(dto.SchemaVersion == 1, "unsupported schemaVersion (expected 1).");
        Require(dto.CostScale > 0, "costScale must be positive.");
        Require(dto.Simulation.TicksPerSecond is >= 1 and <= 100,
            "simulation.ticksPerSecond must be between 1 and 100.");

        int ticksPerSecond = dto.Simulation.TicksPerSecond;

        var terrain = new Dictionary<char, TerrainDef>();
        foreach (TerrainDto t in dto.Terrain)
        {
            Require(t.Code.Length == 1, $"terrain code '{t.Code}' must be one character.");
            char code = t.Code[0];
            Require(!terrain.ContainsKey(code), $"duplicate terrain code '{code}'.");
            Require(!string.IsNullOrWhiteSpace(t.Name), $"terrain '{code}' needs a name.");
            Require(t.MoveCost > 0, $"terrain '{code}' moveCost must be positive.");
            Require(t.SupplyCost > 0, $"terrain '{code}' supplyCost must be positive.");
            Require(t.DefensePermille is >= -1000 and <= 900,
                $"terrain '{code}' defensePermille must be between -1000 and 900.");
            terrain.Add(code, new TerrainDef(
                code, t.Name, t.MoveCost, t.SupplyCost, t.Passable, t.DefensePermille));
        }

        foreach (char required in new[] { 'G', 'F', 'H', 'M', 'S', '~' })
            Require(terrain.ContainsKey(required), $"terrain '{required}' is required.");

        // ---------------------------------------------------------------- road
        RoadDto rd = dto.Road ?? new RoadDto();
        Require(rd.SupplyCost > 0, "road.supplyCost must be positive.");
        Require(rd.BridgeCost > 0, "road.bridgeCost must be positive.");
        Require(rd.BuildSecondsPerSegment > 0, "road.buildSecondsPerSegment must be positive.");
        Require(rd.RepairSecondsPerSegment > 0, "road.repairSecondsPerSegment must be positive.");
        Require(rd.RepairCostPermille is >= 0 and <= 1000,
            "road.repairCostPermille must be between 0 and 1000.");
        Require(rd.SabotageSeconds > 0, "road.sabotageSeconds must be positive.");
        Require(rd.BridgeSabotageSeconds > 0, "road.bridgeSabotageSeconds must be positive.");
        Require(rd.GuardRadius >= 0, "road.guardRadius must not be negative.");
        Require(rd.SquadSpeedBonusPermille >= 0,
            "road.squadSpeedBonusPermille must not be negative.");

        var roadCosts = new Dictionary<char, int>();
        foreach ((string key, int value) in rd.TerrainCosts)
        {
            Require(key.Length == 1, $"road.terrainCosts key '{key}' must be one character.");
            char code = key[0];
            Require(terrain.TryGetValue(code, out TerrainDef? terrainDef) && terrainDef.Passable,
                $"road.terrainCosts has unknown or impassable terrain '{key}'.");
            Require(value > 0, $"road.terrainCosts['{key}'] must be positive.");
            roadCosts[code] = value;
        }
        foreach (TerrainDef t in terrain.Values)
        {
            if (t.Passable)
                Require(roadCosts.ContainsKey(t.Code),
                    $"road.terrainCosts needs a cost for passable terrain '{t.Code}'.");
        }

        foreach (string key in new[] { "G", "F", "H", "S", "M" })
        {
            if (!roadCosts.ContainsKey(key[0]))
                throw new InvalidDataException($"balance.json: road.terrainCosts['{key}'] is required.");
        }

        var road = new RoadRules(
            rd.SupplyCost,
            roadCosts,
            rd.BridgeCost,
            (int)((long)rd.BuildSecondsPerSegment * ticksPerSecond),
            (int)((long)rd.RepairSecondsPerSegment * ticksPerSecond),
            rd.RepairCostPermille,
            (int)((long)rd.SabotageSeconds * ticksPerSecond),
            (int)((long)rd.BridgeSabotageSeconds * ticksPerSecond),
            rd.GuardRadius,
            rd.SquadSpeedBonusPermille);

        // ----------------------------------------------------------- buildings
        var buildings = new Dictionary<string, BuildingDef>(StringComparer.Ordinal);
        var buildableBuildings = new List<BuildingDef>();
        foreach (BuildingDto b in dto.Buildings)
        {
            string key = (b.Key ?? string.Empty).Trim().ToLowerInvariant();
            Require(key.Length > 0, "building key must not be empty.");
            Require(!buildings.ContainsKey(key), $"duplicate building key '{key}'.");
            Require(b.Letter.Length == 1, $"building '{key}' letter must be one character.");
            Require(!string.IsNullOrWhiteSpace(b.Name), $"building '{key}' needs a name.");
            Require(b.Reach >= 0, $"building '{key}' reach must not be negative.");
            Require(b.FoodStock >= 0, $"building '{key}' foodStock must not be negative.");
            Require(b.WastePermille is >= 0 and <= 1000,
                $"building '{key}' wastePermille must be between 0 and 1000.");
            Require(b.MaxHealth > 0, $"building '{key}' maxHealth must be positive.");
            Require(b.TimberCost >= 0, $"building '{key}' timberCost must not be negative.");
            Require(b.BuildTimeSeconds >= 0, $"building '{key}' buildTimeSeconds must not be negative.");
            Require((long)ticksPerSecond * b.BuildTimeSeconds <= int.MaxValue,
                $"building '{key}' build time is too large.");

            string? upgradesTo = string.IsNullOrWhiteSpace(b.UpgradesTo)
                ? null
                : b.UpgradesTo.Trim().ToLowerInvariant();

            var def = new BuildingDef(
                key,
                b.Letter[0],
                b.Name,
                b.Reach,
                b.FoodStock,
                b.WastePermille,
                b.TimberCost,
                ticksPerSecond * b.BuildTimeSeconds,
                b.Starting,
                b.Buildable,
                upgradesTo,
                b.MaxHealth,
                b.RequiresWarehouse);

            buildings.Add(key, def);
            if (def.Buildable) buildableBuildings.Add(def);
        }

        Require(buildings.Count > 0, "at least one building is required.");
        Require(buildings.Values.Any(b => b.IsStarting), "at least one starting building is required.");

        foreach (BuildingDef b in buildings.Values)
        {
            var visited = new HashSet<string>(StringComparer.Ordinal);
            string? target = b.UpgradesTo;
            while (target is not null)
            {
                Require(buildings.ContainsKey(target),
                    $"building '{b.Key}' upgrades to unknown building '{target}'.");
                Require(visited.Add(target), $"upgrade cycle involving '{b.Key}'.");
                target = buildings[target].UpgradesTo;
            }
        }

        // ----------------------------------------------------------- extractors
        var extractors = new Dictionary<string, ExtractorDef>(StringComparer.Ordinal);
        foreach (ExtractorDto e in dto.Extractors)
        {
            string key = (e.Key ?? string.Empty).Trim().ToLowerInvariant();
            Require(key.Length > 0, "extractor key must not be empty.");
            Require(!extractors.ContainsKey(key), $"duplicate extractor key '{key}'.");
            Require(e.Letter.Length == 1, $"extractor '{key}' letter must be one character.");
            Require(!string.IsNullOrWhiteSpace(e.Name), $"extractor '{key}' needs a name.");
            Require(e.ProductionPerMinute > 0, $"extractor '{key}' productionPerMinute must be positive.");
            Require(e.BufferCapacity > 0, $"extractor '{key}' bufferCapacity must be positive.");
            Require(e.StartingBuffer >= 0 && e.StartingBuffer <= e.BufferCapacity,
                $"extractor '{key}' startingBuffer must be between 0 and bufferCapacity.");
            Require(e.TimberCost >= 0, $"extractor '{key}' timberCost must not be negative.");
            Require(e.BuildTimeSeconds >= 0,
                $"extractor '{key}' buildTimeSeconds must not be negative.");
            Require(e.Reserve >= -1, $"extractor '{key}' reserve must be -1 or positive.");

            ResourceType resource = e.Resource.Trim().ToLowerInvariant() switch
            {
                "food" => ResourceType.Food,
                "timber" => ResourceType.Timber,
                "iron" => ResourceType.Iron,
                _ => throw new InvalidDataException(
                    $"balance.json: extractor '{key}' has unknown resource '{e.Resource}'."),
            };

            extractors.Add(key, new ExtractorDef(
                key,
                e.Letter[0],
                e.Name,
                resource,
                e.ProductionPerMinute,
                e.BufferCapacity,
                e.StartingBuffer,
                e.TimberCost,
                (int)((long)e.BuildTimeSeconds * ticksPerSecond),
                e.Reserve));
        }

        Require(extractors.ContainsKey("farm"), "extractor 'farm' is required.");
        Require(extractors.ContainsKey("lumber"), "extractor 'lumber' is required.");

        // -------------------------------------------------------------- squads
        SquadDto sq = dto.Squads;
        Require(sq.EatFoodEveryTicks > 0, "squads.eatFoodEveryTicks must be positive.");
        Require(sq.CarriedFood >= 0, "squads.carriedFood must not be negative.");
        Require(sq.SpeedPermillePerSecond > 0, "squads.speedPermillePerSecond must be positive.");
        Require(sq.SuppliedSpeedBonusPermille >= 0, "squads.suppliedSpeedBonusPermille must not be negative.");
        Require(sq.HungrySpeedPenaltyPermille is >= 0 and <= 1000,
            "squads.hungrySpeedPenaltyPermille must be between 0 and 1000.");
        Require(sq.HungryTicks >= 0, "squads.hungryTicks must not be negative.");
        Require(sq.StarveDamagePermille >= 0, "squads.starveDamagePermille must not be negative.");
        Require(sq.StarveDamageEveryTicks > 0, "squads.starveDamageEveryTicks must be positive.");
        Require(sq.MaxHealthPermille > 0, "squads.maxHealthPermille must be positive.");

        // ----------------------------------------------------------- logistics
        LogisticsDto lg = dto.Logistics ?? new LogisticsDto();
        Require(lg.WagonCapacity > 0, "logistics.wagonCapacity must be positive.");
        Require(lg.WagonRoadSpeedPermillePerSecond > 0,
            "logistics.wagonRoadSpeedPermillePerSecond must be positive.");
        Require(lg.WagonOffroadSpeedPermillePerSecond > 0,
            "logistics.wagonOffroadSpeedPermillePerSecond must be positive.");
        Require(lg.LoadSeconds >= 0, "logistics.loadSeconds must not be negative.");
        Require(lg.UnloadSeconds >= 0, "logistics.unloadSeconds must not be negative.");
        Require(lg.DropOffFood >= 0, "logistics.dropOffFood must not be negative.");
        Require(lg.DropOffTimber >= 0, "logistics.dropOffTimber must not be negative.");
        Require(lg.DropOffLossPermille is >= 0 and <= 1000,
            "logistics.dropOffLossPermille must be between 0 and 1000.");
        Require(lg.DropOffWaitSeconds >= 0, "logistics.dropOffWaitSeconds must not be negative.");
        Require(lg.LootFoodPerTick > 0, "logistics.lootFoodPerTick must be positive.");
        Require(lg.DropWagonCapacity > 0, "logistics.dropWagonCapacity must be positive.");
        Require(lg.DropWagonCapacity >= lg.DropOffFood + lg.DropOffTimber,
            "logistics.dropWagonCapacity must fit the drop food and timber load.");
        Require(lg.DropAcceptRadius >= 0, "logistics.dropAcceptRadius must not be negative.");
        Require(lg.CampBuildRadius >= 0, "logistics.campBuildRadius must not be negative.");

        // ------------------------------------------------------------- economy
        EconomyDto ec = dto.Economy ?? new EconomyDto();
        Require(ec.StartingTimber >= 0, "economy.startingTimber must not be negative.");
        Require(ec.TownStartingFood >= 0, "economy.townStartingFood must not be negative.");

        // -------------------------------------------------------------- routes
        RoutesDto rt = dto.Routes ?? new RoutesDto();
        Require(rt.WagonPool >= 1, "routes.wagonPool must be at least 1.");
        Require(rt.WagonsPerWarehouse >= 0, "routes.wagonsPerWarehouse must not be negative.");
        Require(rt.ExtraWagonTimberCost >= 0, "routes.extraWagonTimberCost must not be negative.");
        Require(rt.WagonRespawnSeconds >= 0, "routes.wagonRespawnSeconds must not be negative.");
        Require(rt.MinWagonsPerRoute >= 1, "routes.minWagonsPerRoute must be at least 1.");
        Require(rt.MaxWagonsPerRoute >= rt.MinWagonsPerRoute,
            "routes.maxWagonsPerRoute must not be below routes.minWagonsPerRoute.");
        Require(rt.PathCacheSize >= 1, "routes.pathCacheSize must be at least 1.");
        Require(rt.ShipmentRouteUpdatesPerTick >= 1,
            "routes.shipmentRouteUpdatesPerTick must be at least 1.");

        // -------------------------------------------------------------- alerts
        AlertDto al = dto.Alerts ?? new AlertDto();
        Require(al.StockLowPermille is > 0 and <= 1000,
            "alerts.stockLowPermille must be between 1 and 1000.");
        Require(al.StockRearmPermille > al.StockLowPermille && al.StockRearmPermille <= 1000,
            "alerts.stockRearmPermille must be above stockLowPermille and at most 1000.");

        // -------------------------------------------------------------- supply
        SupplyDto sp = dto.Supply ?? new SupplyDto();
        Require(sp.FieldBandPermille is > 0 and <= 500,
            "supply.fieldBandPermille must be between 1 and 500.");
        Require(sp.ReachScalePermille is >= 50 and <= 3000,
            "supply.reachScalePermille must be between 50 and 3000.");
        Require(sp.ReleaseBands is >= 0 and <= 20,
            "supply.releaseBands must be between 0 and 20.");

        // --------------------------------------------------------------- clock
        ClockDto ck = dto.Clock ?? new ClockDto();
        Require(ck.SpeedMultipliers.Count > 0, "clock.speedMultipliers needs at least one value.");
        var speedMultipliers = new List<int>(ck.SpeedMultipliers.Count);
        foreach (int multiplier in ck.SpeedMultipliers)
        {
            Require(multiplier is >= 1 and <= 20,
                "clock.speedMultipliers values must be between 1 and 20.");
            speedMultipliers.Add(multiplier);
        }
        Require(ck.MaxCatchUpSteps >= 1, "clock.maxCatchUpSteps must be positive.");

        // ---------------------------------------------------------------- view
        ViewDto vw = dto.View ?? new ViewDto();
        Require(vw.CameraFitPaddingPermille is >= 500 and <= 1000,
            "view.cameraFitPaddingPermille must be between 500 and 1000.");
        Require(vw.TerrainLettersAtZoomPermille >= 100,
            "view.terrainLettersAtZoomPermille must be at least 100.");
        Require(vw.SharedHexSpread >= 0, "view.sharedHexSpread must not be negative.");
        Require(vw.UnfocusedRouteAlphaPermille is >= 0 and <= 1000,
            "view.unfocusedRouteAlphaPermille must be between 0 and 1000.");
        Require(vw.FocusedRouteAlphaPermille is >= 0 and <= 1000,
            "view.focusedRouteAlphaPermille must be between 0 and 1000.");
        Require(vw.UnfocusedRoadAlphaPermille is >= 0 and <= 1000,
            "view.unfocusedRoadAlphaPermille must be between 0 and 1000.");
        Require(vw.FocusedRoadAlphaPermille is >= 0 and <= 1000,
            "view.focusedRoadAlphaPermille must be between 0 and 1000.");
        Require(vw.UnfocusedRoadWidthPermille is >= 100 and <= 2000,
            "view.unfocusedRoadWidthPermille must be between 100 and 2000.");
        Require(vw.FocusedRoadWidthPermille is >= 100 and <= 2000,
            "view.focusedRoadWidthPermille must be between 100 and 2000.");
        Require(vw.LostHexMarkAlphaPermille is >= 0 and <= 1000,
            "view.lostHexMarkAlphaPermille must be between 0 and 1000.");
        Require(vw.AutoSlowSeconds is >= 0 and <= 30,
            "view.autoSlowSeconds must be between 0 and 30.");

        // --------------------------------------------------------------- combat
        CombatDto cb = dto.Combat ?? new CombatDto();
        Require(cb.DamagePerSecond > 0, "combat.damagePerSecond must be positive.");
        Require(cb.DamageVariancePermille is >= 0 and <= 500,
            "combat.damageVariancePermille must be between 0 and 500.");
        Require(cb.CounterDamagePermille >= 1000,
            "combat.counterDamagePermille must be at least 1000.");
        Require(cb.CounteredDamagePermille is >= 100 and <= 1000,
            "combat.counteredDamagePermille must be between 100 and 1000.");
        Require(cb.SuppliedDamagePermille >= 1000,
            "combat.suppliedDamagePermille must be at least 1000.");
        Require(cb.SuppliedDefensePermille is >= 100 and <= 1000,
            "combat.suppliedDefensePermille must be between 100 and 1000.");
        Require(cb.HungryDamagePermille is >= 0 and <= 1000,
            "combat.hungryDamagePermille must be between 0 and 1000.");
        Require(cb.StarvingDamagePermille is >= 0 and <= 1000,
            "combat.starvingDamagePermille must be between 0 and 1000.");
        Require(cb.RoutHealthPermille is >= 100 and <= 900,
            "combat.routHealthPermille must be between 100 and 900.");
        Require(cb.ChargeDamagePermille >= 1000 && cb.ChargeDamagePermille <= 10000,
            "combat.chargeDamagePermille must be between 1000 and 10000.");
        Require(cb.ChargeMinHexes is >= 1 and <= 1000,
            "combat.chargeMinHexes must be between 1 and 1000.");
        Require(cb.ChargeCooldownSeconds is >= 0 and <= 120,
            "combat.chargeCooldownSeconds must be between 0 and 120.");
        Require(cb.BraceStillSeconds is >= 0 and <= 600,
            "combat.braceStillSeconds must be between 0 and 600.");
        Require(cb.BraceDamagePermille >= 1000 && cb.BraceDamagePermille <= 10000,
            "combat.braceDamagePermille must be between 1000 and 10000.");
        Require(cb.VolleySlowPermille is >= 0 and <= 1000,
            "combat.volleySlowPermille must be between 0 and 1000.");
        Require(cb.VolleySlowSeconds is >= 0 and <= 30,
            "combat.volleySlowSeconds must be between 0 and 30.");
        Require(cb.RetreatSpeedPermille is >= 1000 and <= 3000,
            "combat.retreatSpeedPermille must be between 1000 and 3000.");
        Require(cb.RetreatDamageTakenPermille is >= 100 and <= 2000,
            "combat.retreatDamageTakenPermille must be between 100 and 2000.");
        Require(cb.MoveOutOfMeleeSeconds >= 0 && cb.MoveOutOfMeleeSeconds <= 30,
            "combat.moveOutOfMeleeSeconds must be between 0 and 30.");
        Require(cb.MoveOutOfMeleeDamageTakenPermille is >= 100 and <= 2000,
            "combat.moveOutOfMeleeDamageTakenPermille must be between 100 and 2000.");
        Require(cb.AttackIntervalTicks is >= 1 and <= 100,
            "combat.attackIntervalTicks must be between 1 and 100.");
        Require(cb.ArcherStillTicksBeforeShot is >= 0 and <= 100,
            "combat.archerStillTicksBeforeShot must be between 0 and 100.");
        Require(cb.RoutFleeRadius is >= 1 and <= 20,
            "combat.routFleeRadius must be between 1 and 20.");
        Require(cb.RegenPerSecond >= 0, "combat.regenPerSecond must not be negative.");
        Require(cb.OutOfCombatSeconds >= 0, "combat.outOfCombatSeconds must not be negative.");
        Require(cb.BattleRadius is >= 1 and <= 6,
            "combat.battleRadius must be between 1 and 6.");
        Require(cb.BattleLingerSeconds is >= 0 and <= 60,
            "combat.battleLingerSeconds must be between 0 and 60.");
        Require(cb.BuildingDamagePermille is >= 0 and <= 1000,
            "combat.buildingDamagePermille must be between 0 and 1000.");
        Require(cb.TownWallDefensePermille is >= 100 and <= 1000,
            "combat.townWallDefensePermille must be between 100 and 1000.");
        Require(cb.TownWallRadius >= 0, "combat.townWallRadius must not be negative.");

        var combat = new CombatRules(
            cb.DamagePerSecond,
            cb.DamageVariancePermille,
            cb.CounterDamagePermille,
            cb.CounteredDamagePermille,
            cb.SuppliedDamagePermille,
            cb.SuppliedDefensePermille,
            cb.HungryDamagePermille,
            cb.StarvingDamagePermille,
            cb.RoutHealthPermille,
            cb.ChargeDamagePermille,
            cb.ChargeMinHexes,
            (int)((long)cb.ChargeCooldownSeconds * ticksPerSecond),
            (int)((long)cb.BraceStillSeconds * ticksPerSecond),
            cb.BraceDamagePermille,
            cb.VolleySlowPermille,
            (int)((long)cb.VolleySlowSeconds * ticksPerSecond),
            cb.RetreatSpeedPermille,
            cb.RetreatDamageTakenPermille,
            Math.Max(0, (int)((long)cb.MoveOutOfMeleeSeconds * ticksPerSecond)),
            cb.MoveOutOfMeleeDamageTakenPermille,
            cb.AttackIntervalTicks,
            cb.ArcherStillTicksBeforeShot,
            cb.RoutFleeRadius,
            cb.RegenPerSecond,
            (int)((long)cb.OutOfCombatSeconds * ticksPerSecond),
            cb.BattleRadius,
            (int)((long)cb.BattleLingerSeconds * ticksPerSecond),
            cb.BuildingDamagePermille,
            cb.TownWallDefensePermille,
            cb.TownWallRadius);

        // -------------------------------------------------------------- recruit
        RecruitDto rc = dto.Recruit ?? new RecruitDto();
        Require(rc.SecondsPerSquad > 0, "recruit.secondsPerSquad must be positive.");
        Require(rc.BaseSquadLimit > 0, "recruit.baseSquadLimit must be positive.");
        Require(rc.WarehouseSquadLimitBonus >= 0,
            "recruit.warehouseSquadLimitBonus must not be negative.");
        var recruit = new RecruitRules(
            (int)((long)rc.SecondsPerSquad * ticksPerSecond),
            rc.BaseSquadLimit,
            rc.WarehouseSquadLimitBonus);

        // ---------------------------------------------------------- squad types
        var squadTypes = new Dictionary<SquadType, SquadTypeDef>();
        foreach (SquadTypeDto st in dto.SquadTypes ?? new List<SquadTypeDto>())
        {
            SquadType type = (st.Key ?? string.Empty).Trim().ToLowerInvariant() switch
            {
                "pikeman" or "pikemen" => SquadType.Pikeman,
                "cavalry" => SquadType.Cavalry,
                "archer" or "archers" => SquadType.Archer,
                "catapult" or "catapults" => SquadType.Catapult,
                _ => throw new InvalidDataException(
                    $"balance.json: unknown squad type '{st.Key}'."),
            };
            Require(!squadTypes.ContainsKey(type),
                $"balance.json: duplicate squad type '{st.Key}'.");
            Require(!string.IsNullOrWhiteSpace(st.Name), $"squadTypes[{st.Key}] needs a name.");
            Require(st.FoodCost >= 0 && st.TimberCost >= 0 && st.IronCost >= 0,
                $"squadTypes[{st.Key}] costs must not be negative.");
            Require(st.SpeedPermille > 0,
                $"squadTypes[{st.Key}].speedPermille must be positive.");
            Require(st.MealSize is >= 1 and <= 5,
                $"squadTypes[{st.Key}].mealSize must be between 1 and 5.");
            Require(st.Range is >= 1 and <= 5,
                $"squadTypes[{st.Key}].range must be between 1 and 5.");
            Require(st.MeleeDamagePermille is >= 100 and <= 1000,
                $"squadTypes[{st.Key}].meleeDamagePermille must be between 100 and 1000.");
            Require(st.DamagePerSecond >= 0,
                $"squadTypes[{st.Key}].damagePerSecond must not be negative.");
            Require(st.BuildingDamagePerSecond >= 0,
                $"squadTypes[{st.Key}].buildingDamagePerSecond must not be negative.");
            Require(st.MaxHealthPermille > 0,
                $"squadTypes[{st.Key}].maxHealthPermille must be positive.");
            Require(!squadTypes.ContainsKey(type), $"duplicate squad type '{st.Key}'.");

            SquadType? counters = st.Counters is null
                ? null
                : ParseSquadType(st.Counters, $"squadTypes[{st.Key}].counters");
            Require(counters != type, $"squadTypes[{st.Key}] cannot counter itself.");

            char? favoredTerrain = null;
            if (!string.IsNullOrWhiteSpace(st.FavoredTerrain))
            {
                string code = st.FavoredTerrain.Trim();
                Require(code.Length == 1,
                    $"squadTypes[{st.Key}].favoredTerrain must be one terrain code.");
                char c = char.ToUpperInvariant(code[0]);
                Require(terrain.ContainsKey(c),
                    $"squadTypes[{st.Key}].favoredTerrain '{code}' is not a terrain code.");
                favoredTerrain = c;
            }
            Require(st.FavoredTerrainDamagePermille is >= 1000 and <= 3000,
                $"squadTypes[{st.Key}].favoredTerrainDamagePermille must be between 1000 and 3000.");

            squadTypes[type] = new SquadTypeDef(
                type,
                (st.Key ?? type.ToString()).Trim().ToLowerInvariant(),
                st.Name.Trim(),
                st.FoodCost,
                st.TimberCost,
                st.IronCost,
                st.SpeedPermille,
                st.MealSize,
                st.Range,
                st.MeleeDamagePermille,
                st.DamagePerSecond,
                st.BuildingDamagePerSecond,
                st.MaxHealthPermille,
                favoredTerrain,
                st.FavoredTerrainDamagePermille,
                counters);
        }

        Require(squadTypes.ContainsKey(SquadType.Pikeman) &&
                squadTypes.ContainsKey(SquadType.Cavalry) &&
                squadTypes.ContainsKey(SquadType.Archer),
            "balance.json: squadTypes needs pikeman, cavalry and archer.");
        Require(squadTypes.ContainsKey(SquadType.Catapult),
            "balance.json: squadTypes needs catapult for siege.");
        foreach (SquadTypeDef def in squadTypes.Values)
        {
            if (def.Type == SquadType.Catapult) continue;
            Require(def.Counters is not null, $"squadTypes[{def.Key}] needs a countered type.");
            SquadTypeDef countered = squadTypes[def.Counters!.Value];
            Require(countered.CounteredBy is null,
                $"balance.json: {countered.Key} is countered by more than one type.");
            countered.CounteredBy = def.Type;
        }

        // ------------------------------------------------------------------ ai
        AiDto aiDto = dto.Ai ?? new AiDto();
        Require(aiDto.StrategySeconds > 0, "ai.strategySeconds must be positive.");
        Require(aiDto.TacticsSeconds > 0, "ai.tacticsSeconds must be positive.");
        Require(aiDto.CaptureSeconds > 0, "ai.captureSeconds must be positive.");
        Require(aiDto.FoodSafetyPermille is >= 100 and <= 1000,
            "ai.foodSafetyPermille must be between 100 and 1000.");
        Require(aiDto.RetreatRatioPermille is >= 100 and <= 2000,
            "ai.retreatRatioPermille must be between 100 and 2000.");
        Require(aiDto.ReinforcePermille is >= 100 and <= 2000,
            "ai.reinforcePermille must be between 100 and 2000.");
        Require(aiDto.SearchRadius >= 0 && aiDto.ReinforceRadius >= 0,
            "ai radii must not be negative.");
        Require(aiDto.RaidCandidatesPerTick > 0, "ai.raidCandidatesPerTick must be positive.");
        Require(aiDto.RaidDefenderRadius >= 0, "ai.raidDefenderRadius must not be negative.");
        Require(aiDto.RaidDefenderDiscountPermille >= 0,
            "ai.raidDefenderDiscountPermille must not be negative.");
        Require(aiDto.StanceMinSeconds > 0, "ai.stanceMinSeconds must be positive.");
        Require(aiDto.FirstRaidSeconds >= 0, "ai.firstRaidSeconds must not be negative.");
        Require(aiDto.ThreatRadius >= 0, "ai.threatRadius must not be negative.");
        Require(aiDto.MaxOpsPerTick > 0, "ai.maxOpsPerTick must be positive.");
        Require(aiDto.MaxRoadCandidatesPerStrategy > 0,
            "ai.maxRoadCandidatesPerStrategy must be positive.");
        Require(aiDto.RoadHorizonTrips > 0, "ai.roadHorizonTrips must be positive.");
        Require(aiDto.TimberReserve >= 0 && aiDto.FoodReserve >= 0 &&
                aiDto.IronReserve >= 0,
            "ai reserves must not be negative.");
        Require(aiDto.IronMineMaxDistance is >= 1 and <= 60,
            "ai.ironMineMaxDistance must be between 1 and 60.");
        Require(aiDto.JitterPermille is >= 0 and <= 1000,
            "ai.jitterPermille must be between 0 and 1000.");

        var aiProfiles = new Dictionary<AiProfile, AiProfileWeights>();
        foreach ((string key, AiProfileDto? value) in aiDto.Profiles ?? new Dictionary<string, AiProfileDto>())
        {
            if (value is null) continue;
            AiProfile profile = key.Trim().ToLowerInvariant() switch
            {
                "builder" => AiProfile.Builder,
                "raider" => AiProfile.Raider,
                "rusher" => AiProfile.Rusher,
                _ => throw new InvalidDataException($"balance.json: unknown ai profile '{key}'."),
            };
            Require(!aiProfiles.ContainsKey(profile), $"balance.json: duplicate ai profile '{key}'.");
            Require(
                value.Expand >= 0 && value.Defend >= 0 && value.Raid >= 0 && value.Siege >= 0 &&
                value.Recruit >= 0 && value.BuildRoad >= 0 && value.RepairRoad >= 0 &&
                value.Shipment >= 0 && value.BuildBuilding >= 0 && value.Upgrade >= 0 &&
                value.Pikeman >= 0 && value.Cavalry >= 0 &&
                value.Archer >= 0 && value.Catapult >= 0,
                $"ai.profiles[{key}] weights must not be negative.");
            Require(value.TargetWarehouses >= 0,
                $"ai.profiles[{key}].targetWarehouses must not be negative.");
            aiProfiles[profile] = new AiProfileWeights(
                value.Expand, value.Defend, value.Raid, value.Siege, value.Recruit,
                value.BuildRoad, value.RepairRoad, value.Shipment, value.BuildBuilding,
                value.Upgrade, value.Pikeman, value.Cavalry, value.Archer,
                value.Catapult, value.TargetWarehouses);
        }

        Require(aiProfiles.Count == 3,
            "balance.json: ai.profiles needs builder, raider and rusher.");
        var ai = new AiRules(
            Math.Max(1, (int)((long)aiDto.StrategySeconds * ticksPerSecond)),
            Math.Max(1, (int)((long)aiDto.TacticsSeconds * ticksPerSecond)),
            Math.Max(1, (int)((long)aiDto.CaptureSeconds * ticksPerSecond)),
            aiDto.FoodSafetyPermille,
            aiDto.RetreatRatioPermille,
            aiDto.ReinforcePermille,
            aiDto.SearchRadius,
            aiDto.ReinforceRadius,
            aiDto.RaidCandidatesPerTick,
            aiDto.RaidDefenderRadius,
            aiDto.RaidDefenderDiscountPermille,
            Math.Max(1, (int)((long)aiDto.StanceMinSeconds * ticksPerSecond)),
            (int)((long)aiDto.FirstRaidSeconds * ticksPerSecond),
            aiDto.ThreatRadius,
            aiDto.MaxOpsPerTick,
            aiDto.MaxRoadCandidatesPerStrategy,
            aiDto.RoadHorizonTrips,
            aiDto.TimberReserve,
            aiDto.FoodReserve,
            aiDto.IronReserve,
            aiDto.IronMineMaxDistance,
            aiDto.JitterPermille,
            aiProfiles);

        return new Balance(
            dto.SchemaVersion,
            dto.CostScale,
            ticksPerSecond,
            dto.Simulation.Seed,
            terrain,
            buildings,
            buildableBuildings,
            extractors,
            new SquadRules(
                sq.EatFoodEveryTicks,
                sq.CarriedFood,
                sq.SpeedPermillePerSecond,
                sq.SuppliedSpeedBonusPermille,
                sq.HungrySpeedPenaltyPermille,
                sq.HungryTicks,
                sq.StarveDamagePermille,
                sq.StarveDamageEveryTicks,
                sq.MaxHealthPermille),
            combat,
            recruit,
            ai,
            squadTypes,
            new LogisticsRules(
                lg.WagonCapacity,
                lg.WagonRoadSpeedPermillePerSecond,
                lg.WagonOffroadSpeedPermillePerSecond,
                (int)((long)lg.LoadSeconds * ticksPerSecond),
                (int)((long)lg.UnloadSeconds * ticksPerSecond),
                lg.DropOffFood,
                lg.DropOffTimber,
                lg.DropOffLossPermille,
                (int)((long)lg.DropOffWaitSeconds * ticksPerSecond),
                lg.LootFoodPerTick,
                lg.DropWagonCapacity,
                lg.DropAcceptRadius,
                lg.CampBuildRadius),
            new EconomyRules(ec.StartingTimber, ec.TownStartingFood),
            road,
            new RouteRules(
                rt.WagonPool,
                rt.WagonsPerWarehouse,
                rt.ExtraWagonTimberCost,
                (int)((long)rt.WagonRespawnSeconds * ticksPerSecond),
                rt.MinWagonsPerRoute,
                rt.MaxWagonsPerRoute,
                rt.PathCacheSize,
                rt.ShipmentRouteUpdatesPerTick),
            new AlertRules(al.StockLowPermille, al.StockRearmPermille),
            new SupplyRules(sp.FieldBandPermille, sp.ReachScalePermille, sp.ReleaseBands),
            new ClockRules(speedMultipliers, ck.MaxCatchUpSteps),
            new ViewRules(
                vw.CameraFitPaddingPermille,
                vw.TerrainLettersAtZoomPermille,
                vw.SharedHexSpread,
                vw.UnfocusedRouteAlphaPermille,
                vw.FocusedRouteAlphaPermille,
                vw.UnfocusedRoadAlphaPermille,
                vw.FocusedRoadAlphaPermille,
                vw.UnfocusedRoadWidthPermille,
                vw.FocusedRoadWidthPermille,
                vw.LostHexMarkAlphaPermille,
                vw.AutoSlowOnBattle,
                vw.AutoSlowSeconds));
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException($"balance.json: {message}");
    }

    private static SquadType ParseSquadType(string value, string context)
    {
        return value.Trim().ToLowerInvariant() switch
        {
            "pikeman" or "pikemen" => SquadType.Pikeman,
            "cavalry" => SquadType.Cavalry,
            "archer" or "archers" => SquadType.Archer,
            _ => throw new InvalidDataException($"balance.json: {context} has unknown type '{value}'."),
        };
    }

    private sealed class BalanceFileDto
    {
        public int SchemaVersion { get; set; }
        public int CostScale { get; set; }
        public SimulationDto Simulation { get; set; } = new();
        public RoadDto? Road { get; set; } = new();
        public List<TerrainDto> Terrain { get; set; } = new();
        public List<BuildingDto> Buildings { get; set; } = new();
        public List<ExtractorDto> Extractors { get; set; } = new();
        public SquadDto Squads { get; set; } = new();
        public LogisticsDto? Logistics { get; set; } = new();
        public EconomyDto? Economy { get; set; } = new();
        public ClockDto? Clock { get; set; } = new();
        public ViewDto? View { get; set; } = new();
        public RoutesDto? Routes { get; set; } = new();
        public AlertDto? Alerts { get; set; } = new();
        public SupplyDto? Supply { get; set; } = new();
        public CombatDto? Combat { get; set; } = new();
        public RecruitDto? Recruit { get; set; } = new();
        public AiDto? Ai { get; set; } = new();
        public List<SquadTypeDto>? SquadTypes { get; set; } = new();
    }

    private sealed class SimulationDto
    {
        public int TicksPerSecond { get; set; }
        public ulong Seed { get; set; }
    }

    private sealed class RoadDto
    {
        public int SupplyCost { get; set; } = 600;
        public Dictionary<string, int> TerrainCosts { get; set; } = new()
        {
            ["G"] = 5, ["F"] = 8, ["H"] = 8, ["S"] = 12, ["M"] = 15,
        };
        public int BridgeCost { get; set; } = 30;
        public int BuildSecondsPerSegment { get; set; } = 2;
        public int RepairSecondsPerSegment { get; set; } = 3;
        public int RepairCostPermille { get; set; } = 400;
        public int SabotageSeconds { get; set; } = 5;
        public int BridgeSabotageSeconds { get; set; } = 10;
        public int GuardRadius { get; set; } = 1;
        public int SquadSpeedBonusPermille { get; set; } = 300;
    }

    private sealed class TerrainDto
    {
        public string Code { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public int MoveCost { get; set; }
        public int SupplyCost { get; set; }
        public bool Passable { get; set; } = true;
        public int DefensePermille { get; set; }
    }

    private sealed class CombatDto
    {
        public int DamagePerSecond { get; set; } = 4;
        public int DamageVariancePermille { get; set; } = 100;
        public int CounterDamagePermille { get; set; } = 1600;
        public int CounteredDamagePermille { get; set; } = 700;
        public int SuppliedDamagePermille { get; set; } = 1200;
        public int SuppliedDefensePermille { get; set; } = 900;
        public int HungryDamagePermille { get; set; } = 750;
        public int StarvingDamagePermille { get; set; } = 600;
        public int RoutHealthPermille { get; set; } = 250;
        public int ChargeDamagePermille { get; set; } = 2500;
        public int ChargeMinHexes { get; set; } = 3;
        public int ChargeCooldownSeconds { get; set; } = 10;
        public int BraceStillSeconds { get; set; } = 1;
        public int BraceDamagePermille { get; set; } = 1500;
        public int VolleySlowPermille { get; set; } = 200;
        public int VolleySlowSeconds { get; set; } = 2;
        public int RetreatSpeedPermille { get; set; } = 1300;
        public int RetreatDamageTakenPermille { get; set; } = 750;
        public int MoveOutOfMeleeSeconds { get; set; } = 2;
        public int MoveOutOfMeleeDamageTakenPermille { get; set; } = 1250;
        public int AttackIntervalTicks { get; set; } = 15;
        public int ArcherStillTicksBeforeShot { get; set; } = 10;
        public int RoutFleeRadius { get; set; } = 6;
        public int RegenPerSecond { get; set; } = 2;
        public int OutOfCombatSeconds { get; set; } = 2;
        public int BattleRadius { get; set; } = 3;
        public int BattleLingerSeconds { get; set; } = 3;
        public int BuildingDamagePermille { get; set; } = 250;
        public int TownWallDefensePermille { get; set; } = 750;
        public int TownWallRadius { get; set; } = 1;
    }

    private sealed class RecruitDto
    {
        public int SecondsPerSquad { get; set; } = 10;
        public int BaseSquadLimit { get; set; } = 8;
        public int WarehouseSquadLimitBonus { get; set; } = 2;
    }

    private sealed class AiDto
    {
        public int StrategySeconds { get; set; } = 5;
        public int TacticsSeconds { get; set; } = 1;
        public int CaptureSeconds { get; set; } = 60;
        public int FoodSafetyPermille { get; set; } = 800;
        public int RetreatRatioPermille { get; set; } = 600;
        public int ReinforcePermille { get; set; } = 900;
        public int SearchRadius { get; set; } = 6;
        public int ReinforceRadius { get; set; } = 8;
        public int RaidCandidatesPerTick { get; set; } = 3;
        public int RaidDefenderRadius { get; set; } = 2;
        public int RaidDefenderDiscountPermille { get; set; } = 3000;
        public int StanceMinSeconds { get; set; } = 20;
        public int FirstRaidSeconds { get; set; } = 180;
        public int ThreatRadius { get; set; } = 4;
        public int MaxOpsPerTick { get; set; } = 400;
        public int MaxRoadCandidatesPerStrategy { get; set; } = 3;
        public int RoadHorizonTrips { get; set; } = 20;
        public int TimberReserve { get; set; } = 40;
        public int FoodReserve { get; set; } = 40;
        public int IronReserve { get; set; } = 40;
        public int IronMineMaxDistance { get; set; } = 18;
        public int JitterPermille { get; set; } = 250;
        public Dictionary<string, AiProfileDto>? Profiles { get; set; }
    }

    private sealed class AiProfileDto
    {
        public int Expand { get; set; } = 1000;
        public int Defend { get; set; } = 1000;
        public int Raid { get; set; }
        public int Siege { get; set; }
        public int Recruit { get; set; } = 1000;
        public int BuildRoad { get; set; } = 1000;
        public int RepairRoad { get; set; } = 1000;
        public int Shipment { get; set; } = 1000;
        public int BuildBuilding { get; set; } = 1000;
        public int Upgrade { get; set; } = 1000;
        public int Pikeman { get; set; } = 1000;
        public int Cavalry { get; set; } = 1000;
        public int Archer { get; set; } = 1000;
        public int Catapult { get; set; }
        public int TargetWarehouses { get; set; } = 1;
    }

    private sealed class SquadTypeDto
    {
        public string? Key { get; set; }
        public string Name { get; set; } = string.Empty;
        public int FoodCost { get; set; }
        public int TimberCost { get; set; }
        public int IronCost { get; set; }
        public int SpeedPermille { get; set; } = 1000;
        public int MealSize { get; set; } = 1;
        public int Range { get; set; } = 1;
        public int MeleeDamagePermille { get; set; } = 1000;
        public int DamagePerSecond { get; set; } = 4;
        public int BuildingDamagePerSecond { get; set; }
        public int MaxHealthPermille { get; set; } = 1000;
        public string? Counters { get; set; }
        public string? FavoredTerrain { get; set; }
        public int FavoredTerrainDamagePermille { get; set; } = 1000;
    }

    private sealed class BuildingDto
    {
        public string Key { get; set; } = string.Empty;
        public string Letter { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public int Reach { get; set; }
        public int FoodStock { get; set; }
        public int WastePermille { get; set; }
        public int TimberCost { get; set; }
        public int BuildTimeSeconds { get; set; }
        public bool Starting { get; set; }
        public bool Buildable { get; set; }
        public string? UpgradesTo { get; set; }
        public int MaxHealth { get; set; } = 100;
        public bool RequiresWarehouse { get; set; }
    }

    private sealed class ExtractorDto
    {
        public string Key { get; set; } = string.Empty;
        public string Letter { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Resource { get; set; } = string.Empty;
        public int ProductionPerMinute { get; set; }
        public int BufferCapacity { get; set; }
        public int StartingBuffer { get; set; }
        public int TimberCost { get; set; } = 40;
        public int BuildTimeSeconds { get; set; } = 20;
        public int Reserve { get; set; } = -1;
    }

    private sealed class SquadDto
    {
        public int EatFoodEveryTicks { get; set; }
        public int CarriedFood { get; set; }
        public int SpeedPermillePerSecond { get; set; }
        public int SuppliedSpeedBonusPermille { get; set; }
        public int HungrySpeedPenaltyPermille { get; set; }
        public int HungryTicks { get; set; }
        public int StarveDamagePermille { get; set; }
        public int StarveDamageEveryTicks { get; set; }
        public int MaxHealthPermille { get; set; }
    }

    private sealed class LogisticsDto
    {
        public int WagonCapacity { get; set; } = 60;
        public int WagonRoadSpeedPermillePerSecond { get; set; } = 2000;
        public int WagonOffroadSpeedPermillePerSecond { get; set; } = 800;
        public int LoadSeconds { get; set; } = 3;
        public int UnloadSeconds { get; set; } = 3;
        public int DropOffFood { get; set; } = 40;
        public int DropOffTimber { get; set; } = 30;
        public int DropOffLossPermille { get; set; } = 350;
        public int DropOffWaitSeconds { get; set; } = 20;
        public int LootFoodPerTick { get; set; } = 1;
        public int DropWagonCapacity { get; set; } = 70;
        public int DropAcceptRadius { get; set; } = 1;
        public int CampBuildRadius { get; set; } = 1;
    }

    private sealed class EconomyDto
    {
        public int StartingTimber { get; set; } = 200;
        public int TownStartingFood { get; set; } = 300;
    }

    private sealed class ClockDto
    {
        public List<int> SpeedMultipliers { get; set; } = new() { 1 };
        public int MaxCatchUpSteps { get; set; } = 8;
    }

    private sealed class ViewDto
    {
        public int CameraFitPaddingPermille { get; set; } = 930;
        public int TerrainLettersAtZoomPermille { get; set; } = 1150;
        public int SharedHexSpread { get; set; } = 15;
        public int UnfocusedRouteAlphaPermille { get; set; } = 240;
        public int FocusedRouteAlphaPermille { get; set; } = 920;
        public int UnfocusedRoadAlphaPermille { get; set; } = 380;
        public int FocusedRoadAlphaPermille { get; set; } = 1000;
        public int UnfocusedRoadWidthPermille { get; set; } = 600;
        public int FocusedRoadWidthPermille { get; set; } = 1000;
        public int LostHexMarkAlphaPermille { get; set; } = 500;
        public bool AutoSlowOnBattle { get; set; }
        public int AutoSlowSeconds { get; set; } = 4;
    }

    private sealed class SupplyDto
    {
        public int FieldBandPermille { get; set; } = 50;
        public int ReachScalePermille { get; set; } = 1000;
        public int ReleaseBands { get; set; } = 2;
    }

    private sealed class RoutesDto
    {
        public int WagonPool { get; set; } = 6;
        public int WagonsPerWarehouse { get; set; } = 2;
        public int ExtraWagonTimberCost { get; set; } = 40;
        public int WagonRespawnSeconds { get; set; } = 15;
        public int MinWagonsPerRoute { get; set; } = 1;
        public int MaxWagonsPerRoute { get; set; } = 3;
        public int PathCacheSize { get; set; } = 256;
        public int ShipmentRouteUpdatesPerTick { get; set; } = 2;
    }

    private sealed class AlertDto
    {
        public int StockLowPermille { get; set; } = 200;
        public int StockRearmPermille { get; set; } = 300;
    }
}
