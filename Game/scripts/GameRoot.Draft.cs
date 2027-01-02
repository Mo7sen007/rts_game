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
    // ------------------------------------------------------------- route tool / draft

    private Hex? EndpointPosition(RouteEndpoint endpoint)
    {
        if (_sim is null) return null;
        if (endpoint.IsExtractor) return _sim.GetExtractor(endpoint.ExtractorId)?.Position;
        return _sim.GetBuilding(endpoint.BuildingId)?.Position;
    }

    private List<Hex> ValidSourceHexes()
    {
        var result = new List<Hex>();
        if (_sim is null) return result;

        foreach (Extractor extractor in _sim.Extractors)
        {
            if (_sim.IsValidShipmentSource(_localFaction, RouteEndpoint.FromExtractor(extractor.Id)))
                result.Add(extractor.Position);
        }
        foreach (Building building in _sim.Buildings)
        {
            if (_sim.IsValidShipmentSource(_localFaction, RouteEndpoint.FromBuilding(building.Id)))
                result.Add(building.Position);
        }
        return result;
    }

    private List<Building> ValidDestinationBuildings(RouteEndpoint source)
    {
        var result = new List<Building>();
        if (_sim is null) return result;

        foreach (Building building in _sim.Buildings)
        {
            if (_sim.IsValidShipmentDestination(_localFaction, source, building))
                result.Add(building);
        }
        return result;
    }

    private void BeginRouteCreation()
    {
        if (_sim is null || _hud is null) return;
        if (_sim.FreeWagons(_localFaction) < 1)
        {
            ShowNotice(
                $"No free wagons ({_sim.WagonsInUse(_localFaction)}/{_sim.WagonPoolCapacity(_localFaction)}).",
                NoticeColor);
            return;
        }

        CancelAllModes();
        SetSelection(new HashSet<int>());
        _lastToolKey = "route";
        _draft = new RouteDraft
        {
            EditingShipmentId = 0,
            Owner = _localFaction,
            Phase = DraftPhase.PickSource,
            Wagons = Math.Max(1, _sim.Balance.Routes.MinWagonsPerRoute),
        };
        RefreshToolbar();
        RefreshDraftPreview();
    }

    private void BeginEditShipment(Shipment shipment)
    {
        if (_sim is null || _hud is null) return;

        CancelAllModes();
        var draft = new RouteDraft
        {
            EditingShipmentId = shipment.Id,
            Owner = shipment.Owner,
            Source = shipment.Source,
            DestinationBuildingId = shipment.DestinationBuildingId,
            Phase = DraftPhase.Drafting,
            Wagons = shipment.WagonCount,
            Priority = shipment.Priority,
            CutPolicy = shipment.CutPolicy,
        };
        draft.Waypoints.AddRange(shipment.Waypoints);
        _draft = draft;
        RefreshToolbar();
        RefreshDraftPreview();
    }

    private void RefreshDraftPreview()
    {
        if (_draft is null || _sim is null) return;

        if (_draft.Phase == DraftPhase.Drafting)
            _draft.Preview = _sim.PreviewShipment(
                _draft.Owner, _draft.Source, _draft.DestinationBuildingId,
                _draft.Waypoints, _draft.Wagons, _draft.EditingShipmentId);
        else
            _draft.Preview = null;

        UpdateDraftOverlay();
        UpdateDraftPanel();
        UpdateDraftTooltip();
    }

    private void UpdateDraftOverlay()
    {
        if (_shipmentView is null) return;
        if (_draft is null)
        {
            _shipmentView.SetDraft(null);
            return;
        }

        List<Hex> highlights;
        Hex? sourceHex = null;
        if (_draft.Phase == DraftPhase.PickSource)
        {
            highlights = ValidSourceHexes();
        }
        else if (_draft.Phase == DraftPhase.PickDestination)
        {
            highlights = ValidDestinationBuildings(_draft.Source).Select(b => b.Position).ToList();
            sourceHex = EndpointPosition(_draft.Source);
        }
        else
        {
            highlights = new List<Hex>();
            sourceHex = _draft.Preview?.SourcePosition ?? EndpointPosition(_draft.Source);
        }

        _shipmentView.SetDraft(new RouteDraftOverlay(
            highlights,
            sourceHex,
            _draft.Phase == DraftPhase.Drafting ? _draft.Preview?.Path : null,
            _draft.Preview?.Legal ?? false,
            _draft.Waypoints.ToArray(),
            _draft.ActiveWaypointHex));
    }

    private void UpdateDraftPanel()
    {
        if (_hud is null || _sim is null || _draft is null) return;
        if (_draft.Phase != DraftPhase.Drafting || _draft.Preview is null)
        {
            _hud.HideDraft();
            return;
        }

        ShipmentPreview preview = _draft.Preview;
        bool editing = _draft.EditingShipmentId > 0;
        int minWagons = Math.Max(1, _sim.Balance.Routes.MinWagonsPerRoute);
        int maxWagons = _sim.Balance.Routes.MaxWagonsPerRoute;
        int ownedByThis = editing && _sim.GetShipment(_draft.EditingShipmentId) is { } current
            ? current.WagonCount
            : 0;
        int allowedMax = Math.Min(maxWagons, ownedByThis + _sim.FreeWagons(_draft.Owner));

        string stats = preview.Path.Count > 0
            ? $"Path {preview.Path.Count} hexes  ·  one-way {FormatTicks(preview.TravelTicks)}  ·  carries {ResourceLabel(preview.CargoType)}"
            : "No path";
        string? error = preview.Legal ? null : ShipmentRejectionText(preview.Rejection);

        _hud.SetDraft(new RouteDraftModel(
            editing ? "EDIT SHIPMENT" : "NEW SHIPMENT",
            $"{preview.SourceLabel} \u2192 {preview.DestinationLabel}",
            stats,
            _draft.Wagons,
            _draft.Wagons > minWagons,
            _draft.Wagons < allowedMax,
            $"Priority: {_draft.Priority}",
            _draft.CutPolicy == CutPolicy.Detour ? "If road cut: Detour" : "If road cut: Wait",
            "Drag on the map to add or move waypoints \u00b7 right-click removes the last one.",
            error,
            editing ? "Apply changes" : "Create shipment",
            preview.Legal));
    }

    private void UpdateDraftTooltip()
    {
        if (_hud is null || _sim is null || _draft is null) return;
        if (IsPointerOverHud())
        {
            _hud.HideTooltip();
            return;
        }

        if (_draft.Phase == DraftPhase.PickSource)
        {
            _hud.SetTooltip(
                "New shipment \u00b7 choose a source",
                "Click one of your farms, lumber camps, towns or warehouses (marked with gold rings).\n" +
                "Farms and lumber camps ship to a town or warehouse.\n" +
                "Towns and warehouses ship food to any supply building.\n" +
                "Esc / right-click cancels.",
                TokenArt.Gold);
            return;
        }

        if (_draft.Phase == DraftPhase.PickDestination)
        {
            string options = _draft.Source.IsExtractor
                ? "Click a completed town or warehouse."
                : "Click a completed town, warehouse, depot or camp (not the source).";
            _hud.SetTooltip(
                "New shipment \u00b7 choose a destination",
                $"{options}\nEsc / right-click cancels.",
                TokenArt.Gold);
            return;
        }

        ShipmentPreview? preview = _draft.Preview;
        if (preview is null)
        {
            _hud.HideTooltip();
            return;
        }

        string title = $"{preview.SourceLabel} \u2192 {preview.DestinationLabel}";
        string body = preview.Path.Count > 0 || preview.Legal
            ? $"Suggested path {preview.Path.Count} hexes  ·  one-way ETA {FormatTicks(preview.TravelTicks)}\n" +
              "Drag on the map to add or move waypoints  ·  right-click removes the last one\n" +
              "Enter confirms  ·  Esc cancels"
            : ShipmentRejectionText(preview.Rejection);

        _hud.SetTooltip(title, body, preview.Legal ? TokenArt.Gold : TokenArt.Danger);
    }

    private void TryPickDraftSource()
    {
        if (_sim is null || _projection is null || _draft is null) return;

        Vector2 mouse = GetViewport().GetMousePosition();
        RouteEndpoint picked = default;
        bool found = false;
        float bestScore = 1f;

        foreach (Extractor extractor in _sim.Extractors)
        {
            if (!_sim.IsValidShipmentSource(_localFaction, RouteEndpoint.FromExtractor(extractor.Id)))
                continue;
            Vector2 bottom = _projection.HexToScreen(extractor.Position, 0.10f);
            Vector2 top = _projection.HexToScreen(extractor.Position, 0.55f);
            float radius = Mathf.Max(24f, _projection.ScreenHexRadius * 0.55f);
            float score = BuildingView.SegmentDistance(mouse, bottom, top) / radius;
            if (score <= 1f && score < bestScore)
            {
                bestScore = score;
                picked = RouteEndpoint.FromExtractor(extractor.Id);
                found = true;
            }
        }

        foreach (Building building in _sim.Buildings)
        {
            if (!_sim.IsValidShipmentSource(_localFaction, RouteEndpoint.FromBuilding(building.Id)))
                continue;
            float score = BuildingView.PickScore(_projection, building, mouse);
            if (score <= 1f && score < bestScore)
            {
                bestScore = score;
                picked = RouteEndpoint.FromBuilding(building.Id);
                found = true;
            }
        }

        if (!found)
        {
            ShowNotice("Click one of your farms, lumber camps, towns or warehouses.", NoticeColor, 2.0);
            return;
        }

        _draft.Source = picked;
        _draft.Phase = DraftPhase.PickDestination;
        RefreshDraftPreview();
    }

    private void TryPickDraftDestination()
    {
        if (_sim is null || _projection is null || _draft is null) return;

        Vector2 mouse = GetViewport().GetMousePosition();
        Building? picked = null;
        float bestScore = 1f;

        // Route destinations include buildings under construction; their wagons
        // wait at the source until the destination becomes operational.
        foreach (Building building in ValidDestinationBuildings(_draft.Source))
        {
            float score = BuildingView.PickScore(_projection, building, mouse);
            if (score <= 1f && score < bestScore)
            {
                bestScore = score;
                picked = building;
            }
        }

        if (picked is null)
        {
            ShowNotice(
                _draft.Source.IsExtractor
                    ? "Click one of your completed towns or warehouses."
                    : "Click one of your completed towns, warehouses, depots or camps.",
                NoticeColor,
                2.0);
            return;
        }

        ShipmentPreview? probe = _sim.PreviewShipment(
            _localFaction, _draft.Source, picked.Id, Array.Empty<Hex>(), _draft.Wagons, _draft.EditingShipmentId);
        if (probe is null || probe.Rejection == ShipmentRejection.NoPath)
        {
            ShowNotice("No path to that destination.", NoticeColor, 2.0);
            return;
        }

        _draft.DestinationBuildingId = picked.Id;
        _draft.Phase = DraftPhase.Drafting;
        RefreshDraftPreview();
    }

    private void BeginDraftWaypointDrag()
    {
        if (_draft is null || _projection is null || _sim is null) return;

        Vector2 mouse = GetViewport().GetMousePosition();
        int grab = -1;
        float best = 22f;
        for (int i = 0; i < _draft.Waypoints.Count; i++)
        {
            float distance = _projection.HexToScreen(_draft.Waypoints[i], 0.12f).DistanceTo(mouse);
            if (distance < best)
            {
                best = distance;
                grab = i;
            }
        }

        Hex hex = _projection.ScreenToHex(mouse);
        if (grab < 0)
        {
            if (!_sim.Map.Contains(hex)) return;
            _draft.Waypoints.Add(hex);
            grab = _draft.Waypoints.Count - 1;
        }

        _draft.DraggingWaypoint = true;
        _draft.DragIndex = grab;
        _draft.LastDragHex = _draft.Waypoints[grab];
        _draft.ActiveWaypointHex = _draft.Waypoints[grab];
        RefreshDraftPreview();
    }

    private void UpdateWaypointDrag()
    {
        if (_draft is not { DraggingWaypoint: true } || _projection is null || _sim is null) return;

        Hex hex = _projection.ScreenToHex(GetViewport().GetMousePosition());
        if (!_sim.Map.Contains(hex) || hex == _draft.LastDragHex) return;

        _draft.Waypoints[_draft.DragIndex] = hex;
        _draft.LastDragHex = hex;
        _draft.ActiveWaypointHex = hex;
        RefreshDraftPreview();
        UpdateDraftTooltip();
    }

    private void EndWaypointDrag()
    {
        if (_draft is null) return;
        _draft.DraggingWaypoint = false;
        _draft.DragIndex = -1;
        _draft.ActiveWaypointHex = null;
        RefreshDraftPreview();
    }

    private void OnDraftAction(string action)
    {
        if (_draft is null || _sim is null) return;

        switch (action)
        {
            case "cancel":
                CancelActiveModal();
                return;

            case "confirm":
                ConfirmDraft();
                return;

            case "wagons-":
                if (_draft.Wagons > 1) _draft.Wagons--;
                break;

            case "wagons+":
            {
                int ownedByThis = _draft.EditingShipmentId > 0 &&
                                  _sim.GetShipment(_draft.EditingShipmentId) is { } current
                    ? current.WagonCount
                    : 0;
                int allowedMax = Math.Min(
                    _sim.Balance.Routes.MaxWagonsPerRoute,
                    ownedByThis + _sim.FreeWagons(_draft.Owner));
                if (_draft.Wagons < allowedMax) _draft.Wagons++;
                break;
            }

            case "priority":
                _draft.Priority = _draft.Priority switch
                {
                    ShipmentPriority.Low => ShipmentPriority.Normal,
                    ShipmentPriority.Normal => ShipmentPriority.High,
                    _ => ShipmentPriority.Low,
                };
                break;

            case "policy":
                _draft.CutPolicy = _draft.CutPolicy == CutPolicy.Detour ? CutPolicy.Wait : CutPolicy.Detour;
                break;
        }

        RefreshDraftPreview();
    }

    private void ConfirmDraft()
    {
        if (_draft is null || _sim is null) return;
        if (_draft.Phase != DraftPhase.Drafting || _draft.Preview is not { Legal: true })
        {
            ShowNotice("The shipment route is not valid yet.", NoticeColor);
            return;
        }

        if (_draft.EditingShipmentId > 0)
        {
            int id = _draft.EditingShipmentId;
            Submit(Commands.UpdateShipment(
                _localFaction, id, _draft.Wagons, _draft.Priority, _draft.CutPolicy,
                _draft.Waypoints));
            CancelAllModes();
            RefreshToolbar();
            SelectShipment(id);
            ShowNotice("Shipment update ordered.", ConfirmColor, 2.0);
        }
        else
        {
            Submit(Commands.CreateShipment(
                _localFaction, _draft.Source, _draft.DestinationBuildingId, _draft.Wagons,
                _draft.Priority, _draft.CutPolicy, _draft.Waypoints));
            string created = $"Shipment ordered · {_draft.Wagons} wagon{(_draft.Wagons == 1 ? "" : "s")}";
            CancelAllModes();
            RefreshToolbar();
            ShowNotice(created, ConfirmColor, 2.2);
        }

        RefreshTopBar();
        RefreshToolbar();
        RefreshAlert();
        RefreshHoverPanel();
        RefreshSelectionPanel();
    }

    private static string ShipmentRejectionText(ShipmentRejection rejection) => rejection switch
    {
        ShipmentRejection.None => "Ready.",
        ShipmentRejection.UnknownSource => "Pick a valid source.",
        ShipmentRejection.UnknownDestination => "Pick a valid destination.",
        ShipmentRejection.WrongOwner => "That endpoint belongs to the other side.",
        ShipmentRejection.SourceNotUsable => "The source must be a completed town or warehouse.",
        ShipmentRejection.DestinationNotUsable =>
            "Farms and lumber camps ship to a town or warehouse; town/warehouse shipments go to a town, warehouse, depot or camp.",
        ShipmentRejection.SameEndpoint => "Source and destination must differ.",
        ShipmentRejection.InvalidWaypoint => "A waypoint is outside the map.",
        ShipmentRejection.NoPath => "No path through those waypoints.",
        ShipmentRejection.InvalidWagons => "A shipment needs 1\u20133 wagons.",
        ShipmentRejection.NotEnoughWagons => "Not enough free wagons in the pool.",
        ShipmentRejection.NotFound => "Shipment not found.",
        _ => "Cannot create that shipment.",
    };
}
