using BreadAndPowder.Sim;
using Godot;
using System;
using System.Collections.Generic;

namespace BreadAndPowder.Game;

/// <summary>
/// Shared code-drawn tokens, shapes and icons. One glyph means one thing:
/// a grain ear is always food, stacked logs are always timber, letters belong
/// to buildings and squad badges, and carts have icons instead of letters.
/// </summary>
public static class TokenArt
{
    public static readonly Color PlayerTeam = Color.FromHtml("3b8eea");
    public static readonly Color EnemyTeam = Color.FromHtml("e0453a");
    public static readonly Color NeutralTeam = Color.FromHtml("b8b2a2");

    public static readonly Color FoodColor = Color.FromHtml("9fd37c");
    public static readonly Color TimberColor = Color.FromHtml("c9a66b");
    public static readonly Color IronColor = Color.FromHtml("9aa7b5");
    public static readonly Color FoodIconColor = Color.FromHtml("b6e58f");
    public static readonly Color TimberIconColor = Color.FromHtml("f0cf9a");
    public static readonly Color IronIconColor = Color.FromHtml("cbd6e2");

    public static readonly Color Ink = new(0.045f, 0.055f, 0.062f, 0.97f);
    public static readonly Color InkShadow = new(0f, 0f, 0f, 0.38f);
    public static readonly Color Paper = Color.FromHtml("f4ecd8");
    public static readonly Color Gold = Color.FromHtml("f2cf6b");
    public static readonly Color Good = Color.FromHtml("8fd16a");
    public static readonly Color Warning = Color.FromHtml("f0a04b");
    public static readonly Color Danger = Color.FromHtml("ee5f52");
    public static readonly Color Slow = Color.FromHtml("8ecbff");

    private static readonly Dictionary<char, Color> TerrainColors = new()
    {
        ['G'] = Color.FromHtml("6d8a4d"),
        ['F'] = Color.FromHtml("3f5d39"),
        ['H'] = Color.FromHtml("93805a"),
        ['M'] = Color.FromHtml("79756f"),
        ['S'] = Color.FromHtml("55604a"),
        ['~'] = Color.FromHtml("2c4a60"),
    };

    /// <summary>Colour used for terrain names in tooltips, matching the old 2D map palette.</summary>
    public static Color TerrainColor(TerrainDef terrain) =>
        TerrainColors.TryGetValue(terrain.Code, out Color color)
            ? color
            : new Color(0.8f, 0.2f, 0.8f);

    /// <summary>
    /// Edge i of <see cref="MapProjection.HexPolygonScreen"/> (corner i to corner
    /// i+1) faces this axial neighbour. Corners start top-right and run clockwise.
    /// </summary>
    public static readonly Hex[] EdgeNeighborDirections =
    {
        new(1, 0),   // east: top-right to bottom-right
        new(0, 1),   // south-east: bottom-right to bottom
        new(-1, 1),  // south-west: bottom to bottom-left
        new(-1, 0),  // west: bottom-left to top-left
        new(0, -1),  // north-west: top-left to top
        new(1, -1),  // north-east: top to top-right
    };

    private static readonly Vector2[] ShieldShape =
    {
        new(-0.82f, -0.82f),
        new(0.82f, -0.82f),
        new(0.96f, -0.05f),
        new(0.62f, 0.55f),
        new(0.0f, 0.95f),
        new(-0.62f, 0.55f),
        new(-0.96f, -0.05f),
    };

    public static Color Team(Faction owner) => owner switch
    {
        Faction.Player => PlayerTeam,
        Faction.Enemy => EnemyTeam,
        _ => NeutralTeam,
    };

    public static Color ResourceColor(ResourceType resource) => resource switch
    {
        ResourceType.Food => FoodColor,
        ResourceType.Timber => TimberColor,
        _ => IronColor,
    };

    public static Color ResourceIconColor(ResourceType resource) => resource switch
    {
        ResourceType.Food => FoodIconColor,
        ResourceType.Timber => TimberIconColor,
        _ => IronIconColor,
    };

    public static void DrawCenteredText(
        CanvasItem canvas,
        Font font,
        string text,
        Vector2 center,
        int fontSize,
        Color color,
        int outline = 0)
    {
        Vector2 size = font.GetStringSize(text, HorizontalAlignment.Left, -1, fontSize);
        float baseline = (font.GetAscent(fontSize) - font.GetDescent(fontSize)) * 0.5f;
        var position = new Vector2(center.X - size.X * 0.5f, center.Y + baseline);
        if (outline > 0)
            canvas.DrawStringOutline(font, position, text, HorizontalAlignment.Left, -1, fontSize, outline, Ink);
        canvas.DrawString(font, position, text, HorizontalAlignment.Left, -1, fontSize, color);
    }

    /// <summary>A grain ear: three pairs of kernels on a stalk. Always means food.</summary>
    public static void DrawFoodIcon(CanvasItem canvas, Vector2 center, float radius, Color color)
    {
        float stemWidth = MathF.Max(1.4f, radius * 0.20f);
        canvas.DrawLine(
            new Vector2(center.X, center.Y + radius),
            new Vector2(center.X, center.Y - radius * 0.90f),
            color,
            stemWidth,
            true);

        float kernelWidth = MathF.Max(1.6f, radius * 0.34f);
        float[] heights = { 0.44f, 0.04f, -0.36f };
        foreach (float height in heights)
        {
            float y = center.Y + radius * height;
            float x0 = radius * 0.08f;
            canvas.DrawLine(
                new Vector2(center.X - x0, y),
                new Vector2(center.X - radius * 0.62f, y - radius * 0.42f),
                color,
                kernelWidth,
                true);
            canvas.DrawLine(
                new Vector2(center.X + x0, y),
                new Vector2(center.X + radius * 0.62f, y - radius * 0.42f),
                color,
                kernelWidth,
                true);
        }

        canvas.DrawLine(
            new Vector2(center.X, center.Y - radius * 0.38f),
            new Vector2(center.X, center.Y - radius * 0.96f),
            color,
            kernelWidth,
            true);
    }

    /// <summary>Two stacked logs seen from the side with end grain. Always means timber.</summary>
    public static void DrawTimberIcon(CanvasItem canvas, Vector2 center, float radius, Color color)
    {
        float length = radius * 1.86f;
        float thickness = MathF.Max(2.2f, radius * 0.42f);
        float gap = thickness * 0.92f;
        float left = center.X - length * 0.5f;
        float right = center.X + length * 0.5f;
        Color endGrain = color.Lightened(0.28f);
        Color heart = color.Darkened(0.35f);

        float[] offsets = { gap * 0.55f, -gap * 0.55f };
        foreach (float offset in offsets)
        {
            float y = center.Y + offset;
            canvas.DrawLine(new Vector2(left, y), new Vector2(right, y), color, thickness, true);
            canvas.DrawCircle(new Vector2(right, y), thickness * 0.5f, endGrain);
            canvas.DrawCircle(new Vector2(right, y), thickness * 0.18f, heart);
        }
    }

    public static void DrawResourceIcon(
        CanvasItem canvas,
        ResourceType resource,
        Vector2 center,
        float radius,
        Color? color = null)
    {
        Color tint = color ?? ResourceIconColor(resource);
        switch (resource)
        {
            case ResourceType.Food:
                DrawFoodIcon(canvas, center, radius, tint);
                break;
            case ResourceType.Timber:
                DrawTimberIcon(canvas, center, radius, tint);
                break;
            default:
                DrawIronIcon(canvas, center, radius, tint);
                break;
        }
    }

    /// <summary>A faceted ore chunk: always means iron.</summary>
    public static void DrawIronIcon(CanvasItem canvas, Vector2 center, float radius, Color color)
    {
        Vector2[] chunk =
        {
            center + new Vector2(-radius * 0.92f, -radius * 0.10f),
            center + new Vector2(-radius * 0.42f, -radius * 0.78f),
            center + new Vector2(radius * 0.38f, -radius * 0.76f),
            center + new Vector2(radius * 0.94f, -radius * 0.04f),
            center + new Vector2(radius * 0.52f, radius * 0.72f),
            center + new Vector2(-radius * 0.38f, radius * 0.74f),
        };
        canvas.DrawColoredPolygon(chunk, color);
        canvas.DrawPolyline(new[]
        {
            chunk[0], chunk[1], chunk[2], chunk[3], chunk[4], chunk[5], chunk[0],
        }, Ink, MathF.Max(1f, radius * 0.16f), true);
        canvas.DrawLine(
            center + new Vector2(-radius * 0.30f, -radius * 0.44f),
            center + new Vector2(radius * 0.24f, radius * 0.30f),
            new Color(1f, 1f, 1f, 0.38f), MathF.Max(1f, radius * 0.16f), true);
        canvas.DrawCircle(
            center + new Vector2(radius * 0.36f, radius * 0.22f),
            MathF.Max(0.9f, radius * 0.10f), new Color(0.1f, 0.12f, 0.14f, 0.5f));
    }

    /// <summary>
    /// A wagon: dark cart bed with a thick team border, two wheels, a drawbar
    /// and resource icons inside the bed. No letters.
    /// </summary>
    public static void DrawCart(
        CanvasItem canvas,
        Vector2 center,
        float scale,
        Color team,
        bool food,
        bool timber)
    {
        float width = 34f * scale;
        float height = 19f * scale;
        Vector2 bedCenter = center + new Vector2(0f, -3f * scale);
        var bed = new Rect2(
            bedCenter - new Vector2(width * 0.5f, height * 0.5f),
            new Vector2(width, height));

        // Drawbar pointing forward (right).
        Vector2 hitchStart = bedCenter + new Vector2(width * 0.5f, 1.5f * scale);
        Vector2 hitchEnd = bedCenter + new Vector2(width * 0.5f + 8f * scale, 5f * scale);
        canvas.DrawLine(hitchStart, hitchEnd, Ink, 3.4f * scale, true);
        canvas.DrawLine(hitchStart, hitchEnd, team, 1.6f * scale, true);

        // Wheels sit behind the lower edge of the bed.
        float wheelRadius = 5.4f * scale;
        float[] wheelX = { -9.5f, 9.5f };
        foreach (float dx in wheelX)
        {
            Vector2 wheel = bedCenter + new Vector2(dx * scale, height * 0.5f + 3.2f * scale);
            canvas.DrawCircle(wheel + new Vector2(0f, 1.2f * scale), wheelRadius + 1.2f * scale, InkShadow);
            canvas.DrawCircle(wheel, wheelRadius, Ink);
            canvas.DrawCircle(wheel, wheelRadius * 0.42f, team);
        }

        // Cart body.
        canvas.DrawRect(new Rect2(bed.Position + new Vector2(1.5f, 2.5f) * scale, bed.Size), InkShadow);
        canvas.DrawRect(bed, Ink);
        canvas.DrawRect(bed, team, false, 3.2f * scale, true);

        // Cargo icons inside the bed.
        if (food && timber)
        {
            DrawFoodIcon(canvas, bedCenter + new Vector2(-7.6f * scale, 0f), 5.0f * scale, FoodIconColor);
            DrawTimberIcon(canvas, bedCenter + new Vector2(7.8f * scale, 0f), 4.8f * scale, TimberIconColor);
        }
        else if (food)
        {
            DrawFoodIcon(canvas, bedCenter, 6.4f * scale, FoodIconColor);
        }
        else if (timber)
        {
            DrawTimberIcon(canvas, bedCenter, 6.0f * scale, TimberIconColor);
        }
    }

    /// <summary>Closed rounded-rectangle path (first point repeated at the end).</summary>
    public static Vector2[] RoundedRectPath(Rect2 rect, float radius, int segments = 4)
    {
        radius = Math.Min(radius, Math.Min(rect.Size.X, rect.Size.Y) * 0.5f);
        var points = new List<Vector2>();
        (Vector2 Corner, float StartDegrees)[] corners =
        {
            (new Vector2(rect.End.X - radius, rect.Position.Y + radius), -90f),
            (new Vector2(rect.End.X - radius, rect.End.Y - radius), 0f),
            (new Vector2(rect.Position.X + radius, rect.End.Y - radius), 90f),
            (new Vector2(rect.Position.X + radius, rect.Position.Y + radius), 180f),
        };

        foreach ((Vector2 corner, float startDegrees) in corners)
        {
            for (int i = 0; i <= segments; i++)
            {
                float angle = Mathf.DegToRad(startDegrees + 90f * i / segments);
                points.Add(corner + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius);
            }
        }

        points.Add(points[0]);
        return points.ToArray();
    }

    public static void DrawRoundedSquare(
        CanvasItem canvas,
        Vector2 center,
        float half,
        float radius,
        Color fill,
        Color border,
        float borderWidth)
    {
        Vector2[] path = RoundedRectPath(
            new Rect2(center - new Vector2(half, half), new Vector2(half * 2f, half * 2f)),
            radius);
        if (fill.A > 0f)
        {
            var fillPoints = new Vector2[path.Length - 1];
            Array.Copy(path, fillPoints, fillPoints.Length);
            canvas.DrawColoredPolygon(fillPoints, fill);
        }

        if (borderWidth > 0f)
            canvas.DrawPolyline(path, border, borderWidth, true);
    }

    /// <summary>
    /// A wooden supply crate with a coloured border. With <paramref name="incoming"/>
    /// a small chevron below it marks an inbound drop.
    /// </summary>
    public static void DrawSupplyCrate(CanvasItem canvas, Vector2 center, float half, Color border, bool incoming = false)
    {
        DrawRoundedSquare(canvas, center + new Vector2(1f, 1.8f), half, half * 0.28f, InkShadow, new Color(0, 0, 0, 0), 0f);
        DrawRoundedSquare(canvas, center, half, half * 0.28f, Color.FromHtml("5d4426"), border, MathF.Max(1.8f, half * 0.34f));
        canvas.DrawLine(
            center + new Vector2(-half * 0.70f, -half * 0.05f),
            center + new Vector2(half * 0.70f, -half * 0.05f),
            new Color(0.18f, 0.12f, 0.06f, 0.65f),
            MathF.Max(1.2f, half * 0.16f),
            true);
        canvas.DrawLine(
            center + new Vector2(0f, -half * 0.70f),
            center + new Vector2(0f, half * 0.70f),
            new Color(border.R, border.G, border.B, 0.85f),
            MathF.Max(1.4f, half * 0.18f),
            true);

        if (!incoming) return;
        Vector2 chevron = center + new Vector2(0f, half + 8f);
        float w = MathF.Max(4.5f, half * 0.62f);
        canvas.DrawLine(chevron + new Vector2(-w, -w * 0.55f), chevron + new Vector2(0f, w * 0.45f), border, 2.6f, true);
        canvas.DrawLine(chevron + new Vector2(w, -w * 0.55f), chevron + new Vector2(0f, w * 0.45f), border, 2.6f, true);
    }

    /// <summary>Closed shield path for squads (first point repeated at the end).</summary>
    public static Vector2[] ShieldPath(Vector2 center, float radius)
    {
        var points = new Vector2[ShieldShape.Length + 1];
        for (int i = 0; i < ShieldShape.Length; i++)
            points[i] = center + ShieldShape[i] * radius;
        points[^1] = points[0];
        return points;
    }

    public static void DrawShield(
        CanvasItem canvas,
        Vector2 center,
        float radius,
        Color fill,
        Color outline,
        float outlineWidth)
    {
        Vector2[] path = ShieldPath(center, radius);
        var fillPoints = new Vector2[path.Length - 1];
        Array.Copy(path, fillPoints, fillPoints.Length);
        canvas.DrawColoredPolygon(fillPoints, fill);

        // Inner highlight plate and dark rim give the token depth.
        Vector2[] inner = ShieldPath(center + new Vector2(0f, -radius * 0.05f), radius * 0.78f);
        var innerPoints = new Vector2[inner.Length - 1];
        Array.Copy(inner, innerPoints, innerPoints.Length);
        canvas.DrawColoredPolygon(innerPoints, new Color(1f, 1f, 1f, 0.10f));

        canvas.DrawPolyline(path, outline, outlineWidth, true);
    }

    public static void DrawDashedLine(
        CanvasItem canvas,
        Vector2 a,
        Vector2 b,
        Color color,
        float width = 2f,
        float phaseOffset = 0f)
    {
        Vector2 delta = b - a;
        float length = delta.Length();
        if (length <= 0.01f) return;
        Vector2 dir = delta / length;
        const float dash = 8f;
        const float gap = 6f;
        float travelled = phaseOffset;

        while (travelled < length)
        {
            float period = Mathf.PosMod(travelled, dash + gap);
            float remaining = period < dash ? dash - period : dash + gap - period;
            float step = Mathf.Min(remaining, length - travelled);
            if (period < dash)
                canvas.DrawLine(a + dir * travelled, a + dir * (travelled + step), color, width, true);
            travelled += step;
        }
    }

    public static void DrawDashedCircle(
        CanvasItem canvas,
        Vector2 center,
        float radius,
        Color color,
        float width = 2f,
        int segments = 14)
    {
        for (int i = 0; i < segments; i++)
        {
            float start = Mathf.Tau * i / segments;
            float end = start + Mathf.Tau / segments * 0.55f;
            canvas.DrawArc(center, radius, start, end, 6, color, width, true);
        }
    }

    public static void DrawDashedRoundedSquare(
        CanvasItem canvas,
        Vector2 center,
        float half,
        float radius,
        Color color,
        float width = 2.4f)
    {
        Vector2[] path = RoundedRectPath(
            new Rect2(center - new Vector2(half, half), new Vector2(half * 2f, half * 2f)),
            radius);
        // Walk the path by length and draw dashes.
        float dash = 7f;
        float gap = 5f;
        float travelled = 0f;
        for (int i = 0; i < path.Length - 1; i++)
        {
            Vector2 a = path[i];
            Vector2 b = path[i + 1];
            float length = a.DistanceTo(b);
            if (length <= 0.001f) continue;
            float position = 0f;
            while (position < length)
            {
                float period = Mathf.PosMod(travelled, dash + gap);
                float remainingInPeriod = period < dash ? dash - period : dash + gap - period;
                float step = Math.Min(remainingInPeriod, length - position);
                if (period < dash)
                {
                    Vector2 from = a.Lerp(b, position / length);
                    Vector2 to = a.Lerp(b, (position + step) / length);
                    canvas.DrawLine(from, to, color, width, true);
                }
                position += step;
                travelled += step;
            }
        }
    }

    public static void DrawBar(
        CanvasItem canvas,
        Vector2 origin,
        float width,
        float height,
        float fraction,
        Color fill)
    {
        var rect = new Rect2(origin, new Vector2(width, height));
        canvas.DrawRect(new Rect2(origin - new Vector2(1f, 1f), new Vector2(width + 2f, height + 2f)), Ink);
        canvas.DrawRect(rect, new Color(0.10f, 0.12f, 0.13f, 0.95f));
        if (fraction <= 0f) return;
        canvas.DrawRect(
            new Rect2(origin, new Vector2(width * Mathf.Clamp(fraction, 0f, 1f), height)),
            fill);
    }

    /// <summary>Offsets for tokens sharing one hex: one is centered, more form a ring.</summary>
    public static Vector2 SharedHexOffset(int index, int count, float spread)
    {
        if (count <= 1) return Vector2.Zero;
        float radius = count <= 3 ? spread : spread * 1.45f;
        float angle = -Mathf.Pi * 0.5f + Mathf.Tau * index / count;
        return new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;
    }

    // ------------------------------------------------------------ combat icons

    /// <summary>Small unit-type glyph: spear, horseshoe or bow.</summary>
    public static void DrawUnitTypeIcon(
        CanvasItem canvas,
        Vector2 center,
        SquadType type,
        Color color,
        float size)
    {
        float weight = Mathf.Max(1.3f, size * 0.2f);
        switch (type)
        {
            case SquadType.Pikeman:
            {
                Vector2 tip = center + new Vector2(size * 0.52f, -size * 0.85f);
                Vector2 butt = center + new Vector2(-size * 0.55f, size * 0.8f);
                canvas.DrawLine(butt, tip, color, weight, true);
                canvas.DrawColoredPolygon(new[]
                {
                    tip,
                    tip + new Vector2(-size * 0.36f, size * 0.16f),
                    tip + new Vector2(size * 0.06f, size * 0.42f),
                }, color);
                canvas.DrawLine(
                    center + new Vector2(-size * 0.26f, size * 0.1f),
                    center + new Vector2(size * 0.3f, -size * 0.14f),
                    color, weight, true);
                break;
            }
            case SquadType.Cavalry:
            {
                canvas.DrawArc(
                    center + new Vector2(0f, -size * 0.12f),
                    size * 0.62f,
                    Mathf.DegToRad(35f),
                    Mathf.DegToRad(325f),
                    14,
                    color,
                    weight,
                    true);
                canvas.DrawLine(
                    center + new Vector2(-size * 0.51f, size * 0.2f),
                    center + new Vector2(-size * 0.51f, size * 0.62f),
                    color, weight, true);
                canvas.DrawLine(
                    center + new Vector2(size * 0.51f, size * 0.2f),
                    center + new Vector2(size * 0.51f, size * 0.62f),
                    color, weight, true);
                break;
            }
            case SquadType.Archer:
            {
                canvas.DrawArc(
                    center + new Vector2(-size * 0.42f, 0f),
                    size * 0.82f,
                    Mathf.DegToRad(-72f),
                    Mathf.DegToRad(72f),
                    14,
                    color,
                    weight,
                    true);
                canvas.DrawLine(
                    center + new Vector2(size * 0.02f, -size * 0.78f),
                    center + new Vector2(size * 0.02f, size * 0.78f),
                    color, Mathf.Max(1f, weight * 0.7f), true);
                canvas.DrawLine(
                    center + new Vector2(-size * 0.12f, 0f),
                    center + new Vector2(size * 0.88f, 0f),
                    color, Mathf.Max(1f, weight * 0.7f), true);
                break;
            }
            case SquadType.Catapult:
            {
                // A-frame with a throwing arm and a stone.
                canvas.DrawLine(
                    center + new Vector2(-size * 0.75f, size * 0.7f),
                    center + new Vector2(0f, -size * 0.45f),
                    color, weight, true);
                canvas.DrawLine(
                    center + new Vector2(size * 0.75f, size * 0.7f),
                    center + new Vector2(0f, -size * 0.45f),
                    color, weight, true);
                canvas.DrawLine(
                    center + new Vector2(-size * 0.9f, size * 0.5f),
                    center + new Vector2(size * 0.9f, size * 0.5f),
                    color, weight, true);
                canvas.DrawLine(
                    center + new Vector2(0f, size * 0.5f),
                    center + new Vector2(size * 0.65f, -size * 0.85f),
                    color, weight, true);
                canvas.DrawCircle(
                    center + new Vector2(size * 0.7f, -size * 0.9f),
                    size * 0.28f,
                    color);
                break;
            }
        }
    }

    public static void DrawDefenseShield(CanvasItem canvas, Vector2 center, float size, Color color)
    {
        Vector2 top = center + new Vector2(0f, -size * 0.95f);
        Vector2 right = center + new Vector2(size * 0.8f, -size * 0.5f);
        Vector2 bottom = center + new Vector2(0f, size * 0.95f);
        Vector2 left = center + new Vector2(-size * 0.8f, -size * 0.5f);
        canvas.DrawColoredPolygon(new[] { top, right, bottom, left },
            new Color(color.R, color.G, color.B, 0.9f));
        canvas.DrawPolyline(new[] { top, right, bottom, left, top }, Ink, 1.3f, true);
    }

    public static void DrawCrossedSwords(CanvasItem canvas, Vector2 center, float size, Color color)
    {
        float weight = Mathf.Max(1.2f, size * 0.2f);
        canvas.DrawLine(
            center + new Vector2(-size * 0.72f, size * 0.72f),
            center + new Vector2(size * 0.72f, -size * 0.72f),
            color, weight, true);
        canvas.DrawLine(
            center + new Vector2(-size * 0.72f, -size * 0.72f),
            center + new Vector2(size * 0.72f, size * 0.72f),
            color, weight, true);
        canvas.DrawLine(
            center + new Vector2(-size * 0.9f, size * 0.28f),
            center + new Vector2(-size * 0.3f, size * 0.9f),
            color, weight, true);
        canvas.DrawLine(
            center + new Vector2(size * 0.9f, size * 0.28f),
            center + new Vector2(size * 0.3f, size * 0.9f),
            color, weight, true);
    }

    public static float SharedHexScale(int count) =>
        count <= 1 ? 1f : count <= 3 ? 0.80f : 0.66f;

    // ------------------------------------------------------------ status icons

    /// <summary>Braced: two upward chevrons planted over a ground bar.</summary>
    public static void DrawBraceIcon(CanvasItem canvas, Vector2 center, float size, Color color)
    {
        float weight = Mathf.Max(1.4f, size * 0.22f);
        canvas.DrawLine(
            center + new Vector2(-size * 0.75f, size * 0.55f),
            center + new Vector2(size * 0.75f, size * 0.55f),
            color, weight, true);
        for (int i = 0; i < 2; i++)
        {
            float y = center.Y + size * 0.25f - i * size * 0.42f;
            canvas.DrawLine(
                new Vector2(center.X - size * 0.55f, y),
                new Vector2(center.X, y - size * 0.42f),
                color, weight, true);
            canvas.DrawLine(
                new Vector2(center.X, y - size * 0.42f),
                new Vector2(center.X + size * 0.55f, y),
                color, weight, true);
        }
    }

    /// <summary>Charging: two forward chevrons.</summary>
    public static void DrawChargeIcon(CanvasItem canvas, Vector2 center, float size, Color color)
    {
        float weight = Mathf.Max(1.4f, size * 0.24f);
        for (int i = 0; i < 2; i++)
        {
            float x = center.X - size * 0.55f + i * size * 0.62f;
            canvas.DrawLine(
                new Vector2(x, center.Y - size * 0.65f),
                new Vector2(x + size * 0.55f, center.Y),
                color, weight, true);
            canvas.DrawLine(
                new Vector2(x + size * 0.55f, center.Y),
                new Vector2(x, center.Y + size * 0.65f),
                color, weight, true);
        }
    }

    /// <summary>
    /// Large solid symbol drawn inside a squad token: a pike, horse head, bow
    /// or siege engine. Meant to stay readable as a single white silhouette.
    /// </summary>
    public static void DrawUnitSymbol(
        CanvasItem canvas,
        Vector2 center,
        SquadType type,
        float size,
        Color color)
    {
        switch (type)
        {
            case SquadType.Pikeman:
            {
                Vector2 butt = center + new Vector2(-size * 0.62f, size * 0.78f);
                Vector2 tip = center + new Vector2(size * 0.60f, -size * 0.80f);
                Vector2 dir = (tip - butt).Normalized();
                Vector2 perp = new(-dir.Y, dir.X);
                float shaft = MathF.Max(2.2f, size * 0.20f);
                canvas.DrawLine(butt, tip - dir * size * 0.16f, color, shaft, true);

                Vector2 headBase = tip - dir * size * 0.46f;
                canvas.DrawColoredPolygon(new[]
                {
                    tip,
                    headBase + perp * size * 0.24f,
                    headBase - perp * size * 0.24f,
                }, color);
                Vector2 guard = tip - dir * size * 0.58f;
                canvas.DrawLine(
                    guard - perp * size * 0.24f,
                    guard + perp * size * 0.24f,
                    color,
                    shaft * 0.72f,
                    true);
                break;
            }
            case SquadType.Cavalry:
            {
                // Simple chess-knight horse head facing right.
                Vector2[] shape =
                {
                    new(-0.72f, 0.86f),
                    new(-0.26f, 0.86f),
                    new(-0.02f, 0.36f),
                    new(0.26f, 0.34f),
                    new(0.78f, 0.34f),
                    new(0.82f, 0.10f),
                    new(0.46f, 0.12f),
                    new(0.28f, -0.06f),
                    new(0.30f, -0.82f),
                    new(0.04f, -0.42f),
                    new(-0.10f, -0.78f),
                    new(-0.30f, -0.22f),
                    new(-0.52f, 0.30f),
                };
                var points = new Vector2[shape.Length];
                for (int i = 0; i < shape.Length; i++)
                    points[i] = center + shape[i] * size;
                canvas.DrawColoredPolygon(points, color);
                break;
            }
            case SquadType.Archer:
            {
                Vector2 bowCenter = center + new Vector2(-size * 0.40f, 0f);
                float bowRadius = size * 0.78f;
                float weight = MathF.Max(2.0f, size * 0.19f);
                canvas.DrawArc(
                    bowCenter,
                    bowRadius,
                    Mathf.DegToRad(-78f),
                    Mathf.DegToRad(78f),
                    16,
                    color,
                    weight,
                    true);

                float tipX = bowCenter.X + Mathf.Cos(Mathf.DegToRad(78f)) * bowRadius;
                float tipY = Mathf.Sin(Mathf.DegToRad(78f)) * bowRadius;
                canvas.DrawLine(
                    new Vector2(tipX, bowCenter.Y - tipY),
                    new Vector2(tipX, bowCenter.Y + tipY),
                    color,
                    MathF.Max(1.4f, size * 0.11f),
                    true);

                // Arrow across the bow, pointing right.
                Vector2 arrowTail = center + new Vector2(-size * 0.58f, 0f);
                Vector2 arrowTip = center + new Vector2(size * 0.92f, 0f);
                canvas.DrawLine(arrowTail, arrowTip - new Vector2(size * 0.18f, 0f),
                    color, MathF.Max(1.8f, size * 0.15f), true);
                canvas.DrawColoredPolygon(new[]
                {
                    arrowTip,
                    arrowTip + new Vector2(-size * 0.38f, -size * 0.22f),
                    arrowTip + new Vector2(-size * 0.38f, size * 0.22f),
                }, color);
                break;
            }
            case SquadType.Catapult:
            {
                float weight = MathF.Max(2.2f, size * 0.20f);
                canvas.DrawLine(
                    center + new Vector2(-size * 0.78f, size * 0.62f),
                    center + new Vector2(0f, -size * 0.28f),
                    color, weight, true);
                canvas.DrawLine(
                    center + new Vector2(size * 0.78f, size * 0.62f),
                    center + new Vector2(0f, -size * 0.28f),
                    color, weight, true);
                canvas.DrawLine(
                    center + new Vector2(-size * 0.86f, size * 0.62f),
                    center + new Vector2(size * 0.86f, size * 0.62f),
                    color, weight, true);
                canvas.DrawLine(
                    center + new Vector2(0f, size * 0.32f),
                    center + new Vector2(size * 0.56f, -size * 0.72f),
                    color, weight, true);
                canvas.DrawCircle(
                    center + new Vector2(size * 0.66f, -size * 0.82f),
                    size * 0.28f,
                    color);
                break;
            }
        }
    }

    /// <summary>
    /// Compact monochrome icon for toolbar buttons and building badges.
    /// Keys match balance/tool keys plus town and camp.
    /// </summary>
    public static void DrawToolIcon(
        CanvasItem canvas,
        string key,
        Vector2 center,
        float size,
        Color color)
    {
        float weight = MathF.Max(1.5f, size * 0.16f);
        switch (key)
        {
            case "town":
            case "settlement":
            {
                // Keep / town hall silhouette.
                canvas.DrawColoredPolygon(new[]
                {
                    center + new Vector2(-size * 0.86f, -size * 0.08f),
                    center + new Vector2(0f, -size * 0.88f),
                    center + new Vector2(size * 0.86f, -size * 0.08f),
                }, color);
                canvas.DrawRect(new Rect2(center + new Vector2(-size * 0.58f, -size * 0.02f),
                    new Vector2(size * 1.16f, size * 0.86f)), color);
                canvas.DrawRect(new Rect2(center + new Vector2(-size * 0.16f, size * 0.28f),
                    new Vector2(size * 0.32f, size * 0.56f)), Ink);
                break;
            }
            case "warehouse":
            {
                // Barn/warehouse: roof plus body with door.
                canvas.DrawColoredPolygon(new[]
                {
                    center + new Vector2(-size * 0.88f, -size * 0.06f),
                    center + new Vector2(0f, -size * 0.86f),
                    center + new Vector2(size * 0.88f, -size * 0.06f),
                }, color);
                canvas.DrawRect(new Rect2(center + new Vector2(-size * 0.68f, -size * 0.04f),
                    new Vector2(size * 1.36f, size * 0.82f)), color);
                canvas.DrawRect(new Rect2(center + new Vector2(-size * 0.26f, size * 0.24f),
                    new Vector2(size * 0.52f, size * 0.54f)), Ink);
                canvas.DrawLine(
                    center + new Vector2(-size * 0.26f, size * 0.24f),
                    center + new Vector2(size * 0.26f, size * 0.78f), Ink, weight * 0.7f, true);
                canvas.DrawLine(
                    center + new Vector2(size * 0.26f, size * 0.24f),
                    center + new Vector2(-size * 0.26f, size * 0.78f), Ink, weight * 0.7f, true);
                break;
            }
            case "depot":
            {
                // Stacked crates.
                DrawRoundedSquare(canvas, center + new Vector2(-size * 0.34f, size * 0.32f),
                    size * 0.44f, size * 0.14f, new Color(0, 0, 0, 0), color, weight);
                DrawRoundedSquare(canvas, center + new Vector2(size * 0.34f, size * 0.32f),
                    size * 0.44f, size * 0.14f, new Color(0, 0, 0, 0), color, weight);
                DrawRoundedSquare(canvas, center + new Vector2(0f, -size * 0.34f),
                    size * 0.44f, size * 0.14f, new Color(0, 0, 0, 0), color, weight);
                canvas.DrawLine(
                    center + new Vector2(-size * 0.72f, size * 0.32f),
                    center + new Vector2(size * 0.04f, size * 0.32f), color, weight * 0.65f, true);
                canvas.DrawLine(
                    center + new Vector2(size * 0.40f, -size * 0.34f),
                    center + new Vector2(size * 0.72f, -size * 0.34f), color, weight * 0.65f, true);
                break;
            }
            case "camp":
            {
                // Tent.
                canvas.DrawColoredPolygon(new[]
                {
                    center + new Vector2(0f, -size * 0.88f),
                    center + new Vector2(size * 0.92f, size * 0.72f),
                    center + new Vector2(-size * 0.92f, size * 0.72f),
                }, color);
                canvas.DrawColoredPolygon(new[]
                {
                    center + new Vector2(0f, -size * 0.05f),
                    center + new Vector2(size * 0.28f, size * 0.72f),
                    center + new Vector2(-size * 0.28f, size * 0.72f),
                }, Ink);
                canvas.DrawLine(
                    center + new Vector2(0f, -size * 0.88f),
                    center + new Vector2(0f, -size * 1.04f), color, weight, true);
                break;
            }
            case "drop_point":
            {
                // Crate with inward chevron.
                DrawRoundedSquare(canvas, center + new Vector2(0f, -size * 0.10f),
                    size * 0.72f, size * 0.20f, new Color(0, 0, 0, 0), color, weight);
                canvas.DrawLine(
                    center + new Vector2(-size * 0.62f, -size * 0.34f),
                    center + new Vector2(size * 0.62f, -size * 0.34f),
                    color, weight * 0.75f, true);
                canvas.DrawLine(
                    center + new Vector2(-size * 0.34f, size * 0.62f),
                    center + new Vector2(0f, size * 0.84f),
                    color, weight * 0.85f, true);
                canvas.DrawLine(
                    center + new Vector2(size * 0.34f, size * 0.62f),
                    center + new Vector2(0f, size * 0.84f),
                    color, weight * 0.85f, true);
                break;
            }
            case "road":
            {
                Vector2 a = center + new Vector2(-size * 0.70f, size * 0.78f);
                Vector2 b = center + new Vector2(size * 0.70f, -size * 0.78f);
                Vector2 dir = (b - a).Normalized();
                Vector2 perp = new(-dir.Y, dir.X);
                float halfWidth = size * 0.36f;
                canvas.DrawLine(a + perp * halfWidth, b + perp * halfWidth, color, weight * 0.8f, true);
                canvas.DrawLine(a - perp * halfWidth, b - perp * halfWidth, color, weight * 0.8f, true);
                for (int i = 0; i < 3; i++)
                {
                    Vector2 p = a.Lerp(b, 0.22f + i * 0.28f);
                    canvas.DrawLine(p - dir * size * 0.13f, p + dir * size * 0.13f,
                        color, weight * 0.9f, true);
                }
                break;
            }
            case "route":
            {
                Vector2 a = center + new Vector2(-size * 0.62f, size * 0.50f);
                Vector2 b = center + new Vector2(size * 0.62f, -size * 0.50f);
                Vector2 dir = (b - a).Normalized();
                Vector2 perp = new(-dir.Y, dir.X);
                canvas.DrawLine(a, b - dir * size * 0.22f, color, weight * 0.9f, true);
                canvas.DrawColoredPolygon(new[]
                {
                    b + dir * size * 0.22f,
                    b - dir * size * 0.20f + perp * size * 0.24f,
                    b - dir * size * 0.20f - perp * size * 0.24f,
                }, color);
                canvas.DrawCircle(a, size * 0.30f, color);
                canvas.DrawCircle(a, size * 0.13f, Ink);
                break;
            }
            case "siege_workshop":
                DrawUnitTypeIcon(canvas, center, SquadType.Catapult, color, size * 0.86f);
                break;
            case "farm":
                DrawFoodIcon(canvas, center, size * 0.78f, color);
                break;
            case "lumber":
                DrawTimberIcon(canvas, center, size * 0.74f, color);
                break;
            case "iron":
                DrawIronIcon(canvas, center, size * 0.78f, color);
                break;
        }
    }

    /// <summary>
    /// Small "needs route" warning icon: a broken route link in a warning
    /// ring, used on the player's own unlinked buildings and extractors.
    /// </summary>
    public static void DrawNeedsRouteIcon(CanvasItem canvas, Vector2 center, float size, Color color)
    {
        canvas.DrawCircle(center + new Vector2(0f, size * 0.10f), size, InkShadow);
        canvas.DrawCircle(center, size, new Color(0.07f, 0.065f, 0.055f, 0.95f));
        canvas.DrawArc(center, size, 0f, Mathf.Tau, 18, color,
            MathF.Max(1.4f, size * 0.24f), true);

        float r = size * 0.52f;
        float weight = MathF.Max(1.2f, size * 0.17f);
        Vector2 left = center + new Vector2(-r, 0f);
        Vector2 right = center + new Vector2(r, 0f);
        canvas.DrawCircle(left, size * 0.19f, color);
        canvas.DrawCircle(right, size * 0.19f, color);
        canvas.DrawLine(center + new Vector2(-r * 0.45f, 0f),
            center + new Vector2(-r * 0.10f, 0f), color, weight, true);
        canvas.DrawLine(center + new Vector2(r * 0.10f, 0f),
            center + new Vector2(r * 0.45f, 0f), color, weight, true);
        canvas.DrawLine(center + new Vector2(-r * 0.62f, -r * 0.62f),
            center + new Vector2(r * 0.62f, r * 0.62f), color, weight, true);
    }

    /// <summary>Slowed: two downward chevrons.</summary>
    public static void DrawSlowIcon(CanvasItem canvas, Vector2 center, float size, Color color)
    {
        float weight = Mathf.Max(1.4f, size * 0.24f);
        for (int i = 0; i < 2; i++)
        {
            float y = center.Y - size * 0.4f + i * size * 0.65f;
            canvas.DrawLine(
                new Vector2(center.X - size * 0.65f, y),
                new Vector2(center.X, y + size * 0.5f),
                color, weight, true);
            canvas.DrawLine(
                new Vector2(center.X, y + size * 0.5f),
                new Vector2(center.X + size * 0.65f, y),
                color, weight, true);
        }
    }
}
