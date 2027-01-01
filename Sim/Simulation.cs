namespace BreadAndPowder.Sim;

using BreadAndPowder.Protocol;
using System;
using System.Diagnostics;
using System.Linq;

/// <summary>
/// Root of the deterministic simulation. Rendering code may read state and
/// submit commands, but it must never mutate this object directly.
/// </summary>
public sealed class Simulation
{
    public Balance Balance { get; }
    public HexMap Map { get; }
    public SimRandom Random { get; }
    public ulong Seed { get; }
    public long TickCount { get; private set; }
    /// <summary>Commands applied at the start of the most recent tick.</summary>
    public IReadOnlyList<GameCommand> AppliedCommandsThisTick => _appliedCommands;
    public int PendingCommandCount
    {
        get
        {
            int count = 0;
            foreach (List<GameCommand> list in _scheduledCommands.Values)
                count += list.Count;
            return count;
        }
    }
    public RoadNetwork Roads { get; }
    public SupplySystem Supply { get; }

    private readonly List<Squad> _squads = new();
    private readonly Dictionary<int, Squad> _squadsById = new();
    private readonly HexPathfinder _pathfinder;
    private readonly Dictionary<PathQueryKey, PathResult?> _pathCache = new();
    private readonly Queue<PathQueryKey> _pathCacheOrder = new();
    private long _pathCacheRevision = long.MinValue;
    private readonly SortedSet<int> _pendingRouteUpdates = new();

    private readonly record struct PathQueryKey(Hex From, Hex To, bool Wagon);

    /// <summary>Simulation path-query cache statistics (diagnostics/tests only).</summary>
    public long PathCacheHits { get; private set; }
    public long PathCacheMisses { get; private set; }
    public long PathSearches => _pathfinder.Searches;
    public int PendingRouteUpdateCount => _pendingRouteUpdates.Count;

    private readonly List<Building> _buildings = new();
    private readonly Dictionary<int, Building> _buildingsById = new();
    private readonly Dictionary<Hex, Building> _buildingsByHex = new();

    private readonly List<Extractor> _extractors = new();
    private readonly Dictionary<int, Extractor> _extractorsById = new();
    private readonly Dictionary<Hex, Extractor> _extractorsByHex = new();

    private readonly List<Shipment> _shipments = new();
    private readonly Dictionary<int, Shipment> _shipmentsById = new();

    private readonly List<DropWagon> _dropWagons = new();
    private readonly Dictionary<int, DropWagon> _dropWagonsById = new();

    private readonly List<LootCrate> _lootCrates = new();
    private readonly Dictionary<Hex, LootCrate> _lootByHex = new();

    private readonly List<Alert> _alerts = new();
    private readonly Dictionary<Faction, FactionEconomy> _economies = new();
    private readonly Dictionary<Faction, int> _extraWagons = new();
    private readonly List<SimEvent> _events = new();
    private readonly List<CombatStrike> _strikes = new();
    private readonly List<BuildingStrike> _buildingStrikes = new();
    private readonly Dictionary<Faction, AiController> _aiControllers = new();
    private readonly Dictionary<long, List<GameCommand>> _scheduledCommands = new();
    private readonly Dictionary<int, int> _nextCommandSequence = new();
    private readonly List<GameCommand> _appliedCommands = new();
    private readonly Dictionary<int, bool> _groupHoldScratch = new();

    // Reused hot-path buffers (cleared per use; the sim is single-threaded).
    private readonly List<Squad> _aliveScratch = new();
    private readonly List<CombatStrike> _pendingUnits = new();
    private readonly List<BuildingStrike> _pendingBuildings = new();
    private HashSet<int> _engagedScratch = new();
    private readonly List<Squad> _engagedSquadsScratch = new();
    private readonly HashSet<int> _visitedScratch = new();
    private readonly List<Squad> _clusterScratch = new();
    private readonly Queue<Squad> _clusterQueue = new();
    private readonly List<Shipment> _shipmentOrderCache = new();
    private bool _shipmentOrderDirty = true;
    private readonly HashSet<HexEdge> _newRoadEdgesThisStep = new();
    private readonly HashSet<HexEdge> _routeAffectingRoadEdges = new();
    private readonly List<RoadSegment> _sortedRoadScratch = new();
    private long _sortedRoadRevision = long.MinValue;
    private static readonly Faction[] PlayableFactions = { Faction.Player, Faction.Enemy };
    private static readonly Faction[] AllFactions = { Faction.Player, Faction.Enemy, Faction.Neutral };

    /// <summary>Set when a faction captures the enemy capital; the sim then freezes.</summary>
    public Faction? Winner { get; private set; }

    /// <summary>Capture progress (ticks) against the given defender's capital, if any.</summary>
    public int CaptureProgressTicks(Faction defender)
    {
        foreach (Building building in _buildings)
        {
            if (building.Owner == defender && building.Def.IsCapital)
                return building.CaptureProgressTicks;
        }
        return 0;
    }

    /// <summary>Optional wall-clock profiling (debug only; never affects decisions).</summary>
    public bool PerfEnabled { get; set; }
    public double PerfAiMs { get; private set; }
    public double PerfAiMaxMs { get; private set; }
    public double PerfCombatMs { get; private set; }
    public double PerfBattlesMs { get; private set; }
    public double PerfSupplyMs { get; private set; }
    public long PerfSamples { get; private set; }
    private readonly Dictionary<(Faction Owner, SquadType Type), int> _recruitSerial = new();
    private readonly List<Battle> _battles = new();
    private HashSet<int> _engagedLastTick = new();

    private int _nextSquadId = 1;
    private int _nextBuildingId = 1;
    private int _nextExtractorId = 1;
    private int _nextWagonId = 1;
    private int _nextLootId = 1;
    private int _nextDropWagonId = 1;
    private int _nextShipmentId = 1;
    private int _nextRoadProjectId = 1;
    private int _nextAlertId = 1;

    public IReadOnlyList<Squad> Squads => _squads;
    public IReadOnlyList<Building> Buildings => _buildings;
    public IReadOnlyList<Extractor> Extractors => _extractors;
    public IReadOnlyList<Shipment> Shipments => _shipments;
    public IReadOnlyList<DropWagon> DropWagons => _dropWagons;
    public IReadOnlyList<LootCrate> LootCrates => _lootCrates;
    public IReadOnlyList<Alert> Alerts => _alerts;
    public Alert? LatestAlert => _alerts.Count > 0 ? _alerts[^1] : null;
    public IReadOnlyList<SimEvent> Events => _events;
    /// <summary>Attacks resolved in the most recent tick, for presentation only.</summary>
    public IReadOnlyList<CombatStrike> StrikesThisTick => _strikes;
    /// <summary>Building attacks resolved in the most recent tick.</summary>
    public IReadOnlyList<BuildingStrike> BuildingStrikesThisTick => _buildingStrikes;
    /// <summary>Current battle clusters (rebuilt every tick).</summary>
    public IReadOnlyList<Battle> Battles => _battles;

    /// <summary>Registers (or replaces) the AI controller for a faction.</summary>
    public void RegisterAiController(AiController controller)
    {
        if (controller.Owner == Faction.Neutral)
            throw new ArgumentOutOfRangeException(nameof(controller), "AI cannot control Neutral.");
        _aiControllers[controller.Owner] = controller;
    }

    public AiController? AiControllerFor(Faction owner) =>
        _aiControllers.TryGetValue(owner, out AiController? controller) ? controller : null;

    public IReadOnlyList<AiController> AiControllers =>
        _aiControllers.Values.OrderBy(c => (int)c.Owner).ToArray();

    public Simulation(Balance balance, HexMap map, ulong? seed = null)
    {
        Balance = balance;
        Map = map;
        Seed = seed ?? balance.Seed;
        Random = new SimRandom(Seed);
        Roads = new RoadNetwork(map);
        _pathfinder = new HexPathfinder(map, balance, Roads);
        Supply = new SupplySystem(map, balance, Roads);

        foreach (Faction faction in AllFactions)
        {
            int timber = faction == Faction.Neutral ? 0 : balance.Economy.StartingTimber;
            _economies.Add(faction, new FactionEconomy(faction, timber));
            _extraWagons.Add(faction, 0);
        }

        SeedStartingRoads(map);
        SeedStartingBuildings();
        SeedExtractors();
        SeedSquads();
        SeedStartingShipments();

        // Starting shipment routes were already computed in SeedStartingShipments.
        RefreshLogistics(networkChanged: false, emitAlerts: false);
    }

    // ------------------------------------------------------------ path queries

    /// <summary>
    /// Cached path query used by orders, combat chase, guards, wagon legs and
    /// shipment routing. The road topology revision invalidates all entries;
    /// terrain and balance are immutable for the lifetime of a simulation.
    /// </summary>
    private PathResult? FindCachedPath(Hex from, Hex to, bool wagon)
    {
        long revision = Roads.TopologyRevision;
        if (_pathCacheRevision != revision)
        {
            _pathCache.Clear();
            _pathCacheOrder.Clear();
            _pathCacheRevision = revision;
        }

        var key = new PathQueryKey(from, to, wagon);
        if (_pathCache.TryGetValue(key, out PathResult? cached))
        {
            PathCacheHits++;
            return cached;
        }

        PathCacheMisses++;
        PathResult? result = wagon
            ? _pathfinder.FindWagonPath(from, to)
            : _pathfinder.FindPath(from, to);
        _pathCache[key] = result;
        _pathCacheOrder.Enqueue(key);

        int maxSize = Math.Max(1, Balance.Routes.PathCacheSize);
        while (_pathCache.Count > maxSize && _pathCacheOrder.Count > 0)
        {
            PathQueryKey oldest = _pathCacheOrder.Dequeue();
            _pathCache.Remove(oldest);
        }
        return result;
    }

    private PathResult? FindCachedPathVia(IReadOnlyList<Hex> stops, bool wagon)
    {
        if (stops.Count == 0) return null;
        if (stops.Count == 1) return new PathResult(Array.Empty<Hex>(), 0);

        var combined = new List<Hex>();
        int total = 0;
        Hex at = stops[0];
        for (int i = 1; i < stops.Count; i++)
        {
            PathResult? leg = FindCachedPath(at, stops[i], wagon);
            if (leg is null) return null;
            combined.AddRange(leg.Path);
            total += leg.Cost;
            at = stops[i];
        }
        return new PathResult(combined, total);
    }

    /// <summary>
    /// Spreads failed path retries across the second by entity id so a group
    /// of blocked squads/wagons does not all run A* on the same tick.
    /// </summary>
    private long NextStaggeredPathRetryTick(int id)
    {
        int tps = Math.Max(1, Balance.TicksPerSecond);
        int offset = id % tps;
        if (offset < 0) offset += tps;
        return TickCount + tps + offset;
    }

    // ------------------------------------------------------------ construction

    private void SeedStartingRoads(HexMap map)
    {
        foreach (MapRoad road in map.StartingRoads)
        {
            for (int i = 1; i < road.Path.Count; i++)
            {
                Hex a = road.Path[i - 1];
                Hex b = road.Path[i];
                var edge = new HexEdge(a, b);
                if (Roads.HasStaticRoad(a, b) || Roads.SegmentAt(edge) is not null) continue;

                bool bridge = IsBridgeEdge(edge);
                RoadKind kind = bridge ? RoadKind.Bridge : RoadKind.Road;
                int cost = RoadStepPrice(b, !Map.IsPassable(b));
                int sabotageTicks = bridge
                    ? Balance.Road.BridgeSabotageTicks
                    : Balance.Road.SabotageTicks;
                var segment = new RoadSegment(edge, road.Owner, kind, cost, sabotageTicks)
                {
                    State = RoadSegmentState.Active,
                };
                Roads.Put(segment);
            }
        }
    }

    private void SeedStartingBuildings()
    {
        BuildingDef? townDef = Balance.Buildings.TryGetValue("town", out BuildingDef? town)
            ? town
            : Balance.Buildings
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => pair.Value)
                .FirstOrDefault(b => b.IsStarting);

        if (townDef is not null)
        {
            foreach (MapSite site in Map.Sites.Where(s => s.Kind == MapSiteKind.Town))
            {
                AddBuilding(new Building(
                    _nextBuildingId++,
                    townDef,
                    site.Owner,
                    site.Position,
                    complete: true,
                    initialFoodStock: Balance.Economy.TownStartingFood));
            }
        }

        foreach (MapBuilding placed in Map.StartingBuildings)
        {
            if (!Balance.Buildings.TryGetValue(placed.Kind, out BuildingDef? def))
                throw new InvalidDataException(
                    $"map: starting building '{placed.Name}' has unknown kind '{placed.Kind}'.");
            AddBuilding(new Building(
                _nextBuildingId++,
                def,
                placed.Owner,
                placed.Position,
                complete: true));
        }
    }

    private void SeedExtractors()
    {
        foreach (MapSite site in Map.Sites)
        {
            if (site.Kind is not (MapSiteKind.Farm or MapSiteKind.LumberCamp)) continue;

            string key = site.Kind == MapSiteKind.Farm ? "farm" : "lumber";
            if (!Balance.Extractors.TryGetValue(key, out ExtractorDef? extractorDef))
                throw new InvalidDataException(
                    $"map: no extractor definition '{key}' for site '{site.Name}'.");

            var extractor = new Extractor(
                _nextExtractorId++, extractorDef, site.Owner, site.Position,
                complete: true, reserve: site.Reserve);
            _extractors.Add(extractor);
            _extractorsById.Add(extractor.Id, extractor);
            _extractorsByHex.Add(extractor.Position, extractor);
        }
    }

    private void SeedSquads()
    {
        foreach (SquadSpawn spawn in Map.StartingSquads)
        {
            var squad = new Squad(
                _nextSquadId++,
                spawn.Name,
                spawn.Owner,
                spawn.Position,
                Balance.Squads,
                Balance.SquadTypes[spawn.Type],
                Balance.Combat.ArcherStillTicksBeforeShot);
            _squads.Add(squad);
            _squadsById.Add(squad.Id, squad);
        }
    }

    private void SeedStartingShipments()
    {
        foreach (MapShipment ms in Map.StartingShipments)
        {
            RouteEndpoint source = ResolveSourceByHex(ms.Owner, ms.Source);
            Building? destination = BuildingAt(ms.Destination);
            if (destination is null || destination.Owner != ms.Owner)
                throw new InvalidDataException(
                    $"map: shipment '{ms.Name}' destination {ms.Destination} is not a {ms.Owner} building.");

            ShipmentRejection rejection = ValidateEndpoints(
                ms.Owner, source, destination.Id, out destination, out Extractor? extractor, out Building? sourceBuilding);
            if (rejection != ShipmentRejection.None)
                throw new InvalidDataException(
                    $"map: shipment '{ms.Name}' has an invalid route ({rejection}).");

            if (ms.Wagons < Balance.Routes.MinWagonsPerRoute || ms.Wagons > Balance.Routes.MaxWagonsPerRoute)
                throw new InvalidDataException(
                    $"map: shipment '{ms.Name}' has {ms.Wagons} wagons, outside the allowed range.");
            if (ms.Wagons > FreeWagons(ms.Owner))
                throw new InvalidDataException(
                    $"map: shipment '{ms.Name}' needs {ms.Wagons} wagons but only {FreeWagons(ms.Owner)} are free.");

            foreach (Hex waypoint in ms.Waypoints)
            {
                if (!Map.Contains(waypoint))
                    throw new InvalidDataException(
                        $"map: shipment '{ms.Name}' waypoint {waypoint} is outside the map.");
            }

            var stops = new List<Hex> { source.IsExtractor ? extractor!.Position : sourceBuilding!.Position };
            stops.AddRange(ms.Waypoints);
            stops.Add(destination!.Position);
            if (FindCachedPathVia(stops, wagon: true) is null)
                throw new InvalidDataException($"map: shipment '{ms.Name}' has no path.");

            string sourceLabel = source.IsExtractor ? extractor!.Def.Name : sourceBuilding!.Def.Name;
            ResourceType cargo = source.IsExtractor ? extractor!.Def.Resource : ResourceType.Food;
            Shipment shipment = BuildShipment(
                ms.Name, ms.Owner, source, destination, cargo, sourceLabel,
                stops[0], ms.Wagons, ms.Priority, ms.CutPolicy, ms.Waypoints);
            InitializeShipmentRoute(shipment);
        }
    }

    private RouteEndpoint ResolveSourceByHex(Faction owner, Hex hex)
    {
        Extractor? extractor = _extractors.FirstOrDefault(e => e.Position == hex && e.Owner == owner);
        if (extractor is not null) return RouteEndpoint.FromExtractor(extractor.Id);

        Building? building = BuildingAt(hex);
        if (building is not null && building.Owner == owner) return RouteEndpoint.FromBuilding(building.Id);
        return new RouteEndpoint(0, 0);
    }

    // ------------------------------------------------------------ accessors

    public Squad? GetSquad(int id) =>
        _squadsById.TryGetValue(id, out Squad? squad) ? squad : null;

    public Building? GetBuilding(int id) =>
        _buildingsById.TryGetValue(id, out Building? building) ? building : null;

    public Building? BuildingAt(Hex position) =>
        _buildingsByHex.TryGetValue(position, out Building? building) ? building : null;

    public Extractor? GetExtractor(int id) =>
        _extractorsById.TryGetValue(id, out Extractor? extractor) ? extractor : null;

    public Extractor? ExtractorAt(Hex position) =>
        _extractorsByHex.TryGetValue(position, out Extractor? extractor) ? extractor : null;

    public Shipment? GetShipment(int id) =>
        _shipmentsById.TryGetValue(id, out Shipment? shipment) ? shipment : null;

    public DropWagon? GetDropWagon(int id) =>
        _dropWagonsById.TryGetValue(id, out DropWagon? wagon) ? wagon : null;

    public IEnumerable<DropWagon> DropWagonsAt(Hex position) =>
        _dropWagons.Where(wagon => wagon.Position == position ||
                                   wagon.Phase == DropWagonPhase.Waiting &&
                                   wagon.Target == position);

    public LootCrate? LootAt(Hex position) =>
        _lootByHex.TryGetValue(position, out LootCrate? crate) ? crate : null;

    public FactionEconomy GetEconomy(Faction faction) => _economies[faction];

    /// <summary>Food stored across all completed buildings owned by a faction.</summary>
    public int GetTotalFood(Faction owner)
    {
        int total = 0;
        foreach (Building building in _buildings)
        {
            if (building.Owner == owner && building.IsComplete)
                total += building.FoodStock;
        }
        return total;
    }

    public IEnumerable<ShipmentWagon> EnumerateWagons()
    {
        foreach (Shipment shipment in _shipments)
        {
            foreach (ShipmentWagon wagon in shipment._wagons)
                yield return wagon;
        }
    }

    public IEnumerable<ShipmentWagon> WagonsAt(Hex position) =>
        EnumerateWagons().Where(wagon => wagon.Position == position);

    // ------------------------------------------------------------ wagon pool

    public int WagonPoolCapacity(Faction owner)
    {
        int warehouses = 0;
        foreach (Building building in _buildings)
        {
            if (building.Owner == owner && building.IsComplete && building.Def.Key == "warehouse")
                warehouses++;
        }
        return Balance.Routes.WagonPool +
               warehouses * Balance.Routes.WagonsPerWarehouse +
               _extraWagons[owner];
    }

    public int WagonsInUse(Faction owner)
    {
        int used = 0;
        foreach (Shipment shipment in _shipments)
        {
            if (shipment.Owner == owner) used += shipment.WagonCount;
        }
        return used;
    }

    public int FreeWagons(Faction owner) =>
        Math.Max(0, WagonPoolCapacity(owner) - WagonsInUse(owner));

    public bool CanBuyExtraWagon(Faction owner) =>
        GetEconomy(owner).CanAfford(Balance.Routes.ExtraWagonTimberCost);

    /// <summary>Buys one extra wagon for the faction's shared pool.</summary>
    internal bool TryBuyExtraWagon(Faction owner)
    {
        if (!GetEconomy(owner).TrySpendTimber(Balance.Routes.ExtraWagonTimberCost))
            return false;
        _extraWagons[owner]++;
        return true;
    }

    // ------------------------------------------------------------ commands

    /// <summary>
    /// Queues a command for the next tick. Player UI, AI and tests all use this
    /// path so the simulation has one deterministic mutation entry point.
    /// </summary>
    public void SubmitCommand(GameCommand command) =>
        ScheduleCommandAt(TickCount + 1, command);

    /// <summary>
    /// Queues a command for an exact tick (used by replay playback and the
    /// online session). Late ticks clamp to the next future tick.
    /// </summary>
    public void ScheduleCommandAt(long tick, GameCommand command)
    {
        if (command is null) throw new ArgumentNullException(nameof(command));
        if (command.Owner is < (int)Faction.Player or > (int)Faction.Enemy)
            throw new ArgumentOutOfRangeException(nameof(command), "command owner must be player or enemy");
        if (command.Ids.Length > 256 || command.Values.Length > 64 ||
            command.Hexes.Length > 2048 || command.Key.Length > 64)
            throw new ArgumentException("command payload is too large", nameof(command));

        long target = Math.Max(tick, TickCount + 1);
        GameCommand copy = command.Clone();
        copy.Tick = target;
        if (copy.Sequence <= 0)
        {
            _nextCommandSequence.TryGetValue(copy.Owner, out int next);
            copy.Sequence = next + 1;
            _nextCommandSequence[copy.Owner] = copy.Sequence;
        }

        if (!_scheduledCommands.TryGetValue(target, out List<GameCommand>? list))
        {
            list = new List<GameCommand>();
            _scheduledCommands[target] = list;
        }
        list.Add(copy);
    }

    private void ApplyScheduledCommands()
    {
        _appliedCommands.Clear();
        if (!_scheduledCommands.TryGetValue(TickCount, out List<GameCommand>? commands))
            return;

        _scheduledCommands.Remove(TickCount);
        commands.Sort(static (a, b) =>
        {
            int byOwner = a.Owner.CompareTo(b.Owner);
            return byOwner != 0 ? byOwner : a.Sequence.CompareTo(b.Sequence);
        });

        foreach (GameCommand command in commands)
        {
            _appliedCommands.Add(command);
            ApplyCommand(command);
        }
    }

    /// <summary>Applies one already-ordered command. Rejections are no-ops.</summary>
    private void ApplyCommand(GameCommand command)
    {
        Faction owner = (Faction)command.Owner;
        switch (command.KindValue)
        {
            case CommandKind.GroupMove:
                if (command.Hexes.Length < 1 || command.Values.Length < 1) return;
                IssueGroupMove(command.Ids, ToHex(command.Hexes[0]), owner,
                    (SquadMoveMode)command.Values[0]);
                return;
            case CommandKind.FocusSquad:
                if (command.Values.Length < 1) return;
                IssueFocusOrder(command.Ids, command.Values[0], owner);
                return;
            case CommandKind.AttackBuilding:
                if (command.Values.Length < 1) return;
                IssueBuildingAttackOrder(command.Ids, command.Values[0], owner);
                return;
            case CommandKind.Retreat:
                IssueRetreat(command.Ids, owner);
                return;
            case CommandKind.GuardRoad:
                if (command.Hexes.Length < 2) return;
                IssueGuardOrder(command.Ids, new HexEdge(ToHex(command.Hexes[0]), ToHex(command.Hexes[1])), owner);
                return;
            case CommandKind.SetRally:
                if (command.Values.Length < 2) return;
                SetRallyPoint(command.Values[0],
                    command.Values[1] != 0 && command.Hexes.Length > 0 ? ToHex(command.Hexes[0]) : null,
                    owner);
                return;
            case CommandKind.Recruit:
                if (command.Values.Length < 2) return;
                TryEnqueueRecruit(command.Values[0], (SquadType)command.Values[1], owner, out _);
                return;
            case CommandKind.CancelRecruit:
                if (command.Values.Length < 1) return;
                CancelLastRecruit(command.Values[0], owner);
                return;
            case CommandKind.Upgrade:
                if (command.Values.Length < 1) return;
                TryStartUpgrade(command.Values[0], owner, out _);
                return;
            case CommandKind.BuyWagon:
                TryBuyExtraWagon(owner);
                return;
            case CommandKind.PlaceBuilding:
                if (command.Hexes.Length < 1) return;
                TryPlaceBuilding(command.Key, ToHex(command.Hexes[0]), owner, out _, out _);
                return;
            case CommandKind.PlaceExtractor:
                if (command.Hexes.Length < 1) return;
                TryPlaceExtractor(command.Key, ToHex(command.Hexes[0]), owner, out _, out _);
                return;
            case CommandKind.BuildRoad:
                if (command.Hexes.Length < 2) return;
                TryBuildRoad(owner, command.Hexes.Select(ToHex).ToList(), out _, out _);
                return;
            case CommandKind.CreateShipment:
                ApplyCreateShipment(command, owner);
                return;
            case CommandKind.UpdateShipment:
                ApplyUpdateShipment(command, owner);
                return;
            case CommandKind.PauseShipment:
                if (command.Values.Length < 2) return;
                SetShipmentPaused(owner, command.Values[0], command.Values[1] != 0, out _);
                return;
            case CommandKind.DeleteShipment:
                if (command.Values.Length < 1) return;
                TryDeleteShipment(owner, command.Values[0], out _);
                return;
            case CommandKind.DropRequest:
                if (command.Hexes.Length < 1) return;
                TryStartDropRequest(
                    ToHex(command.Hexes[0]), owner,
                    command.Values.Length > 0 ? command.Values[0] : 0,
                    out _, out _);
                return;
            case CommandKind.CombineSquads:
                IssueCombineSquads(command.Ids, owner);
                return;
            case CommandKind.SplitSquads:
                IssueSplitSquads(command.Ids, owner);
                return;
            case CommandKind.DestroyRoad:
                if (command.Hexes.Length < 2) return;
                IssueDestroyRoad(owner, new HexEdge(ToHex(command.Hexes[0]), ToHex(command.Hexes[1])));
                return;
        }
    }

    private void ApplyCreateShipment(GameCommand command, Faction owner)
    {
        if (command.Values.Length < 6) return;
        RouteEndpoint source = command.Values[0] != 0
            ? RouteEndpoint.FromExtractor(command.Values[1])
            : RouteEndpoint.FromBuilding(command.Values[1]);
        TryCreateShipment(
            owner, source, command.Values[2], command.Values[3],
            (ShipmentPriority)command.Values[4], (CutPolicy)command.Values[5],
            command.Hexes.Select(ToHex).ToList(), out _, out _);
    }

    private void ApplyUpdateShipment(GameCommand command, Faction owner)
    {
        if (command.Values.Length < 4) return;
        TryUpdateShipment(
            owner, command.Values[0], command.Values[1],
            (ShipmentPriority)command.Values[2], (CutPolicy)command.Values[3],
            command.Hexes.Select(ToHex).ToList(), out _);
    }

    private static Hex ToHex(HexDto hex) => new(hex.Q, hex.R);

    // ------------------------------------------------------------ state hash

    /// <summary>
    /// Canonical hash of every piece of simulation state that can affect future
    /// ticks. Dictionaries are sorted before hashing; AI internals are excluded
    /// because AI actions are recorded as commands in replays.
    /// </summary>
    public ulong ComputeStateHash()
    {
        StateHasher h = StateHasher.Create();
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
            h.AddInt(squad.GuardIndex);
            h.AddInt(squad.GuardTargets.Count);
            foreach (Hex guard in squad.GuardTargets) AddHex(h, guard);
        }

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

        foreach (int id in _engagedLastTick.OrderBy(id => id))
            h.AddInt(id);

        return h.Value;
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

            // Guarding squads stop patrolling to fight enemies in range or an
            // attacker they are engaging; they resume the patrol afterwards.
            bool guardEngaged = squad.IsGuarding &&
                (squad.EngageTargetId > 0 || EnemyInEngagementRange(squad));
            if (squad.IsGuarding && guardEngaged && !squad.IsChasingCombatTarget &&
                squad.IsMoving && squad.MoveMode == SquadMoveMode.Idle)
                ClearGroupPaths(squad);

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

            if (squad.IsAlive && squad.IsGuarding && !squad.IsMoving &&
                !guardEngaged && !squad.IsChasingCombatTarget)
                ContinueGuardPatrol(squad);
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

    private int GetSquadSpeed(Squad squad)
    {
        int speed = GetSquadSpeedRaw(squad);
        if (squad.PaceLimit > 0)
            speed = Math.Min(speed, squad.PaceLimit);
        return Math.Max(1, speed);
    }

    /// <summary>Speed before any group pace cap, used to compute a new group's pace.</summary>
    private int GetSquadSpeedRaw(Squad squad)
    {
        int speed = Math.Max(1, Balance.Squads.SpeedPermillePerSecond / Balance.TicksPerSecond);
        speed = Math.Max(1, speed * squad.Def.SpeedPermille / 1000);

        if (squad.IsSupported)
            speed = Math.Max(1, speed * (1000 + Balance.Squads.SuppliedSpeedBonusPermille) / 1000);
        else if (squad.IsOutOfFood && !squad.IsHeadingToSupply)
            speed = Math.Max(1, speed * (1000 - Balance.Squads.HungrySpeedPenaltyPermille) / 1000);

        if (squad.IsRetreating)
            speed = Math.Max(1, speed * Balance.Combat.RetreatSpeedPermille / 1000);

        if (squad.SlowTicksRemaining > 0)
            speed = Math.Max(1, speed * (1000 - Balance.Combat.VolleySlowPermille) / 1000);

        return speed;
    }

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
                else if (!squad.IsMoving && !squad.IsGuarding && TickCount >= squad.NextFocusPathTick)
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
                    else if (!squad.IsMoving && !squad.IsGuarding && TickCount >= squad.NextFocusPathTick)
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
            // stop a plain Move / guard patrol / out-of-range focus chase, while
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
                    bool mustStop = target.MoveMode == SquadMoveMode.Move ||
                                    outOfReach ||
                                    target.IsGuarding;
                    if (mustStop)
                        ClearGroupPaths(target);
                }
                else if (target.IsGuarding && !wasChasing)
                {
                    ClearGroupPaths(target); // stop a guard patrol; chase paths stay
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
        CombatRules rules = Balance.Combat;

        // HP/s scaled to one hit every AttackIntervalTicks, in thousandths of a
        // health-permille (100 HP = 1000 permille). DPS is unchanged.
        long milli = (long)attacker.Def.DamagePerSecond * 10L * 1000L *
                     rules.AttackIntervalTicks / Balance.TicksPerSecond;
        milli = milli * variancePermille / 1000;

        if (attacker.Def.Counters == target.Type)
            milli = milli * rules.CounterDamagePermille / 1000;
        else if (target.Def.Counters == attacker.Type)
            milli = milli * rules.CounteredDamagePermille / 1000;

        if (chargeHit)
            milli = milli * rules.ChargeDamagePermille / 1000;
        if (braceBonus)
            milli = milli * rules.BraceDamagePermille / 1000;

        milli = milli * AttackerDamageFactor(attacker) / 1000;

        if (target.HungerState == SquadHungerState.Normal)
            milli = milli * rules.SuppliedDefensePermille / 1000;

        if (HasFriendlyTownNear(target))
            milli = milli * rules.TownWallDefensePermille / 1000;

        TerrainDef? terrain = Map.TerrainAt(target.Position);
        if (terrain is not null)
            milli = milli * (1000 - terrain.DefensePermille) / 1000;

        TerrainDef? attackerTerrain = Map.TerrainAt(attacker.Position);
        if (attackerTerrain is not null &&
            attacker.Def.FavoredTerrain == attackerTerrain.Code &&
            attacker.Def.FavoredTerrainDamagePermille != 1000)
            milli = milli * attacker.Def.FavoredTerrainDamagePermille / 1000;

        if (target.IsRetreating)
            milli = milli * rules.RetreatDamageTakenPermille / 1000;

        if (target.DisengagePenaltyTicks > 0)
            milli = milli * rules.MoveOutOfMeleeDamageTakenPermille / 1000;

        // Only the target being adjacent makes an archer fight in melee.
        bool inMelee = distance <= 1;
        if (inMelee)
            milli = milli * attacker.Def.MeleeDamagePermille / 1000;

        kind = attacker.Type switch
        {
            SquadType.Archer => inMelee ? CombatAttackKind.Melee : CombatAttackKind.Arrow,
            SquadType.Cavalry => chargeHit ? CombatAttackKind.Charge : CombatAttackKind.Melee,
            SquadType.Catapult => CombatAttackKind.Catapult,
            _ => CombatAttackKind.Melee,
        };

        milli = Math.Max(1, milli);
        return (int)Math.Min(int.MaxValue, milli);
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
        int attackerDamage = ComputeDamage(
            attacker, target, distance, 1000, out _, chargeHit, attackerBrace);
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
        if (attacker.Def.Counters == target.Type)
            reasons.Add($"{attacker.Def.Name} counter {target.Def.Name}");
        else if (target.Def.Counters == attacker.Type)
            reasons.Add($"{attacker.Def.Name} are countered by {target.Def.Name}");
        if (chargeHit) reasons.Add("charge ready");
        if (attackerBrace) reasons.Add("brace bonus ready");
        if (IsBraced(target)) reasons.Add("pikemen are braced");
        TerrainDef? attackerTerrain = Map.TerrainAt(attacker.Position);
        if (attackerTerrain is not null &&
            attacker.Def.FavoredTerrain == attackerTerrain.Code &&
            attacker.Def.FavoredTerrainDamagePermille != 1000)
            reasons.Add($"{attackerTerrain.Name} favours {attacker.Def.Name}");
        TerrainDef? targetTerrain = Map.TerrainAt(target.Position);
        if (targetTerrain is not null && targetTerrain.DefensePermille != 0)
            reasons.Add($"{target.Def.Name} on {targetTerrain.Name} " +
                        $"({targetTerrain.DefensePermille / 10}% defence)");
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

            if (building.CapturingFaction != attacker)
                building.ResetCaptureProgress();

            Faction capturer = attacker;
            building.SetCapturing(capturer);
            building.AdvanceCapture(captureTicks);
            if (building.CaptureProgressTicks < captureTicks) continue;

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

            if (extractor.CapturingFaction != attacker)
                extractor.ResetCaptureProgress();

            Faction capturer = attacker;
            extractor.SetCapturing(capturer);
            extractor.AdvanceCapture(captureTicks);
            if (extractor.CaptureProgressTicks < captureTicks) continue;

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
                member.ClearGuardOrder();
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
                member.ClearGuardOrder();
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

            squad.ClearGuardOrder();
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
            case CommandKind.GuardRoad:
            {
                if (command.Hexes.Length < 2) return 0;
                Hex a = ToHex(command.Hexes[0]);
                Hex b = ToHex(command.Hexes[1]);
                if (!Map.IsPassable(a) && (!Map.IsPassable(b) || b == a)) return 0;
                return CountControllable(command.Ids, owner);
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

    // ------------------------------------------------------------ recruiting

    public int SquadLimit(Faction owner)
    {
        int warehouses = 0;
        foreach (Building building in _buildings)
        {
            if (building.Owner == owner &&
                building.IsComplete &&
                building.Def.Key == "warehouse")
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
                building.Def.Key == "siege_workshop")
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

    // ------------------------------------------------------------ road works

    private bool IsBridgeEdge(HexEdge edge) =>
        !Map.IsPassable(edge.A) || !Map.IsPassable(edge.B);

    private int RoadStepPrice(Hex entered, bool bridge)
    {
        if (bridge) return Balance.Road.BridgeCost;
        TerrainDef? terrain = Map.TerrainAt(entered);
        return terrain is null ? 0 : Balance.Road.TerrainCost(terrain.Code);
    }

    private RoadPlanStep PlanRoadStep(Faction owner, Hex from, Hex to, HexEdge edge)
    {
        if (Roads.HasStaticRoad(edge.A, edge.B))
            return new RoadPlanStep(from, to, RoadWorkKind.Skip, RoadKind.Road, 0, 0);

        RoadSegment? existing = Roads.SegmentAt(edge);
        if (existing is not null && existing.State != RoadSegmentState.Destroyed)
        {
            // Already active or already being built: nothing to pay.
            return new RoadPlanStep(from, to, RoadWorkKind.Skip, existing.Kind, 0, 0);
        }

        bool bridge = !Map.IsPassable(from) || !Map.IsPassable(to);
        RoadKind kind = bridge ? RoadKind.Bridge : RoadKind.Road;
        // Price is by the hex being entered: entering water is a bridge span (30);
        // leaving water onto land costs the land terrain's price.
        int price = RoadStepPrice(to, !Map.IsPassable(to));

        if (existing is not null && existing.State == RoadSegmentState.Destroyed && existing.Owner == owner)
        {
            int repairCost = (int)((long)existing.BuildCost * Balance.Road.RepairCostPermille / 1000);
            return new RoadPlanStep(from, to, RoadWorkKind.Repair, existing.Kind, repairCost, Balance.Road.RepairTicksPerSegment);
        }

        return new RoadPlanStep(from, to, RoadWorkKind.Build, kind, price, Balance.Road.BuildTicksPerSegment);
    }

    /// <summary>
    /// Describes what dragging a road along <paramref name="path"/> would build
    /// or repair. Cost is per segment by the hex being entered; a bridge costs
    /// the bridge price when either endpoint is water. Destroyed own segments
    /// are repaired at a fraction of their original build cost.
    /// </summary>
    public RoadPreview PreviewRoad(Faction owner, IReadOnlyList<Hex> path)
    {
        var steps = new List<RoadPlanStep>();
        RoadRejection rejection = RoadRejection.None;

        if (path.Count < 2)
        {
            rejection = RoadRejection.TooShort;
        }
        else
        {
            foreach (Hex hex in path)
            {
                if (!Map.Contains(hex))
                {
                    rejection = RoadRejection.OutOfBounds;
                    break;
                }
            }

            if (rejection == RoadRejection.None)
            {
                for (int i = 1; i < path.Count; i++)
                {
                    if (path[i - 1].DistanceTo(path[i]) != 1)
                    {
                        rejection = RoadRejection.InvalidStep;
                        break;
                    }
                }
            }
        }

        int totalCost = 0;
        int totalTicks = 0;
        int work = 0;
        int repairs = 0;

        if (rejection == RoadRejection.None)
        {
            for (int i = 1; i < path.Count; i++)
            {
                Hex from = path[i - 1];
                Hex to = path[i];
                RoadPlanStep step = PlanRoadStep(owner, from, to, new HexEdge(from, to));
                steps.Add(step);
                totalCost += step.Cost;
                totalTicks += step.Ticks;
                if (step.Kind != RoadWorkKind.Skip)
                {
                    work++;
                    if (step.Kind == RoadWorkKind.Repair) repairs++;
                }
            }

            if (work == 0)
                rejection = RoadRejection.NothingToBuild;
            else if (GetEconomy(owner).Timber < totalCost)
                rejection = RoadRejection.NotEnoughTimber;
        }

        return new RoadPreview(
            owner,
            path.ToArray(),
            steps,
            totalCost,
            totalTicks,
            work,
            repairs,
            rejection == RoadRejection.None,
            rejection);
    }

    internal bool TryBuildRoad(
        Faction owner,
        IReadOnlyList<Hex> path,
        out RoadProject? project,
        out RoadRejection rejection)
    {
        project = null;
        RoadPreview preview = PreviewRoad(owner, path);
        if (!preview.Legal)
        {
            rejection = preview.Rejection;
            return false;
        }

        if (!GetEconomy(owner).TrySpendTimber(preview.TotalCost))
        {
            rejection = RoadRejection.NotEnoughTimber;
            return false;
        }

        var items = new List<RoadWorkItem>();
        foreach (RoadPlanStep step in preview.Steps)
        {
            if (step.Kind == RoadWorkKind.Skip) continue;
            items.Add(new RoadWorkItem(step.Edge, step.Kind, step.Cost, step.Ticks));
        }

        project = new RoadProject(_nextRoadProjectId++, owner, items, preview.TotalCost);
        Roads.AddProject(project);

        bool topologyChanged = false;
        foreach (RoadWorkItem item in items)
        {
            bool bridge = IsBridgeEdge(item.Edge);
            RoadKind kind = bridge ? RoadKind.Bridge : RoadKind.Road;
            int sabotageTicks = bridge ? Balance.Road.BridgeSabotageTicks : Balance.Road.SabotageTicks;

            if (item.Kind == RoadWorkKind.Repair)
            {
                RoadSegment segment = Roads.SegmentAt(item.Edge)!;
                segment.State = RoadSegmentState.UnderConstruction;
                segment.IsRepair = true;
                segment.IsCurrentWork = false;
                segment.BuildTicksTotal = item.Ticks;
                segment.BuildTicksRemaining = item.Ticks;
                segment.SabotageProgress = 0;
                topologyChanged = true;
                _routeAffectingRoadEdges.Add(item.Edge);
            }
            else
            {
                var segment = new RoadSegment(item.Edge, owner, kind, item.Cost, sabotageTicks)
                {
                    State = RoadSegmentState.UnderConstruction,
                    IsRepair = false,
                    BuildTicksTotal = item.Ticks,
                    BuildTicksRemaining = item.Ticks,
                };
                Roads.Put(segment);
            }
        }

        if (topologyChanged)
            Roads.TouchTopology();
        MarkCurrentWork(project);
        rejection = RoadRejection.None;
        return true;
    }

    private void MarkCurrentWork(RoadProject project)
    {
        if (project.IsComplete) return;
        RoadSegment? segment = Roads.SegmentAt(project.Items[project.CurrentIndex].Edge);
        if (segment is not null) segment.IsCurrentWork = true;
    }

    /// <summary>True when an alive hostile squad is within <paramref name="radius"/> of either endpoint.</summary>
    private bool IsEnemyNearEdge(Faction owner, HexEdge edge, int radius)
    {
        foreach (Squad squad in _squads)
        {
            if (!squad.IsAlive || squad.Owner == owner || squad.Owner == Faction.Neutral) continue;
            if (squad.Position.DistanceTo(edge.A) <= radius ||
                squad.Position.DistanceTo(edge.B) <= radius)
                return true;
        }
        return false;
    }

    private bool TickRoadProjects()
    {
        bool changed = false;

        foreach (RoadProject project in Roads.Projects)
        {
            while (!project.IsComplete)
            {
                RoadWorkItem item = project.Items[project.CurrentIndex];
                RoadSegment? segment = Roads.SegmentAt(item.Edge);
                if (segment is null ||
                    segment.State != RoadSegmentState.UnderConstruction ||
                    segment.Owner != project.Owner)
                {
                    project.CurrentIndex++;
                    continue;
                }

                if (!segment.IsCurrentWork) segment.IsCurrentWork = true;

                // Repairs pause while any enemy squad is near the segment.
                if (segment.IsRepair && IsEnemyNearEdge(project.Owner, item.Edge, Balance.Road.GuardRadius))
                    break;

                segment.BuildTicksRemaining--;
                if (segment.BuildTicksRemaining > 0)
                    break;

                segment.BuildTicksRemaining = 0;
                segment.State = RoadSegmentState.Active;
                segment.IsCurrentWork = false;
                segment.IsRepair = false;
                segment.SabotageProgress = 0;
                Roads.TouchTopology();
                _newRoadEdgesThisStep.Add(item.Edge);
                _routeAffectingRoadEdges.Add(item.Edge);
                changed = true;

                project.CurrentIndex++;
                if (project.IsComplete)
                {
                    Hex position = Map.IsPassable(item.Edge.A) ? item.Edge.A : item.Edge.B;
                    Emit(SimEventKind.RoadCompleted, project.Owner, "road", position);
                }
                else
                {
                    MarkCurrentWork(project);
                }
                break;
            }
        }

        return changed;
    }

    // ------------------------------------------------------------ sabotage / guards

    /// <summary>True while a guarding squad of the road's owner covers this edge.</summary>
    public bool IsEdgeGuarded(HexEdge edge)
    {
        RoadSegment? segment = Roads.SegmentAt(edge);
        if (segment is null) return false;
        return IsGuarded(edge, segment.Owner);
    }

    private bool IsGuarded(HexEdge edge, Faction roadOwner)
    {
        int radius = Balance.Road.GuardRadius;
        foreach (Squad squad in _squads)
        {
            if (!squad.IsAlive || squad.Owner != roadOwner || !squad.IsGuarding) continue;
            if (squad.Position.DistanceTo(edge.A) <= radius ||
                squad.Position.DistanceTo(edge.B) <= radius)
                return true;
        }
        return false;
    }

    private bool TickSabotage()
    {
        bool changed = false;
        if (Roads.Segments.Count == 0) return false;

        if (_sortedRoadRevision != Roads.Revision)
        {
            _sortedRoadScratch.Clear();
            _sortedRoadScratch.AddRange(Roads.Segments.Values);
            _sortedRoadScratch.Sort(static (a, b) =>
            {
                int byA = a.Edge.A.CompareTo(b.Edge.A);
                return byA != 0 ? byA : a.Edge.B.CompareTo(b.Edge.B);
            });
            _sortedRoadRevision = Roads.Revision;
        }

        foreach (RoadSegment segment in _sortedRoadScratch)
        {
            if (segment.State != RoadSegmentState.Active) continue;
            if (segment.Owner == Faction.Neutral) continue;

            Faction? attacker = null;
            foreach (Squad squad in _squads)
            {
                if (!squad.IsAlive || squad.Owner == segment.Owner ||
                    squad.Owner == Faction.Neutral)
                    continue;
                if (squad.Position == segment.Edge.A || squad.Position == segment.Edge.B)
                {
                    attacker = squad.Owner;
                    break;
                }
            }

            if (attacker is null)
            {
                segment.SabotageProgress = 0;
                continue;
            }

            if (IsGuarded(segment.Edge, segment.Owner))
                continue; // a guarding squad freezes capture progress

            segment.SabotageProgress++;
            if (segment.SabotageProgress < segment.SabotageTicks)
                continue;

            // Roads are captured, not destroyed automatically. Wrecking a
            // road is a deliberate player command (see IssueDestroyRoad).
            Faction oldOwner = segment.Owner;
            segment.Owner = attacker.Value;
            segment.SabotageProgress = 0;
            segment.IsCurrentWork = false;
            segment.IsRepair = false;
            segment.BuildTicksRemaining = 0;
            Roads.Touch();
            changed = true;

            Hex at = Map.IsPassable(segment.Edge.A) ? segment.Edge.A : segment.Edge.B;
            Emit(SimEventKind.RoadCaptured, attacker.Value, "road", at);
            if (oldOwner == Faction.Player)
            {
                var (col, row) = at.ToOddROffset();
                AddAlert(AlertKind.RoadCaptured, $"Road captured near ({col},{row})", at);
            }
        }

        return changed;
    }

    /// <summary>
    /// Deliberately destroys an active dynamic road segment. Roads are never
    /// wrecked automatically; players can capture and use them instead.
    /// </summary>
    internal bool IssueDestroyRoad(Faction owner, HexEdge edge)
    {
        RoadSegment? segment = Roads.SegmentAt(edge);
        if (segment is null || segment.State != RoadSegmentState.Active)
            return false;

        Faction oldOwner = segment.Owner;
        segment.State = RoadSegmentState.Destroyed;
        segment.SabotageProgress = 0;
        segment.IsCurrentWork = false;
        segment.IsRepair = false;
        segment.BuildTicksRemaining = 0;
        Roads.TouchTopology();
        _routeAffectingRoadEdges.Add(edge);

        Hex at = Map.IsPassable(edge.A) ? edge.A : edge.B;
        Emit(SimEventKind.RoadDestroyed, owner, "road", at);
        if (oldOwner == Faction.Player)
        {
            var (col, row) = at.ToOddROffset();
            AddAlert(AlertKind.RoadDestroyed, $"Road destroyed near ({col},{row})", at);
        }
        return true;
    }

    /// <summary>
    /// Orders squads to patrol the stretch of road containing <paramref name="edge"/>.
    /// They alternate between the passable endpoints; a guarding squad blocks
    /// enemy sabotage on segments within the guard radius of its position.
    /// </summary>
    internal bool IssueGuardOrder(IEnumerable<int> squadIds, HexEdge edge, Faction owner)
    {
        var targets = new List<Hex>();
        if (Map.IsPassable(edge.A)) targets.Add(edge.A);
        if (Map.IsPassable(edge.B) && edge.B != edge.A) targets.Add(edge.B);
        if (targets.Count == 0) return false;
        targets.Sort();

        List<Squad> selected = ExpandSquadGroups(squadIds, owner);
        if (selected.Count == 0) return false;

        var units = BuildOrderUnits(selected);
        for (int i = 0; i < units.Count; i++)
        {
            int startIndex = i % targets.Count;
            foreach (Squad squad in units[i])
            {
                squad.ClearPath();
                squad.ClearFocusTarget();
                squad.ClearEngageTarget();
                squad.ClearFocusBuilding();
                squad.SetGuardOrder(targets, startIndex);
                ContinueGuardPatrol(squad);
            }
        }
        return true;
    }

    private void ContinueGuardPatrol(Squad squad)
    {
        if (!squad.IsGuarding) return;
        int count = squad.GuardTargets.Count;
        if (count == 0) return;

        Hex target = squad.GuardTargets[squad.GuardIndex % count];
        if (squad.Position == target)
        {
            if (count == 1) return; // hold the single guarded hex
            squad.GuardIndex = (squad.GuardIndex + 1) % count;
            target = squad.GuardTargets[squad.GuardIndex];
        }

        PathResult? path = FindCachedPath(squad.Position, target, wagon: false);
        if (path is null || path.Path.Count == 0) return;
        squad.SetPath(path.Path, SquadProgressCost);
        squad.IsHeadingToSupply = IsHeadingToSupply(squad);
    }

    // ------------------------------------------------------------ shipments

    private IReadOnlyList<Shipment> ShipmentsInUpdateOrder()
    {
        if (_shipmentOrderDirty)
        {
            _shipmentOrderCache.Clear();
            _shipmentOrderCache.AddRange(_shipments);
            _shipmentOrderCache.Sort(static (a, b) =>
            {
                int byPriority = ((int)b.Priority).CompareTo((int)a.Priority);
                return byPriority != 0 ? byPriority : a.Id.CompareTo(b.Id);
            });
            _shipmentOrderDirty = false;
        }
        return _shipmentOrderCache;
    }

    private ShipmentRejection ValidateEndpoints(
        Faction owner,
        RouteEndpoint source,
        int destinationBuildingId,
        out Building? destination,
        out Extractor? extractor,
        out Building? sourceBuilding)
    {
        destination = null;
        extractor = null;
        sourceBuilding = null;

        if (source.IsExtractor)
        {
            extractor = GetExtractor(source.ExtractorId);
            if (extractor is null) return ShipmentRejection.UnknownSource;
        }
        else if (source.BuildingId > 0)
        {
            sourceBuilding = GetBuilding(source.BuildingId);
            if (sourceBuilding is null) return ShipmentRejection.UnknownSource;
        }
        else
        {
            return ShipmentRejection.UnknownSource;
        }

        destination = GetBuilding(destinationBuildingId);
        if (destination is null) return ShipmentRejection.UnknownDestination;

        if (source.IsExtractor)
        {
            if (extractor!.Owner != owner) return ShipmentRejection.WrongOwner;
        }
        else
        {
            if (sourceBuilding!.Owner != owner) return ShipmentRejection.WrongOwner;
            if (!sourceBuilding.IsComplete || sourceBuilding.Def.Key is not ("town" or "settlement" or "warehouse"))
                return ShipmentRejection.SourceNotUsable;
        }

        if (destination.Owner != owner) return ShipmentRejection.WrongOwner;
        if (destination.Def.Key is not ("town" or "settlement" or "warehouse" or "depot" or "camp"))
            return ShipmentRejection.DestinationNotUsable;

        if (source.IsExtractor)
        {
            if (destination.Def.Key is not ("town" or "settlement" or "warehouse"))
                return ShipmentRejection.DestinationNotUsable;
        }
        else
        {
            if (destination.Id == source.BuildingId)
                return ShipmentRejection.SameEndpoint;
        }

        return ShipmentRejection.None;
    }

    public bool IsValidShipmentSource(Faction owner, RouteEndpoint source)
    {
        if (source.IsExtractor)
        {
            Extractor? extractor = GetExtractor(source.ExtractorId);
            return extractor is not null && extractor.Owner == owner;
        }
        Building? building = GetBuilding(source.BuildingId);
        return building is not null &&
               building.Owner == owner &&
               building.IsComplete &&
               building.Def.Key is "town" or "settlement" or "warehouse";
    }

    public bool IsValidShipmentDestination(Faction owner, RouteEndpoint source, Building destination)
    {
        if (destination.Owner != owner) return false;
        if (destination.Def.Key is not ("town" or "settlement" or "warehouse" or "depot" or "camp")) return false;
        if (source.IsExtractor)
            return destination.Def.Key is "town" or "settlement" or "warehouse";
        return destination.Id != source.BuildingId;
    }

    /// <summary>
    /// Describes a new or edited shipment: the fastest path through the given
    /// waypoints, its one-way ETA and whether wagons/pool allow it right now.
    /// </summary>
    public ShipmentPreview? PreviewShipment(
        Faction owner,
        RouteEndpoint source,
        int destinationBuildingId,
        IReadOnlyList<Hex> waypoints,
        int wagons,
        int editingShipmentId = 0)
    {
        ShipmentRejection rejection = ValidateEndpoints(
            owner, source, destinationBuildingId,
            out Building? destination, out Extractor? extractor, out Building? sourceBuilding);

        if (rejection is ShipmentRejection.UnknownSource or ShipmentRejection.UnknownDestination)
            return null;

        Hex sourcePosition;
        string sourceLabel;
        ResourceType cargoType;
        if (source.IsExtractor)
        {
            sourcePosition = extractor!.Position;
            sourceLabel = extractor.Def.Name;
            cargoType = extractor.Def.Resource;
        }
        else
        {
            sourcePosition = sourceBuilding!.Position;
            sourceLabel = sourceBuilding.Def.Name;
            cargoType = ResourceType.Food;
        }

        Hex destinationPosition = destination!.Position;
        var path = new List<Hex>();
        int pathCost = 0;

        if (rejection == ShipmentRejection.None)
        {
            foreach (Hex waypoint in waypoints)
            {
                if (!Map.Contains(waypoint))
                {
                    rejection = ShipmentRejection.InvalidWaypoint;
                    break;
                }
            }
        }

        if (rejection == ShipmentRejection.None)
        {
            var stops = new List<Hex> { sourcePosition };
            stops.AddRange(waypoints);
            stops.Add(destinationPosition);
            PathResult? via = FindCachedPathVia(stops, wagon: true);
            if (via is null)
            {
                rejection = ShipmentRejection.NoPath;
            }
            else
            {
                path.AddRange(via.Path);
                pathCost = via.Cost;
            }
        }

        if (rejection == ShipmentRejection.None)
        {
            if (wagons < Balance.Routes.MinWagonsPerRoute || wagons > Balance.Routes.MaxWagonsPerRoute)
            {
                rejection = ShipmentRejection.InvalidWagons;
            }
            else
            {
                int alreadyAllocated = 0;
                if (editingShipmentId > 0 && GetShipment(editingShipmentId) is { } editing)
                    alreadyAllocated = editing.WagonCount;
                if (wagons - alreadyAllocated > FreeWagons(owner))
                    rejection = ShipmentRejection.NotEnoughWagons;
            }
        }

        int travelTicks = EstimateWagonTravelTicks(sourcePosition, path);
        return new ShipmentPreview(
            owner,
            source,
            destinationBuildingId,
            sourcePosition,
            destinationPosition,
            sourceLabel,
            destination!.Def.Name,
            cargoType,
            path,
            rejection is ShipmentRejection.NoPath or ShipmentRejection.InvalidWaypoint ? 0 : pathCost,
            travelTicks,
            rejection == ShipmentRejection.None,
            rejection);
    }

    internal bool TryCreateShipment(
        Faction owner,
        RouteEndpoint source,
        int destinationBuildingId,
        int wagons,
        ShipmentPriority priority,
        CutPolicy cutPolicy,
        IReadOnlyList<Hex> waypoints,
        out Shipment? shipment,
        out ShipmentRejection rejection)
    {
        shipment = null;

        ShipmentPreview? preview = PreviewShipment(
            owner, source, destinationBuildingId, waypoints, wagons);
        if (preview is null)
        {
            rejection = ShipmentRejection.UnknownSource;
            return false;
        }
        if (!preview.Legal)
        {
            rejection = preview.Rejection;
            return false;
        }

        ValidateEndpoints(
            owner, source, destinationBuildingId,
            out Building? destination, out _, out _);

        string name = $"{preview.SourceLabel} \u2192 {preview.DestinationLabel}";
        shipment = BuildShipment(
            name,
            owner,
            source,
            destination!,
            preview.CargoType,
            preview.SourceLabel,
            preview.SourcePosition,
            wagons,
            priority,
            cutPolicy,
            waypoints);
        InitializeShipmentRoute(shipment);

        RefreshLogistics(networkChanged: false, emitAlerts: true);
        rejection = ShipmentRejection.None;
        return true;
    }

    private Shipment BuildShipment(
        string name,
        Faction owner,
        RouteEndpoint source,
        Building destination,
        ResourceType cargoType,
        string sourceLabel,
        Hex sourcePosition,
        int wagons,
        ShipmentPriority priority,
        CutPolicy cutPolicy,
        IReadOnlyList<Hex> waypoints)
    {
        var shipment = new Shipment(
            _nextShipmentId++,
            name,
            owner,
            source,
            destination.Id,
            cargoType,
            sourceLabel,
            destination.Def.Name,
            sourcePosition,
            destination.Position,
            wagons,
            priority,
            cutPolicy,
            waypoints.ToArray());
        _shipments.Add(shipment);
        _shipmentsById.Add(shipment.Id, shipment);
        _shipmentOrderDirty = true;

        for (int i = 0; i < wagons; i++)
            AddWagon(shipment);

        return shipment;
    }

    private ShipmentWagon AddWagon(Shipment shipment)
    {
        var wagon = new ShipmentWagon(
            _nextWagonId++,
            shipment.Id,
            shipment.Owner,
            shipment.SourcePosition,
            shipment.CargoType,
            Balance.Logistics.WagonCapacity);
        shipment._wagons.Add(wagon);
        return wagon;
    }

    private void RemoveOneWagon(Shipment shipment, ref bool supplyDirty)
    {
        if (shipment._respawnTicks.Count > 0)
        {
            shipment._respawnTicks.RemoveAt(shipment._respawnTicks.Count - 1);
            return;
        }
        if (shipment._wagons.Count == 0) return;

        // Prefer removing idle wagons, then returning, then the rest.
        ShipmentWagon? chosen = null;
        ShipmentWagonState[] preference =
        {
            ShipmentWagonState.AtSource,
            ShipmentWagonState.Returning,
            ShipmentWagonState.Outbound,
            ShipmentWagonState.Unloading,
            ShipmentWagonState.Loading,
        };
        foreach (ShipmentWagonState state in preference)
        {
            for (int i = shipment._wagons.Count - 1; i >= 0; i--)
            {
                if (shipment._wagons[i].State != state) continue;
                chosen = shipment._wagons[i];
                break;
            }
            if (chosen is not null) break;
        }
        if (chosen is null) return;

        if (chosen.Cargo > 0)
            ReturnWagonCargoToSource(shipment, chosen, ref supplyDirty);
        shipment._wagons.Remove(chosen);
    }

    private void ReturnWagonCargoToSource(Shipment shipment, ShipmentWagon wagon, ref bool supplyDirty)
    {
        if (wagon.Cargo <= 0)
        {
            wagon.Cargo = 0;
            return;
        }

        if (shipment.CargoType is ResourceType.Food or ResourceType.Timber or ResourceType.Iron)
        {
            if (shipment.Source.IsExtractor)
            {
                Extractor? extractor = GetExtractor(shipment.Source.ExtractorId);
                if (extractor is not null) extractor.AddBuffer(wagon.Cargo);
            }
            else
            {
                Building? building = GetBuilding(shipment.Source.BuildingId);
                if (building is not null)
                {
                    building.AddFood(wagon.Cargo);
                    supplyDirty = true;
                }
            }
        }
        wagon.Cargo = 0;
    }

    /// <summary>
    /// Edits wagon count, priority, cut policy and waypoints of an existing
    /// shipment. Endpoints stay fixed; delete and recreate to change them.
    /// </summary>
    internal bool TryUpdateShipment(
        Faction owner,
        int shipmentId,
        int wagons,
        ShipmentPriority priority,
        CutPolicy cutPolicy,
        IReadOnlyList<Hex> waypoints,
        out ShipmentRejection rejection)
    {
        Shipment? shipment = GetShipment(shipmentId);
        if (shipment is null)
        {
            rejection = ShipmentRejection.NotFound;
            return false;
        }
        if (shipment.Owner != owner)
        {
            rejection = ShipmentRejection.WrongOwner;
            return false;
        }

        ShipmentPreview? preview = PreviewShipment(
            owner, shipment.Source, shipment.DestinationBuildingId, waypoints, wagons,
            editingShipmentId: shipmentId);
        if (preview is null)
        {
            rejection = ShipmentRejection.UnknownSource;
            return false;
        }
        if (!preview.Legal)
        {
            rejection = preview.Rejection;
            return false;
        }

        bool supplyDirty = false;
        int delta = wagons - shipment.WagonCount;
        if (delta > 0)
        {
            for (int i = 0; i < delta; i++) AddWagon(shipment);
        }
        else if (delta < 0)
        {
            for (int i = 0; i < -delta; i++) RemoveOneWagon(shipment, ref supplyDirty);
        }

        shipment.WagonCount = wagons;
        shipment.Priority = priority;
        _shipmentOrderDirty = true;
        shipment.CutPolicy = cutPolicy;
        shipment.Waypoints = waypoints.ToArray();

        RebuildShipmentPathAfterEdit(shipment);
        RefreshLogistics(networkChanged: false, emitAlerts: true);
        rejection = ShipmentRejection.None;
        return true;
    }

    private void RebuildShipmentPathAfterEdit(Shipment shipment)
    {
        if (shipment.CutPolicy == CutPolicy.Detour)
        {
            UpdateShipmentRoute(shipment, recomputeWagonLegs: true);
            return;
        }

        if (ComputeShipmentPath(
                shipment.Waypoints, shipment.SourcePosition, shipment.DestinationPosition,
                out List<Hex> path, out List<HexEdge> committed, out int cost))
        {
            shipment.Path = path;
            shipment.CommittedRoadEdges = committed;
            shipment.PathCost = cost;
            shipment.RouteBlockedNoPath = false;
            RecomputeWagonLegs(shipment);
            UpdateShipmentRoute(shipment, recomputeWagonLegs: false);
        }
        else
        {
            shipment.RouteBlockedNoPath = true;
            shipment.RouteBlockedCut = false;
        }
    }

    internal bool SetShipmentPaused(
        Faction owner,
        int shipmentId,
        bool paused,
        out ShipmentRejection rejection)
    {
        Shipment? shipment = GetShipment(shipmentId);
        if (shipment is null)
        {
            rejection = ShipmentRejection.NotFound;
            return false;
        }
        if (shipment.Owner != owner)
        {
            rejection = ShipmentRejection.WrongOwner;
            return false;
        }

        if (shipment.IsPaused == paused)
        {
            rejection = ShipmentRejection.None;
            return true;
        }

        shipment.IsPaused = paused;
        if (!paused)
            RebuildShipmentPathAfterEdit(shipment);

        RefreshLogistics(networkChanged: false, emitAlerts: true);
        rejection = ShipmentRejection.None;
        return true;
    }

    internal bool TryDeleteShipment(Faction owner, int shipmentId, out ShipmentRejection rejection)
    {
        Shipment? shipment = GetShipment(shipmentId);
        if (shipment is null)
        {
            rejection = ShipmentRejection.NotFound;
            return false;
        }
        if (shipment.Owner != owner)
        {
            rejection = ShipmentRejection.WrongOwner;
            return false;
        }

        bool supplyDirty = false;
        foreach (ShipmentWagon wagon in shipment._wagons)
        {
            if (wagon.Cargo > 0)
                ReturnWagonCargoToSource(shipment, wagon, ref supplyDirty);
        }

        _shipments.Remove(shipment);
        _shipmentsById.Remove(shipment.Id);
        _shipmentOrderDirty = true;
        RefreshLogistics(networkChanged: false, emitAlerts: true);
        rejection = ShipmentRejection.None;
        return true;
    }

    // ------------------------------------------------------------ shipment routing

    private bool ComputeShipmentPath(
        IReadOnlyList<Hex> waypoints,
        Hex sourcePosition,
        Hex destinationPosition,
        out List<Hex> path,
        out List<HexEdge> committed,
        out int cost)
    {
        path = new List<Hex>();
        committed = new List<HexEdge>();
        cost = 0;

        var stops = new List<Hex>(waypoints.Count + 2) { sourcePosition };
        stops.AddRange(waypoints);
        stops.Add(destinationPosition);

        Hex at = sourcePosition;
        for (int i = 1; i < stops.Count; i++)
        {
            PathResult? leg = FindCachedPath(at, stops[i], wagon: true);
            if (leg is null) return false;

            foreach (Hex step in leg.Path)
            {
                path.Add(step);
                if (Roads.HasActiveRoad(at, step))
                    committed.Add(new HexEdge(at, step));
                at = step;
            }
            cost += leg.Cost;
        }

        return true;
    }

    private void InitializeShipmentRoute(Shipment shipment)
    {
        if (ComputeShipmentPath(
                shipment.Waypoints, shipment.SourcePosition, shipment.DestinationPosition,
                out List<Hex> path, out List<HexEdge> committed, out int cost))
        {
            shipment.Path = path;
            shipment.CommittedRoadEdges = committed;
            shipment.PathCost = cost;
        }
        else
        {
            shipment.RouteBlockedNoPath = true;
        }
    }

    private void QueueAllShipmentRouteUpdates()
    {
        foreach (Shipment shipment in _shipments)
            _pendingRouteUpdates.Add(shipment.Id);
    }

    /// <summary>
    /// Queues only shipments whose current path crosses an edge whose topology
    /// changed, plus routes that were already blocked. A cut road elsewhere
    /// cannot invalidate their route, so skipping them avoids a full A* sweep
    /// for every shipment when roads change hands.
    /// </summary>
    private void QueueAffectedShipmentRoutes(IReadOnlySet<HexEdge> changedEdges)
    {
        foreach (Shipment shipment in _shipments)
        {
            if (IsShipmentRouteAffected(shipment, changedEdges))
                _pendingRouteUpdates.Add(shipment.Id);
        }
    }

    private static bool IsShipmentRouteAffected(
        Shipment shipment, IReadOnlySet<HexEdge> changedEdges)
    {
        if (shipment.RouteBlockedCut || shipment.RouteBlockedNoPath)
            return true;

        foreach (HexEdge edge in shipment.CommittedRoadEdges)
        {
            if (changedEdges.Contains(edge))
                return true;
        }

        Hex previous = shipment.SourcePosition;
        foreach (Hex step in shipment.Path)
        {
            if (changedEdges.Contains(new HexEdge(previous, step)))
                return true;
            previous = step;
        }
        return false;
    }

    /// <summary>
    /// Recomputes at most routes.shipmentRouteUpdatesPerTick queued shipments,
    /// lowest id first, so a new road cannot cause a same-tick A* burst.
    /// </summary>
    private void ProcessPendingShipmentRouteUpdates()
    {
        int budget = Math.Max(1, Balance.Routes.ShipmentRouteUpdatesPerTick);
        int processed = 0;
        while (processed < budget && _pendingRouteUpdates.Count > 0)
        {
            int id = _pendingRouteUpdates.Min;
            _pendingRouteUpdates.Remove(id);
            if (_shipmentsById.TryGetValue(id, out Shipment? shipment))
                UpdateShipmentRoute(shipment, recomputeWagonLegs: true);
            processed++;
        }
    }

    private void UpdateShipmentRoute(Shipment shipment, bool recomputeWagonLegs)
    {
        if (shipment.CutPolicy == CutPolicy.Detour)
        {
            if (ComputeShipmentPath(
                    shipment.Waypoints, shipment.SourcePosition, shipment.DestinationPosition,
                    out List<Hex> path, out List<HexEdge> committed, out int cost))
            {
                shipment.Path = path;
                shipment.CommittedRoadEdges = committed;
                shipment.PathCost = cost;
                shipment.RouteBlockedNoPath = false;
                shipment.RouteBlockedCut = false;
                if (recomputeWagonLegs)
                    RecomputeWagonLegs(shipment);
            }
            else
            {
                shipment.RouteBlockedNoPath = true;
                shipment.RouteBlockedCut = false;
            }
            return;
        }

        // Wait policy: keep the committed route and wait for any cut road to be repaired.
        bool cut = false;
        foreach (HexEdge edge in shipment.CommittedRoadEdges)
        {
            if (Roads.HasActiveRoad(edge))
                continue;
            cut = true;
            break;
        }
        shipment.RouteBlockedCut = cut;
        if (!cut) shipment.RouteBlockedNoPath = false;
    }

    private void RecomputeWagonLegs(Shipment shipment)
    {
        foreach (ShipmentWagon wagon in shipment._wagons)
        {
            if (wagon.State is not (ShipmentWagonState.Outbound or ShipmentWagonState.Returning))
                continue;
            if (wagon.Targets.Count == 0) continue;
            if (!StartNextLeg(wagon))
                shipment.RouteBlockedNoPath = true;
        }
    }

    /// <summary>
    /// Starts the next leg toward the wagon's current target. Returns false
    /// only when no path to that target exists; true when a leg was assigned
    /// (or the wagon already stands on its final target).
    /// </summary>
    private bool StartNextLeg(ShipmentWagon wagon)
    {
        while (wagon.Targets.Count > 0 && wagon.Targets[0] == wagon.Position)
            wagon.Targets.RemoveAt(0);

        if (wagon.Targets.Count == 0)
        {
            wagon.ClearPath();
            return true;
        }

        PathResult? leg = FindCachedPath(wagon.Position, wagon.Targets[0], wagon: true);
        if (leg is null)
        {
            wagon.ClearPath();
            return false;
        }

        if (leg.Path.Count == 0)
        {
            wagon.ClearPath();
            return true;
        }

        wagon.SetLegPath(leg.Path, WagonProgressCost);
        return true;
    }

    // ------------------------------------------------------------ shipment warnings / links / refresh

    private int SourceCargoAvailable(Shipment shipment)
    {
        if (shipment.Source.IsExtractor)
            return GetExtractor(shipment.Source.ExtractorId)?.Buffer ?? 0;
        return GetBuilding(shipment.Source.BuildingId)?.FoodStock ?? 0;
    }

    private ShipmentWarning ComputeShipmentWarning(Shipment shipment)
    {
        if (shipment.IsPaused) return ShipmentWarning.Paused;
        if (shipment.RouteBlockedCut) return ShipmentWarning.BlockedCut;
        if (shipment.RouteBlockedNoPath) return ShipmentWarning.BlockedNoPath;

        foreach (ShipmentWagon wagon in shipment._wagons)
        {
            if (wagon.State != ShipmentWagonState.AtSource) continue;

            int available = SourceCargoAvailable(shipment);
            if (available <= 0) return ShipmentWarning.SourceEmpty;

            if (shipment.CargoType == ResourceType.Food)
            {
                Building? destination = GetBuilding(shipment.DestinationBuildingId);
                if (destination is not null)
                {
                    int wanted = Math.Min(wagon.Capacity, available);
                    int load = WagonLoad.Plan(
                        wagon.Capacity, available, destination.FoodFreeCapacity,
                        destination.Def.WastePermille);
                    if (load <= 0) return ShipmentWarning.DestinationFull;
                    if (load < wanted) return ShipmentWarning.DestinationNearlyFull;
                }
            }

            // The first waiting wagon can load; later wagons are not flagged.
            break;
        }

        return ShipmentWarning.None;
    }

    private void UpdateAllShipmentWarnings(bool emitAlerts)
    {
        foreach (Shipment shipment in _shipments)
        {
            shipment.Warning = ComputeShipmentWarning(shipment);

            if (shipment.Owner != Faction.Player) continue;
            bool blockedNow = shipment.IsRouteBlocked && !shipment.IsPaused;
            if (blockedNow && !shipment.BlockAlerted)
            {
                shipment.BlockAlerted = true;
                if (emitAlerts)
                {
                    string reason = shipment.RouteBlockedCut
                        ? "road cut, waiting for repair"
                        : "no detour available";
                    AddAlert(AlertKind.ShipmentBlocked,
                        $"Shipment blocked: {shipment.Name} \u2014 {reason}",
                        BlockedPosition(shipment));
                }
            }
            else if (!blockedNow)
            {
                shipment.BlockAlerted = false;
            }
        }
    }

    private Hex BlockedPosition(Shipment shipment)
    {
        foreach (HexEdge edge in shipment.CommittedRoadEdges)
        {
            if (Roads.HasActiveRoad(edge)) continue;
            return Map.IsPassable(edge.A) ? edge.A : edge.B;
        }
        return shipment.DestinationPosition;
    }

    /// <summary>
    /// A town is always linked. Any other supply building is linked only while
    /// it has an unblocked, active incoming shipment from a town or warehouse;
    /// HasIncomingRoute is true whenever such a shipment exists at all.
    /// </summary>
    private void UpdateBuildingLinks()
    {
        foreach (Building building in _buildings)
        {
            if (!building.IsComplete)
            {
                building.SetRouteState(false, false);
                continue;
            }

            if (building.Def.IsSettlement)
            {
                building.SetRouteState(true, true);
                continue;
            }

            if (building.Def.Key == "drop_point")
            {
                building.SetRouteState(false, false);
                continue;
            }

            bool hasIncoming = false;
            bool linked = false;
            foreach (Shipment shipment in _shipments)
            {
                if (shipment.Owner != building.Owner) continue;
                if (shipment.DestinationBuildingId != building.Id) continue;
                if (shipment.Source.IsExtractor) continue;

                hasIncoming = true;
                if (!shipment.IsPaused && !shipment.IsRouteBlocked)
                {
                    linked = true;
                    break;
                }
            }

            building.SetRouteState(hasIncoming, linked);
        }
    }

    private void RefreshLogistics(bool networkChanged, bool emitAlerts)
    {
        if (networkChanged)
            QueueAllShipmentRouteUpdates();
        UpdateAllShipmentWarnings(emitAlerts);
        UpdateBuildingLinks();
        Supply.Recompute(_buildings);
    }

    // ------------------------------------------------------------ shipment wagons

    private int WagonProgressCost(Hex from, Hex to) =>
        HexPathfinder.WagonProgressCost(Map, Balance, Roads, from, to);

    private int WagonSpeedPerTick(Hex from, Hex to) =>
        HexPathfinder.WagonSpeedPerTick(Map, Balance, Roads, from, to);

    private void UpdateShipmentWagons(Shipment shipment, ref bool supplyDirty)
    {
        bool operational = !shipment.IsPaused && !shipment.IsRouteBlocked;

        foreach (ShipmentWagon wagon in shipment._wagons)
        {
            // A wagon that already reached the destination finishes unloading
            // even if the route was paused or a road was cut meanwhile.
            if (wagon.State == ShipmentWagonState.Unloading)
            {
                if (wagon.TimerTicks > 0) wagon.TimerTicks--;
                if (wagon.TimerTicks == 0)
                    StartReturn(shipment, wagon);
                continue;
            }

            if (!operational) continue;

            switch (wagon.State)
            {
                case ShipmentWagonState.AtSource:
                    TryStartLoading(shipment, wagon, ref supplyDirty);
                    break;

                case ShipmentWagonState.Loading:
                    if (wagon.TimerTicks > 0) wagon.TimerTicks--;
                    if (wagon.TimerTicks == 0)
                        StartOutbound(shipment, wagon);
                    break;

                case ShipmentWagonState.Outbound:
                    if (AdvanceWagonTravel(wagon))
                    {
                        // Deliver on arrival: the stock changes immediately and
                        // the unload timer is only a short visual beat.
                        DeliverWagonCargo(shipment, wagon, ref supplyDirty);
                        wagon.State = ShipmentWagonState.Unloading;
                        wagon.TimerTicks = Balance.Logistics.UnloadTicks;
                        wagon.TimerTotalTicks = Balance.Logistics.UnloadTicks;
                        if (wagon.TimerTicks <= 0)
                            StartReturn(shipment, wagon);
                    }
                    break;

                case ShipmentWagonState.Returning:
                    if (AdvanceWagonTravel(wagon))
                    {
                        ReturnWagonCargoToSource(shipment, wagon, ref supplyDirty);
                        wagon.State = ShipmentWagonState.AtSource;
                        wagon.TimerTicks = 0;
                        wagon.TimerTotalTicks = 0;
                    }
                    break;
            }
        }
    }

    private void TryStartLoading(Shipment shipment, ShipmentWagon wagon, ref bool supplyDirty)
    {
        int available = SourceCargoAvailable(shipment);
        if (available <= 0) return;

        int load;
        if (shipment.CargoType == ResourceType.Food)
        {
            Building? destination = GetBuilding(shipment.DestinationBuildingId);
            if (destination is null || !destination.IsComplete) return;
            load = WagonLoad.Plan(
                wagon.Capacity, available, destination.FoodFreeCapacity,
                destination.Def.WastePermille);
            if (load <= 0) return;
        }
        else
        {
            load = Math.Min(wagon.Capacity, available);
        }

        int taken;
        if (shipment.Source.IsExtractor)
        {
            Extractor? extractor = GetExtractor(shipment.Source.ExtractorId);
            if (extractor is null) return;
            taken = extractor.TakeBuffer(load);
        }
        else
        {
            Building? source = GetBuilding(shipment.Source.BuildingId);
            if (source is null) return;
            taken = source.ConsumeFood(load);
            if (taken > 0) supplyDirty = true;
        }

        if (taken <= 0) return;

        wagon.Cargo = taken;
        wagon.State = ShipmentWagonState.Loading;
        wagon.TimerTicks = Balance.Logistics.LoadTicks;
        wagon.TimerTotalTicks = Balance.Logistics.LoadTicks;
        if (wagon.TimerTicks <= 0)
            StartOutbound(shipment, wagon);
    }

    private void StartOutbound(Shipment shipment, ShipmentWagon wagon)
    {
        wagon.Targets.Clear();
        wagon.Targets.AddRange(shipment.Waypoints);
        wagon.Targets.Add(shipment.DestinationPosition);
        wagon.State = ShipmentWagonState.Outbound;
        wagon.TimerTicks = 0;
        wagon.TimerTotalTicks = 0;
        if (!StartNextLeg(wagon))
            shipment.RouteBlockedNoPath = true;
    }

    private void StartReturn(Shipment shipment, ShipmentWagon wagon)
    {
        wagon.Targets.Clear();
        for (int i = shipment.Waypoints.Count - 1; i >= 0; i--)
            wagon.Targets.Add(shipment.Waypoints[i]);
        wagon.Targets.Add(shipment.SourcePosition);
        wagon.State = ShipmentWagonState.Returning;
        wagon.TimerTicks = 0;
        wagon.TimerTotalTicks = 0;
        if (!StartNextLeg(wagon))
            shipment.RouteBlockedNoPath = true;
    }

    /// <summary>
    /// Advances a travelling wagon along its current leg. Returns true when it
    /// has reached the final target of its queue (destination or source).
    /// </summary>
    private bool AdvanceWagonTravel(ShipmentWagon wagon)
    {
        if (wagon.IsMoving)
            wagon.Advance(WagonProgressCost, WagonSpeedPerTick);

        while (!wagon.IsMoving && wagon.Targets.Count > 0 && wagon.Targets[0] == wagon.Position)
            wagon.Targets.RemoveAt(0);

        if (!wagon.IsMoving && wagon.Targets.Count > 0)
        {
            if (TickCount < wagon.NextLegRetryTick)
                return false;
            wagon.NextLegRetryTick = NextStaggeredPathRetryTick(wagon.Id);
            PathResult? leg = FindCachedPath(wagon.Position, wagon.Targets[0], wagon: true);
            if (leg is not null)
                wagon.SetLegPath(leg.Path, WagonProgressCost);
            return false;
        }

        return !wagon.IsMoving && wagon.Targets.Count == 0;
    }

    /// <summary>
    /// Transfers the wagon's cargo at the destination. Food fills the building
    /// up to capacity and anything that no longer fits rides back to the source.
    /// Called on the arrival tick so stock never waits for the unload timer.
    /// </summary>
    private void DeliverWagonCargo(Shipment shipment, ShipmentWagon wagon, ref bool supplyDirty)
    {
        if (wagon.Cargo <= 0) return;

        if (shipment.CargoType == ResourceType.Timber)
        {
            GetEconomy(shipment.Owner).AddTimber(wagon.Cargo);
            wagon.Cargo = 0;
            return;
        }

        if (shipment.CargoType == ResourceType.Iron)
        {
            GetEconomy(shipment.Owner).AddIron(wagon.Cargo);
            wagon.Cargo = 0;
            return;
        }

        Building? destination = GetBuilding(shipment.DestinationBuildingId);
        if (destination is null)
        {
            wagon.Cargo = 0;
            return;
        }

        int retained = DeliveryRules.ApplyWaste(wagon.Cargo, destination.Def.WastePermille);
        int added = destination.AddFood(retained);
        if (added > 0) supplyDirty = true;
        wagon.Cargo = retained - added; // anything that did not fit rides back to the source
    }

    private void TickWagonRespawns()
    {
        foreach (Shipment shipment in _shipments)
        {
            if (shipment._respawnTicks.Count == 0) continue;

            int respawnNow = 0;
            for (int i = 0; i < shipment._respawnTicks.Count; i++)
            {
                int remaining = shipment._respawnTicks[i] - 1;
                shipment._respawnTicks[i] = remaining;
                if (remaining <= 0) respawnNow++;
            }

            for (int i = 0; i < respawnNow; i++)
            {
                int done = shipment._respawnTicks.FindIndex(t => t <= 0);
                if (done < 0) break;
                shipment._respawnTicks.RemoveAt(done);
                AddWagon(shipment);
            }
        }
    }

    // ------------------------------------------------------------ drop requests

    public int EstimateWagonTravelTicks(Hex start, IReadOnlyList<Hex> path)
    {
        int ticks = 0;
        Hex at = start;
        int tps = Balance.TicksPerSecond;
        int roadSpeed = Balance.Logistics.WagonRoadSpeedPermillePerSecond;
        int offroadSpeed = Balance.Logistics.WagonOffroadSpeedPermillePerSecond;

        foreach (Hex step in path)
        {
            if (Roads.HasActiveRoad(at, step))
            {
                ticks += (1000 * tps + roadSpeed - 1) / roadSpeed;
            }
            else
            {
                TerrainDef? terrain = Map.TerrainAt(step);
                int cost = terrain?.MoveCost ?? 1000;
                ticks += (cost * tps + offroadSpeed - 1) / offroadSpeed;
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
                source.Def.Key is not ("town" or "settlement" or "warehouse" or "depot"))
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
                building.Def.Key is not ("town" or "settlement" or "warehouse" or "depot"))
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
            if (building.Def.Key == "camp")
                Emit(SimEventKind.CampCompleted, building.Owner, building.Def.Name, building.Position);
            else
                Emit(SimEventKind.UpgradeCompleted, building.Owner, building.Def.Name, building.Position);
        }

        if (!Balance.Buildings.TryGetValue("camp", out BuildingDef? campDef)) return;

        foreach (Building building in _buildings)
        {
            if (building.Def.Key != "drop_point" ||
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
            squad.ClearGuardOrder();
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
    /// A move order replaces any Guard road order. Returns true if at least one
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

            squad.ClearGuardOrder();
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

    // ------------------------------------------------------------ buildings

    /// <summary>
    /// Describes placing a building without changing state. Returns null for an
    /// unknown building type. The preview field assumes full stock and previews
    /// as unlinked: a new building needs an incoming shipment before it links.
    /// </summary>
    public BuildPreview? PreviewBuilding(
        string defKey,
        Hex target,
        Faction owner,
        bool includeField = true)
    {
        if (string.IsNullOrWhiteSpace(defKey)) return null;
        string key = defKey.Trim().ToLowerInvariant();
        if (!Balance.Buildings.TryGetValue(key, out BuildingDef? def))
            return null;

        BuildRejection rejection = ValidateBuildPlacement(def, target, owner);
        bool linked = false;
        HashSet<Hex> field = new();

        // AI site scoring only needs legality; field preview requires a
        // Dijkstra pass per candidate and was a visible strategy-tick spike.
        if (includeField && Map.IsPassable(target))
        {
            (linked, field) = Supply.Preview(def, target, owner, def.FoodStock);
        }

        return new BuildPreview(
            def,
            target,
            owner,
            rejection == BuildRejection.None,
            rejection,
            linked,
            field);
    }

    internal bool TryPlaceBuilding(
        string defKey,
        Hex target,
        Faction owner,
        out Building? building,
        out BuildRejection rejection)
    {
        building = null;
        BuildPreview? preview = PreviewBuilding(defKey, target, owner);
        if (preview is null)
        {
            rejection = BuildRejection.UnknownType;
            return false;
        }

        if (!preview.Legal)
        {
            rejection = preview.Rejection;
            return false;
        }

        if (!GetEconomy(owner).TrySpendTimber(preview.TimberCost))
        {
            rejection = BuildRejection.NotEnoughTimber;
            return false;
        }

        building = new Building(
            _nextBuildingId++,
            preview.Def,
            owner,
            target,
            complete: false);
        AddBuilding(building);
        RefreshLogistics(networkChanged: false, emitAlerts: false);
        rejection = BuildRejection.None;
        return true;
    }

    // ------------------------------------------------------------ extractors

    /// <summary>
    /// Describes placing a farm (grass only) or logging post (forest only)
    /// without changing state. Returns null for an unknown extractor type.
    /// </summary>
    public ExtractorPreview? PreviewExtractor(string key, Hex target, Faction owner)
    {
        ExtractorDef? def = ResolveExtractorDef(key);
        if (def is null) return null;

        BuildRejection rejection = ValidateExtractorPlacement(def, target, owner);
        return new ExtractorPreview(def, target, owner, rejection == BuildRejection.None, rejection);
    }

    internal bool TryPlaceExtractor(
        string key,
        Hex target,
        Faction owner,
        out Extractor? extractor,
        out BuildRejection rejection)
    {
        extractor = null;
        ExtractorPreview? preview = PreviewExtractor(key, target, owner);
        if (preview is null)
        {
            rejection = BuildRejection.UnknownType;
            return false;
        }

        if (!preview.Legal)
        {
            rejection = preview.Rejection;
            return false;
        }

        if (!GetEconomy(owner).TrySpendTimber(preview.TimberCost))
        {
            rejection = BuildRejection.NotEnoughTimber;
            return false;
        }

        MapSite? deposit = Map.SiteAt(target);
        int reserve = deposit is { Kind: MapSiteKind.IronDeposit } ? deposit.Reserve : -1;
        extractor = new Extractor(
            _nextExtractorId++, preview.Def, owner, target,
            complete: false, reserve: reserve);
        _extractors.Add(extractor);
        _extractorsById.Add(extractor.Id, extractor);
        _extractorsByHex.Add(extractor.Position, extractor);
        RefreshLogistics(networkChanged: false, emitAlerts: false);
        rejection = BuildRejection.None;
        return true;
    }

    private ExtractorDef? ResolveExtractorDef(string? key)
    {
        string normalized = (key ?? string.Empty).Trim().ToLowerInvariant();
        string resolved = normalized switch
        {
            "farm" => "farm",
            "lumber" or "lumber_camp" or "lumber_camp" or "logging_post" or "logging" => "lumber",
            "iron" or "iron_mine" or "mine" => "iron",
            _ => normalized,
        };
        return Balance.Extractors.TryGetValue(resolved, out ExtractorDef? def) ? def : null;
    }

    private BuildRejection ValidateExtractorPlacement(
        ExtractorDef def,
        Hex target,
        Faction owner)
    {
        if (!Map.Contains(target)) return BuildRejection.OutOfBounds;
        TerrainDef? terrain = Map.TerrainAt(target);
        if (terrain is null || !terrain.Passable) return BuildRejection.Impassable;

        MapSite? site = Map.SiteAt(target);
        if (def.Resource == ResourceType.Iron)
        {
            // Iron mines can only be built on a neutral iron vein, and the
            // vein hex itself is the valid building site.
            if (site is null || site.Kind != MapSiteKind.IronDeposit)
                return BuildRejection.TerrainMismatch;
        }
        else
        {
            bool terrainOk = def.Resource == ResourceType.Food
                ? terrain.Code == 'G'   // farms only on grass
                : terrain.Code == 'F';  // logging posts only in forest
            if (!terrainOk) return BuildRejection.TerrainMismatch;
        }

        if (BuildingAt(target) is not null) return BuildRejection.OccupiedByBuilding;
        if (def.Resource != ResourceType.Iron && site is not null)
            return BuildRejection.OccupiedBySite;
        if (ExtractorAt(target) is not null) return BuildRejection.OccupiedBySite;
        if (_dropWagons.Any(d => d.Target == target)) return BuildRejection.PendingDrop;
        if (_squads.Any(s => s.IsAlive && s.Position == target)) return BuildRejection.OccupiedBySquad;

        // Farms and logging posts claim their hex and all six neighbours:
        // no other farm/logging post may be placed within one hex.
        if (def.Resource is ResourceType.Food or ResourceType.Timber)
        {
            foreach (Extractor extractor in _extractors)
            {
                if (extractor.Def.Resource is not (ResourceType.Food or ResourceType.Timber))
                    continue;
                if (extractor.Position.DistanceTo(target) <= 1)
                    return BuildRejection.TooCloseToExtractor;
            }
        }

        if (!GetEconomy(owner).CanAfford(def.TimberCost)) return BuildRejection.NotEnoughTimber;
        return BuildRejection.None;
    }

    private BuildRejection ValidateBuildPlacement(
        BuildingDef def,
        Hex target,
        Faction owner)
    {
        if (!def.Buildable) return BuildRejection.NotBuildable;
        if (!Map.Contains(target)) return BuildRejection.OutOfBounds;
        if (!Map.IsPassable(target)) return BuildRejection.Impassable;
        if (BuildingAt(target) is not null) return BuildRejection.OccupiedByBuilding;
        if (Map.SiteAt(target) is not null) return BuildRejection.OccupiedBySite;
        if (ExtractorAt(target) is not null) return BuildRejection.OccupiedBySite;
        if (_dropWagons.Any(d => d.Target == target)) return BuildRejection.PendingDrop;
        if (_squads.Any(s => s.IsAlive && s.Position == target)) return BuildRejection.OccupiedBySquad;
        if (def.RequiresWarehouse && !HasCompletedWorkshopRequirement(owner))
            return BuildRejection.RequiresWarehouse;
        if (!GetEconomy(owner).CanAfford(def.TimberCost)) return BuildRejection.NotEnoughTimber;
        return BuildRejection.None;
    }

    private bool HasCompletedWorkshopRequirement(Faction owner)
    {
        foreach (Building building in _buildings)
        {
            if (building.Owner == owner &&
                building.IsComplete &&
                building.Def.Key == "warehouse")
                return true;
        }
        return false;
    }

    private void AddBuilding(Building building)
    {
        _buildings.Add(building);
        _buildingsById.Add(building.Id, building);
        _buildingsByHex.Add(building.Position, building);
        building.LowStockArmed = building.IsComplete &&
            (long)building.FoodStock * 1000 >
            (long)building.Def.FoodStock * Balance.Alerts.StockRearmPermille;
    }

    private List<Hex> BuildCandidates(Hex target, int radius)
    {
        var result = new List<Hex>();
        for (int dq = -radius; dq <= radius; dq++)
        for (int dr = -radius; dr <= radius; dr++)
        {
            var candidate = new Hex(target.Q + dq, target.R + dr);
            if (candidate.DistanceTo(target) > radius) continue;
            if (Map.IsPassable(candidate)) result.Add(candidate);
        }

        result.Sort((a, b) =>
        {
            int distance = a.DistanceTo(target).CompareTo(b.DistanceTo(target));
            if (distance != 0) return distance;
            int q = a.Q.CompareTo(b.Q);
            return q != 0 ? q : a.R.CompareTo(b.R);
        });
        return result;
    }
}
