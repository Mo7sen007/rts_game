namespace BreadAndPowder.Sim;

using BreadAndPowder.Protocol;
using System;
using System.Diagnostics;
using System.Linq;

/// <summary>
/// Root of the deterministic simulation. Rendering code may read state and
/// submit commands, but it must never mutate this object directly.
/// </summary>
public sealed partial class Simulation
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

    private readonly record struct PathQueryKey(Hex From, Hex To, bool Wagon, HexEdge? Banned);

    /// <summary>Simulation path-query cache statistics (diagnostics/tests only).</summary>
    public long PathCacheHits { get; private set; }
    public long PathCacheMisses { get; private set; }
    public long PathSearches => _pathfinder.Searches;
    public int PathCacheCount => _pathCache.Count;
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
    private readonly Dictionary<CommandKind, (int Accepted, int Rejected)> _commandOutcomes = new();

    /// <summary>Applied-command outcomes by kind (diagnostics only; not hashed).</summary>
    public IReadOnlyDictionary<CommandKind, (int Accepted, int Rejected)> CommandOutcomes => _commandOutcomes;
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
    /// Cached path query used by orders, combat chase, wagon legs and
    /// shipment routing. The road topology revision invalidates all entries;
    /// terrain and balance are immutable for the lifetime of a simulation.
    /// </summary>
    internal PathResult? FindPath(Hex from, Hex to, bool wagon) =>
        FindCachedPath(from, to, wagon);

    internal PathResult? FindPathAvoiding(Hex from, Hex to, HexEdge banned) =>
        FindCachedPath(from, to, wagon: true, banned);

    private PathResult? FindCachedPath(Hex from, Hex to, bool wagon, HexEdge? banned = null)
    {
        long revision = Roads.TopologyRevision;
        if (_pathCacheRevision != revision)
        {
            _pathCache.Clear();
            _pathCacheOrder.Clear();
            _pathCacheRevision = revision;
        }

        var key = new PathQueryKey(from, to, wagon, banned);
        if (_pathCache.TryGetValue(key, out PathResult? cached))
        {
            PathCacheHits++;
            return cached;
        }

        PathCacheMisses++;
        PathResult? result = banned is { } bannedEdge
            ? _pathfinder.FindWagonPathAvoiding(from, to, bannedEdge)
            : wagon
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
            if (building.Owner == owner && building.IsComplete && building.Def.IsWarehouse)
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
            bool accepted = ApplyCommand(command);
            CommandKind kind = command.KindValue;
            _commandOutcomes.TryGetValue(kind, out (int Accepted, int Rejected) outcome);
            _commandOutcomes[kind] = accepted
                ? (outcome.Accepted + 1, outcome.Rejected)
                : (outcome.Accepted, outcome.Rejected + 1);
        }
    }

    /// <summary>Applies one already-ordered command. Returns false when rejected.</summary>
    private bool ApplyCommand(GameCommand command)
    {
        Faction owner = (Faction)command.Owner;
        switch (command.KindValue)
        {
            case CommandKind.GroupMove:
                if (command.Hexes.Length < 1 || command.Values.Length < 1) return false;
                return IssueGroupMove(command.Ids, ToHex(command.Hexes[0]), owner,
                    (SquadMoveMode)command.Values[0]);
            case CommandKind.FocusSquad:
                if (command.Values.Length < 1) return false;
                return IssueFocusOrder(command.Ids, command.Values[0], owner);
            case CommandKind.AttackBuilding:
                if (command.Values.Length < 1) return false;
                return IssueBuildingAttackOrder(command.Ids, command.Values[0], owner);
            case CommandKind.Retreat:
                return IssueRetreat(command.Ids, owner) > 0;
            case CommandKind.SetRally:
                if (command.Values.Length < 2) return false;
                return SetRallyPoint(command.Values[0],
                    command.Values[1] != 0 && command.Hexes.Length > 0 ? ToHex(command.Hexes[0]) : null,
                    owner);
            case CommandKind.Recruit:
                if (command.Values.Length < 2) return false;
                return TryEnqueueRecruit(command.Values[0], (SquadType)command.Values[1], owner, out _);
            case CommandKind.CancelRecruit:
                if (command.Values.Length < 1) return false;
                return CancelLastRecruit(command.Values[0], owner);
            case CommandKind.Upgrade:
                if (command.Values.Length < 1) return false;
                return TryStartUpgrade(command.Values[0], owner, out _);
            case CommandKind.BuyWagon:
                return TryBuyExtraWagon(owner);
            case CommandKind.PlaceBuilding:
                if (command.Hexes.Length < 1) return false;
                return TryPlaceBuilding(command.Key, ToHex(command.Hexes[0]), owner, out _, out _);
            case CommandKind.PlaceExtractor:
                if (command.Hexes.Length < 1) return false;
                return TryPlaceExtractor(command.Key, ToHex(command.Hexes[0]), owner, out _, out _);
            case CommandKind.BuildRoad:
                if (command.Hexes.Length < 2) return false;
                return TryBuildRoad(owner, command.Hexes.Select(ToHex).ToList(), out _, out _);
            case CommandKind.CreateShipment:
                return ApplyCreateShipment(command, owner);
            case CommandKind.UpdateShipment:
                return ApplyUpdateShipment(command, owner);
            case CommandKind.PauseShipment:
                if (command.Values.Length < 2) return false;
                return SetShipmentPaused(owner, command.Values[0], command.Values[1] != 0, out _);
            case CommandKind.DeleteShipment:
                if (command.Values.Length < 1) return false;
                return TryDeleteShipment(owner, command.Values[0], out _);
            case CommandKind.DropRequest:
                if (command.Hexes.Length < 1) return false;
                return TryStartDropRequest(
                    ToHex(command.Hexes[0]), owner,
                    command.Values.Length > 0 ? command.Values[0] : 0,
                    out _, out _);
            case CommandKind.CombineSquads:
                return IssueCombineSquads(command.Ids, owner) > 0;
            case CommandKind.SplitSquads:
                return IssueSplitSquads(command.Ids, owner) > 0;
            case CommandKind.DestroyRoad:
                if (command.Hexes.Length < 2) return false;
                return IssueDestroyRoad(owner, new HexEdge(ToHex(command.Hexes[0]), ToHex(command.Hexes[1])));
            default:
                return false;
        }
    }

    private bool ApplyCreateShipment(GameCommand command, Faction owner)
    {
        if (command.Values.Length < 6) return false;
        RouteEndpoint source = command.Values[0] != 0
            ? RouteEndpoint.FromExtractor(command.Values[1])
            : RouteEndpoint.FromBuilding(command.Values[1]);
        return TryCreateShipment(
            owner, source, command.Values[2], command.Values[3],
            (ShipmentPriority)command.Values[4], (CutPolicy)command.Values[5],
            command.Hexes.Select(ToHex).ToList(), out _, out _);
    }

    private bool ApplyUpdateShipment(GameCommand command, Faction owner)
    {
        if (command.Values.Length < 4) return false;
        return TryUpdateShipment(
            owner, command.Values[0], command.Values[1],
            (ShipmentPriority)command.Values[2], (CutPolicy)command.Values[3],
            command.Hexes.Select(ToHex).ToList(), out _);
    }

    private static Hex ToHex(HexDto hex) => new(hex.Q, hex.R);

}
