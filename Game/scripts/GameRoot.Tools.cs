using BreadAndPowder.Net;
using BreadAndPowder.Protocol;
using BreadAndPowder.Sim;
using Godot;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;

namespace BreadAndPowder.Game;

public sealed partial class GameRoot
{
    // ------------------------------------------------------------- build tools / toolbar

    private string? ActiveToolKey
    {
        get
        {
            if (_dropMode) return "drop_point";
            if (_buildDef is not null) return _buildDef.Key;
            if (_extractorDef is not null) return _extractorDef.Key;
            if (_roadMode) return "road";
            if (_draft is { EditingShipmentId: 0 }) return "route";
            return null;
        }
    }

    private List<ToolbarItemSpec> BuildToolbarSpecs(Balance balance)
    {
        var specs = new List<ToolbarItemSpec>();
        int hotkey = 1;

        foreach (string key in new[] { "warehouse", "depot" })
        {
            if (!balance.Buildings.TryGetValue(key, out BuildingDef? def) || !def.Buildable)
                continue;
            specs.Add(new ToolbarItemSpec(
                key, (hotkey++).ToString(), def.Name,
                $"{def.TimberCost} timber · {FormatBuildTime(def)}", "Supply"));
        }

        string dropName = balance.Buildings.TryGetValue("drop_point", out BuildingDef? dropDef)
            ? dropDef.Name
            : "Drop point";
        specs.Add(new ToolbarItemSpec(
            "drop_point", (hotkey++).ToString(), dropName,
            $"{balance.Logistics.DropOffFood} food + {balance.Logistics.DropOffTimber} timber", "Supply"));

        specs.Add(new ToolbarItemSpec(
            "road", (hotkey++).ToString(), "Road",
            $"{balance.Road.MinTimberCost}\u2013{balance.Road.MaxTimberCost} timber / edge", "Supply"));

        specs.Add(new ToolbarItemSpec(
            "route", (hotkey++).ToString(), "Route",
            $"{balance.Routes.MinWagonsPerRoute}\u2013{balance.Routes.MaxWagonsPerRoute} wagons · pool {balance.Routes.WagonPool}", "Supply"));

        if (balance.Buildings.TryGetValue("siege_workshop", out BuildingDef? workshop) &&
            workshop.Buildable)
        {
            specs.Add(new ToolbarItemSpec(
                "siege_workshop", (hotkey++).ToString(), workshop.Name,
                $"{workshop.TimberCost} timber · {FormatBuildTime(workshop)} · needs Warehouse", "Military"));
        }

        foreach (string key in new[] { "farm", "lumber", "iron" })
        {
            if (!balance.Extractors.TryGetValue(key, out ExtractorDef? extractorDef))
                continue;
            string terrain = extractorDef.Resource switch
            {
                ResourceType.Food => "Grass only",
                ResourceType.Timber => "Forest only",
                _ => "Iron vein only",
            };
            string name = extractorDef.Resource switch
            {
                ResourceType.Food => extractorDef.Name,
                ResourceType.Timber => "Logging post",
                _ => extractorDef.Name,
            };
            specs.Add(new ToolbarItemSpec(
                key, (hotkey++).ToString(), name,
                $"{extractorDef.TimberCost} timber · {FormatTicks(extractorDef.BuildTicks)} · {terrain}", "Economy"));
        }

        return specs;
    }

    private bool CanUseTool(string key, out string reason)
    {
        reason = string.Empty;
        if (_sim is null) return false;

        BuildTool? tool = key switch
        {
            "warehouse" => BuildTool.Warehouse,
            "depot" => BuildTool.Depot,
            "siege_workshop" => BuildTool.SiegeWorkshop,
            "farm" => BuildTool.Farm,
            "lumber" => BuildTool.LumberCamp,
            "iron" => BuildTool.IronMine,
            "drop_point" => BuildTool.DropPoint,
            "road" => BuildTool.Road,
            "route" => BuildTool.Route,
            _ => null,
        };
        if (tool is null) return false;

        ToolAvailability status = BuildToolRules.Check(_sim, _localFaction, tool.Value);
        reason = status.Reason;
        return status.Available;
    }

    private void RefreshToolbar()
    {
        if (_hud is null || _sim is null || _toolbarSpecs is null) return;

        _hud.SetActiveTool(ActiveToolKey);
        for (int i = 0; i < _toolbarSpecs.Count; i++)
        {
            string key = _toolbarSpecs[i].Key;
            bool enabled = CanUseTool(key, out string reason);
            _hud.SetToolbarItem(i, enabled, enabled ? string.Empty : reason, !enabled);
        }
    }

    private void OnToolbarSelected(int index)
    {
        if (_toolbarSpecs is null || index < 0 || index >= _toolbarSpecs.Count) return;
        SelectTool(_toolbarSpecs[index].Key);
    }

    private void SelectTool(string key)
    {
        if (_sim is null || _hud is null) return;

        if (ActiveToolKey == key)
        {
            CancelActiveModal();
            return;
        }

        switch (key)
        {
            case "farm":
            case "lumber":
            case "iron":
            {
                if (!CanUseTool(key, out string reason))
                {
                    ShowNotice(reason, NoticeColor);
                    return;
                }
                EnterExtractorMode(key);
                return;
            }

            case "warehouse":
            case "depot":
            case "siege_workshop":
            {
                if (!_sim.Balance.Buildings.TryGetValue(key, out BuildingDef? def) || !def.Buildable)
                {
                    ShowNotice("That building is not available.", NoticeColor);
                    return;
                }
                if (!CanUseTool(key, out string reason))
                {
                    ShowNotice(reason, NoticeColor);
                    return;
                }
                EnterBuildMode(key);
                return;
            }

            case "drop_point":
            {
                if (!_sim.Balance.Buildings.ContainsKey("drop_point"))
                {
                    ShowNotice("Drop points are not available.", NoticeColor);
                    return;
                }
                if (!CanUseTool(key, out _))
                {
                    int timber = _sim.GetEconomy(_localFaction).Timber;
                    int timberCost = _sim.Balance.Logistics.DropOffTimber;
                    int foodCost = _sim.Balance.Logistics.DropOffFood;
                    ShowNotice(timber < timberCost
                        ? $"Not enough timber for a drop (need {timberCost}, have {timber})."
                        : $"No town or warehouse has {foodCost} food.", NoticeColor);
                    return;
                }
                EnterDropMode();
                return;
            }

            case "road":
            {
                if (!CanUseTool(key, out _))
                {
                    int have = _sim.GetEconomy(_localFaction).Timber;
                    int need = _sim.Balance.Road.MinTimberCost;
                    ShowNotice($"Not enough timber for a road (need {need}, have {have}).", NoticeColor);
                    return;
                }
                EnterRoadMode();
                return;
            }

            case "route":
            {
                if (!CanUseTool(key, out _))
                {
                    ShowNotice(
                        $"No free wagons ({_sim.WagonsInUse(_localFaction)}/{_sim.WagonPoolCapacity(_localFaction)}). Buy one or delete a route.",
                        NoticeColor);
                    return;
                }
                BeginRouteCreation();
                return;
            }
        }
    }

    private void ToggleBuildMode()
    {
        if (IsPlacementMode)
        {
            CancelActiveModal();
            return;
        }
        SelectTool(_lastToolKey ?? "warehouse");
    }

    private void EnterBuildMode(string? key)
    {
        if (_sim is null || _hud is null) return;

        BuildingDef? def;
        if (!string.IsNullOrWhiteSpace(key))
        {
            string normalized = key.Trim().ToLowerInvariant();
            if (!_sim.Balance.Buildings.TryGetValue(normalized, out def) || !def.Buildable)
            {
                ShowNotice("That building is not available.", NoticeColor);
                return;
            }
        }
        else
        {
            def = _sim.Balance.BuildableBuildings.FirstOrDefault();
        }

        if (def is null)
        {
            ShowNotice("No buildings are available.", NoticeColor);
            return;
        }

        CancelAllModes();
        _buildDef = def;
        _lastToolKey = def.Key;
        SetSelection(new HashSet<int>());

        UpdateBuildPreview();
        UpdateBuildInfo();
        RefreshToolbar();
        ShowNotice($"Build mode · {def.Name}", ConfirmColor, 1.2);
    }

    private void ExitPlacementMode()
    {
        CancelAllModes();
        RefreshToolbar();
        RefreshSelectionPanel();
        RefreshHoverPanel();
    }

    // -------------------------------------------------------- extractor tool

    private void EnterExtractorMode(string key)
    {
        if (_sim is null || _hud is null || _logisticsView is null) return;

        string normalized = key.Trim().ToLowerInvariant() switch
        {
            "logging_post" or "lumber_camp" => "lumber",
            "iron_mine" or "mine" => "iron",
            var k => k,
        };
        if (!_sim.Balance.Extractors.TryGetValue(normalized, out ExtractorDef? def))
        {
            ShowNotice("That extractor is not available.", NoticeColor);
            return;
        }

        CancelAllModes();
        _extractorDef = def;
        _lastToolKey = def.Key;
        SetSelection(new HashSet<int>());

        UpdateExtractorPreview();
        UpdateExtractorInfo();
        RefreshToolbar();
        string terrain = ExtractorTerrainLabel(def.Resource);
        ShowNotice($"{def.Name} mode · {terrain} only", ConfirmColor, 1.4);
    }

    private void UpdateExtractorPreview()
    {
        if (_sim is null || _projection is null || _hud is null || _extractorDef is null)
            return;

        if (_hud.IsPointerOverHud(GetViewport().GetMousePosition()))
        {
            ClearExtractorGhost();
            return;
        }

        Hex coord = _projection.ScreenToHex(GetViewport().GetMousePosition());
        if (!_sim.Map.Contains(coord))
        {
            ClearExtractorGhost();
            return;
        }

        int timber = _sim.GetEconomy(_localFaction).Timber;
        if (_extractorHover == coord &&
            _extractorPreview is not null &&
            _extractorPreview.Def.Key == _extractorDef.Key &&
            _lastExtractorTimber == timber)
            return;

        _extractorHover = coord;
        _lastExtractorTimber = timber;
        _extractorPreview = _sim.PreviewExtractor(_extractorDef.Key, coord, _localFaction);
        _logisticsView?.SetExtractorGhost(_extractorPreview);
        UpdateExtractorInfo();
    }

    private void ClearExtractorGhost()
    {
        _extractorHover = null;
        _extractorPreview = null;
        _lastExtractorTimber = -1;
        _logisticsView?.SetExtractorGhost(null);
        UpdateExtractorInfo();
    }

    private void PlaceExtractorAtMouse(bool keepActive)
    {
        if (_sim is null || _extractorDef is null) return;
        if (IsPointerOverHud()) return;

        UpdateExtractorPreview();
        if (_extractorPreview is null) return;

        if (!_extractorPreview.Legal)
        {
            ShowNotice(ExtractorRejectionText(_extractorPreview.Rejection, _extractorDef), NoticeColor);
            return;
        }

        ExtractorDef def = _extractorDef;
        Submit(Commands.PlaceExtractor(_localFaction, def.Key, _extractorPreview.Position));
        ShowNotice(
            $"{def.Name} ordered · {FormatTicks(def.BuildTicks)}",
            ConfirmColor,
            2.2);
        RefreshTopBar();
        RefreshToolbar();

        int timberNow = _sim.GetEconomy(_localFaction).Timber;
        bool canAffordAnother = timberNow >= def.TimberCost * 2;
        if (keepActive && canAffordAnother)
        {
            _lastExtractorTimber = -1;
            _extractorHover = null;
            _extractorPreview = null;
            UpdateExtractorPreview();
            return;
        }

        if (keepActive)
            ShowNotice($"Not enough timber for another {def.Name} (need {def.TimberCost}).", NoticeColor, 2.2);

        ExitPlacementMode();
    }

    private void UpdateExtractorInfo()
    {
        if (_hud is null) return;
        if (_sim is null || _extractorDef is null)
        {
            _hud.HideTooltip();
            return;
        }

        if (IsPointerOverHud())
        {
            _hud.HideTooltip();
            return;
        }

        string terrain = ExtractorTerrainLabel(_extractorDef.Resource);
        string titleOnly = ExtractorDisplayName(_extractorDef);
        string title = $"{titleOnly}  ·  {_extractorDef.TimberCost} timber  ·  {FormatTicks(_extractorDef.BuildTicks)}";

        if (_extractorPreview is null)
        {
            _hud.SetTooltip(title, $"Place on {terrain} to produce {ResourceLabel(_extractorDef.Resource)}.", BuildWarnColor);
            return;
        }

        if (!_extractorPreview.Legal)
        {
            _hud.SetTooltip(title, ExtractorRejectionText(_extractorPreview.Rejection, _extractorDef), TokenArt.Danger);
            return;
        }

        _hud.SetTooltip(
            title,
            $"Produces {ResourceLabel(_extractorDef.Resource)} · {_extractorDef.ProductionPerMinute}/min · buffer {_extractorDef.BufferCapacity}\n" +
            $"Auto-starts empty after construction\n" +
            "Left-click to place  ·  Shift-click for several\n" +
            "Esc / right-click cancels",
            BuildWarnColor);
    }

    private string ExtractorRejectionText(BuildRejection rejection, ExtractorDef def)
    {
        int timber = _sim?.GetEconomy(_localFaction).Timber ?? 0;
        string terrain = ExtractorTerrainLabel(def.Resource);
        return rejection switch
        {
            BuildRejection.None => "Ready to place.",
            BuildRejection.UnknownType => "Unknown extractor.",
            BuildRejection.OutOfBounds => "Outside the map.",
            BuildRejection.Impassable => "Cannot build on water.",
            BuildRejection.TerrainMismatch => def.Resource == ResourceType.Iron
                ? "Needs a neutral iron vein."
                : $"Needs a {terrain} hex.",
            BuildRejection.OccupiedByBuilding => "A building already occupies that hex.",
            BuildRejection.OccupiedBySite => "A site or extractor already occupies that hex.",
            BuildRejection.OccupiedBySquad => "A squad is standing there.",
            BuildRejection.PendingDrop => "A drop is already heading to that hex.",
            BuildRejection.TooCloseToExtractor =>
                "Too close to another farm or logging post (keep one hex between them).",
            BuildRejection.NotEnoughTimber =>
                $"Not enough timber (need {def.TimberCost}, have {timber}).",
            _ => "Cannot build there.",
        };
    }

    private void EnterDropMode()
    {
        if (_sim is null || _hud is null || _logisticsView is null) return;
        if (!_sim.Balance.Buildings.ContainsKey("drop_point"))
        {
            ShowNotice("Drop points are not available.", NoticeColor);
            return;
        }

        CancelAllModes();
        _dropMode = true;
        _dropSourceId = 0;
        RefreshDropSources();
        _lastToolKey = "drop_point";
        SetSelection(new HashSet<int>());

        UpdateDropPreview();
        UpdateDropInfo();
        RefreshToolbar();
        ShowNotice("Drop mode · choose a source", ConfirmColor, 1.4);
    }

    /// <summary>Completed town/warehouse/depot with enough food, highlighted as drop sources.</summary>
    private void RefreshDropSources()
    {
        if (_sim is null) return;

        int food = _sim.Balance.Logistics.DropOffFood;
        _dropSourceIds.Clear();
        foreach (Building building in _sim.Buildings)
        {
            if (building.Owner != _localFaction ||
                !building.IsComplete ||
                building.Def.Key is not ("town" or "settlement" or "warehouse" or "depot") ||
                building.FoodStock < food)
                continue;
            _dropSourceIds.Add(building.Id);
        }

        _logisticsView?.SetDropSources(_dropSourceIds, _dropSourceId);
    }

    /// <summary>Picks a highlighted drop source under the cursor; returns 0 for none.</summary>
    private int PickDropSourceAtMouse()
    {
        if (_sim is null || _projection is null) return 0;

        Vector2 mouse = GetViewport().GetMousePosition();
        int picked = 0;
        float best = 1f;
        foreach (int id in _dropSourceIds)
        {
            Building? building = _sim.GetBuilding(id);
            if (building is null) continue;
            float score = BuildingView.PickScore(_projection, building, mouse);
            if (score <= 1f && score < best)
            {
                best = score;
                picked = id;
            }
        }
        return picked;
    }

    private void TryPickDropSource()
    {
        if (_sim is null) return;

        int picked = PickDropSourceAtMouse();
        if (picked == 0)
        {
            ShowNotice(
                "Click one of your towns, warehouses or depots with 40 food (gold rings).",
                NoticeColor,
                2.4);
            return;
        }

        Building? building = _sim.GetBuilding(picked);
        if (building is null) return;

        _dropSourceId = picked;
        RefreshDropSources();
        _dropHover = null;
        _dropPreview = null;
        _dropPreviewTick = -1;
        _logisticsView?.SetDropGhost(null);
        ShowNotice(
            $"Dispatching from {building.Def.Name} · choose a target",
            ConfirmColor,
            1.6);
        UpdateDropPreview();
        UpdateDropInfo();
    }

    private void UpdateDropPreview()
    {
        if (_sim is null || _projection is null || _hud is null || !_dropMode) return;

        if (_dropSourceId == 0)
        {
            ClearDropGhost();
            return;
        }

        if (_hud.IsPointerOverHud(GetViewport().GetMousePosition()))
        {
            ClearDropGhost();
            return;
        }

        Hex coord = _projection.ScreenToHex(GetViewport().GetMousePosition());
        if (!_sim.Map.Contains(coord))
        {
            ClearDropGhost();
            return;
        }

        if (_dropHover == coord &&
            _dropPreview is not null &&
            _dropPreviewTick == _sim.TickCount)
        {
            return;
        }

        _dropHover = coord;
        _dropPreviewTick = _sim.TickCount;
        _dropPreview = _sim.PreviewDropRequest(coord, _localFaction, _dropSourceId);
        _logisticsView?.SetDropGhost(_dropPreview);
        UpdateDropInfo();
    }

    private void ClearDropGhost()
    {
        _dropHover = null;
        _dropPreview = null;
        _dropPreviewTick = -1;
        _logisticsView?.SetDropGhost(null);
        UpdateDropInfo();
    }

    private void PlaceDropRequestAtMouse(bool keepActive)
    {
        if (_sim is null || !_dropMode || _dropSourceId == 0) return;
        if (IsPointerOverHud()) return;

        // Clicking another highlighted source switches origin instead of dropping
        // on its hex (building hexes are not valid drop targets).
        int otherSource = PickDropSourceAtMouse();
        if (otherSource > 0 && otherSource != _dropSourceId)
        {
            _dropSourceId = otherSource;
            RefreshDropSources();
            _dropHover = null;
            _dropPreview = null;
            _dropPreviewTick = -1;
            _logisticsView?.SetDropGhost(null);
            Building? building = _sim.GetBuilding(otherSource);
            ShowNotice(
                building is null
                    ? "Source changed."
                    : $"Dispatching from {building.Def.Name}.",
                ConfirmColor,
                1.4);
            UpdateDropPreview();
            UpdateDropInfo();
            return;
        }

        UpdateDropPreview();
        if (_dropPreview is null) return;

        if (!_dropPreview.Legal)
        {
            ShowNotice(DropRejectionText(_dropPreview.Rejection), NoticeColor);
            return;
        }

        int etaTicks = _dropPreview.EtaTicks;
        Submit(Commands.DropRequest(_localFaction, _dropSourceId, _dropPreview.Target));
        ShowNotice(
            $"Drop wagon ordered · ETA {FormatTicks(etaTicks)}",
            ConfirmColor,
            2.5);
        RefreshTopBar();
        RefreshToolbar();
        RefreshDropSources();

        if (keepActive && CanUseTool("drop_point", out _))
        {
            _dropHover = null;
            _dropPreview = null;
            _dropPreviewTick = -1;
            _logisticsView?.SetDropGhost(null);
            UpdateDropPreview();
            UpdateDropInfo();
            return;
        }

        if (keepActive)
            ShowNotice("Not enough supplies for another drop.", NoticeColor, 2.2);

        ExitPlacementMode();
    }

    private void UpdateDropInfo()
    {
        if (_hud is null || _sim is null || !_dropMode) return;
        if (IsPointerOverHud())
        {
            _hud.HideTooltip();
            return;
        }

        int food = _sim.Balance.Logistics.DropOffFood;
        int timber = _sim.Balance.Logistics.DropOffTimber;
        int retainedFood = DeliveryRules.ApplyWaste(
            food, _sim.Balance.Buildings["drop_point"].WastePermille);
        int retainedTimber = DeliveryRules.ApplyWaste(
            timber, _sim.Balance.Buildings["drop_point"].WastePermille);

        string title = $"Drop point  ·  {food} food + {timber} timber";
        string basics = $"Arrives with {retainedFood} food · {retainedTimber} timber (35% lost)";

        if (_dropSourceId == 0)
        {
            _hud.SetTooltip(
                "Drop point · choose a source",
                "Click one of your towns, warehouses or depots with 40 food (gold rings).\n" +
                $"{basics}\nEsc / right-click cancels",
                TokenArt.Gold);
            return;
        }

        if (_dropPreview is null)
        {
            _hud.SetTooltip(
                title,
                $"{basics}\nFrom {SourceName(_dropSourceId)} · move over the map to choose a target.\n" +
                "Click another gold ring to change source.",
                BuildWarnColor);
            return;
        }

        if (!_dropPreview.Legal)
        {
            string reason = _dropPreview.Rejection == DropRejection.NoFoodSource && _dropSourceId > 0
                ? $"{SourceName(_dropSourceId)} has less than {food} food."
                : DropRejectionText(_dropPreview.Rejection);
            _hud.SetTooltip(title, $"{basics}\n{reason}", TokenArt.Danger);
            return;
        }

        string source = _dropPreview.Source?.Def.Name ?? "supply";
        int stock = _dropPreview.Source?.FoodStock ?? 0;
        _hud.SetTooltip(
            title,
            $"{basics}\nFrom {source} ({stock} food) · ETA {FormatTicks(_dropPreview.EtaTicks)}\n" +
            "Left-click to dispatch  ·  Shift-click for several\n" +
            "Click another gold ring to change source  ·  Esc / right-click cancels",
            TokenArt.Gold);
    }

    private string SourceName(int buildingId) =>
        _sim?.GetBuilding(buildingId)?.Def.Name ?? "supply";

    private string DropRejectionText(DropRejection rejection) => rejection switch
    {
        DropRejection.None => "Ready to dispatch.",
        DropRejection.OutOfBounds => "Outside the map.",
        DropRejection.Impassable => "Cannot drop on water.",
        DropRejection.OccupiedByBuilding => "A building is on that hex.",
        DropRejection.OccupiedBySite => "A farm or lumber site is on that hex.",
        DropRejection.OccupiedByEnemySquad => "An enemy squad is on that hex.",
        DropRejection.PendingDrop => "A drop is already heading there.",
        DropRejection.NoFoodSource => "No town, warehouse or depot has 40 food.",
        DropRejection.SourceNotUsable =>
            "That building cannot dispatch a drop (use a town, warehouse or depot).",
        DropRejection.NotEnoughTimber =>
            $"Not enough timber (need {_sim?.Balance.Logistics.DropOffTimber ?? 30}).",
        DropRejection.NoPath => "No convoy route to that hex.",
        _ => "Cannot drop there.",
    };

    private void TryUpgradeHoveredBuilding()
    {
        if (_sim is null || _hud is null || IsAnyModal) return;
        if (IsPointerOverHud()) return;
        if (_hovered is not { } coord) return;

        Building? building = _sim.BuildingAt(coord);
        if (building is null || building.Owner != _localFaction) return;

        UpgradePreview? preview = _sim.PreviewUpgrade(building.Id, _localFaction);
        if (preview is null)
        {
            if (building.IsUpgrading)
                ShowNotice("An upgrade is already in progress.", BuildWarnColor);
            else if (building.Def.Key == "drop_point")
                ShowNotice("A nearby squad will build a camp automatically.", BuildWarnColor);
            else
                ShowNotice("This building cannot be upgraded.", NoticeColor);
            return;
        }

        if (!preview.Legal)
        {
            ShowNotice(UpgradeRejectionText(preview.Rejection, preview.Target), NoticeColor);
            return;
        }

        Submit(Commands.Upgrade(_localFaction, building.Id));
        ShowNotice($"Upgrade ordered · {preview.Target.Name}.", ConfirmColor, 1.8);
        RefreshTopBar();
        RefreshToolbar();
        RefreshSelectionPanel();
        RefreshHoverPanel();
    }

    private string UpgradeRejectionText(UpgradeRejection rejection, BuildingDef target)
    {
        int timber = _sim?.GetEconomy(_localFaction).Timber ?? 0;
        return rejection switch
        {
            UpgradeRejection.None => "Ready to upgrade.",
            UpgradeRejection.NotFound => "Building not found.",
            UpgradeRejection.WrongOwner => "That building is not yours.",
            UpgradeRejection.NotComplete => "The building is still under construction.",
            UpgradeRejection.NoUpgrade => "This building cannot be upgraded.",
            UpgradeRejection.AlreadyUpgrading => "An upgrade is already in progress.",
            UpgradeRejection.NotEnoughTimber =>
                $"Not enough timber (need {target.TimberCost}, have {timber}).",
            _ => "Cannot upgrade.",
        };
    }

    private string FormatTicks(int ticks)
    {
        int tps = _sim?.Balance.TicksPerSecond ?? 10;
        if (ticks <= 0) return "now";
        double seconds = ticks / (double)tps;
        return $"{seconds:0.0}s";
    }

    private void UpdateBuildPreview()
    {
        if (_sim is null || _projection is null || _hud is null || _buildDef is null)
            return;

        if (_hud.IsPointerOverHud(GetViewport().GetMousePosition()))
        {
            ClearBuildGhost();
            return;
        }

        Hex coord = _projection.ScreenToHex(GetViewport().GetMousePosition());
        if (!_sim.Map.Contains(coord))
        {
            ClearBuildGhost();
            return;
        }

        int timber = _sim.GetEconomy(_localFaction).Timber;
        if (_buildHover == coord &&
            _buildPreview is not null &&
            _buildPreview.Def.Key == _buildDef.Key &&
            _lastPreviewTimber == timber)
        {
            return;
        }

        _buildHover = coord;
        _lastPreviewTimber = timber;
        _buildPreview = _sim.PreviewBuilding(_buildDef.Key, coord, _localFaction);
        _supplyView?.SetGhost(_buildPreview);
        _buildingView?.SetGhost(_buildPreview);
        UpdateBuildInfo();
    }

    private void ClearBuildGhost()
    {
        _buildHover = null;
        _buildPreview = null;
        _lastPreviewTimber = -1;
        _supplyView?.SetGhost(null);
        _buildingView?.SetGhost(null);
        UpdateBuildInfo();
    }

    private void PlaceBuildingAtMouse(bool keepActive)
    {
        if (_sim is null || _buildDef is null) return;
        if (IsPointerOverHud()) return;

        UpdateBuildPreview();
        if (_buildPreview is null) return;

        if (!_buildPreview.Legal)
        {
            ShowNotice(BuildRejectionText(_buildPreview.Rejection, _buildDef), NoticeColor);
            return;
        }

        BuildingDef placed = _buildDef;
        Submit(Commands.PlaceBuilding(_localFaction, placed.Key, _buildPreview.Position));
        string time = FormatBuildTime(placed);
        ShowNotice(
            placed.BuildTicks > 0
                ? $"{placed.Name} ordered · {time}"
                : $"{placed.Name} build ordered.",
            ConfirmColor,
            2.5);
        RefreshTopBar();
        RefreshToolbar();

        int timberNow = _sim.GetEconomy(_localFaction).Timber;
        bool canAffordAnother = timberNow >= placed.TimberCost * 2;
        if (keepActive && canAffordAnother)
        {
            _lastPreviewTimber = -1;
            _buildHover = null;
            _buildPreview = null;
            UpdateBuildPreview();
            return;
        }

        if (keepActive)
            ShowNotice($"Not enough timber for another {placed.Name} (need {placed.TimberCost}).", NoticeColor, 2.2);

        ExitPlacementMode();
    }

    private void UpdateBuildInfo()
    {
        if (_hud is null) return;
        if (_sim is null || _buildDef is null)
        {
            _hud.HideTooltip();
            return;
        }

        if (IsPointerOverHud())
        {
            _hud.HideTooltip();
            return;
        }

        string cost = $"{_buildDef.TimberCost} timber  ·  {FormatBuildTime(_buildDef)}";
        string title = $"{_buildDef.Name}  ·  {cost}";

        if (_buildPreview is null)
        {
            _hud.SetTooltip(title, "Move over the map to choose a hex.", BuildWarnColor);
            return;
        }

        if (!_buildPreview.Legal)
        {
            _hud.SetTooltip(title, BuildRejectionText(_buildPreview.Rejection, _buildDef), TokenArt.Danger);
            return;
        }

        _hud.SetTooltip(
            title,
            "Needs an incoming shipment from a town or warehouse to link\n" +
            "Ghost field shown at full stock · building starts empty\n" +
            "Left-click to place  ·  Shift-click to place several\n" +
            "Esc / right-click cancels",
            BuildWarnColor);
    }

    private string BuildRejectionText(BuildRejection rejection, BuildingDef def)
    {
        int timber = _sim?.GetEconomy(_localFaction).Timber ?? 0;
        return rejection switch
        {
            BuildRejection.None => "Ready to place.",
            BuildRejection.UnknownType => "Unknown building type.",
            BuildRejection.NotBuildable => "This building cannot be placed.",
            BuildRejection.OutOfBounds => "Outside the map.",
            BuildRejection.Impassable => "Cannot build on water.",
            BuildRejection.OccupiedByBuilding => "A building already occupies that hex.",
            BuildRejection.OccupiedBySite => "A farm or lumber site occupies that hex.",
            BuildRejection.OccupiedBySquad => "A squad is standing there.",
            BuildRejection.PendingDrop => "A drop is already heading to that hex.",
            BuildRejection.NotEnoughTimber =>
                $"Not enough timber (need {def.TimberCost}, have {timber}).",
            BuildRejection.TerrainMismatch => "Wrong terrain for that.",
            BuildRejection.RequiresWarehouse => "Requires a completed Warehouse.",
            BuildRejection.TooCloseToExtractor =>
                "Keep a hex between farms and logging posts.",
            _ => "Cannot build there.",
        };
    }

    private string FormatBuildTime(BuildingDef def)
    {
        if (def.BuildTicks <= 0) return "instant";
        int tps = _sim?.Balance.TicksPerSecond ?? 10;
        return $"{def.BuildTicks / tps} s";
    }

    // ------------------------------------------------------------- road tool

    private void EnterRoadMode()
    {
        if (_sim is null || _hud is null) return;

        CancelAllModes();
        SetSelection(new HashSet<int>());
        _lastToolKey = "road";
        _roadMode = true;
        _roadDragging = false;
        _roadKeepActive = false;
        _roadPath.Clear();
        _roadPreview = null;
        _roadView?.SetPreview(null);
        RefreshToolbar();
        UpdateRoadPreview();
    }

    private void BeginRoadDrag(bool keepActive)
    {
        if (_sim is null || _projection is null) return;
        Hex hex = _projection.ScreenToHex(GetViewport().GetMousePosition());
        if (!_sim.Map.Contains(hex)) return;

        _roadDragging = true;
        _roadKeepActive = keepActive;
        _roadPath.Clear();
        _roadPath.Add(hex);
        _roadPreview = null;
        _roadView?.SetPreview(null);
        UpdateRoadPreview();
    }

    private void UpdateRoadDrag()
    {
        if (!_roadDragging || _sim is null || _projection is null) return;

        Hex target = _projection.ScreenToHex(GetViewport().GetMousePosition());
        if (!_sim.Map.Contains(target)) return;

        Hex last = _roadPath[^1];
        if (target == last) return;

        if (_roadPath.Count >= 2 && target == _roadPath[^2])
        {
            _roadPath.RemoveAt(_roadPath.Count - 1);
        }
        else
        {
            List<Hex> line = Hex.Line(last, target);
            for (int i = 1; i < line.Count; i++)
            {
                Hex step = line[i];
                if (!_sim.Map.Contains(step)) break;
                if (step == _roadPath[^1]) continue;
                if (_roadPath.Count >= 2 && step == _roadPath[^2])
                {
                    _roadPath.RemoveAt(_roadPath.Count - 1);
                    continue;
                }
                _roadPath.Add(step);
            }
        }

        UpdateRoadPreview();
    }

    private void UpdateRoadPreview()
    {
        if (_hud is null || _sim is null || !_roadMode) return;
        if (_roadDragging && _roadPath.Count >= 2)
        {
            _roadPreview = _sim.PreviewRoad(_localFaction, _roadPath);
            _roadView?.SetPreview(_roadPreview);
        }

        if (IsPointerOverHud())
        {
            _hud.HideTooltip();
            return;
        }

        SetRoadTooltip();
    }

    private void SetRoadTooltip()
    {
        if (_hud is null || _sim is null) return;

        const string title = "Road tool";
        if (_roadDragging && _roadPath.Count >= 2 && _roadPreview is { } preview)
        {
            string stats = $"{preview.WorkSegments} segment{(preview.WorkSegments == 1 ? "" : "s")}";
            if (preview.RepairSegments > 0)
                stats += $" ({preview.RepairSegments} repair)";
            stats += $"  ·  {preview.TotalCost} timber  ·  {FormatTicks(preview.TotalTicks)}";

            if (preview.Legal)
                _hud.SetTooltip(title, $"{stats}\nRelease to build  ·  Esc / right-click cancels", TokenArt.Gold);
            else
                _hud.SetTooltip(title, $"{stats}\n{RoadRejectionText(preview.Rejection, preview)}", TokenArt.Danger);
            return;
        }

        _hud.SetTooltip(
            title,
            "Drag from a hex to lay a road along hex edges.\n" +
            "Cost by hex entered: grass 5 · forest 8 · hills 8 · swamp 12 · mountain 15 · bridge 30.\n" +
            "2 s per segment, built in order from the start. Destroyed roads repair at 40% (3 s each).\n" +
            "Esc / right-click cancels.",
            TokenArt.Gold);
    }

    private void EndRoadDrag()
    {
        if (!_roadDragging) return;
        _roadDragging = false;

        RoadPreview? preview = _roadPreview;
        if (preview is null || _roadPath.Count < 2)
        {
            _roadPath.Clear();
            _roadPreview = null;
            _roadView?.SetPreview(null);
            UpdateRoadPreview();
            return;
        }

        if (!preview.Legal)
        {
            ShowNotice(RoadRejectionText(preview.Rejection, preview), NoticeColor, 2.6);
            _roadPath.Clear();
            _roadPreview = null;
            _roadView?.SetPreview(null);
            UpdateRoadPreview();
            return;
        }

        int segments = preview.WorkSegments;
        int skipped = preview.Steps.Count(s => s.Kind == RoadWorkKind.Skip);
        string summary = preview.RepairSegments > 0 && preview.RepairSegments == segments
            ? $"Repair ordered · {segments} segment{(segments == 1 ? "" : "s")} · {preview.TotalCost} timber · {FormatTicks(preview.TotalTicks)}"
            : $"Road ordered · {segments} segment{(segments == 1 ? "" : "s")} · {preview.TotalCost} timber · {FormatTicks(preview.TotalTicks)}";
        if (skipped > 0)
            summary += $" · {skipped} existing skipped";

        Submit(Commands.BuildRoad(_localFaction, _roadPath.ToList()));
        ShowNotice(summary + " · ordered", ConfirmColor, 2.8);
        RefreshTopBar();
        RefreshToolbar();

        bool keepActive = _roadKeepActive && _sim is not null &&
                          _sim.GetEconomy(_localFaction).Timber >= _sim.Balance.Road.MinTimberCost;
        if (keepActive)
        {
            _roadPath.Clear();
            _roadPreview = null;
            _roadView?.SetPreview(null);
            UpdateRoadPreview();
            return;
        }

        if (_roadKeepActive)
            ShowNotice("Not enough timber for another road.", NoticeColor, 2.0);
        CancelActiveModal();
    }

    private string RoadRejectionText(RoadRejection rejection, RoadPreview preview)
    {
        int timber = _sim?.GetEconomy(_localFaction).Timber ?? 0;
        return rejection switch
        {
            RoadRejection.None => "Ready to build.",
            RoadRejection.TooShort => "Drag across at least one hex edge.",
            RoadRejection.InvalidStep => "A road must follow adjacent hexes.",
            RoadRejection.OutOfBounds => "Outside the map.",
            RoadRejection.NothingToBuild => "Every segment already exists here.",
            RoadRejection.NotEnoughTimber =>
                $"Not enough timber (need {preview.TotalCost}, have {timber}).",
            _ => "Cannot build a road there.",
        };
    }
}
