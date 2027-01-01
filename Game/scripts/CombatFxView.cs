using BreadAndPowder.Sim;
using Godot;
using System.Collections.Generic;

namespace BreadAndPowder.Game;

/// <summary>
/// Transient combat animation drawn in screen space over the 3D map: melee
/// clashes, arrow volleys, cavalry charges, rout bursts and death bursts. The
/// simulation writes one CombatStrike per attack per tick; this view only reads
/// those strikes and ages its own purely cosmetic effects.
/// </summary>
public sealed partial class CombatFxView : Node2D
{
    private enum FxKind
    {
        Melee,
        Arrow,
        Charge,
        Stone,
        Rout,
        Death,
        HitFlash,
    }

    private const int MaxEffects = 260;

    /// <summary>Global size multiplier for transient combat effects.</summary>
    private const float FxScale = 0.6f;

    private sealed class Effect
    {
        public FxKind Kind;
        public Hex From;
        public Hex To;
        public Faction Owner;
        public float Age;
        public float Life;
        public int Seed;
        public bool Big;
    }

    private MapProjection? _projection;
    private readonly List<Effect> _effects = new();

    public void Initialize(MapProjection projection)
    {
        _projection = projection;
    }

    /// <summary>Copies the attacks resolved this tick into cosmetic effects.</summary>
    public void AddStrikes(IReadOnlyList<CombatStrike> strikes)
    {
        foreach (CombatStrike strike in strikes)
        {
            FxKind kind = strike.Kind switch
            {
                CombatAttackKind.Arrow => FxKind.Arrow,
                CombatAttackKind.Charge => FxKind.Charge,
                CombatAttackKind.Catapult => FxKind.Stone,
                _ => FxKind.Melee,
            };
            Add(new Effect
            {
                Kind = kind,
                From = strike.From,
                To = strike.To,
                Owner = strike.AttackerOwner,
                Life = kind switch
                {
                    FxKind.Arrow => 0.42f,
                    FxKind.Stone => 0.5f,
                    FxKind.Charge => 0.32f,
                    _ => 0.22f,
                },
                Seed = strike.AttackerId * 31 + strike.TargetId,
            });

            // Every strike also flashes the point of impact.
            Add(new Effect
            {
                Kind = FxKind.HitFlash,
                From = strike.To,
                To = strike.To,
                Owner = strike.TargetOwner,
                Life = 0.14f,
                Seed = strike.TargetId * 17 + strike.AttackerId,
                Big = kind == FxKind.Charge || kind == FxKind.Stone,
            });
        }
    }

    /// <summary>Adds impact effects for attacks against buildings.</summary>
    public void AddBuildingStrikes(IReadOnlyList<BuildingStrike> strikes)
    {
        foreach (BuildingStrike strike in strikes)
        {
            bool stone = strike.Kind == CombatAttackKind.Catapult;
            Add(new Effect
            {
                Kind = stone ? FxKind.Stone : FxKind.Melee,
                From = strike.From,
                To = strike.To,
                Owner = strike.AttackerOwner,
                Life = stone ? 0.5f : 0.24f,
                Seed = strike.AttackerId * 37 + strike.BuildingId,
            });
            Add(new Effect
            {
                Kind = FxKind.HitFlash,
                From = strike.To,
                To = strike.To,
                Owner = strike.AttackerOwner,
                Life = 0.15f,
                Seed = strike.BuildingId * 19 + strike.AttackerId,
                Big = stone,
            });
        }
    }

    public void AddRout(Hex position, Faction owner) =>
        Add(new Effect { Kind = FxKind.Rout, From = position, To = position, Owner = owner, Life = 0.9f });

    public void AddDeath(Hex position, Faction owner, bool big = false) =>
        Add(new Effect
        {
            Kind = FxKind.Death,
            From = position,
            To = position,
            Owner = owner,
            Life = big ? 1.2f : 0.9f,
            Big = big,
        });

    private void Add(Effect effect)
    {
        if (_effects.Count >= MaxEffects)
            _effects.RemoveAt(0);
        _effects.Add(effect);
        QueueRedraw();
    }

    public override void _Process(double delta)
    {
        if (_effects.Count == 0) return;

        float dt = (float)delta;
        for (int i = _effects.Count - 1; i >= 0; i--)
        {
            _effects[i].Age += dt;
            if (_effects[i].Age >= _effects[i].Life)
                _effects.RemoveAt(i);
        }
        QueueRedraw();
    }

    public override void _Draw()
    {
        if (_projection is null) return;

        foreach (Effect effect in _effects)
        {
            float t = Mathf.Clamp(effect.Age / effect.Life, 0f, 1f);
            Vector2 from = _projection.HexToScreen(effect.From, 0.34f);
            Vector2 to = _projection.HexToScreen(effect.To, 0.34f);

            switch (effect.Kind)
            {
                case FxKind.Melee:
                    DrawClash(from, to, effect, t);
                    break;
                case FxKind.Charge:
                    DrawCharge(from, to, effect, t);
                    break;
                case FxKind.Arrow:
                    DrawVolley(from, to, effect, t);
                    break;
                case FxKind.Stone:
                    DrawStone(from, to, effect, t);
                    break;
                case FxKind.Rout:
                    DrawBurst(from, effect, t, TokenArt.Gold, ringOnly: true);
                    break;
                case FxKind.Death:
                    DrawBurst(from, effect, t, TokenArt.Danger, ringOnly: false);
                    break;
                case FxKind.HitFlash:
                    DrawHitFlash(to, effect, t);
                    break;
            }
        }
    }

    private void DrawHitFlash(Vector2 at, Effect effect, float t)
    {
        float alpha = 1f - t;
        float radius = (effect.Big ? 20f : 12f) * FxScale * (0.55f + 0.55f * t);
        DrawCircle(at, radius, new Color(1f, 0.98f, 0.9f, 0.32f * alpha));
        DrawArc(at, radius + (4f + 8f * t) * FxScale, 0f, Mathf.Tau, 20,
            new Color(1f, 1f, 1f, 0.7f * alpha), 1.8f, true);
    }

    private void DrawClash(Vector2 from, Vector2 to, Effect effect, float t)
    {
        float flicker = Mathf.Sin(t * Mathf.Pi);
        float alpha = 1f - t;
        Color team = TokenArt.Team(effect.Owner).Lightened(0.35f);

        Vector2 dir = to - from;
        if (dir.LengthSquared() > 1f)
        {
            dir = dir.Normalized();
            Vector2 perp = new(-dir.Y, dir.X);
            Vector2 start = to - dir * (16f * FxScale);
            DrawLine(start - perp * 7f * FxScale * flicker, to + perp * 9f * FxScale * flicker,
                new Color(team.R, team.G, team.B, alpha), 2.4f, true);
            DrawLine(start + perp * 7f * FxScale * flicker, to - perp * 9f * FxScale * flicker,
                new Color(1f, 1f, 1f, 0.65f * alpha), 1.2f, true);
        }

        DrawArc(to, (4f + 9f * flicker) * FxScale, 0f, Mathf.Tau, 16,
            new Color(1f, 0.96f, 0.82f, 0.7f * alpha), 1.6f, true);
        DrawSparks(to, effect.Seed, t, team, 4, 14f * FxScale);
    }

    private void DrawCharge(Vector2 from, Vector2 to, Effect effect, float t)
    {
        float alpha = 1f - t;
        Color team = TokenArt.Team(effect.Owner);
        Vector2 dir = to - from;
        if (dir.LengthSquared() < 1f) return;
        dir = dir.Normalized();
        Vector2 perp = new(-dir.Y, dir.X);

        // Dust trail behind the rider.
        for (int i = 0; i < 3; i++)
        {
            float back = (10f + i * 9f) * FxScale;
            Vector2 point = to - dir * back + perp * ((i % 2 == 0 ? 1f : -1f) * 4f * FxScale);
            DrawCircle(point, (7f - i * 1.5f) * FxScale * (1f - t * 0.4f),
                new Color(0.72f, 0.66f, 0.52f, 0.22f * alpha));
        }

        DrawLine(from.Lerp(to, 0.45f), to, new Color(team.R, team.G, team.B, 0.9f * alpha), 2.8f, true);
        DrawLine(to - dir * (4f * FxScale) - perp * (3f * FxScale),
            to + dir * (12f * FxScale), new Color(1f, 0.95f, 0.8f, alpha), 1.4f, true);
        DrawArc(to, (8f + 12f * t) * FxScale, 0f, Mathf.Tau, 20,
            new Color(TokenArt.Paper.R, TokenArt.Paper.G, TokenArt.Paper.B, 0.55f * alpha), 1.8f, true);
        if (t < 0.65f)
        {
            float impact = t / 0.65f;
            DrawCircle(to, 12f * FxScale * (1f - impact),
                new Color(1f, 0.92f, 0.72f, 0.5f * (1f - impact)));
            DrawSparks(to, effect.Seed, impact, TokenArt.Gold, 7, 30f * FxScale);
        }
    }

    private void DrawVolley(Vector2 from, Vector2 to, Effect effect, float t)
    {
        float distance = from.DistanceTo(to);
        if (distance < 8f) return;

        Vector2 control = (from + to) * 0.5f +
                          new Vector2(0f, -Mathf.Min(70f, distance * 0.4f) * FxScale);

        for (int i = 0; i < 3; i++)
        {
            float u = Mathf.Clamp(t * 1.45f - i * 0.16f, 0f, 1f);
            if (u <= 0f || u >= 1f) continue;

            Vector2 point = Quadratic(from, control, to, u);
            Vector2 ahead = Quadratic(from, control, to, Mathf.Min(1f, u + 0.04f));
            Vector2 dir = ahead - point;
            if (dir.LengthSquared() < 0.01f) continue;
            dir = dir.Normalized();
            Vector2 tip = point + dir * (7f * FxScale);
            Vector2 tail = point - dir * (9f * FxScale);

            DrawLine(tail, tip, new Color(0.56f, 0.44f, 0.28f, 0.9f), 1.3f, true);
            Vector2 perp = new(-dir.Y, dir.X);
            DrawColoredPolygon(new[]
            {
                tip,
                tip - dir * (4f * FxScale) + perp * (2.2f * FxScale),
                tip - dir * (4f * FxScale) - perp * (2.2f * FxScale),
            }, new Color(0.92f, 0.9f, 0.82f, 0.95f));
        }

        if (t > 0.65f)
        {
            float impact = (t - 0.65f) / 0.35f;
            DrawArc(to, (3f + 6f * impact) * FxScale, 0f, Mathf.Tau, 12,
                new Color(TokenArt.Paper.R, TokenArt.Paper.G, TokenArt.Paper.B, (1f - impact) * 0.5f),
                1.2f, true);
        }
    }

    private void DrawStone(Vector2 from, Vector2 to, Effect effect, float t)
    {
        float distance = from.DistanceTo(to);
        Vector2 control = (from + to) * 0.5f +
                          new Vector2(0f, -Mathf.Min(120f, distance * 0.85f) * FxScale);
        float u = Mathf.Clamp(t * 1.35f, 0f, 1f);
        Vector2 p = Quadratic(from, control, to, u);

        for (int i = 1; i <= 3; i++)
        {
            Vector2 trail = Quadratic(from, control, to, Mathf.Clamp(u - i * 0.05f, 0f, 1f));
            DrawCircle(trail, 3.1f - i * 0.6f, new Color(0.3f, 0.28f, 0.24f, 0.25f));
        }

        DrawCircle(p, 5.2f * FxScale, new Color(0.16f, 0.15f, 0.13f));
        DrawCircle(p - new Vector2(1f, 1f) * FxScale, 3.2f * FxScale,
            new Color(0.42f, 0.39f, 0.34f));

        if (u > 0.72f)
        {
            float impact = (u - 0.72f) / 0.28f;
            DrawArc(to, (4f + 14f * impact) * FxScale, 0f, Mathf.Tau, 18,
                new Color(0.55f, 0.5f, 0.42f, (1f - impact) * 0.7f), 1.8f, true);
            DrawSparks(to, effect.Seed, impact, new Color(0.5f, 0.46f, 0.38f), 6, 22f * FxScale);
        }
    }

    private void DrawBurst(Vector2 center, Effect effect, float t, Color color, bool ringOnly)
    {
        float alpha = 1f - t;
        float scale = (effect.Big ? 1.8f : 1f) * FxScale;
        float radius = (10f + 34f * t) * scale;
        DrawArc(center, radius, 0f, Mathf.Tau, 28,
            new Color(color.R, color.G, color.B, 0.65f * alpha), effect.Big ? 3.0f : 2.2f, true);

        if (ringOnly)
        {
            DrawArc(center, radius * 0.55f, 0f, Mathf.Tau, 20,
                new Color(TokenArt.Paper.R, TokenArt.Paper.G, TokenArt.Paper.B, 0.4f * alpha), 1.2f, true);
            return;
        }

        DrawSparks(center, effect.Seed, t, color, effect.Big ? 14 : 8,
            (effect.Big ? 52f : 30f) * FxScale);
        DrawLine(center + new Vector2(-7f, -7f) * FxScale, center + new Vector2(7f, 7f) * FxScale,
            new Color(0.1f, 0.08f, 0.07f, 0.55f * alpha), 1.8f, true);
        DrawLine(center + new Vector2(-7f, 7f) * FxScale, center + new Vector2(7f, -7f) * FxScale,
            new Color(0.1f, 0.08f, 0.07f, 0.55f * alpha), 1.8f, true);
    }

    private void DrawSparks(
        Vector2 center,
        int seed,
        float t,
        Color color,
        int count,
        float reach)
    {
        for (int i = 0; i < count; i++)
        {
            float angle = Mathf.Tau * ((i * 7 + seed) % 12) / 12f;
            float distance = reach * t;
            Vector2 point = center + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * distance;
            float alpha = (1f - t) * 0.8f;
            DrawCircle(point, (1.6f + 1.2f * (1f - t)) * FxScale + 0.5f,
                new Color(color.R, color.G, color.B, alpha));
        }
    }

    private static Vector2 Quadratic(Vector2 a, Vector2 b, Vector2 c, float t)
    {
        float u = 1f - t;
        return u * u * a + 2f * u * t * b + t * t * c;
    }
}
