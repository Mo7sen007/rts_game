using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using BreadAndPowder.Protocol;

namespace BreadAndPowder.Sim;

public sealed partial class AiController
{
    // ------------------------------------------------------------ tactics

    private void RunTactics(Simulation sim)
    {
        if (sim.Winner is not null) return;
        AiRules rules = sim.Balance.Ai;

        foreach (Squad squad in sim.Squads)
        {
            if (!squad.IsAlive || squad.Owner != Owner) continue;
            if (squad.IsRouting || squad.IsRetreating) continue;
            if (!TrySpend(1)) return;

            if (squad.HungerState != SquadHungerState.Normal)
            {
                HandleHungry(sim, squad);
                continue;
            }

            Battle? battle = FindBattle(sim, squad.Id);
            if (battle is not null)
            {
                int mine = Owner == Faction.Player ? battle.PlayerHealth : battle.EnemyHealth;
                int theirs = Owner == Faction.Player ? battle.EnemyHealth : battle.PlayerHealth;
                if (theirs > 0 && mine * 1000 < theirs * rules.RetreatRatioPermille)
                {
                    sim.SubmitCommand(Commands.Retreat(Owner, new[] { squad.Id }));
                    continue;
                }
            }

            // Do not pull a capturing squad off the structure hex just to chase
            // a distant target; it still auto-fights enemies inside its range.
            if (IsOnCapturableStructure(sim, squad.Position)) continue;

            FocusCounterTarget(sim, squad);
        }

        ReinforceBattles(sim);
        if (Stance == AiStance.Defend)
        {
            DefendTown(sim);
            return;
        }
        RunExpedition(sim);
        RunRaids(sim);
        RunSiege(sim);
    }

    private Battle? FindBattle(Simulation sim, int squadId)
    {
        foreach (Battle battle in sim.Battles)
            foreach (int id in battle.ParticipantIds)
                if (id == squadId)
                    return battle;
        return null;
    }

    private void FocusCounterTarget(Simulation sim, Squad squad)
    {
        int radius = sim.Balance.Ai.SearchRadius;
        Squad? best = null;
        int bestScore = int.MinValue;

        // Cavalry should not charge braced pikemen. If it is already chasing
        // one, clear the focus with a hold-position attack-move.
        if (squad.Type == SquadType.Cavalry &&
            squad.FocusTargetId > 0 &&
            sim.GetSquad(squad.FocusTargetId) is { IsAlive: true } currentFocus &&
            sim.IsBraced(currentFocus))
        {
            sim.SubmitCommand(Commands.GroupMove(
                Owner, new[] { squad.Id }, squad.Position, SquadMoveMode.AttackMove));
        }

        foreach (Squad enemy in sim.Squads)
        {
            if (!enemy.IsAlive || enemy.Owner == Owner || enemy.Owner == Faction.Neutral) continue;
            if (squad.Type == SquadType.Cavalry && sim.IsBraced(enemy)) continue;
            int distance = squad.Position.DistanceTo(enemy.Position);
            if (distance > radius) continue;

            int score = -distance * 40;
            if (squad.Def.Counters == enemy.Type) score += 1000;
            else if (enemy.Def.Counters == squad.Type) score -= 800;
            if (distance <= squad.Def.Range) score += 200;
            if (enemy.MaxHealthPermille > 0)
                score += (enemy.MaxHealthPermille - enemy.HealthPermille) * 1000 /
                         enemy.MaxHealthPermille / 4;

            if (score > bestScore ||
                (score == bestScore && best is not null && enemy.Id < best.Id))
            {
                bestScore = score;
                best = enemy;
            }
        }

        if (best is null) return;
        if (best.Id == squad.FocusTargetId || best.Id == squad.CombatTargetId) return;
        sim.SubmitCommand(Commands.FocusSquad(Owner, new[] { squad.Id }, best.Id));
    }

    private void ReinforceBattles(Simulation sim)
    {
        AiRules rules = sim.Balance.Ai;
        foreach (Battle battle in sim.Battles)
        {
            int mine = Owner == Faction.Player ? battle.PlayerHealth : battle.EnemyHealth;
            int theirs = Owner == Faction.Player ? battle.EnemyHealth : battle.PlayerHealth;
            if (theirs <= 0 || mine * 1000 < theirs * rules.ReinforcePermille) continue;

            int committed = 0;
            foreach (Squad squad in sim.Squads)
            {
                if (committed >= 2) break;
                if (!squad.IsAlive ||
                    squad.Owner != Owner ||
                    squad.IsRouting ||
                    squad.IsRetreating ||
                    squad.IsMoving)
                    continue;
                if (FindBattle(sim, squad.Id) is not null) continue;
                if (squad.Position.DistanceTo(battle.Center) > rules.ReinforceRadius) continue;
                if (squad.Type == SquadType.Cavalry &&
                    BracedPikemanNear(sim, battle.Center, rules.SearchRadius))
                    continue;
                if (IsTownReserve(sim, squad)) continue;
                if (!CanReachAndFeed(sim, squad, battle.Center, 0)) continue;
                if (!TrySpend(10)) return;
                sim.SubmitCommand(Commands.GroupMove(
                    Owner, new[] { squad.Id }, battle.Center, SquadMoveMode.AttackMove));
                committed++;
            }
        }
    }

    private bool IsTownReserve(Simulation sim, Squad squad)
    {
        Building? town = OwnTown(sim);
        if (town is null) return false;
        if (squad.Position.DistanceTo(town.Position) > 2) return false;
        int threat = int.MaxValue;
        foreach (Squad enemy in sim.Squads)
        {
            if (!enemy.IsAlive || enemy.Owner == Owner || enemy.Owner == Faction.Neutral) continue;
            threat = Math.Min(threat, enemy.Position.DistanceTo(town.Position));
        }
        return threat <= sim.Balance.Ai.ThreatRadius + 2;
    }

    private Building? OwnTown(Simulation sim)
    {
        Building? town = null;
        foreach (Building building in sim.Buildings)
        {
            if (building.Owner == Owner &&
                building.IsComplete &&
                building.Def.IsSettlement &&
                (town is null || building.Id < town.Id))
                town = building;
        }
        return town;
    }

    // ------------------------------------------------------------ movement objectives

    private bool IsOnCapturableStructure(Simulation sim, Hex position)
    {
        if (sim.ExtractorAt(position) is { IsComplete: true } extractor &&
            extractor.Owner != Owner)
            return true;
        if (sim.BuildingAt(position) is { IsComplete: true, IsDestroyed: false } building &&
            building.Owner != Owner && building.Owner != Faction.Neutral)
            return true;
        return false;
    }

    private bool IsCapturableTarget(Simulation sim, Hex position)
    {
        if (sim.ExtractorAt(position) is { IsComplete: true } extractor &&
            extractor.Owner != Owner && !extractor.IsDepleted)
            return true;
        if (sim.BuildingAt(position) is { IsComplete: true, IsDestroyed: false } building &&
            building.Owner != Owner && building.Owner != Faction.Neutral &&
            !building.Def.IsDropPoint)
            return true;
        return false;
    }

    private bool IsOnRaid(Simulation sim, Squad squad) =>
        _raidSquadId == squad.Id && sim.TickCount < _raidUntilTick;

    private Hex? PickExpeditionTarget(Simulation sim, Building town)
    {
        var candidates = new List<(int Distance, int Kind, int Id, Hex Position)>();
        foreach (Extractor extractor in sim.Extractors)
        {
            if (extractor.Owner == Owner || !extractor.IsComplete || extractor.IsDepleted)
                continue;
            if (!sim.Map.IsPassable(extractor.Position)) continue;
            candidates.Add((town.Position.DistanceTo(extractor.Position), 0,
                extractor.Id, extractor.Position));
        }
        foreach (Building building in sim.Buildings)
        {
            if (building.Owner == Owner || building.Owner == Faction.Neutral ||
                !building.IsComplete || building.IsDestroyed ||
                building.Def.IsDropPoint)
                continue;
            if (!sim.Map.IsPassable(building.Position)) continue;
            candidates.Add((town.Position.DistanceTo(building.Position), 1,
                building.Id, building.Position));
        }
        if (candidates.Count == 0) return null;

        candidates.Sort(static (a, b) =>
        {
            int byDistance = a.Distance.CompareTo(b.Distance);
            if (byDistance != 0) return byDistance;
            int byKind = a.Kind.CompareTo(b.Kind);
            if (byKind != 0) return byKind;
            return a.Id.CompareTo(b.Id);
        });

        foreach ((_, _, _, Hex position) in candidates)
        {
            if (CachedPath(sim, town.Position, position, wagon: false) is null)
                continue;
            return position;
        }
        return null;
    }

    private void RunExpedition(Simulation sim)
    {
        if (Stance is AiStance.Defend or AiStance.Siege) return;
        Building? town = OwnTown(sim);
        if (town is null) return;

        long now = sim.TickCount;
        if (_expeditionTarget is { } current && !IsCapturableTarget(sim, current))
        {
            _expeditionTarget = null;
            _expeditionOrderIssued = false;
        }
        if (_expeditionTarget is null || now >= _expeditionUntilTick)
        {
            Hex? chosen = PickExpeditionTarget(sim, town);
            if (chosen != _expeditionTarget) _expeditionOrderIssued = false;
            _expeditionTarget = chosen;
            _expeditionUntilTick = now + sim.Balance.Ai.CaptureTicks * 2;
        }
        if (_expeditionTarget is not { } target) return;

        var available = new List<Squad>();
        foreach (Squad squad in sim.Squads)
        {
            if (!squad.IsAlive || squad.Owner != Owner ||
                squad.IsRouting || squad.IsRetreating)
                continue;
            if (squad.HungerState != SquadHungerState.Normal) continue;
            if (IsOnRaid(sim, squad)) continue;
            available.Add(squad);
        }
        if (available.Count == 0) return;

        bool anyAtTarget = false;
        bool anyBusy = false;
        foreach (Squad squad in available)
        {
            if (squad.Position == target) anyAtTarget = true;
            if (squad.IsMoving || squad.CombatTargetId > 0 ||
                squad.FocusTargetId > 0 || squad.EngageTargetId > 0)
                anyBusy = true;
        }
        if (anyAtTarget) return;
        if (_expeditionOrderIssued && anyBusy) return;
        if (now < _nextExpeditionOrderTick) return;

        var ids = new List<int>(available.Count);
        foreach (Squad squad in available) ids.Add(squad.Id);
        if (!TrySpend(10 + ids.Count)) return;
        GameCommand command = Commands.GroupMove(
            Owner, ids, target, SquadMoveMode.AttackMove);
        _nextExpeditionOrderTick = now + sim.Balance.Ai.TacticsTicks * 10;
        if (sim.PreviewAcceptedCount(command) == 0) return;
        sim.SubmitCommand(command);
        _expeditionOrderIssued = true;
    }

    private void DefendTown(Simulation sim)
    {
        Building? town = OwnTown(sim);
        if (town is null) return;

        int radius = sim.Balance.Ai.ThreatRadius + 2;
        Squad? nearest = null;
        int bestDistance = int.MaxValue;
        foreach (Squad enemy in sim.Squads)
        {
            if (!enemy.IsAlive || enemy.Owner == Owner || enemy.Owner == Faction.Neutral)
                continue;
            int distance = enemy.Position.DistanceTo(town.Position);
            if (distance > radius) continue;
            if (distance < bestDistance ||
                (distance == bestDistance && nearest is not null && enemy.Id < nearest.Id))
            {
                bestDistance = distance;
                nearest = enemy;
            }
        }
        Hex target = nearest?.Position ?? town.Position;
        if (nearest is null && town.Health >= town.MaxHealth) return;
        long now = sim.TickCount;
        if (now < _nextDefendOrderTick) return;

        var need = new List<int>();
        foreach (Squad squad in sim.Squads)
        {
            if (!squad.IsAlive || squad.Owner != Owner ||
                squad.IsRouting || squad.IsRetreating)
                continue;
            if (squad.HungerState != SquadHungerState.Normal) continue;
            if (squad.Position == target) continue;
            if (squad.IsMoving && squad.Path.Count > 0 && squad.Path[^1] == target)
                continue;
            need.Add(squad.Id);
        }
        if (need.Count == 0) return;
        if (!TrySpend(10 + need.Count)) return;
        _expeditionTarget = null;
        _expeditionOrderIssued = false;
        _nextDefendOrderTick = now + sim.Balance.Ai.TacticsTicks * 10;
        sim.SubmitCommand(Commands.GroupMove(
            Owner, need, target, SquadMoveMode.AttackMove));
    }

    // ------------------------------------------------------------ hunger

    private bool HandleHungry(Simulation sim, Squad squad)
    {
        if (_requestedDrops.TryGetValue(squad.Id, out Hex requested))
        {
            foreach (DropWagon wagon in sim.DropWagons)
                if (wagon.Owner == Owner && wagon.Target == requested)
                    return true;
            _requestedDrops.Remove(squad.Id);
        }

        // A squad holding a capture must stay on the structure hex until the
        // capture completes; a requested supply drop can refill it meanwhile.
        if (IsOnCapturableStructure(sim, squad.Position))
        {
            if (TryRequestDrop(sim, squad, out Hex holdTarget))
                StoreDropRequest(squad.Id, holdTarget);
            return true;
        }

        Building? feed = NearestFeedingBuilding(sim, squad, squad.Position, out int travelTicks);
        int foodBudget = FoodTicksLeft(sim, squad) * sim.Balance.Ai.FoodSafetyPermille / 1000;
        // Once out of food a squad still has the hunger grace window to reach
        // a feeding building before starvation damage begins.
        int returnBudget = Math.Max(foodBudget, sim.Balance.Squads.HungryTicks);
        if (feed is not null && travelTicks <= returnBudget)
        {
            bool alreadyHeading = squad.IsMoving &&
                                  squad.Path.Count > 0 &&
                                  squad.Path[^1] == feed.Position;
            if (!alreadyHeading && !squad.IsHeadingToSupply)
                sim.SubmitCommand(Commands.GroupMove(
                    Owner, new[] { squad.Id }, feed.Position, SquadMoveMode.AttackMove));
            return true;
        }

        return TryRequestDrop(sim, squad, out Hex target) &&
               StoreDropRequest(squad.Id, target);
    }

    private bool StoreDropRequest(int squadId, Hex target)
    {
        _requestedDrops[squadId] = target;
        return true;
    }

    private bool TryRequestDrop(Simulation sim, Squad squad, out Hex usedTarget)
    {
        usedTarget = squad.Position;
        int foodCost = sim.Balance.Logistics.DropOffFood;

        var targets = new List<Hex> { squad.Position };
        foreach (Hex direction in Hex.Directions)
            targets.Add(squad.Position + direction);

        foreach (Hex target in targets)
        {
            if (!TrySpend(10)) return false;

            Building? bestSource = null;
            int bestCost = int.MaxValue;
            foreach (Building source in sim.Buildings)
            {
                if (source.Owner != Owner ||
                    !source.IsComplete ||
                    !source.Def.IsDropSource ||
                    source.FoodStock < foodCost)
                    continue;
                PathResult? path = CachedPath(sim, source.Position, target, wagon: true);
                if (path is null) continue;
                if (path.Cost < bestCost ||
                    (path.Cost == bestCost && bestSource is not null && source.Id < bestSource.Id))
                {
                    bestCost = path.Cost;
                    bestSource = source;
                }
            }
            if (bestSource is null) continue;

            DropPreview? preview = sim.PreviewDropRequest(target, Owner, bestSource.Id);
            if (preview is null || !preview.Legal) continue;
            if (!TrySpend(15)) return false;
            sim.SubmitCommand(Commands.DropRequest(Owner, bestSource.Id, target));
            usedTarget = target;
            return true;
        }
        return false;
    }

    private int FoodTicksLeft(Simulation sim, Squad squad)
    {
        if (squad.HungerState == SquadHungerState.Normal &&
            squad.IsSupported)
            return int.MaxValue / 4;
        int meal = Math.Max(1, squad.Def.MealSize);
        int meals = (squad.CarriedFood + meal - 1) / meal;
        return meals * sim.Balance.Squads.EatFoodEveryTicks;
    }

    private int EstimateSquadTicks(Simulation sim, Squad squad, int pathCost)
    {
        // Planning estimate: base/type/supplied/hungry speed (the historical AI
        // approximation), now computed by the shared movement-cost helper.
        int speed = MovementCosts.SquadSpeedPerTick(
            squad, sim.Balance, applyPaceLimit: false, applyTransientEffects: false);
        return MovementCosts.TravelTicks(pathCost, speed);
    }

    private bool IsFeedingHex(Simulation sim, Hex hex)
    {
        foreach (Building building in sim.Buildings)
        {
            if (building.Owner != Owner ||
                !building.IsComplete ||
                building.FoodStock <= 0)
                continue;
            if (building.FieldHexes.Contains(hex)) return true;
        }
        return false;
    }

    private Building? NearestFeedingBuilding(
        Simulation sim,
        Squad squad,
        Hex from,
        out int travelTicks)
    {
        travelTicks = int.MaxValue;
        Building? best = null;
        foreach (Building building in sim.Buildings)
        {
            if (building.Owner != Owner ||
                !building.IsComplete ||
                building.FoodStock <= 0 ||
                !building.Def.IsFeedingBuilding)
                continue;
            PathResult? path = CachedPath(sim, from, building.Position, wagon: false);
            if (path is null) continue;
            int ticks = EstimateSquadTicks(sim, squad, path.Cost);
            if (ticks < travelTicks ||
                (ticks == travelTicks && best is not null && building.Id < best.Id))
            {
                travelTicks = ticks;
                best = building;
            }
        }
        return best;
    }

    private bool CanReachAndFeed(Simulation sim, Squad squad, Hex destination, int extraTicks)
    {
        PathResult? path = CachedPath(sim, squad.Position, destination, wagon: false);
        if (path is null) return false;
        int travel = EstimateSquadTicks(sim, squad, path.Cost);
        int need = travel + extraTicks;

        if (!IsFeedingHex(sim, destination))
        {
            Building? feed = NearestFeedingBuilding(sim, squad, destination, out int backTicks);
            if (feed is null) return false;
            need += backTicks;
        }

        int budget = FoodTicksLeft(sim, squad) * sim.Balance.Ai.FoodSafetyPermille / 1000;
        return need <= budget;
    }

    // ------------------------------------------------------------ raids

    private void RunRaids(Simulation sim)
    {
        if (Stance != AiStance.Raid) return;
        if (sim.TickCount < sim.Balance.Ai.FirstRaidTicks) return;
        if (!TrySpend(5)) return;

        _raidScratch.Clear();
        foreach (RoadSegment segment in sim.Roads.Segments.Values
                     .OrderBy(s => s.Edge.A).ThenBy(s => s.Edge.B))
        {
            if (segment.Owner == Owner ||
                segment.Owner == Faction.Neutral ||
                segment.State != RoadSegmentState.Active)
                continue;
            _raidScratch.Add(segment.Edge);
        }
        if (_raidScratch.Count == 0) return;
        _raidScratch.Sort(static (a, b) =>
        {
            int byA = a.A.CompareTo(b.A);
            return byA != 0 ? byA : a.B.CompareTo(b.B);
        });

        RoadSegment? bestSegment = null;
        int bestScore = 2000;
        int evaluations = Math.Min(sim.Balance.Ai.RaidCandidatesPerTick, _raidScratch.Count);
        for (int i = 0; i < evaluations; i++)
        {
            if (!TrySpend(30)) break;
            int index = (_raidCursor + i) % _raidScratch.Count;
            HexEdge edge = _raidScratch[index];
            RoadSegment? segment = sim.Roads.SegmentAt(edge);
            if (segment is null) continue;
            int score = ScoreRaidTarget(sim, segment);
            if (score > bestScore)
            {
                bestScore = score;
                bestSegment = segment;
            }
        }
        _raidCursor = (_raidCursor + evaluations) % _raidScratch.Count;
        if (bestSegment is null) return;

        if (_raidSquadId > 0 &&
            sim.GetSquad(_raidSquadId) is { IsAlive: true } &&
            sim.TickCount < _raidUntilTick &&
            _raidEdge == bestSegment.Edge)
            return;

        Hex endpoint = ChooseEndpoint(sim, bestSegment.Edge);
        Squad? squad = NearestAvailableSquad(sim, endpoint, bestSegment.SabotageTicks);
        if (squad is null) return;
        if (!TrySpend(15)) return;
        sim.SubmitCommand(Commands.GroupMove(
            Owner, new[] { squad.Id }, endpoint, SquadMoveMode.AttackMove));
        _raidEdge = bestSegment.Edge;
        _raidSquadId = squad.Id;
        _raidUntilTick = sim.TickCount + 900;
    }

    private int ScoreRaidTarget(Simulation sim, RoadSegment segment)
    {
        int value = 0;
        foreach (Shipment shipment in sim.Shipments)
        {
            if (shipment.Owner != segment.Owner) continue;
            bool uses = false;
            foreach (HexEdge edge in shipment.CommittedRoadEdges)
                if (edge.Equals(segment.Edge)) { uses = true; break; }
            if (!uses) continue;

            int weight = 1;
            Building? dest = sim.GetBuilding(shipment.DestinationBuildingId);
            if (dest is not null && dest.Def.FoodStock > 0 &&
                dest.FoodStock * 4 < dest.Def.FoodStock)
                weight = 2;

            int current = sim.EstimateWagonTravelTicks(shipment.SourcePosition, shipment.Path);
            PathResult? alt = CachedWagonPathAvoiding(
                sim, shipment.SourcePosition, shipment.DestinationPosition, segment.Edge);
            if (alt is null)
            {
                value += 20000 * weight;
            }
            else
            {
                int altTicks = sim.EstimateWagonTravelTicks(shipment.SourcePosition, alt.Path);
                value += Math.Max(0, altTicks - current) * 20 * weight;
            }
        }

        int discount = sim.Balance.Ai.RaidDefenderDiscountPermille;
        int radius = sim.Balance.Ai.RaidDefenderRadius;
        foreach (Squad enemy in sim.Squads)
        {
            if (!enemy.IsAlive || enemy.Owner == Owner || enemy.Owner == Faction.Neutral) continue;
            if (enemy.Position.DistanceTo(segment.Edge.A) <= radius ||
                enemy.Position.DistanceTo(segment.Edge.B) <= radius)
                value -= discount;
        }
        return value;
    }

    private Hex ChooseEndpoint(Simulation sim, HexEdge edge)
    {
        bool aPassable = sim.Map.IsPassable(edge.A);
        bool bPassable = sim.Map.IsPassable(edge.B);
        if (aPassable && !bPassable) return edge.A;
        if (bPassable && !aPassable) return edge.B;
        return edge.A;
    }

    private Squad? NearestAvailableSquad(Simulation sim, Hex endpoint, int extraTicks)
    {
        Squad? best = null;
        int bestDistance = int.MaxValue;
        foreach (Squad squad in sim.Squads)
        {
            if (!squad.IsAlive ||
                squad.Owner != Owner ||
                squad.IsRouting ||
                squad.IsRetreating)
                continue;
            if (IsTownReserve(sim, squad)) continue;
            if (squad.Type == SquadType.Cavalry &&
                BracedPikemanNear(sim, endpoint, sim.Balance.Ai.SearchRadius))
                continue;
            if (!CanReachAndFeed(sim, squad, endpoint, extraTicks)) continue;
            int distance = squad.Position.DistanceTo(endpoint);
            if (distance < bestDistance ||
                (distance == bestDistance && best is not null && squad.Id < best.Id))
            {
                bestDistance = distance;
                best = squad;
            }
        }
        return best;
    }

    // ------------------------------------------------------------ siege

    private void RunSiege(Simulation sim)
    {
        if (Stance != AiStance.Siege) return;

        Hex? townHex = null;
        foreach (MapSite site in sim.Map.Sites)
        {
            if (site.Kind == MapSiteKind.Town && site.Owner != Owner && site.Owner != Faction.Neutral)
            {
                townHex = site.Position;
                break;
            }
        }
        if (townHex is not { } target) return;

        Building? townBuilding = sim.BuildingAt(target);
        foreach (Squad squad in sim.Squads)
        {
            if (!squad.IsAlive ||
                squad.Owner != Owner ||
                squad.IsRouting ||
                squad.IsRetreating)
                continue;
            if (squad.Type == SquadType.Cavalry &&
                BracedPikemanNear(sim, target, sim.Balance.Ai.SearchRadius))
                continue;
            if (!TrySpend(5)) return;

            if (squad.Type == SquadType.Catapult && townBuilding is not null)
            {
                if (squad.FocusBuildingId == townBuilding.Id)
                    continue;
                sim.SubmitCommand(Commands.AttackBuilding(Owner, new[] { squad.Id }, townBuilding.Id));
                continue;
            }

            bool alreadyHeading = squad.IsMoving &&
                                  squad.Path.Count > 0 &&
                                  squad.Path[^1] == target;
            if (alreadyHeading) continue;
            if (!CanReachAndFeed(sim, squad, target, 0)) continue;
            sim.SubmitCommand(Commands.GroupMove(
                Owner, new[] { squad.Id }, target, SquadMoveMode.AttackMove));
        }
    }

    // ------------------------------------------------------------ helpers

    private bool BracedPikemanNear(Simulation sim, Hex hex, int radius)
    {
        foreach (Squad enemy in sim.Squads)
        {
            if (!enemy.IsAlive || enemy.Owner == Owner || enemy.Owner == Faction.Neutral) continue;
            if (!sim.IsBraced(enemy)) continue;
            if (enemy.Position.DistanceTo(hex) <= radius) return true;
        }
        return false;
    }

    private bool HasOutgoingShipment(Simulation sim, int extractorId)
    {
        foreach (Shipment shipment in sim.Shipments)
            if (shipment.Owner == Owner && shipment.Source.IsExtractor &&
                shipment.Source.ExtractorId == extractorId)
                return true;
        return false;
    }

    private bool HasIncomingShipment(Simulation sim, int buildingId)
    {
        foreach (Shipment shipment in sim.Shipments)
            if (shipment.Owner == Owner && shipment.DestinationBuildingId == buildingId)
                return true;
        return false;
    }

    private PathResult? CachedPath(Simulation sim, Hex from, Hex to, bool wagon)
    {
        _diagnosticSim = sim;
        return sim.FindPath(from, to, wagon);
    }

    private PathResult? CachedWagonPathAvoiding(Simulation sim, Hex from, Hex to, HexEdge banned)
    {
        _diagnosticSim = sim;
        return sim.FindPathAvoiding(from, to, banned);
    }

    private bool TrySpend(int ops)
    {
        if (ops <= 0) return OpsThisTick < simMaxOps;
        if (OpsThisTick + ops > simMaxOps) return false;
        OpsThisTick += ops;
        TotalOps += ops;
        if (OpsThisTick > MaxOpsObserved)
            MaxOpsObserved = OpsThisTick;
        return true;
    }

    // Set from the active rules at the start of each strategy via RunStrategy's
    // thread through ThreadStatic-free explicit field (single-threaded sim).
    private int simMaxOps = int.MaxValue;

    private int Jitter(Simulation sim)
    {
        int permille = sim.Balance.Ai.JitterPermille;
        return permille <= 0 ? 0 : _random.NextInt(0, permille + 1);
    }
}
