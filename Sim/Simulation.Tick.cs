using BreadAndPowder.Protocol;
using System;
using System.Diagnostics;
using System.Linq;

namespace BreadAndPowder.Sim;

public sealed partial class Simulation
{
    // ------------------------------------------------------------ state hash

    /// <summary>
    /// Canonical hash of every piece of simulation state that can affect future
    /// ticks. Dictionaries are sorted before hashing; AI internals are excluded
    /// because AI actions are recorded as commands in replays.
    /// </summary>
    public ulong ComputeStateHash()
    {
        StateHasher h = StateHasher.Create();
        HashHeader(h);
        HashBuildings(h);
        HashExtractors(h);
        HashSquads(h);
        HashShipments(h);
        HashRoads(h);
        HashCombat(h);
        return h.Value;
    }

    /// <summary>Per-subsystem hashes for desync diagnostics (not wire data).</summary>
    internal IReadOnlyDictionary<string, ulong> ComputeSectionHashes()
    {
        var sections = new (string Name, Action<StateHasher> Hash)[]
        {
            ("header", HashHeader),
            ("buildings", HashBuildings),
            ("extractors", HashExtractors),
            ("squads", HashSquads),
            ("shipments", HashShipments),
            ("roads", HashRoads),
            ("combat", HashCombat),
        };
        var result = new Dictionary<string, ulong>(sections.Length);
        foreach ((string name, Action<StateHasher> hash) in sections)
        {
            StateHasher sectionHasher = StateHasher.Create();
            hash(sectionHasher);
            result[name] = sectionHasher.Value;
        }
        return result;
    }

    private void HashHeader(StateHasher h)
    {
        h.AddLong(TickCount);
        h.AddInt(Winner is null ? -1 : (int)Winner.Value);
        h.AddULong(Random.State);

        foreach (Faction faction in AllFactions)
        {
            FactionEconomy economy = _economies[faction];
            h.AddInt((int)faction);
            h.AddInt(economy.Timber);
            h.AddInt(economy.Iron);
            _extraWagons.TryGetValue(faction, out int extra);
            h.AddInt(extra);
        }

        h.AddInt(_nextSquadId);
        h.AddInt(_nextBuildingId);
        h.AddInt(_nextExtractorId);
        h.AddInt(_nextWagonId);
        h.AddInt(_nextLootId);
        h.AddInt(_nextDropWagonId);
        h.AddInt(_nextShipmentId);
        h.AddInt(_nextRoadProjectId);
        h.AddInt(_nextAlertId);

        foreach (var pair in _recruitSerial.OrderBy(p => (int)p.Key.Owner).ThenBy(p => (int)p.Key.Type))
        {
            h.AddInt((int)pair.Key.Owner);
            h.AddInt((int)pair.Key.Type);
            h.AddInt(pair.Value);
        }

    }

    private void HashBuildings(StateHasher h)
    {
        foreach (Building building in _buildings)
        {
            h.AddInt(building.Id);
            h.AddString(building.Def.Key);
            h.AddInt((int)building.Owner);
            AddHex(h, building.Position);
            h.AddInt(building.FoodStock);
            h.AddInt(building.TimberStock);
            h.AddInt(building.Health);
            h.AddInt(building.DamageMilliHp);
            h.AddInt(building.ConstructionRemainingTicks);
            h.AddBool(building.IsLinked);
            h.AddBool(building.HasIncomingRoute);
            h.AddInt(building.CaptureProgressTicks);
            h.AddInt((int)building.CapturingFaction);
            h.AddString(building.UpgradeToDef?.Key);
            h.AddInt(building.UpgradeRemainingTicks);
            h.AddInt(building.UpgradeTotalTicks);
            h.AddBool(building.UpgradeRequiresSquad);
            h.AddBool(building.RallyPoint.HasValue);
            if (building.RallyPoint is { } rally) AddHex(h, rally);
            h.AddInt(building.RecruitQueue.Count);
            foreach (RecruitOrder order in building.RecruitQueue)
            {
                h.AddInt((int)order.Type);
                h.AddInt(order.TicksRemaining);
                h.AddInt(order.TotalTicks);
            }
        }

    }

    private void HashExtractors(StateHasher h)
    {
        foreach (Extractor extractor in _extractors)
        {
            h.AddInt(extractor.Id);
            h.AddString(extractor.Def.Key);
            h.AddInt((int)extractor.Owner);
            AddHex(h, extractor.Position);
            h.AddInt(extractor.Buffer);
            h.AddInt(extractor.ConstructionRemainingTicks);
            h.AddInt(extractor.RemainingReserve);
            h.AddInt(extractor.ProductionAccumulator);
            h.AddInt(extractor.CaptureProgressTicks);
            h.AddInt((int)extractor.CapturingFaction);
        }

    }

    private void HashSquads(StateHasher h)
    {
        foreach (Squad squad in _squads)
        {
            h.AddInt(squad.Id);
            h.AddInt((int)squad.Owner);
            h.AddInt((int)squad.Type);
            h.AddInt(squad.GroupId);
            AddHex(h, squad.Position);
            AddPath(h, squad.Path);
            h.AddInt(squad.StepProgress);
            h.AddInt(squad.CurrentStepCost);
            h.AddInt(squad.CarriedFood);
            h.AddInt(squad.HealthPermille);
            h.AddInt(squad.TicksWithoutFood);
            h.AddBool(squad.IsSupported);
            h.AddBool(squad.IsHeadingToSupply);
            h.AddInt((int)squad.MoveMode);
            h.AddInt(squad.PaceLimit);
            h.AddBool(squad.HoldingForCombat);
            h.AddBool(squad.IsChasingCombatTarget);
            h.AddInt(squad.CombatTargetId);
            h.AddInt(squad.FocusTargetId);
            h.AddInt(squad.EngageTargetId);
            h.AddInt(squad.FocusBuildingId);
            h.AddLong(squad.LastCombatTick);
            h.AddLong(squad.NextFocusPathTick);
            h.AddBool(squad.IsRouting);
            h.AddInt(squad.RoutBuildingId);
            h.AddBool(squad.RoutArmed);
            h.AddBool(squad.IsRetreating);
            h.AddInt(squad.AttackCooldownTicks);
            h.AddInt(squad.StillTicks);
            h.AddInt(squad.DisengagePenaltyTicks);
            h.AddInt(squad.ChargeHexesMoved);
            h.AddInt(squad.ChargeCooldownTicks);
            h.AddBool(squad.BraceBonusArmed);
            h.AddInt(squad.SlowTicksRemaining);
            h.AddInt(squad.DamageMilliCarry);
            h.AddInt(squad.EatCounter);
        }

    }

    private void HashShipments(StateHasher h)
    {
        foreach (Shipment shipment in _shipments)
        {
            h.AddInt(shipment.Id);
            h.AddInt((int)shipment.Owner);
            h.AddInt(shipment.Source.ExtractorId);
            h.AddInt(shipment.Source.BuildingId);
            h.AddInt(shipment.DestinationBuildingId);
            h.AddInt((int)shipment.CargoType);
            h.AddInt(shipment.WagonCount);
            h.AddInt((int)shipment.Priority);
            h.AddInt((int)shipment.CutPolicy);
            h.AddBool(shipment.IsPaused);
            h.AddInt((int)shipment.Warning);
            h.AddBool(shipment.RouteBlockedCut);
            h.AddBool(shipment.RouteBlockedNoPath);
            h.AddInt(shipment.PathCost);
            AddPath(h, shipment.Waypoints);
            AddPath(h, shipment.Path);
            h.AddInt(shipment.CommittedRoadEdges.Count);
            foreach (HexEdge edge in shipment.CommittedRoadEdges) AddEdge(h, edge);
            h.AddInt(shipment._respawnTicks.Count);
            foreach (int ticks in shipment._respawnTicks) h.AddInt(ticks);

            foreach (ShipmentWagon wagon in shipment._wagons)
            {
                h.AddInt(wagon.Id);
                h.AddInt(wagon.ShipmentId);
                h.AddInt((int)wagon.State);
                h.AddInt(wagon.Cargo);
                AddHex(h, wagon.Position);
                AddPath(h, wagon.Path);
                h.AddInt(wagon.StepProgress);
                h.AddInt(wagon.CurrentStepCost);
                h.AddInt(wagon.TimerTicks);
                h.AddInt(wagon.TimerTotalTicks);
                h.AddInt(wagon.Targets.Count);
                foreach (Hex target in wagon.Targets) AddHex(h, target);
                h.AddLong(wagon.NextLegRetryTick);
            }
        }

        h.AddInt(_pendingRouteUpdates.Count);
        foreach (int pendingId in _pendingRouteUpdates) h.AddInt(pendingId);

        foreach (DropWagon wagon in _dropWagons)
        {
            h.AddInt(wagon.Id);
            h.AddInt((int)wagon.Owner);
            h.AddInt(wagon.SourceBuildingId);
            h.AddInt(wagon.DropPointBuildingId);
            AddHex(h, wagon.Target);
            AddHex(h, wagon.Position);
            AddPath(h, wagon.Path);
            h.AddInt(wagon.StepProgress);
            h.AddInt(wagon.CurrentStepCost);
            h.AddInt(wagon.FoodCargo);
            h.AddInt(wagon.TimberCargo);
            h.AddInt((int)wagon.Phase);
            h.AddInt(wagon.WaitTicksRemaining);
        }

        foreach (LootCrate crate in _lootCrates)
        {
            h.AddInt(crate.Id);
            AddHex(h, crate.Position);
            h.AddInt(crate.Food);
            h.AddInt(crate.Timber);
        }

    }

    private void HashRoads(StateHasher h)
    {
        foreach (RoadSegment segment in _roadsSorted())
        {
            AddEdge(h, segment.Edge);
            h.AddInt((int)segment.Owner);
            h.AddInt((int)segment.Kind);
            h.AddInt((int)segment.State);
            h.AddInt(segment.BuildCost);
            h.AddInt(segment.BuildTicksTotal);
            h.AddInt(segment.BuildTicksRemaining);
            h.AddBool(segment.IsCurrentWork);
            h.AddBool(segment.IsRepair);
            h.AddInt(segment.SabotageProgress);
            h.AddInt(segment.SabotageTicks);
        }

        foreach (RoadProject project in Roads.Projects.OrderBy(p => p.Id))
        {
            h.AddInt(project.Id);
            h.AddInt((int)project.Owner);
            h.AddInt(project.CurrentIndex);
            h.AddInt(project.Paid);
            h.AddInt(project.Items.Count);
            foreach (RoadWorkItem item in project.Items)
            {
                AddEdge(h, item.Edge);
                h.AddInt((int)item.Kind);
                h.AddInt(item.Cost);
                h.AddInt(item.Ticks);
            }
        }

    }

    private void HashCombat(StateHasher h)
    {
        foreach (int id in _engagedLastTick.OrderBy(id => id))
            h.AddInt(id);
    }

    private IEnumerable<RoadSegment> _roadsSorted() =>
        Roads.Segments.Values.OrderBy(s => s.Edge.A).ThenBy(s => s.Edge.B);

    private static void AddHex(StateHasher h, Hex hex)
    {
        h.AddInt(hex.Q);
        h.AddInt(hex.R);
    }

    private static void AddEdge(StateHasher h, HexEdge edge)
    {
        AddHex(h, edge.A);
        AddHex(h, edge.B);
    }

    private static void AddPath(StateHasher h, IReadOnlyList<Hex> path)
    {
        h.AddInt(path.Count);
        foreach (Hex hex in path) AddHex(h, hex);
    }

    // ------------------------------------------------------------ tick

    /// <summary>
    /// Advances exactly one fixed simulation tick. Systems run in a stable
    /// order: production, construction, squads, road works, sabotage, routes,
    /// shipment wagons, respawns, drop wagons, upgrades, raids, loot, warnings,
    /// building links and supply recomputation.
    /// </summary>
    public void Step()
    {
        TickCount++;
        if (Winner is not null)
        {
            _appliedCommands.Clear();
            return;
        }

        ApplyScheduledCommands();
        bool supplyDirty = false;
        bool networkChanged = false;
        _strikes.Clear();
        _buildingStrikes.Clear();

        long perfStart = PerfEnabled ? Stopwatch.GetTimestamp() : 0;

        foreach (Faction faction in PlayableFactions)
        {
            if (_aiControllers.TryGetValue(faction, out AiController? controller))
                controller.Tick(this);
        }
        if (PerfEnabled)
        {
            double aiMs = MsSince(perfStart);
            PerfAiMs += aiMs;
            if (aiMs > PerfAiMaxMs) PerfAiMaxMs = aiMs;
        }

        foreach (Extractor extractor in _extractors)
        {
            if (extractor.TickConstruction())
                Emit(SimEventKind.ExtractorCompleted, extractor.Owner, extractor.Def.Name, extractor.Position);
            if (extractor.Produce(Balance))
            {
                Emit(SimEventKind.ExtractorDepleted, extractor.Owner,
                    extractor.Def.Name, extractor.Position);
                if (extractor.Owner == Faction.Player)
                {
                    AddAlert(AlertKind.StockLow,
                        $"{extractor.Def.Name} depleted — no more production",
                        extractor.Position);
                }
            }
        }

        foreach (Building building in _buildings)
        {
            if (building.IsComplete) continue;
            building.TickConstruction();
            if (building.IsComplete) supplyDirty = true;
        }

        int stillTicksCap = Math.Max(
            Balance.Combat.ArcherStillTicksBeforeShot, Balance.Combat.BraceStillTicks);

        // Decide combined-group Attack-move holds before any squad advances,
        // so every member holds or advances on the same tick.
        _groupHoldScratch.Clear();
        foreach (Squad squad in _squads)
        {
            if (!squad.IsAlive || squad.GroupId <= 0 || !squad.IsMoving ||
                squad.MoveMode != SquadMoveMode.AttackMove)
                continue;
            if (_groupHoldScratch.ContainsKey(squad.GroupId)) continue;
            _groupHoldScratch[squad.GroupId] = GroupShouldHoldForCombat(squad);
        }

        foreach (Squad squad in _squads)
        {
            if (!squad.IsAlive) continue;

            squad.TickAttackCooldown();
            squad.TickDisengagePenalty();
            squad.TickChargeCooldown();
            squad.TickSlow();
            UpdateSquadSustenance(squad, ref supplyDirty);
            if (!squad.IsAlive) continue;

            // Attack-move units hold position while an enemy is in their
            // range and resume toward the target once the fight is clear.
            // Combined groups hold as a formation when any member can engage,
            // while each member still attacks with its own range and rules.
            if (squad.IsMoving && squad.MoveMode == SquadMoveMode.AttackMove)
            {
                bool hold = squad.GroupId > 0 &&
                            _groupHoldScratch.TryGetValue(squad.GroupId, out bool groupHold)
                    ? groupHold
                    : GroupShouldHoldForCombat(squad);
                squad.SetHoldingForCombat(hold);
            }

            bool advanced = false;
            if (squad.IsMoving && !squad.HoldingForCombat)
            {
                bool completedStep = AdvanceSquad(squad);
                advanced = true;
                if (completedStep && squad.Type == SquadType.Cavalry)
                    squad.AddChargeHexMoved();
            }

            if (advanced) squad.ResetStillTicks();
            else squad.TickStillTicks(stillTicksCap);

            if (!squad.IsMoving && squad.MoveMode != SquadMoveMode.Idle)
                squad.ClearMoveOrder();
            if (!squad.IsMoving && squad.IsChasingCombatTarget)
                squad.ClearCombatChase();
        }

        perfStart = PerfEnabled ? Stopwatch.GetTimestamp() : 0;
        TickCombat();
        if (PerfEnabled) PerfCombatMs += MsSince(perfStart);
        RemoveDeadSquads();
        perfStart = PerfEnabled ? Stopwatch.GetTimestamp() : 0;
        UpdateBattles();
        if (PerfEnabled)
        {
            PerfBattlesMs += MsSince(perfStart);
            PerfSamples++;
        }
        TickRecruiting();
        if (TickCapture())
        {
            supplyDirty = true;
            networkChanged = true;
        }

        if (TickRoadProjects())
            networkChanged = true;

        if (TickSabotage())
            networkChanged = true;

        if (_newRoadEdgesThisStep.Count > 0 || _routeAffectingRoadEdges.Count > 0)
            networkChanged = true; // supply coverage also depends on road state

        if (_newRoadEdgesThisStep.Count > 0)
            QueueAllShipmentRouteUpdates(); // new roads can improve any route
        else if (_routeAffectingRoadEdges.Count > 0)
            QueueAffectedShipmentRoutes(_routeAffectingRoadEdges);
        _newRoadEdgesThisStep.Clear();
        _routeAffectingRoadEdges.Clear();
        ProcessPendingShipmentRouteUpdates();

        foreach (Shipment shipment in ShipmentsInUpdateOrder())
            UpdateShipmentWagons(shipment, ref supplyDirty);

        TickWagonRespawns();

        for (int i = _dropWagons.Count - 1; i >= 0; i--)
            UpdateDropWagon(_dropWagons[i], ref supplyDirty);

        TickUpgradesAndConversions(ref supplyDirty);

        if (DestroyRaidedWagons())
            supplyDirty = true;

        UpdateLootPickup();

        UpdateAllShipmentWarnings(emitAlerts: true);
        UpdateBuildingLinks();
        if (supplyDirty || networkChanged)
        {
            perfStart = PerfEnabled ? Stopwatch.GetTimestamp() : 0;
            Supply.Recompute(_buildings);
            if (PerfEnabled) PerfSupplyMs += MsSince(perfStart);
        }
        UpdateStockLowAlerts();
    }

    private static double MsSince(long startTimestamp) =>
        (Stopwatch.GetTimestamp() - startTimestamp) * 1000.0 / Stopwatch.Frequency;

    private void UpdateSquadSustenance(Squad squad, ref bool supplyDirty)
    {
        SquadHungerState previousState = squad.HungerState;
        Building? feeder = FindFeedingBuilding(squad);
        squad.SetSupported(feeder is not null);

        if (squad.TickEatCounter(Balance.Squads.EatFoodEveryTicks))
        {
            int meal = squad.Def.MealSize;
            if (feeder is not null && feeder.FoodStock >= meal &&
                feeder.ConsumeFood(meal) == meal)
            {
                squad.EatFromField();
                supplyDirty = true;
            }
            else
            {
                squad.EatFromCarry(meal);
            }
        }

        squad.IsHeadingToSupply = IsHeadingToSupply(squad);
        squad.UpdateHungerTimer();

        if (squad.TicksWithoutFood >= Balance.Squads.HungryTicks &&
            (squad.TicksWithoutFood - Balance.Squads.HungryTicks) %
            Balance.Squads.StarveDamageEveryTicks == 0)
        {
            squad.ApplyStarvationDamage(Balance.Squads.StarveDamagePermille);
        }

        SquadHungerState currentState = squad.HungerState;
        if (squad.Owner == Faction.Player && currentState != previousState)
        {
            if (currentState == SquadHungerState.Hungry)
            {
                Emit(SimEventKind.SquadHungry, squad.Owner, squad.Name, squad.Position);
                AddAlert(AlertKind.ArmyHungry, $"Army hungry: {squad.Name} has no food", squad.Position);
            }
            else if (currentState == SquadHungerState.Starving)
            {
                Emit(SimEventKind.SquadStarving, squad.Owner, squad.Name, squad.Position);
            }
        }
    }

    private Building? FindFeedingBuilding(Squad squad)
    {
        Building? best = null;
        int bestDistance = int.MaxValue;

        foreach (Building building in _buildings)
        {
            if (!building.IsComplete ||
                building.Owner != squad.Owner ||
                building.FoodStock <= 0 ||
                !building.FieldHexes.Contains(squad.Position))
                continue;

            int distance = building.Position.DistanceTo(squad.Position);
            if (distance < bestDistance ||
                (distance == bestDistance && (best is null || building.Id < best.Id)))
            {
                best = building;
                bestDistance = distance;
            }
        }

        return best;
    }

    private bool IsHeadingToSupply(Squad squad)
    {
        if (!squad.IsMoving || squad.Path.Count == 0) return false;
        Hex destination = squad.Path[^1];

        foreach (Building building in _buildings)
        {
            if (!building.IsComplete ||
                building.Owner != squad.Owner ||
                building.FoodStock <= 0)
                continue;
            if (building.FieldHexes.Contains(destination)) return true;
        }

        return false;
    }

    private int GetSquadSpeed(Squad squad) =>
        MovementCosts.SquadSpeedPerTick(squad, Balance, applyPaceLimit: true, applyTransientEffects: true);

    /// <summary>Speed before any group pace cap, used to compute a new group's pace.</summary>
    private int GetSquadSpeedRaw(Squad squad) =>
        MovementCosts.SquadSpeedPerTick(squad, Balance, applyPaceLimit: false, applyTransientEffects: true);

    private int SquadProgressCost(Hex from, Hex to) =>
        HexPathfinder.SquadStepCost(Map, Balance, Roads, from, to);

    private bool AdvanceSquad(Squad squad)
    {
        int speed = GetGroupAwareSpeed(squad);
        return squad.Advance(SquadProgressCost, (_, _) => speed);
    }

    /// <summary>
    /// Speed used for movement. Combined group members are capped to their
    /// slowest active member each tick so a slowed, hungry or slower squad
    /// never tears the group apart.
    /// </summary>
    private int GetGroupAwareSpeed(Squad squad)
    {
        int speed = GetSquadSpeed(squad);
        if (squad.GroupId > 0)
        {
            foreach (Squad other in _squads)
            {
                if (other.Id == squad.Id || !other.IsAlive ||
                    other.GroupId != squad.GroupId)
                    continue;
                if (other.IsRouting || other.IsRetreating) continue;
                speed = Math.Min(speed, GetSquadSpeed(other));
            }
        }
        return Math.Max(1, speed);
    }

    /// <summary>An enemy squad close enough to stop an attack-move and fight.</summary>
    private bool EnemyInEngagementRange(Squad squad)
    {
        foreach (Squad other in _squads)
        {
            if (!other.IsAlive ||
                other.Owner == squad.Owner ||
                other.Owner == Faction.Neutral)
                continue;
            if (squad.Position.DistanceTo(other.Position) <= squad.Def.Range)
                return true;
        }
        return false;
    }

    private bool RemoveDeadSquads()
    {
        bool removed = false;
        for (int i = _squads.Count - 1; i >= 0; i--)
        {
            Squad squad = _squads[i];
            if (squad.IsAlive) continue;

            Emit(SimEventKind.SquadDied, squad.Owner, squad.Name, squad.Position);

            _squads.RemoveAt(i);
            _squadsById.Remove(squad.Id);
            removed = true;
        }
        return removed;
    }
}
