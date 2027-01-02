using BreadAndPowder.Protocol;
using System;
using System.Diagnostics;
using System.Linq;

namespace BreadAndPowder.Sim;

public sealed partial class Simulation
{
    // ------------------------------------------------------------ recruiting

    public int SquadLimit(Faction owner)
    {
        int warehouses = 0;
        foreach (Building building in _buildings)
        {
            if (building.Owner == owner &&
                building.IsComplete &&
                building.Def.IsWarehouse)
                warehouses++;
        }
        return Balance.Recruit.BaseSquadLimit +
               warehouses * Balance.Recruit.WarehouseSquadLimitBonus;
    }

    public int QueuedSquads(Faction owner)
    {
        int queued = 0;
        foreach (Building building in _buildings)
        {
            if (building.Owner == owner && building.Def.IsSettlement)
                queued += building.RecruitQueue.Count;
        }
        return queued;
    }

    public int SquadCount(Faction owner) =>
        _squads.Count(s => s.Owner == owner && s.IsAlive) + QueuedSquads(owner);

    public bool HasCompletedWorkshop(Faction owner)
    {
        foreach (Building building in _buildings)
        {
            if (building.Owner == owner &&
                building.IsComplete &&
                building.Def.IsSiegeWorkshop)
                return true;
        }
        return false;
    }

    public RecruitPreview? PreviewRecruit(int townId, SquadType type, Faction owner)
    {
        if (!Balance.SquadTypes.TryGetValue(type, out SquadTypeDef? def))
            return null;

        Building? town = GetBuilding(townId);
        if (town is null) return null;

        RecruitRules rules = Balance.Recruit;
        int food = def.FoodCost;
        int timber = def.TimberCost;
        int iron = def.IronCost;
        int ticks = rules.TicksPerSquad;

        RecruitRejection rejection = RecruitRejection.None;
        if (town.Owner != owner)
            rejection = RecruitRejection.WrongOwner;
        else if (!town.Def.IsSettlement)
            rejection = RecruitRejection.NotTown;
        else if (!town.IsComplete)
            rejection = RecruitRejection.NotComplete;
        else if (type == SquadType.Catapult && !HasCompletedWorkshop(owner))
            rejection = RecruitRejection.RequiresWorkshop;
        else if (SquadCount(owner) >= SquadLimit(owner))
            rejection = RecruitRejection.LimitReached;
        else if (town.FoodStock < food)
            rejection = RecruitRejection.NotEnoughFood;
        else if (!GetEconomy(owner).CanAfford(timber))
            rejection = RecruitRejection.NotEnoughTimber;
        else if (iron > 0 && !GetEconomy(owner).CanAffordIron(iron))
            rejection = RecruitRejection.NotEnoughIron;

        return new RecruitPreview(
            town,
            type,
            food,
            timber,
            iron,
            ticks,
            rejection == RecruitRejection.None,
            rejection);
    }

    internal bool TryEnqueueRecruit(
        int townId,
        SquadType type,
        Faction owner,
        out RecruitRejection rejection)
    {
        RecruitPreview? preview = PreviewRecruit(townId, type, owner);
        if (preview is null)
        {
            rejection = RecruitRejection.UnknownType;
            return false;
        }

        if (!preview.Legal)
        {
            rejection = preview.Rejection;
            return false;
        }

        SquadTypeDef def = Balance.SquadTypes[type];
        if (preview.Town.ConsumeFood(preview.FoodCost) != preview.FoodCost)
        {
            rejection = RecruitRejection.NotEnoughFood;
            return false;
        }

        if (!GetEconomy(owner).TrySpendTimber(preview.TimberCost))
        {
            preview.Town.AddFood(preview.FoodCost);
            rejection = RecruitRejection.NotEnoughTimber;
            return false;
        }

        if (preview.IronCost > 0 && !GetEconomy(owner).TrySpendIron(preview.IronCost))
        {
            preview.Town.AddFood(preview.FoodCost);
            GetEconomy(owner).AddTimber(preview.TimberCost);
            rejection = RecruitRejection.NotEnoughIron;
            return false;
        }

        int serial = _recruitSerial.TryGetValue((owner, type), out int next) ? next + 1 : 1;
        _recruitSerial[(owner, type)] = serial;
        var order = new RecruitOrder(
            type,
            $"{def.Name} {serial}",
            Balance.Recruit.TicksPerSquad);
        preview.Town.EnqueueRecruit(order);
        Emit(SimEventKind.RecruitQueued, owner, order.Name, preview.Town.Position);
        RefreshLogistics(networkChanged: false, emitAlerts: false);
        rejection = RecruitRejection.None;
        return true;
    }

    internal bool CancelLastRecruit(int townId, Faction owner)
    {
        Building? town = GetBuilding(townId);
        if (town is null ||
            town.Owner != owner ||
            !town.Def.IsSettlement ||
            town.RecruitQueue.Count == 0)
            return false;

        RecruitOrder? order = town.RemoveLastRecruit();
        if (order is null) return false;

        SquadTypeDef def = Balance.SquadTypes[order.Type];
        town.AddFood(def.FoodCost);
        GetEconomy(owner).AddTimber(def.TimberCost);
        GetEconomy(owner).AddIron(def.IronCost);
        Emit(SimEventKind.RecruitCancelled, owner, order.Name, town.Position);
        RefreshLogistics(networkChanged: false, emitAlerts: false);
        return true;
    }

    internal bool SetRallyPoint(int townId, Hex? hex, Faction owner)
    {
        Building? town = GetBuilding(townId);
        if (town is null ||
            town.Owner != owner ||
            !town.Def.IsSettlement ||
            !town.IsComplete)
            return false;

        if (hex is { } rally)
        {
            if (!Map.Contains(rally) || !Map.IsPassable(rally))
                return false;
            if (BuildingAt(rally) is not null || Map.SiteAt(rally) is not null)
                return false;
        }

        town.SetRallyPoint(hex);
        return true;
    }

    private void TickRecruiting()
    {
        foreach (Building town in _buildings
                     .Where(b => b.Def.IsSettlement && b.RecruitQueue.Count > 0)
                     .OrderBy(b => b.Id)
                     .ToList())
        {
            town.TickRecruit();
            RecruitOrder? order = town.CurrentRecruit;
            if (order is null || !order.ReadyToDeploy) continue;

            Hex? deploy = FindDeployHex(town);
            if (deploy is not { } position) continue;

            var squad = new Squad(
                _nextSquadId++,
                order.Name,
                town.Owner,
                position,
                Balance.Squads,
                Balance.SquadTypes[order.Type],
                Balance.Combat.ArcherStillTicksBeforeShot);
            _squads.Add(squad);
            _squadsById.Add(squad.Id, squad);

            if (town.RallyPoint is { } rally && rally != position)
            {
                PathResult? path = FindCachedPath(position, rally, wagon: false);
                if (path is not null)
                    squad.SetPath(path.Path, SquadProgressCost);
            }

            town.RemoveRecruitAt(0);
            Emit(SimEventKind.RecruitCompleted, town.Owner, order.Name, position);
        }
    }

    private Hex? FindDeployHex(Building town)
    {
        // First pass: a completely free adjacent hex.
        foreach (Hex candidate in NeighborHexes(town.Position).OrderBy(h => h.Q).ThenBy(h => h.R))
        {
            if (!Map.Contains(candidate) || !Map.IsPassable(candidate)) continue;
            if (BuildingAt(candidate) is not null) continue;
            if (Map.SiteAt(candidate) is not null) continue;
            if (_squads.Any(s => s.IsAlive && s.Position == candidate)) continue;
            return candidate;
        }

        // Fallback (corner towns whose neighbours got built on): spawn on a
        // friendly building hex; the squad can move off next tick.
        foreach (Hex candidate in NeighborHexes(town.Position).OrderBy(h => h.Q).ThenBy(h => h.R))
        {
            if (!Map.Contains(candidate) || !Map.IsPassable(candidate)) continue;
            if (Map.SiteAt(candidate) is not null) continue;
            if (ExtractorAt(candidate) is not null) continue;
            if (_squads.Any(s => s.IsAlive && s.Owner != town.Owner && s.Position == candidate)) continue;
            return candidate;
        }

        return null;
    }

    private static IEnumerable<Hex> NeighborHexes(Hex center)
    {
        yield return center + new Hex(1, 0);
        yield return center + new Hex(0, 1);
        yield return center + new Hex(-1, 1);
        yield return center + new Hex(-1, 0);
        yield return center + new Hex(0, -1);
        yield return center + new Hex(1, -1);
    }


    // ------------------------------------------------------------ drop requests

    public int EstimateWagonTravelTicks(Hex start, IReadOnlyList<Hex> path)
    {
        int ticks = 0;
        Hex at = start;
        foreach (Hex step in path)
        {
            if (Roads.HasActiveRoad(at, step))
            {
                ticks += MovementCosts.WagonRoadStepTicks(Balance);
            }
            else
            {
                TerrainDef? terrain = Map.TerrainAt(step);
                int cost = terrain?.MoveCost ?? 1000;
                ticks += MovementCosts.WagonOffroadStepTicks(Balance, cost);
            }
            at = step;
        }

        return ticks;
    }

    public DropPreview? PreviewDropRequest(Hex target, Faction owner, int sourceBuildingId = 0)
    {
        if (!Balance.Buildings.TryGetValue("drop_point", out BuildingDef? dropDef))
            return null;

        int foodCost = Balance.Logistics.DropOffFood;
        int timberCost = Balance.Logistics.DropOffTimber;
        int retainedFood = DeliveryRules.ApplyWaste(foodCost, dropDef.WastePermille);
        int retainedTimber = DeliveryRules.ApplyWaste(timberCost, dropDef.WastePermille);

        DropRejection rejection = ValidateDropTarget(target, owner);
        Building? source = null;
        PathResult? path = null;

        if (rejection == DropRejection.None && !GetEconomy(owner).CanAfford(timberCost))
            rejection = DropRejection.NotEnoughTimber;

        if (rejection == DropRejection.None && sourceBuildingId > 0)
        {
            source = GetBuilding(sourceBuildingId);
            if (source is null ||
                source.Owner != owner ||
                !source.IsComplete ||
                !source.Def.IsDropSource)
            {
                source = null;
                rejection = DropRejection.SourceNotUsable;
            }
            else if (source.FoodStock < foodCost)
            {
                rejection = DropRejection.NoFoodSource;
            }
            else
            {
                path = FindCachedPath(source.Position, target, wagon: true);
                if (path is null) rejection = DropRejection.NoPath;
            }
        }
        else if (rejection == DropRejection.None)
        {
            source = FindDropSource(target, owner, foodCost, out path, out bool hadFoodCandidate);
            if (source is null)
                rejection = hadFoodCandidate ? DropRejection.NoPath : DropRejection.NoFoodSource;
        }

        int etaTicks = 0;
        if (path is not null)
            etaTicks = EstimateWagonTravelTicks(target, path.Path);

        return new DropPreview(
            dropDef,
            target,
            owner,
            source,
            path,
            rejection == DropRejection.None,
            rejection,
            foodCost,
            timberCost,
            retainedFood,
            retainedTimber,
            etaTicks);
    }

    internal bool TryStartDropRequest(
        Hex target,
        Faction owner,
        out DropRejection rejection,
        out DropWagon? wagon) =>
        TryStartDropRequest(target, owner, 0, out rejection, out wagon);

    internal bool TryStartDropRequest(
        Hex target,
        Faction owner,
        int sourceBuildingId,
        out DropRejection rejection,
        out DropWagon? wagon)
    {
        wagon = null;
        DropPreview? preview = PreviewDropRequest(target, owner, sourceBuildingId);
        if (preview is null)
        {
            rejection = DropRejection.OutOfBounds;
            return false;
        }

        if (!preview.Legal)
        {
            rejection = preview.Rejection;
            return false;
        }

        Building source = preview.Source!;
        FactionEconomy economy = GetEconomy(owner);
        if (!economy.TrySpendTimber(preview.TimberCost))
        {
            rejection = DropRejection.NotEnoughTimber;
            return false;
        }

        if (source.ConsumeFood(preview.FoodCost) != preview.FoodCost)
        {
            economy.AddTimber(preview.TimberCost);
            rejection = DropRejection.NoFoodSource;
            return false;
        }

        wagon = new DropWagon(
            _nextDropWagonId++,
            owner,
            source.Id,
            target,
            source.Position,
            preview.FoodCost,
            preview.TimberCost);
        wagon.SetPath(preview.Path!.Path, WagonProgressCost);
        _dropWagons.Add(wagon);
        _dropWagonsById.Add(wagon.Id, wagon);

        RefreshLogistics(networkChanged: false, emitAlerts: false);
        rejection = DropRejection.None;
        return true;
    }

    private DropRejection ValidateDropTarget(Hex target, Faction owner, DropWagon? ignore = null)
    {
        if (!Map.Contains(target)) return DropRejection.OutOfBounds;
        if (!Map.IsPassable(target)) return DropRejection.Impassable;
        if (BuildingAt(target) is not null) return DropRejection.OccupiedByBuilding;
        if (Map.SiteAt(target) is not null) return DropRejection.OccupiedBySite;
        if (_squads.Any(s => s.IsAlive &&
                             s.Owner != owner &&
                             s.Owner != Faction.Neutral &&
                             s.Position == target))
            return DropRejection.OccupiedByEnemySquad;
        if (_dropWagons.Any(d => d != ignore && d.Target == target))
            return DropRejection.PendingDrop;
        return DropRejection.None;
    }

    private Building? FindDropSource(
        Hex target,
        Faction owner,
        int foodCost,
        out PathResult? path,
        out bool hadFoodCandidate)
    {
        path = null;
        hadFoodCandidate = false;
        Building? best = null;
        int bestCost = int.MaxValue;

        foreach (Building building in _buildings)
        {
            if (building.Owner != owner ||
                !building.IsComplete ||
                building.FoodStock < foodCost ||
                !building.Def.IsDropSource)
                continue;

            hadFoodCandidate = true;
            PathResult? result = FindCachedPath(building.Position, target, wagon: true);
            if (result is null) continue;

            if (result.Cost < bestCost ||
                (result.Cost == bestCost && (best is null || building.Id < best.Id)))
            {
                best = building;
                bestCost = result.Cost;
                path = result;
            }
        }

        return best;
    }

    private void UpdateDropWagon(DropWagon wagon, ref bool supplyDirty)
    {
        switch (wagon.Phase)
        {
            case DropWagonPhase.Outbound:
                if (wagon.IsMoving) wagon.Advance(WagonProgressCost, WagonSpeedPerTick);
                if (!wagon.IsMoving) ArriveDropWagon(wagon, ref supplyDirty);
                break;

            case DropWagonPhase.Waiting:
                if (HasFriendlySquadNear(wagon.Target, wagon.Owner, Balance.Logistics.DropAcceptRadius))
                {
                    RemoveDropWagon(wagon);
                    Emit(SimEventKind.DropAccepted, wagon.Owner, "drop", wagon.Target);
                    break;
                }

                if (wagon.WaitTicksRemaining > 0)
                    wagon.WaitTicksRemaining--;

                if (wagon.WaitTicksRemaining == 0)
                    StartDropReturn(wagon, ref supplyDirty);
                break;

            case DropWagonPhase.Returning:
                if (wagon.IsMoving) wagon.Advance(WagonProgressCost, WagonSpeedPerTick);
                if (!wagon.IsMoving) CompleteDropReturn(wagon, ref supplyDirty);
                break;
        }
    }

    private void ArriveDropWagon(DropWagon wagon, ref bool supplyDirty)
    {
        DropRejection rejection = ValidateDropTarget(wagon.Target, wagon.Owner, wagon);

        if (rejection != DropRejection.None)
        {
            wagon.RestoreOriginalCargo();
            ReturnDropWagonToSource(wagon, ref supplyDirty);
            Emit(SimEventKind.DropReturned, wagon.Owner, "drop", wagon.Target);
            return;
        }

        if (!Balance.Buildings.TryGetValue("drop_point", out BuildingDef? dropDef))
        {
            wagon.RestoreOriginalCargo();
            ReturnDropWagonToSource(wagon, ref supplyDirty);
            Emit(SimEventKind.DropReturned, wagon.Owner, "drop", wagon.Target);
            return;
        }

        int food = DeliveryRules.ApplyWaste(wagon.FoodCargo, dropDef.WastePermille);
        int timber = DeliveryRules.ApplyWaste(wagon.TimberCargo, dropDef.WastePermille);

        var dropPoint = new Building(
            _nextBuildingId++,
            dropDef,
            wagon.Owner,
            wagon.Target,
            complete: true,
            initialFoodStock: food);
        dropPoint.AddTimber(timber);
        AddBuilding(dropPoint);

        wagon.DropPointBuildingId = dropPoint.Id;
        wagon.ClearCargo();
        wagon.ClearPath();
        wagon.Phase = DropWagonPhase.Waiting;
        wagon.WaitTicksRemaining = Balance.Logistics.DropOffWaitTicks;
        supplyDirty = true;

        Emit(SimEventKind.DropArrived, wagon.Owner, "drop", wagon.Target);

        // If a friendly squad is already there, accept immediately so a nearby
        // enemy cannot destroy the wagon before the next waiting-tick check.
        if (HasFriendlySquadNear(wagon.Target, wagon.Owner, Balance.Logistics.DropAcceptRadius))
        {
            RemoveDropWagon(wagon);
            Emit(SimEventKind.DropAccepted, wagon.Owner, "drop", wagon.Target);
        }
    }

    private void StartDropReturn(DropWagon wagon, ref bool supplyDirty)
    {
        Building? dropPoint = GetBuilding(wagon.DropPointBuildingId);
        if (dropPoint is not null)
        {
            RemoveBuilding(dropPoint);
            supplyDirty = true;
        }

        wagon.DropPointBuildingId = 0;
        wagon.RestoreOriginalCargo();
        ReturnDropWagonToSource(wagon, ref supplyDirty);
        Emit(SimEventKind.DropReturned, wagon.Owner, "drop", wagon.Target);
    }

    private void ReturnDropWagonToSource(DropWagon wagon, ref bool supplyDirty)
    {
        Building? source = GetBuilding(wagon.SourceBuildingId);
        PathResult? path = source is null
            ? null
            : FindCachedPath(wagon.Position, source.Position, wagon: true);

        if (path is null)
        {
            // No route home: refund immediately instead of leaving an
            // unusable wagon on the map.
            if (source is not null)
            {
                source.AddFood(wagon.FoodCargo);
                supplyDirty = true;
            }
            GetEconomy(wagon.Owner).AddTimber(wagon.TimberCargo);
            RemoveDropWagon(wagon);
            return;
        }

        wagon.SetPath(path.Path, WagonProgressCost);
        wagon.Phase = DropWagonPhase.Returning;
    }

    private void CompleteDropReturn(DropWagon wagon, ref bool supplyDirty)
    {
        Building? source = GetBuilding(wagon.SourceBuildingId);
        if (source is not null)
        {
            source.AddFood(wagon.FoodCargo);
            supplyDirty = true;
        }

        GetEconomy(wagon.Owner).AddTimber(wagon.TimberCargo);
        RemoveDropWagon(wagon);
    }

    private void RemoveDropWagon(DropWagon wagon)
    {
        _dropWagons.Remove(wagon);
        _dropWagonsById.Remove(wagon.Id);
    }

    private bool HasFriendlySquadNear(Hex position, Faction owner, int radius)
    {
        foreach (Squad squad in _squads)
        {
            if (!squad.IsAlive || squad.Owner != owner) continue;
            if (squad.Position.DistanceTo(position) <= radius) return true;
        }
        return false;
    }

    // ------------------------------------------------------------ upgrades / conversions

    private void TickUpgradesAndConversions(ref bool supplyDirty)
    {
        foreach (Building building in _buildings)
        {
            if (!building.IsUpgrading) continue;

            bool squadNear = HasFriendlySquadNear(
                building.Position,
                building.Owner,
                Balance.Logistics.CampBuildRadius);

            if (!building.TickUpgrade(squadNear)) continue;

            supplyDirty = true;
            if (building.Def.IsCamp)
                Emit(SimEventKind.CampCompleted, building.Owner, building.Def.Name, building.Position);
            else
                Emit(SimEventKind.UpgradeCompleted, building.Owner, building.Def.Name, building.Position);
        }

        if (!Balance.Buildings.TryGetValue("camp", out BuildingDef? campDef)) return;

        foreach (Building building in _buildings)
        {
            if (!building.Def.IsDropPoint ||
                !building.IsComplete ||
                building.IsUpgrading ||
                building.TimberStock < campDef.TimberCost)
                continue;

            if (!HasFriendlySquadNear(
                    building.Position,
                    building.Owner,
                    Balance.Logistics.CampBuildRadius))
                continue;

            building.TakeTimber(campDef.TimberCost);
            building.StartUpgrade(campDef, requiresSquad: true);
            Emit(SimEventKind.CampStarted, building.Owner, campDef.Name, building.Position);
        }
    }

    public UpgradePreview? PreviewUpgrade(int buildingId, Faction owner)
    {
        Building? building = GetBuilding(buildingId);
        if (building is null ||
            building.Owner != owner ||
            building.Def.UpgradesTo is null ||
            !Balance.Buildings.TryGetValue(building.Def.UpgradesTo, out BuildingDef? target))
            return null;

        UpgradeRejection rejection = UpgradeRejection.None;
        if (!building.IsComplete)
            rejection = UpgradeRejection.NotComplete;
        else if (building.IsUpgrading)
            rejection = UpgradeRejection.AlreadyUpgrading;
        else if (!GetEconomy(owner).CanAfford(target.TimberCost))
            rejection = UpgradeRejection.NotEnoughTimber;

        return new UpgradePreview(building, target, rejection == UpgradeRejection.None, rejection);
    }

    internal bool TryStartUpgrade(
        int buildingId,
        Faction owner,
        out UpgradeRejection rejection)
    {
        UpgradePreview? preview = PreviewUpgrade(buildingId, owner);
        if (preview is null)
        {
            rejection = UpgradeRejection.NoUpgrade;
            return false;
        }

        if (!preview.Legal)
        {
            rejection = preview.Rejection;
            return false;
        }

        if (!GetEconomy(owner).TrySpendTimber(preview.TimberCost))
        {
            rejection = UpgradeRejection.NotEnoughTimber;
            return false;
        }

        preview.Building.StartUpgrade(preview.Target, requiresSquad: false);
        Emit(SimEventKind.UpgradeStarted, owner, preview.Target.Name, preview.Building.Position);
        rejection = UpgradeRejection.None;
        return true;
    }

    private void RemoveBuilding(Building building)
    {
        _buildings.Remove(building);
        _buildingsById.Remove(building.Id);
        _buildingsByHex.Remove(building.Position);
    }

    // ------------------------------------------------------------ raids / loot

    /// <summary>Destroys shipment wagons and drop wagons with a hostile squad within one hex.</summary>
    private bool DestroyRaidedWagons()
    {
        if (_squads.Count == 0 && (_dropWagons.Count == 0 || _shipments.Count == 0))
            return false;

        bool destroyedAny = false;

        foreach (Shipment shipment in _shipments)
        {
            List<ShipmentWagon>? destroyed = null;
            foreach (ShipmentWagon wagon in shipment._wagons)
            {
                bool raided = false;
                foreach (Squad squad in _squads)
                {
                    if (!squad.IsAlive || squad.Owner == wagon.Owner || squad.Owner == Faction.Neutral)
                        continue;
                    if (squad.Position.DistanceTo(wagon.Position) > 1) continue;
                    raided = true;
                    break;
                }
                if (!raided) continue;

                (destroyed ??= new List<ShipmentWagon>()).Add(wagon);
            }

            if (destroyed is null) continue;

            foreach (ShipmentWagon wagon in destroyed)
            {
                if (wagon.Cargo > 0)
                {
                    int food = wagon.CargoType == ResourceType.Food ? wagon.Cargo : 0;
                    int timber = wagon.CargoType == ResourceType.Timber ? wagon.Cargo : 0;
                    AddLoot(wagon.Position, food, timber);
                }

                shipment._wagons.Remove(wagon);
                int respawn = Balance.Routes.WagonRespawnTicks;
                if (respawn > 0)
                    shipment._respawnTicks.Add(respawn);
                else
                    AddWagon(shipment);

                Emit(SimEventKind.WagonDestroyed, shipment.Owner, "wagon", wagon.Position);
                destroyedAny = true;
            }
        }

        var destroyedDrops = new List<DropWagon>();
        foreach (DropWagon dropWagon in _dropWagons)
        {
            foreach (Squad squad in _squads)
            {
                if (!squad.IsAlive ||
                    squad.Owner == dropWagon.Owner ||
                    squad.Owner == Faction.Neutral)
                    continue;
                if (squad.Position.DistanceTo(dropWagon.Position) > 1) continue;

                destroyedDrops.Add(dropWagon);
                break;
            }
        }

        foreach (DropWagon dropWagon in destroyedDrops)
        {
            if (dropWagon.Phase == DropWagonPhase.Waiting)
            {
                Building? dropPoint = GetBuilding(dropWagon.DropPointBuildingId);
                if (dropPoint is not null)
                {
                    AddLoot(dropPoint.Position, dropPoint.FoodStock, dropPoint.TimberStock);
                    RemoveBuilding(dropPoint);
                }
            }
            else
            {
                AddLoot(dropWagon.Position, dropWagon.FoodCargo, dropWagon.TimberCargo);
            }

            RemoveDropWagon(dropWagon);
            Emit(SimEventKind.DropWagonDestroyed, dropWagon.Owner, "drop wagon", dropWagon.Position);
            destroyedAny = true;
        }

        return destroyedAny;
    }

    private void AddLoot(Hex position, int food, int timber)
    {
        if (food <= 0 && timber <= 0) return;

        if (_lootByHex.TryGetValue(position, out LootCrate? existing))
        {
            existing.AddCargo(food, timber);
            return;
        }

        var crate = new LootCrate(_nextLootId++, position, food, timber);
        _lootCrates.Add(crate);
        _lootByHex.Add(position, crate);
    }

    private void UpdateLootPickup()
    {
        if (_lootCrates.Count == 0) return;

        int rate = Balance.Logistics.LootFoodPerTick;
        foreach (Squad squad in _squads)
        {
            if (!squad.IsAlive) continue;

            int remainingRate = rate;
            foreach (LootCrate crate in _lootCrates)
            {
                if (remainingRate <= 0) break;
                if (squad.CarriedFood >= squad.MaxCarriedFood) break;
                if (squad.Position.DistanceTo(crate.Position) > 1) continue;
                if (crate.Food <= 0) continue;

                int free = squad.MaxCarriedFood - squad.CarriedFood;
                int take = Math.Min(Math.Min(remainingRate, free), crate.Food);
                if (take <= 0) continue;

                crate.TakeFood(take);
                squad.AddCarriedFood(take);
                remainingRate -= take;
            }
        }

        for (int i = _lootCrates.Count - 1; i >= 0; i--)
        {
            LootCrate crate = _lootCrates[i];
            if (!crate.IsEmpty) continue;

            _lootCrates.RemoveAt(i);
            _lootByHex.Remove(crate.Position);
        }
    }
}
