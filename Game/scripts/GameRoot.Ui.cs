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
    // ------------------------------------------------------------ recruiting UI

    private TownCardModel BuildTownCard(Building town)
    {
        Balance balance = _sim!.Balance;
        int count = _sim.SquadCount(_localFaction);
        int limit = _sim.SquadLimit(_localFaction);
        int secondsPerSquad = balance.Recruit.TicksPerSquad / balance.TicksPerSecond;

        string link = town.IsComplete ? "linked" : "not built yet";
        string subtitle =
            $"HP {town.Health}/{town.MaxHealth}  ·  Food {town.FoodStock}/{town.Def.FoodStock}  ·  {link}";

        string army =
            $"Army {count}/{limit}  ·  {_sim.QueuedSquads(_localFaction)} in training";

        var buttons = new List<RecruitButtonModel>();
        foreach (SquadType type in new[]
                 {
                     SquadType.Pikeman, SquadType.Cavalry,
                     SquadType.Archer, SquadType.Catapult,
                 })
        {
            SquadTypeDef def = balance.SquadTypes[type];
            RecruitPreview? preview = _sim.PreviewRecruit(town.Id, type, _localFaction);
            bool enabled = preview?.Legal == true;
            string reason = preview is null
                ? "Unavailable"
                : RecruitRejectionText(preview.Rejection, def, town);
            buttons.Add(new RecruitButtonModel(
                type,
                $"{def.Name}  ·  {def.FoodCost}f + {def.TimberCost}t" +
                (def.IronCost > 0 ? $" + {def.IronCost}i" : string.Empty) +
                $"  ·  {secondsPerSquad}s",
                enabled,
                reason));
        }

        string? progressLabel = null;
        float progress = 0f;
        RecruitOrder? current = town.CurrentRecruit;
        if (current is not null)
        {
            if (current.ReadyToDeploy)
            {
                progressLabel = $"{current.Name} ready · waiting for a free hex";
                progress = 1f;
            }
            else
            {
                int total = Math.Max(1, current.TotalTicks);
                double seconds = current.TicksRemaining / (double)balance.TicksPerSecond;
                progressLabel =
                    $"Training {current.Name}  ·  {Mathf.RoundToInt(100f * (1f - (float)current.TicksRemaining / total))}%  ·  {seconds:0.0}s left";
                progress = 1f - (float)current.TicksRemaining / total;
            }
        }

        var queued = town.RecruitQueue.Skip(1).Select(order => order.Name).ToList();
        string queue = queued.Count > 0
            ? "Queue: " + string.Join(", ", queued)
            : "Queue empty.";

        string rally = town.RallyPoint is { } rallyHex
            ? $"Rally: {(rallyHex.ToOddROffset().Col, rallyHex.ToOddROffset().Row)}"
            : "Rally: not set · new squads stay here";

        if (town.RecruitQueue.Count == 0 && !_sim.HasCompletedWorkshop(_localFaction))
            queue += "  ·  Build a Siege Workshop to unlock catapults.";
        else if (!_sim.HasCompletedWorkshop(_localFaction))
            queue += "  ·  Catapults need a Siege Workshop.";

        return new TownCardModel(
            $"YOUR {town.Def.Name.ToUpperInvariant()}",
            subtitle,
            army,
            progressLabel,
            progress,
            buttons,
            queue,
            town.RecruitQueue.Count > 0,
            rally,
            town.RallyPoint is not null);
    }

    private string RecruitRejectionText(
        RecruitRejection rejection,
        SquadTypeDef def,
        Building town)
    {
        return rejection switch
        {
            RecruitRejection.None => "Ready to recruit.",
            RecruitRejection.NotFound => "Capital or town not found.",
            RecruitRejection.WrongOwner => "That settlement is not yours.",
            RecruitRejection.NotTown => "Only capitals and towns can recruit.",
            RecruitRejection.NotComplete => "That settlement is not built yet.",
            RecruitRejection.LimitReached =>
                $"Army limit reached ({_sim?.SquadCount(_localFaction)}/{_sim?.SquadLimit(_localFaction)}).",
            RecruitRejection.NotEnoughFood =>
                $"It needs {def.FoodCost} food (has {town.FoodStock}).",
            RecruitRejection.NotEnoughTimber =>
                $"Need {def.TimberCost} timber (have {_sim?.GetEconomy(_localFaction).Timber}).",
            RecruitRejection.NotEnoughIron =>
                $"Need {def.IronCost} iron (have {_sim?.GetEconomy(_localFaction).Iron}).",
            RecruitRejection.RequiresWorkshop => "Build a completed Siege Workshop first.",
            _ => "Cannot recruit that unit.",
        };
    }

    private void OnRecruitPressed(SquadType type)
    {
        if (_sim is null || _selectedBuildingId == 0) return;

        Building? town = _sim.GetBuilding(_selectedBuildingId);
        if (town is null) return;

        RecruitPreview? preview = _sim.PreviewRecruit(_selectedBuildingId, type, _localFaction);
        SquadTypeDef previewDef = _sim.Balance.SquadTypes[type];
        if (preview is null || !preview.Legal)
        {
            ShowNotice(
                RecruitRejectionText(preview?.Rejection ?? RecruitRejection.UnknownType, previewDef, town),
                NoticeColor,
                2.2);
            RefreshSelectionPanel();
            return;
        }

        Submit(Commands.Recruit(_localFaction, _selectedBuildingId, type));
        int seconds = _sim.Balance.Recruit.TicksPerSquad / _sim.Balance.TicksPerSecond;
        ShowNotice($"{_sim.Balance.SquadTypes[type].Name} queued · {seconds}s", ConfirmColor, 1.4);
        RefreshTopBar();
        RefreshSelectionPanel();
    }

    private void OnRallyPressed()
    {
        if (_sim is null || _selectedBuildingId == 0) return;
        Building? town = _sim.GetBuilding(_selectedBuildingId);
        if (town is null || town.Owner != _localFaction || !town.Def.IsSettlement) return;
        EnterRallyMode(town.Id);
    }

    private void OnCancelRecruitPressed()
    {
        if (_sim is null || _selectedBuildingId == 0) return;
        Building? town = _sim.GetBuilding(_selectedBuildingId);
        if (town is null || town.RecruitQueue.Count == 0)
        {
            ShowNotice("Nothing queued to cancel.", NoticeColor, 1.5);
            return;
        }

        Submit(Commands.CancelRecruit(_localFaction, _selectedBuildingId));
        ShowNotice("Recruitment cancelled · costs refunded.", ConfirmColor, 1.6);
        RefreshTopBar();
        RefreshSelectionPanel();
    }

    // ------------------------------------------------------------ rally point

    private void EnterRallyMode(int townId)
    {
        if (_sim is null || _hud is null || _rallyView is null) return;

        Building? town = _sim.GetBuilding(townId);
        if (town is null || town.Owner != _localFaction || !town.Def.IsSettlement) return;

        CancelAllModes();
        _rallyMode = true;
        _rallyTownId = townId;
        _rallyView.SetMode(townId, null);
        ShowNotice("Choose a rally hex for new squads.", ConfirmColor, 1.4);
        UpdateRallyPreview();
    }

    private void UpdateRallyPreview()
    {
        if (_sim is null || _projection is null || _hud is null || !_rallyMode) return;

        Hex hex = _projection.ScreenToHex(GetViewport().GetMousePosition());
        bool legal = _sim.Map.Contains(hex) && _sim.Map.IsPassable(hex);
        _rallyView?.SetHover(hex);

        if (IsPointerOverHud())
        {
            _hud.HideTooltip();
            return;
        }

        _hud.SetTooltip(
            "Set rally point",
            legal
                ? "Left-click to send new squads from this town here.\n" +
                  "Right-click / Esc cancels."
                : "Choose a passable hex inside the map.\nRight-click / Esc cancels.",
            legal ? TokenArt.Gold : TokenArt.Danger);
    }

    private void PlaceRallyPointAtMouse()
    {
        if (_sim is null || _projection is null) return;

        Hex hex = _projection.ScreenToHex(GetViewport().GetMousePosition());
        if (!_sim.Map.Contains(hex) || !_sim.Map.IsPassable(hex))
        {
            ShowNotice("Cannot set a rally point on that hex.", NoticeColor, 1.8);
            return;
        }

        Submit(Commands.SetRally(_localFaction, _rallyTownId, hex));
        _rallyMode = false;
        _rallyTownId = 0;
        _rallyView?.SetMode(0, null);
        ShowNotice("Rally point set.", ConfirmColor, 1.4);
        RefreshSelectionPanel();
        RefreshHoverPanel();
    }

    private void OnSelectionAction()
    {
        if (_sim is null || _hud is null || _draft is not null) return;

        if (_selectedBuildingId > 0)
        {
            OnUpgradePressed();
            return;
        }

    }

    private void OnUpgradePressed()
    {
        if (_sim is null || _selectedBuildingId == 0) return;

        Building? building = _sim.GetBuilding(_selectedBuildingId);
        if (building is null) return;

        UpgradePreview? preview = _sim.PreviewUpgrade(building.Id, _localFaction);
        if (preview is null) return;

        if (!preview.Legal)
        {
            ShowNotice(UpgradeRejectionText(preview.Rejection, preview.Target), NoticeColor);
            RefreshSelectionPanel();
            return;
        }

        Submit(Commands.Upgrade(_localFaction, building.Id));
        ShowNotice($"Upgrade ordered · {preview.Target.Name}.", ConfirmColor, 1.8);
        RefreshTopBar();
        RefreshToolbar();
        RefreshSelectionPanel();
        RefreshHoverPanel();
    }

    private string SquadCardLine(Squad squad, bool includeName)
    {
        string state = SquadStateText(squad);
        string food = $"food {squad.CarriedFood}/{squad.MaxCarriedFood}";
        int hp = squad.HealthPermille / 10;
        int maxHp = squad.MaxHealthPermille / 10;
        string prefix = includeName ? $"{squad.Name} — " : string.Empty;
        return $"{prefix}{squad.Def.Name}  ·  {state}  ·  {food}  ·  {hp}/{maxHp} HP";
    }

    private string SquadStateText(Squad squad)
    {
        int tps = _sim?.Balance.TicksPerSecond ?? 10;
        if (squad.IsRetreating) return "Retreating";
        if (squad.IsStarving) return "Starving";
        if (squad.IsHungry)
        {
            int remainingTicks = Math.Max(0, squad.HungryTicks - squad.TicksWithoutFood);
            return $"Hungry, starves in {(remainingTicks + tps - 1) / tps}s";
        }
        return squad.IsSupported ? "Supplied from field" : "Supplied";
    }

    private void PruneSelection()
    {
        if (_sim is null) return;

        bool changed = false;
        if (_selectedBuildingId > 0 && _sim.GetBuilding(_selectedBuildingId) is null)
        {
            _selectedBuildingId = 0;
            changed = true;
        }
        if (_selectedShipmentId > 0 && _sim.GetShipment(_selectedShipmentId) is null)
        {
            _selectedShipmentId = 0;
            _shipmentView?.SetSelectedShipment(0);
            changed = true;
        }

        foreach (int id in _selectedIds.ToArray())
        {
            if (_sim.GetSquad(id) is { IsAlive: true }) continue;
            _selectedIds.Remove(id);
            changed = true;
        }

        if (!changed) return;
        _squadView?.SetSelected(_selectedIds);
        RefreshSelectionPanel();
    }

    // ------------------------------------------------------------- modal mode plumbing

    /// <summary>Resets every placement/draft/guard mode without refreshing the HUD.</summary>
    private void CancelAllModes()
    {
        _buildDef = null;
        _buildHover = null;
        _buildPreview = null;
        _lastPreviewTimber = -1;
        _supplyView?.SetGhost(null);
        _buildingView?.SetGhost(null);

        _extractorDef = null;
        _extractorHover = null;
        _extractorPreview = null;
        _lastExtractorTimber = -1;
        _logisticsView?.SetExtractorGhost(null);

        _dropMode = false;
        _dropSourceId = 0;
        _dropSourceIds.Clear();
        _logisticsView?.SetDropSources(_dropSourceIds, 0);
        _dropHover = null;
        _dropPreview = null;
        _dropPreviewTick = -1;
        _logisticsView?.SetDropGhost(null);

        _roadMode = false;
        _roadDragging = false;
        _roadKeepActive = false;
        _roadPath.Clear();
        _roadPreview = null;
        _roadView?.SetPreview(null);

        _draft = null;
        _hud?.HideDraft();
        _shipmentView?.SetDraft(null);

        _rallyMode = false;
        _rallyTownId = 0;
        _rallyView?.SetMode(0, null);

        _leftDown = false;
        _boxSelecting = false;
        _selectionBox?.HideRect();
    }

    private void CancelActiveModal()
    {
        int editingId = _draft?.EditingShipmentId ?? 0;

        CancelAllModes();
        RefreshToolbar();

        if (editingId > 0 && _sim?.GetShipment(editingId) is not null)
        {
            SelectShipment(editingId);
            RefreshHoverPanel();
            return;
        }

        RefreshSelectionPanel();
        RefreshHoverPanel();
    }
}
