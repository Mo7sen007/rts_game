using BreadAndPowder.Protocol;
using System;
using System.Diagnostics;
using System.Linq;

namespace BreadAndPowder.Sim;

public sealed partial class Simulation
{
    // ------------------------------------------------------------ combat

    /// <summary>
    /// One combat tick: routing arrivals, auto/focus target selection, one attack
    /// per squad, simultaneous damage, rout checks and supplied healing.
    /// </summary>
    private void TickCombat()
    {
        UpdateRetreatArrivals();
        UpdateRoutArrivals();

        // Squads are stored in spawn (id) order and removals preserve it.
        _aliveScratch.Clear();
        foreach (Squad squad in _squads)
            if (squad.IsAlive)
                _aliveScratch.Add(squad);
        if (_aliveScratch.Count == 0) return;

        List<Squad> alive = _aliveScratch;
        _pendingUnits.Clear();
        _pendingBuildings.Clear();
        List<CombatStrike> pendingUnits = _pendingUnits;
        List<BuildingStrike> pendingBuildings = _pendingBuildings;

        foreach (Squad squad in alive)
        {
            if (squad.IsRouting || squad.IsRetreating)
            {
                squad.SetCombatTarget(0);
                squad.ClearFocusBuilding();
                continue;
            }

            // Plain Move means hold fire: no acquisition, no attacks. An
            // explicit focus/siege order clears the move mode first.
            if (squad.MoveMode == SquadMoveMode.Move)
            {
                squad.SetCombatTarget(0);
                continue;
            }

            int range = squad.Def.Range;
            Squad? target = null;
            Building? buildingTarget = null;
            bool chasing = false;

            if (squad.EngageTargetId > 0)
            {
                Squad? engagedTarget = GetSquad(squad.EngageTargetId);
                if (engagedTarget is null ||
                    !engagedTarget.IsAlive ||
                    engagedTarget.Owner == squad.Owner ||
                    engagedTarget.Owner == Faction.Neutral ||
                    engagedTarget.IsRouting)
                {
                    squad.ClearEngageTarget();
                    if (squad.IsChasingCombatTarget)
                        squad.ClearPath();
                }
            }

            // An explicit building order wins over auto-targeting.
            if (squad.FocusBuildingId > 0)
            {
                Building? focusedBuilding = GetBuilding(squad.FocusBuildingId);
                if (focusedBuilding is null ||
                    focusedBuilding.IsDestroyed ||
                    !focusedBuilding.IsComplete ||
                    focusedBuilding.Owner == squad.Owner)
                {
                    squad.ClearFocusBuilding();
                }
                else if (BuildingInRange(squad, focusedBuilding))
                {
                    buildingTarget = focusedBuilding;
                    if (GroupAnyMoving(squad)) ClearGroupPaths(squad);
                }
                else if (GroupInBuildingRange(squad, focusedBuilding))
                {
                    // A group mate (for example a catapult) is in range; hold
                    // the whole combined formation.
                    if (GroupAnyMoving(squad)) ClearGroupPaths(squad);
                    chasing = true;
                }
                else if (!squad.IsMoving && TickCount >= squad.NextFocusPathTick)
                {
                    // Chase a focused building; retry at most once a second so an
                    // unreachable target cannot trigger A* every tick. The id
                    // offset staggers retries so squads do not all search together.
                    squad.NextFocusPathTick = NextStaggeredPathRetryTick(squad.Id);
                    if (squad.GroupId > 0)
                    {
                        if (StartGroupChasePath(squad, focusedBuilding.Position))
                            chasing = true;
                    }
                    else
                    {
                        PathResult? chase = FindCachedPath(squad.Position, focusedBuilding.Position, wagon: false);
                        if (chase is not null)
                        {
                            squad.SetChasePath(chase.Path, SquadProgressCost);
                            chasing = true;
                        }
                    }
                }
            }

            if (buildingTarget is null && squad.FocusBuildingId == 0)
            {
                bool squadOrder = false;
                if (squad.FocusTargetId > 0)
                {
                    squadOrder = true;
                    Squad? focused = GetSquad(squad.FocusTargetId);
                    if (focused is null || !focused.IsAlive || focused.Owner == squad.Owner)
                    {
                        squad.ClearFocusTarget();
                        squadOrder = false;
                    }
                    else if (squad.Position.DistanceTo(focused.Position) <= range)
                    {
                        target = focused;
                        // Stop at attack range instead of walking into melee.
                        if (GroupAnyMoving(squad)) ClearGroupPaths(squad);
                    }
                    else if (GroupInSquadRange(squad, focused.Position))
                    {
                        // A combined group's ranged member is already in range;
                        // hold the formation so the group stays together.
                        if (GroupAnyMoving(squad)) ClearGroupPaths(squad);
                        chasing = true;
                    }
                    else if (!squad.IsMoving && TickCount >= squad.NextFocusPathTick)
                    {
                        // Chase a focused target that has moved out of range.
                        squad.NextFocusPathTick = NextStaggeredPathRetryTick(squad.Id);
                        if (squad.GroupId > 0)
                        {
                            if (StartGroupChasePath(squad, focused.Position))
                                chasing = true;
                        }
                        else
                        {
                            PathResult? chase = FindCachedPath(squad.Position, focused.Position, wagon: false);
                            if (chase is not null)
                            {
                                squad.SetChasePath(chase.Path, SquadProgressCost);
                                chasing = true;
                            }
                        }
                    }
                    else if (squad.IsMoving)
                    {
                        chasing = true;
                    }
                }

                if (!squadOrder)
                {
                    // Catapults prefer buildings; other units prefer enemy squads
                    // and only fall back to adjacent buildings.
                    if (squad.Type == SquadType.Catapult)
                        buildingTarget = NearestEnemyBuildingInRange(squad, BuildingRange(squad));

                    if (buildingTarget is null)
                        target = NearestEnemyInRange(squad, range);

                    // A squad that was attacked pulls toward its attacker when
                    // nothing is in its own range.
                    if (target is null && buildingTarget is null &&
                        squad.EngageTargetId > 0)
                    {
                        Squad? engaged = GetSquad(squad.EngageTargetId);
                        if (engaged is not null && engaged.IsAlive &&
                            engaged.Owner != squad.Owner &&
                            engaged.Owner != Faction.Neutral)
                        {
                            int engagedDistance = squad.Position.DistanceTo(engaged.Position);
                            if (engagedDistance <= range)
                            {
                                target = engaged;
                                if (GroupAnyMoving(squad)) ClearGroupPaths(squad);
                            }
                            else if (GroupInSquadRange(squad, engaged.Position))
                            {
                                if (GroupAnyMoving(squad)) ClearGroupPaths(squad);
                                chasing = true;
                            }
                            else if (!squad.IsMoving && TickCount >= squad.NextFocusPathTick)
                            {
                                squad.NextFocusPathTick = NextStaggeredPathRetryTick(squad.Id);
                                if (squad.GroupId > 0)
                                {
                                    if (StartGroupChasePath(squad, engaged.Position))
                                        chasing = true;
                                }
                                else
                                {
                                    PathResult? chase = FindCachedPath(squad.Position, engaged.Position, wagon: false);
                                    if (chase is not null)
                                    {
                                        squad.SetChasePath(chase.Path, SquadProgressCost);
                                        chasing = true;
                                    }
                                }
                            }
                            else if (squad.IsMoving)
                            {
                                chasing = true; // already walking toward the attacker
                            }
                        }
                    }

                    if (target is null && buildingTarget is null && !chasing)
                        buildingTarget = NearestEnemyBuildingInRange(squad, BuildingRange(squad));
                }
            }

            if (target is null && buildingTarget is null && !chasing)
                buildingTarget = NearestEnemyBuildingInRange(squad, BuildingRange(squad));

            squad.SetCombatTarget(target?.Id ?? 0);
            if (target is null && buildingTarget is null) continue;

            // One attack per cooldown window per squad. The timer ticks down
            // every simulation tick, so moving away and back cannot reset it.
            if (!squad.CanAttack) continue;

            // An archer needs a moment standing still after moving before it
            // can loose a ranged shot; adjacent melee does not need setup.
            if (target is not null &&
                squad.Type == SquadType.Archer &&
                squad.Position.DistanceTo(target.Position) > 1 &&
                squad.StillTicks < Balance.Combat.ArcherStillTicksBeforeShot)
                continue;

            int variance = 1000 - Balance.Combat.DamageVariancePermille +
                           Random.NextInt(0, Balance.Combat.DamageVariancePermille * 2 + 1);
            squad.StartAttackCooldown(Balance.Combat.AttackIntervalTicks);

            bool braceBonus = squad.Type == SquadType.Pikeman && squad.BraceBonusArmed;
            if (braceBonus)
                squad.ConsumeBraceBonus();

            if (target is not null)
            {
                int distance = squad.Position.DistanceTo(target.Position);
                bool chargeHit = false;
                bool chargeCancelled = false;
                if (squad.Type == SquadType.Cavalry)
                {
                    bool chargeReady =
                        squad.ChargeHexesMoved >= Balance.Combat.ChargeMinHexes &&
                        squad.ChargeCooldownTicks <= 0;
                    if (chargeReady)
                    {
                        squad.StartChargeCooldown(Balance.Combat.ChargeCooldownTicks);
                        if (IsBraced(target))
                            chargeCancelled = true;
                        else
                            chargeHit = true;
                    }
                    squad.ResetChargeHexes();
                }

                int damage = ComputeDamage(
                    squad, target, distance, variance, out CombatAttackKind kind,
                    chargeHit, braceBonus);
                pendingUnits.Add(new CombatStrike(
                    squad.Id,
                    target.Id,
                    squad.Owner,
                    target.Owner,
                    squad.Type,
                    target.Type,
                    kind,
                    squad.Position,
                    target.Position,
                    damage,
                    chargeCancelled));
            }
            else
            {
                if (squad.Type == SquadType.Cavalry)
                    squad.ResetChargeHexes();
                int damage = ComputeBuildingDamage(
                    squad, buildingTarget!, variance, out CombatAttackKind kind, braceBonus);
                pendingBuildings.Add(new BuildingStrike(
                    squad.Id,
                    buildingTarget!.Id,
                    squad.Owner,
                    kind,
                    squad.Position,
                    buildingTarget.Position,
                    damage));
            }
        }

        // Apply every hit at once: targeting above used the health at tick start.
        foreach (CombatStrike strike in pendingUnits)
        {
            Squad? attacker = GetSquad(strike.AttackerId);
            Squad? target = GetSquad(strike.TargetId);
            if (attacker is null || target is null) continue;

            // A braced pikeman that cancelled a charge gets a bonus on its
            // next hit; armed here so it cannot apply to this tick's strikes.
            if (strike.ChargeCancelled)
                target.ArmBraceBonus();

            target.ApplyCombatDamage(strike.DamageMilliPermille);
            attacker.MarkCombat(TickCount);
            target.MarkCombat(TickCount);

            // Volley pressure: archer arrows slow pikemen, refreshing only.
            if (attacker.Type == SquadType.Archer &&
                strike.Kind == CombatAttackKind.Arrow &&
                target.Type == SquadType.Pikeman)
                target.ApplySlow(Balance.Combat.VolleySlowTicks);

            // Being attacked pulls a squad into the fight: engage the attacker,
            // stop a plain Move / out-of-range focus chase, while
            // Attack-move keeps its order when the attacker is in range and an
            // active combat chase is not cleared by every hit.
            if (target.IsAlive && !target.IsRouting && !target.IsRetreating)
            {
                bool wasChasing = GroupAnyChasing(target);
                bool alreadyEngagingAttacker =
                    target.EngageTargetId == attacker.Id ||
                    target.FocusTargetId == attacker.Id ||
                    target.CombatTargetId == attacker.Id;
                bool droppedFocus = false;
                if (target.FocusTargetId > 0 && target.FocusTargetId != attacker.Id)
                {
                    Squad? focused = GetSquad(target.FocusTargetId);
                    if (focused is null || !focused.IsAlive ||
                        !GroupInSquadRange(target, focused.Position))
                    {
                        target.ClearFocusTarget();
                        droppedFocus = true;
                    }
                }
                target.Engage(attacker.Id);

                if (droppedFocus)
                {
                    ClearGroupPaths(target); // redirect the old focus chase
                }
                else if (!alreadyEngagingAttacker && !wasChasing)
                {
                    bool outOfReach = !GroupInSquadRange(target, attacker.Position);
                    bool mustStop = target.MoveMode == SquadMoveMode.Move || outOfReach;
                    if (mustStop)
                        ClearGroupPaths(target);
                }
            }

            if (!target.IsAlive)
                strike.TargetDied = true;
            _strikes.Add(strike);
        }

        var destroyed = new List<Building>();
        foreach (BuildingStrike strike in pendingBuildings)
        {
            Squad? squad = GetSquad(strike.AttackerId);
            Building? building = GetBuilding(strike.BuildingId);
            if (squad is null || building is null) continue;

            building.ApplyDamage(strike.DamageMilliHp);
            squad.MarkCombat(TickCount);
            if (building.IsDestroyed)
            {
                strike.BuildingDestroyed = true;
                if (!destroyed.Contains(building)) destroyed.Add(building);
            }
            _buildingStrikes.Add(strike);
        }

        foreach (Building building in destroyed)
            DestroyBuilding(building);

        foreach (Squad squad in alive)
        {
            if (!squad.IsAlive) continue;

            // Squads no longer auto-rout when losing. They either die or the
            // player explicitly orders a retreat.
            HealOutOfCombat(squad);
        }
    }

    /// <summary>Catapults can bombard buildings from range; everyone else must be adjacent.</summary>
    private static int BuildingRange(Squad squad) =>
        squad.Type == SquadType.Catapult ? squad.Def.Range : 1;

    private static bool BuildingInRange(Squad squad, Building building) =>
        squad.Position.DistanceTo(building.Position) <= BuildingRange(squad);

    private Building? NearestEnemyBuildingInRange(Squad squad, int range)
    {
        // Standing on an enemy building is a capture, not a siege: do not
        // auto-attack that building or its neighbours. A Ctrl + right-click
        // attack order sets FocusBuildingId and still takes priority.
        foreach (Building occupied in _buildings)
        {
            if (occupied.IsComplete &&
                !occupied.IsDestroyed &&
                occupied.Owner != squad.Owner &&
                occupied.Owner != Faction.Neutral &&
                occupied.Position == squad.Position)
                return null;
        }

        Building? best = null;
        int bestDistance = int.MaxValue;

        foreach (Building building in _buildings)
        {
            if (!building.IsComplete ||
                building.IsDestroyed ||
                building.Owner == squad.Owner ||
                building.Owner == Faction.Neutral)
                continue;
            // Standing on a building captures it; only an explicit siege
            // order (FocusBuildingId) should damage it from that hex.
            if (building.Position == squad.Position &&
                squad.FocusBuildingId != building.Id)
                continue;
            int distance = squad.Position.DistanceTo(building.Position);
            if (distance > range) continue;
            if (distance < bestDistance ||
                (distance == bestDistance && (best is null || building.Id < best.Id)))
            {
                best = building;
                bestDistance = distance;
            }
        }

        return best;
    }

    private int ComputeBuildingDamage(
        Squad attacker,
        Building building,
        int variancePermille,
        out CombatAttackKind kind,
        bool braceBonus = false)
    {
        CombatRules rules = Balance.Combat;
        long milliHp;

        if (attacker.Def.BuildingDamagePerSecond > 0)
        {
            kind = CombatAttackKind.Catapult;
            milliHp = (long)attacker.Def.BuildingDamagePerSecond * 1000L *
                      rules.AttackIntervalTicks / Balance.TicksPerSecond;
            milliHp = milliHp * variancePermille / 1000;
            milliHp = milliHp * AttackerDamageFactor(attacker) / 1000;
        }
        else
        {
            kind = CombatAttackKind.Melee;
            milliHp = (long)attacker.Def.DamagePerSecond * 1000L *
                      rules.AttackIntervalTicks / Balance.TicksPerSecond;
            milliHp = milliHp * variancePermille / 1000;
            milliHp = milliHp * rules.BuildingDamagePermille / 1000;
            milliHp = milliHp * AttackerDamageFactor(attacker) / 1000;
            milliHp = milliHp * attacker.Def.MeleeDamagePermille / 1000;
        }

        if (braceBonus)
            milliHp = milliHp * rules.BraceDamagePermille / 1000;

        return (int)Math.Min(int.MaxValue, Math.Max(1, milliHp));
    }

    private bool HasFriendlyTownNear(Squad squad)
    {
        int radius = Balance.Combat.TownWallRadius;
        foreach (Building building in _buildings)
        {
            if (!building.IsComplete ||
                building.IsDestroyed ||
                building.Owner != squad.Owner ||
                !building.Def.IsSettlement)
                continue;
            if (squad.Position.DistanceTo(building.Position) <= radius) return true;
        }
        return false;
    }

    private void DestroyBuilding(Building building)
    {
        if (!_buildings.Remove(building)) return;
        _buildingsById.Remove(building.Id);
        _buildingsByHex.Remove(building.Position);

        foreach (Squad squad in _squads)
        {
            if (squad.FocusBuildingId == building.Id)
                squad.ClearFocusBuilding();
        }

        if (building.Def.IsSettlement)
        {
            building.ClearRecruitQueue();
            building.SetRallyPoint(null);
        }

        Emit(SimEventKind.BuildingDestroyed, building.Owner, building.Def.Name, building.Position);
        if (building.Owner == Faction.Player)
            AddAlert(
                AlertKind.BuildingDestroyed,
                $"{building.Def.Name} destroyed!",
                building.Position);

        RefreshLogistics(networkChanged: false, emitAlerts: false);

        // Shipments whose endpoint was destroyed freeze instead of delivering
        // cargo into rubble or silently vanishing it.
        foreach (Shipment shipment in _shipments)
        {
            bool destinationGone = GetBuilding(shipment.DestinationBuildingId) is null;
            bool sourceGone = !shipment.Source.IsExtractor &&
                              GetBuilding(shipment.Source.BuildingId) is null;
            if (destinationGone || sourceGone)
            {
                shipment.RouteBlockedNoPath = true;
                shipment.RouteBlockedCut = false;
            }
        }
    }

    private Squad? NearestEnemyInRange(Squad squad, int range)
    {
        Squad? best = null;
        int bestDistance = int.MaxValue;

        foreach (Squad other in _squads)
        {
            if (!other.IsAlive || other.Owner == squad.Owner) continue;
            int distance = squad.Position.DistanceTo(other.Position);
            if (distance > range) continue;
            if (distance < bestDistance ||
                (distance == bestDistance && (best is null || other.Id < best.Id)))
            {
                best = other;
                bestDistance = distance;
            }
        }

        return best;
    }

    private int ComputeDamage(
        Squad attacker,
        Squad target,
        int distance,
        int variancePermille,
        out CombatAttackKind kind,
        bool chargeHit = false,
        bool braceBonus = false)
    {
        DamageBreakdown breakdown = ComputeDamageBreakdown(
            attacker, target, distance, variancePermille, chargeHit, braceBonus, factors: null);
        kind = breakdown.Kind;
        return breakdown.FinalMilliPermille;
    }

    /// <summary>
    /// Damage with named multipliers. Hot path passes no factor list; previews
    /// pass one so explanations come from the same numbers that were applied.
    /// Integer order/rounding is identical to the original sequential formula.
    /// </summary>
    internal DamageBreakdown ComputeDamageBreakdown(
        Squad attacker,
        Squad target,
        int distance,
        int variancePermille,
        bool chargeHit = false,
        bool braceBonus = false,
        List<DamageFactor>? factors = null)
    {
        CombatRules rules = Balance.Combat;

        // HP/s scaled to one hit every AttackIntervalTicks, in thousandths of a
        // health-permille (100 HP = 1000 permille). DPS is unchanged.
        long milli = (long)attacker.Def.DamagePerSecond * 10L * 1000L *
                     rules.AttackIntervalTicks / Balance.TicksPerSecond;
        ApplyDamageFactor(ref milli, variancePermille, factors, "Variance");

        if (attacker.Def.Counters == target.Type)
            ApplyDamageFactor(ref milli, rules.CounterDamagePermille, factors,
                "Counter", target.Def.Name);
        else if (target.Def.Counters == attacker.Type)
            ApplyDamageFactor(ref milli, rules.CounteredDamagePermille, factors,
                "Countered", target.Def.Name);

        if (chargeHit)
            ApplyDamageFactor(ref milli, rules.ChargeDamagePermille, factors, "Charge");
        if (braceBonus)
            ApplyDamageFactor(ref milli, rules.BraceDamagePermille, factors, "BraceBonus");

        ApplyDamageFactor(ref milli, AttackerDamageFactor(attacker), factors, "AttackerCondition");

        if (target.HungerState == SquadHungerState.Normal)
            ApplyDamageFactor(ref milli, rules.SuppliedDefensePermille, factors, "SuppliedDefense");

        if (HasFriendlyTownNear(target))
            ApplyDamageFactor(ref milli, rules.TownWallDefensePermille, factors, "TownWallDefense");

        TerrainDef? terrain = Map.TerrainAt(target.Position);
        if (terrain is not null)
            ApplyDamageFactor(ref milli, 1000 - terrain.DefensePermille, factors,
                "TerrainDefense", terrain.Name);

        TerrainDef? attackerTerrain = Map.TerrainAt(attacker.Position);
        if (attackerTerrain is not null &&
            attacker.Def.FavoredTerrain == attackerTerrain.Code &&
            attacker.Def.FavoredTerrainDamagePermille != 1000)
            ApplyDamageFactor(ref milli, attacker.Def.FavoredTerrainDamagePermille, factors,
                "FavoredTerrain", attackerTerrain.Name);

        if (target.IsRetreating)
            ApplyDamageFactor(ref milli, rules.RetreatDamageTakenPermille, factors, "Retreating");

        if (target.DisengagePenaltyTicks > 0)
            ApplyDamageFactor(ref milli, rules.MoveOutOfMeleeDamageTakenPermille, factors, "Disengaging");

        // Only the target being adjacent makes an archer fight in melee.
        bool inMelee = distance <= 1;
        if (inMelee)
            ApplyDamageFactor(ref milli, attacker.Def.MeleeDamagePermille, factors, "Melee");

        CombatAttackKind kind = attacker.Type switch
        {
            SquadType.Archer => inMelee ? CombatAttackKind.Melee : CombatAttackKind.Arrow,
            SquadType.Cavalry => chargeHit ? CombatAttackKind.Charge : CombatAttackKind.Melee,
            SquadType.Catapult => CombatAttackKind.Catapult,
            _ => CombatAttackKind.Melee,
        };

        milli = Math.Max(1, milli);
        int finalDamage = (int)Math.Min(int.MaxValue, milli);
        return new DamageBreakdown(
            finalDamage, kind,
            factors is null ? Array.Empty<DamageFactor>() : factors);
    }

    private static void ApplyDamageFactor(
        ref long milli, int permille, List<DamageFactor>? factors, string key, string? detail = null)
    {
        milli = milli * permille / 1000;
        if (factors is not null && permille != 1000)
            factors.Add(new DamageFactor(key, permille, detail));
    }

    private int AttackerDamageFactor(Squad attacker) => attacker.HungerState switch
    {
        SquadHungerState.Normal => Balance.Combat.SuppliedDamagePermille,
        SquadHungerState.Hungry => Balance.Combat.HungryDamagePermille,
        SquadHungerState.Starving => Balance.Combat.StarvingDamagePermille,
        _ => 1000,
    };

    /// <summary>
    /// Damage preview with no seeded variance, for UI explanations and tests.
    /// Returns thousandths of a health-permille per tick.
    /// </summary>
    internal int PreviewDamageMilli(int attackerId, int targetId, out CombatAttackKind kind)
    {
        Squad? attacker = GetSquad(attackerId);
        Squad? target = GetSquad(targetId);
        if (attacker is null || target is null)
        {
            kind = CombatAttackKind.Melee;
            return 0;
        }

        return ComputeDamage(
            attacker,
            target,
            attacker.Position.DistanceTo(target.Position),
            1000,
            out kind);
    }

    /// <summary>
    /// Preview which side of a duel is favoured, based on per-hit damage with
    /// current modifiers and the number of hits needed to rout. Read-only.
    /// </summary>
    public CombatAdvantagePreview PreviewAdvantage(int attackerId, int targetId)
    {
        Squad? attacker = GetSquad(attackerId);
        Squad? target = GetSquad(targetId);
        if (attacker is null || target is null ||
            !attacker.IsAlive || !target.IsAlive ||
            attacker.Owner == target.Owner)
            return new CombatAdvantagePreview(
                CombatAdvantageSide.Even, 0, 0, 0, 0, Array.Empty<string>());

        CombatRules rules = Balance.Combat;
        int distance = attacker.Position.DistanceTo(target.Position);

        bool chargeHit = attacker.Type == SquadType.Cavalry &&
                         attacker.ChargeHexesMoved >= rules.ChargeMinHexes &&
                         attacker.ChargeCooldownTicks <= 0 &&
                         !IsBraced(target);
        bool attackerBrace = attacker.Type == SquadType.Pikeman && attacker.BraceBonusArmed;
        var attackerFactors = new List<DamageFactor>();
        DamageBreakdown attackerBreakdown = ComputeDamageBreakdown(
            attacker, target, distance, 1000, chargeHit, attackerBrace, attackerFactors);
        int attackerDamage = attackerBreakdown.FinalMilliPermille;
        int defenderDamage = ComputeDamage(
            target, attacker, distance, 1000, out _, false,
            target.Type == SquadType.Pikeman && target.BraceBonusArmed);

        int attackerTicks = TicksToRout(target, attackerDamage);
        int defenderTicks = TicksToRout(attacker, defenderDamage);
        CombatAdvantageSide side = attackerTicks < defenderTicks
            ? CombatAdvantageSide.Attacker
            : attackerTicks > defenderTicks
                ? CombatAdvantageSide.Defender
                : CombatAdvantageSide.Even;

        var reasons = new List<string>();
        foreach (DamageFactor factor in attackerFactors)
        {
            switch (factor.Key)
            {
                case "Counter":
                    reasons.Add($"{attacker.Def.Name} counter {factor.Detail}");
                    break;
                case "Countered":
                    reasons.Add($"{attacker.Def.Name} are countered by {factor.Detail}");
                    break;
                case "Charge":
                    reasons.Add("charge ready");
                    break;
                case "BraceBonus":
                    reasons.Add("brace bonus ready");
                    break;
                case "FavoredTerrain":
                    reasons.Add($"{factor.Detail} favours {attacker.Def.Name}");
                    break;
                case "TerrainDefense":
                    if (factor.Detail is not null)
                    {
                        int defense = 1000 - factor.Permille;
                        if (defense != 0)
                            reasons.Add($"{target.Def.Name} on {factor.Detail} ({defense / 10}% defence)");
                    }
                    break;
            }
        }
        if (IsBraced(target)) reasons.Add("pikemen are braced");
        if (attacker.SlowTicksRemaining > 0) reasons.Add("your squad is slowed");
        if (target.SlowTicksRemaining > 0) reasons.Add("target is slowed");
        if (attacker.HungerState != SquadHungerState.Normal) reasons.Add("your squad is hungry");
        if (target.HungerState != SquadHungerState.Normal) reasons.Add("target is hungry");
        if (attacker.IsRetreating) reasons.Add("your squad is retreating");
        if (target.IsRetreating) reasons.Add("target is retreating");

        return new CombatAdvantagePreview(
            side, attackerDamage, defenderDamage,
            attackerTicks, defenderTicks, reasons);
    }

    private int TicksToRout(Squad target, int damageMilliPermille)
    {
        if (damageMilliPermille <= 0) return int.MaxValue;
        int remaining = Math.Max(1, target.HealthPermille);
        long hits = ((long)remaining * 1000L + damageMilliPermille - 1) / damageMilliPermille;
        long ticks = hits * Balance.Combat.AttackIntervalTicks;
        return (int)Math.Min(int.MaxValue, ticks);
    }

    /// <summary>
    /// True while a pikeman has stood still long enough to brace against a charge.
    /// </summary>
    public bool IsBraced(Squad squad) =>
        squad.Type == SquadType.Pikeman &&
        !squad.IsRouting &&
        !squad.IsRetreating &&
        squad.StillTicks >= Balance.Combat.BraceStillTicks;

    private void HealOutOfCombat(Squad squad)
    {
        if (squad.HungerState != SquadHungerState.Normal) return;
        if (squad.HealthPermille >= squad.MaxHealthPermille) return;
        if (TickCount - squad.LastCombatTick < Balance.Combat.OutOfCombatTicks) return;

        // 1 HP = 10 health-permille, so 2 HP/s is 20 permille/s.
        int perTick = Balance.Combat.RegenPerSecond * 10 / Balance.TicksPerSecond;
        squad.Heal(Math.Max(0, perTick));
    }

    /// <summary>Nearest friendly building with a valid path, used by routs and retreats.</summary>
    private Building? FindFriendlyFallback(Squad squad, out PathResult? path)
    {
        path = null;

        foreach (Building building in _buildings
                     .Where(b => b.IsComplete && b.Owner == squad.Owner)
                     .OrderBy(b => b.Position.DistanceTo(squad.Position))
                     .ThenBy(b => b.Id))
        {
            PathResult? candidate = FindCachedPath(squad.Position, building.Position, wagon: false);
            if (candidate is null) continue;
            path = candidate;
            return building;
        }

        return null;
    }

    private void UpdateRoutArrivals()
    {
        foreach (Squad squad in _squads)
        {
            if (!squad.IsRouting || squad.IsMoving) continue;
            squad.ClearRout();
        }
    }

    private void UpdateRetreatArrivals()
    {
        foreach (Squad squad in _squads)
        {
            if (!squad.IsRetreating || squad.IsMoving) continue;
            squad.ClearRetreat();
        }
    }

    /// <summary>
    /// Rebuilds battle clusters from squads that currently have a target in
    /// range or were in combat within the battle linger window. A cluster is
    /// any connected group of engaged squads within <see cref="CombatRules.BattleRadius"/>.
    /// </summary>
    private void UpdateBattles()
    {
        _battles.Clear();
        _engagedScratch.Clear();

        int linger = Balance.Combat.BattleLingerTicks;
        foreach (Squad squad in _squads)
        {
            if (!squad.IsAlive || squad.IsRouting || squad.IsRetreating) continue;
            bool engaged = squad.CombatTargetId > 0 ||
                           (squad.LastCombatTick > 0 &&
                            TickCount - squad.LastCombatTick <= linger);
            if (engaged) _engagedScratch.Add(squad.Id);
        }

        _engagedSquadsScratch.Clear();
        foreach (Squad squad in _squads)
            if (squad.IsAlive && _engagedScratch.Contains(squad.Id))
                _engagedSquadsScratch.Add(squad);

        _visitedScratch.Clear();
        List<Squad> engagedSquads = _engagedSquadsScratch;

        foreach (Squad seed in engagedSquads)
        {
            if (_visitedScratch.Contains(seed.Id)) continue;

            _clusterScratch.Clear();
            _clusterQueue.Clear();
            _visitedScratch.Add(seed.Id);
            _clusterScratch.Add(seed);
            _clusterQueue.Enqueue(seed);

            while (_clusterQueue.Count > 0)
            {
                Squad current = _clusterQueue.Dequeue();
                foreach (Squad other in engagedSquads)
                {
                    if (_visitedScratch.Contains(other.Id)) continue;
                    if (current.Position.DistanceTo(other.Position) > Balance.Combat.BattleRadius)
                        continue;
                    _visitedScratch.Add(other.Id);
                    _clusterScratch.Add(other);
                    _clusterQueue.Enqueue(other);
                }
            }

            int playerCount = 0;
            int enemyCount = 0;
            int playerHealth = 0;
            int enemyHealth = 0;
            bool anyNew = false;
            foreach (Squad member in _clusterScratch)
            {
                if (member.Owner == Faction.Player)
                {
                    playerCount++;
                    playerHealth += member.HealthPermille;
                }
                else if (member.Owner == Faction.Enemy)
                {
                    enemyCount++;
                    enemyHealth += member.HealthPermille;
                }
                if (!_engagedLastTick.Contains(member.Id))
                    anyNew = true;
            }
            if (playerCount == 0 || enemyCount == 0) continue;

            // Participant ids are already in ascending order: squads are stored
            // in spawn order and the cluster was filled in that order.
            var participantIds = new int[_clusterScratch.Count];
            for (int i = 0; i < _clusterScratch.Count; i++)
                participantIds[i] = _clusterScratch[i].Id;
            Hex center = _clusterScratch[0].Position;

            _battles.Add(new Battle(
                participantIds,
                center,
                playerHealth,
                enemyHealth,
                playerCount,
                enemyCount));

            if (anyNew)
            {
                Emit(SimEventKind.BattleStarted, Faction.Player, "Battle", center);
                AddAlert(
                    AlertKind.BattleStarted,
                    $"Battle started: {playerCount} vs {enemyCount}",
                    center);
            }
        }

        // Swap scratch <-> last tick so neither set is reallocated; the old
        // last-tick set becomes next tick's scratch and is cleared on entry.
        HashSet<int> previous = _engagedLastTick;
        _engagedLastTick = _engagedScratch;
        _engagedScratch = previous;
        _engagedScratch.Clear();
    }

    // ------------------------------------------------------------ capture

    private bool TryGetUncontestedAttacker(
        Faction owner, Hex position, out Faction attacker)
    {
        attacker = Faction.Neutral;
        foreach (Squad squad in _squads)
        {
            if (!squad.IsAlive || squad.Position != position) continue;
            if (squad.IsRouting || squad.IsRetreating) continue;
            if (squad.Owner == owner)
                return false; // a defender on the hex blocks/resets capture
            if (squad.Owner != Faction.Neutral)
                attacker = squad.Owner;
        }
        return attacker != Faction.Neutral;
    }

    /// <summary>
    /// Captures buildings and extractors by occupation. An enemy squad alone
    /// on the structure hex for <see cref="AiRules.CaptureTicks"/> flips its
    /// ownership. Any defending squad on the hex, or the attacker leaving,
    /// resets progress. Capturing a capital wins the match.
    /// </summary>
    private bool TickCapture()
    {
        if (Winner is not null) return false;

        bool changed = false;
        int captureTicks = Balance.Ai.CaptureTicks;
        foreach (Building building in _buildings.ToList())
        {
            if (!building.IsComplete || building.IsDestroyed ||
                building.Owner is not (Faction.Player or Faction.Enemy))
            {
                building.ResetCaptureProgress();
                continue;
            }

            if (!TryGetUncontestedAttacker(building.Owner, building.Position, out Faction attacker))
            {
                if (building.CaptureProgressTicks > 0)
                    building.ResetCaptureProgress();
                continue;
            }

            Faction capturer = attacker;
            if (!building.TryAdvanceCapture(capturer, captureTicks)) continue;

            Faction oldOwner = building.Owner;
            bool wasCapital = building.Def.IsCapital;
            string name = building.Def.Name;
            Hex position = building.Position;
            building.CaptureBy(capturer);
            changed = true;

            Emit(SimEventKind.BuildingCaptured, capturer, name, position);
            if (oldOwner == Faction.Player)
                AddAlert(AlertKind.BuildingCaptured, $"{name} was captured!", position);

            if (wasCapital)
            {
                Winner = capturer;
                Emit(SimEventKind.MatchWon, capturer, "Victory", position);
                return true;
            }
        }

        foreach (Extractor extractor in _extractors.ToList())
        {
            if (!extractor.IsComplete)
            {
                extractor.ResetCaptureProgress();
                continue;
            }

            if (!TryGetUncontestedAttacker(extractor.Owner, extractor.Position, out Faction attacker))
            {
                if (extractor.CaptureProgressTicks > 0)
                    extractor.ResetCaptureProgress();
                continue;
            }

            Faction capturer = attacker;
            if (!extractor.TryAdvanceCapture(capturer, captureTicks)) continue;

            Faction oldOwner = extractor.Owner;
            string name = extractor.Def.Name;
            Hex position = extractor.Position;
            extractor.CaptureBy(capturer);
            changed = true;

            Emit(SimEventKind.BuildingCaptured, capturer, name, position);
            if (oldOwner == Faction.Player)
                AddAlert(AlertKind.BuildingCaptured, $"{name} was captured!", position);

            // The previous owner may no longer haul from a captured extractor.
            foreach (Shipment shipment in _shipments)
            {
                if (shipment.Owner == capturer) continue;
                if (!shipment.Source.IsExtractor || shipment.Source.ExtractorId != extractor.Id)
                    continue;
                shipment.RouteBlockedNoPath = true;
                shipment.RouteBlockedCut = false;
            }
        }
        return changed;
    }
}
