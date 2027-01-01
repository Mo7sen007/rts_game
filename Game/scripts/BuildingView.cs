using BreadAndPowder.Sim;
using Godot;
using System;

namespace BreadAndPowder.Game;

/// <summary>
/// Draws compact screen-space building markers above the 3D building models:
/// a team-ringed badge with a distinct type glyph and accent colour, stock
/// bars, construction/upgrade progress, the drop-point gold ring and crate
/// pip, the linked status dot and a small needs-route warning icon on the
/// player's own unconnected buildings. Also draws the build-mode ghost.
/// </summary>
public sealed partial class BuildingView : Node2D
{
    private const float BarWidth = 36f;
    private const float DefaultPickRadius = 26f;

    private Simulation? _sim;
    private long _lastTick = -1;
    private int _lastViewRev = -1;
    private MapProjection? _projection;
    private BuildPreview? _ghost;
    private int _selectedBuildingId;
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

    public void SetGhost(BuildPreview? preview)
    {
        _ghost = preview;
        QueueRedraw();
    }

    public void SetSelected(int buildingId)
    {
        if (_selectedBuildingId == buildingId) return;
        _selectedBuildingId = buildingId;
        QueueRedraw();
    }

    /// <summary>Lift above the tile ground so the badge floats above the 3D model.</summary>
    public static float BadgeLift(Building building) => BadgeLift(building.Def.Key, building.IsComplete);

    public static float BadgeLift(string key, bool complete)
    {
        if (!complete) return 0.25f;
        return key switch
        {
            "town" => 0.80f,
            "settlement" => 0.80f,
            "warehouse" => 0.76f,
            "depot" => 0.78f,
            "camp" => 0.94f,
            "drop_point" => 0.62f,
            "siege_workshop" => 0.86f,
            _ => 0.72f,
        };
    }

    public static Vector2 BadgeScreen(MapProjection projection, Building building) =>
        projection.HexToScreen(building.Position, BadgeLift(building));

    public static float PickRadius(Building building) =>
        building.Def.IsCapital ? DefaultPickRadius + 4f : DefaultPickRadius;

    /// <summary>
    /// Click score for a building under the tilted camera. The badge floats above
    /// the 3D model and the offset grows with zoom, so picking uses the whole
    /// screen-space column from the tile base to the badge instead of two circles.
    /// A score of 1 or less means the cursor is on the model.
    /// </summary>
    public static float PickScore(MapProjection projection, Building building, Vector2 screen)
    {
        Vector2 baseCenter = projection.HexToScreen(building.Position, 0.10f);
        Vector2 badge = BadgeScreen(projection, building);
        float radius = Mathf.Max(PickRadius(building), projection.ScreenHexRadius * 0.55f);
        return SegmentDistance(screen, baseCenter, badge) / radius;
    }

    /// <summary>Distance from a point to the segment a-b.</summary>
    public static float SegmentDistance(Vector2 point, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float lengthSq = ab.LengthSquared();
        if (lengthSq <= 0.0001f) return point.DistanceTo(a);
        float t = Mathf.Clamp((point - a).Dot(ab) / lengthSq, 0f, 1f);
        return point.DistanceTo(a + ab * t);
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

        Font font = ThemeDB.FallbackFont;

        foreach (Building building in _sim.Buildings)
            DrawBuilding(building, font);

        if (_ghost is not null)
            DrawGhost(_ghost, font);
    }

    private void DrawBuilding(Building building, Font font)
    {
        Vector2 anchor = BadgeScreen(_projection!, building);
        Color team = TokenArt.Team(building.Owner);
        bool isTown = building.Def.IsSettlement;
        bool isDropPoint = building.Def.Key == "drop_point";
        bool complete = building.IsComplete;
        float radius = isTown ? 14f : 12f;
        bool selected = building.Id == _selectedBuildingId;
        Color accent = AccentFor(building.Def.Key);

        if (selected)
        {
            DrawCircle(anchor, radius + 6f, new Color(TokenArt.Gold.R, TokenArt.Gold.G, TokenArt.Gold.B, 0.16f));
            DrawArc(anchor, radius + 5f, 0f, Mathf.Tau, 26, TokenArt.Gold, 2.2f, true);
        }

        if (isDropPoint)
        {
            // Gold ring makes drop points unmistakable at fit zoom.
            DrawArc(anchor, radius + 4.5f, 0f, Mathf.Tau, 28,
                new Color(TokenArt.Gold.R, TokenArt.Gold.G, TokenArt.Gold.B, 0.92f), 2.2f, true);
        }

        if (!complete)
        {
            DrawCircle(anchor, radius, new Color(0.06f, 0.075f, 0.08f, 0.86f));
            TokenArt.DrawDashedCircle(this, anchor, radius + 1.5f, TokenArt.Warning, 2f, 10);
            TokenArt.DrawToolIcon(this, building.Def.Key, anchor, radius * 0.62f,
                new Color(accent.R, accent.G, accent.B, 0.72f));
            TokenArt.DrawBar(this,
                new Vector2(anchor.X - BarWidth * 0.5f, anchor.Y + radius + 6f),
                BarWidth, 5f, Progress(building), TokenArt.Warning);
            return;
        }

        DrawCircle(anchor + new Vector2(1f, 2f), radius + 1f, new Color(0f, 0f, 0f, 0.35f));
        DrawCircle(anchor, radius, TokenArt.Ink);
        DrawArc(anchor, radius, 0f, Mathf.Tau, 26, team, 2.6f, true);
        TokenArt.DrawToolIcon(this, building.Def.Key, anchor, radius * 0.68f, accent);

        float barTop = anchor.Y + radius + 6f;
        DrawStockBar(anchor, building, barTop);

        if (building.CaptureProgressTicks > 0 && _sim is not null)
        {
            int captureTicks = Math.Max(1, _sim.Balance.Ai.CaptureTicks);
            float fraction = Mathf.Clamp((float)building.CaptureProgressTicks / captureTicks, 0f, 1f);
            Color capturer = TokenArt.Team(building.CapturingFaction);
            DrawArc(anchor, radius + 4.5f, 0f, Mathf.Tau, 30,
                new Color(capturer.R, capturer.G, capturer.B, 0.24f), 2f, true);
            DrawArc(anchor, radius + 4.5f, -Mathf.Pi * 0.5f,
                -Mathf.Pi * 0.5f + Mathf.Tau * fraction, 30, capturer, 3.2f, true);
        }

        if (building.Health < building.MaxHealth)
        {
            float fraction = building.HealthFraction;
            Color hpColor = fraction > 0.5f
                ? TokenArt.Good
                : fraction > 0.25f
                    ? TokenArt.Warning
                    : TokenArt.Danger;
            TokenArt.DrawBar(
                this,
                new Vector2(anchor.X - BarWidth * 0.5f, anchor.Y - radius - 10f),
                BarWidth,
                4f,
                fraction,
                hpColor);
        }

        if (isTown && building.CurrentRecruit is { } recruit)
        {
            float fraction = recruit.TotalTicks <= 0
                ? 1f
                : 1f - (float)recruit.TicksRemaining / recruit.TotalTicks;
            TokenArt.DrawBar(
                this,
                new Vector2(anchor.X - BarWidth * 0.5f, barTop + 7f),
                BarWidth,
                3.5f,
                fraction,
                TokenArt.Gold);

            if (building.RecruitQueue.Count > 0)
            {
                Vector2 pip = anchor + new Vector2(-radius * 0.86f, -radius * 0.86f);
                DrawCircle(pip, 6.4f, TokenArt.Ink);
                DrawCircle(pip, 5f, TokenArt.Gold);
                TokenArt.DrawCenteredText(
                    this,
                    font,
                    building.RecruitQueue.Count.ToString(),
                    pip,
                    9,
                    TokenArt.Ink);
            }
        }

        if (isDropPoint)
        {
            if (building.IsUpgrading)
            {
                TokenArt.DrawBar(this,
                    new Vector2(anchor.X - BarWidth * 0.5f, barTop + 7f),
                    BarWidth, 4f, (float)building.UpgradeProgress, TokenArt.Gold);
            }
            else
            {
                TokenArt.DrawBar(this,
                    new Vector2(anchor.X - BarWidth * 0.5f, barTop + 7f),
                    BarWidth, 3.5f,
                    Mathf.Clamp(building.TimberStock / 30f, 0f, 1f),
                    TokenArt.TimberColor);

                if (WaitingDropWagon(building) is { } waiting)
                {
                    int total = _sim?.Balance.Logistics.DropOffWaitTicks ?? 0;
                    float remaining = total <= 0
                        ? 0f
                        : Mathf.Clamp((float)waiting.WaitTicksRemaining / total, 0f, 1f);
                    TokenArt.DrawBar(this,
                        new Vector2(anchor.X - BarWidth * 0.5f, barTop + 12f),
                        BarWidth, 3f, 1f - remaining, TokenArt.Gold);
                }
            }

            Vector2 pip = anchor + new Vector2(radius * 0.86f, -radius * 0.86f);
            TokenArt.DrawSupplyCrate(this, pip, 5.8f, TokenArt.Gold);
        }
        else
        {
            if (building.IsUpgrading)
            {
                TokenArt.DrawBar(this,
                    new Vector2(anchor.X - BarWidth * 0.5f, barTop + 7f),
                    BarWidth, 4f, (float)building.UpgradeProgress, TokenArt.Gold);
            }

            bool needsRoute = building.Owner == _localFaction &&
                              building.Def.Key is "warehouse" or "depot" or "camp" &&
                              !building.HasIncomingRoute;
            if (building.Def.Key != "siege_workshop" && !needsRoute)
                DrawStatusDot(anchor, radius, building.IsLinked);

            if (needsRoute)
            {
                Vector2 corner = anchor + new Vector2(radius * 0.86f, -radius * 0.86f);
                TokenArt.DrawNeedsRouteIcon(this, corner, 7.4f, TokenArt.Warning);
            }
        }
    }

    /// <summary>Distinct accent colour per building type so farms, camps, depots read apart.</summary>
    private static Color AccentFor(string key) => key switch
    {
        "town" => TokenArt.Gold,
        "settlement" => Color.FromHtml("ffe0a0"),
        "warehouse" => Color.FromHtml("ffd77a"),
        "depot" => Color.FromHtml("f0b56b"),
        "camp" => Color.FromHtml("e88a5a"),
        "siege_workshop" => Color.FromHtml("9fc7f0"),
        "drop_point" => TokenArt.Gold,
        "farm" => Color.FromHtml("a8e07a"),
        "lumber" => Color.FromHtml("d9b377"),
        "iron" => TokenArt.IronIconColor,
        _ => TokenArt.Paper,
    };

    private DropWagon? WaitingDropWagon(Building building)
    {
        if (_sim is null) return null;
        foreach (DropWagon wagon in _sim.DropWagons)
        {
            if (wagon.Phase == DropWagonPhase.Waiting && wagon.DropPointBuildingId == building.Id)
                return wagon;
        }
        return null;
    }

    private void DrawGhost(BuildPreview preview, Font font)
    {
        if (_projection is null) return;

        Vector2 center = _projection.HexToScreen(preview.Position, 0.42f);
        Color team = TokenArt.Team(preview.Owner);
        Color color = !preview.Legal
            ? TokenArt.Danger
            : preview.Linked ? team : TokenArt.Warning;

        Vector2[] tile = _projection.HexPolygonScreen(preview.Position, 0.07f, 0.02f);
        DrawColoredPolygon(tile, new Color(color.R, color.G, color.B, 0.16f));
        var closed = new Vector2[7];
        tile.CopyTo(closed, 0);
        closed[6] = closed[0];
        DrawPolyline(closed, new Color(color.R, color.G, color.B, 0.9f), 2.4f, true);

        const float half = 18f;
        TokenArt.DrawRoundedSquare(this, center + new Vector2(1f, 2f), half, 5f,
            new Color(0f, 0f, 0f, 0.35f), new Color(0, 0, 0, 0), 0f);
        TokenArt.DrawRoundedSquare(this, center, half, 5f,
            new Color(0.06f, 0.075f, 0.08f, 0.68f), color, 3.2f);
        TokenArt.DrawToolIcon(this, preview.Def.Key, center, half * 0.64f,
            new Color(TokenArt.Paper.R, TokenArt.Paper.G, TokenArt.Paper.B, 0.92f));

        if (!preview.Legal)
        {
            float arm = half * 0.62f;
            Vector2 a = center + new Vector2(-arm, -arm);
            Vector2 b = center + new Vector2(arm, arm);
            DrawLine(a, b, TokenArt.Danger, 4f, true);
            DrawLine(new Vector2(b.X, a.Y), new Vector2(a.X, b.Y), TokenArt.Danger, 4f, true);
        }
    }

    private void DrawStockBar(Vector2 center, Building building, float top)
    {
        float fraction = building.Def.FoodStock <= 0
            ? 0f
            : Mathf.Clamp((float)building.FoodStock / building.Def.FoodStock, 0f, 1f);
        TokenArt.DrawBar(
            this,
            new Vector2(center.X - BarWidth * 0.5f, top),
            BarWidth, 4.5f, fraction, TokenArt.FoodColor);
    }

    private void DrawStatusDot(Vector2 center, float radius, bool linked)
    {
        Vector2 position = center + new Vector2(radius * 0.86f, -radius * 0.86f);
        Color color = linked ? TokenArt.Good : TokenArt.Warning;
        DrawCircle(position, 5.2f, TokenArt.Ink);
        DrawCircle(position, 3.6f, color);
    }

    private static float Progress(Building building)
    {
        if (building.Def.BuildTicks <= 0) return 1f;
        return 1f - (float)building.ConstructionRemainingTicks / building.Def.BuildTicks;
    }
}
