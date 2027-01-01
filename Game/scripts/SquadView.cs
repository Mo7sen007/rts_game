using BreadAndPowder.Sim;
using Godot;
using System;
using System.Collections.Generic;

namespace BreadAndPowder.Game;

/// <summary>
/// Draws squads as unit artwork (or a team-coloured shield fallback for
/// catapults / missing textures) projected onto the 3D map. Squads sharing a
/// hex are spread around its centre so they never hide each other. Player
/// units face east (toward the enemy) and enemy units are mirrored to face
/// west (toward the player). Reads simulation state only and interpolates
/// between ticks for display.
///
/// Combat presentation added here: an always-visible health bar, a compact icon
/// row (unit type, supply, terrain defence, counter advantage), rout/retreat
/// rings and orders, and a focus line to the ordered target.
/// </summary>
public sealed partial class SquadView : Node2D
{
    private const float TokenRadius = 20f;
    private const float TokenLift = 0.16f;

    /// <summary>Screen hex radius at the 60x40 map's default fit zoom (~0.42x).</summary>
    private const float ReferenceHexRadius = 14.3f;

    /// <summary>
    /// Camera pitch (55°) squashes ground depth on screen, so a flat-topped
    /// hex appears about 1.64x its radius tall instead of 2x.
    /// </summary>
    private const float HexPitchSquash = 0.82f;

    /// <summary>Sprite height as a multiple of the on-screen hex height.</summary>
    private const float UnitSpriteHexHeightFactor = 1.35f;

    /// <summary>
    /// Minimum sprite height in screen pixels so units stay readable at the
    /// far (zoomed-out) view without zooming in.
    /// </summary>
    private const float MinimumUnitSpriteHeight = 64f;

    /// <summary>Sprite height at the default fit zoom, used to scale UI chrome.</summary>
    private const float ReferenceSpriteHeight =
        ReferenceHexRadius * 2f * HexPitchSquash * UnitSpriteHexHeightFactor;

    /// <summary>Team base plate radius as a multiple of the on-screen hex radius.</summary>
    private const float UnitPlateHexRadiusFactor = 0.95f;

    /// <summary>
    /// Which way the unit artwork faces as drawn. The player side's home is
    /// west, so player squads face east (right) and enemy squads are mirrored
    /// to face west (left). If the source art faces left, flip this constant.
    /// </summary>
    private const bool SourceArtFacesRight = true;

    private static readonly Dictionary<SquadType, string> UnitTexturePaths = new()
    {
        [SquadType.Pikeman] = "res://assets/unites/pikemen_s.png",
        [SquadType.Archer] = "res://assets/unites/archers_s.png",
        [SquadType.Cavalry] = "res://assets/unites/cavalry_s.png",
    };

    private Simulation? _sim;
    private MapProjection? _projection;
    private readonly HashSet<int> _selected = new();
    private int _hoveredId;
    private bool _showRanges = true;
    private float _spread = 15f;
    private long _lastTick = -1;
    private int _lastViewRev = -1;
    private bool _inDraw;
    private readonly Dictionary<int, Vector2> _frameOffsets = new();
    private readonly Dictionary<int, float> _frameScales = new();
    private readonly Dictionary<int, Vector2> _framePositions = new();
    private readonly Dictionary<SquadType, Texture2D> _unitTextures = new();
    private readonly Dictionary<SquadType, Rect2> _unitSourceRects = new();
    private readonly List<(char Kind, Color Color)> _iconScratch = new();

    public void Initialize(Simulation sim, MapProjection projection)
    {
        _sim = sim;
        _projection = projection;
        _spread = sim.Balance.View.SharedHexSpread;
        LoadUnitTextures();
        QueueRedraw();
    }

    /// <summary>Loads the per-type unit art and crops away its transparent margins.</summary>
    private void LoadUnitTextures()
    {
        foreach ((SquadType type, string path) in UnitTexturePaths)
        {
            Texture2D? texture = GD.Load<Texture2D>(path);
            if (texture is null) continue;

            _unitTextures[type] = texture;
            _unitSourceRects[type] = FindOpaqueBounds(texture);
        }
    }

    private static Rect2 FindOpaqueBounds(Texture2D texture)
    {
        int width = texture.GetWidth();
        int height = texture.GetHeight();
        var full = new Rect2(0f, 0f, width, height);

        Image? image = texture.GetImage();
        if (image is null) return full;
        if (image.IsCompressed()) image.Decompress();
        image.Convert(Image.Format.Rgba8);
        byte[] data = image.GetData();
        if (data.Length < width * height * 4) return full;

        int minX = width, minY = height, maxX = -1, maxY = -1;
        for (int y = 0; y < height; y++)
        {
            int row = y * width * 4;
            for (int x = 0; x < width; x++)
            {
                if (data[row + x * 4 + 3] <= 16) continue;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
        }

        if (maxX < minX || maxY < minY) return full;

        const int pad = 6;
        minX = Math.Max(0, minX - pad);
        minY = Math.Max(0, minY - pad);
        maxX = Math.Min(width - 1, maxX + pad);
        maxY = Math.Min(height - 1, maxY + pad);
        return new Rect2(minX, minY, maxX - minX + 1, maxY - minY + 1);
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
            // Moving squads interpolate every frame; stationary ones only
            // need a redraw when the tick or camera changes.
            foreach (Squad squad in _sim.Squads)
                if (squad.IsAlive && squad.IsMoving) { dirty = true; break; }
        }
        if (!dirty) return;

        _lastTick = _sim.TickCount;
        _lastViewRev = _projection.ViewRevision;
        QueueRedraw();
    }

    /// <summary>Screen-space position of the squad token (interpolated while moving).</summary>
    public Vector2 VisualWorldPosition(Squad squad)
    {
        if (_projection is null) return Vector2.Zero;
        if (_inDraw && _framePositions.TryGetValue(squad.Id, out Vector2 cached))
            return cached;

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

        _inDraw = true;
        BuildFrameCache();

        Font font = ThemeDB.FallbackFont;

        if (_showRanges)
        {
            foreach (Squad squad in _sim.Squads)
            {
                if (!squad.IsAlive) continue;
                if (!_selected.Contains(squad.Id) && squad.Id != _hoveredId) continue;
                DrawRangeRing(squad);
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

        foreach (Squad squad in _sim.Squads)
        {
            if (!squad.IsAlive) continue;
            DrawSquadToken(squad, font);
        }

        _inDraw = false;
    }

    /// <summary>
    /// Faint disc plus dashed ring at the squad's attack range. Shown for the
    /// selection and the hovered squad so range differences are readable
    /// without opening the help panel.
    /// </summary>
    private void DrawRangeRing(Squad squad)
    {
        if (_projection is null) return;

        Vector2 center = VisualWorldPosition(squad);
        float hexStep = _projection.ScreenHexRadius * 1.732f;
        float radius = hexStep * Math.Max(1, squad.Def.Range) +
                       _projection.ScreenHexRadius * 0.35f * SharedScale(squad);
        Color team = TokenArt.Team(squad.Owner);
        bool selected = _selected.Contains(squad.Id);

        DrawCircle(center, radius, new Color(team.R, team.G, team.B, selected ? 0.06f : 0.035f));
        var ring = new Color(team.R, team.G, team.B, selected ? 0.55f : 0.35f);
        TokenArt.DrawDashedCircle(this, center, radius, ring, selected ? 1.8f : 1.3f, 22);
    }

    /// <summary>One pass per draw: shared-hex offsets, scales and token positions.</summary>
    private void BuildFrameCache()
    {
        _frameOffsets.Clear();
        _frameScales.Clear();
        _framePositions.Clear();
        if (_sim is null || _projection is null) return;

        foreach (Squad squad in _sim.Squads)
        {
            if (!squad.IsAlive) continue;

            int index = 0;
            int count = 0;
            foreach (Squad other in _sim.Squads)
            {
                if (!other.IsAlive || other.Position != squad.Position) continue;
                if (other.Id < squad.Id) index++;
                count++;
            }

            Vector2 offset = TokenArt.SharedHexOffset(index, count, _spread);
            _frameOffsets[squad.Id] = offset;
            _frameScales[squad.Id] = TokenArt.SharedHexScale(count);

            Vector2 from = _projection.HexToScreen(squad.Position, TokenLift) + offset;
            Vector2 position = from;
            if (squad.IsMoving && squad.CurrentStepCost > 0 && squad.Path.Count > 0)
            {
                float t = Mathf.Clamp((float)squad.StepProgress / squad.CurrentStepCost, 0f, 1f);
                Vector2 to = _projection.HexToScreen(squad.Path[0], TokenLift) + offset;
                position = from.Lerp(to, t);
            }
            _framePositions[squad.Id] = position;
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
        if (_inDraw && _frameOffsets.TryGetValue(squad.Id, out Vector2 cached))
            return cached;
        SharedGroup(squad, out int index, out int count);
        return TokenArt.SharedHexOffset(index, count, _spread);
    }

    private float SharedScale(Squad squad)
    {
        if (_inDraw && _frameScales.TryGetValue(squad.Id, out float cached))
            return cached;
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

    /// <summary>Selected squads draw a red line to the enemy they were ordered to focus.</summary>
    private void DrawFocusLine(Squad squad)
    {
        if (_sim is null) return;

        if (squad.FocusBuildingId > 0 &&
            _sim.GetBuilding(squad.FocusBuildingId) is { IsComplete: true } building)
        {
            Vector2 siegeFrom = VisualWorldPosition(squad);
            Vector2 siegeTo = BuildingView.BadgeScreen(_projection!, building);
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

    /// <summary>
    /// Gold arrow from the countering squad to the enemy it counters for
    /// every engaged pair (one arrow per pair).
    /// </summary>
    private void DrawCounterArrows()
    {
        if (_sim is null || _projection is null) return;
        var drawn = new HashSet<(int Counterer, int Countered)>();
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
            if (!drawn.Add((counterer.Id, countered.Id))) continue;

            Vector2 from = VisualWorldPosition(counterer);
            Vector2 to = VisualWorldPosition(countered);
            Vector2 delta = to - from;
            float length = delta.Length();
            if (length < 18f) continue;
            Vector2 dir = delta / length;
            Vector2 perp = new(-dir.Y, dir.X);
            Vector2 start = from + dir * (TokenRadius * 0.95f);
            Vector2 end = to - dir * (TokenRadius * 0.95f);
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

    private void DrawSquadToken(Squad squad, Font font)
    {
        Vector2 position = VisualWorldPosition(squad);
        Color team = TokenArt.Team(squad.Owner);
        bool selected = _selected.Contains(squad.Id);
        float share = SharedScale(squad);

        // Unit art scales with the projected hex size, with a minimum pixel
        // size so squads stay readable at the far zoomed-out view too.
        float hexRadius = _projection?.ScreenHexRadius ?? ReferenceHexRadius;
        float hexHeight = hexRadius * 2f * HexPitchSquash;
        float spriteHeight = Mathf.Max(
            hexHeight * UnitSpriteHexHeightFactor,
            MinimumUnitSpriteHeight) * share;
        float ui = Mathf.Max(0.35f, spriteHeight / ReferenceSpriteHeight);

        bool hasSprite = _unitTextures.TryGetValue(squad.Type, out Texture2D? texture);
        Rect2 source = default;
        if (hasSprite)
            hasSprite = _unitSourceRects.TryGetValue(squad.Type, out source);

        float halfW;
        float halfH;
        if (hasSprite)
        {
            float aspect = source.Size.X / Math.Max(1f, source.Size.Y);
            halfH = spriteHeight * 0.5f;
            halfW = halfH * aspect;
        }
        else
        {
            halfH = Mathf.Max(hexRadius * UnitPlateHexRadiusFactor, MinimumUnitSpriteHeight * 0.38f) * share;
            halfW = halfH;
        }

        float radius = Mathf.Max(hexRadius * UnitPlateHexRadiusFactor * share, Mathf.Min(halfW, halfH) * 0.92f);
        float ringRadius = Mathf.Max(halfW, halfH) + 4f * ui;

        if (selected)
        {
            float pad = 6f * ui;
            float halfWPad = halfW + pad;
            float halfHPad = halfH + pad;
            Vector2[] path = TokenArt.RoundedRectPath(
                new Rect2(position - new Vector2(halfWPad, halfHPad),
                    new Vector2(halfWPad * 2f, halfHPad * 2f)),
                8f * ui);
            var fill = new Vector2[path.Length - 1];
            Array.Copy(path, fill, fill.Length);
            DrawColoredPolygon(fill, new Color(TokenArt.Gold.R, TokenArt.Gold.G, TokenArt.Gold.B, 0.12f));
            DrawPolyline(path, TokenArt.Gold, 2.6f * Mathf.Max(0.8f, ui), true);
        }

        if (squad.IsRouting)
        {
            TokenArt.DrawDashedCircle(this, position, ringRadius, TokenArt.Paper, 2.2f * ui, 12);
            DrawStatusLabel(position, halfH, ui, "ROUT", TokenArt.Paper, font);
        }
        else if (squad.IsRetreating)
        {
            TokenArt.DrawDashedCircle(this, position, ringRadius, TokenArt.Warning, 2.2f * ui, 12);
            DrawStatusLabel(position, halfH, ui, "RETREAT", TokenArt.Warning, font);
        }
        else if (squad.IsGuarding)
        {
            TokenArt.DrawDashedCircle(this, position, ringRadius,
                new Color(TokenArt.Gold.R, TokenArt.Gold.G, TokenArt.Gold.B, 0.9f), 2f * ui, 12);
        }
        else if (selected && squad.HoldingForCombat)
        {
            DrawStatusLabel(position, halfH, ui, "HOLD", TokenArt.Warning, font);
        }
        else if (selected && squad.MoveMode == SquadMoveMode.Move)
        {
            DrawStatusLabel(position, halfH, ui, "MOVE", TokenArt.Paper, font);
        }

        if (hasSprite)
        {
            DrawUnitSprite(squad, position, radius, halfW, halfH, team, texture!, source);
        }
        else
        {
            DrawCircle(position + new Vector2(1.5f, 3f) * ui, radius * 0.95f, TokenArt.InkShadow);
            TokenArt.DrawShield(this, position, radius, team, TokenArt.Ink, 3.2f * ui);

            int fontSize = Mathf.Max(11, Mathf.RoundToInt(18f * ui));
            TokenArt.DrawCenteredText(this, font, squad.Badge.ToString(), position, fontSize, TokenArt.Paper, outline: 4);
        }

        DrawSquadBars(squad, position, radius, ui);
        DrawStatusIcons(squad, position, radius, ui);
        DrawHungerMarker(squad, position, font, halfW, halfH, ui);
    }

    /// <summary>
    /// Unit artwork on a team-coloured base plate. The sprite is rotated only
    /// by mirroring: player squads face east (right), enemy squads face west
    /// (left), so each side faces the other.
    /// </summary>
    private void DrawUnitSprite(
        Squad squad,
        Vector2 center,
        float plateRadius,
        float halfWidth,
        float halfHeight,
        Color team,
        Texture2D texture,
        Rect2 source)
    {
        // Ground plate + team ring keep the two sides distinguishable even
        // though both use the same artwork.
        float ringWidth = Mathf.Max(1.6f, plateRadius * 0.16f);
        DrawCircle(center + new Vector2(0f, plateRadius * 0.16f),
            plateRadius + ringWidth * 0.5f, TokenArt.InkShadow);
        DrawCircle(center, plateRadius, new Color(0.045f, 0.055f, 0.065f, 0.78f));
        DrawCircle(center, plateRadius - ringWidth,
            new Color(team.R, team.G, team.B, 0.22f));
        DrawArc(center, plateRadius, 0f, Mathf.Tau, 28, team, ringWidth, true);

        bool faceEast = squad.Owner != Faction.Enemy;
        bool mirrored = SourceArtFacesRight ? !faceEast : faceEast;

        DrawSetTransform(center, 0f, mirrored ? new Vector2(-1f, 1f) : Vector2.One);
        var destination = new Rect2(
            -halfWidth,
            -halfHeight - plateRadius * 0.06f,
            halfWidth * 2f,
            halfHeight * 2f);
        DrawTextureRectRegion(texture, destination, source);
        DrawSetTransform(Vector2.Zero, 0f, Vector2.One);
    }

    private void DrawStatusLabel(
        Vector2 center,
        float halfHeight,
        float ui,
        string text,
        Color color,
        Font font)
    {
        int fontSize = Mathf.Max(10, Mathf.RoundToInt(10f * ui));
        Vector2 size = font.GetStringSize(text, HorizontalAlignment.Left, -1, fontSize);
        Vector2 label = center + new Vector2(0f, -halfHeight - 22f * ui);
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

    private void DrawSquadBars(Squad squad, Vector2 center, float radius, float ui)
    {
        float width = 30f * ui;
        float healthFraction = Mathf.Clamp(
            (float)squad.HealthPermille / squad.MaxHealthPermille, 0f, 1f);
        Color healthColor = healthFraction > 0.6f
            ? TokenArt.Good
            : healthFraction > 0.3f
                ? TokenArt.Warning
                : TokenArt.Danger;

        // Health always visible, above the token.
        TokenArt.DrawBar(
            this,
            new Vector2(center.X - width * 0.5f, center.Y - radius - 10f * ui),
            width,
            4f * ui,
            healthFraction,
            healthColor);

        // Carried rations below the token.
        float foodHeight = 3.4f * ui;
        var foodOrigin = new Vector2(center.X - width * 0.5f, center.Y + radius + 5f * ui);
        float foodFraction = squad.MaxCarriedFood <= 0
            ? 0f
            : Mathf.Clamp((float)squad.CarriedFood / squad.MaxCarriedFood, 0f, 1f);
        Color foodColor = squad.CarriedFood <= 0
            ? TokenArt.Danger
            : squad.CarriedFood <= 2
                ? TokenArt.Warning
                : TokenArt.Good;
        TokenArt.DrawBar(this, foodOrigin, width, foodHeight, foodFraction, foodColor);
    }

    private void DrawStatusIcons(Squad squad, Vector2 center, float radius, float ui)
    {
        if (_sim is null) return;

        _iconScratch.Clear();
        _iconScratch.Add(('T', TokenArt.Paper));
        List<(char Kind, Color Color)> icons = _iconScratch;

        if (squad.HungerState == SquadHungerState.Normal)
            icons.Add(('S', TokenArt.Good));
        else
            icons.Add(('H', squad.IsStarving ? TokenArt.Danger : TokenArt.Warning));

        if (_sim.IsBraced(squad))
            icons.Add(('B', TokenArt.Good));
        bool charging = squad.Type == SquadType.Cavalry &&
                        squad.ChargeCooldownTicks <= 0 &&
                        squad.ChargeHexesMoved >= _sim.Balance.Combat.ChargeMinHexes;
        if (charging)
            icons.Add(('C', TokenArt.Danger));
        if (squad.SlowTicksRemaining > 0)
            icons.Add(('L', TokenArt.Slow));

        TerrainDef? terrain = _sim.Map.TerrainAt(squad.Position);
        int defense = terrain?.DefensePermille ?? 0;
        if (defense != 0)
            icons.Add(('D', defense > 0 ? TokenArt.Good : TokenArt.Danger));

        if (HasTownWallBonus(squad))
            icons.Add(('W', TokenArt.Gold));

        Squad? target = squad.CombatTargetId > 0 ? _sim.GetSquad(squad.CombatTargetId) : null;
        if (target is not null && target.Owner != squad.Owner)
        {
            if (squad.Def.Counters == target.Type)
                icons.Add(('A', TokenArt.Gold));
            else if (target.Def.Counters == squad.Type)
                icons.Add(('X', TokenArt.Danger));
        }

        float size = 9f * Mathf.Max(0.85f, ui);
        float spacing = size * 1.55f;
        float y = center.Y + radius + 20f * ui;
        float startX = center.X - (icons.Count - 1) * spacing * 0.5f;

        for (int i = 0; i < icons.Count; i++)
        {
            var point = new Vector2(startX + i * spacing, y);
            DrawCircle(point, size * 0.95f, new Color(0.04f, 0.05f, 0.055f, 0.72f));
            switch (icons[i].Kind)
            {
                case 'T':
                    TokenArt.DrawUnitTypeIcon(this, point, squad.Type, icons[i].Color, size);
                    break;
                case 'S':
                    TokenArt.DrawFoodIcon(this, point, size * 0.72f, icons[i].Color);
                    break;
                case 'H':
                    TokenArt.DrawFoodIcon(this, point, size * 0.72f, icons[i].Color);
                    DrawLine(
                        point + new Vector2(-size * 0.7f, size * 0.7f),
                        point + new Vector2(size * 0.7f, -size * 0.7f),
                        TokenArt.Ink,
                        1.6f,
                        true);
                    break;
                case 'D':
                    TokenArt.DrawDefenseShield(this, point, size * 0.86f, icons[i].Color);
                    break;
                case 'W':
                    TokenArt.DrawDefenseShield(this, point, size * 0.86f, icons[i].Color);
                    DrawLine(
                        point + new Vector2(0f, -size * 0.55f),
                        point + new Vector2(0f, size * 0.45f),
                        TokenArt.Ink,
                        1.4f,
                        true);
                    break;
                case 'A':
                    TokenArt.DrawCrossedSwords(this, point, size * 0.82f, icons[i].Color);
                    break;
                case 'X':
                    TokenArt.DrawCrossedSwords(this, point, size * 0.82f, icons[i].Color);
                    break;
                case 'B':
                    TokenArt.DrawBraceIcon(this, point, size * 0.82f, icons[i].Color);
                    break;
                case 'C':
                    TokenArt.DrawChargeIcon(this, point, size * 0.82f, icons[i].Color);
                    break;
                case 'L':
                    TokenArt.DrawSlowIcon(this, point, size * 0.82f, icons[i].Color);
                    break;
            }
        }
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

    private void DrawHungerMarker(
        Squad squad,
        Vector2 center,
        Font font,
        float halfWidth,
        float halfHeight,
        float ui)
    {
        // Only squads in trouble (out of food) carry a marker.
        if (!squad.IsOutOfFood) return;

        Color color = squad.IsStarving ? TokenArt.Danger : TokenArt.Warning;
        float radius = 7.4f * Mathf.Max(0.85f, ui);
        Vector2 marker = center + new Vector2(
            halfWidth * 0.78f + radius * 0.25f,
            -halfHeight * 0.78f - radius * 0.25f);
        DrawCircle(marker, radius + 1.6f * ui, TokenArt.Ink);
        DrawCircle(marker, radius, color);
        TokenArt.DrawCenteredText(
            this, font, "!", marker, Mathf.RoundToInt(12f * Mathf.Max(0.85f, ui)), TokenArt.Ink);
    }
}
