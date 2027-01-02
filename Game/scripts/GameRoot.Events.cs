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
    // ------------------------------------------------------------- road hover helpers

    private IEnumerable<HexEdge> AllActiveRoadEdges()
    {
        if (_sim is null) yield break;
        foreach (HexEdge edge in _sim.Map.Roads) yield return edge;
        foreach (RoadSegment segment in _sim.Roads.Segments.Values)
        {
            if (segment.State == RoadSegmentState.Active)
                yield return segment.Edge;
        }
    }

    private HexEdge? NearestRoadEdge(Vector2 mouse, float maxDistance = -1f)
    {
        if (_sim is null || _projection is null) return null;

        HexEdge? best = null;
        float bestDistance = maxDistance > 0f ? maxDistance : _projection.ScreenHexRadius * 0.95f;
        foreach (HexEdge edge in AllActiveRoadEdges())
        {
            Vector2 a = _projection.HexToScreen(edge.A, 0.10f);
            Vector2 b = _projection.HexToScreen(edge.B, 0.10f);
            float distance = ScreenGeometry.DistanceToSegment(mouse, a, b);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = edge;
            }
        }
        return best;
    }

    // ------------------------------------------------------------- events / notices

    private void UpdateCaptureAndVictory()
    {
        if (_sim is null || _hud is null) return;

        if (_sim.Winner is { } winner)
        {
            _hud.SetCapture(string.Empty, 0f, TokenArt.Gold);
            _hud.SetVictory(winner == _localFaction ? "VICTORY" : "DEFEAT");
            SaveReplayNow();
            return;
        }

        Building? captureBuilding = null;
        foreach (Building building in _sim.Buildings)
        {
            if (building.CaptureProgressTicks <= 0) continue;
            if (captureBuilding is null || building.Id < captureBuilding.Id)
                captureBuilding = building;
        }

        Extractor? captureExtractor = null;
        foreach (Extractor extractor in _sim.Extractors)
        {
            if (extractor.CaptureProgressTicks <= 0) continue;
            if (captureExtractor is null || extractor.Id < captureExtractor.Id)
                captureExtractor = extractor;
        }

        if (captureBuilding is null && captureExtractor is null)
        {
            _hud.SetCapture(string.Empty, 0f, TokenArt.Gold);
            return;
        }

        int progress;
        Faction owner;
        Faction capturer;
        string displayName;
        if (captureBuilding is not null)
        {
            progress = captureBuilding.CaptureProgressTicks;
            owner = captureBuilding.Owner;
            capturer = captureBuilding.CapturingFaction;
            displayName = captureBuilding.Def.Name;
        }
        else
        {
            progress = captureExtractor!.CaptureProgressTicks;
            owner = captureExtractor.Owner;
            capturer = captureExtractor.CapturingFaction;
            displayName = captureExtractor.Def.Resource == ResourceType.Timber
                ? "Logging post"
                : captureExtractor.Def.Name;
        }

        string ownerLabel = owner == _localFaction
            ? "YOUR"
            : OwnerLabel(owner).ToUpperInvariant();
        string name = $"{ownerLabel} {displayName.ToUpperInvariant()}";
        float fraction = (float)progress / _sim.Balance.Ai.CaptureTicks;
        Color color = capturer == _localFaction
            ? TokenArt.Gold
            : TokenArt.Danger;
        _hud.SetCapture(
            $"CAPTURING {name}  ·  {progress / (double)_sim.Balance.TicksPerSecond:0.0}s / " +
            $"{_sim.Balance.Ai.CaptureTicks / (double)_sim.Balance.TicksPerSecond:0.0}s",
            fraction,
            color);
    }

    private void RestartMatch()
    {
        if (_netClient is not null)
        {
            _netClient.SendRematchRequest();
            ShowNotice("Rematch requested - waiting for the opponent...", ConfirmColor, 3.0);
            RefreshDebugText();
            return;
        }

        if (!_replaySaved) SaveReplayNow(manual: true);
        GetTree().ReloadCurrentScene();
    }

    private void SaveReplayNow(bool manual = false)
    {
        if (_recorder is null || _sim is null) return;
        if (!manual && _replaySaved) return;

        string directory = ProjectSettings.GlobalizePath("user://replays");
        System.IO.Directory.CreateDirectory(directory);
        string result = _netMatchResult
            ?? (_sim.Winner == _localFaction ? "victory"
                : _sim.Winner == _enemyFaction ? "defeat"
                : manual ? "manual" : "incomplete");
        string path = System.IO.Path.Combine(directory,
            $"replay-{_mapKey}-{_sim.Seed}-{_sim.TickCount}.json");
        _recorder.Save(path, result);
        if (!manual) _replaySaved = true;
        ShowNotice($"Replay saved · {path}", ConfirmColor, 4.0);
    }

    private void HandleEvents()
    {
        if (_sim is null || _hud is null) return;

        while (_lastEventCount < _sim.Events.Count)
        {
            SimEvent simEvent = _sim.Events[_lastEventCount++];
            (string text, Color color) = simEvent.Kind switch
            {
                SimEventKind.WagonDestroyed when simEvent.Faction == _localFaction =>
                    ("A shipment wagon was lost — cargo dropped.", NoticeColor),
                SimEventKind.WagonDestroyed =>
                    ("Enemy wagon destroyed — cargo dropped.", ConfirmColor),
                SimEventKind.SquadHungry =>
                    ($"{simEvent.Subject} is hungry.", BuildWarnColor),
                SimEventKind.SquadStarving =>
                    ($"{simEvent.Subject} is starving!", NoticeColor),
                SimEventKind.SquadDied when simEvent.Faction == _localFaction =>
                    ($"{simEvent.Subject} was lost.", NoticeColor),
                SimEventKind.SquadDied =>
                    ($"Enemy {simEvent.Subject} was destroyed.", ConfirmColor),
                SimEventKind.BattleStarted =>
                    (BattleStartText(simEvent), BuildWarnColor),
                SimEventKind.RecruitCompleted =>
                    ($"{simEvent.Subject} ready at the town.", ConfirmColor),
                SimEventKind.BuildingDestroyed when simEvent.Faction == _localFaction =>
                    ($"{simEvent.Subject} was destroyed!", NoticeColor),
                SimEventKind.BuildingDestroyed =>
                    ($"Enemy {simEvent.Subject} destroyed.", ConfirmColor),
                SimEventKind.BuildingCaptured when simEvent.Faction == _localFaction =>
                    ($"Captured {simEvent.Subject}!", ConfirmColor),
                SimEventKind.BuildingCaptured =>
                    ($"Your {simEvent.Subject} was captured!", NoticeColor),
                SimEventKind.RoadCaptured when simEvent.Faction == _localFaction =>
                    ("Road captured — you can use it now.", ConfirmColor),
                SimEventKind.RoadCaptured =>
                    ("Enemy captured a road segment.", NoticeColor),
                SimEventKind.MatchWon =>
                    (simEvent.Faction == _localFaction ? "Victory!" : "Defeat!", TokenArt.Gold),
                SimEventKind.DropArrived =>
                    ("Drop point delivered — waiting for a friendly squad.", BuildWarnColor),
                SimEventKind.DropAccepted =>
                    ("Drop accepted — a nearby squad can build a camp.", ConfirmColor),
                SimEventKind.DropReturned =>
                    ("No squad met the drop — supplies returning.", BuildWarnColor),
                SimEventKind.DropWagonDestroyed when simEvent.Faction == _localFaction =>
                    ("A drop wagon was lost — cargo dropped.", NoticeColor),
                SimEventKind.DropWagonDestroyed =>
                    ("Enemy drop wagon destroyed — cargo dropped.", ConfirmColor),
                SimEventKind.CampStarted =>
                    ("Camp construction started.", ConfirmColor),
                SimEventKind.CampCompleted =>
                    ("Camp completed.", ConfirmColor),
                SimEventKind.UpgradeStarted =>
                    ($"Upgrading to {simEvent.Subject}.", ConfirmColor),
                SimEventKind.UpgradeCompleted =>
                    ($"Upgrade complete: {simEvent.Subject}.", ConfirmColor),
                SimEventKind.RoadDestroyed when simEvent.Faction == _localFaction =>
                    ("A road segment was destroyed!", NoticeColor),
                SimEventKind.RoadDestroyed =>
                    ("Enemy road segment destroyed.", ConfirmColor),
                SimEventKind.RoadCompleted when simEvent.Faction == _localFaction =>
                    ("Road complete.", ConfirmColor),
                _ => (string.Empty, NoticeColor),
            };

            if (text.Length > 0)
                ShowNotice(text, color, 3.0);

            if (simEvent.Kind == SimEventKind.BattleStarted)
                MaybeAutoSlow();

            switch (simEvent.Kind)
            {
                case SimEventKind.SquadDied:
                    _combatFx?.AddDeath(simEvent.Position, simEvent.Faction);
                    break;
                case SimEventKind.BuildingDestroyed:
                    _combatFx?.AddDeath(simEvent.Position, simEvent.Faction, big: true);
                    break;
            }
        }
    }

    private string BattleStartText(SimEvent simEvent)
    {
        Battle? battle = _sim?.Battles.FirstOrDefault(b => b.Center == simEvent.Position);
        if (battle is null) return "A battle has started.";

        Vector2 screen = _projection?.HexToScreen(battle.Center) ?? Vector2.Zero;
        Vector2 view = GetViewportRect().Size;
        bool offScreen = screen.X < 0f || screen.Y < 0f ||
                         screen.X > view.X || screen.Y > view.Y;
        string text = $"Battle: {battle.PlayerCount} vs {battle.EnemyCount}";
        return offScreen ? $"{text} (off-screen · G to jump)" : text;
    }

    private void ShowNotice(string text, Color color, double seconds = 2.5)
    {
        _hud?.SetNotice(text, color);
        _noticeTimer = seconds;
    }

    private void UpdateNotice(double delta)
    {
        if (_noticeTimer <= 0) return;

        _noticeTimer -= delta;
        if (_noticeTimer <= 0)
        {
            _noticeTimer = 0;
            _hud?.SetNotice(string.Empty, NoticeColor);
        }
    }

    private static Rect2 RectFromPoints(Vector2 a, Vector2 b)
    {
        var min = new Vector2(Mathf.Min(a.X, b.X), Mathf.Min(a.Y, b.Y));
        var max = new Vector2(Mathf.Max(a.X, b.X), Mathf.Max(a.Y, b.Y));
        return new Rect2(min, max - min);
    }

    private void MaybeTakeScreenshot()
    {
        if (_screenshotPath.Length == 0) return;

        _screenshotFrames++;
        if (_screenshotFrames < 10) return;

        Image image = GetViewport().GetTexture().GetImage();
        Error error = image.SavePng(_screenshotPath);
        if (error != Error.Ok)
            GD.PushError($"Screenshot failed: {error}");
        else
            GD.Print($"Screenshot saved to {_screenshotPath}");

        _screenshotPath = string.Empty;
        GetTree().Quit();
    }
}
