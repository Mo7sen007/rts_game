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
    // ------------------------------------------------------------- camera

    private void FitCameraToMap()
    {
        if (_projection is null) return;
        _projection.FitToMap();
        _fitZoom = _projection.FitZoom;
    }

    private void OnViewportResized()
    {
        _projection?.OnViewportResized();
        _fitZoom = _projection?.FitZoom ?? _fitZoom;
    }

    private void ZoomAtMouse(float factor)
    {
        _projection?.ZoomAtScreen(GetViewport().GetMousePosition(), factor);
    }

    private void PanFromKeyboard(double delta)
    {
        if (_projection is null) return;

        Vector2 direction = Vector2.Zero;
        if (Input.IsPhysicalKeyPressed(Key.A) || Input.IsPhysicalKeyPressed(Key.Left))
            direction.X -= 1f;
        if (Input.IsPhysicalKeyPressed(Key.D) || Input.IsPhysicalKeyPressed(Key.Right))
            direction.X += 1f;
        if (Input.IsPhysicalKeyPressed(Key.W) || Input.IsPhysicalKeyPressed(Key.Up))
            direction.Y -= 1f;
        if (Input.IsPhysicalKeyPressed(Key.S) || Input.IsPhysicalKeyPressed(Key.Down))
            direction.Y += 1f;

        if (direction == Vector2.Zero) return;

        direction = direction.Normalized();
        _projection.PanByPixels(direction * (950f * (float)delta));
    }

    /// <summary>The hex under the mouse cursor, using the tilted camera ray.</summary>

    /// <summary>All player actions enter the sim through the command queue.</summary>
    private void Submit(GameCommand command)
    {
        if (_netClient is not null)
            _netClient.SubmitLocal(command);
        else
            _sim?.SubmitCommand(command);
        ShowOrderMarker(command);
    }

    /// <summary>Immediate optimistic marker so a delayed command still feels responsive.</summary>
    private void ShowOrderMarker(GameCommand command)
    {
        if (_orderMarkerView is null || _sim is null) return;

        Hex? target = null;
        bool attack = false;
        Color color = TokenArt.Gold;
        switch (command.KindValue)
        {
            case CommandKind.GroupMove:
                if (command.Hexes.Length > 0) target = ToHex(command.Hexes[0]);
                attack = command.Values.Length > 0 &&
                         command.Values[0] == (int)SquadMoveMode.AttackMove;
                color = attack ? TokenArt.Danger : TokenArt.Gold;
                break;
            case CommandKind.FocusSquad:
                if (command.Values.Length > 0)
                    target = _sim.GetSquad(command.Values[0])?.Position;
                attack = true;
                color = TokenArt.Danger;
                break;
            case CommandKind.AttackBuilding:
                if (command.Values.Length > 0)
                    target = _sim.GetBuilding(command.Values[0])?.Position;
                attack = true;
                color = TokenArt.Danger;
                break;
            case CommandKind.Retreat:
                if (command.Ids.Length > 0)
                    target = _sim.GetSquad(command.Ids[0])?.Position;
                break;
            case CommandKind.SetRally:
            case CommandKind.PlaceBuilding:
            case CommandKind.PlaceExtractor:
            case CommandKind.DropRequest:
                if (command.Hexes.Length > 0) target = ToHex(command.Hexes[0]);
                color = TokenArt.Good;
                break;
            case CommandKind.BuildRoad:
                if (command.Hexes.Length > 0) target = ToHex(command.Hexes[^1]);
                color = TokenArt.Good;
                break;
            case CommandKind.CombineSquads:
            case CommandKind.SplitSquads:
                if (command.Ids.Length > 0)
                    target = _sim.GetSquad(command.Ids[0])?.Position;
                color = TokenArt.Good;
                break;
            case CommandKind.DestroyRoad:
                if (command.Hexes.Length > 0) target = ToHex(command.Hexes[0]);
                color = TokenArt.Danger;
                break;
            case CommandKind.Recruit:
            case CommandKind.CancelRecruit:
            case CommandKind.Upgrade:
                if (command.Values.Length > 0)
                    target = _sim.GetBuilding(command.Values[0])?.Position;
                break;
        }

        if (target is { } hex)
            _orderMarkerView.Add(hex, color, attack);
    }

    private static Hex ToHex(HexDto hex) => new(hex.Q, hex.R);

    // ------------------------------------------------------------- clock / HUD

    private void TogglePause()
    {
        if (_clock is null || _hud is null) return;
        if (_netClient is not null)
        {
            if (_netClient.Paused)
                _netClient.SendPauseRequest(false, 0);
            else
                _netClient.SendPauseRequest(true, 60);
            return;
        }

        _clock.TogglePause();
        _hud.SetClockState(_clock.IsPaused, _clock.SpeedIndex);
        ShowNotice(_clock.IsPaused ? "Paused — orders still work." : "Resumed.", ConfirmColor, 1.6);
        RefreshDebugText();
    }

    private void SelectSpeed(int index)
    {
        if (_clock is null || _hud is null) return;
        if (_netClient is not null)
        {
            ShowNotice("Speed controls are disabled in online play.", NoticeColor, 1.8);
            return;
        }
        if (!_clock.SetSpeedIndex(index)) return;
        CancelAutoSlow();

        _clock.SetPaused(false);
        _hud.SetClockState(_clock.IsPaused, _clock.SpeedIndex);
        RefreshDebugText();
    }

    private void StepSpeed(int direction)
    {
        if (_clock is null || _hud is null) return;
        if (_netClient is not null)
        {
            ShowNotice("Speed controls are disabled in online play.", NoticeColor, 1.8);
            return;
        }
        if (!_clock.StepSpeed(direction)) return;
        CancelAutoSlow();

        _clock.SetPaused(false);
        _hud.SetClockState(_clock.IsPaused, _clock.SpeedIndex);
        ShowNotice($"Simulation speed {_clock.Speed}\u00d7", ConfirmColor, 1.2);
        RefreshDebugText();
    }

    /// <summary>Optional: drop to 1x for a few seconds when a player battle starts.</summary>
    private void MaybeAutoSlow()
    {
        if (_netClient is not null) return;
        if (!_autoSlowEnabled || _sim is null || _clock is null) return;
        if (_clock.SpeedIndex == 0 || _autoSlowRestoreIndex > 0) return;

        int seconds = _sim.Balance.View.AutoSlowSeconds;
        if (seconds <= 0) return;

        _autoSlowRestoreIndex = _clock.SpeedIndex;
        _clock.SetSpeedIndex(0);
        _clock.SetPaused(false);
        _autoSlowRemaining = seconds;
        _hud?.SetClockState(_clock.IsPaused, _clock.SpeedIndex);
        ShowNotice($"Contact! Auto-slow {_clock.Speed}\u00d7 for {seconds}s", TokenArt.Warning, 2.5);
    }

    private void UpdateAutoSlow(double delta)
    {
        if (_autoSlowRemaining <= 0) return;

        _autoSlowRemaining -= delta;
        if (_autoSlowRemaining > 0) return;

        _autoSlowRemaining = 0;
        if (_autoSlowRestoreIndex > 0 && _clock is not null)
            _clock.SetSpeedIndex(_autoSlowRestoreIndex);
        _autoSlowRestoreIndex = -1;
        if (_clock is not null && _hud is not null)
            _hud.SetClockState(_clock.IsPaused, _clock.SpeedIndex);
    }

    /// <summary>A manual speed change wins over the temporary battle slow-down.</summary>
    private void CancelAutoSlow()
    {
        _autoSlowRemaining = 0;
        _autoSlowRestoreIndex = -1;
    }

    private void ToggleAutoSlow()
    {
        _autoSlowEnabled = !_autoSlowEnabled;
        if (!_autoSlowEnabled) CancelAutoSlow();
        ShowNotice(
            $"Auto-slow on battle: {(_autoSlowEnabled ? "ON" : "OFF")}",
            ConfirmColor, 2.0);
    }

    private void ToggleRangeRings()
    {
        _rangesVisible = !_rangesVisible;
        _squadView?.SetRangesVisible(_rangesVisible);
        ShowNotice(
            _rangesVisible ? "Attack ranges shown." : "Attack ranges hidden.",
            NoticeColor, 1.6);
    }

    private void ToggleSupplyFields()
    {
        if (_supplyView is null) return;
        _supplyView.ToggleFields();
        ShowNotice(_supplyView.ShowFields ? "Supply fields shown." : "Supply fields hidden.", NoticeColor, 1.4);
        RefreshHoverPanel();
    }

    private void RefreshTopBar()
    {
        if (_hud is null || _sim is null) return;
        _hud.SetResources(
            _sim.GetEconomy(_localFaction).Timber,
            _sim.GetTotalFood(_localFaction),
            _sim.GetEconomy(_localFaction).Iron);
        _hud.SetWagonPool(
            _sim.WagonsInUse(_localFaction),
            _sim.WagonPoolCapacity(_localFaction),
            _sim.CanBuyExtraWagon(_localFaction));
        _hud.SetSquadCount(
            _sim.SquadCount(_localFaction),
            _sim.SquadLimit(_localFaction));
    }

    private void RefreshAlert()
    {
        if (_hud is null || _sim is null) return;
        _hud.SetAlert(_sim.LatestAlert);
    }

    private void UpdatePerfReport(double delta)
    {
        if (!_perfEnabled || _sim is null) return;

        _perfTimer += delta;
        if (_perfTimer < 2.0) return;
        _perfTimer = 0;

        long now = System.GC.GetAllocatedBytesForCurrentThread();
        long samples = Math.Max(1, _sim.PerfSamples);
        string phaseText = string.Empty;
        if (_sim.AiControllerFor(_enemyFaction) is { } ai)
        {
            var phases = new System.Text.StringBuilder();
            for (int i = 0; i < ai.PhaseMaxMs.Length; i++)
            {
                if (ai.PhaseSamples[i] <= 0) continue;
                if (phases.Length > 0) phases.Append(' ');
                phases.Append(i).Append(':')
                    .Append((ai.PhaseTotalMs[i] / ai.PhaseSamples[i]).ToString("0.00"))
                    .Append('/')
                    .Append(ai.PhaseMaxMs[i].ToString("0.0"));
            }
            if (phases.Length > 0)
                phaseText = $" · ai phases avg/max [{phases}]";
        }

        GD.Print(
            $"Perf: ai {_sim.PerfAiMs / samples:0.000}ms avg (max {_sim.PerfAiMaxMs:0.0}ms) combat {_sim.PerfCombatMs / samples:0.000}ms " +
            $"battles {_sim.PerfBattlesMs / samples:0.000}ms supply {_sim.PerfSupplyMs / samples:0.000}ms per tick " +
            $"(samples {samples}) · alloc {(now - _perfAllocBytes) / 1024} KiB/2s{phaseText}");
        _perfAllocBytes = now;
    }

    private string AiPerfLine()
    {
        if (_sim is null || !_sim.PerfEnabled) return string.Empty;
        long samples = Math.Max(1, _sim.PerfSamples);
        return $"perf/tick ai {_sim.PerfAiMs / samples:0.000}ms (max {_sim.PerfAiMaxMs:0.0}ms) combat {_sim.PerfCombatMs / samples:0.000}ms " +
               $"battles {_sim.PerfBattlesMs / samples:0.000}ms supply {_sim.PerfSupplyMs / samples:0.000}ms\n";
    }

    private void RefreshDebugText()
    {
        if (_hud is null || _sim is null || _projection is null || _clock is null) return;
        if (!_hud.DebugVisible) return;

        string aiLine = string.Empty;
        if (_sim.AiControllerFor(_enemyFaction) is { } ai)
        {
            aiLine =
                $"ai enemy {ai.Profile}/{ai.Stance}  ·  tasks {ai.LastTasks.Count}  ·  " +
                $"ops {ai.OpsThisTick} (max {ai.MaxOpsObserved})  ·  failed {ai.FailedCommands}\n";
        }

        Vector2 view = GetViewportRect().Size;
        _hud.SetDebugText(
            $"tick {_sim.TickCount}  ·  {_sim.TickCount / (double)_sim.Balance.TicksPerSecond:0.0}s\n" +
            $"seed {_sim.Balance.Seed}\n" +
            aiLine +
            AiPerfLine() +
            $"zoom {_projection.Zoom:0.00}\u00d7  ·  fit {_projection.FitZoom:0.00}\u00d7\n" +
            $"speed {_clock.Speed}\u00d7  ·  {(_clock.IsPaused ? "paused" : "running")}  ·  {_clock.PendingTicks:0.00} ticks queued\n" +
            $"wagons {_sim.WagonsInUse(_localFaction)}/{_sim.WagonPoolCapacity(_localFaction)}  ·  " +
            $"shipments {_sim.Shipments.Count(s => s.Owner == _localFaction)}  ·  " +
            $"roads {_sim.Roads.Segments.Count}\n" +
            $"viewport {view.X:0}\u00d7{view.Y:0}");
    }

    private void OnBuyWagon()
    {
        if (_sim is null) return;
        int cost = _sim.Balance.Routes.ExtraWagonTimberCost;
        if (!_sim.CanBuyExtraWagon(_localFaction))
        {
            ShowNotice(
                $"Not enough timber for an extra wagon (need {cost}, have {_sim.GetEconomy(_localFaction).Timber}).",
                NoticeColor);
            return;
        }

        Submit(Commands.BuyWagon(_localFaction));
        ShowNotice($"Extra wagon ordered for {cost} timber.", ConfirmColor, 2.0);
        RefreshTopBar();
        RefreshToolbar();
        RefreshDebugText();
    }

    private void JumpToLatestAlert()
    {
        if (_sim is null || _projection is null) return;
        Alert? alert = _sim.LatestAlert;
        if (alert is null)
        {
            ShowNotice("No alerts.", NoticeColor, 1.5);
            return;
        }

        _projection.FocusOn(alert.Position);
        ShowNotice("Jumped to latest alert.", ConfirmColor, 1.4);
    }

    // ------------------------------------------------------------- hover / tooltip

    private bool IsAnyModal => _buildDef is not null || _extractorDef is not null || _dropMode || _roadMode || _draft is not null || _rallyMode;

    private bool IsPlacementMode => _buildDef is not null || _extractorDef is not null || _dropMode;

    private void UpdateHover()
    {
        if (_sim is null || _projection is null) return;
        if (_debugHoverLock is not null) return;

        Vector2 mouse = GetViewport().GetMousePosition();
        if (mouse == _lastHoverScreen &&
            _sim.TickCount == _lastHoverTick &&
            _projection.ViewRevision == _lastHoverViewRev)
            return;
        _lastHoverScreen = mouse;
        _lastHoverTick = _sim.TickCount;
        _lastHoverViewRev = _projection.ViewRevision;

        Hex coord = _projection.ScreenToHex(mouse);
        Hex? hovered = _sim.Map.Contains(coord) ? coord : null;

        if (hovered == _hovered) return;
        _hovered = hovered;
        _world3D?.SetHover(hovered);
        RefreshHoverPanel();

        if (OS.GetEnvironment("BP_DEBUG_INPUT") == "1")
        {
            TerrainDef? terrain = hovered is { } h ? _sim.Map.TerrainAt(h) : null;
            GD.Print($"Input: screen={mouse} " +
                     $"hex={coord} hovered={hovered} terrain={terrain?.Code}");
        }
    }

    /// <summary>Feeds the hovered squad (any faction) to the range-ring overlay.</summary>
    private void UpdateSquadHover()
    {
        if (_sim is null || _squadView is null)
        {
            _hoveredSquadId = 0;
            return;
        }

        int id = 0;
        if (!IsAnyModal && !IsPointerOverHud())
        {
            Vector2 mouse = GetViewport().GetMousePosition();
            if (mouse == _lastSquadHoverScreen &&
                _sim.TickCount == _lastSquadHoverTick &&
                _projection is not null &&
                _projection.ViewRevision == _lastSquadHoverViewRev)
                return;
            _lastSquadHoverScreen = mouse;
            _lastSquadHoverTick = _sim.TickCount;
            _lastSquadHoverViewRev = _projection?.ViewRevision ?? -1;
            id = PickSquadAt(mouse)?.Id ?? 0;
        }

        if (id == _hoveredSquadId) return;
        _hoveredSquadId = id;
        _squadView.SetHovered(id);
        RefreshHoverPanel();
    }

    /// <summary>
    /// Shows the battle explanation while the cursor is over a banner, taking
    /// priority over the terrain tooltip. Restored when the cursor leaves.
    /// </summary>
    private void UpdateBattleHover()
    {
        if (_sim is null || _hud is null || _combatView is null ||
            IsAnyModal || IsPointerOverHud())
        {
            ClearBattleHover();
            return;
        }

        Battle? battle = _combatView.PickBattle(GetViewport().GetMousePosition());
        if (battle is null)
        {
            ClearBattleHover();
            return;
        }

        _hud.SetTooltip("Battle", ExplainBattle(battle), TokenArt.Gold);
        _battleHoverShown = true;
    }

    private void ClearBattleHover()
    {
        if (!_battleHoverShown) return;
        _battleHoverShown = false;
        RefreshHoverPanel();
    }

    private string ExplainBattle(Battle battle)
    {
        if (_sim is null) return string.Empty;

        var lines = new List<string>
        {
            $"You {battle.PlayerCount} squads · {battle.PlayerHealth / 10} HP   vs   " +
            $"Enemy {battle.EnemyCount} squads · {battle.EnemyHealth / 10} HP",
        };

        int total = battle.PlayerHealth + battle.EnemyHealth;
        if (total > 0)
        {
            float fraction = (float)battle.PlayerHealth / total;
            lines.Add(fraction > 0.55f
                ? "You are ahead on strength."
                : fraction < 0.45f
                    ? "The enemy is ahead on strength."
                    : "Evenly matched on strength.");
        }

        var modifiers = new List<string>();
        foreach (int id in battle.ParticipantIds)
        {
            Squad? squad = _sim.GetSquad(id);
            if (squad is null) continue;

            string side = squad.Owner == _localFaction ? "Your" : "Enemy";
            string unit = squad.Def.Name.ToLowerInvariant();

            Squad? target = squad.CombatTargetId > 0 ? _sim.GetSquad(squad.CombatTargetId) : null;
            if (target is not null)
            {
                if (squad.Def.Counters == target.Type)
                    AddUnique(modifiers,
                        $"{side} {unit} counter {target.Def.Name.ToLowerInvariant()} (+60% damage)");
                else if (target.Def.Counters == squad.Type)
                    AddUnique(modifiers,
                        $"{side} {unit} are countered by {target.Def.Name.ToLowerInvariant()} (-30% damage)");
            }

            TerrainDef? terrain = _sim.Map.TerrainAt(squad.Position);
            if (terrain is not null && terrain.DefensePermille != 0)
            {
                int percent = Math.Abs(terrain.DefensePermille) / 10;
                AddUnique(modifiers, terrain.DefensePermille > 0
                    ? $"{side} {unit} on {terrain.Name.ToLowerInvariant()} (+{percent}% defence)"
                    : $"{side} {unit} in {terrain.Name.ToLowerInvariant()} (-{percent}% defence)");
            }
            if (terrain is not null &&
                squad.Def.FavoredTerrain == terrain.Code &&
                squad.Def.FavoredTerrainDamagePermille > 1000)
            {
                int percent = (squad.Def.FavoredTerrainDamagePermille - 1000) / 10;
                AddUnique(modifiers,
                    $"{side} {unit} on favoured {terrain.Name.ToLowerInvariant()} (+{percent}% damage)");
            }
            if (squad.SlowTicksRemaining > 0)
                AddUnique(modifiers, $"{side} {unit} are slowed (-20% speed)");
            if (squad.Type == SquadType.Pikeman && _sim.IsBraced(squad))
                AddUnique(modifiers, $"{side} {unit} are braced");
            if (squad.Type == SquadType.Cavalry &&
                squad.ChargeCooldownTicks <= 0 &&
                squad.ChargeHexesMoved >= _sim.Balance.Combat.ChargeMinHexes)
                AddUnique(modifiers, $"{side} {unit} are charging (2.5x first hit)");

            if (squad.IsStarving)
                AddUnique(modifiers, $"{side} {unit} are starving (-40% damage)");
            else if (squad.IsHungry)
                AddUnique(modifiers, $"{side} {unit} are hungry (-25% damage)");
            else if (squad.IsSupported)
                AddUnique(modifiers, $"{side} {unit} are supplied (+20% damage, -10% taken)");

            if (HasTownWallBonus(squad))
                AddUnique(modifiers, $"{side} {unit} are behind town walls (-25% damage taken)");

            if (squad.IsRetreating)
                AddUnique(modifiers, $"{side} {unit} are retreating (-25% damage taken, faster)");
        }

        foreach (string modifier in modifiers)
        {
            if (lines.Count >= 6) break;
            lines.Add(modifier);
        }

        return string.Join("\n", lines);
    }

    private static void AddUnique(List<string> list, string value)
    {
        if (!list.Contains(value)) list.Add(value);
    }

    private bool HasTownWallBonus(Squad squad)
    {
        if (_sim is null) return false;

        int radius = _sim.Balance.Combat.TownWallRadius;
        foreach (Building building in _sim.Buildings)
        {
            if (!building.IsComplete ||
                building.Owner != squad.Owner ||
                !building.Def.IsSettlement)
                continue;
            if (squad.Position.DistanceTo(building.Position) <= radius) return true;
        }
        return false;
    }

    private void RefreshHoverPanel()
    {        if (_sim is null || _hud is null) return;
        if (IsAnyModal) return;

        if (IsPointerOverHud())
        {
            _hud.HideTooltip();
            return;
        }

        if (_hovered is not { } coord)
        {
            _hud.HideTooltip();
            return;
        }

        TerrainDef? terrain = _sim.Map.TerrainAt(coord);
        if (terrain is null)
        {
            _hud.HideTooltip();
            return;
        }

        var details = new StringBuilder();
        details.Append($"Move {FormatCost(terrain.MoveCost)}\u00d7  ·  supply {FormatCost(terrain.SupplyCost)}\u00d7");
        var (col, row) = coord.ToOddROffset();
        details.Append($"  ·  hex {col},{row}");
        if (!terrain.Passable)
            details.Append("\nImpassable to squads and convoys (bridges can span it).");

        var favoredOnTerrain = new List<string>();
        foreach (SquadTypeDef def in _sim.Balance.SquadTypes.Values
                     .OrderBy(d => d.Type))
        {
            if (def.FavoredTerrain != terrain.Code ||
                def.FavoredTerrainDamagePermille <= 1000)
                continue;
            favoredOnTerrain.Add(
                $"{def.Name} +{(def.FavoredTerrainDamagePermille - 1000) / 10}% damage");
        }
        if (favoredOnTerrain.Count > 0)
            details.Append($"\nFavours: {string.Join(", ", favoredOnTerrain)}");

        MapSite? site = _sim.Map.SiteAt(coord);
        Building? building = _sim.BuildingAt(coord);
        Extractor? extractor = _sim.ExtractorAt(coord);

        if (building is not null)
        {
            details.Append($"\n{OwnerLabel(building.Owner)} {building.Def.Name}");
            if (building.IsComplete)
            {
                details.Append($"  ·  food {building.FoodStock}/{building.Def.FoodStock}");
                if (building.Def.IsSettlement)
                    details.Append("  ·  linked");
                else if (building.Def.Key == "drop_point")
                    details.Append("  ·  one-off drop");
                else if (building.IsLinked)
                    details.Append("  ·  linked");
                else if (building.HasIncomingRoute)
                    details.Append("  ·  incoming shipment blocked or paused");
                else
                    details.Append("  ·  needs route");
            }
            else
            {
                double seconds = building.ConstructionRemainingTicks /
                                 (double)_sim.Balance.TicksPerSecond;
                details.Append($"\nUnder construction  ·  {seconds:0.0}s left");
            }

            if (building.Def.Key == "drop_point")
                details.Append($"\nLocal timber {building.TimberStock}");

            if (building.IsUpgrading && building.UpgradeToDef is not null)
            {
                double seconds = building.UpgradeRemainingTicks /
                                 (double)_sim.Balance.TicksPerSecond;
                details.Append($"\nUpgrading to {building.UpgradeToDef.Name}  ·  {seconds:0.0}s left");
                if (building.UpgradeRequiresSquad && !HasFriendlySquadNear(building, building.Owner))
                    details.Append("  ·  needs a squad nearby");
            }
            else if (building.Owner == _localFaction)
            {
                UpgradePreview? upgrade = _sim.PreviewUpgrade(building.Id, _localFaction);
                if (upgrade is not null)
                {
                    string prompt = $"U: upgrade to {upgrade.Target.Name}  ·  " +
                                    $"{upgrade.TimberCost} timber  ·  {FormatTicks(upgrade.Ticks)}";
                    if (!upgrade.Legal)
                        prompt += $"  ·  {UpgradeRejectionText(upgrade.Rejection, upgrade.Target)}";
                    details.Append($"\n{prompt}");
                }
                else if (building.Def.Key == "drop_point" && building.IsComplete)
                {
                    details.Append("\nCamp: move a friendly squad within 1 hex");
                }
            }
        }

        if (building is not null && building.CaptureProgressTicks > 0)
        {
            double left = Math.Max(0,
                (_sim.Balance.Ai.CaptureTicks - building.CaptureProgressTicks) /
                (double)_sim.Balance.TicksPerSecond);
            details.Append($"\nBeing captured by {OwnerLabel(building.CapturingFaction)}" +
                           $"  ·  {left:0.0}s left");
        }

        if (extractor is not null)
        {
            details.Append($"\n{OwnerLabel(extractor.Owner)} {extractor.Def.Name}");
            if (!extractor.IsComplete)
            {
                string displayName = extractor.Def.Resource switch
                {
                    ResourceType.Food => extractor.Def.Name,
                    ResourceType.Timber => "Logging post",
                    _ => extractor.Def.Name,
                };
                details.Append($"\nUnder construction  ·  {displayName} starts empty");
                double seconds = extractor.ConstructionRemainingTicks /
                                 (double)_sim.Balance.TicksPerSecond;
                details.Append($"  ·  {seconds:0.0}s left");
            }
            else
            {
                details.Append($"  ·  {ResourceLabel(extractor.Def.Resource)} ");
                details.Append($"{extractor.Buffer}/{extractor.Def.BufferCapacity}");
                details.Append($"  ·  {extractor.Def.ProductionPerMinute}/min");
                if (extractor.HasFiniteReserve)
                    details.Append($"  ·  {extractor.RemainingReserve} left in the vein");
                if (extractor.IsDepleted)
                    details.Append("  ·  DEPLETED");
                bool hasRoute = _sim.Shipments.Any(s => s.Source.IsExtractor && s.Source.ExtractorId == extractor.Id);
                if (!hasRoute)
                    details.Append("  ·  needs route");
            }
        }

        if (extractor is not null && extractor.CaptureProgressTicks > 0)
        {
            double left = Math.Max(0,
                (_sim.Balance.Ai.CaptureTicks - extractor.CaptureProgressTicks) /
                (double)_sim.Balance.TicksPerSecond);
            details.Append($"\nBeing captured by {OwnerLabel(extractor.CapturingFaction)}" +
                           $"  ·  {left:0.0}s left");
        }

        if (site is not null && building is null && extractor is null)
        {
            details.Append($"\n{OwnerLabel(site.Owner)} {KindLabel(site.Kind)} — {site.Name}");
            if (site.Kind == MapSiteKind.IronDeposit)
            {
                if (site.Reserve >= 0)
                    details.Append($"  ·  {site.Reserve} iron");
                details.Append("  ·  build an Iron Mine (9) here");
            }
        }

        // Road segments touching this hex.
        foreach (RoadSegment segment in _sim.Roads.Segments.Values
                     .Where(s => s.Edge.A == coord || s.Edge.B == coord)
                     .OrderBy(s => s.Edge.A).ThenBy(s => s.Edge.B))
        {
            string owner = OwnerLabel(segment.Owner);
            if (segment.State == RoadSegmentState.UnderConstruction)
            {
                string what = segment.IsRepair ? "Road repair" : "Road under construction";
                string when = segment.IsCurrentWork ? "in progress" : "queued";
                details.Append($"\n{what} {(int)(segment.BuildProgress * 100)}%  ·  {when} ({owner})");
            }
            else if (segment.State == RoadSegmentState.Destroyed)
            {
                details.Append($"\nDestroyed road ({owner}) — drag the Road tool here to repair (40%)");
            }
            else if (segment.IsSabotaged)
            {
                details.Append($"\nRoad {segment.SabotageProgress}/{segment.SabotageTicks} toward destruction");
            }
        }

        AppendSupplyCoverage(details, coord);

        foreach (ShipmentWagon wagon in _sim.WagonsAt(coord))
            details.Append($"\n{ShipmentWagonSummary(wagon)}");

        foreach (DropWagon dropWagon in _sim.DropWagonsAt(coord))
            details.Append($"\n{DropWagonSummary(dropWagon)}");

        DropWagon? pendingDrop = _sim.DropWagons.FirstOrDefault(d =>
            d.Target == coord && d.Phase != DropWagonPhase.Returning);
        if (pendingDrop is not null && pendingDrop.Phase == DropWagonPhase.Outbound)
        {
            details.Append($"\nDrop inbound  ·  {pendingDrop.FoodCargo} food  ·  " +
                           $"{pendingDrop.TimberCargo} timber  ·  " +
                           $"ETA {FormatTicks(EstimateDropEtaTicks(pendingDrop))}");
        }

        LootCrate? crate = _sim.LootAt(coord);
        if (crate is not null)
            details.Append($"\nLoot crate  ·  food {crate.Food}  ·  timber {crate.Timber}");

        List<Squad> squadsHere = _sim.Squads
            .Where(s => s.IsAlive &&
                        (s.Position == coord || (s.IsMoving && s.Path[0] == coord)))
            .ToList();
        foreach (Squad squad in squadsHere)
            details.Append($"\n{SquadSummary(squad)}");

        AppendAdvantagePreview(details, squadsHere);

        _hud.SetTooltip(terrain.Name, details.ToString(), TokenArt.TerrainColor(terrain));
    }

    /// <summary>
    /// While hovering an enemy squad with one or more own squads selected,
    /// forecasts which side is favoured in a duel.
    /// </summary>
    private void AppendAdvantagePreview(StringBuilder details, List<Squad> squadsHere)
    {
        if (_sim is null) return;

        Squad? hoveredEnemy = null;
        foreach (Squad squad in _sim.Squads)
        {
            if (!squad.IsAlive ||
                squad.Owner == _localFaction ||
                squad.Owner == Faction.Neutral)
                continue;
            if (squad.Id == _hoveredSquadId || squadsHere.Contains(squad))
            {
                hoveredEnemy = squad;
                break;
            }
        }
        if (hoveredEnemy is null) return;

        Squad? own = null;
        int bestDistance = int.MaxValue;
        foreach (int id in _selectedIds)
        {
            Squad? selected = _sim.GetSquad(id);
            if (selected is null || !selected.IsAlive || selected.Owner != _localFaction)
                continue;
            int distance = selected.Position.DistanceTo(hoveredEnemy.Position);
            if (distance < bestDistance ||
                (distance == bestDistance && (own is null || selected.Id < own.Id)))
            {
                bestDistance = distance;
                own = selected;
            }
        }
        if (own is null) return;

        CombatAdvantagePreview preview = _sim.PreviewAdvantage(own.Id, hoveredEnemy.Id);
        string verdict = preview.Side switch
        {
            CombatAdvantageSide.Attacker => "ADVANTAGE — your squad",
            CombatAdvantageSide.Defender => "DISADVANTAGE — enemy favoured",
            _ => "EVEN",
        };
        details.Append($"\n{own.Def.Name} vs {hoveredEnemy.Def.Name}: {verdict}");
        if (preview.Side != CombatAdvantageSide.Even)
        {
            details.Append(
                $"  (~{Math.Max(0, preview.AttackerTicksToRout) / 10.0:0.0}s vs " +
                $"~{Math.Max(0, preview.DefenderTicksToRout) / 10.0:0.0}s to destroy)");
        }
        int shown = 0;
        foreach (string reason in preview.Reasons)
        {
            if (shown >= 3) break;
            details.Append($"\n  · {reason}");
            shown++;
        }
    }

    /// <summary>
    /// Explains whether a hex is inside effective or only full supply coverage,
    /// so the player can tell if troops placed there need a building/drop.
    /// </summary>
    private void AppendSupplyCoverage(StringBuilder details, Hex coord)
    {
        if (_sim is null) return;

        if (_sim.Supply.OverlayFor(_localFaction).TryGetValue(coord, out SupplyCellState state))
        {
            switch (state)
            {
                case SupplyCellState.Linked:
                    details.Append("\nSupply coverage: effective now · linked");
                    break;
                case SupplyCellState.Unlinked:
                    details.Append("\nSupply coverage: effective now · running on local stock (unlinked)");
                    break;
                case SupplyCellState.Lost:
                    Building? source = FindCoverageBuilding(coord);
                    if (source is not null)
                        details.Append(
                            $"\nSupply coverage: within {source.Def.Name} full reach, lost while stock is low " +
                            $"({source.FoodStock}/{source.Def.FoodStock})");
                    else
                        details.Append("\nSupply coverage: within full reach, lost while stock is low");
                    break;
            }
            return;
        }

        details.Append("\nSupply coverage: outside — carried rations only");
    }

    private Building? FindCoverageBuilding(Hex coord)
    {
        if (_sim is null) return null;

        Building? best = null;
        int bestDistance = int.MaxValue;
        foreach (Building building in _sim.Buildings)
        {
            if (building.Owner != _localFaction || !building.IsComplete) continue;
            if (!building.FullFieldHexes.Contains(coord)) continue;
            int distance = building.Position.DistanceTo(coord);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = building;
            }
        }
        return best;
    }

    private string SquadSummary(Squad squad)
    {
        int tps = _sim?.Balance.TicksPerSecond ?? 10;
        string state;
        if (squad.IsRouting)
            state = "routing to the rear";
        else if (squad.IsRetreating)
            state = "retreating";
        else if (squad.IsStarving)
            state = "starving";
        else if (squad.IsHungry)
        {
            int remainingTicks = Math.Max(0, squad.HungryTicks - squad.TicksWithoutFood);
            int seconds = (remainingTicks + tps - 1) / tps;
            state = $"hungry {seconds}s";
        }
        else
            state = squad.IsSupported ? "supplied from field" : "supplied";

        return $"{squad.Name} ({SquadOwnerLabel(squad.Owner)}, {squad.Def.Name}, {state}, " +
               $"food {squad.CarriedFood}/{squad.MaxCarriedFood}" +
               $" ({squad.CarriedFood * 10}s), " +
               $"{squad.HealthPermille / 10}/{squad.MaxHealthPermille / 10} HP)";
    }

    private string ShipmentWagonSummary(ShipmentWagon wagon)
    {
        Shipment? shipment = _sim?.GetShipment(wagon.ShipmentId);
        string state = wagon.State switch
        {
            ShipmentWagonState.AtSource => "waiting at source",
            ShipmentWagonState.Loading => "loading",
            ShipmentWagonState.Outbound => "outbound",
            ShipmentWagonState.Unloading => "unloading",
            ShipmentWagonState.Returning => "returning",
            _ => "moving",
        };
        if (wagon.TimerTotalTicks > 0 &&
            wagon.State is ShipmentWagonState.Loading or ShipmentWagonState.Unloading)
        {
            int tps = _sim?.Balance.TicksPerSecond ?? 10;
            state += $" ({wagon.TimerTicks / (double)tps:0.0}s left)";
        }

        string name = shipment?.Name ?? "shipment";
        return $"{OwnerLabel(wagon.Owner)} wagon  ·  {name}  ·  " +
               $"{ResourceLabel(wagon.CargoType)} {wagon.Cargo}/{wagon.Capacity}  ·  {state}";
    }

    private string DropWagonSummary(DropWagon wagon)
    {
        int tps = _sim?.Balance.TicksPerSecond ?? 10;
        string state = wagon.Phase switch
        {
            DropWagonPhase.Outbound =>
                $"outbound, ETA {FormatTicks(EstimateDropEtaTicks(wagon))}",
            DropWagonPhase.Waiting =>
                $"waiting {(wagon.WaitTicksRemaining + tps - 1) / tps}s",
            DropWagonPhase.Returning => "returning",
            _ => "moving",
        };

        return $"{OwnerLabel(wagon.Owner)} drop wagon  ·  {state}  ·  " +
               $"food {wagon.FoodCargo}  ·  timber {wagon.TimberCargo}";
    }

    private int EstimateDropEtaTicks(DropWagon wagon)
    {
        if (_sim is null || !wagon.IsMoving) return 0;
        return _sim.EstimateWagonTravelTicks(wagon.Position, wagon.Path);
    }

    private bool HasFriendlySquadNear(Building building, Faction owner)
    {
        if (_sim is null) return false;
        int radius = _sim.Balance.Logistics.CampBuildRadius;
        return _sim.Squads.Any(s =>
            s.IsAlive && s.Owner == owner &&
            s.Position.DistanceTo(building.Position) <= radius);
    }

    private static string ExtractorTerrainLabel(ResourceType resource) => resource switch
    {
        ResourceType.Food => "grass",
        ResourceType.Timber => "forest",
        _ => "iron vein",
    };

    private static string ExtractorDisplayName(ExtractorDef def) => def.Resource switch
    {
        ResourceType.Food => def.Name,
        ResourceType.Timber => "Logging post",
        _ => def.Name,
    };

    private static string ResourceLabel(ResourceType resource) => resource switch
    {
        ResourceType.Food => "food",
        ResourceType.Timber => "timber",
        _ => "iron",
    };

    private string FormatCost(int cost)
    {
        if (_sim is null) return cost.ToString(CultureInfo.InvariantCulture);
        float value = cost / (float)_sim.Balance.CostScale;
        return value.ToString("0.0", CultureInfo.InvariantCulture);
    }

    private string OwnerLabel(Faction owner) =>
        owner == _localFaction ? "Your" : owner == _enemyFaction ? "Enemy" : "Neutral";

    private string SquadOwnerLabel(Faction owner) =>
        owner == _localFaction ? "yours" : owner == _enemyFaction ? "enemy" : "neutral";

    private static string KindLabel(MapSiteKind kind) => kind switch
    {
        MapSiteKind.Town => "capital",
        MapSiteKind.Farm => "farm",
        MapSiteKind.LumberCamp => "lumber camp",
        MapSiteKind.IronDeposit => "iron vein",
        _ => "site",
    };
}
