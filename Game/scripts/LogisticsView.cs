using BreadAndPowder.Sim;
using Godot;
using System.Collections.Generic;
using System.Linq;

namespace BreadAndPowder.Game;

/// <summary>
/// Screen-space overlay for extractor type badges, buffer bars and a small
/// needs-route icon on the player's own unlinked extractors, loot crates,
/// inbound drop markers and the drop-target ghost. Extractors, wagons and drop
/// wagons themselves are 3D models drawn by WorldView3D.
/// </summary>
public sealed partial class LogisticsView : Node2D
{
    private Simulation? _sim;
    private long _lastTick = -1;
    private int _lastViewRev = -1;
    private MapProjection? _projection;
    private DropPreview? _dropGhost;
    private ExtractorPreview? _extractorGhost;
    private IReadOnlyList<int> _dropSources = System.Array.Empty<int>();
    private int _selectedDropSourceId;
    private Faction _localFaction = Faction.Player;

    public void SetLocalFaction(Faction faction)
    {
        if (_localFaction == faction) return;
        _localFaction = faction;
        QueueRedraw();
    }

    public void Initialize(Simulation sim, MapProjection projection)
    {
        _sim = sim;
        _projection = projection;
        QueueRedraw();
    }

    public void SetDropGhost(DropPreview? preview)
    {
        _dropGhost = preview;
        QueueRedraw();
    }

    public void SetExtractorGhost(ExtractorPreview? preview)
    {
        _extractorGhost = preview;
        QueueRedraw();
    }

    /// <summary>Highlights buildings that can dispatch a drop and the chosen one.</summary>
    public void SetDropSources(IReadOnlyList<int> sourceIds, int selectedId)
    {
        _dropSources = sourceIds;
        _selectedDropSourceId = selectedId;
        QueueRedraw();
    }

    public override void _Process(double delta)
    {
        if (PollNeedsRedraw()) QueueRedraw();
    }

    private bool PollNeedsRedraw()
    {
        if (_sim is null || _projection is null) return false;
        if (_sim.TickCount == _lastTick && _projection.ViewRevision == _lastViewRev) return false;
        _lastTick = _sim.TickCount;
        _lastViewRev = _projection.ViewRevision;
        return true;
    }

    public override void _Draw()
    {
        if (_sim is null || _projection is null) return;

        foreach (LootCrate crate in _sim.LootCrates)
            DrawLoot(crate);
        DrawDropSources();
        DrawDropTargetMarkers();
        foreach (Extractor extractor in _sim.Extractors)
            DrawExtractorOverlay(extractor);

        if (_dropGhost is not null)
            DrawDropGhost(_dropGhost);
        if (_extractorGhost is not null)
            DrawExtractorGhost(_extractorGhost);
    }

    public static Vector2 ExtractorBadgeScreen(MapProjection projection, Extractor extractor) =>
        projection.HexToScreen(extractor.Position, 0.12f) + new Vector2(0f, -25f);

    /// <summary>Click score over the extractor model column (tile base to badge).</summary>
    public static float PickScore(MapProjection projection, Extractor extractor, Vector2 screen)
    {
        Vector2 baseCenter = projection.HexToScreen(extractor.Position, 0.10f);
        Vector2 badge = ExtractorBadgeScreen(projection, extractor);
        float radius = Mathf.Max(24f, projection.ScreenHexRadius * 0.55f);
        return BuildingView.SegmentDistance(screen, baseCenter, badge) / radius;
    }

    private bool ExtractorNeedsRoute(Extractor extractor)
    {
        if (_sim is null) return false;
        return !_sim.Shipments.Any(s =>
            s.Source.IsExtractor && s.Source.ExtractorId == extractor.Id);
    }

    private void DrawExtractorOverlay(Extractor extractor)
    {
        if (_projection is null) return;

        Vector2 center = _projection.HexToScreen(extractor.Position, 0.12f);
        Vector2 badge = ExtractorBadgeScreen(_projection, extractor);

        if (!extractor.IsComplete)
        {
            DrawExtractorBadge(badge, extractor, dimmed: true);
            TokenArt.DrawBar(
                this,
                new Vector2(center.X - 17f, center.Y + 26f),
                34f,
                5f,
                extractor.ConstructionProgress,
                TokenArt.Warning);
            return;
        }

        DrawExtractorBadge(badge, extractor, dimmed: false);

        if (extractor.CaptureProgressTicks > 0 && _sim is not null)
        {
            int captureTicks = Mathf.Max(1, _sim.Balance.Ai.CaptureTicks);
            float fraction = Mathf.Clamp((float)extractor.CaptureProgressTicks / captureTicks, 0f, 1f);
            Color capturer = TokenArt.Team(extractor.CapturingFaction);
            DrawArc(badge, 14.5f, 0f, Mathf.Tau, 26,
                new Color(capturer.R, capturer.G, capturer.B, 0.24f), 2f, true);
            DrawArc(badge, 14.5f, -Mathf.Pi * 0.5f,
                -Mathf.Pi * 0.5f + Mathf.Tau * fraction, 26, capturer, 3.2f, true);
        }

        TokenArt.DrawBar(
            this,
            new Vector2(center.X - 17f, center.Y + 26f),
            34f,
            5f,
            (float)extractor.Buffer / extractor.Def.BufferCapacity,
            TokenArt.ResourceColor(extractor.Def.Resource));

        if (extractor.Owner == _localFaction && ExtractorNeedsRoute(extractor))
        {
            TokenArt.DrawNeedsRouteIcon(
                this,
                badge + new Vector2(11f, -8f),
                6.8f,
                TokenArt.Warning);
        }
    }

    /// <summary>Small team-ringed resource badge so farms, lumber camps and mines read apart.</summary>
    private void DrawExtractorBadge(Vector2 center, Extractor extractor, bool dimmed)
    {
        float radius = 10f;
        Color team = TokenArt.Team(extractor.Owner);
        DrawCircle(center + new Vector2(0f, 1.4f), radius + 1.2f, TokenArt.InkShadow);
        DrawCircle(center, radius, TokenArt.Ink);
        if (dimmed)
        {
            TokenArt.DrawDashedCircle(this, center, radius, TokenArt.Warning, 1.8f, 10);
            TokenArt.DrawResourceIcon(this, extractor.Def.Resource, center, 5.4f,
                new Color(TokenArt.ResourceIconColor(extractor.Def.Resource).R,
                    TokenArt.ResourceIconColor(extractor.Def.Resource).G,
                    TokenArt.ResourceIconColor(extractor.Def.Resource).B, 0.55f));
            return;
        }

        DrawArc(center, radius, 0f, Mathf.Tau, 22, team, 2.2f, true);
        TokenArt.DrawResourceIcon(
            this,
            extractor.Def.Resource,
            center,
            extractor.Def.Resource == ResourceType.Food ? 5.8f : 5.4f,
            TokenArt.ResourceIconColor(extractor.Def.Resource));
    }

    private void DrawLoot(LootCrate crate)
    {
        if (_projection is null) return;

        Vector2 center = _projection.HexToScreen(crate.Position, 0.10f);
        const float half = 11.5f;
        TokenArt.DrawRoundedSquare(this, center + new Vector2(1.5f, 2.5f), half, 3.5f,
            TokenArt.InkShadow, new Color(0, 0, 0, 0), 0f);
        TokenArt.DrawRoundedSquare(this, center, half, 3.5f,
            Color.FromHtml("5d4426"), Color.FromHtml("dcb56c"), 2.4f);

        DrawLine(center + new Vector2(-half + 2.5f, 0f), center + new Vector2(half - 2.5f, 0f),
            new Color(0.18f, 0.12f, 0.06f, 0.55f), 1.5f, true);

        bool food = crate.Food > 0;
        bool timber = crate.Timber > 0;
        if (food && timber)
        {
            TokenArt.DrawFoodIcon(this, center + new Vector2(-4.9f, -1.5f), 4.0f, TokenArt.FoodIconColor);
            TokenArt.DrawTimberIcon(this, center + new Vector2(4.9f, 2.5f), 4.0f, TokenArt.TimberIconColor);
        }
        else if (food)
        {
            TokenArt.DrawFoodIcon(this, center, 5.6f, TokenArt.FoodIconColor);
        }
        else if (timber)
        {
            TokenArt.DrawTimberIcon(this, center, 5.2f, TokenArt.TimberIconColor);
        }
    }

    private void DrawDropSources()
    {
        if (_sim is null || _projection is null || _dropSources.Count == 0) return;

        foreach (int id in _dropSources)
        {
            Building? building = _sim.GetBuilding(id);
            if (building is null) continue;

            Vector2 center = BuildingView.BadgeScreen(_projection, building);
            bool selected = id == _selectedDropSourceId;
            if (selected)
            {
                DrawCircle(center, 25f, new Color(TokenArt.Gold.R, TokenArt.Gold.G, TokenArt.Gold.B, 0.14f));
                TokenArt.DrawSupplyCrate(this, center + new Vector2(0f, -30f), 6f, TokenArt.Gold);
            }

            TokenArt.DrawDashedCircle(
                this,
                center,
                selected ? 25f : 21f,
                selected
                    ? TokenArt.Gold
                    : new Color(TokenArt.Gold.R, TokenArt.Gold.G, TokenArt.Gold.B, 0.7f),
                selected ? 2.8f : 2f,
                14);
        }
    }

    private void DrawDropTargetMarkers()
    {        if (_sim is null || _projection is null) return;

        foreach (DropWagon wagon in _sim.DropWagons)
        {
            // Only an in-flight drop draws a target here; a delivered drop point is a
            // building marker (with its own wait bar) drawn by BuildingView.
            if (wagon.Phase != DropWagonPhase.Outbound) continue;

            Vector2 center = _projection.HexToScreen(wagon.Target, 0.10f);
            TokenArt.DrawDashedRoundedSquare(this, center, 17f, 6f, TokenArt.Gold, 2.6f);
            TokenArt.DrawSupplyCrate(this, center - new Vector2(0f, 2f), 8f, TokenArt.Gold, incoming: true);
        }
    }

    private void DrawExtractorGhost(ExtractorPreview preview)
    {
        if (_projection is null) return;

        Color color = preview.Legal ? TokenArt.Good : TokenArt.Danger;
        Vector2 center = _projection.HexToScreen(preview.Position, 0.10f);
        Vector2[] polygon = _projection.HexPolygonScreen(preview.Position, 0.06f, 0.02f);
        DrawColoredPolygon(polygon,
            new Color(color.R, color.G, color.B, preview.Legal ? 0.18f : 0.22f));
        var closed = new Vector2[7];
        polygon.CopyTo(closed, 0);
        closed[6] = closed[0];
        DrawPolyline(closed, color, 2.6f, true);

        TokenArt.DrawResourceIcon(
            this, preview.Def.Resource, center,
            preview.Def.Resource == ResourceType.Food ? 9f : 8f);

        if (!preview.Legal)
        {
            float arm = 10f;
            DrawLine(center + new Vector2(-arm, -arm), center + new Vector2(arm, arm), TokenArt.Danger, 3f, true);
            DrawLine(center + new Vector2(-arm, arm), center + new Vector2(arm, -arm), TokenArt.Danger, 3f, true);
        }
    }

    private void DrawDropGhost(DropPreview preview)
    {
        if (_projection is null || _sim is null) return;

        Color color = preview.Legal ? TokenArt.Gold : TokenArt.Danger;
        Vector2 target = _projection.HexToScreen(preview.Target, 0.10f);
        DrawColoredPolygon(_projection.HexPolygonScreen(preview.Target, 0.06f, 0.02f),
            new Color(color.R, color.G, color.B, 0.16f));
        TokenArt.DrawDashedRoundedSquare(this, target, 17f, 6f, color, 2.6f);
        TokenArt.DrawSupplyCrate(this, target - new Vector2(0f, 2f), 8f, color, incoming: true);

        if (preview.Legal && preview.Path is not null && preview.Source is not null)
        {
            var points = new List<Vector2>
            {
                _projection.HexToScreen(preview.Source.Position, 0.12f),
            };
            foreach (Hex step in preview.Path.Path)
                points.Add(_projection.HexToScreen(step, 0.12f));
            if (points.Count >= 2)
            {
                var route = new Color(color.R, color.G, color.B, 0.55f);
                DrawPolyline(points.ToArray(), route, 3f, true);
            }
        }
    }
}
