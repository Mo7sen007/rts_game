using BreadAndPowder.Protocol;
using System;
using System.Diagnostics;
using System.Linq;

namespace BreadAndPowder.Sim;

public sealed partial class Simulation
{
    // ------------------------------------------------------------ combat orders

    /// <summary>
    /// Right-click order: prioritise one enemy squad and close in if out of range.
    /// Returns true when at least one selected squad accepted the order.
    /// </summary>
    internal bool IssueFocusOrder(IEnumerable<int> squadIds, int targetSquadId) =>
        IssueFocusOrder(squadIds, targetSquadId, Faction.Player);

    internal bool IssueFocusOrder(IEnumerable<int> squadIds, int targetSquadId, Faction owner)
    {
        Squad? target = GetSquad(targetSquadId);
        if (target is null || !target.IsAlive ||
            target.Owner == owner || target.Owner == Faction.Neutral)
            return false;

        List<Squad> selected = ExpandSquadGroups(squadIds, owner);
        if (selected.Count == 0) return false;

        int issued = 0;
        foreach (List<Squad> unit in BuildOrderUnits(selected))
        {
            bool anyInRange = false;
            foreach (Squad member in unit)
            {
                if (member.Position.DistanceTo(target.Position) <= member.Def.Range)
                {
                    anyInRange = true;
                    break;
                }
            }

            foreach (Squad member in unit)
            {
                member.SetFocusTarget(target.Id);
                member.ClearEngageTarget();
                member.IsHeadingToSupply = false;
                if (anyInRange)
                {
                    member.ClearPath();
                }
                else
                {
                    PathResult? path = FindCachedPath(member.Position, target.Position, wagon: false);
                    if (path is not null)
                        member.SetPath(path.Path, SquadProgressCost);
                }
                issued++;
            }
        }
        return issued > 0;
    }

    /// <summary>
    /// Right-click order against an enemy building. Catapults and melee squads
    /// close in if needed; the order clears when the building falls.
    /// </summary>
    internal bool IssueBuildingAttackOrder(IEnumerable<int> squadIds, int buildingId, Faction owner)
    {
        Building? target = GetBuilding(buildingId);
        if (target is null ||
            target.IsDestroyed ||
            !target.IsComplete ||
            target.Owner == owner ||
            target.Owner == Faction.Neutral)
            return false;

        List<Squad> selected = ExpandSquadGroups(squadIds, owner);
        if (selected.Count == 0) return false;

        int issued = 0;
        foreach (List<Squad> unit in BuildOrderUnits(selected))
        {
            bool anyInRange = false;
            foreach (Squad member in unit)
            {
                if (BuildingInRange(member, target))
                {
                    anyInRange = true;
                    break;
                }
            }

            foreach (Squad member in unit)
            {
                member.SetFocusBuilding(target.Id);
                member.ClearEngageTarget();
                member.IsHeadingToSupply = false;
                if (anyInRange)
                {
                    member.ClearPath();
                }
                else
                {
                    PathResult? path = FindCachedPath(member.Position, target.Position, wagon: false);
                    if (path is not null)
                        member.SetPath(path.Path, SquadProgressCost);
                }
                issued++;
            }
        }
        return issued > 0;
    }

    /// <summary>
    /// Orders squads to disengage toward the nearest friendly building. They move
    /// 30% faster, take 25% less damage, and stay uncontrollable until they arrive.
    /// </summary>
    internal int IssueRetreat(IEnumerable<int> squadIds, Faction owner)
    {
        int issued = 0;
        foreach (Squad squad in ExpandSquadGroups(squadIds, owner))
        {
            Building? destination = FindFriendlyFallback(squad, out PathResult? path);
            if (destination is null || path is null) continue;

            squad.ClearFocusTarget();
            squad.ClearEngageTarget();
            squad.ClearFocusBuilding();
            squad.SetPath(path.Path, SquadProgressCost);
            squad.BeginRetreat();
            issued++;
        }

        return issued;
    }

    /// <summary>
    /// How many squads a command would currently accept, without mutating
    /// state. Used by the UI so order notices report only accepted squads.
    /// </summary>
    public int PreviewAcceptedCount(GameCommand command)
    {
        if (command is null) return 0;
        Faction owner = (Faction)command.Owner;
        switch (command.KindValue)
        {
            case CommandKind.GroupMove:
                if (command.Hexes.Length < 1 || command.Values.Length < 1) return 0;
                return PlanGroupMove(command.Ids, ToHex(command.Hexes[0]), owner).Count;
            case CommandKind.FocusSquad:
            {
                if (command.Values.Length < 1) return 0;
                Squad? target = GetSquad(command.Values[0]);
                if (target is null || !target.IsAlive ||
                    target.Owner == owner || target.Owner == Faction.Neutral)
                    return 0;
                return CountControllable(command.Ids, owner);
            }
            case CommandKind.AttackBuilding:
            {
                if (command.Values.Length < 1) return 0;
                Building? target = GetBuilding(command.Values[0]);
                if (target is null || target.IsDestroyed || !target.IsComplete ||
                    target.Owner == owner || target.Owner == Faction.Neutral)
                    return 0;
                return CountControllable(command.Ids, owner);
            }
            case CommandKind.Retreat:
            {
                int count = 0;
                foreach (Squad squad in ExpandSquadGroups(command.Ids, owner))
                {
                    if (FindFriendlyFallback(squad, out _) is not null) count++;
                }
                return count;
            }
            case CommandKind.CombineSquads:
                return PlanCombine(command.Ids, owner).Count;
            case CommandKind.SplitSquads:
                return PreviewSplitCount(command.Ids, owner);
            case CommandKind.DestroyRoad:
            {
                if (command.Hexes.Length < 2) return 0;
                RoadSegment? segment = Roads.SegmentAt(
                    new HexEdge(ToHex(command.Hexes[0]), ToHex(command.Hexes[1])));
                return segment is { State: RoadSegmentState.Active } ? 1 : 0;
            }
            default:
                return 0;
        }
    }

    private int CountControllable(IEnumerable<int> squadIds, Faction owner) =>
        ExpandSquadGroups(squadIds, owner).Count;


    // ------------------------------------------------------------ alerts / events

    private void AddAlert(AlertKind kind, string text, Hex position)
    {
        _alerts.Add(new Alert(_nextAlertId++, TickCount, kind, Faction.Player, text, position));
    }

    private void UpdateStockLowAlerts()
    {
        foreach (Building building in _buildings)
        {
            if (building.Owner != Faction.Player || !building.IsComplete || building.Def.FoodStock <= 0)
                continue;

            long scaled = (long)building.FoodStock * 1000;
            if (!building.LowStockArmed)
            {
                if (scaled > (long)building.Def.FoodStock * Balance.Alerts.StockRearmPermille)
                    building.LowStockArmed = true;
            }
            else if (scaled <= (long)building.Def.FoodStock * Balance.Alerts.StockLowPermille)
            {
                building.LowStockArmed = false;
                AddAlert(
                    AlertKind.StockLow,
                    $"{building.Def.Name} stock low ({building.FoodStock}/{building.Def.FoodStock})",
                    building.Position);
            }
        }
    }

    private void Emit(SimEventKind kind, Faction faction, string subject, Hex position)
    {
        _events.Add(new SimEvent(TickCount, kind, faction, subject, position));
    }


    // ------------------------------------------------------------ squad orders

    /// <summary>
    /// Expands selected squad ids to include every controllable member of any
    /// combined group they belong to. Ungrouped squads remain single units.
    /// </summary>
    private List<Squad> ExpandSquadGroups(IEnumerable<int> squadIds, Faction owner)
    {
        var result = new List<Squad>();
        var seenSquad = new HashSet<int>();
        var seenGroup = new HashSet<int>();
        foreach (int id in squadIds.Distinct())
        {
            Squad? squad = GetSquad(id);
            if (squad is null || squad.Owner != owner || !squad.IsAlive) continue;
            if (squad.IsRouting || squad.IsRetreating) continue;
            if (squad.GroupId > 0)
            {
                if (!seenGroup.Add(squad.GroupId)) continue;
                foreach (Squad member in _squads)
                {
                    if (!member.IsAlive || member.Owner != owner ||
                        member.GroupId != squad.GroupId)
                        continue;
                    if (member.IsRouting || member.IsRetreating) continue;
                    if (seenSquad.Add(member.Id)) result.Add(member);
                }
            }
            else if (seenSquad.Add(squad.Id))
            {
                result.Add(squad);
            }
        }
        return result;
    }

    /// <summary>Groups a selection into combined-group units and single squads.</summary>
    private static List<List<Squad>> BuildOrderUnits(IEnumerable<Squad> squads)
    {
        var units = new List<List<Squad>>();
        var byGroup = new Dictionary<int, int>();
        foreach (Squad squad in squads)
        {
            if (squad.GroupId > 0)
            {
                if (byGroup.TryGetValue(squad.GroupId, out int index))
                {
                    units[index].Add(squad);
                    continue;
                }
                byGroup[squad.GroupId] = units.Count;
                units.Add(new List<Squad> { squad });
            }
            else
            {
                units.Add(new List<Squad> { squad });
            }
        }
        return units;
    }

    private IEnumerable<Squad> GroupMembersAlive(Squad squad)
    {
        if (squad.GroupId <= 0)
        {
            yield return squad;
            yield break;
        }

        foreach (Squad other in _squads)
        {
            if (!other.IsAlive || other.GroupId != squad.GroupId) continue;
            if (other.IsRouting || other.IsRetreating) continue;
            yield return other;
        }
    }

    private bool GroupAnyMoving(Squad squad)
    {
        foreach (Squad member in GroupMembersAlive(squad))
            if (member.IsMoving) return true;
        return false;
    }

    private bool GroupAnyChasing(Squad squad)
    {
        foreach (Squad member in GroupMembersAlive(squad))
            if (member.IsChasingCombatTarget) return true;
        return false;
    }

    /// <summary>True when any member of the squad's group can reach the hex.</summary>
    private bool GroupInSquadRange(Squad squad, Hex position)
    {
        foreach (Squad member in GroupMembersAlive(squad))
        {
            if (member.Position.DistanceTo(position) <= member.Def.Range)
                return true;
        }
        return false;
    }

    private bool GroupInBuildingRange(Squad squad, Building building)
    {
        foreach (Squad member in GroupMembersAlive(squad))
        {
            if (BuildingInRange(member, building)) return true;
        }
        return false;
    }

    private void ClearGroupPaths(Squad squad)
    {
        foreach (Squad member in GroupMembersAlive(squad))
            member.ClearPath();
    }

    private bool StartGroupChasePath(Squad squad, Hex target)
    {
        bool any = false;
        foreach (Squad member in GroupMembersAlive(squad))
        {
            PathResult? path = FindCachedPath(member.Position, target, wagon: false);
            if (path is null) continue;
            member.SetChasePath(path.Path, SquadProgressCost);
            any = true;
        }
        return any;
    }

    /// <summary>
    /// Combined groups hold formation for Attack-move once any member's range
    /// covers an enemy; each member still fights with its own type rules.
    /// </summary>
    private bool GroupShouldHoldForCombat(Squad squad)
    {
        if (squad.GroupId <= 0)
            return EnemyInEngagementRange(squad);

        foreach (Squad member in GroupMembersAlive(squad))
        {
            if (!member.IsMoving || member.MoveMode != SquadMoveMode.AttackMove)
                continue;
            if (EnemyInEngagementRange(member)) return true;
        }
        return false;
    }

    /// <summary>
    /// Plans combining the selected squads into one moving group at the most
    /// common selected hex (ties: lowest squad id). Squads already elsewhere
    /// get a path to that anchor. Returns empty when nothing would change.
    /// </summary>
    private List<(Squad Squad, PathResult? Path)> PlanCombine(
        IEnumerable<int> squadIds, Faction owner)
    {
        var result = new List<(Squad Squad, PathResult? Path)>();
        List<Squad> selected = ExpandSquadGroups(squadIds, owner);
        if (selected.Count < 2) return result;

        Hex anchor = selected
            .GroupBy(s => s.Position)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Min(s => s.Id))
            .First()
            .Key;

        var paths = new Dictionary<int, PathResult>();
        var included = new List<Squad>();
        foreach (Squad squad in selected)
        {
            if (squad.Position == anchor)
            {
                included.Add(squad);
                continue;
            }
            PathResult? path = FindCachedPath(squad.Position, anchor, wagon: false);
            if (path is null) continue;
            paths[squad.Id] = path;
            included.Add(squad);
        }
        if (included.Count < 2) return result;

        int? existingGroup = included[0].GroupId > 0 ? included[0].GroupId : null;
        if (existingGroup is not null &&
            included.All(s => s.GroupId == existingGroup) &&
            included.All(s => s.Position == anchor))
            return result;

        foreach (Squad squad in included)
        {
            PathResult? path = paths.TryGetValue(squad.Id, out PathResult? found)
                ? found
                : null;
            result.Add((squad, path));
        }
        return result;
    }

    internal int IssueCombineSquads(IEnumerable<int> squadIds, Faction owner)
    {
        List<(Squad Squad, PathResult? Path)> plan = PlanCombine(squadIds, owner);
        if (plan.Count == 0) return 0;

        int groupId = plan.Min(entry => entry.Squad.Id);
        int pace = int.MaxValue;
        foreach ((Squad squad, PathResult? _) in plan)
            pace = Math.Min(pace, GetSquadSpeedRaw(squad));
        pace = Math.Max(1, pace);

        foreach ((Squad squad, PathResult? path) in plan)
        {
            squad.SetGroupId(groupId);
            squad.ClearFocusTarget();
            squad.ClearEngageTarget();
            squad.ClearFocusBuilding();
            if (path is not null)
            {
                squad.SetPath(path.Path, SquadProgressCost);
                squad.IsHeadingToSupply = IsHeadingToSupply(squad);
                squad.BeginMoveOrder(SquadMoveMode.AttackMove, pace);
            }
            else
            {
                squad.ClearPath();
            }
        }
        return plan.Count;
    }

    internal int IssueSplitSquads(IEnumerable<int> squadIds, Faction owner)
    {
        var groups = new HashSet<int>();
        foreach (int id in squadIds.Distinct())
        {
            Squad? squad = GetSquad(id);
            if (squad is null || squad.Owner != owner || !squad.IsAlive) continue;
            if (squad.GroupId > 0) groups.Add(squad.GroupId);
        }
        if (groups.Count == 0) return 0;

        int count = 0;
        foreach (Squad squad in _squads)
        {
            if (!squad.IsAlive || squad.Owner != owner || squad.GroupId == 0 ||
                !groups.Contains(squad.GroupId))
                continue;
            squad.SetGroupId(0);
            if (!squad.IsRouting && !squad.IsRetreating)
                squad.ClearPath();
            count++;
        }
        return count;
    }

    private int PreviewSplitCount(IEnumerable<int> squadIds, Faction owner)
    {
        var groups = new HashSet<int>();
        foreach (int id in squadIds.Distinct())
        {
            Squad? squad = GetSquad(id);
            if (squad is null || squad.Owner != owner || !squad.IsAlive) continue;
            if (squad.GroupId > 0) groups.Add(squad.GroupId);
        }
        if (groups.Count == 0) return 0;

        int count = 0;
        foreach (Squad squad in _squads)
        {
            if (squad.IsAlive && squad.Owner == owner && squad.GroupId > 0 &&
                groups.Contains(squad.GroupId))
                count++;
        }
        return count;
    }

    internal bool IssueMoveOrder(int squadId, Hex target) =>
        IssueGroupMove(new[] { squadId }, target, Faction.Player, SquadMoveMode.Move);

    internal bool IssueGroupMove(IEnumerable<int> squadIds, Hex target) =>
        IssueGroupMove(squadIds, target, Faction.Player, SquadMoveMode.AttackMove);

    /// <summary>
    /// Issues a group ground order. The closest selected squad takes the exact
    /// target; the rest are assigned deterministic free slots within one or two
    /// hexes. Every member is capped to the slowest member's speed so the group
    /// arrives together; Move holds fire, AttackMove stops to fight in range.
    /// A move order replaces any prior ground order. Returns true if at least one
    /// squad received a path.
    /// </summary>
    internal bool IssueGroupMove(
        IEnumerable<int> squadIds,
        Hex target,
        Faction owner,
        SquadMoveMode mode = SquadMoveMode.AttackMove)
    {
        List<GroupMovePlan> plan = PlanGroupMove(squadIds, target, owner);
        if (plan.Count == 0)
            return false;

        var issuedSquads = new List<Squad>();
        foreach (GroupMovePlan entry in plan)
        {
            Squad squad = entry.Squad;
            bool wasInMelee = mode == SquadMoveMode.Move && IsInMelee(squad);

            squad.ClearFocusTarget();
            squad.ClearEngageTarget();
            squad.ClearFocusBuilding();
            squad.SetPath(entry.Path.Path, SquadProgressCost);
            squad.IsHeadingToSupply = IsHeadingToSupply(squad);
            if (wasInMelee)
                squad.BeginDisengagePenalty(Balance.Combat.MoveOutOfMeleeTicks);
            issuedSquads.Add(squad);
        }

        // Pace the group to its slowest member once every path and supply
        // status is known (a hungry squad heading to food keeps its full pace).
        int pace = int.MaxValue;
        foreach (Squad squad in issuedSquads)
            pace = Math.Min(pace, GetSquadSpeedRaw(squad));
        pace = Math.Max(1, pace);
        foreach (Squad squad in issuedSquads)
            squad.BeginMoveOrder(mode, pace);

        return true;
    }

    private readonly record struct GroupMovePlan(Squad Squad, PathResult Path, Hex Target);

    /// <summary>
    /// Plans a group ground order without mutating state, so the UI can report
    /// how many squads will actually accept it. The closest selected squad
    /// takes the exact target; the rest take deterministic free slots within
    /// one or two hexes.
    /// </summary>
    private List<GroupMovePlan> PlanGroupMove(
        IEnumerable<int> squadIds,
        Hex target,
        Faction owner)
    {
        var result = new List<GroupMovePlan>();
        if (!Map.IsPassable(target))
            return result;

        List<Squad> selected = ExpandSquadGroups(squadIds, owner);
        if (selected.Count == 0)
            return result;

        // A combined group is one order unit: every member gets the same
        // destination slot so the group moves and stays on one hex.
        List<List<Squad>> units = BuildOrderUnits(selected)
            .OrderBy(u => u.Min(s => s.Position.DistanceTo(target)))
            .ThenBy(u => u.Min(s => s.Id))
            .ToList();

        int radius = units.Count <= 6 ? 1 : 2;
        List<Hex> candidates = BuildCandidates(target, radius);
        var used = new HashSet<Hex>();

        for (int i = 0; i < units.Count; i++)
        {
            List<Squad> unit = units[i];
            Squad anchor = unit[0];

            IEnumerable<Hex> attempts;
            if (i == 0)
            {
                attempts = new[] { target }
                    .Concat(candidates.Where(c => c != target));
            }
            else
            {
                attempts = candidates
                    .Where(c => !used.Contains(c))
                    .OrderBy(c => anchor.Position.DistanceTo(c))
                    .ThenBy(c => c.DistanceTo(target))
                    .ThenBy(c => c.Q)
                    .ThenBy(c => c.R);
            }

            foreach (Hex candidate in attempts)
            {
                if (used.Contains(candidate)) continue;

                var paths = new List<(Squad Squad, PathResult Path)>(unit.Count);
                bool allReachable = true;
                foreach (Squad squad in unit)
                {
                    PathResult? path = FindCachedPath(squad.Position, candidate, wagon: false);
                    if (path is null)
                    {
                        allReachable = false;
                        break;
                    }
                    paths.Add((squad, path));
                }
                if (!allReachable) continue;

                foreach ((Squad squad, PathResult path) in paths)
                    result.Add(new GroupMovePlan(squad, path, candidate));
                used.Add(candidate);
                break;
            }
        }

        return result;
    }

    private bool IsInMelee(Squad squad)
    {
        foreach (Squad other in _squads)
        {
            if (!other.IsAlive || other.Owner == squad.Owner) continue;
            if (squad.Position.DistanceTo(other.Position) <= 1) return true;
        }
        return false;
    }
}
