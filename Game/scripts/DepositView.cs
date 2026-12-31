using BreadAndPowder.Sim;
using Godot;
using System.Linq;

namespace BreadAndPowder.Game;

/// <summary>
/// Marks neutral iron veins on the map before a mine is built. Once an Iron
/// Mine exists on the hex the 3D extractor model takes over.
/// </summary>
public sealed partial class DepositView : Node2D
{
    private Simulation? _sim;
    private MapProjection? _projection;
    private long _lastTick = -1;
    private int _lastViewRev = -1;

    public void Initialize(Simulation sim, MapProjection projection)
    {
        _sim = sim;
        _projection = projection;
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

        Font font = ThemeDB.FallbackFont;
        foreach (MapSite site in _sim.Map.Sites.Where(s => s.Kind == MapSiteKind.IronDeposit))
        {
            if (_sim.ExtractorAt(site.Position) is not null) continue;

            Vector2 center = _projection.HexToScreen(site.Position, 0.10f);
            float radius = Mathf.Clamp(_projection.ScreenHexRadius * 0.55f, 7f, 20f);

            DrawCircle(center, radius + 4f, new Color(0.04f, 0.05f, 0.06f, 0.72f));
            DrawArc(center, radius + 4f, 0f, Mathf.Tau, 24,
                new Color(TokenArt.IronIconColor.R, TokenArt.IronIconColor.G,
                    TokenArt.IronIconColor.B, 0.55f), 1.6f, true);
            TokenArt.DrawIronIcon(this, center, radius, TokenArt.IronIconColor);

            if (radius > 12f)
            {
                TokenArt.DrawCenteredText(
                    this, font, "IRON", center + new Vector2(0f, radius + 13f), 9,
                    TokenArt.IronIconColor, outline: 3);
            }
        }
    }
}
