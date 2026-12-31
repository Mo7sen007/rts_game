using BreadAndPowder.Sim;
using Godot;
using System.Collections.Generic;

namespace BreadAndPowder.Game;

/// <summary>
/// Presentation-only hex map. Reads immutable simulation data; owns no game
/// state except the hovered coordinate and current zoom. Terrain letters only
/// appear when zoomed in past the threshold or when a hex is hovered.
/// </summary>
public sealed partial class HexMapView : Node2D
{
    public const float HexRadius = 34f;

    private static readonly float Sqrt3 = Mathf.Sqrt(3f);

    private static readonly Dictionary<char, Color> TerrainFills = new()
    {
        ['G'] = Color.FromHtml("6d8a4d"),
        ['F'] = Color.FromHtml("3f5d39"),
        ['H'] = Color.FromHtml("93805a"),
        ['M'] = Color.FromHtml("79756f"),
        ['S'] = Color.FromHtml("55604a"),
        ['~'] = Color.FromHtml("2c4a60"),
    };

    private static readonly Dictionary<char, Color> TerrainText = new()
    {
        ['G'] = new Color(0.94f, 0.96f, 0.86f, 0.80f),
        ['F'] = new Color(0.90f, 0.92f, 0.82f, 0.85f),
        ['H'] = new Color(0.96f, 0.93f, 0.84f, 0.82f),
        ['M'] = new Color(0.95f, 0.93f, 0.87f, 0.86f),
        ['S'] = new Color(0.88f, 0.90f, 0.80f, 0.82f),
        ['~'] = new Color(0.74f, 0.86f, 0.94f, 0.80f),
    };

    private static readonly Color GridColor = new(0.03f, 0.04f, 0.04f, 0.42f);
    private static readonly Color HoverColor = new(0.98f, 0.93f, 0.72f, 0.95f);
    private static readonly Color LetterOutline = new(0.03f, 0.04f, 0.035f, 0.72f);

    private HexMap? _map;
    private Hex? _hover;
    private Rect2 _mapBounds;
    private float _zoom = 1f;
    private float _letterZoom = 1.15f;
    private bool _lettersVisible;

    public Rect2 MapBounds => _mapBounds;

    public string MapName => _map?.Name ?? string.Empty;

    public void Initialize(HexMap map)
    {
        _map = map;
        RecalculateBounds();
        QueueRedraw();
    }

    public void SetHover(Hex? coord)
    {
        if (_hover == coord) return;
        _hover = coord;
        QueueRedraw();
    }

    public void SetZoom(float zoom)
    {
        if (Mathf.IsEqualApprox(_zoom, zoom)) return;
        _zoom = zoom;
        bool letters = zoom >= _letterZoom;
        if (letters != _lettersVisible)
        {
            _lettersVisible = letters;
            QueueRedraw();
        }
    }

    public void SetLetterZoom(float zoom)
    {
        _letterZoom = zoom;
        _lettersVisible = _zoom >= _letterZoom;
        QueueRedraw();
    }

    public static Color TerrainColor(TerrainDef terrain) =>
        TerrainFills.TryGetValue(terrain.Code, out Color color)
            ? color
            : new Color(0.8f, 0.2f, 0.8f);

    public Vector2 HexToWorld(Hex hex)
    {
        return new Vector2(
            HexRadius * Sqrt3 * (hex.Q + hex.R * 0.5f),
            HexRadius * 1.5f * hex.R);
    }

    public Hex WorldToHex(Vector2 world)
    {
        float fq = (Sqrt3 / 3f * world.X - world.Y / 3f) / HexRadius;
        float fr = (2f / 3f * world.Y) / HexRadius;

        float x = fq;
        float z = fr;
        float y = -x - z;

        int rx = Mathf.RoundToInt(x);
        int ry = Mathf.RoundToInt(y);
        int rz = Mathf.RoundToInt(z);

        float dx = Mathf.Abs(rx - x);
        float dy = Mathf.Abs(ry - y);
        float dz = Mathf.Abs(rz - z);

        if (dx > dy && dx > dz)
            rx = -ry - rz;
        else if (dy > dz)
            ry = -rx - rz;
        else
            rz = -rx - ry;

        return new Hex(rx, rz);
    }

    public override void _Draw()
    {
        if (_map is null) return;

        Font font = ThemeDB.FallbackFont;
        const int terrainFontSize = 15;
        float ascent = font.GetAscent(terrainFontSize);
        float descent = font.GetDescent(terrainFontSize);

        foreach (HexMapTile tile in _map.Tiles)
        {
            Vector2 center = HexToWorld(tile.Coord);
            Color fill = TerrainColor(tile.Terrain);

            bool hovered = _hover is { } hoveredCoord && hoveredCoord == tile.Coord;
            if (hovered)
                fill = fill.Lightened(0.16f);

            Vector2[] polygon = HexCorners(center, closed: false);
            DrawColoredPolygon(polygon, fill);
            DrawPolyline(HexCorners(center, closed: true), GridColor, 1.0f, true);
        }

        DrawRoads();

        foreach (HexMapTile tile in _map.Tiles)
        {
            bool hovered = _hover is { } hoveredCoord && hoveredCoord == tile.Coord;
            if (!_lettersVisible && !hovered) continue;

            Vector2 center = HexToWorld(tile.Coord);
            string letter = tile.Terrain.Code.ToString();
            Vector2 textSize = font.GetStringSize(letter, HorizontalAlignment.Left, -1, terrainFontSize);
            var textPosition = new Vector2(
                center.X - textSize.X * 0.5f,
                center.Y + (ascent - descent) * 0.5f);
            Color letterColor = TerrainText.TryGetValue(tile.Terrain.Code, out Color mapped)
                ? mapped
                : new Color(1, 1, 1, 0.8f);
            if (hovered) letterColor = Color.FromHtml("fff6d8");

            DrawStringOutline(
                font, textPosition, letter, HorizontalAlignment.Left, -1,
                terrainFontSize, 4, LetterOutline);
            DrawString(
                font, textPosition, letter, HorizontalAlignment.Left, -1,
                terrainFontSize, letterColor);
        }

        if (_hover is { } hover)
        {
            Vector2 center = HexToWorld(hover);
            DrawPolyline(HexCorners(center, closed: true), HoverColor, 3.0f, true);
        }
    }

    private void DrawRoads()
    {
        if (_map is null) return;

        var dark = new Color(0.055f, 0.05f, 0.035f, 0.78f);
        var light = Color.FromHtml("c8ad74");

        foreach (HexEdge edge in _map.Roads)
        {
            Vector2 a = HexToWorld(edge.A);
            Vector2 b = HexToWorld(edge.B);
            DrawLine(a, b, dark, 9f, true);
            DrawCircle(a, 4.5f, dark);
            DrawCircle(b, 4.5f, dark);
        }

        foreach (HexEdge edge in _map.Roads)
        {
            Vector2 a = HexToWorld(edge.A);
            Vector2 b = HexToWorld(edge.B);
            DrawLine(a, b, light, 4.5f, true);
            DrawCircle(a, 2.25f, light);
            DrawCircle(b, 2.25f, light);
        }
    }

    private static Vector2[] HexCorners(Vector2 center, bool closed)
    {
        Vector2[] points = HexPolygon(center);
        if (!closed) return points;

        var closedPoints = new Vector2[7];
        points.CopyTo(closedPoints, 0);
        closedPoints[6] = closedPoints[0];
        return closedPoints;
    }

    /// <summary>
    /// Six corners of a pointy-top hex clockwise from top-right, optionally
    /// inset for overlays. Edge i (corner i to i+1) faces
    /// TokenArt.EdgeNeighborDirections[i].
    /// </summary>
    public static Vector2[] HexPolygon(Vector2 center, float inset = 0f)
    {
        float radius = HexRadius - inset;
        var points = new Vector2[6];
        for (int i = 0; i < 6; i++)
        {
            float angle = Mathf.DegToRad(60f * i - 30f);
            points[i] = center + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;
        }
        return points;
    }

    private void RecalculateBounds()
    {
        if (_map is null || _map.Tiles.Count == 0)
        {
            _mapBounds = new Rect2();
            return;
        }

        Vector2 min = new(float.MaxValue, float.MaxValue);
        Vector2 max = new(float.MinValue, float.MinValue);
        foreach (HexMapTile tile in _map.Tiles)
        {
            Vector2 center = HexToWorld(tile.Coord);
            min = new Vector2(Mathf.Min(min.X, center.X), Mathf.Min(min.Y, center.Y));
            max = new Vector2(Mathf.Max(max.X, center.X), Mathf.Max(max.Y, center.Y));
        }

        var padding = new Vector2(HexRadius * Sqrt3 * 0.5f, HexRadius);
        _mapBounds = new Rect2(min - padding, max - min + padding * 2f);
    }
}
