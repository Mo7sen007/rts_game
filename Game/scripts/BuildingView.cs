using BreadAndPowder.Sim;
using Godot;
using System;

namespace BreadAndPowder.Game;

/// <summary>
/// Draws buildings as team-bordered squares with their letter, plus the
/// build-mode ghost. Small bars below show stock, drop-point timber,
/// construction progress and upgrade progress.
/// </summary>
public sealed partial class BuildingView : Node2D
{
    public const float RegularHalf = 20f;
    public const float TownHalf = 24f;
    private const float BarWidth = 38f;

    public static float HalfFor(Building building) =>
        building.Def.Key == "town" ? TownHalf : RegularHalf;

    private Simulation? _sim;
    private HexMapView? _mapView;
    private BuildPreview? _ghost;

    public void Initialize(Simulation sim, HexMapView mapView)
    {
        _sim = sim;
        _mapView = mapView;
        QueueRedraw();
    }

    public void SetGhost(BuildPreview? preview)
    {
        _ghost = preview;
        QueueRedraw();
    }

    public override void _Process(double delta)
    {
        if (_sim is not null) QueueRedraw();
    }

    public override void _Draw()
    {
        if (_sim is null || _mapView is null) return;

        Font font = ThemeDB.FallbackFont;

        foreach (Building building in _sim.Buildings)
            DrawBuilding(building, font);

        if (_ghost is not null)
            DrawGhost(_ghost, font);
    }

    private void DrawBuilding(Building building, Font font)
    {
        if (_mapView is null) return;

        Vector2 center = _mapView.HexToWorld(building.Position);
        Color team = TokenArt.Team(building.Owner);
        bool isTown = building.Def.Key == "town";
        float half = isTown ? TownHalf : RegularHalf;
        bool complete = building.IsComplete;

        DrawRoundedSquareShadow(center, half);

        if (!complete)
        {
            float progress = Progress(building);
            TokenArt.DrawRoundedSquare(this, center, half, 6f, new Color(0.06f, 0.075f, 0.08f, 0.86f), new Color(0, 0, 0, 0), 0f);
            TokenArt.DrawDashedRoundedSquare(this, center, half, 6f, TokenArt.Warning, 2.6f);
            TokenArt.DrawCenteredText(this, font, building.Def.Letter.ToString(), center,
                isTown ? 22 : 19, new Color(TokenArt.Paper.R, TokenArt.Paper.G, TokenArt.Paper.B, 0.62f));
            TokenArt.DrawBar(this, new Vector2(center.X - BarWidth * 0.5f, center.Y + half + 7f),
                BarWidth, 5f, progress, TokenArt.Warning);
            return;
        }

        TokenArt.DrawRoundedSquare(this, center, half, 6f, TokenArt.Ink, team, isTown ? 5f : 4.2f);
        if (isTown)
        {
            TokenArt.DrawRoundedSquare(this, center, half - 5.5f, 3.5f, new Color(0, 0, 0, 0),
                new Color(team.R, team.G, team.B, 0.45f), 1.6f);
        }

        TokenArt.DrawCenteredText(this, font, building.Def.Letter.ToString(), center,
            isTown ? 22 : 19, TokenArt.Paper);

        bool isDropPoint = building.Def.Key == "drop_point";
        if (isDropPoint)
        {
            // Gold ring makes delivered drop points unmistakable at fit zoom.
            DrawArc(center, half + 4.5f, 0f, Mathf.Tau, 34,
                new Color(TokenArt.Gold.R, TokenArt.Gold.G, TokenArt.Gold.B, 0.92f), 2.6f, true);
        }

        float barTop = center.Y + half + 7f;
        DrawStockBar(center, building, barTop);

        if (isDropPoint)
        {
            if (building.IsUpgrading)
            {
                // Camp conversion bar replaces the timber bar while it runs.
                TokenArt.DrawBar(
                    this,
                    new Vector2(center.X - BarWidth * 0.5f, barTop + 8f),
                    BarWidth, 4f,
                    (float)building.UpgradeProgress,
                    TokenArt.Gold);
            }
            else
            {
                TokenArt.DrawBar(
                    this,
                    new Vector2(center.X - BarWidth * 0.5f, barTop + 8f),
                    BarWidth, 3.5f,
                    Mathf.Clamp(building.TimberStock / 30f, 0f, 1f),
                    TokenArt.TimberColor);

                if (WaitingDropWagon(building) is { } waiting)
                {
                    int total = _sim?.Balance.Logistics.DropOffWaitTicks ?? 0;
                    float remaining = total <= 0
                        ? 0f
                        : Mathf.Clamp((float)waiting.WaitTicksRemaining / total, 0f, 1f);
                    TokenArt.DrawBar(
                        this,
                        new Vector2(center.X - BarWidth * 0.5f, barTop + 13f),
                        BarWidth, 3f, 1f - remaining, TokenArt.Gold);
                }
            }

            // Crate pip instead of a linked pip: the same crate glyph used for inbound drops.
            Vector2 pip = center + new Vector2(half * 0.86f, -half * 0.86f);
            TokenArt.DrawSupplyCrate(this, pip, 6.5f, TokenArt.Gold);
        }
        else
        {
            if (building.IsUpgrading)
            {
                TokenArt.DrawBar(
                    this,
                    new Vector2(center.X - BarWidth * 0.5f, barTop + 8f),
                    BarWidth, 4f,
                    (float)building.UpgradeProgress,
                    TokenArt.Gold);
            }

            DrawStatusDot(center, half, building.IsLinked);
        }

        if (building.Def.Key is "warehouse" or "depot" or "camp" && !building.HasIncomingRoute)
            DrawNeedsRouteBadge(center, half, font);
    }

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

    /// <summary>Completed supply buildings without any incoming shipment show this badge.</summary>
    private void DrawNeedsRouteBadge(Vector2 center, float half, Font font)
    {
        const string text = "needs route";
        const int fontSize = 12;
        Vector2 size = font.GetStringSize(text, HorizontalAlignment.Left, -1, fontSize);
        float width = size.X + 14f;
        const float height = 18f;
        Vector2 badge = new(center.X, center.Y - half - 17f);
        var rect = new Rect2(badge.X - width * 0.5f, badge.Y - height * 0.5f, width, height);
        Vector2[] path = TokenArt.RoundedRectPath(rect, 5f);
        var fill = new Vector2[path.Length - 1];
        Array.Copy(path, fill, fill.Length);
        DrawColoredPolygon(fill, new Color(0.10f, 0.08f, 0.05f, 0.93f));
        DrawPolyline(path, TokenArt.Warning, 1.8f, true);
        TokenArt.DrawCenteredText(this, font, text, badge, fontSize, Color.FromHtml("ffd9a0"));
        DrawLine(
            badge + new Vector2(0f, height * 0.5f),
            center + new Vector2(0f, -half - 2f),
            new Color(TokenArt.Warning.R, TokenArt.Warning.G, TokenArt.Warning.B, 0.8f),
            1.6f,
            true);
    }

    private void DrawGhost(BuildPreview preview, Font font)
    {
        if (_mapView is null) return;

        Vector2 center = _mapView.HexToWorld(preview.Position);
        float half = RegularHalf;
        Color team = TokenArt.Team(preview.Owner);
        Color color = !preview.Legal
            ? TokenArt.Danger
            : preview.Linked ? team : TokenArt.Warning;

        DrawRoundedSquareShadow(center, half);
        TokenArt.DrawRoundedSquare(
            this, center, half, 6f,
            new Color(0.06f, 0.075f, 0.08f, 0.62f), color, 3.6f);
        TokenArt.DrawCenteredText(this, font, preview.Def.Letter.ToString(), center, 19,
            new Color(TokenArt.Paper.R, TokenArt.Paper.G, TokenArt.Paper.B, 0.86f));

        if (!preview.Legal)
        {
            // A cross makes an invalid hex unmistakable even when the tooltip is missed.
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
            BarWidth, 5f, fraction, TokenArt.FoodColor);
    }

    private void DrawRoundedSquareShadow(Vector2 center, float half)
    {
        TokenArt.DrawRoundedSquare(
            this, center + new Vector2(2f, 3.5f), half, 6f,
            TokenArt.InkShadow, new Color(0, 0, 0, 0), 0f);
    }

    private void DrawStatusDot(Vector2 center, float half, bool linked)
    {
        Vector2 position = center + new Vector2(half * 0.86f, -half * 0.86f);
        Color color = linked ? TokenArt.Good : TokenArt.Warning;
        DrawCircle(position, 6f, TokenArt.Ink);
        DrawCircle(position, 4.1f, color);
    }

    private static float Progress(Building building)
    {
        if (building.Def.BuildTicks <= 0) return 1f;
        return 1f - (float)building.ConstructionRemainingTicks / building.Def.BuildTicks;
    }
}
