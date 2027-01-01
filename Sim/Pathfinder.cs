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
    private readonly int _wagonRoadCost;

    // Map-derived lookup tables built once. Neighbour indices are tile index
    // * 6 + Hex.Directions index, so the A* inner loop avoids dictionary and
    // hash lookups for terrain.
    private readonly Hex[] _hexByIndex;
    private readonly Dictionary<Hex, int> _indexByHex;
    private readonly int[] _neighbors;
    private readonly bool[] _passable;
    private readonly int[] _terrainCost;
    private readonly byte[] _staticRoad;

    // Reused search scratch. Generation stamps replace clearing dictionaries
    // on every search; the caller is single-threaded per pathfinder instance.
    private readonly int[] _gScore;
    private readonly int[] _gSeen;
    private readonly int[] _closedSeen;
    private readonly int[] _parent;
    private readonly PriorityQueue<int, OpenPriority> _open = new();
    private int _searchStamp;

    /// <summary>Number of A* searches actually run (cache hits in Simulation do not count).</summary>
    public long Searches { get; private set; }

    public HexPathfinder(HexMap map, Balance balance, RoadNetwork? roads = null)
    {
        _map = map;
        _balance = balance;
        _roads = roads;
        _wagonRoadCost = WagonRoadPathCost(balance);

        int minSquad = balance.Road.SquadMoveCost;
        int minWagon = _wagonRoadCost;
        foreach (TerrainDef terrain in balance.Terrain.Values)
        {
            if (!terrain.Passable) continue;
            minSquad = Math.Min(minSquad, terrain.MoveCost);
            minWagon = Math.Min(minWagon, terrain.MoveCost);
        }
        _minSquadCost = Math.Max(1, minSquad);
        _minWagonCost = Math.Max(1, minWagon);

        int tileCount = map.Tiles.Count;
        _hexByIndex = new Hex[tileCount];
        _indexByHex = new Dictionary<Hex, int>(tileCount);
        _passable = new bool[tileCount];
        _terrainCost = new int[tileCount];
        for (int i = 0; i < tileCount; i++)
        {
            HexMapTile tile = map.Tiles[i];
            _hexByIndex[i] = tile.Coord;
            _indexByHex[tile.Coord] = i;
            _passable[i] = tile.Terrain.Passable;
            _terrainCost[i] = tile.Terrain.MoveCost;
        }

        _neighbors = new int[tileCount * 6];
        _staticRoad = new byte[tileCount * 6];
        for (int i = 0; i < tileCount; i++)
        {
            Hex current = _hexByIndex[i];
            int baseIndex = i * 6;
            for (int d = 0; d < 6; d++)
            {
                Hex next = current + Hex.Directions[d];
                if (_indexByHex.TryGetValue(next, out int nextIndex))
                {
                    _neighbors[baseIndex + d] = nextIndex;
                    if (map.HasRoad(current, next))
                        _staticRoad[baseIndex + d] = 1;
                }
                else
                {
                    _neighbors[baseIndex + d] = -1;
                }
            }
        }

        _gScore = new int[tileCount];
        _gSeen = new int[tileCount];
        _closedSeen = new int[tileCount];
        _parent = new int[tileCount];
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

    private int NextStamp()
    {
        if (_searchStamp == int.MaxValue)
        {
            Array.Clear(_gSeen);
            Array.Clear(_closedSeen);
            _searchStamp = 0;
        }
        return ++_searchStamp;
    }

    private PathResult? Find(Hex start, Hex goal, bool wagon, HexEdge? banned = null)
    {
        if (!_indexByHex.TryGetValue(start, out int startIndex) ||
            !_indexByHex.TryGetValue(goal, out int goalIndex))
            return null;

        if (startIndex == goalIndex)
            return new PathResult(Array.Empty<Hex>(), 0);

        Searches++;
        int minStep = wagon ? _minWagonCost : _minSquadCost;
        int stamp = NextStamp();
        _open.Clear();
        long sequence = 0;

        _gSeen[startIndex] = stamp;
        _gScore[startIndex] = 0;
        _parent[startIndex] = -1;
        _open.Enqueue(startIndex,
            new OpenPriority(minStep * start.DistanceTo(goal), 0, start.Q, start.R, sequence++));

        while (_open.TryDequeue(out int currentIndex, out _))
        {
            if (_closedSeen[currentIndex] == stamp) continue;
            _closedSeen[currentIndex] = stamp;
            if (currentIndex == goalIndex) break;

            int currentG = _gScore[currentIndex];
            Hex current = _hexByIndex[currentIndex];
            int neighborBase = currentIndex * 6;

            for (int d = 0; d < 6; d++)
            {
                int slot = neighborBase + d;
                int nextIndex = _neighbors[slot];
                if (nextIndex < 0 || _closedSeen[nextIndex] == stamp) continue;

                Hex next = _hexByIndex[nextIndex];
                if (banned is { } bannedEdge &&
                    new HexEdge(current, next).Equals(bannedEdge))
                    continue;

                bool road = _staticRoad[slot] != 0 ||
                            (_roads is not null &&
                             _roads.HasActiveSegment(current, next));
                if (!road && !(_passable[currentIndex] && _passable[nextIndex]))
                    continue;

                int step = road
                    ? (wagon ? _wagonRoadCost : _balance.Road.SquadMoveCost)
                    : _terrainCost[nextIndex];
                if (step == int.MaxValue) continue;

                int tentative = currentG + step;
                if (_gSeen[nextIndex] == stamp && tentative >= _gScore[nextIndex])
                    continue;

                _gSeen[nextIndex] = stamp;
                _gScore[nextIndex] = tentative;
                _parent[nextIndex] = currentIndex;
                int f = tentative + minStep * next.DistanceTo(goal);
                _open.Enqueue(nextIndex,
                    new OpenPriority(f, tentative, next.Q, next.R, sequence++));
            }
        }

        if (_gSeen[goalIndex] != stamp)
            return null;

        var path = new List<Hex>();
        int at = goalIndex;
        while (at != startIndex)
        {
            path.Add(_hexByIndex[at]);
            at = _parent[at];
        }
        path.Reverse();
        return new PathResult(path, _gScore[goalIndex]);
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
