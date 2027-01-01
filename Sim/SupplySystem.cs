using System.Collections.Generic;

namespace BreadAndPowder.Sim;

public enum SupplyCellState
{
    /// <summary>Inside the effective field of an unlinked building (runs on local stock).</summary>
    Unlinked,
    /// <summary>Inside the effective field of a linked building.</summary>
    Linked,
    /// <summary>Inside a building's full coverage, but outside every effective field right now.</summary>
    Lost,
}

/// <summary>
/// Computes supply fields. Every completed building has two fields:
/// - full coverage at full stock (the stable planning area), and
/// - effective coverage at the current stock quantized into bands, so the
///   boundary moves in coarse readable steps instead of every single ration.
/// Effective coverage has hysteresis: a newly unlocked band is held until the
/// building loses <see cref="SupplyRules.ReleaseBands"/> bands of stock, so a
/// squad eating at the edge cannot make the field flicker wider and narrower.
/// Field reach is a budget spent on terrain or road supply cost; active roads
/// (including bridges) cost 0.6 and can be crossed. Whether a building is
/// linked is decided by its incoming shipments (Simulation.UpdateBuildingLinks)
/// and decides whether its effective field is drawn solid or hatched.
/// </summary>
public sealed class SupplySystem
{
    private static readonly HashSet<Hex> Empty = new();

    private readonly HexMap _map;
    private readonly Balance _balance;
    private readonly RoadNetwork? _roads;
    private readonly int _bandPermille;
    private readonly int _reachScalePermille;
    private readonly int _releaseBands;
    private readonly Dictionary<Hex, SupplyCellState> _overlayPlayer = new();
    private readonly Dictionary<Hex, SupplyCellState> _overlayEnemy = new();
    private readonly Dictionary<int, HeldField> _heldFields = new();
    private readonly Dictionary<int, FieldCache> _fieldCache = new();

    private readonly record struct HeldField(int Capacity, int Bands);

    /// <summary>
    /// Last full/effective fields for one building. Most recomputes are caused
    /// by ordinary stock changes; unless the held band, building definition,
    /// position or road network changed, the previous Dijkstra results remain
    /// valid and can be reused directly.
    /// </summary>
    private sealed class FieldCache
    {
        public string DefKey = string.Empty;
        public int Reach;
        public int Capacity = -1;
        public Hex Position;
        public long RoadRevision = long.MinValue;
        public HashSet<Hex> Full = Empty;
        public HashSet<Hex> Effective = Empty;
        public int EffectiveStock = -1;
        public bool Linked;
        public Faction Owner;
    }

    /// <summary>Number of field Dijkstra passes actually computed (debug/perf use).</summary>
    public long FieldsComputed { get; private set; }
    private int _lastBuildingCount = -1;

    /// <summary>Player display overlay: effective coverage plus lost full coverage.</summary>
    public IReadOnlyDictionary<Hex, SupplyCellState> Overlay => _overlayPlayer;
    public IReadOnlyDictionary<Hex, SupplyCellState> OverlayFor(Faction faction) =>
        faction == Faction.Enemy ? _overlayEnemy : _overlayPlayer;
    public long Revision { get; private set; }

    public SupplySystem(HexMap map, Balance balance, RoadNetwork? roads = null)
    {
        _map = map;
        _balance = balance;
        _roads = roads;
        _bandPermille = balance.Supply.FieldBandPermille;
        _reachScalePermille = balance.Supply.ReachScalePermille;
        _releaseBands = balance.Supply.ReleaseBands;
    }

    /// <summary>
    /// Stock used for the effective field: rounded to the nearest band
    /// (a permille of capacity), with any positive stock counting as at least
    /// one band so a building always supplies its own hex while it has food.
    /// This is the raw band; <see cref="Recompute"/> holds a wider band through
    /// short dips.
    /// </summary>
    public int EffectiveStock(BuildingDef def, int stock)
    {
        if (stock <= 0 || def.FoodStock <= 0) return 0;
        int band = BandSize(def);
        int bands = RawBands(def, stock, band);
        return System.Math.Min(def.FoodStock, bands * band);
    }

    /// <summary>Forget held bands; coverage follows raw stock again on the next recompute.</summary>
    public void ResetHeldFields() => _heldFields.Clear();

    public void Recompute(IReadOnlyList<Building> buildings)
    {
        bool overlayDirty = buildings.Count != _lastBuildingCount;
        _lastBuildingCount = buildings.Count;
        long roadRevision = _roads?.TopologyRevision ?? -1;

        // Update per-building caches and note whether the displayed overlay
        // can possibly differ. Most calls are meals or small deliveries that
        // stay inside the same held band, and should not repaint the map.
        foreach (Building building in buildings)
        {
            if (!building.IsComplete)
            {
                bool hadState = _heldFields.Remove(building.Id);
                hadState |= _fieldCache.Remove(building.Id);
                if (hadState) overlayDirty = true;
                building.SetSupply(false, Empty, Empty);
                continue;
            }

            int heldBands = HeldBands(building);
            int heldStock = heldBands <= 0
                ? 0
                : System.Math.Min(building.Def.FoodStock, heldBands * BandSize(building.Def));

            if (!_fieldCache.TryGetValue(building.Id, out FieldCache? cache))
            {
                cache = new FieldCache();
                _fieldCache[building.Id] = cache;
                overlayDirty = true;
            }

            bool geometryChanged =
                cache.DefKey != building.Def.Key ||
                cache.Reach != building.Def.Reach ||
                cache.Capacity != building.Def.FoodStock ||
                cache.Position != building.Position ||
                cache.RoadRevision != roadRevision;
            bool supplyChanged = geometryChanged;
            if (geometryChanged)
            {
                cache.DefKey = building.Def.Key;
                cache.Reach = building.Def.Reach;
                cache.Capacity = building.Def.FoodStock;
                cache.Position = building.Position;
                cache.RoadRevision = roadRevision;
                cache.Full = ComputeField(building.Def, building.Position, building.Def.FoodStock);
                cache.Effective = Empty;
                cache.EffectiveStock = -1;
                FieldsComputed++;
                overlayDirty = true;
            }

            if (cache.EffectiveStock != heldStock)
            {
                cache.Effective = heldStock <= 0
                    ? Empty
                    : ComputeField(building.Def, building.Position, heldStock);
                cache.EffectiveStock = heldStock;
                FieldsComputed++;
                overlayDirty = true;
                supplyChanged = true;
            }

            if (cache.Linked != building.IsLinked || cache.Owner != building.Owner)
            {
                cache.Linked = building.IsLinked;
                cache.Owner = building.Owner;
                overlayDirty = true;
                supplyChanged = true;
            }

            if (supplyChanged)
                building.SetSupply(building.IsLinked, cache.Effective, cache.Full);
        }

        if (!overlayDirty) return;

        _overlayPlayer.Clear();
        _overlayEnemy.Clear();
        foreach (Building building in buildings)
        {
            if (!building.IsComplete ||
                !_fieldCache.TryGetValue(building.Id, out FieldCache? cache))
                continue;

            Dictionary<Hex, SupplyCellState>? overlay = building.Owner switch
            {
                Faction.Player => _overlayPlayer,
                Faction.Enemy => _overlayEnemy,
                _ => null,
            };
            if (overlay is null) continue;

            foreach (Hex hex in cache.Full)
            {
                SupplyCellState desired = cache.Effective.Contains(hex)
                    ? (building.IsLinked ? SupplyCellState.Linked : SupplyCellState.Unlinked)
                    : SupplyCellState.Lost;
                if (!overlay.TryGetValue(hex, out SupplyCellState current) ||
                    Rank(desired) > Rank(current))
                    overlay[hex] = desired;
            }
        }

        Revision++;
    }

    /// <summary>
    /// The band level used for coverage: rises at once, falls only after the
    /// building has lost the configured number of bands, one band at a time.
    /// </summary>
    private int HeldBands(Building building)
    {
        int capacity = building.Def.FoodStock;
        int band = BandSize(building.Def);
        int raw = RawBands(building.Def, building.FoodStock, band);

        int held;
        if (!_heldFields.TryGetValue(building.Id, out HeldField field) || field.Capacity != capacity)
        {
            held = raw;
        }
        else
        {
            held = field.Bands;
            if (raw > held)
            {
                held = raw;
            }
            else if (raw == 0)
            {
                held = 0;
            }
            else if (held > raw)
            {
                held = _releaseBands <= 0
                    ? raw
                    : held - raw >= _releaseBands
                        ? held - 1
                        : held;
            }
        }

        _heldFields[building.Id] = new HeldField(capacity, held);
        return held;
    }

    private int BandSize(BuildingDef def) =>
        System.Math.Max(1, def.FoodStock * _bandPermille / 1000);

    private static int RawBands(BuildingDef def, int stock, int band)
    {
        if (stock <= 0 || def.FoodStock <= 0) return 0;
        int bands = (stock + band / 2) / band;
        if (bands < 1) bands = 1;
        int maxBands = def.FoodStock / band;
        return System.Math.Min(maxBands, bands);
    }

    private static int Rank(SupplyCellState state) => state switch
    {
        SupplyCellState.Linked => 2,
        SupplyCellState.Unlinked => 1,
        _ => 0,
    };

    public HashSet<Hex> ComputeField(BuildingDef def, Hex origin, int stock)
    {
        var result = new HashSet<Hex>();
        if (stock <= 0 || !_map.Contains(origin)) return result;

        long budget = (long)def.Reach * _balance.CostScale * _reachScalePermille * stock /
                      ((long)def.FoodStock * 1000);
        var distance = new Dictionary<Hex, int> { [origin] = 0 };
        var queue = new PriorityQueue<Hex, int>();
        queue.Enqueue(origin, 0);
        result.Add(origin);

        while (queue.TryDequeue(out Hex current, out int currentCost))
        {
            if (!distance.TryGetValue(current, out int known) || currentCost != known)
                continue;

            foreach (Hex direction in Hex.Directions)
            {
                Hex next = current + direction;
                if (!HexPathfinder.StepAllowed(_map, _roads, current, next)) continue;

                bool onRoad = _roads is not null
                    ? _roads.HasActiveRoad(current, next)
                    : _map.HasRoad(current, next);
                int stepCost = onRoad
                    ? _balance.Road.SupplyCost
                    : _map.TerrainAt(next)!.SupplyCost;
                int nextCost = currentCost + stepCost;
                if (nextCost > budget) continue;

                if (distance.TryGetValue(next, out int previous) && nextCost >= previous)
                    continue;

                distance[next] = nextCost;
                result.Add(next);
                queue.Enqueue(next, nextCost);
            }
        }

        return result;
    }

    /// <summary>
    /// Field a not-yet-built building would have at the given stock. A new
    /// building has no incoming shipment yet, so it previews as unlinked
    /// (running on local stock) until a route is created.
    /// </summary>
    public (bool Linked, HashSet<Hex> Field) Preview(
        BuildingDef def,
        Hex position,
        Faction owner,
        int stock)
    {
        var field = ComputeField(def, position, stock);
        return (false, field);
    }
}
