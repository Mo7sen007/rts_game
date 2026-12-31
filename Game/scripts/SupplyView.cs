using BreadAndPowder.Sim;
using Godot;
using System.Collections.Generic;

namespace BreadAndPowder.Game;

/// <summary>
/// Draws supply coverage per team in screen space, projected onto the 3D tiles:
/// - solid team tint for hexes effectively covered by a linked building,
/// - hatched team tint for hexes effectively covered only by unlinked buildings
///   (running on local stock),
/// - faint tint with a crossed mark for hexes inside a building's full coverage
///   that are currently lost because stock is too low for that distance.
/// The strongest linked border traces the effective linked area, while a soft
/// team border always traces the full potential coverage. Tab hides the overlay
/// but keeps the build-mode ghost field visible.
/// </summary>
public sealed partial class SupplyView : Node2D
{
    private static readonly Color HatchColor = new(0.98f, 0.74f, 0.38f, 0.66f);
    private static readonly Color LinkedFill = new(1f, 1f, 1f, 0.24f);
    private static readonly Color UnlinkedFill = new(1f, 1f, 1f, 0.10f);
    private static readonly Color LostFill = new(1f, 1f, 1f, 0.035f);

    private Simulation? _sim;
    private MapProjection? _projection;
    private long _revision = -1;
    private BuildPreview? _ghost;
    private bool _showFields = true;

    public bool ShowFields => _showFields;

    public void Initialize(Simulation sim, MapProjection projection)
    {
        _sim = sim;
        _projection = projection;
        _revision = sim.Supply.Revision;
        QueueRedraw();
    }

    public void SetGhost(BuildPreview? preview)
    {
        _ghost = preview;
        QueueRedraw();
    }

    public void ToggleFields() => SetFieldsVisible(!_showFields);

    public void SetFieldsVisible(bool visible)
    {
        if (_showFields == visible) return;
        _showFields = visible;
        QueueRedraw();
    }

    public override void _Process(double delta)
    {
        if (_sim is null) return;
        if (_sim.Supply.Revision == _revision) return;

        _revision = _sim.Supply.Revision;
        if (_showFields) QueueRedraw();
    }

    public override void _Draw()
    {
        if (_sim is null || _projection is null) return;

        if (_showFields)
        {
            DrawTeamFields(Faction.Player);
            DrawTeamFields(Faction.Enemy);
        }

        if (_ghost is not null)
            DrawGhostField(_ghost);
    }

    private void DrawTeamFields(Faction faction)
    {
        if (_sim is null || _projection is null) return;

        IReadOnlyDictionary<Hex, SupplyCellState> overlay = _sim.Supply.OverlayFor(faction);
        if (overlay.Count == 0) return;

        Color team = TokenArt.Team(faction);
        var linkedFill = new Color(team.R * LinkedFill.R, team.G * LinkedFill.G, team.B * LinkedFill.B, LinkedFill.A);
        var unlinkedFill = new Color(team.R * UnlinkedFill.R, team.G * UnlinkedFill.G, team.B * UnlinkedFill.B, UnlinkedFill.A);
        var lostFill = new Color(team.R * LostFill.R, team.G * LostFill.G, team.B * LostFill.B, LostFill.A);
        float lostAlpha = _sim.Balance.View.LostHexMarkAlphaPermille / 1000f;
        var cross = new Color(team.R, team.G, team.B, lostAlpha);
        var linkedBorder = new Color(team.R, team.G, team.B, 0.92f);
        var fullBorder = new Color(team.R, team.G, team.B, 0.58f);

        foreach ((Hex hex, SupplyCellState state) in overlay)
        {
            switch (state)
            {
                case SupplyCellState.Linked:
                    DrawColoredPolygon(_projection.HexPolygonScreen(hex, 0.05f, -0.02f), linkedFill);
                    break;
                case SupplyCellState.Unlinked:
                    DrawColoredPolygon(_projection.HexPolygonScreen(hex, 0.05f, -0.02f), unlinkedFill);
                    DrawHatch(_projection.HexPolygonScreen(hex, 0.06f, 0.10f), HatchColor);
                    break;
                case SupplyCellState.Lost:
                    DrawColoredPolygon(_projection.HexPolygonScreen(hex, 0.05f, -0.02f), lostFill);
                    DrawCross(hex, cross);
                    break;
            }
        }

        // Soft outer boundary around the full potential coverage (effective + lost).
        foreach ((Hex hex, SupplyCellState _) in overlay)
        {
            Vector2[] corners = _projection.HexPolygonScreen(hex, 0.06f, 0f);
            for (int i = 0; i < 6; i++)
            {
                Hex neighbor = hex + TokenArt.EdgeNeighborDirections[i];
                if (overlay.ContainsKey(neighbor)) continue;
                DrawLine(corners[i], corners[(i + 1) % 6], fullBorder, 2.2f, true);
            }
        }

        // Strong border around the effective linked area.
        foreach ((Hex hex, SupplyCellState state) in overlay)
        {
            if (state != SupplyCellState.Linked) continue;

            Vector2[] corners = _projection.HexPolygonScreen(hex, 0.06f, 0f);
            for (int i = 0; i < 6; i++)
            {
                Hex neighbor = hex + TokenArt.EdgeNeighborDirections[i];
                if (overlay.TryGetValue(neighbor, out SupplyCellState neighborState) &&
                    neighborState == SupplyCellState.Linked)
                    continue;

                DrawLine(corners[i], corners[(i + 1) % 6], linkedBorder, 2.8f, true);
            }
        }
    }

    private void DrawCross(Hex hex, Color color)
    {
        Vector2[] corners = _projection!.HexPolygonScreen(hex, 0.06f, 0.11f);
        DrawLine(corners[0], corners[3], color, 2.4f, true);
        DrawLine(corners[1], corners[4], color, 2.4f, true);
    }

    private void DrawGhostField(BuildPreview preview)
    {
        if (_projection is null) return;

        Color team = TokenArt.Team(preview.Owner);
        Color fill;
        Color border;
        bool hatch;
        bool outline;

        if (!preview.Legal)
        {
            fill = new Color(TokenArt.Danger.R, TokenArt.Danger.G, TokenArt.Danger.B, 0.22f);
            border = new Color(TokenArt.Danger.R, TokenArt.Danger.G, TokenArt.Danger.B, 0.95f);
            hatch = true;
            outline = true;
        }
        else if (preview.Linked)
        {
            fill = new Color(team.R, team.G, team.B, 0.30f);
            border = new Color(team.R, team.G, team.B, 0.95f);
            hatch = false;
            outline = true;
        }
        else
        {
            fill = new Color(team.R, team.G, team.B, 0.14f);
            border = new Color(team.R, team.G, team.B, 0.95f);
            hatch = true;
            outline = false;
        }

        var field = new HashSet<Hex>(preview.FieldHexes);
        var hatchTint = hatch
            ? new Color(HatchColor.R, HatchColor.G, HatchColor.B, 0.85f)
            : HatchColor;

        foreach (Hex hex in field)
        {
            DrawColoredPolygon(_projection.HexPolygonScreen(hex, 0.05f, -0.02f), fill);
            if (hatch) DrawHatch(_projection.HexPolygonScreen(hex, 0.06f, 0.10f), hatchTint);
        }

        if (!outline) return;

        foreach (Hex hex in field)
        {
            Vector2[] corners = _projection.HexPolygonScreen(hex, 0.06f, 0f);
            for (int i = 0; i < 6; i++)
            {
                Hex neighbor = hex + TokenArt.EdgeNeighborDirections[i];
                if (field.Contains(neighbor)) continue;
                DrawLine(corners[i], corners[(i + 1) % 6], border, 2.8f, true);
            }
        }
    }

    private void DrawHatch(Vector2[] polygon, Color color)
    {
        float minX = float.MaxValue, maxX = float.MinValue;
        float minY = float.MaxValue, maxY = float.MinValue;
        foreach (Vector2 point in polygon)
        {
            minX = Mathf.Min(minX, point.X);
            maxX = Mathf.Max(maxX, point.X);
            minY = Mathf.Min(minY, point.Y);
            maxY = Mathf.Max(maxY, point.Y);
        }

        float height = maxY - minY;
        if (height < 1f) return;
        const float spacing = 7f;
        for (float x = minX - height; x < maxX + spacing; x += spacing)
        {
            var line = new[] { new Vector2(x, minY), new Vector2(x + height, maxY) };
            Godot.Collections.Array<Vector2[]> segments =
                Geometry2D.IntersectPolylineWithPolygon(line, polygon);
            foreach (Vector2[] segment in segments)
            {
                if (segment.Length >= 2)
                    DrawLine(segment[0], segment[^1], color, 1.5f, true);
            }
        }
    }
}
