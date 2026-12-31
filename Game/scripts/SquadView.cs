using BreadAndPowder.Sim;
using Godot;
using System.Collections.Generic;

namespace BreadAndPowder.Game;

/// <summary>
/// Draws squads as team-coloured screen-space shields with their badge letter,
/// projected onto the 3D map. Squads sharing a hex are spread around its centre
/// so they never hide each other. Reads simulation state only and interpolates
/// between ticks for display.
/// </summary>
public sealed partial class SquadView : Node2D
{
    private const float TokenRadius = 20f;
    private const float TokenLift = 0.16f;

    private Simulation? _sim;
    private MapProjection? _projection;
    private readonly HashSet<int> _selected = new();
    private float _spread = 15f;

    public void Initialize(Simulation sim, MapProjection projection)
    {
        _sim = sim;
        _projection = projection;
        _spread = sim.Balance.View.SharedHexSpread;
        QueueRedraw();
    }

    public void SetSelected(IEnumerable<int> ids)
    {
        _selected.Clear();
        foreach (int id in ids) _selected.Add(id);
        QueueRedraw();
    }

    public override void _Process(double delta)
    {
        // Interpolated movement and path lines need a redraw every frame.
        if (_sim is not null) QueueRedraw();
    }

    /// <summary>Screen-space position of the squad token (interpolated while moving).</summary>
    public Vector2 VisualWorldPosition(Squad squad)
    {
        if (_projection is null) return Vector2.Zero;

        Vector2 from = _projection.HexToScreen(squad.Position, TokenLift) + SharedOffset(squad);
        if (!squad.IsMoving || squad.CurrentStepCost <= 0)
            return from;

        float t = Mathf.Clamp((float)squad.StepProgress / squad.CurrentStepCost, 0f, 1f);
        Vector2 to = _projection.HexToScreen(squad.Path[0], TokenLift) + SharedOffset(squad);
        return from.Lerp(to, t);
    }

    public override void _Draw()
    {
        if (_sim is null || _projection is null) return;

        Font font = ThemeDB.FallbackFont;

        foreach (Squad squad in _sim.Squads)
        {
            if (!_selected.Contains(squad.Id)) continue;
            if (squad.IsGuarding)
                DrawGuardPatrol(squad);
            else if (squad.IsMoving)
                DrawSquadPath(squad);
        }

        foreach (Squad squad in _sim.Squads)
        {
            if (!squad.IsAlive) continue;
            DrawSquadToken(squad, font);
        }
    }

    private void SharedGroup(Squad squad, out int index, out int count)
    {
        index = 0;
        count = 0;
        if (_sim is null) return;

        foreach (Squad other in _sim.Squads)
        {
            if (!other.IsAlive || other.Position != squad.Position) continue;
            if (other.Id < squad.Id) index++;
            count++;
        }
    }

    private Vector2 SharedOffset(Squad squad)
    {
        SharedGroup(squad, out int index, out int count);
        return TokenArt.SharedHexOffset(index, count, _spread);
    }

    private float SharedScale(Squad squad)
    {
        SharedGroup(squad, out _, out int count);
        return TokenArt.SharedHexScale(count);
    }

    private void DrawGuardPatrol(Squad squad)
    {
        if (_projection is null || squad.GuardTargets.Count == 0) return;

        Vector2 first = _projection.HexToScreen(squad.GuardTargets[0], TokenLift);
        if (squad.GuardTargets.Count > 1)
        {
            Vector2 second = _projection.HexToScreen(squad.GuardTargets[1], TokenLift);
            TokenArt.DrawDashedCircle(this, first, 15f, new Color(TokenArt.Gold.R, TokenArt.Gold.G, TokenArt.Gold.B, 0.8f), 2f, 10);
            TokenArt.DrawDashedCircle(this, second, 15f, new Color(TokenArt.Gold.R, TokenArt.Gold.G, TokenArt.Gold.B, 0.8f), 2f, 10);
            var points = new[] { first, second };
            DrawPolyline(points, new Color(TokenArt.Gold.R, TokenArt.Gold.G, TokenArt.Gold.B, 0.55f), 2.6f, true);
        }
        else
        {
            TokenArt.DrawDashedCircle(this, first, 16f, new Color(TokenArt.Gold.R, TokenArt.Gold.G, TokenArt.Gold.B, 0.85f), 2.2f, 10);
        }
    }

    private void DrawSquadPath(Squad squad)
    {
        if (_projection is null) return;

        var points = new List<Vector2> { VisualWorldPosition(squad) };
        Vector2 offset = SharedOffset(squad);
        foreach (Hex step in squad.Path)
            points.Add(_projection.HexToScreen(step, TokenLift) + offset);

        if (points.Count < 2) return;

        Color color = TokenArt.Team(squad.Owner);
        var lineColor = new Color(color.R, color.G, color.B, 0.55f);
        DrawPolyline(points.ToArray(), lineColor, 3f, true);

        Vector2 target = points[^1];
        DrawArc(target, 12f, 0f, Mathf.Tau, 24, new Color(color.R, color.G, color.B, 0.9f), 2.5f, true);
    }

    private void DrawSquadToken(Squad squad, Font font)
    {
        Vector2 position = VisualWorldPosition(squad);
        Color team = TokenArt.Team(squad.Owner);
        bool selected = _selected.Contains(squad.Id);
        float scale = SharedScale(squad);
        float radius = TokenRadius * scale;

        if (selected)
        {
            DrawCircle(position, radius + 8f, new Color(TokenArt.Gold.R, TokenArt.Gold.G, TokenArt.Gold.B, 0.14f));
            DrawArc(position, radius + 6f, 0f, Mathf.Tau, 30, TokenArt.Gold, 2.6f, true);
        }

        if (squad.IsGuarding)
        {
            TokenArt.DrawDashedCircle(this, position, radius + 3.5f,
                new Color(TokenArt.Gold.R, TokenArt.Gold.G, TokenArt.Gold.B, 0.9f), 2f, 12);
        }

        DrawCircle(position + new Vector2(1.5f, 3f), radius * 0.95f, TokenArt.InkShadow);
        TokenArt.DrawShield(this, position, radius, team, TokenArt.Ink, 3.2f);

        int fontSize = Mathf.Max(11, Mathf.RoundToInt(18f * scale));
        TokenArt.DrawCenteredText(this, font, squad.Badge.ToString(), position, fontSize, TokenArt.Paper, outline: 4);

        DrawSquadBars(squad, position, scale);
        DrawHungerMarker(squad, position, font, scale);
    }

    private void DrawSquadBars(Squad squad, Vector2 center, float scale)
    {
        float width = 29f * scale;
        float foodHeight = 3.6f;
        var foodOrigin = new Vector2(center.X - width * 0.5f, center.Y + TokenRadius * scale + 5f);
        float foodFraction = squad.MaxCarriedFood <= 0
            ? 0f
            : Mathf.Clamp((float)squad.CarriedFood / squad.MaxCarriedFood, 0f, 1f);
        Color foodColor = squad.CarriedFood <= 0
            ? TokenArt.Danger
            : squad.CarriedFood <= 2
                ? TokenArt.Warning
                : TokenArt.Good;

        TokenArt.DrawBar(this, foodOrigin, width, foodHeight, foodFraction, foodColor);

        if (squad.HealthPermille < squad.MaxHealthPermille)
        {
            float healthFraction = Mathf.Clamp(
                (float)squad.HealthPermille / squad.MaxHealthPermille, 0f, 1f);
            TokenArt.DrawBar(
                this,
                foodOrigin + new Vector2(0f, foodHeight + 3f),
                width,
                2.6f,
                healthFraction,
                TokenArt.Danger);
        }
    }

    private void DrawHungerMarker(Squad squad, Vector2 center, Font font, float scale)
    {
        // Only squads in trouble (out of food) carry a marker.
        if (!squad.IsOutOfFood) return;

        Color color = squad.IsStarving ? TokenArt.Danger : TokenArt.Warning;
        float radius = 7.4f * Mathf.Max(0.85f, scale);
        Vector2 marker = center + new Vector2(TokenRadius * scale * 0.72f, -TokenRadius * scale * 0.78f);
        DrawCircle(marker, radius + 1.6f, TokenArt.Ink);
        DrawCircle(marker, radius, color);
        TokenArt.DrawCenteredText(this, font, "!", marker, Mathf.RoundToInt(12f * Mathf.Max(0.85f, scale)), TokenArt.Ink);
    }
}
