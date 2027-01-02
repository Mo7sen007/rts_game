using BreadAndPowder.Sim;
using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace BreadAndPowder.Game;

/// <summary>
/// Presentation-only 3D world built from the Kenney Hexagon Kit models:
/// terrain tiles, buildings, extractors, wagons, road ribbons, lighting and the
/// angled orthographic camera. It reads simulation state every frame and never
/// mutates it. 2D overlay views draw markers and HUD elements on top in screen
/// space using the shared <see cref="MapProjection"/>.
/// </summary>
public sealed partial class WorldView3D : Node3D
{
    private const string GlbDir = "res://assets/kenney_hexagon-kit/Models/GLB format/";
    private const string ShaderPath = "res://shaders/terrain_supply.gdshader";
    private const string PalettePath =
        "res://assets/kenney_hexagon-kit/Models/GLB format/Textures/colormap.png";

    private Simulation? _sim;
    private HexMap? _map;
    private MapProjection? _projection;
    private Camera3D? _camera;
    private Shader? _terrainShader;
    private Texture2D? _palette;

    private readonly Dictionary<string, PackedScene> _scenes = new();
    private readonly Dictionary<string, Mesh> _terrainMeshes = new();
    private readonly Dictionary<string, MultiMeshInstance3D> _terrainLayers = new();
    private readonly Dictionary<string, ShaderMaterial> _terrainMaterials = new();
    private readonly Dictionary<Hex, (MultiMeshInstance3D Layer, int Index)> _terrainInstances = new();
    private readonly Dictionary<Hex, Color> _supplyTints = new();
    private readonly Dictionary<Hex, Color> _appliedSupplyTints = new();
    private readonly Dictionary<Color, StandardMaterial3D> _colorMaterials = new();
    private string _occupancySignature = string.Empty;

    private readonly Dictionary<int, BuildingVisual> _buildings = new();
    private readonly Dictionary<int, (Node3D Root, Node3D Model, MeshInstance3D Halo, Faction Owner)> _extractors = new();
    private readonly Dictionary<int, WagonVisual> _wagons = new();
    private readonly Dictionary<int, WagonVisual> _dropWagons = new();
    private readonly List<ShipmentWagon> _wagonScratch = new();
    private readonly HashSet<int> _wagonAliveScratch = new();
    private readonly List<int> _wagonRemoveScratch = new();
    private readonly HashSet<Hex> _occupiedScratch = new();
    private readonly HashSet<int> _aliveBuildingScratch = new();
    private readonly List<int> _removeBuildingScratch = new();
    private readonly List<HexEdge> _roadRemoveScratch = new();
    private readonly Dictionary<HexEdge, RoadVisual> _roadVisuals = new();
    private readonly Dictionary<HexEdge, RoadVisual> _staticRoadVisuals = new();
    private HashSet<HexEdge> _focusedEdges = new();
    private string _roadSignature = string.Empty;
    private long _lastSyncTick = long.MinValue;
    private long _lastRoadRevision = long.MinValue;
    private bool _roadFocusDirty = true;

    public MapProjection? Projection => _projection;

    private sealed class BuildingVisual
    {
        public Node3D Root = null!;
        public Node3D? ModelHolder;
        public Node? ModelInstance;
        public MeshInstance3D? Halo;
        public Faction Owner;
        public string ModelName = string.Empty;
        public bool IsDropPoint;
    }

    private sealed class WagonVisual
    {
        public Node3D Root = null!;
        public Node3D? CargoFood;
        public Node3D? CargoTimber;
        public Node3D? CargoIron;
        public float Heading;
        public int LastCargo = -1;
        public int LastCapacity = -1;
        public int LastFoodCargo = -1;
        public int LastTimberCargo = -1;
    }

    private sealed class RoadVisual
    {
        public Node3D Root = null!;
        public readonly List<(StandardMaterial3D Mat, Color Base)> Materials = new();
        public Faction Owner;
        public bool IsStatic;
    }

    public MapProjection Initialize(Simulation sim, Balance balance)
    {
        _sim = sim;
        _map = sim.Map;

        _camera = new Camera3D { Name = "MapCamera" };
        AddChild(_camera);
        _camera.MakeCurrent();

        _projection = new MapProjection(
            _camera, _map, balance.View.CameraFitPaddingPermille / 1000f, 2.5f);

        BuildEnvironment();
        RebuildTerrain(new HashSet<Hex>());
        _occupancySignature = string.Empty;
        BuildStaticRoads();
        SyncView();
        _projection.FitToMap();
        return _projection;
    }

    public void SetFocusedRoads(HashSet<HexEdge> focusedEdges)
    {
        if (_focusedEdges.SetEquals(focusedEdges)) return;
        _focusedEdges.Clear();
        _focusedEdges.UnionWith(focusedEdges);
        _roadFocusDirty = true;
        // Selection/hovering must update while the simulation is paused too.
        if (_sim is not null && _projection is not null)
            SyncRoads();
    }

    public override void _Process(double delta)
    {
        if (_sim is null || _projection is null || _map is null) return;

        // Buildings, extractors, terrain occupancy and roads only change on
        // simulation ticks (10 Hz). Reprojecting them every render frame was
        // wasted work; wagons still interpolate every frame.
        if (_sim.TickCount != _lastSyncTick)
        {
            _lastSyncTick = _sim.TickCount;
            SyncView();
        }
        SyncWagons();
    }

    // ------------------------------------------------------------ environment

    private void BuildEnvironment()
    {
        var environment = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color,
            BackgroundColor = Color.FromHtml("0b0f12"),
            AmbientLightSource = Godot.Environment.AmbientSource.Color,
            AmbientLightColor = new Color(0.78f, 0.80f, 0.78f),
            AmbientLightEnergy = 0.28f,
        };
        AddChild(new WorldEnvironment { Environment = environment });

        var sun = new DirectionalLight3D
        {
            Name = "Sun",
            RotationDegrees = new Vector3(-50f, -28f, 0f),
            LightColor = new Color(1f, 0.95f, 0.86f),
            LightEnergy = 0.62f,
            ShadowEnabled = true,
        };
        AddChild(sun);

        // Dark backing slab under the tiles so nothing shows through the map edge.
        var backing = new MeshInstance3D
        {
            Name = "Backing",
            Mesh = new PlaneMesh { Size = new Vector2(90f, 90f) },
            MaterialOverride = ColorMat(Color.FromHtml("12181a")),
            Position = new Vector3(0f, -0.08f, 0f),
        };
        AddChild(backing);
    }

    private StandardMaterial3D ColorMat(Color color)
    {
        if (_colorMaterials.TryGetValue(color, out StandardMaterial3D? material))
            return material;
        material = new StandardMaterial3D
        {
            AlbedoColor = color,
            Roughness = 0.95f,
            Metallic = 0f,
        };
        _colorMaterials[color] = material;
        return material;
    }

    private static MeshInstance3D AddMesh(
        Node3D parent,
        Mesh mesh,
        Material material,
        Vector3 position,
        Vector3? rotationDegrees = null)
    {
        var node = new MeshInstance3D
        {
            Mesh = mesh,
            MaterialOverride = material,
            Position = position,
        };
        if (rotationDegrees is { } rotation)
            node.RotationDegrees = rotation;
        parent.AddChild(node);
        return node;
    }

    // ------------------------------------------------------------ assets

    private PackedScene Scene(string name)
    {
        if (_scenes.TryGetValue(name, out PackedScene? scene))
            return scene;
        scene = GD.Load<PackedScene>(GlbDir + name + ".glb");
        if (scene is null)
            throw new InvalidOperationException($"Could not load model '{name}' from {GlbDir}.");
        _scenes[name] = scene;
        return scene;
    }

    private Mesh TerrainMesh(string name)
    {
        if (_terrainMeshes.TryGetValue(name, out Mesh? mesh))
            return mesh;

        Node node = Scene(name).Instantiate();
        MeshInstance3D? found = FindMesh(node);
        if (found is null)
        {
            node.Free();
            throw new InvalidOperationException($"Model '{name}' has no mesh.");
        }
        mesh = found.Mesh;
        node.Free();
        _terrainMeshes[name] = mesh;
        return mesh;
    }

    private static MeshInstance3D? FindMesh(Node node)
    {
        if (node is MeshInstance3D mesh) return mesh;
        foreach (Node child in node.GetChildren())
        {
            MeshInstance3D? found = FindMesh(child);
            if (found is not null) return found;
        }
        return null;
    }

    // ------------------------------------------------------------ terrain

    private static int HexHash(Hex hex) =>
        unchecked((int)((uint)(hex.Q * 73856093) ^ (uint)(hex.R * 19349663)));

    private static string TerrainModel(char code, Hex hex)
    {
        int hash = HexHash(hex) & 0x7fffffff;
        return code switch
        {
            'G' => "grass",
            'F' => "grass-forest",
            'H' => "grass-hill",
            'M' => "stone-mountain",
            'S' => "dirt",
            '~' => hash % 8 == 0 ? "water-rocks" : "water",
            _ => "grass",
        };
    }

    private static float TerrainYaw(char code, Hex hex)
    {
        int hash = (HexHash(hex) >> 3) & 0x7fffffff;
        return code switch
        {
            'F' => (hash % 6) * 60f,
            'M' => (hash % 6) * 60f,
            'S' => (hash % 6) * 60f,
            '~' => (hash % 6) * 60f,
            _ => 0f,
        };
    }

    private static string ClearPropsModel(string model) => model switch
    {
        "grass-forest" => "grass",
        "sand-rocks" => "sand",
        "water-rocks" => "water",
        "stone-rocks" => "stone",
        _ => model,
    };

    private void RebuildTerrain(HashSet<Hex> occupied)
    {
        if (_map is null || _projection is null) return;

        foreach (MultiMeshInstance3D layer in _terrainLayers.Values)
        {
            RemoveChild(layer);
            layer.QueueFree();
        }
        _terrainLayers.Clear();
        _terrainInstances.Clear();

        var buckets = new Dictionary<string, List<(Hex Hex, float Yaw)>>();
        foreach (HexMapTile tile in _map.Tiles)
        {
            bool covered = occupied.Contains(tile.Coord);
            string model = TerrainModel(tile.Terrain.Code, tile.Coord);
            float yaw = TerrainYaw(tile.Terrain.Code, tile.Coord);
            if (covered)
            {
                // Buildings and extractors sit on the tile: hide props (trees,
                // rocks) that would poke through the model, but keep the ground.
                model = ClearPropsModel(model);
                yaw = 0f;
            }
            if (!buckets.TryGetValue(model, out List<(Hex, float)>? list))
                buckets[model] = list = new List<(Hex, float)>();
            list.Add((tile.Coord, yaw));
        }

        foreach ((string model, List<(Hex Hex, float Yaw)> list) in buckets)
        {
            var multiMesh = new MultiMesh
            {
                TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                UseCustomData = true,
                Mesh = TerrainMesh(model),
                InstanceCount = list.Count,
            };
            var layer = new MultiMeshInstance3D
            {
                Name = "Terrain_" + model,
                Multimesh = multiMesh,
                MaterialOverride = TerrainMaterial(model),
                // Terrain contains thousands of props in a handful of
                // MultiMeshes; shadow-casting them was the dominant GPU cost
                // for very little readable benefit at this camera distance.
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            };
            AddChild(layer);
            _terrainLayers[model] = layer;

            for (int i = 0; i < list.Count; i++)
            {
                Vector2 xz = MapProjection.HexXZ(list[i].Hex);
                Basis basis = list[i].Yaw == 0f
                    ? Basis.Identity
                    : new Basis(Vector3.Up, Mathf.DegToRad(list[i].Yaw));
                multiMesh.SetInstanceTransform(i, new Transform3D(basis, new Vector3(xz.X, 0f, xz.Y)));
                multiMesh.SetInstanceCustomData(i, new Color(0f, 0f, 0f, 0f));
                _terrainInstances[list[i].Hex] = (layer, i);
            }
        }

        // Fresh instances start with zero custom data.
        _appliedSupplyTints.Clear();
        ApplySupplyTints();
    }

    // ------------------------------------------------------------ terrain material

    /// <summary>
    /// Shared lit terrain shader. The Kenney palette is teal-leaning; the tint
    /// pushes vegetation green, deepens water and warms sand without touching the
    /// models or the simulation.
    /// </summary>
    private ShaderMaterial TerrainMaterial(string model)
    {
        if (_terrainMaterials.TryGetValue(model, out ShaderMaterial? material))
            return material;

        _terrainShader ??= GD.Load<Shader>(ShaderPath)
            ?? throw new InvalidOperationException($"Could not load shader '{ShaderPath}'.");
        _palette ??= GD.Load<Texture2D>(PalettePath)
            ?? throw new InvalidOperationException($"Could not load palette '{PalettePath}'.");

        material = new ShaderMaterial
        {
            Shader = _terrainShader,
            RenderPriority = 0,
        };
        material.SetShaderParameter("albedo_texture", _palette);
        material.SetShaderParameter("albedo_tint", TerrainTint(model));
        material.SetShaderParameter("hover_center", new Vector2(16384f, 16384f));
        material.SetShaderParameter("hover_amount", 0f);
        _terrainMaterials[model] = material;
        return material;
    }

    private static Color TerrainTint(string model) => model switch
    {
        "grass" => new Color(0.94f, 0.80f, 0.68f),
        "grass-forest" => new Color(0.70f, 0.72f, 0.54f),
        "grass-hill" => new Color(0.82f, 0.70f, 0.50f),
        "sand" or "sand-rocks" => new Color(0.84f, 1.00f, 1.02f),
        "water" or "water-rocks" => new Color(0.32f, 0.46f, 0.62f),
        "stone-mountain" => new Color(0.62f, 0.66f, 0.72f),
        "stone-hill" => new Color(0.70f, 0.73f, 0.78f),
        "stone" or "stone-rocks" => new Color(0.75f, 0.78f, 0.84f),
        "dirt" => new Color(0.55f, 0.62f, 0.40f),
        "dirt-lumber" => new Color(0.92f, 0.92f, 0.84f),
        _ => Colors.White,
    };

    /// <summary>
    /// Paints the supply overlay into the terrain instances. Each value is the
    /// wash colour (linear RGB) with alpha as the blend strength; hexes without an
    /// entry are cleared.
    /// </summary>
    public void SetSupplyTints(IReadOnlyDictionary<Hex, Color> tints)
    {
        _supplyTints.Clear();
        foreach ((Hex hex, Color tint) in tints)
            _supplyTints[hex] = tint;
        ApplySupplyTints();
    }

    private void ApplySupplyTints()
    {
        // Only write instances whose tint actually changed: every write can
        // re-upload that layer's whole MultiMesh buffer in Godot.
        foreach ((Hex hex, (MultiMeshInstance3D layer, int index)) in _terrainInstances)
        {
            Color tint = _supplyTints.TryGetValue(hex, out Color value)
                ? value
                : new Color(0f, 0f, 0f, 0f);
            if (_appliedSupplyTints.TryGetValue(hex, out Color applied) && applied.Equals(tint))
                continue;
            layer.Multimesh.SetInstanceCustomData(index, tint);
            _appliedSupplyTints[hex] = tint;
        }
    }

    /// <summary>Drapes the hover highlight onto the hovered tile's surface.</summary>
    public void SetHover(Hex? hex)
    {
        Vector2 center = hex is { } coord
            ? MapProjection.HexXZ(coord)
            : new Vector2(16384f, 16384f);
        float amount = hex is null ? 0f : 1f;
        foreach (ShaderMaterial material in _terrainMaterials.Values)
        {
            material.SetShaderParameter("hover_center", center);
            material.SetShaderParameter("hover_amount", amount);
        }
    }

    // ------------------------------------------------------------ frame sync

    private void SyncView()
    {
        if (_sim is null || _projection is null || _map is null) return;

        _occupiedScratch.Clear();
        foreach (Building building in _sim.Buildings)
            _occupiedScratch.Add(building.Position);
        foreach (Extractor extractor in _sim.Extractors)
            _occupiedScratch.Add(extractor.Position);

        string signature = OccupancySignature(_occupiedScratch);
        if (signature != _occupancySignature)
        {
            _occupancySignature = signature;
            RebuildTerrain(_occupiedScratch);
        }

        SyncBuildings();
        SyncExtractors();
        SyncRoads();
    }

    private static string OccupancySignature(HashSet<Hex> occupied)
    {
        var builder = new StringBuilder();
        foreach (Hex hex in occupied.OrderBy(h => h.Q).ThenBy(h => h.R))
            builder.Append(hex.Q).Append(',').Append(hex.R).Append(';');
        return builder.ToString();
    }

    // ------------------------------------------------------------ buildings

    private void SyncBuildings()
    {
        if (_sim is null || _projection is null) return;

        HashSet<int> alive = _aliveBuildingScratch;
        alive.Clear();
        foreach (Building building in _sim.Buildings)
        {
            alive.Add(building.Id);
            bool isDropPoint = building.Def.Key == "drop_point";
            if (!_buildings.TryGetValue(building.Id, out BuildingVisual? visual) ||
                visual.IsDropPoint != isDropPoint)
            {
                if (visual is not null)
                {
                    RemoveChild(visual.Root);
                    visual.Root.QueueFree();
                }
                visual = CreateBuildingVisual(building);
                _buildings[building.Id] = visual;
            }
            UpdateBuildingVisual(visual, building);
        }

        _removeBuildingScratch.Clear();
        foreach (int id in _buildings.Keys)
            if (!alive.Contains(id))
                _removeBuildingScratch.Add(id);
        foreach (int id in _removeBuildingScratch)
        {
            RemoveChild(_buildings[id].Root);
            _buildings[id].Root.QueueFree();
            _buildings.Remove(id);
        }
    }

    private BuildingVisual CreateBuildingVisual(Building building)
    {
        Vector2 xz = MapProjection.HexXZ(building.Position);
        var root = new Node3D { Name = $"Building_{building.Id}" };
        AddChild(root);
        var visual = new BuildingVisual
        {
            Root = root,
            IsDropPoint = building.Def.Key == "drop_point",
        };

        if (visual.IsDropPoint)
        {
            root.Position = new Vector3(xz.X, _projection!.GroundHeight(building.Position), xz.Y);
            AddMesh(root,
                new CylinderMesh { TopRadius = 0.34f, BottomRadius = 0.36f, Height = 0.03f, RadialSegments = 24 },
                ColorMat(TokenArt.Gold), new Vector3(0f, 0.015f, 0f));
            AddMesh(root,
                new BoxMesh { Size = new Vector3(0.34f, 0.26f, 0.34f) },
                ColorMat(Color.FromHtml("8a6335")), new Vector3(0f, 0.17f, 0f));
            AddMesh(root,
                new BoxMesh { Size = new Vector3(0.37f, 0.06f, 0.10f) },
                ColorMat(TokenArt.Gold), new Vector3(0f, 0.31f, 0f));
            AddMesh(root,
                new BoxMesh { Size = new Vector3(0.10f, 0.06f, 0.37f) },
                ColorMat(TokenArt.Gold), new Vector3(0f, 0.31f, 0f));
            return visual;
        }

        root.Position = new Vector3(xz.X, _projection!.GroundHeight(building.Position), xz.Y);
        // Owner halo: a translucent team-coloured disc under the model.
        visual.Halo = AddMesh(root,
            new CylinderMesh { TopRadius = 0.54f, BottomRadius = 0.56f, Height = 0.02f, RadialSegments = 24 },
            HaloMat(building.Owner), new Vector3(0f, 0.012f, 0f));
        visual.Owner = building.Owner;
        visual.ModelHolder = new Node3D { Name = "Model" };
        root.AddChild(visual.ModelHolder);
        return visual;
    }

    private StandardMaterial3D HaloMat(Faction owner)
    {
        var material = new StandardMaterial3D
        {
            AlbedoColor = new Color(
                TokenArt.Team(owner).R,
                TokenArt.Team(owner).G,
                TokenArt.Team(owner).B,
                0.55f),
            Roughness = 0.95f,
            Metallic = 0f,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
        };
        return material;
    }


    /// <summary>Distinct tint per building/extractor type so the 3D models read apart at a glance.</summary>
    private static Color BuildingTint(string key) => key switch
    {
        "town" => new Color(1.00f, 0.95f, 0.86f),
        "settlement" => new Color(1.00f, 0.92f, 0.72f),
        "warehouse" => new Color(1.00f, 0.88f, 0.52f),
        "depot" => new Color(0.58f, 0.80f, 1.00f),
        "camp" => new Color(1.00f, 0.56f, 0.48f),
        "siege_workshop" => new Color(0.78f, 0.68f, 1.00f),
        _ => Colors.White,
    };

    private static Color ExtractorTint(string key) => key switch
    {
        "farm" => new Color(0.70f, 1.00f, 0.55f),
        "lumber" => new Color(0.98f, 0.70f, 0.42f),
        "iron" => new Color(0.56f, 0.78f, 1.00f),
        _ => Colors.White,
    };

    /// <summary>Multiplies a model's materials by a tint, preserving its palette texture.</summary>
    private static void TintModel(Node node, Color tint)
    {
        if (node is MeshInstance3D mesh && mesh.Mesh is not null)
        {
            int surfaces = mesh.Mesh.GetSurfaceCount();
            for (int i = 0; i < surfaces; i++)
            {
                Material? active = mesh.GetActiveMaterial(i);
                if (active is StandardMaterial3D standard)
                {
                    var duplicate = (StandardMaterial3D)standard.Duplicate();
                    duplicate.AlbedoColor = tint;
                    mesh.SetSurfaceOverrideMaterial(i, duplicate);
                }
            }
        }

        foreach (Node child in node.GetChildren())
            TintModel(child, tint);
    }

    private void UpdateBuildingVisual(BuildingVisual visual, Building building)
    {
        if (visual.IsDropPoint || visual.ModelHolder is null) return;

        if (visual.Halo is not null && visual.Owner != building.Owner)
        {
            visual.Halo.MaterialOverride = HaloMat(building.Owner);
            visual.Owner = building.Owner;
        }

        string modelName = building.Def.Key switch
        {
            "town" => "building-village",
            "settlement" => "building-market",
            "warehouse" => "building-market",
            "depot" => "building-house",
            "camp" => "building-cabin",
            "siege_workshop" => "building-smelter",
            _ => "building-house",
        };

        if (visual.ModelName != modelName)
        {
            if (visual.ModelInstance is not null)
            {
                visual.ModelHolder.RemoveChild(visual.ModelInstance);
                visual.ModelInstance.QueueFree();
            }
            Node instance = Scene(modelName).Instantiate();
            TintModel(instance, BuildingTint(building.Def.Key));
            visual.ModelHolder.AddChild(instance);
            visual.ModelName = modelName;
            visual.ModelInstance = instance;
        }

        if (visual.ModelInstance is Node3D model)
        {
            float progress = building.IsComplete
                ? 1f
                : building.Def.BuildTicks <= 0
                    ? 1f
                    : Mathf.Clamp(1f - (float)building.ConstructionRemainingTicks / building.Def.BuildTicks, 0.25f, 1f);
            float scale = 0.55f + 0.45f * progress;
            model.Scale = new Vector3(scale, scale * 0.8f + 0.2f * progress, scale);
        }
    }

    // ------------------------------------------------------------ extractors

    private void SyncExtractors()
    {
        if (_sim is null || _projection is null) return;

        foreach (Extractor extractor in _sim.Extractors)
        {
            if (_extractors.TryGetValue(extractor.Id, out (Node3D Root, Node3D Model, MeshInstance3D Halo, Faction Owner) existing))
            {
                if (existing.Owner != extractor.Owner)
                {
                    // Capture flips ownership: recolour the ground halo to match.
                    existing.Halo.MaterialOverride = HaloMat(extractor.Owner);
                    existing = (existing.Root, existing.Model, existing.Halo, extractor.Owner);
                    _extractors[extractor.Id] = existing;
                }
                float progress = extractor.IsComplete ? 1f : extractor.ConstructionProgress;
                float scale = 0.55f + 0.45f * progress;
                existing.Model.Scale = new Vector3(scale, scale * 0.8f + 0.2f * progress, scale);
                continue;
            }

            Vector2 xz = MapProjection.HexXZ(extractor.Position);
            var root = new Node3D
            {
                Name = $"Extractor_{extractor.Id}",
                Position = new Vector3(xz.X, _projection.GroundHeight(extractor.Position), xz.Y),
            };
            AddChild(root);
            MeshInstance3D halo = AddMesh(root,
                new CylinderMesh { TopRadius = 0.54f, BottomRadius = 0.56f, Height = 0.02f, RadialSegments = 24 },
                HaloMat(extractor.Owner), new Vector3(0f, 0.012f, 0f));
            string modelName = extractor.Def.Key switch
            {
                "farm" => "building-farm",
                "iron" => "building-mine",
                _ => "dirt-lumber",
            };
            Node instance = Scene(modelName).Instantiate();
            TintModel(instance, ExtractorTint(extractor.Def.Key));
            root.AddChild(instance);
            _extractors[extractor.Id] = (root, (Node3D)instance, halo, extractor.Owner);
        }
    }

    // ------------------------------------------------------------ wagons

    private void SyncWagons()
    {
        if (_sim is null || _projection is null) return;

        // Reuse a flat wagon list instead of allocating an iterator/ToList and
        // an O(n²) stack scan every render frame.
        _wagonScratch.Clear();
        foreach (Shipment shipment in _sim.Shipments)
            foreach (ShipmentWagon wagon in shipment.Wagons)
                _wagonScratch.Add(wagon);

        _wagonAliveScratch.Clear();
        foreach (ShipmentWagon wagon in _wagonScratch)
        {
            _wagonAliveScratch.Add(wagon.Id);
            if (!_wagons.TryGetValue(wagon.Id, out WagonVisual? visual))
            {
                visual = CreateWagonVisual(wagon.Owner, wagon.CargoType, isDropWagon: false);
                _wagons[wagon.Id] = visual;
            }

            Vector2 xz = MapProjection.HexXZ(wagon.Position);
            float y = _projection.GroundHeight(wagon.Position);
            bool moving = wagon.IsMoving && wagon.CurrentStepCost > 0 && wagon.Path.Count > 0;
            Vector2 direction = Vector2.Zero;
            if (moving)
            {
                Vector2 toXZ = MapProjection.HexXZ(wagon.Path[0]);
                float toY = _projection.GroundHeight(wagon.Path[0]);
                float t = Mathf.Clamp((float)wagon.StepProgress / wagon.CurrentStepCost, 0f, 1f);
                direction = toXZ - xz;
                xz = xz.Lerp(toXZ, t);
                y = Mathf.Lerp(y, toY, t);
            }

            int count = 0, index = 0;
            foreach (ShipmentWagon other in _wagonScratch)
            {
                if (other.Position != wagon.Position) continue;
                if (other.Id < wagon.Id) index++;
                count++;
            }
            Vector2 offset = count > 1
                ? TokenArt.SharedHexOffset(index, count, 0.27f)
                : (moving ? Vector2.Zero : new Vector2(0.26f, 0.20f));

            PlaceWagonVisual(visual, xz + offset, y + 0.02f, direction, moving);
            UpdateWagonCargo(visual, wagon.CargoType, wagon.Cargo, wagon.Capacity);
        }

        _wagonRemoveScratch.Clear();
        foreach (int id in _wagons.Keys)
            if (!_wagonAliveScratch.Contains(id))
                _wagonRemoveScratch.Add(id);
        foreach (int id in _wagonRemoveScratch)
        {
            RemoveChild(_wagons[id].Root);
            _wagons[id].Root.QueueFree();
            _wagons.Remove(id);
        }

        _wagonAliveScratch.Clear();
        foreach (DropWagon wagon in _sim.DropWagons)
        {
            _wagonAliveScratch.Add(wagon.Id);
            if (!_dropWagons.TryGetValue(wagon.Id, out WagonVisual? visual))
            {
                visual = CreateWagonVisual(wagon.Owner, ResourceType.Food, isDropWagon: true);
                _dropWagons[wagon.Id] = visual;
            }

            Vector2 xz = MapProjection.HexXZ(wagon.Position);
            float y = _projection.GroundHeight(wagon.Position);
            bool moving = wagon.IsMoving && wagon.CurrentStepCost > 0 && wagon.Path.Count > 0;
            Vector2 direction = Vector2.Zero;
            if (moving)
            {
                Vector2 toXZ = MapProjection.HexXZ(wagon.Path[0]);
                float toY = _projection.GroundHeight(wagon.Path[0]);
                float t = Mathf.Clamp((float)wagon.StepProgress / wagon.CurrentStepCost, 0f, 1f);
                direction = toXZ - xz;
                xz = xz.Lerp(toXZ, t);
                y = Mathf.Lerp(y, toY, t);
            }
            if (!moving)
                xz += new Vector2(0.24f, 0.22f);

            PlaceWagonVisual(visual, xz, y + 0.02f, direction, moving);
            UpdateDropWagonCargo(visual, wagon.FoodCargo, wagon.TimberCargo);
        }

        _wagonRemoveScratch.Clear();
        foreach (int id in _dropWagons.Keys)
            if (!_wagonAliveScratch.Contains(id))
                _wagonRemoveScratch.Add(id);
        foreach (int id in _wagonRemoveScratch)
        {
            RemoveChild(_dropWagons[id].Root);
            _dropWagons[id].Root.QueueFree();
            _dropWagons.Remove(id);
        }
    }

    private void PlaceWagonVisual(WagonVisual visual, Vector2 xz, float y, Vector2 direction, bool moving)
    {
        if (moving && direction.LengthSquared() > 1e-6f)
        {
            Vector2 dir = direction.Normalized();
            visual.Heading = Mathf.Atan2(-dir.Y, dir.X);
        }
        visual.Root.Position = new Vector3(xz.X, y, xz.Y);
        visual.Root.Rotation = new Vector3(0f, visual.Heading, 0f);
    }

    private WagonVisual CreateWagonVisual(Faction owner, ResourceType cargoType, bool isDropWagon)
    {
        var root = new Node3D { Name = isDropWagon ? "DropWagon" : "Wagon" };
        AddChild(root);
        Color team = TokenArt.Team(owner);
        Color wood = team.Darkened(0.38f);
        float bedWidth = isDropWagon ? 0.48f : 0.40f;
        float bedLength = isDropWagon ? 0.60f : 0.54f;

        // Dark undercarriage/outline keeps wagons readable on top of the road.
        AddMesh(root, new BoxMesh { Size = new Vector3(bedLength + 0.10f, 0.12f, bedWidth + 0.10f) },
            ColorMat(TokenArt.Ink), new Vector3(0f, 0.22f, 0f));
        AddMesh(root, new BoxMesh { Size = new Vector3(bedLength, 0.16f, bedWidth) },
            ColorMat(wood), new Vector3(0f, 0.31f, 0f));
        AddMesh(root, new BoxMesh { Size = new Vector3(bedLength + 0.05f, 0.05f, bedWidth + 0.05f) },
            ColorMat(isDropWagon ? TokenArt.Gold : team.Lightened(0.12f)),
            new Vector3(0f, 0.41f, 0f));

        foreach (float wx in new[] { -0.18f, 0.18f })
        foreach (float wz in new[] { -(bedWidth * 0.5f + 0.02f), bedWidth * 0.5f + 0.02f })
        {
            AddMesh(root,
                new CylinderMesh { TopRadius = 0.115f, BottomRadius = 0.115f, Height = 0.08f, RadialSegments = 12 },
                ColorMat(TokenArt.Ink),
                new Vector3(wx, 0.115f, wz),
                new Vector3(90f, 0f, 0f));
            AddMesh(root,
                new CylinderMesh { TopRadius = 0.045f, BottomRadius = 0.045f, Height = 0.095f, RadialSegments = 10 },
                ColorMat(team),
                new Vector3(wx, 0.115f, wz),
                new Vector3(90f, 0f, 0f));
        }

        var visual = new WagonVisual { Root = root };
        if (isDropWagon)
        {
            visual.CargoFood = AddMesh(root, new BoxMesh { Size = new Vector3(0.34f, 0.18f, 0.17f) },
                ColorMat(TokenArt.FoodColor), new Vector3(0f, 0.50f, -0.10f));
            visual.CargoTimber = AddMesh(root, new BoxMesh { Size = new Vector3(0.34f, 0.18f, 0.17f) },
                ColorMat(TokenArt.TimberColor), new Vector3(0f, 0.50f, 0.10f));
        }
        else if (cargoType == ResourceType.Food)
        {
            visual.CargoFood = AddMesh(root, new BoxMesh { Size = new Vector3(0.38f, 0.19f, 0.30f) },
                ColorMat(TokenArt.FoodColor), new Vector3(0f, 0.52f, 0f));
        }
        else if (cargoType == ResourceType.Timber)
        {
            visual.CargoTimber = AddMesh(root, new BoxMesh { Size = new Vector3(0.38f, 0.19f, 0.30f) },
                ColorMat(TokenArt.TimberColor), new Vector3(0f, 0.52f, 0f));
        }
        else
        {
            visual.CargoIron = AddMesh(root, new BoxMesh { Size = new Vector3(0.38f, 0.19f, 0.30f) },
                ColorMat(TokenArt.IronColor), new Vector3(0f, 0.52f, 0f));
        }
        return visual;
    }

    private static void UpdateWagonCargo(WagonVisual visual, ResourceType cargoType, int cargo, int capacity)
    {
        if (visual.LastCargo == cargo && visual.LastCapacity == capacity) return;
        visual.LastCargo = cargo;
        visual.LastCapacity = capacity;
        float fraction = capacity <= 0 ? 0f : Mathf.Clamp((float)cargo / capacity, 0f, 1f);
        if (visual.CargoFood is not null)
            ScaleCargo(visual.CargoFood, cargoType == ResourceType.Food ? fraction : 0f);
        if (visual.CargoTimber is not null)
            ScaleCargo(visual.CargoTimber, cargoType == ResourceType.Timber ? fraction : 0f);
        if (visual.CargoIron is not null)
            ScaleCargo(visual.CargoIron, cargoType == ResourceType.Iron ? fraction : 0f);
    }

    private static void UpdateDropWagonCargo(WagonVisual visual, int foodCargo, int timberCargo)
    {
        if (visual.LastFoodCargo == foodCargo && visual.LastTimberCargo == timberCargo) return;
        visual.LastFoodCargo = foodCargo;
        visual.LastTimberCargo = timberCargo;
        if (visual.CargoFood is not null) ScaleCargo(visual.CargoFood, foodCargo / 40f);
        if (visual.CargoTimber is not null) ScaleCargo(visual.CargoTimber, timberCargo / 30f);
    }

    private static void ScaleCargo(Node3D cargo, float fraction)
    {
        cargo.Visible = fraction > 0.01f;
        if (!cargo.Visible) return;
        float x = 0.35f + 0.65f * Mathf.Clamp(fraction, 0f, 1f);
        cargo.Scale = new Vector3(x, 0.6f + 0.4f * fraction, 1f);
    }

    // ------------------------------------------------------------ roads

    private void BuildStaticRoads()
    {
        if (_map is null) return;
        foreach (HexEdge edge in _map.Roads)
        {
            RoadVisual? visual = CreateRoadVisual(edge, Faction.Neutral, isBridge: false, isStatic: true);
            if (visual is not null)
                _staticRoadVisuals[edge] = visual;
        }
    }

    private RoadVisual? CreateRoadVisual(HexEdge edge, Faction owner, bool isBridge, bool isStatic)
    {
        if (_projection is null) return null;

        Vector2 xzA = MapProjection.HexXZ(edge.A);
        Vector2 xzB = MapProjection.HexXZ(edge.B);
        float lift = isBridge ? 0.07f : 0.045f;
        Vector3 a = new(xzA.X, _projection.GroundHeight(edge.A) + lift, xzA.Y);
        Vector3 b = new(xzB.X, _projection.GroundHeight(edge.B) + lift, xzB.Y);
        Vector3 xAxis = b - a;
        float length = xAxis.Length();
        if (length < 0.001f) return null;
        xAxis /= length;
        Vector3 zAxis = xAxis.Cross(Vector3.Up);
        if (zAxis.LengthSquared() < 1e-6f)
            zAxis = Vector3.Right;
        zAxis = zAxis.Normalized();
        Vector3 yAxis = zAxis.Cross(xAxis).Normalized();
        Vector3 mid = (a + b) * 0.5f;

        var root = new Node3D
        {
            Name = "Road",
            Transform = new Transform3D(new Basis(xAxis, yAxis, zAxis), mid),
        };
        AddChild(root);
        var visual = new RoadVisual { Root = root, Owner = owner, IsStatic = isStatic };

        Color center = isBridge ? Color.FromHtml("9c7a4d") : Color.FromHtml("c8ad74");
        Color rim = owner switch
        {
            Faction.Player => TokenArt.PlayerTeam,
            Faction.Enemy => TokenArt.EnemyTeam,
            _ => Color.FromHtml("5d4b30"),
        };

        float extend = length + 0.07f;
        AddRibbonBox(root, visual, new Vector3(0f, 0f, 0f), extend, 0.035f, 0.13f, center);
        AddRibbonBox(root, visual, new Vector3(0f, 0f, 0.085f), extend, 0.03f, 0.032f, rim);
        AddRibbonBox(root, visual, new Vector3(0f, 0f, -0.085f), extend, 0.03f, 0.032f, rim);
        return visual;
    }

    private static void AddRibbonBox(
        Node3D parent,
        RoadVisual visual,
        Vector3 localPosition,
        float length,
        float thickness,
        float width,
        Color color)
    {
        var material = new StandardMaterial3D
        {
            AlbedoColor = color,
            Roughness = 0.95f,
            Metallic = 0f,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.PerPixel,
        };
        var node = new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = new Vector3(1f, thickness, width) },
            MaterialOverride = material,
            Transform = new Transform3D(
                new Basis(Vector3.Right * length, Vector3.Up, Vector3.Back),
                localPosition),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        parent.AddChild(node);
        visual.Materials.Add((material, color));
    }

    private void SyncRoads()
    {
        if (_sim is null) return;

        bool topologyDirty = _lastRoadRevision != _sim.Roads.Revision;
        if (!topologyDirty && !_roadFocusDirty) return;
        _lastRoadRevision = _sim.Roads.Revision;

        if (topologyDirty)
        {
            var active = new SortedDictionary<HexEdge, (Faction Owner, bool Bridge)>(HexEdgeComparer.Instance);
            foreach (RoadSegment segment in _sim.Roads.Segments.Values)
            {
                if (segment.State != RoadSegmentState.Active) continue;
                active[segment.Edge] = (segment.Owner, segment.Kind == RoadKind.Bridge);
            }

            string signature = RoadSignature(active);
            if (signature != _roadSignature)
            {
                _roadSignature = signature;

                _roadRemoveScratch.Clear();
                foreach (HexEdge edge in _roadVisuals.Keys)
                    if (!active.ContainsKey(edge))
                        _roadRemoveScratch.Add(edge);
                foreach (HexEdge edge in _roadRemoveScratch)
                {
                    RemoveChild(_roadVisuals[edge].Root);
                    _roadVisuals[edge].Root.QueueFree();
                    _roadVisuals.Remove(edge);
                }

                foreach ((HexEdge edge, (Faction owner, bool bridge)) in active)
                {
                    if (_roadVisuals.ContainsKey(edge)) continue;
                    RoadVisual? visual = CreateRoadVisual(edge, owner, bridge, isStatic: false);
                    if (visual is not null)
                        _roadVisuals[edge] = visual;
                }
            }
        }

        float focusedAlpha = _sim.Balance.View.FocusedRoadAlphaPermille / 1000f;
        float unfocusedAlpha = _sim.Balance.View.UnfocusedRoadAlphaPermille / 1000f;
        foreach ((HexEdge edge, RoadVisual visual) in _roadVisuals)
            ApplyRoadFocus(visual, _focusedEdges.Contains(edge), focusedAlpha, unfocusedAlpha);
        foreach ((HexEdge edge, RoadVisual visual) in _staticRoadVisuals)
            ApplyRoadFocus(visual, _focusedEdges.Contains(edge), focusedAlpha, Mathf.Max(unfocusedAlpha, 0.62f));
        _roadFocusDirty = false;
    }

    private string RoadSignature(SortedDictionary<HexEdge, (Faction Owner, bool Bridge)> active)
    {
        var builder = new StringBuilder();
        foreach ((HexEdge edge, (Faction owner, bool bridge)) in active)
            builder.Append(edge.A.Q).Append(',').Append(edge.A.R).Append('>')
                .Append(edge.B.Q).Append(',').Append(edge.B.R).Append(':')
                .Append((int)owner).Append(bridge ? 'b' : 'r').Append(';');
        builder.Append('|');
        foreach (HexEdge edge in _focusedEdges.OrderBy(e => e.A).ThenBy(e => e.B))
            builder.Append(edge.A.Q).Append(',').Append(edge.A.R).Append('>')
                .Append(edge.B.Q).Append(',').Append(edge.B.R).Append(';');
        return builder.ToString();
    }

    private static void ApplyRoadFocus(RoadVisual visual, bool focused, float focusedAlpha, float unfocusedAlpha)
    {
        float alpha = focused ? focusedAlpha : unfocusedAlpha;
        if (!focused && !visual.IsStatic && visual.Owner == Faction.Enemy)
            alpha *= 0.8f;
        alpha = Mathf.Clamp(alpha, 0f, 1f);
        foreach ((StandardMaterial3D material, Color baseColor) in visual.Materials)
            material.AlbedoColor = new Color(baseColor.R, baseColor.G, baseColor.B, alpha);
    }

    private sealed class HexEdgeComparer : IComparer<HexEdge>
    {
        public static readonly HexEdgeComparer Instance = new();

        public int Compare(HexEdge x, HexEdge y)
        {
            int compare = x.A.CompareTo(y.A);
            return compare != 0 ? compare : x.B.CompareTo(y.B);
        }
    }
}
