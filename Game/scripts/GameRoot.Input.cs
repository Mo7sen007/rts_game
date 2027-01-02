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
    // ------------------------------------------------------------- input

    public override void _UnhandledInput(InputEvent @event)
    {
        if (_projection is null || _sim is null || _hud is null || _clock is null) return;

        if (@event is InputEventKey key && key.Pressed && !key.Echo)
        {
            switch (key.Keycode)
            {
                case Key.Escape:
                    if (IsAnyModal)
                        CancelActiveModal();
                    else if (_hud.HelpVisible)
                        _hud.SetHelpVisible(false);
                    else
                        SetSelection(new HashSet<int>());
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.Space:
                    TogglePause();
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.H:
                    _hud.ToggleHelp();
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.F3:
                    _hud.ToggleDebug();
                    RefreshDebugText();
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.F6:
                    ToggleAutoSlow();
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.F7:
                    ToggleRangeRings();
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.F8:
                    SaveReplayNow();
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.F9:
                    if (_netClient is not null)
                    {
                        _netClient.SendSurrender();
                        ShowNotice("Surrender sent.", NoticeColor, 2.0);
                    }
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.Tab:
                    ToggleSupplyFields();
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.Minus:
                case Key.KpSubtract:
                    StepSpeed(-1);
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.Equal:
                case Key.Plus:
                case Key.KpAdd:
                    StepSpeed(1);
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.B:
                    ToggleBuildMode();
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.Key1:
                    OnToolbarSelected(0);
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.Key2:
                    OnToolbarSelected(1);
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.Key3:
                    OnToolbarSelected(2);
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.Key4:
                    OnToolbarSelected(3);
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.Key5:
                    OnToolbarSelected(4);
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.Key6:
                    OnToolbarSelected(5);
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.Key7:
                    OnToolbarSelected(6);
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.Key8:
                    OnToolbarSelected(7);
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.Key9:
                    OnToolbarSelected(8);
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.U:
                    TryUpgradeHoveredBuilding();
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.R:
                    OrderRetreat();
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.C:
                    OrderCombine();
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.V:
                    OrderSplit();
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.X:
                    OrderDestroyRoad();
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.Home:
                    FitCameraToMap();
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.G:
                    JumpToLatestAlert();
                    GetViewport().SetInputAsHandled();
                    return;

                case Key.Enter:
                case Key.KpEnter:
                    if (_draft is not null)
                    {
                        OnDraftAction("confirm");
                        GetViewport().SetInputAsHandled();
                        return;
                    }
                    break;
            }
        }

        if (@event is InputEventMouseButton mouseButton)
        {
            if (mouseButton.ButtonIndex == MouseButton.Middle)
            {
                _middlePanning = mouseButton.Pressed;
                GetViewport().SetInputAsHandled();
                return;
            }

            if (mouseButton.ButtonIndex == MouseButton.Left)
            {
                if (mouseButton.Pressed)
                    HandleLeftPress(mouseButton.ShiftPressed);
                else
                    HandleLeftRelease();
                GetViewport().SetInputAsHandled();
                return;
            }

            if (mouseButton.ButtonIndex == MouseButton.Right && mouseButton.Pressed)
            {
                HandleRightPress(mouseButton.CtrlPressed);
                GetViewport().SetInputAsHandled();
                return;
            }

            if (!mouseButton.Pressed) return;

            if (mouseButton.ButtonIndex == MouseButton.WheelUp)
            {
                ZoomAtMouse(1.12f);
                GetViewport().SetInputAsHandled();
            }
            else if (mouseButton.ButtonIndex == MouseButton.WheelDown)
            {
                ZoomAtMouse(1f / 1.12f);
                GetViewport().SetInputAsHandled();
            }
        }
        else if (@event is InputEventMouseMotion mouseMotion)
        {
            if (_middlePanning)
            {
                _projection.PanScreenDrag(mouseMotion.Position - mouseMotion.Relative, mouseMotion.Position);
                GetViewport().SetInputAsHandled();
            }
            else if (_roadMode && _roadDragging)
            {
                UpdateRoadDrag();
                GetViewport().SetInputAsHandled();
            }
            else if (_draft is { DraggingWaypoint: true })
            {
                UpdateWaypointDrag();
                GetViewport().SetInputAsHandled();
            }
            else if (_leftDown)
            {
                UpdateLeftDrag();
                GetViewport().SetInputAsHandled();
            }
        }
    }

    private void HandleLeftPress(bool shift)
    {
        if (IsPointerOverHud()) return;

        if (_rallyMode)
        {
            PlaceRallyPointAtMouse();
            return;
        }
        if (_extractorDef is not null)
        {
            PlaceExtractorAtMouse(shift);
            return;
        }
        if (_dropMode)
        {
            if (_dropSourceId == 0)
                TryPickDropSource();
            else
                PlaceDropRequestAtMouse(shift);
            return;
        }
        if (_buildDef is not null)
        {
            PlaceBuildingAtMouse(shift);
            return;
        }
        if (_roadMode)
        {
            BeginRoadDrag(shift);
            return;
        }
        if (_draft is not null)
        {
            if (_draft.Phase == DraftPhase.PickSource)
                TryPickDraftSource();
            else if (_draft.Phase == DraftPhase.PickDestination)
                TryPickDraftDestination();
            else
                BeginDraftWaypointDrag();
            return;
        }
        BeginLeftDrag(shift);
    }

    private void HandleLeftRelease()
    {
        if (_roadMode && _roadDragging)
        {
            EndRoadDrag();
            return;
        }
        if (_draft is { DraggingWaypoint: true })
        {
            EndWaypointDrag();
            return;
        }
        if (_leftDown)
            EndLeftDrag();
    }

    private void HandleRightPress(bool attackMove)
    {
        if (_sim is null) return;

        if (_roadMode)
        {
            CancelActiveModal();
            ShowNotice("Road tool closed.", ConfirmColor, 1.2);
            return;
        }

        if (_draft is not null)
        {
            if (_draft.Phase == DraftPhase.Drafting && _draft.Waypoints.Count > 0)
            {
                _draft.Waypoints.RemoveAt(_draft.Waypoints.Count - 1);
                _draft.ActiveWaypointHex = null;
                RefreshDraftPreview();
                ShowNotice("Waypoint removed.", ConfirmColor, 1.2);
            }
            else
            {
                CancelActiveModal();
            }
            return;
        }

        if (_rallyMode)
        {
            CancelActiveModal();
            return;
        }

        if (IsPlacementMode)
        {
            CancelActiveModal();
            ShowNotice("Placement cancelled.", ConfirmColor, 1.2);
            return;
        }

        IssueMoveOrder(attackMove);
    }

    private bool IsPointerOverHud() =>
        _hud?.IsPointerOverHud(GetViewport().GetMousePosition()) == true;

    // ------------------------------------------------------------- selection

    private void BeginLeftDrag(bool additive)
    {
        if (IsPointerOverHud()) return;

        _leftDown = true;
        _boxSelecting = false;
        _dragAdditive = additive;
        _dragStartScreen = GetViewport().GetMousePosition();
        _dragCurrentScreen = _dragStartScreen;
        _selectionBox?.HideRect();
    }

    private void UpdateLeftDrag()
    {
        _dragCurrentScreen = GetViewport().GetMousePosition();

        if (!_boxSelecting &&
            _dragStartScreen.DistanceTo(_dragCurrentScreen) > DragThreshold)
            _boxSelecting = true;

        if (_boxSelecting)
            _selectionBox?.ShowRect(RectFromPoints(_dragStartScreen, _dragCurrentScreen));
    }

    private void EndLeftDrag()
    {
        if (!_leftDown) return;
        _leftDown = false;

        if (!_boxSelecting &&
            _dragStartScreen.DistanceTo(GetViewport().GetMousePosition()) > DragThreshold)
        {
            _dragCurrentScreen = GetViewport().GetMousePosition();
            _boxSelecting = true;
        }

        if (_boxSelecting)
        {
            _boxSelecting = false;
            _selectionBox?.HideRect();
            CompleteBoxSelection(RectFromPoints(_dragStartScreen, _dragCurrentScreen));
        }
        else
        {
            HandleClickSelection(_dragAdditive);
        }
    }

    private void CompleteBoxSelection(Rect2 screenRect)
    {
        if (_sim is null || _squadView is null) return;

        var picked = _dragAdditive
            ? new HashSet<int>(_selectedIds)
            : new HashSet<int>();

        foreach (Squad squad in _sim.Squads)
        {
            if (squad.Owner != _localFaction || !squad.IsAlive) continue;
            Vector2 screen = _squadView.VisualWorldPosition(squad);
            if (screenRect.HasPoint(screen)) picked.Add(squad.Id);
        }

        SetSelection(picked);
    }

    private void HandleClickSelection(bool additive)
    {
        if (_sim is null || _projection is null || _squadView is null) return;

        Vector2 mouse = GetViewport().GetMousePosition();

        // Pick between a building and a squad by distance relative to each
        // token's own hit size, so a squad standing on a building hex stays
        // clickable without making the building unclickable.
        Building? pickedBuilding = null;
        float bestBuilding = float.MaxValue;
        foreach (Building building in _sim.Buildings)
        {
            float score = BuildingView.PickScore(_projection, building, mouse);
            if (score <= 1f && score < bestBuilding)
            {
                bestBuilding = score;
                pickedBuilding = building;
            }
        }

        Squad? pickedSquad = null;
        float bestSquad = float.MaxValue;
        const float squadPickRadius = 21f;
        foreach (Squad squad in _sim.Squads)
        {
            if (squad.Owner != _localFaction || !squad.IsAlive) continue;
            float score = _squadView.VisualWorldPosition(squad).DistanceTo(mouse) / squadPickRadius;
            if (score <= 1f && score < bestSquad)
            {
                bestSquad = score;
                pickedSquad = squad;
            }
        }

        if (OS.GetEnvironment("BP_DEBUG_INPUT") == "1")
        {
            GD.Print($"Input: click screen={mouse} " +
                     $"squad={pickedSquad?.Name ?? "none"} " +
                     $"building={pickedBuilding?.Def.Name ?? "none"}");
        }

        bool squadWins = pickedSquad is not null &&
                         (pickedBuilding is null || bestSquad <= bestBuilding);
        if (!squadWins)
        {
            if (pickedBuilding is not null)
            {
                SelectBuilding(pickedBuilding.Id);
                return;
            }

            int pickedShipment = PickShipmentAt(mouse);
            if (pickedShipment > 0)
            {
                SelectShipment(pickedShipment);
                return;
            }

            if (!additive)
                SetSelection(new HashSet<int>());
            return;
        }

        var next = additive
            ? new HashSet<int>(_selectedIds)
            : new HashSet<int>();

        // Clicking a merged stack selects every squad on that hex.
        var stackIds = new HashSet<int>();
        foreach (Squad other in _sim.Squads)
        {
            if (!other.IsAlive || other.Owner != pickedSquad!.Owner) continue;
            if (other.Position != pickedSquad.Position) continue;
            stackIds.Add(other.Id);
        }
        stackIds.Add(pickedSquad!.Id);

        if (additive && stackIds.All(next.Contains))
        {
            foreach (int id in stackIds) next.Remove(id);
        }
        else
        {
            foreach (int id in stackIds) next.Add(id);
        }

        SetSelection(next);
    }

    private int PickShipmentAt(Vector2 mouse)
    {
        if (_sim is null || _projection is null) return 0;

        int bestId = 0;
        float bestDistance = 11f;
        foreach (Shipment shipment in _sim.Shipments.OrderBy(s => s.Id))
        {
            if (shipment.Path.Count == 0) continue;
            Vector2 previous = _projection.HexToScreen(shipment.SourcePosition, ShipmentView.RouteLift);
            foreach (Hex hex in shipment.Path)
            {
                Vector2 current = _projection.HexToScreen(hex, ShipmentView.RouteLift);
                float distance = DistanceToSegment(mouse, previous, current);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    bestId = shipment.Id;
                }
                previous = current;
            }
        }
        return bestId;
    }

    private static float DistanceToSegment(Vector2 point, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float lengthSq = ab.LengthSquared();
        if (lengthSq <= 0.0001f) return point.DistanceTo(a);
        float t = Mathf.Clamp((point - a).Dot(ab) / lengthSq, 0f, 1f);
        return point.DistanceTo(a + ab * t);
    }

    /// <summary>Enemy building under the cursor, for right-click siege orders.</summary>
    private Building? PickEnemyBuildingAt(Vector2 screen)
    {
        if (_sim is null || _projection is null) return null;

        Building? best = null;
        float bestScore = 1f;
        foreach (Building building in _sim.Buildings)
        {
            if (building.Owner != _enemyFaction || !building.IsComplete) continue;
            float score = BuildingView.PickScore(_projection, building, screen);
            if (score <= 1f && score < bestScore)
            {
                bestScore = score;
                best = building;
            }
        }
        return best;
    }

    /// <summary>Enemy extractor (farm / logging post / iron mine) under the cursor, for capture orders.</summary>
    private Extractor? PickEnemyExtractorAt(Vector2 screen)
    {
        if (_sim is null || _projection is null) return null;

        Extractor? best = null;
        float bestScore = 1f;
        foreach (Extractor extractor in _sim.Extractors)
        {
            if (extractor.Owner == _localFaction || !extractor.IsComplete) continue;
            float score = LogisticsView.PickScore(_projection, extractor, screen);
            if (score <= 1f && score < bestScore)
            {
                bestScore = score;
                best = extractor;
            }
        }
        return best;
    }

    /// <summary>Enemy squad token under the cursor, for right-click focus orders.</summary>
    private Squad? PickEnemySquadAt(Vector2 screen) => PickSquadAt(screen, _enemyFaction);

    /// <summary>Squad token under the cursor, optionally restricted to one faction.</summary>
    private Squad? PickSquadAt(Vector2 screen, Faction? owner = null)
    {
        if (_sim is null || _squadView is null) return null;

        Squad? best = null;
        float bestDistance = 30f;
        foreach (Squad squad in _sim.Squads)
        {
            if (!squad.IsAlive) continue;
            if (owner is { } faction && squad.Owner != faction) continue;
            float distance = _squadView.VisualWorldPosition(squad).DistanceTo(screen);
            if (distance < bestDistance ||
                (Mathf.IsEqualApprox(distance, bestDistance) &&
                 (best is null || squad.Id < best.Id)))
            {
                bestDistance = distance;
                best = squad;
            }
        }
        return best;
    }

    private void OrderRetreat()
    {
        if (_sim is null) return;

        if (_selectedIds.Count == 0)
        {
            ShowNotice("Select a squad first.", NoticeColor, 1.6);
            return;
        }

        GameCommand command = Commands.Retreat(_localFaction, _selectedIds);
        int issued = _sim.PreviewAcceptedCount(command);
        if (issued == 0)
        {
            ShowNotice("No squad could retreat.", NoticeColor, 1.8);
            return;
        }

        Submit(command);
        ShowNotice(
            issued == 1 ? "Squad retreating." : $"{issued} squads retreating.",
            ConfirmColor,
            1.6);
        RefreshSelectionPanel();
    }

    private void OrderCombine()
    {
        if (_sim is null) return;

        if (_selectedIds.Count < 2)
        {
            ShowNotice("Select at least two squads to combine.", NoticeColor, 1.6);
            return;
        }

        GameCommand command = Commands.CombineSquads(_localFaction, _selectedIds);
        int accepted = _sim.PreviewAcceptedCount(command);
        if (accepted == 0)
        {
            ShowNotice("Those squads are already combined here.", NoticeColor, 1.8);
            return;
        }

        Submit(command);
        ShowNotice($"Combined {accepted} squads into one group.", ConfirmColor, 1.6);
        _squadView?.QueueRedraw();
        RefreshSelectionPanel();
    }

    private void OrderSplit()
    {
        if (_sim is null) return;

        if (_selectedIds.Count == 0)
        {
            ShowNotice("Select a combined group first.", NoticeColor, 1.6);
            return;
        }

        GameCommand command = Commands.SplitSquads(_localFaction, _selectedIds);
        int accepted = _sim.PreviewAcceptedCount(command);
        if (accepted == 0)
        {
            ShowNotice("Selected squads are not combined.", NoticeColor, 1.6);
            return;
        }

        Submit(command);
        ShowNotice($"Split {accepted} squads.", ConfirmColor, 1.6);
        _squadView?.QueueRedraw();
        RefreshSelectionPanel();
    }

    private void OrderDestroyRoad()
    {
        if (_sim is null) return;

        HexEdge? hovered = _hoveredRoadEdge
            ?? NearestRoadEdge(GetViewport().GetMousePosition());
        if (hovered is not { } edge)
        {
            ShowNotice("Hover a road segment to destroy it.", NoticeColor, 1.8);
            return;
        }

        RoadSegment? segment = _sim.Roads.SegmentAt(edge);
        if (segment is null || segment.State != RoadSegmentState.Active)
        {
            ShowNotice("Only an active, player-built road can be destroyed.", NoticeColor, 1.8);
            return;
        }

        if (_selectedIds.Count == 0)
        {
            ShowNotice("Select a squad standing on the road first.", NoticeColor, 1.8);
            return;
        }

        bool holdEdge = false;
        foreach (int id in _selectedIds)
        {
            Squad? squad = _sim.GetSquad(id);
            if (squad is null || !squad.IsAlive) continue;
            if (squad.Position == edge.A || squad.Position == edge.B)
            {
                holdEdge = true;
                break;
            }
        }
        if (!holdEdge)
        {
            ShowNotice("Move a selected squad onto that road first.", NoticeColor, 1.8);
            return;
        }

        GameCommand command = Commands.DestroyRoad(_localFaction, edge);
        if (_sim.PreviewAcceptedCount(command) == 0)
        {
            ShowNotice("That road cannot be destroyed.", NoticeColor, 1.8);
            return;
        }

        Submit(command);
        ShowNotice("Road demolition ordered.", ConfirmColor, 1.6);
        RefreshHoverPanel();
    }

    private void SelectBuilding(int buildingId)
    {        _selectedBuildingId = buildingId;
        _selectedShipmentId = 0;
        _shipmentView?.SetSelectedShipment(0);
        _selectedIds.Clear();
        _squadView?.SetSelected(_selectedIds);
        RefreshSelectionPanel();
    }

    private void SelectShipment(int shipmentId)
    {
        _selectedShipmentId = shipmentId;
        _selectedBuildingId = 0;
        _selectedIds.Clear();
        _squadView?.SetSelected(_selectedIds);
        _shipmentView?.SetSelectedShipment(shipmentId);
        RefreshSelectionPanel();
    }

    private void IssueMoveOrder(bool attackMove)
    {
        if (_sim is null || _projection is null) return;
        if (IsPointerOverHud()) return;

        Hex target = _projection.ScreenToHex(GetViewport().GetMousePosition());
        if (!_sim.Map.Contains(target)) return;

        if (_selectedIds.Count == 0)
        {
            ShowNotice("Select a squad first.", NoticeColor, 1.8);
            return;
        }

        if (_selectedIds.All(id =>
            {
                Squad? selected = _sim.GetSquad(id);
                return selected is null || selected.IsRouting || selected.IsRetreating;
            }))
        {
            ShowNotice("Retreating squads cannot be controlled until they arrive.", NoticeColor, 2.0);
            return;
        }

        Squad? focus = PickEnemySquadAt(GetViewport().GetMousePosition());
        if (focus is not null)
        {
            GameCommand focusCommand = Commands.FocusSquad(_localFaction, _selectedIds, focus.Id);
            int focusAccepted = _sim.PreviewAcceptedCount(focusCommand);
            if (focusAccepted == 0)
            {
                ShowNotice("No squad accepted the focus order.", NoticeColor, 1.8);
                return;
            }
            Submit(focusCommand);
            string focusNoun = focusAccepted == 1 ? "squad" : "squads";
            ShowNotice($"Focusing {focus.Name} · {focusAccepted} {focusNoun}.", ConfirmColor, 1.5);
            RefreshSelectionPanel();
            return;
        }

        Building? buildingTarget = PickEnemyBuildingAt(GetViewport().GetMousePosition());
        if (buildingTarget is not null)
        {
            if (attackMove)
            {
                // Ctrl + right-click keeps the old siege/destroy order.
                GameCommand siegeCommand = Commands.AttackBuilding(
                    _localFaction, _selectedIds, buildingTarget.Id);
                int siegeAccepted = _sim.PreviewAcceptedCount(siegeCommand);
                if (siegeAccepted == 0)
                {
                    ShowNotice("No squad accepted the attack order.", NoticeColor, 1.8);
                    return;
                }
                Submit(siegeCommand);
                string siegeNoun = siegeAccepted == 1 ? "squad" : "squads";
                ShowNotice($"Attacking {buildingTarget.Def.Name} · {siegeAccepted} {siegeNoun}.",
                    ConfirmColor, 1.5);
                RefreshSelectionPanel();
                return;
            }

            // Plain right-click occupies the building hex for capture.
            GameCommand captureCommand = Commands.GroupMove(
                _localFaction, _selectedIds, buildingTarget.Position, SquadMoveMode.AttackMove);
            int captureAccepted = _sim.PreviewAcceptedCount(captureCommand);
            if (captureAccepted == 0)
            {
                ShowNotice("No squad could move onto that building.", NoticeColor, 1.8);
                return;
            }
            Submit(captureCommand);
            string captureNoun = captureAccepted == 1 ? "squad" : "squads";
            ShowNotice($"Capture order · {captureAccepted} {captureNoun} moving onto " +
                       $"{buildingTarget.Def.Name}. Hold the hex for 60 s.", ConfirmColor, 1.8);
            RefreshSelectionPanel();
            return;
        }

        Extractor? extractorTarget = PickEnemyExtractorAt(GetViewport().GetMousePosition());
        if (extractorTarget is not null)
        {
            // Extractors have no HP/siege mode: plain and Ctrl+right-click both
            // send the capture occupation order (instead of a plain ground move).
            GameCommand captureCommand = Commands.GroupMove(
                _localFaction, _selectedIds, extractorTarget.Position, SquadMoveMode.AttackMove);
            int captureAccepted = _sim.PreviewAcceptedCount(captureCommand);
            if (captureAccepted == 0)
            {
                ShowNotice("No squad could move onto that extractor.", NoticeColor, 1.8);
                return;
            }
            Submit(captureCommand);
            string captureNoun = captureAccepted == 1 ? "squad" : "squads";
            string captureName = extractorTarget.Def.Resource == ResourceType.Timber
                ? "Logging post"
                : extractorTarget.Def.Name;
            double captureSeconds = _sim.Balance.Ai.CaptureTicks / (double)_sim.Balance.TicksPerSecond;
            ShowNotice($"Capture order · {captureAccepted} {captureNoun} moving onto " +
                       $"{captureName}. Hold the hex for {captureSeconds:0}s.", ConfirmColor, 1.8);
            RefreshSelectionPanel();
            return;
        }

        SquadMoveMode mode = attackMove ? SquadMoveMode.AttackMove : SquadMoveMode.Move;
        GameCommand command = Commands.GroupMove(_localFaction, _selectedIds, target, mode);
        int accepted = _sim.PreviewAcceptedCount(command);
        if (accepted == 0)
        {
            ShowNotice("No squad accepted the order.", NoticeColor, 1.8);
            return;
        }
        Submit(command);
        _squadView?.QueueRedraw();
        string noun = accepted == 1 ? "squad" : "squads";
        string order = attackMove ? "Attack-move" : "Move (hold fire)";
        ShowNotice($"{order} order sent · {accepted} {noun}", ConfirmColor, 1.4);
        RefreshSelectionPanel();
    }

    private void SetSelection(HashSet<int> ids)
    {
        _selectedIds.Clear();
        foreach (int id in ids) _selectedIds.Add(id);
        _selectedBuildingId = 0;
        _selectedShipmentId = 0;
        _shipmentView?.SetSelectedShipment(0);

        _squadView?.SetSelected(_selectedIds);
        RefreshSelectionPanel();
    }

    private void RefreshSelectionPanel()
    {
        if (_hud is null || _sim is null) return;

        if (_draft is not null)
        {
            _hud.SetSelection(string.Empty, string.Empty);
            _hud.HideShipmentCard();
            return;
        }

        if (_selectedShipmentId > 0)
        {
            Shipment? shipment = _sim.GetShipment(_selectedShipmentId);
            if (shipment is not null)
            {
                _hud.SetSelection(string.Empty, string.Empty);
                _hud.SetShipmentCard(BuildShipmentCard(shipment));
                return;
            }
            _selectedShipmentId = 0;
            _shipmentView?.SetSelectedShipment(0);
        }
        _hud.HideShipmentCard();

        if (_selectedBuildingId > 0)
        {
            Building? building = _sim.GetBuilding(_selectedBuildingId);
            if (building is not null)
            {
                if (building.Owner == _localFaction && building.Def.IsSettlement)
                {
                    _hud.SetTownCard(BuildTownCard(building));
                    return;
                }

                _hud.HideTownCard();
                _hud.SetBuildingCard(BuildBuildingCard(building));
                return;
            }
            _selectedBuildingId = 0;
        }
        _hud.HideTownCard();

        List<Squad> selected = _selectedIds
            .OrderBy(id => id)
            .Select(id => _sim.GetSquad(id))
            .Where(squad => squad is not null && squad.IsAlive)
            .Select(squad => squad!)
            .ToList();

        if (selected.Count == 0)
        {
            _hud.SetSelection(string.Empty, string.Empty);
            return;
        }

        if (selected.Count == 1)
        {
            Squad squad = selected[0];
            _hud.SetSelection(
                squad.Name.ToUpperInvariant(),
                SquadCardLine(squad, includeName: false));
            _hud.SetRetreatAvailable(!squad.IsRouting && !squad.IsRetreating);
            return;
        }

        IEnumerable<string> lines = selected.Select(squad => SquadCardLine(squad, includeName: true));
        _hud.SetSelection(
            $"{selected.Count} SQUADS",
            string.Join("\n", lines));
        _hud.SetRetreatAvailable(selected.Any(squad => !squad.IsRouting && !squad.IsRetreating));
    }

    private ShipmentCardModel BuildShipmentCard(Shipment shipment)
    {
        bool editable = shipment.Owner == _localFaction;
        string title = editable ? "YOUR SHIPMENT" : "ENEMY SHIPMENT";
        string wagonWord = shipment.WagonCount == 1 ? "wagon" : "wagons";
        string route = $"{shipment.SourceLabel} \u2192 {shipment.DestinationLabel}  ·  " +
                       $"{ResourceLabel(shipment.CargoType)}  ·  {shipment.WagonCount} {wagonWord}";
        if (shipment.RespawningWagons > 0)
            route += $"  ·  {shipment.RespawningWagons} replacing";

        (string status, Color color) = shipment.Warning switch
        {
            ShipmentWarning.None => ("Running", TokenArt.Good),
            ShipmentWarning.Paused => ("Paused \u2014 wagons hold; destination is not linked", NoticeColor),
            ShipmentWarning.BlockedCut => ("BLOCKED \u2014 road cut, waiting for repair", TokenArt.Danger),
            ShipmentWarning.BlockedNoPath => ("BLOCKED \u2014 no detour available", TokenArt.Danger),
            ShipmentWarning.SourceEmpty => ("STARVED \u2014 source has nothing to load", TokenArt.Warning),
            ShipmentWarning.DestinationFull => ("Destination is full \u2014 wagons wait at the source", TokenArt.Warning),
            ShipmentWarning.DestinationNearlyFull =>
                ("Running \u2014 destination nearly full, partial loads", TokenArt.Good),
            _ => ("Running", TokenArt.Good),
        };
        if (shipment.Warning == ShipmentWarning.None && shipment.RespawningWagons > 0 && shipment.WagonsAlive == 0)
            status = "All wagons lost \u2014 replacements on the way";

        int maxWagons = _sim!.Balance.Routes.MaxWagonsPerRoute;
        int minWagons = Math.Max(1, _sim.Balance.Routes.MinWagonsPerRoute);
        bool canDecrease = editable && shipment.WagonCount > minWagons;
        bool canIncrease = editable && shipment.WagonCount < maxWagons && _sim.FreeWagons(shipment.Owner) > 0;

        return new ShipmentCardModel(
            title,
            shipment.Name,
            route,
            status,
            color,
            editable,
            shipment.WagonCount,
            canDecrease,
            canIncrease,
            $"Priority: {shipment.Priority}",
            shipment.CutPolicy == CutPolicy.Detour ? "If road cut: Detour" : "If road cut: Wait",
            shipment.IsPaused ? "Resume" : "Pause");
    }

    private void OnShipmentAction(string action)
    {
        if (_sim is null || _hud is null || _selectedShipmentId == 0 || _draft is not null) return;

        Shipment? shipment = _sim.GetShipment(_selectedShipmentId);
        if (shipment is null || shipment.Owner != _localFaction) return;

        switch (action)
        {
            case "wagons-":
                if (shipment.WagonCount > 1)
                {
                    Submit(Commands.UpdateShipment(_localFaction, shipment.Id,
                        shipment.WagonCount - 1, shipment.Priority, shipment.CutPolicy,
                        shipment.Waypoints));
                }
                break;

            case "wagons+":
                Submit(Commands.UpdateShipment(_localFaction, shipment.Id,
                    shipment.WagonCount + 1, shipment.Priority, shipment.CutPolicy,
                    shipment.Waypoints));
                break;

            case "priority":
            {
                ShipmentPriority next = shipment.Priority switch
                {
                    ShipmentPriority.Low => ShipmentPriority.Normal,
                    ShipmentPriority.Normal => ShipmentPriority.High,
                    _ => ShipmentPriority.Low,
                };
                Submit(Commands.UpdateShipment(_localFaction, shipment.Id,
                    shipment.WagonCount, next, shipment.CutPolicy, shipment.Waypoints));
                break;
            }

            case "policy":
            {
                CutPolicy next = shipment.CutPolicy == CutPolicy.Detour ? CutPolicy.Wait : CutPolicy.Detour;
                Submit(Commands.UpdateShipment(_localFaction, shipment.Id,
                    shipment.WagonCount, shipment.Priority, next, shipment.Waypoints));
                break;
            }

            case "pause":
                Submit(Commands.PauseShipment(_localFaction, shipment.Id, !shipment.IsPaused));
                break;

            case "edit":
                BeginEditShipment(shipment);
                return;

            case "delete":
                Submit(Commands.DeleteShipment(_localFaction, shipment.Id));
                _selectedShipmentId = 0;
                _shipmentView?.SetSelectedShipment(0);
                ShowNotice("Shipment delete ordered — wagons return when applied.", ConfirmColor, 2.0);
                break;
        }

        RefreshTopBar();
        RefreshToolbar();
        RefreshAlert();
        RefreshSelectionPanel();
    }

    private BuildingCardModel BuildBuildingCard(Building building)
    {
        Balance bal = _sim!.Balance;
        string owner = building.Owner == _localFaction ? "YOUR"
            : building.Owner == _enemyFaction ? "ENEMY" : "NEUTRAL";
        string title = $"{owner} {building.Def.Name.ToUpperInvariant()}";
        bool complete = building.IsComplete;
        string link;
        if (complete)
        {
            if (building.Def.IsSettlement) link = "linked";
            else if (building.Def.Key == "drop_point") link = "one-off drop";
            else if (building.IsLinked) link = "linked";
            else if (building.HasIncomingRoute) link = "incoming shipment blocked or paused";
            else link = "needs route";
        }
        else
        {
            link = "not built yet";
        }

        string subtitle = complete
            ? $"HP {building.Health} / {building.MaxHealth}  ·  Food {building.FoodStock} / {building.Def.FoodStock}  ·  {link}"
            : $"Under construction (invulnerable)  ·  starts empty  ·  {link}";
        float stockFraction = complete && building.Def.FoodStock > 0
            ? Mathf.Clamp((float)building.FoodStock / building.Def.FoodStock, 0f, 1f)
            : 0f;

        string? progressLabel = null;
        float progressFraction = 0f;
        Color progressColor = TokenArt.Warning;

        if (!complete)
        {
            float progress = ConstructionProgress(building);
            double seconds = building.ConstructionRemainingTicks / (double)bal.TicksPerSecond;
            progressLabel = $"Construction  {Mathf.RoundToInt(progress * 100f)}%  ·  {seconds:0.0}s left";
            progressFraction = progress;
            progressColor = TokenArt.Warning;
        }
        else if (building.IsUpgrading && building.UpgradeToDef is not null)
        {
            double seconds = building.UpgradeRemainingTicks / (double)bal.TicksPerSecond;
            progressLabel = $"Upgrading to {building.UpgradeToDef.Name}  ·  " +
                            $"{Mathf.RoundToInt((float)building.UpgradeProgress * 100f)}%  ·  {seconds:0.0}s left";
            progressFraction = (float)building.UpgradeProgress;
            progressColor = TokenArt.Gold;
        }

        var notes = new List<string>();
        if (building.Def.Key == "drop_point")
        {
            int campCost = bal.Buildings.TryGetValue("camp", out BuildingDef? campDef) ? campDef.TimberCost : 15;
            notes.Add($"Local timber {building.TimberStock} / {campCost} for a camp");
            if (complete)
            {
                if (building.IsUpgrading)
                {
                    notes.Add("Squad building camp  ·  pauses if the squad leaves");
                }
                else
                {
                    DropWagon? waiting = _sim.DropWagons.FirstOrDefault(d =>
                        d.Phase == DropWagonPhase.Waiting && d.DropPointBuildingId == building.Id);
                    if (waiting is not null)
                        notes.Add($"Drop wagon waiting for a squad  ·  {FormatTicks(waiting.WaitTicksRemaining)} left");

                    if (building.TimberStock >= campCost)
                        notes.Add("Move a friendly squad within 1 hex to build a Camp");
                    else
                        notes.Add("Needs local timber and a nearby squad to become a Camp");
                }
            }
        }
        else if (building.Def.Key == "camp" && complete && !building.IsUpgrading)
        {
            notes.Add("Feeds nearby squads within 1 hex");
        }
        else if (building.Def.Key == "siege_workshop")
        {
            notes.Add("Unlocks catapult recruiting at your capital or towns");
        }
        else if (complete && building.Def.Key is "warehouse" or "depot" or "camp" && !building.HasIncomingRoute)
        {
            notes.Add("Create a shipment from a town or warehouse to link this field");
        }

        string? actionText = null;
        bool actionEnabled = false;
        string? actionReason = null;
        if (building.Owner == _localFaction)
        {
            UpgradePreview? preview = _sim.PreviewUpgrade(building.Id, _localFaction);
            if (preview is not null)
            {
                actionText = $"Upgrade to {preview.Target.Name}  ·  {preview.TimberCost} timber  ·  {FormatTicks(preview.Ticks)}";
                actionEnabled = preview.Legal;
                if (!preview.Legal)
                    actionReason = UpgradeRejectionText(preview.Rejection, preview.Target);
            }
        }

        return new BuildingCardModel(
            title,
            subtitle,
            stockFraction,
            progressLabel,
            progressFraction,
            progressColor,
            string.Join("\n", notes),
            actionText,
            actionEnabled,
            actionReason);
    }

    private static float ConstructionProgress(Building building)
    {
        if (building.Def.BuildTicks <= 0) return 1f;
        return 1f - (float)building.ConstructionRemainingTicks / building.Def.BuildTicks;
    }
}
