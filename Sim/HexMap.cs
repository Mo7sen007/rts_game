using System.Text.Json;

namespace BreadAndPowder.Sim;

public enum MapSiteKind
{
    Town,
    Farm,
    LumberCamp,
    /// <summary>A neutral iron vein; an Iron Mine can be placed on this hex.</summary>
    IronDeposit,
}

public enum Faction
{
    Player,
    Enemy,
    Neutral,
}

public sealed record MapSite(
    MapSiteKind Kind,
    Faction Owner,
    string Name,
    Hex Position,
    int Reserve = -1)
{
    public int Col => Position.ToOddROffset().Col;
    public int Row => Position.ToOddROffset().Row;
}

public sealed record SquadSpawn(
    string Name,
    Faction Owner,
    Hex Position,
    SquadType Type = SquadType.Pikeman);

/// <summary>An owned road from the map JSON (neutral roads stay in HexMap.Roads).</summary>
public sealed record MapRoad(Faction Owner, IReadOnlyList<Hex> Path);

/// <summary>A pre-built non-town building placed from the map JSON.</summary>
public sealed record MapBuilding(string Kind, Faction Owner, string Name, Hex Position);

/// <summary>A shipment defined in the map JSON (used for enemy logistics).</summary>
public sealed record MapShipment(
    string Name,
    Faction Owner,
    Hex Source,
    Hex Destination,
    int Wagons,
    ShipmentPriority Priority,
    CutPolicy CutPolicy,
    IReadOnlyList<Hex> Waypoints);

public readonly record struct HexMapTile(Hex Coord, TerrainDef Terrain);

/// <summary>
/// Static terrain, starting-site, road and squad data. Tiles are stored by
/// axial coordinate; JSON rows use odd-r offset coordinates and are converted
/// on load. Neutral road paths in JSON are offset-coordinate polylines stored
/// as undirected edges; owned roads, starting buildings and shipments are kept
/// as starting data for the simulation.
/// </summary>
public sealed class HexMap
{
    public string Name { get; }
    public int Width { get; }
    public int Height { get; }
    public IReadOnlyList<HexMapTile> Tiles { get; }
    public IReadOnlyList<MapSite> Sites { get; }
    public IReadOnlyList<HexEdge> Roads { get; }
    public IReadOnlyList<MapRoad> StartingRoads { get; }
    public IReadOnlyList<MapBuilding> StartingBuildings { get; }
    public IReadOnlyList<MapShipment> StartingShipments { get; }
    public IReadOnlyList<SquadSpawn> StartingSquads { get; }

    private readonly Dictionary<Hex, TerrainDef> _terrain;
    private readonly Dictionary<Hex, MapSite> _sites;
    private readonly HashSet<HexEdge> _roads;

    private HexMap(
        string name,
        int width,
        int height,
        List<HexMapTile> tiles,
        List<MapSite> sites,
        List<HexEdge> roads,
        List<MapRoad> startingRoads,
        List<MapBuilding> startingBuildings,
        List<MapShipment> startingShipments,
        List<SquadSpawn> squads)
    {
        Name = name;
        Width = width;
        Height = height;
        Tiles = tiles;
        Sites = sites;
        Roads = roads;
        StartingRoads = startingRoads;
        StartingBuildings = startingBuildings;
        StartingShipments = startingShipments;
        StartingSquads = squads;
        _terrain = new Dictionary<Hex, TerrainDef>(tiles.Count);
        foreach (HexMapTile tile in tiles) _terrain.Add(tile.Coord, tile.Terrain);
        _sites = new Dictionary<Hex, MapSite>(sites.Count);
        foreach (MapSite site in sites) _sites.Add(site.Position, site);
        _roads = new HashSet<HexEdge>(roads);
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static HexMap LoadFromJson(string json, Balance balance)
    {
        MapFileDto dto;
        try
        {
            dto = JsonSerializer.Deserialize<MapFileDto>(json, JsonOptions)
                  ?? throw new InvalidDataException("map: file is empty.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"map: invalid JSON ({ex.Message})", ex);
        }

        Require(dto.SchemaVersion == 1, "unsupported schemaVersion (expected 1).");
        Require(!string.IsNullOrWhiteSpace(dto.Name), "map needs a name.");
        Require(dto.Width > 0 && dto.Height > 0, "map width and height must be positive.");
        Require(string.Equals(dto.Offset, "odd-r", StringComparison.OrdinalIgnoreCase),
            "offset must be 'odd-r'.");
        Require(dto.TerrainRows.Count == dto.Height,
            $"expected {dto.Height} terrain rows, found {dto.TerrainRows.Count}.");

        var tiles = new List<HexMapTile>(dto.Width * dto.Height);
        var terrainByHex = new Dictionary<Hex, TerrainDef>(dto.Width * dto.Height);
        for (int row = 0; row < dto.Height; row++)
        {
            string terrainRow = dto.TerrainRows[row];
            Require(terrainRow.Length == dto.Width,
                $"terrain row {row} has {terrainRow.Length} columns, expected {dto.Width}.");

            for (int col = 0; col < dto.Width; col++)
            {
                char code = terrainRow[col];
                if (!balance.Terrain.TryGetValue(code, out TerrainDef? terrain))
                    throw new InvalidDataException($"map: row {row}, column {col}: unknown terrain '{code}'.");

                Hex coord = Hex.FromOddROffset(col, row);
                tiles.Add(new HexMapTile(coord, terrain));
                terrainByHex.Add(coord, terrain);
            }
        }

        // ----------------------------------------------------------------- sites
        var sites = new List<MapSite>();
        var taken = new HashSet<Hex>();
        var towns = new HashSet<Faction>();
        foreach (SiteDto s in dto.Sites)
        {
            Require(s.Col >= 0 && s.Col < dto.Width && s.Row >= 0 && s.Row < dto.Height,
                $"site '{s.Name}' is outside the map at ({s.Col},{s.Row}).");
            Require(!string.IsNullOrWhiteSpace(s.Name), "every site needs a name.");

            MapSiteKind kind = ParseSiteKind(s.Kind);
            Faction owner = ParseFaction(s.Owner);
            Hex position = Hex.FromOddROffset(s.Col, s.Row);
            Require(!taken.Contains(position), $"two sites share hex {position}.");
            Require(terrainByHex.TryGetValue(position, out TerrainDef? siteTerrain) && siteTerrain.Passable,
                $"site '{s.Name}' stands on impassable terrain.");

            if (kind == MapSiteKind.Town)
                Require(towns.Add(owner), $"more than one {owner} town is not supported.");

            sites.Add(new MapSite(kind, owner, s.Name.Trim(), position, s.Reserve));
            taken.Add(position);
        }

        Require(sites.Any(s => s.Kind == MapSiteKind.Town && s.Owner == Faction.Player),
            "map needs a player-owned town.");

        // ---------------------------------------------------------- buildings
        var startingBuildings = new List<MapBuilding>();
        foreach (StartingBuildingDto b in dto.Buildings)
        {
            string kind = (b.Kind ?? string.Empty).Trim().ToLowerInvariant();
            Require(kind.Length > 0, "starting building needs a kind.");
            Require(balance.Buildings.TryGetValue(kind, out BuildingDef? def),
                $"starting building has unknown kind '{b.Kind}'.");
            Require(def!.Key != "town", "towns come from sites, not the buildings list.");
            Require(def.Key != "drop_point", "drop points cannot be placed in the map.");
            Require(b.Col >= 0 && b.Col < dto.Width && b.Row >= 0 && b.Row < dto.Height,
                $"starting building '{b.Name}' is outside the map at ({b.Col},{b.Row}).");
            Faction owner = ParseFaction(b.Owner);
            Require(owner != Faction.Neutral, $"starting building '{b.Name}' needs an owner.");
            Hex position = Hex.FromOddROffset(b.Col, b.Row);
            Require(terrainByHex.TryGetValue(position, out TerrainDef? buildingTerrain) && buildingTerrain.Passable,
                $"starting building '{b.Name}' stands on impassable terrain.");
            Require(!taken.Contains(position), $"starting building '{b.Name}' shares hex {position}.");
            string buildingName = string.IsNullOrWhiteSpace(b.Name) ? def.Name : b.Name.Trim();
            startingBuildings.Add(new MapBuilding(def.Key, owner, buildingName, position));
            taken.Add(position);
        }

        // --------------------------------------------------------------- roads
        var roads = new List<HexEdge>();
        var roadSet = new HashSet<HexEdge>();
        var startingRoads = new List<MapRoad>();
        foreach (JsonElement element in dto.Roads)
        {
            Faction owner = Faction.Neutral;
            List<int[]>? path;
            if (element.ValueKind == JsonValueKind.Array)
            {
                path = element.Deserialize<List<int[]>>(JsonOptions);
            }
            else if (element.ValueKind == JsonValueKind.Object)
            {
                RoadObjectDto? roadDto = element.Deserialize<RoadObjectDto>(JsonOptions);
                path = roadDto?.Path;
                if (roadDto is not null && !string.IsNullOrWhiteSpace(roadDto.Owner))
                    owner = ParseFaction(roadDto.Owner);
            }
            else
            {
                throw new InvalidDataException("map: a road must be a path array or an object.");
            }

            Require(path is { Count: >= 2 }, "a road needs at least two points.");
            var points = new List<Hex>(path!.Count);
            foreach (int[] point in path)
            {
                Require(point.Length == 2, "road points must be [col,row].");
                Require(point[0] >= 0 && point[0] < dto.Width &&
                        point[1] >= 0 && point[1] < dto.Height,
                    $"road point ({point[0]},{point[1]}) is outside the map.");

                Hex coord = Hex.FromOddROffset(point[0], point[1]);
                Require(terrainByHex.TryGetValue(coord, out TerrainDef? roadTerrain),
                    $"road point ({point[0]},{point[1]}) is not on the map.");
                if (owner == Faction.Neutral)
                {
                    Require(roadTerrain!.Passable,
                        $"road point ({point[0]},{point[1]}) is on impassable terrain.");
                }
                points.Add(coord);
            }

            for (int i = 1; i < points.Count; i++)
            {
                Require(points[i - 1].DistanceTo(points[i]) == 1,
                    "consecutive road points must be adjacent hexes.");
            }

            if (owner == Faction.Neutral)
            {
                for (int i = 1; i < points.Count; i++)
                {
                    var edge = new HexEdge(points[i - 1], points[i]);
                    if (roadSet.Add(edge)) roads.Add(edge);
                }
            }
            else
            {
                startingRoads.Add(new MapRoad(owner, points));
            }
        }

        // -------------------------------------------------------------- squads
        var squads = new List<SquadSpawn>();
        var squadPositions = new HashSet<Hex>();
        foreach (SquadDto s in dto.Squads)
        {
            Require(s.Col >= 0 && s.Col < dto.Width && s.Row >= 0 && s.Row < dto.Height,
                $"squad '{s.Name}' is outside the map at ({s.Col},{s.Row}).");
            Require(!string.IsNullOrWhiteSpace(s.Name), "every starting squad needs a name.");

            Hex position = Hex.FromOddROffset(s.Col, s.Row);
            Require(terrainByHex.TryGetValue(position, out TerrainDef? squadTerrain) && squadTerrain.Passable,
                $"squad '{s.Name}' stands on impassable terrain.");
            Require(!taken.Contains(position), $"squad '{s.Name}' starts on a site or building.");
            Require(squadPositions.Add(position), $"two starting squads share hex {position}.");

            SquadType squadType = (s.Type ?? "pikeman").Trim().ToLowerInvariant() switch
            {
                "pikeman" or "pikemen" => SquadType.Pikeman,
                "cavalry" => SquadType.Cavalry,
                "archer" or "archers" => SquadType.Archer,
                "catapult" or "catapults" => SquadType.Catapult,
                _ => throw new InvalidDataException(
                    $"squad '{s.Name}' has unknown type '{s.Type}'."),
            };

            squads.Add(new SquadSpawn(
                s.Name.Trim(), ParseFaction(s.Owner), position, squadType));
        }

        // ----------------------------------------------------------- shipments
        var shipments = new List<MapShipment>();
        foreach (ShipmentDto sh in dto.Shipments)
        {
            Require(!string.IsNullOrWhiteSpace(sh.Name), "every starting shipment needs a name.");
            Faction owner = ParseFaction(sh.Owner);
            Require(owner != Faction.Neutral, $"shipment '{sh.Name}' needs an owner.");
            Hex source = ParsePoint(sh.Source, dto.Width, dto.Height, $"shipment '{sh.Name}' source");
            Hex destination = ParsePoint(sh.Destination, dto.Width, dto.Height, $"shipment '{sh.Name}' destination");
            Require(sh.Wagons >= 1, $"shipment '{sh.Name}' needs at least one wagon.");
            ShipmentPriority priority = ParsePriority(sh.Priority, sh.Name);
            CutPolicy cutPolicy = ParseCutPolicy(sh.CutPolicy, sh.Name);
            var waypoints = new List<Hex>();
            foreach (int[] point in sh.Waypoints)
            {
                waypoints.Add(ParsePoint(point, dto.Width, dto.Height, $"shipment '{sh.Name}' waypoint"));
            }
            shipments.Add(new MapShipment(
                sh.Name.Trim(), owner, source, destination, sh.Wagons, priority, cutPolicy, waypoints));
        }

        return new HexMap(
            dto.Name.Trim(), dto.Width, dto.Height, tiles, sites, roads, startingRoads,
            startingBuildings, shipments, squads);
    }

    private static Hex ParsePoint(int[]? point, int width, int height, string label)
    {
        Require(point is { Length: 2 }, $"{label} must be [col,row].");
        Require(point![0] >= 0 && point[0] < width && point[1] >= 0 && point[1] < height,
            $"{label} ({point[0]},{point[1]}) is outside the map.");
        return Hex.FromOddROffset(point[0], point[1]);
    }

    public TerrainDef? TerrainAt(Hex coord) =>
        _terrain.TryGetValue(coord, out TerrainDef? terrain) ? terrain : null;

    public MapSite? SiteAt(Hex coord) =>
        _sites.TryGetValue(coord, out MapSite? site) ? site : null;

    public bool Contains(Hex coord) => _terrain.ContainsKey(coord);

    public bool IsPassable(Hex coord) =>
        _terrain.TryGetValue(coord, out TerrainDef? terrain) && terrain.Passable;

    public bool HasRoad(Hex a, Hex b) => _roads.Contains(new HexEdge(a, b));

    private static MapSiteKind ParseSiteKind(string value) => value.Trim().ToLowerInvariant() switch
    {
        "town" => MapSiteKind.Town,
        "farm" => MapSiteKind.Farm,
        "lumber" or "lumbercamp" or "lumber_camp" => MapSiteKind.LumberCamp,
        "iron" or "irondeposit" or "iron_deposit" => MapSiteKind.IronDeposit,
        _ => throw new InvalidDataException($"map: unknown site kind '{value}'."),
    };

    private static Faction ParseFaction(string value) => value.Trim().ToLowerInvariant() switch
    {
        "player" => Faction.Player,
        "enemy" => Faction.Enemy,
        "neutral" => Faction.Neutral,
        _ => throw new InvalidDataException($"map: unknown owner '{value}'."),
    };

    private static ShipmentPriority ParsePriority(string? value, string shipment) =>
        (value ?? "normal").Trim().ToLowerInvariant() switch
        {
            "low" => ShipmentPriority.Low,
            "normal" => ShipmentPriority.Normal,
            "high" => ShipmentPriority.High,
            _ => throw new InvalidDataException(
                $"map: shipment '{shipment}' has unknown priority '{value}'."),
        };

    private static CutPolicy ParseCutPolicy(string? value, string shipment) =>
        (value ?? "detour").Trim().ToLowerInvariant() switch
        {
            "detour" => CutPolicy.Detour,
            "wait" => CutPolicy.Wait,
            _ => throw new InvalidDataException(
                $"map: shipment '{shipment}' has unknown cutPolicy '{value}'."),
        };

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException($"map: {message}");
    }

    private sealed class MapFileDto
    {
        public int SchemaVersion { get; set; }
        public string Name { get; set; } = string.Empty;
        public int Width { get; set; }
        public int Height { get; set; }
        public string Offset { get; set; } = "odd-r";
        public List<string> TerrainRows { get; set; } = new();
        public List<SiteDto> Sites { get; set; } = new();
        public List<JsonElement> Roads { get; set; } = new();
        public List<StartingBuildingDto> Buildings { get; set; } = new();
        public List<ShipmentDto> Shipments { get; set; } = new();
        public List<SquadDto> Squads { get; set; } = new();
    }

    private sealed class SiteDto
    {
        public string Kind { get; set; } = string.Empty;
        public string Owner { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public int Col { get; set; }
        public int Row { get; set; }
        public int Reserve { get; set; } = -1;
    }

    private sealed class StartingBuildingDto
    {
        public string Kind { get; set; } = string.Empty;
        public string Owner { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public int Col { get; set; }
        public int Row { get; set; }
    }

    private sealed class RoadObjectDto
    {
        public string? Owner { get; set; }
        public List<int[]>? Path { get; set; }
    }

    private sealed class ShipmentDto
    {
        public string Name { get; set; } = string.Empty;
        public string Owner { get; set; } = string.Empty;
        public int[]? Source { get; set; }
        public int[]? Destination { get; set; }
        public int Wagons { get; set; }
        public string? Priority { get; set; }
        public string? CutPolicy { get; set; }
        public List<int[]> Waypoints { get; set; } = new();
    }

    private sealed class SquadDto
    {
        public string Name { get; set; } = string.Empty;
        public string Owner { get; set; } = string.Empty;
        public int Col { get; set; }
        public int Row { get; set; }
        public string? Type { get; set; }
    }
}
