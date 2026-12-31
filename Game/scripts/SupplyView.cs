using BreadAndPowder.Sim;
using Godot;
using System.Collections.Generic;

namespace BreadAndPowder.Game;

/// <summary>
/// Supply coverage presentation. The coloured wash is painted directly onto the
/// 3D terrain by <see cref="WorldView3D"/> (per-hex MultiMesh custom data), so it
/// follows hills, slopes and the camera instead of floating in screen space.
/// This overlay adds the crisp marks that sit on top: hatched unlinked cells,
/// crossed lost cells, the coverage borders and the build-mode field outline.
/// Tab hides the fields but keeps the build ghost visible.
/// </summary>
public sealed partial class SupplyView : Node2D
{
    private static readonly Color HatchColor = new(0.98f, 0.74f, 0.38f, 0.66f);

    // Blend strengths for the terrain wash; the shader mixes the tile palette
    // toward the team colour by this amount.
    private const float LinkedStrength = 0.34f;
    private const float UnlinkedStrength = 0.14f;
    private const float LostStrength = 0.05f;
    private const float GhostLinkedStrength = 0.42f;
    private const float GhostUnlinkedStrength = 0.20f;
    private const float GhostIllegalStrength = 0.28f;

    private Simulation? _sim;
    private MapProjection? _projection;
    private WorldView3D? _world;
    private long _revision = -1;
    private int _viewRevision = -1;
    private BuildPreview? _ghost;
    private bool _showFields = true;

    public bool ShowFields => _showFields;

    public void Initialize(Simulation sim, MapProjection projection, WorldView3D world)
    {
        _sim = sim;
        _projection = projection;
        _world = world;
        _revision = sim.Supply.Revision;
        _viewRevision = projection.ViewRevision;
        PublishTints();
        QueueRedraw();
    }

    public void SetGhost(BuildPreview? preview)
    {
        _ghost = preview;
        PublishTints();
        QueueRedraw();
    }

    public void ToggleFields() => SetFieldsVisible(!_showFields);

    public void SetFieldsVisible(bool visible)
    {
        if (_showFields == visible) return;
        _showFields = visible;
        PublishTints();
        QueueRedraw();
    }

    public override void _Process(double delta)
    {
        if (_sim is null || _projection is null) return;

        if (_sim.Supply.Revision != _revision)
        {
            _revision = _sim.Supply.Revision;
            PublishTints();
        }

        // The marks are screen-space polygons; redraw them whenever the camera
        // moves so they stay registered with the tinted tiles underneath.
        if (_projection.ViewRevision == _viewRevision) return;
        _viewRevision = _projection.ViewRevision;
        if (_showFields || _ghost is not null)
            QueueRedraw();
    }

    // ------------------------------------------------------------ terrain wash

    private void PublishTints()
    {
        var tints = new Dictionary<Hex, Color>();

        if (_showFields && _sim is not null)
        {
            AddFactionTints(tints, Faction.Player);
            AddFactionTints(tints, Faction.Enemy);
        }

        if (_ghost is not null)
            AddGhostTints(tints, _ghost);

        _world?.SetSupplyTints(tints);
    }

    private void AddFactionTints(Dictionary<Hex, Color> tints, Faction faction)
    {
        IReadOnlyDictionary<Hex, SupplyCellState> overlay = _sim!.Supply.OverlayFor(faction);
        if (overlay.Count == 0) return;

        Color team = TokenArt.Team(faction).SrgbToLinear();
        foreach ((Hex hex, SupplyCellState state) in overlay)
        {
            float strength = state switch
            {
                SupplyCellState.Linked => LinkedStrength,
                SupplyCellState.Unlinked => UnlinkedStrength,
                SupplyCellState.Lost => LostStrength,
                _ => 0f,
            };
            if (strength > 0f)
                Blend(tints, hex, team, strength);
        }
    }

    private void AddGhostTints(Dictionary<Hex, Color> tints, BuildPreview preview)
    {
        Color color;
        float strength;

        if (!preview.Legal)
        {
            color = TokenArt.Danger.SrgbToLinear();
            strength = GhostIllegalStrength;
        }
        else if (preview.Linked)
        {
            color = TokenArt.Team(preview.Owner).SrgbToLinear();
            strength = GhostLinkedStrength;
        }
        else
        {
            color = TokenArt.Team(preview.Owner).SrgbToLinear();
            strength = GhostUnlinkedStrength;
        }

        foreach (Hex hex in preview.FieldHexes)
            Blend(tints, hex, color, strength);
    }

    /// <summary>
    /// Composites a second translucent wash over the first, keeping one colour and
    /// strength per hex (the terrain shader blends toward a single colour).
    /// </summary>
    private static void Blend(Dictionary<Hex, Color> tints, Hex hex, Color color, float strength)
    {
        if (strength <= 0f) return;

        if (!tints.TryGetValue(hex, out Color existing))
        {
            tints[hex] = new Color(color.R, color.G, color.B, Mathf.Min(strength, 1f));
            return;
        }

        float previous = existing.A;
        float combined = 1f - (1f - previous) * (1f - strength);
        if (combined <= 1e-5f) return;

        float carry = previous * (1f - strength) / combined;
        float added = strength / combined;
        tints[hex] = new Color(
            existing.R * carry + color.R * added,
            existing.G * carry + color.G * added,
            existing.B * carry + color.B * added,
            Mathf.Min(combined, 1f));
    }

    // ------------------------------------------------------------ marks

    public override void _Draw()
    {
        if (_sim is null || _projection is null) return;

        if (_showFields)
        {
            DrawTeamMarks(Faction.Player);
            DrawTeamMarks(Faction.Enemy);
        }

        if (_ghost is not null)
            DrawGhostMarks(_ghost);
    }

    private void DrawTeamMarks(Faction faction)
    {
        if (_sim is null || _projection is null) return;

        IReadOnlyDictionary<Hex, SupplyCellState> overlay = _sim.Supply.OverlayFor(faction);
        if (overlay.Count == 0) return;

        Color team = TokenArt.Team(faction);
        float lostAlpha = _sim.Balance.View.LostHexMarkAlphaPermille / 1000f;
        var cross = new Color(team.R, team.G, team.B, lostAlpha);
        var linkedBorder = new Color(team.R, team.G, team.B, 0.92f);
        var fullBorder = new Color(team.R, team.G, team.B, 0.58f);

        foreach ((Hex hex, SupplyCellState state) in overlay)
        {
            switch (state)
            {
                case SupplyCellState.Unlinked:
                    DrawHatch(_projection.HexPolygonScreen(hex, 0.06f, 0.10f), HatchColor);
                    break;
                case SupplyCellState.Lost:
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

    private void DrawGhostMarks(BuildPreview preview)
    {
        if (_projection is null) return;

        Color team = TokenArt.Team(preview.Owner);
        Color border = preview.Legal ? team : TokenArt.Danger;
        bool hatch = !preview.Legal || !preview.Linked;
        bool outline = !preview.Legal || preview.Linked;
        var hatchTint = preview.Legal
            ? HatchColor
            : new Color(TokenArt.Danger.R, TokenArt.Danger.G, TokenArt.Danger.B, 0.85f);

        if (hatch)
        {
            foreach (Hex hex in preview.FieldHexes)
                DrawHatch(_projection.HexPolygonScreen(hex, 0.06f, 0.10f), hatchTint);
        }

        if (!outline) return;

        var field = new HashSet<Hex>(preview.FieldHexes);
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
