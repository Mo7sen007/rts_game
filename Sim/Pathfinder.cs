using System.Collections.Generic;

namespace BreadAndPowder.Sim;

public sealed class PathResult
{
    public IReadOnlyList<Hex> Path { get; }
    public int Cost { get; }

    public PathResult(IReadOnlyList<Hex> path, int cost)
    {
        Path = path;
        Cost = cost;
    }
}

/// <summary>
/// Deterministic A* over hex movement costs. Squads and wagons use different
/// cost models: squads get a flat speed bonus on any active road, while wagons
/// are fast on roads (2.0 hexes/s) and slow off-road (0.8 / terrain move cost).
/// Water hexes can only be entered along an active bridge road segment.
/// Equal-cost routes are ordered by lower g-cost, then axial coordinate, then
/// queue insertion order.
/// </summary>
public sealed class HexPathfinder
{
    private readonly HexMap _map;
    private readonly Balance _balance;
    private readonly RoadNetwork? _roads;
    private readonly int _minSquadCost;
    private readonly int _minWagonCost;

    public HexPathfinder(HexMap map, Balance balance, RoadNetwork? roads = null)
    {
        _map = map;
        _balance = balance;
        _roads = roads;

        int minSquad = balance.Road.SquadMoveCost;
        int minWagon = WagonRoadPathCost(balance);
        foreach (TerrainDef terrain in balance.Terrain.Values)
        {
            if (!terrain.Passable) continue;
            minSquad = Math.Min(minSquad, terrain.MoveCost);
            minWagon = Math.Min(minWagon, terrain.MoveCost);
        }
        _minSquadCost = Math.Max(1, minSquad);
        _minWagonCost = Math.Max(1, minWagon);
    }

    public bool HasRoad(Hex a, Hex b) =>
        _roads is not null ? _roads.HasActiveRoad(a, b) : _map.HasRoad(a, b);

    /// <summary>A step is legal when both hexes are passable, or a road/bridge edge spans them.</summary>
    public static bool StepAllowed(HexMap map, RoadNetwork? roads, Hex from, Hex to)
    {
        if (!map.Contains(from) || !map.Contains(to)) return false;
        if (from.DistanceTo(to) != 1) return false;
        if (map.IsPassable(from) && map.IsPassable(to)) return true;
        return roads is not null ? roads.HasActiveRoad(from, to) : map.HasRoad(from, to);
    }

    /// <summary>Squad step cost: flat road cost (30% faster) or the terrain's move cost.</summary>
    public static int SquadStepCost(HexMap map, Balance balance, RoadNetwork? roads, Hex from, Hex to)
    {
        if (!StepAllowed(map, roads, from, to)) return int.MaxValue;

        bool onRoad = roads is not null ? roads.HasActiveRoad(from, to) : map.HasRoad(from, to);
        if (onRoad) return balance.Road.SquadMoveCost;

        TerrainDef? terrain = map.TerrainAt(to);
        return terrain is { Passable: true } ? terrain.MoveCost : int.MaxValue;
    }

    /// <summary>Wagon step cost in PathMover progress units.</summary>
    public static int WagonProgressCost(HexMap map, Balance balance, RoadNetwork? roads, Hex from, Hex to)
    {
        if (!StepAllowed(map, roads, from, to)) return int.MaxValue;

        bool onRoad = roads is not null ? roads.HasActiveRoad(from, to) : map.HasRoad(from, to);
        if (onRoad) return 1000;
        return map.TerrainAt(to)!.MoveCost;
    }

    /// <summary>Wagon progress gained per tick on the current step.</summary>
    public static int WagonSpeedPerTick(HexMap map, Balance balance, RoadNetwork? roads, Hex from, Hex to)
    {
        bool onRoad = roads is not null ? roads.HasActiveRoad(from, to) : map.HasRoad(from, to);
        int tps = balance.TicksPerSecond;
        int speed = onRoad
            ? balance.Logistics.WagonRoadSpeedPermillePerSecond
            : balance.Logistics.WagonOffroadSpeedPermillePerSecond;
        return Math.Max(1, speed / tps);
    }

    /// <summary>
    /// Wagon A* step cost, proportional to travel time: a road step costs
    /// 1000 * offroadSpeed / roadSpeed (400 with the default 0.8 / 2.0), so
    /// route search compares road and off-road steps fairly.
    /// </summary>
    public static int WagonPathStepCost(HexMap map, Balance balance, RoadNetwork? roads, Hex from, Hex to)
    {
        if (!StepAllowed(map, roads, from, to)) return int.MaxValue;

        bool onRoad = roads is not null ? roads.HasActiveRoad(from, to) : map.HasRoad(from, to);
        if (onRoad) return WagonRoadPathCost(balance);
        return map.TerrainAt(to)!.MoveCost;
    }

    public static int WagonRoadPathCost(Balance balance)
    {
        int road = Math.Max(1, balance.Logistics.WagonRoadSpeedPermillePerSecond);
        int offroad = balance.Logistics.WagonOffroadSpeedPermillePerSecond;
        return (int)Math.Max(1, (long)1000 * offroad / road);
    }

    public PathResult? FindPath(Hex start, Hex goal) => Find(start, goal, wagon: false);

    public PathResult? FindWagonPath(Hex start, Hex goal) => Find(start, goal, wagon: true);

    /// <summary>Wagon path that may not use one specific edge (raid valuation).</summary>
    public PathResult? FindWagonPathAvoiding(Hex start, Hex goal, HexEdge banned) =>
        Find(start, goal, wagon: true, banned);

    /// <summary>Path through ordered stops, summing each leg. Null if any leg is unreachable.</summary>
    public PathResult? FindPathVia(IReadOnlyList<Hex> stops, bool wagon)
    {
        if (stops.Count == 0) return null;
        if (stops.Count == 1) return new PathResult(Array.Empty<Hex>(), 0);

        var combined = new List<Hex>();
        int total = 0;
        Hex at = stops[0];
        for (int i = 1; i < stops.Count; i++)
        {
            PathResult? leg = Find(at, stops[i], wagon);
            if (leg is null) return null;
            combined.AddRange(leg.Path);
            total += leg.Cost;
            at = stops[i];
        }
        return new PathResult(combined, total);
    }

    private PathResult? Find(Hex start, Hex goal, bool wagon, HexEdge? banned = null)
    {
        if (!_map.Contains(start) || !_map.Contains(goal))
            return null;

        if (start == goal)
            return new PathResult(Array.Empty<Hex>(), 0);

        int minStep = wagon ? _minWagonCost : _minSquadCost;
        int Heuristic(Hex from) => minStep * from.DistanceTo(goal);

        var open = new PriorityQueue<Hex, OpenPriority>();
        var gScore = new Dictionary<Hex, int> { [start] = 0 };
        var cameFrom = new Dictionary<Hex, Hex>();
        var closed = new HashSet<Hex>();
        long sequence = 0;

        open.Enqueue(start, new OpenPriority(Heuristic(start), 0, start.Q, start.R, sequence++));

        while (open.TryDequeue(out Hex current, out _))
        {
            if (!closed.Add(current)) continue;
            if (current == goal) break;

            int currentG = gScore[current];
            foreach (Hex direction in Hex.Directions)
            {
                Hex next = current + direction;
                if (closed.Contains(next)) continue;
                if (banned is { } bannedEdge && new HexEdge(current, next).Equals(bannedEdge))
                    continue;

                int step = wagon
                    ? WagonPathStepCost(_map, _balance, _roads, current, next)
                    : SquadStepCost(_map, _balance, _roads, current, next);
                if (step == int.MaxValue) continue;

                int tentative = currentG + step;
                if (gScore.TryGetValue(next, out int previous) && tentative >= previous)
                    continue;

                gScore[next] = tentative;
                cameFrom[next] = current;
                int f = tentative + Heuristic(next);
                open.Enqueue(next, new OpenPriority(f, tentative, next.Q, next.R, sequence++));
            }
        }

        if (!gScore.ContainsKey(goal))
            return null;

        var path = new List<Hex>();
        Hex at = goal;
        while (at != start)
        {
            path.Add(at);
            at = cameFrom[at];
        }
        path.Reverse();
        return new PathResult(path, gScore[goal]);
    }

    private readonly record struct OpenPriority(
        int F,
        int G,
        int Q,
        int R,
        long Sequence) : IComparable<OpenPriority>
    {
        public int CompareTo(OpenPriority other)
        {
            int result = F.CompareTo(other.F);
            if (result != 0) return result;

            result = G.CompareTo(other.G);
            if (result != 0) return result;

            result = Q.CompareTo(other.Q);
            if (result != 0) return result;

            result = R.CompareTo(other.R);
            return result != 0 ? result : Sequence.CompareTo(other.Sequence);
        }
    }
}
