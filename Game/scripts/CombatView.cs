using BreadAndPowder.Sim;
using Godot;
using System.Collections.Generic;
using System.Linq;

namespace BreadAndPowder.Game;

/// <summary>
/// Screen-space battle banners. Each engaged cluster gets a floating banner with
/// a live two-colour strength bar, side counts and a pointer to the fight. The
/// banner rects are also the hit targets for the "why is this side winning"
/// tooltip built by GameRoot.
/// </summary>
public sealed partial class CombatView : Node2D
{
    private const float BannerWidth = 138f;
    private const float BannerHeight = 34f;
    private const float BannerLift = 0.72f;

    private Simulation? _sim;
    private long _lastTick = -1;
    private int _lastViewRev = -1;
    private MapProjection? _projection;
    private double _pulse;
    private readonly List<(Battle Battle, Rect2 Rect)> _bannerLayoutScratch = new();
    private long _layoutTick = -1;
    private int _layoutViewRev = -1;

    public void Initialize(Simulation sim, MapProjection projection)
    {
        _sim = sim;
        _projection = projection;
        QueueRedraw();
    }

    public override void _Process(double delta)
    {
        _pulse += delta;
        bool dirty = PollNeedsRedraw();
        if (_sim is { Battles.Count: > 0 })
            dirty = true; // contact markers pulse while a fight is live
        if (dirty) QueueRedraw();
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
        foreach ((Battle battle, Rect2 rect) in LayoutBanners())
        {
            Vector2 centroid = Centroid(battle);
            DrawContactMarker(centroid, font);
            DrawEdgeContact(centroid, font);
            DrawBanner(battle, rect, centroid, font);
        }
    }

    /// <summary>Battle whose banner is under the screen position, if any.</summary>
    public Battle? PickBattle(Vector2 screen)
    {
        if (_sim is null || _projection is null) return null;

        foreach ((Battle battle, Rect2 rect) in LayoutBanners())
        {
            if (rect.Grow(4f).HasPoint(screen)) return battle;
        }
        return null;
    }

    /// <summary>Banner rects, shifted upward when two fights are close together.</summary>
    private List<(Battle Battle, Rect2 Rect)> LayoutBanners()
    {
        if (_sim is null || _projection is null) return _bannerLayoutScratch;
        if (_sim.TickCount == _layoutTick &&
            _projection.ViewRevision == _layoutViewRev)
            return _bannerLayoutScratch;

        _layoutTick = _sim.TickCount;
        _layoutViewRev = _projection.ViewRevision;
        _bannerLayoutScratch.Clear();

        foreach (Battle battle in _sim.Battles)
        {
            if (battle.ParticipantIds.Count == 0) continue;
            Rect2 rect = BannerRect(Centroid(battle));
            int guard = 0;
            while (guard++ < 8 && _bannerLayoutScratch.Exists(other => other.Rect.Intersects(rect)))
                rect.Position -= new Vector2(0f, BannerHeight + 6f);
            _bannerLayoutScratch.Add((battle, rect));
        }

        return _bannerLayoutScratch;
    }

    public Vector2 Centroid(Battle battle)
    {
        if (_sim is null || _projection is null) return Vector2.Zero;

        Vector2 sum = Vector2.Zero;
        int count = 0;
        foreach (int id in battle.ParticipantIds)
        {
            Squad? squad = _sim.GetSquad(id);
            if (squad is null) continue;
            sum += _projection.HexToScreen(squad.Position, BannerLift);
            count++;
        }
        return count == 0 ? _projection.HexToScreen(battle.Center, BannerLift) : sum / count;
    }

    private static Rect2 BannerRect(Vector2 centroid) => new(
        centroid.X - BannerWidth * 0.5f,
        centroid.Y - 62f,
        BannerWidth,
        BannerHeight);

    /// <summary>
    /// Unmissable contact marker: a pulsing double ring and crossed swords at
    /// the fight itself, plus a CONTACT label below it.
    /// </summary>
    private void DrawContactMarker(Vector2 center, Font font)
    {
        float pulse = 0.5f + 0.5f * Mathf.Sin((float)_pulse * 5f);
        float radius = 26f + 10f * pulse;
        Color gold = TokenArt.Gold;

        DrawCircle(center, radius, new Color(gold.R, gold.G, gold.B, 0.08f));
        DrawArc(center, radius, 0f, Mathf.Tau, 30,
            new Color(gold.R, gold.G, gold.B, 0.55f + 0.25f * pulse), 2.6f, true);
        DrawArc(center, 11f, 0f, Mathf.Tau, 20,
            new Color(TokenArt.Danger.R, TokenArt.Danger.G, TokenArt.Danger.B, 0.9f), 2.2f, true);
        TokenArt.DrawCrossedSwords(this, center, 7.5f, TokenArt.Paper);

        TokenArt.DrawCenteredText(
            this, font, "CONTACT", center + new Vector2(0f, 46f), 12, gold, outline: 4);
    }

    /// <summary>Screen-edge CONTACT badge when the fight is outside the view.</summary>
    private void DrawEdgeContact(Vector2 world, Font font)
    {
        Vector2 view = GetViewportRect().Size;
        const float margin = 54f;
        if (world.X >= margin && world.X <= view.X - margin &&
            world.Y >= margin && world.Y <= view.Y - margin)
            return;

        Vector2 center = view * 0.5f;
        Vector2 direction = (world - center).Normalized();
        if (direction == Vector2.Zero) direction = Vector2.Down;

        var point = new Vector2(
            Mathf.Clamp(world.X, margin, view.X - margin),
            Mathf.Clamp(world.Y, margin, view.Y - margin));

        Color gold = TokenArt.Gold;
        DrawCircle(point, 18f, new Color(0.04f, 0.05f, 0.06f, 0.9f));
        DrawArc(point, 18f, 0f, Mathf.Tau, 24, gold, 2.2f, true);
        TokenArt.DrawCrossedSwords(this, point, 6f, TokenArt.Paper);

        Vector2 tip = point + direction * 26f;
        Vector2 side = new(-direction.Y, direction.X);
        DrawColoredPolygon(new[]
        {
            tip,
            point + direction * 12f + side * 7f,
            point + direction * 12f - side * 7f,
        }, gold);

        TokenArt.DrawCenteredText(
            this, font, "CONTACT", point - direction * 30f, 11, gold, outline: 3);
    }

    private void DrawBanner(Battle battle, Rect2 rect, Vector2 centroid, Font font)
    {
        Color player = TokenArt.PlayerTeam;
        Color enemy = TokenArt.EnemyTeam;
        int total = battle.PlayerHealth + battle.EnemyHealth;
        float playerFraction = total <= 0 ? 0.5f : (float)battle.PlayerHealth / total;

        // Pointer down to the fight.
        var pointer = new[]
        {
            new Vector2(centroid.X - 7f, rect.End.Y - 1f),
            new Vector2(centroid.X + 7f, rect.End.Y - 1f),
            new Vector2(centroid.X, rect.End.Y + 10f),
        };
        DrawColoredPolygon(pointer, new Color(0.04f, 0.05f, 0.06f, 0.9f));

        DrawColoredPolygon(TokenArt.RoundedRectPath(rect.Grow(3f), 8f), new Color(0f, 0f, 0f, 0.35f));
        Vector2[] path = TokenArt.RoundedRectPath(rect, 7f);
        var fill = new Vector2[path.Length - 1];
        System.Array.Copy(path, fill, fill.Length);
        DrawColoredPolygon(fill, new Color(0.045f, 0.055f, 0.065f, 0.93f));
        DrawPolyline(path, new Color(TokenArt.Gold.R, TokenArt.Gold.G, TokenArt.Gold.B, 0.55f), 1.6f, true);

        // Strength bar: blue from the left, red from the right.
        var bar = new Rect2(rect.Position + new Vector2(10f, 7f), new Vector2(rect.Size.X - 20f, 10f));
        DrawRect(new Rect2(bar.Position - new Vector2(1f, 1f), bar.Size + new Vector2(2f, 2f)), TokenArt.Ink);
        DrawRect(bar, new Color(0.10f, 0.12f, 0.13f, 0.95f));
        DrawRect(new Rect2(bar.Position, new Vector2(bar.Size.X * playerFraction, bar.Size.Y)),
            new Color(player.R, player.G, player.B, 0.95f));
        DrawRect(new Rect2(bar.Position + new Vector2(bar.Size.X * playerFraction, 0f),
                new Vector2(bar.Size.X * (1f - playerFraction), bar.Size.Y)),
            new Color(enemy.R, enemy.G, enemy.B, 0.95f));
        DrawLine(
            bar.Position + new Vector2(bar.Size.X * playerFraction, 0f),
            bar.Position + new Vector2(bar.Size.X * playerFraction, bar.Size.Y),
            TokenArt.Paper, 1.4f, true);

        string counts = $"{battle.PlayerCount} vs {battle.EnemyCount}";
        TokenArt.DrawCenteredText(
            this,
            font,
            counts,
            rect.Position + new Vector2(rect.Size.X * 0.5f, 26f),
            12,
            TokenArt.Paper);
        TokenArt.DrawCrossedSwords(
            this,
            rect.Position + new Vector2(16f, 25f),
            4.5f,
            new Color(TokenArt.Paper.R, TokenArt.Paper.G, TokenArt.Paper.B, 0.8f));
    }
}
