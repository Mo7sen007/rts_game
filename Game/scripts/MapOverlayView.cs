using BreadAndPowder.Sim;
using Godot;

namespace BreadAndPowder.Game;

/// <summary>Screen-space overlay: hovered hex highlight aligned to the 3D tile top.</summary>
public sealed partial class MapOverlayView : Node2D
{
    private static readonly Color HoverColor = new(0.98f, 0.93f, 0.72f, 0.95f);

    private MapProjection? _projection;
    private Hex? _hover;

    public void Initialize(MapProjection projection)
    {
        _projection = projection;
        QueueRedraw();
    }

    public void SetHover(Hex? coord)
    {
        if (_hover == coord) return;
        _hover = coord;
        QueueRedraw();
    }

    public override void _Draw()
    {
        if (_projection is null || _hover is not { } hover) return;

        Vector2[] polygon = _projection.HexPolygonScreen(hover, lift: 0.07f, inset: -0.02f);
        DrawColoredPolygon(polygon, new Color(0.98f, 0.93f, 0.72f, 0.07f));
        var closed = new Vector2[7];
        polygon.CopyTo(closed, 0);
        closed[6] = closed[0];
        DrawPolyline(closed, new Color(0.02f, 0.03f, 0.03f, 0.55f), 5.5f, true);
        DrawPolyline(closed, HoverColor, 2.6f, true);
    }
}
