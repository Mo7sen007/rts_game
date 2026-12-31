using BreadAndPowder.Sim;
using Godot;

namespace BreadAndPowder.Game;

/// <summary>
/// Draws each player town's rally flag and, while rally mode is active, a dashed
/// line and ghost flag from the chosen town to the hovered hex. Screen space,
/// projected through the shared map projection.
/// </summary>
public sealed partial class RallyView : Node2D
{
    private const float Lift = 0.18f;

    private Simulation? _sim;
    private long _lastTick = -1;
    private int _lastViewRev = -1;
    private MapProjection? _projection;
    private int _focusTownId;
    private Hex? _hover;

    public void Initialize(Simulation sim, MapProjection projection)
    {
        _sim = sim;
        _projection = projection;
        QueueRedraw();
    }

    public void SetMode(int townId, Hex? hover)
    {
        _focusTownId = townId;
        _hover = hover;
        QueueRedraw();
    }

    public void SetHover(Hex? hover)
    {
        if (_hover == hover) return;
        _hover = hover;
        QueueRedraw();
    }

    public override void _Process(double delta)
    {
        if (_sim is null || _projection is null) return;
        if (_sim.TickCount == _lastTick && _projection.ViewRevision == _lastViewRev) return;
        _lastTick = _sim.TickCount;
        _lastViewRev = _projection.ViewRevision;
        QueueRedraw();
    }

    public override void _Draw()
    {
        if (_sim is null || _projection is null) return;

        foreach (Building building in _sim.Buildings)
        {
            if (building.Owner != Faction.Player ||
                building.Def.Key != "town" ||
                building.RallyPoint is not { } rally)
                continue;

            Vector2 from = _projection.HexToScreen(building.Position, Lift);
            Vector2 to = _projection.HexToScreen(rally, Lift);
            var faint = new Color(TokenArt.Gold.R, TokenArt.Gold.G, TokenArt.Gold.B, 0.3f);
            TokenArt.DrawDashedLine(this, from, to, faint, 1.6f, 0f);
            DrawFlag(to, TokenArt.Gold, 1f);
        }

        if (_focusTownId <= 0 || _sim.GetBuilding(_focusTownId) is not { } town) return;

        Vector2 origin = _projection.HexToScreen(town.Position, Lift);
        if (_hover is { } hover)
        {
            bool legal = _sim.Map.Contains(hover) && _sim.Map.IsPassable(hover);
            Color color = legal ? TokenArt.Gold : TokenArt.Danger;
            Vector2 target = _projection.HexToScreen(hover, Lift);
            TokenArt.DrawDashedLine(this, origin, target, color, 2.2f, 0f);
            DrawFlag(target, color, 1f);
            TokenArt.DrawDashedCircle(this, target, 18f, color, 2f, 12);
        }
        else
        {
            TokenArt.DrawDashedCircle(this, origin, 24f, TokenArt.Gold, 2f, 12);
        }
    }

    private void DrawFlag(Vector2 position, Color color, float scale)
    {
        float pole = 20f * scale;
        Vector2 top = position + new Vector2(0f, -pole);
        DrawLine(position, top, TokenArt.Ink, 3.2f, true);
        DrawLine(position, top, color, 1.6f, true);
        DrawColoredPolygon(new[]
        {
            top,
            top + new Vector2(14f * scale, 4f * scale),
            top + new Vector2(0f, 9f * scale),
        }, color);
        DrawCircle(position, 2.6f, TokenArt.Ink);
        DrawCircle(position, 1.5f, color);
    }
}
