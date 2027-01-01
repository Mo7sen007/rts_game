using BreadAndPowder.Sim;
using Godot;
using System;
using System.Collections.Generic;

namespace BreadAndPowder.Game;

/// <summary>
/// Draws squads as simple team-coloured circular tokens with a large solid
/// white unit symbol (pike, horse head, bow or catapult). Squads sharing a hex
/// on the same side are merged into one token with a stack count. Each token
/// shows one health bar and at most one badge for its most urgent problem;
/// full status detail (food bar, type/status icons, order labels) appears on
/// hover or selection. Reads simulation state only and interpolates between
/// ticks for display.
/// </summary>
public sealed partial class SquadView : Node2D
{
    private const float TokenLift = 0.16f;
    private const float ReferenceHexRadius = 14.3f;

    private Simulation? _sim;
    private MapProjection? _projection;
    private readonly HashSet<int> _selected = new();
    private int _hoveredId;
    private bool _showRanges = true;
    private long _lastTick = -1;
    private int _lastViewRev = -1;
    private bool _inDraw;
    private readonly Dictionary<int, Vector2> _framePositions = new();
    private readonly List<StackGroup> _frameStacks = new();
    private readonly List<(char Kind, Color Color, SquadType Type)> _iconScratch = new();

    private enum UrgentBadge
    {
        None,
        Starving,
        OutOfFood,
        Routing,
        Retreating,
        Slowed,
        Countered,
        LowFood,
        Braced,
        Charging,
    }

    private sealed class StackGroup
    {
        public Hex Position;
        public Faction Owner;
        public readonly List<Squad> Members = new();
        public Vector2 Screen;
        public bool Selected;
        public bool Hovered;
        public bool Combined;
        public Squad Representative => Members[0];
    }

    public void Initialize(Simulation sim, MapProjection projection)
    {
        _sim = sim;
        _projection = projection;
        QueueRedraw();
    }

    public void SetSelected(IEnumerable<int> ids)
    {
        _selected.Clear();
        foreach (int id in ids) _selected.Add(id);
        QueueRedraw();
    }

    public void SetHovered(int squadId)
    {
        if (_hoveredId == squadId) return;
        _hoveredId = squadId;
        QueueRedraw();
    }

    public void SetRangesVisible(bool visible)
    {
        if (_showRanges == visible) return;
        _showRanges = visible;
        QueueRedraw();
    }

    public override void _Process(double delta)
    {
        if (_sim is null || _projection is null) return;

        bool dirty = _sim.TickCount != _lastTick ||
                     _projection.ViewRevision != _lastViewRev;
        if (!dirty)
        {
            foreach (Squad squad in _sim.Squads)
                if (squad.IsAlive && squad.IsMoving) { dirty = true; break; }
        }
        if (!dirty) return;

        _lastTick = _sim.TickCount;
        _lastViewRev = _projection.ViewRevision;
        QueueRedraw();
    }

    /// <summary>
    /// Screen-space position of the squad's stack token (interpolated while
    /// moving). Every squad merged into the same stack returns the same point.
    /// </summary>
    public Vector2 VisualWorldPosition(Squad squad)
    {
        if (_projection is null) return Vector2.Zero;
        if (_inDraw && _framePositions.TryGetValue(squad.Id, out Vector2 cached))
            return cached;
        if (_sim is null) return ComputeSquadScreen(squad);

        Squad anchor = squad;
        if (squad.IsAlive)
        {
            foreach (Squad other in _sim.Squads)
            {
                if (!other.IsAlive) continue;
                if (other.Position == squad.Position && other.Owner == squad.Owner)
                {
                    if (other.Id <= anchor.Id) anchor = other;
                }
            }
        }
        return ComputeSquadScreen(anchor);
    }

    private Vector2 ComputeSquadScreen(Squad squad)
    {
        if (_projection is null) return Vector2.Zero;
        Vector2 from = _projection.HexToScreen(squad.Position, TokenLift);
        if (!squad.IsMoving || squad.CurrentStepCost <= 0 || squad.Path.Count == 0)
            return from;

        float t = Mathf.Clamp((float)squad.StepProgress / squad.CurrentStepCost, 0f, 1f);
        Vector2 to = _projection.HexToScreen(squad.Path[0], TokenLift);
        return from.Lerp(to, t);
    }

    public override void _Draw()
    {
        if (_sim is null || _projection is null) return;

        _inDraw = true;
        BuildFrameCache();

        if (_showRanges)
        {
            foreach (StackGroup stack in _frameStacks)
            {
                if (!stack.Selected && !stack.Hovered) continue;
                DrawRangeRing(stack);
            }
        }

        foreach (Squad squad in _sim.Squads)
        {
            if (!_selected.Contains(squad.Id)) continue;
            if (squad.IsGuarding)
                DrawGuardPatrol(squad);
            else if (squad.IsMoving)
                DrawSquadPath(squad);

            DrawFocusLine(squad);
        }

        DrawCounterArrows();

        Font font = ThemeDB.FallbackFont;
        foreach (StackGroup stack in _frameStacks)
            DrawStackToken(stack, font);

        _inDraw = false;
    }

    private void DrawRangeRing(StackGroup stack)
    {
        if (_projection is null) return;

        int maxRange = 1;
        foreach (Squad squad in stack.Members)
            maxRange = Math.Max(maxRange, squad.Def.Range);

        Vector2 center = stack.Screen;
        float hexStep = _projection.ScreenHexRadius * 1.732f;
        float radius = hexStep * Math.Max(1, maxRange) +
                       _projection.ScreenHexRadius * 0.35f;
        Color team = TokenArt.Team(stack.Owner);
        bool selected = stack.Selected;

        DrawCircle(center, radius, new Color(team.R, team.G, team.B, selected ? 0.06f : 0.035f));
        var ring = new Color(team.R, team.G, team.B, selected ? 0.55f : 0.35f);
        TokenArt.DrawDashedCircle(this, center, radius, ring, selected ? 1.8f : 1.3f, 22);
    }

    /// <summary>One pass per draw: merge same-hex same-owner squads into stacks.</summary>
    private void BuildFrameCache()
    {
        _framePositions.Clear();
        _frameStacks.Clear();
        if (_sim is null || _projection is null) return;

        var byKey = new Dictionary<(Hex, Faction), StackGroup>();
        foreach (Squad squad in _sim.Squads)
        {
            if (!squad.IsAlive) continue;
            var key = (squad.Position, squad.Owner);
            if (!byKey.TryGetValue(key, out StackGroup? stack))
            {
                stack = new StackGroup
                {
                    Position = squad.Position,
                    Owner = squad.Owner,
                    Screen = ComputeSquadScreen(squad),
                };
                byKey[key] = stack;
                _frameStacks.Add(stack);
            }
            stack.Members.Add(squad);
        }

        foreach (StackGroup stack in _frameStacks)
        {
            foreach (Squad member in stack.Members)
            {
                _framePositions[member.Id] = stack.Screen;
                if (_selected.Contains(member.Id)) stack.Selected = true;
                if (_hoveredId == member.Id) stack.Hovered = true;
            }
            int groupId = stack.Members[0].GroupId;
            stack.Combined = groupId > 0;
            if (stack.Combined)
            {
                foreach (Squad member in stack.Members)
                {
                    if (member.GroupId != groupId)
                    {
                        stack.Combined = false;
                        break;
                    }
                }
            }
        }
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
        foreach (Hex step in squad.Path)
            points.Add(_projection.HexToScreen(step, TokenLift));

        if (points.Count < 2) return;

        Color color = TokenArt.Team(squad.Owner);
        var lineColor = new Color(color.R, color.G, color.B, 0.55f);
        DrawPolyline(points.ToArray(), lineColor, 3f, true);

        Vector2 target = points[^1];
        DrawArc(target, 12f, 0f, Mathf.Tau, 24, new Color(color.R, color.G, color.B, 0.9f), 2.5f, true);
    }

    /// <summary>Selected squads draw a red line to the enemy they were ordered to focus.</summary>
    private void DrawFocusLine(Squad squad)
    {
        if (_sim is null || _projection is null) return;

        if (squad.FocusBuildingId > 0 &&
            _sim.GetBuilding(squad.FocusBuildingId) is { IsComplete: true } building)
        {
            Vector2 siegeFrom = VisualWorldPosition(squad);
            Vector2 siegeTo = BuildingView.BadgeScreen(_projection, building);
            var siegeColor = new Color(TokenArt.Danger.R, TokenArt.Danger.G, TokenArt.Danger.B, 0.6f);
            TokenArt.DrawDashedLine(this, siegeFrom, siegeTo, siegeColor, 2f, 0f);
            DrawArc(siegeTo, 24f, 0f, Mathf.Tau, 24, siegeColor, 1.8f, true);
            DrawLine(siegeTo + new Vector2(-8f, 0f), siegeTo + new Vector2(8f, 0f), siegeColor, 1.6f, true);
            DrawLine(siegeTo + new Vector2(0f, -8f), siegeTo + new Vector2(0f, 8f), siegeColor, 1.6f, true);
            return;
        }

        if (squad.FocusTargetId <= 0) return;
        Squad? target = _sim.GetSquad(squad.FocusTargetId);
        if (target is null || !target.IsAlive) return;

        Vector2 from = VisualWorldPosition(squad);
        Vector2 to = VisualWorldPosition(target);
        if (from.DistanceTo(to) < 1f) return;

        var color = new Color(TokenArt.Danger.R, TokenArt.Danger.G, TokenArt.Danger.B, 0.6f);
        TokenArt.DrawDashedLine(this, from, to, color, 2f, 0f);
        DrawArc(to, 22f, 0f, Mathf.Tau, 24, color, 1.8f, true);
        DrawLine(to + new Vector2(-8f, 0f), to + new Vector2(8f, 0f), color, 1.6f, true);
        DrawLine(to + new Vector2(0f, -8f), to + new Vector2(0f, 8f), color, 1.6f, true);
    }

    /// <summary>Gold arrow from the countering stack to the countered stack.</summary>
    private void DrawCounterArrows()
    {
        if (_sim is null || _projection is null) return;
        var drawn = new HashSet<(Hex, Hex, Faction)>();
        foreach (Squad squad in _sim.Squads)
        {
            if (!squad.IsAlive || squad.CombatTargetId <= 0) continue;
            Squad? target = _sim.GetSquad(squad.CombatTargetId);
            if (target is null || !target.IsAlive || target.Owner == squad.Owner) continue;

            Squad? counterer;
            Squad? countered;
            if (squad.Def.Counters == target.Type)
            {
                counterer = squad;
                countered = target;
            }
            else if (target.Def.Counters == squad.Type)
            {
                counterer = target;
                countered = squad;
            }
            else
            {
                continue;
            }
            if (!drawn.Add((counterer.Position, countered.Position, counterer.Owner))) continue;

            Vector2 from = VisualWorldPosition(counterer);
            Vector2 to = VisualWorldPosition(countered);
            Vector2 delta = to - from;
            float length = delta.Length();
            if (length < 18f) continue;
            Vector2 dir = delta / length;
            Vector2 perp = new(-dir.Y, dir.X);
            float radius = TokenRadius();
            Vector2 start = from + dir * radius;
            Vector2 end = to - dir * radius;
            if (start.DistanceTo(end) < 10f) continue;

            var gold = new Color(TokenArt.Gold.R, TokenArt.Gold.G, TokenArt.Gold.B, 0.92f);
            DrawLine(start, end, TokenArt.Ink, 5f, true);
            DrawLine(start, end, gold, 2.2f, true);
            Vector2 head = end - dir * 11f;
            DrawColoredPolygon(new[]
            {
                end + dir * 4f,
                head + perp * 6.5f,
                head - perp * 6.5f,
            }, gold);
        }
    }

    private float TokenRadius() =>
        Mathf.Clamp((_projection?.ScreenHexRadius ?? ReferenceHexRadius) * 1.12f, 15f, 26f);

    private void DrawStackToken(StackGroup stack, Font font)
    {
        if (_sim is null) return;

        Vector2 position = stack.Screen;
        Color team = TokenArt.Team(stack.Owner);
        float radius = TokenRadius();
        float ui = Mathf.Max(0.7f, radius / 15f);
        Squad rep = stack.Representative;
        bool detail = stack.Selected || stack.Hovered;

        if (detail)
        {
            DrawCircle(position, radius + 5f * ui,
                new Color(TokenArt.Gold.R, TokenArt.Gold.G, TokenArt.Gold.B, 0.14f));
            DrawArc(position, radius + 4.5f * ui, 0f, Mathf.Tau, 28, TokenArt.Gold,
                2.4f * ui, true);
        }
        else if (stack.Hovered)
        {
            DrawArc(position, radius + 4f * ui, 0f, Mathf.Tau, 28,
                new Color(TokenArt.Paper.R, TokenArt.Paper.G, TokenArt.Paper.B, 0.85f),
                2f * ui, true);
        }

        if (rep.IsRouting)
        {
            TokenArt.DrawDashedCircle(this, position, radius + 4f * ui, TokenArt.Paper, 2.2f * ui, 12);
        }
        else if (rep.IsRetreating)
        {
            TokenArt.DrawDashedCircle(this, position, radius + 4f * ui, TokenArt.Warning, 2.2f * ui, 12);
        }
        else if (rep.IsGuarding)
        {
            TokenArt.DrawDashedCircle(this, position, radius + 4f * ui,
                new Color(TokenArt.Gold.R, TokenArt.Gold.G, TokenArt.Gold.B, 0.9f), 2f * ui, 12);
        }

        // Solid team-coloured disc with dark rim, large white unit symbol.
        DrawCircle(position + new Vector2(1.5f, 3f) * ui, radius * 0.98f, TokenArt.InkShadow);
        DrawCircle(position, radius, TokenArt.Ink);
        DrawCircle(position, radius - 2.4f * ui, team);
        DrawUnitTypeSymbol(rep.Type, position, radius * 0.80f, Colors.White);

        if (stack.Combined)
        {
            // Gold link pips mark an explicitly combined group.
            Vector2 pip = position + new Vector2(-radius * 0.78f, radius * 0.72f);
            DrawCircle(pip + new Vector2(0f, 1.2f), 4.2f * ui, TokenArt.Ink);
            DrawArc(pip + new Vector2(-1.6f * ui, 0f), 2.6f * ui, 0f, Mathf.Tau, 12,
                TokenArt.Gold, 1.5f * ui, true);
            DrawArc(pip + new Vector2(1.6f * ui, 0f), 2.6f * ui, 0f, Mathf.Tau, 12,
                TokenArt.Gold, 1.5f * ui, true);
        }

        if (stack.Members.Count > 1)
            DrawStackCount(stack, position, radius, ui, font);

        // One health bar always, above the token.
        DrawHealthBar(stack, position, radius, ui);

        UrgentBadge badge = PickUrgentBadge(stack);
        if (badge != UrgentBadge.None)
            DrawUrgentBadge(badge, position, radius, ui, font);

        if (detail)
        {
            DrawFoodBar(stack, position, radius, ui);
            DrawDetailIcons(stack, position, radius, ui);
            DrawDetailLabels(stack, position, radius, ui, font);
        }
    }

    private void DrawUnitTypeSymbol(SquadType type, Vector2 center, float size, Color color)
    {
        TokenArt.DrawUnitSymbol(this, center, type, size, color);
    }

    private void DrawStackCount(StackGroup stack, Vector2 position, float radius, float ui, Font font)
    {
        string text = "\u00d7" + stack.Members.Count;
        int fontSize = Mathf.Max(9, Mathf.RoundToInt(10f * ui));
        Vector2 textSize = font.GetStringSize(text, HorizontalAlignment.Left, -1, fontSize);
        float height = fontSize + 5f * ui;
        float width = Mathf.Max(height, textSize.X + 7f * ui);
        var center = position + new Vector2(radius * 0.70f, radius * 0.72f);
        var rect = new Rect2(center.X - width * 0.5f, center.Y - height * 0.5f, width, height);
        Vector2[] path = TokenArt.RoundedRectPath(rect, height * 0.45f);
        var fill = new Vector2[path.Length - 1];
        Array.Copy(path, fill, fill.Length);
        DrawColoredPolygon(fill, TokenArt.Ink);
        DrawPolyline(path, TokenArt.Paper, 1.4f * ui, true);
        TokenArt.DrawCenteredText(this, font, text, center, fontSize, TokenArt.Paper);
    }

    private void DrawHealthBar(StackGroup stack, Vector2 position, float radius, float ui)
    {
        int health = 0;
        int maxHealth = 0;
        foreach (Squad squad in stack.Members)
        {
            health += squad.HealthPermille;
            maxHealth += squad.MaxHealthPermille;
        }
        float fraction = maxHealth <= 0 ? 0f : Mathf.Clamp((float)health / maxHealth, 0f, 1f);
        Color color = fraction > 0.6f
            ? TokenArt.Good
            : fraction > 0.3f
                ? TokenArt.Warning
                : TokenArt.Danger;

        float width = radius * 2.1f;
        float height = Mathf.Max(3.4f, 3.6f * ui);
        TokenArt.DrawBar(
            this,
            new Vector2(position.X - width * 0.5f, position.Y - radius - 8f * ui),
            width,
            height,
            fraction,
            color);
    }

    private void DrawFoodBar(StackGroup stack, Vector2 position, float radius, float ui)
    {
        int food = 0;
        int maxFood = 0;
        bool anyOut = false;
        bool anyLow = false;
        foreach (Squad squad in stack.Members)
        {
            food += squad.CarriedFood;
            maxFood += squad.MaxCarriedFood;
            if (squad.CarriedFood <= 0) anyOut = true;
            else if (squad.CarriedFood <= 2) anyLow = true;
        }

        float fraction = maxFood <= 0 ? 0f : Mathf.Clamp((float)food / maxFood, 0f, 1f);
        Color color = anyOut
            ? TokenArt.Danger
            : anyLow
                ? TokenArt.Warning
                : TokenArt.Good;
        float width = radius * 2.1f;
        TokenArt.DrawBar(
            this,
            new Vector2(position.X - width * 0.5f, position.Y + radius + 6f * ui),
            width,
            Mathf.Max(3f, 3.2f * ui),
            fraction,
            color);
    }

    private UrgentBadge PickUrgentBadge(StackGroup stack)
    {
        if (_sim is null) return UrgentBadge.None;

        bool outOfFood = false, starving = false, lowFood = false;
        bool routing = false, retreating = false, slowed = false, countered = false;
        bool braced = false, charging = false;

        foreach (Squad squad in stack.Members)
        {
            if (squad.IsStarving) starving = true;
            else if (squad.IsOutOfFood) outOfFood = true;
            else if (!squad.IsSupported && squad.CarriedFood <= 2) lowFood = true;
            if (squad.IsRouting) routing = true;
            if (squad.IsRetreating) retreating = true;
            if (squad.SlowTicksRemaining > 0) slowed = true;

            Squad? target = squad.CombatTargetId > 0 ? _sim.GetSquad(squad.CombatTargetId) : null;
            if (target is not null && target.Owner != squad.Owner &&
                target.Def.Counters == squad.Type)
                countered = true;

            if (squad.Type == SquadType.Pikeman && _sim.IsBraced(squad))
                braced = true;
            if (squad.Type == SquadType.Cavalry &&
                squad.ChargeCooldownTicks <= 0 &&
                squad.ChargeHexesMoved >= _sim.Balance.Combat.ChargeMinHexes)
                charging = true;
        }

        if (starving) return UrgentBadge.Starving;
        if (outOfFood) return UrgentBadge.OutOfFood;
        if (routing) return UrgentBadge.Routing;
        if (retreating) return UrgentBadge.Retreating;
        if (slowed) return UrgentBadge.Slowed;
        if (countered) return UrgentBadge.Countered;
        if (lowFood) return UrgentBadge.LowFood;
        if (braced) return UrgentBadge.Braced;
        if (charging) return UrgentBadge.Charging;
        return UrgentBadge.None;
    }

    private void DrawUrgentBadge(
        UrgentBadge badge,
        Vector2 position,
        float radius,
        float ui,
        Font font)
    {
        Color background;
        Color glyph;
        switch (badge)
        {
            case UrgentBadge.Starving: background = TokenArt.Danger; glyph = Colors.White; break;
            case UrgentBadge.OutOfFood: background = TokenArt.Warning; glyph = TokenArt.Ink; break;
            case UrgentBadge.LowFood: background = TokenArt.Warning; glyph = TokenArt.Ink; break;
            case UrgentBadge.Routing: background = TokenArt.Paper; glyph = TokenArt.Ink; break;
            case UrgentBadge.Retreating: background = TokenArt.Warning; glyph = TokenArt.Ink; break;
            case UrgentBadge.Slowed: background = TokenArt.Slow; glyph = TokenArt.Ink; break;
            case UrgentBadge.Countered: background = TokenArt.Danger; glyph = Colors.White; break;
            case UrgentBadge.Braced: background = TokenArt.Good; glyph = TokenArt.Ink; break;
            default: background = TokenArt.Danger; glyph = Colors.White; break;
        }

        float size = Mathf.Max(7.2f, radius * 0.44f);
        Vector2 center = position + new Vector2(radius * 0.78f, -radius * 0.78f);
        DrawCircle(center + new Vector2(0f, 1.2f * ui), size + 1.6f * ui, TokenArt.InkShadow);
        DrawCircle(center, size + 1.4f * ui, TokenArt.Ink);
        DrawCircle(center, size, background);

        switch (badge)
        {
            case UrgentBadge.Starving:
            case UrgentBadge.OutOfFood:
            case UrgentBadge.LowFood:
                TokenArt.DrawCenteredText(this, font, "!",
                    center, Mathf.Max(10, Mathf.RoundToInt(13f * ui)), glyph);
                break;
            case UrgentBadge.Routing:
                DrawFlagIcon(center, size * 0.62f, glyph);
                break;
            case UrgentBadge.Retreating:
                DrawArrowLeftIcon(center, size * 0.62f, glyph);
                break;
            case UrgentBadge.Slowed:
                TokenArt.DrawSlowIcon(this, center, size * 0.62f, glyph);
                break;
            case UrgentBadge.Countered:
                TokenArt.DrawCrossedSwords(this, center, size * 0.60f, glyph);
                break;
            case UrgentBadge.Braced:
                TokenArt.DrawBraceIcon(this, center, size * 0.58f, glyph);
                break;
            case UrgentBadge.Charging:
                TokenArt.DrawChargeIcon(this, center, size * 0.58f, glyph);
                break;
        }
    }

    private void DrawFlagIcon(Vector2 center, float size, Color color)
    {
        float weight = Mathf.Max(1.3f, size * 0.24f);
        DrawLine(center + new Vector2(-size * 0.45f, size * 0.85f),
            center + new Vector2(-size * 0.45f, -size * 0.80f), color, weight, true);
        DrawColoredPolygon(new[]
        {
            center + new Vector2(-size * 0.42f, -size * 0.78f),
            center + new Vector2(size * 0.78f, -size * 0.44f),
            center + new Vector2(-size * 0.42f, -size * 0.06f),
        }, color);
    }

    private void DrawArrowLeftIcon(Vector2 center, float size, Color color)
    {
        float weight = Mathf.Max(1.5f, size * 0.26f);
        DrawLine(center + new Vector2(-size * 0.78f, 0f),
            center + new Vector2(size * 0.72f, 0f), color, weight, true);
        DrawLine(center + new Vector2(-size * 0.78f, 0f),
            center + new Vector2(-size * 0.22f, -size * 0.52f), color, weight, true);
        DrawLine(center + new Vector2(-size * 0.78f, 0f),
            center + new Vector2(-size * 0.22f, size * 0.52f), color, weight, true);
    }

    /// <summary>Full status icon row shown only on hover/selection.</summary>
    private void DrawDetailIcons(StackGroup stack, Vector2 center, float radius, float ui)
    {
        if (_sim is null) return;

        _iconScratch.Clear();
        // One type glyph per distinct squad type in the stack.
        foreach (SquadType type in new[]
                 {
                     SquadType.Pikeman, SquadType.Archer,
                     SquadType.Cavalry, SquadType.Catapult,
                 })
        {
            foreach (Squad member in stack.Members)
            {
                if (member.Type != type) continue;
                _iconScratch.Add(('T', TokenArt.Paper, type));
                break;
            }
        }

        Squad rep = stack.Representative;
        SquadHungerState hunger = SquadHungerState.Normal;
        bool braced = false, charging = false, slowed = false, countered = false;
        bool advantage = false, wall = false;
        foreach (Squad member in stack.Members)
        {
            if (member.HungerState > hunger) hunger = member.HungerState;
            if (_sim.IsBraced(member)) braced = true;
            if (member.Type == SquadType.Cavalry &&
                member.ChargeCooldownTicks <= 0 &&
                member.ChargeHexesMoved >= _sim.Balance.Combat.ChargeMinHexes)
                charging = true;
            if (member.SlowTicksRemaining > 0) slowed = true;

            Squad? target = member.CombatTargetId > 0
                ? _sim.GetSquad(member.CombatTargetId)
                : null;
            if (target is not null && target.Owner != member.Owner)
            {
                if (member.Def.Counters == target.Type) advantage = true;
                else if (target.Def.Counters == member.Type) countered = true;
            }
            if (HasTownWallBonus(member)) wall = true;
        }

        if (hunger == SquadHungerState.Normal)
            _iconScratch.Add(('S', TokenArt.Good, rep.Type));
        else
            _iconScratch.Add(('H', hunger == SquadHungerState.Starving ? TokenArt.Danger : TokenArt.Warning, rep.Type));

        if (braced) _iconScratch.Add(('B', TokenArt.Good, rep.Type));
        if (charging) _iconScratch.Add(('C', TokenArt.Danger, rep.Type));
        if (slowed) _iconScratch.Add(('L', TokenArt.Slow, rep.Type));

        TerrainDef? terrain = _sim.Map.TerrainAt(rep.Position);
        int defense = terrain?.DefensePermille ?? 0;
        if (defense != 0)
            _iconScratch.Add(('D', defense > 0 ? TokenArt.Good : TokenArt.Danger, rep.Type));
        if (wall) _iconScratch.Add(('W', TokenArt.Gold, rep.Type));
        if (advantage) _iconScratch.Add(('A', TokenArt.Gold, rep.Type));
        if (countered) _iconScratch.Add(('X', TokenArt.Danger, rep.Type));

        float size = Mathf.Max(8.2f, 9f * ui);
        float spacing = size * 1.6f;
        float y = center.Y + radius + 21f * ui;
        float startX = center.X - (_iconScratch.Count - 1) * spacing * 0.5f;

        for (int i = 0; i < _iconScratch.Count; i++)
        {
            var point = new Vector2(startX + i * spacing, y);
            DrawCircle(point, size * 0.95f, new Color(0.04f, 0.05f, 0.055f, 0.78f));
            (char kind, Color color, SquadType type) = _iconScratch[i];
            switch (kind)
            {
                case 'T':
                    TokenArt.DrawUnitTypeIcon(this, point, type, color, size * 0.72f);
                    break;
                case 'S':
                    TokenArt.DrawFoodIcon(this, point, size * 0.72f, color);
                    break;
                case 'H':
                    TokenArt.DrawFoodIcon(this, point, size * 0.72f, color);
                    DrawLine(
                        point + new Vector2(-size * 0.7f, size * 0.7f),
                        point + new Vector2(size * 0.7f, -size * 0.7f),
                        TokenArt.Ink, 1.6f, true);
                    break;
                case 'D':
                case 'W':
                    TokenArt.DrawDefenseShield(this, point, size * 0.86f, color);
                    if (kind == 'W')
                    {
                        DrawLine(
                            point + new Vector2(0f, -size * 0.55f),
                            point + new Vector2(0f, size * 0.45f),
                            TokenArt.Ink, 1.4f, true);
                    }
                    break;
                case 'A':
                case 'X':
                    TokenArt.DrawCrossedSwords(this, point, size * 0.82f, color);
                    break;
                case 'B':
                    TokenArt.DrawBraceIcon(this, point, size * 0.82f, color);
                    break;
                case 'C':
                    TokenArt.DrawChargeIcon(this, point, size * 0.82f, color);
                    break;
                case 'L':
                    TokenArt.DrawSlowIcon(this, point, size * 0.82f, color);
                    break;
            }
        }
    }

    /// <summary>Order labels are only drawn for the hovered or selected stack.</summary>
    private void DrawDetailLabels(
        StackGroup stack,
        Vector2 center,
        float radius,
        float ui,
        Font font)
    {
        Squad rep = stack.Representative;
        if (rep.IsRouting)
            DrawStatusLabel(center, radius, ui, "ROUT", TokenArt.Paper, font);
        else if (rep.IsRetreating)
            DrawStatusLabel(center, radius, ui, "RETREAT", TokenArt.Warning, font);
        else if (rep.HoldingForCombat)
            DrawStatusLabel(center, radius, ui, "HOLD", TokenArt.Warning, font);
        else if (rep.MoveMode == SquadMoveMode.Move)
            DrawStatusLabel(center, radius, ui, "MOVE", TokenArt.Paper, font);
        else if (stack.Combined)
            DrawStatusLabel(center, radius, ui, "GROUP", TokenArt.Gold, font);
    }

    private void DrawStatusLabel(
        Vector2 center,
        float radius,
        float ui,
        string text,
        Color color,
        Font font)
    {
        int fontSize = Mathf.Max(9, Mathf.RoundToInt(10f * ui));
        Vector2 size = font.GetStringSize(text, HorizontalAlignment.Left, -1, fontSize);
        Vector2 label = center + new Vector2(0f, -radius - 22f * ui);
        var rect = new Rect2(
            label.X - size.X * 0.5f - 5f * ui,
            label.Y - 8f * ui,
            size.X + 10f * ui,
            16f * ui);
        Vector2[] path = TokenArt.RoundedRectPath(rect, 4f * ui);
        var fill = new Vector2[path.Length - 1];
        Array.Copy(path, fill, fill.Length);
        DrawColoredPolygon(fill, new Color(0.05f, 0.06f, 0.07f, 0.9f));
        DrawPolyline(path, color, 1.4f * ui, true);
        TokenArt.DrawCenteredText(this, font, text, label, fontSize, color);
    }

    private bool HasTownWallBonus(Squad squad)
    {
        if (_sim is null) return false;

        int radius = _sim.Balance.Combat.TownWallRadius;
        foreach (Building building in _sim.Buildings)
        {
            if (!building.IsComplete ||
                building.Owner != squad.Owner ||
                building.Def.Key != "town")
                continue;
            if (squad.Position.DistanceTo(building.Position) <= radius) return true;
        }
        return false;
    }
}
