using BreadAndPowder.Sim;
using Godot;
using System.Collections.Generic;
using System.Linq;

namespace BreadAndPowder.Game;

/// <summary>
/// Screen-space road overlay: dashed under-construction and destroyed segments,
/// sabotage progress bars, guard marks, the road drag preview and the Guard road
/// highlight. Active road ribbons themselves are 3D meshes drawn by WorldView3D.
/// </summary>
public sealed partial class RoadView : Node2D
{
    private const float RoadLift = 0.10f;
    private static readonly Color VoidFill = new(0.03f, 0.035f, 0.04f, 0.92f);

    private Simulation? _sim;
    private long _lastTick = -1;
    private int _lastViewRev = -1;
    private MapProjection? _projection;
    private RoadPreview? _preview;
    private HexEdge? _guardEdge;
    private HashSet<HexEdge> _focusedEdges = new();

    public void Initialize(Simulation sim, MapProjection projection)
    {
        _sim = sim;
        _projection = projection;
        QueueRedraw();
    }

    public void SetPreview(RoadPreview? preview)
    {
        _preview = preview;
        QueueRedraw();
    }

    /// <summary>
    /// Road edges related to the current focus, used to tone down non-focused
    /// construction and destruction marks. Active ribbons fade in WorldView3D.
    /// </summary>
    public void SetFocus(HashSet<HexEdge> focusedEdges)
    {
        if (_focusedEdges.SetEquals(focusedEdges)) return;
        _focusedEdges.Clear();
        _focusedEdges.UnionWith(focusedEdges);
        QueueRedraw();
    }

    public void SetGuardHighlight(HexEdge? edge)
    {
        if (_guardEdge == edge) return;
        _guardEdge = edge;
        QueueRedraw();
    }

    public override void _Process(double delta)
    {
        if (PollNeedsRedraw()) QueueRedraw();
    }

    private bool PollNeedsRedraw()
    {
        if (_sim is null || _projection is null) return false;
        if (_sim.TickCount == _lastTick && _projection.ViewRevision == _lastViewRev) return false;
        _lastTick = _sim.TickCount;
        _lastViewRev = _projection.ViewRevision;
        return true;
    }

    public override void _Draw()
    {
        if (_sim is null || _projection is null) return;

        foreach (RoadSegment segment in _sim.Roads.Segments.Values
                     .OrderBy(s => s.Edge.A)
                     .ThenBy(s => s.Edge.B))
            DrawSegment(segment);

        if (_preview is not null)
            DrawPreview(_preview);

        if (_guardEdge is { } edge)
            DrawGuardHighlight(edge);
    }

    private Vector2 Screen(Hex hex) => _projection!.HexToScreen(hex, RoadLift);

    private static Color WithAlpha(Color color, float alpha) =>
        new(color.R, color.G, color.B, Mathf.Clamp(alpha, 0f, 1f));

    private void DrawSegment(RoadSegment segment)
    {
        if (_sim is null || _projection is null) return;

        Vector2 a = Screen(segment.Edge.A);
        Vector2 b = Screen(segment.Edge.B);
        Color owner = TokenArt.Team(segment.Owner);
        bool focused = _focusedEdges.Contains(segment.Edge);
        float eventAlpha = focused ? 1f : 0.8f;

        switch (segment.State)
        {
            case RoadSegmentState.UnderConstruction:
            {
                Color dashed = segment.IsCurrentWork
                    ? (segment.IsRepair ? TokenArt.Good : TokenArt.Warning)
                    : WithAlpha(owner, 0.55f * eventAlpha);
                if (segment.IsCurrentWork)
                    dashed = WithAlpha(dashed, eventAlpha);
                DrawDashedLine(a, b, new Color(0.04f, 0.045f, 0.05f, 0.75f * eventAlpha), 9f, 0f);
                DrawDashedLine(a, b, dashed, 5f, 1f);
                if (segment.IsCurrentWork)
                {
                    Vector2 mid = (a + b) * 0.5f;
                    DrawProgressBar(mid, a.DirectionTo(b), (float)segment.BuildProgress,
                        segment.IsRepair ? TokenArt.Good : TokenArt.Warning, 36f, 7f);
                }
                break;
            }

            case RoadSegmentState.Destroyed:
            {
                DrawDashedLine(a, b, new Color(0.04f, 0.045f, 0.05f, 0.7f * eventAlpha), 9f, 0f);
                DrawDashedLine(a, b, WithAlpha(owner, 0.45f * eventAlpha), 4.5f, 1f);
                Vector2 mid = (a + b) * 0.5f;
                Vector2 dir = a.DirectionTo(b);
                Vector2 perp = new(-dir.Y, dir.X);
                Color cross = WithAlpha(TokenArt.Danger, 0.9f * eventAlpha);
                DrawLine(mid - perp * 7f - dir * 4f, mid + perp * 7f + dir * 4f, cross, 3f, true);
                DrawLine(mid + perp * 7f - dir * 4f, mid - perp * 7f + dir * 4f, cross, 3f, true);
                break;
            }

            case RoadSegmentState.Active:
            {
                if (segment.IsSabotaged)
                {
                    Vector2 mid = (a + b) * 0.5f;
                    DrawProgressBar(mid, a.DirectionTo(b), (float)segment.SabotageFraction, TokenArt.Danger, 36f, 7f);
                }
                if (_sim.IsEdgeGuarded(segment.Edge))
                {
                    Vector2 mid = (a + b) * 0.5f;
                    DrawCircle(mid, 5.5f, TokenArt.Ink);
                    DrawCircle(mid, 3.6f, TokenArt.Gold);
                }
                break;
            }
        }
    }

    private void DrawDashedLine(Vector2 a, Vector2 b, Color color, float width, float phaseOffset)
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
            float remainingInPeriod = period < dash ? dash - period : dash + gap - period;
            float step = Mathf.Min(remainingInPeriod, length - travelled);
            if (period < dash)
            {
                DrawLine(a + dir * travelled, a + dir * (travelled + step), color, width, true);
            }
            travelled += step;
        }
    }

    private void DrawProgressBar(Vector2 center, Vector2 dir, float fraction, Color fill, float length, float thickness)
    {
        fraction = Mathf.Clamp(fraction, 0f, 1f);
        Vector2 half = dir * (length * 0.5f);
        DrawLine(center - half, center + half, VoidFill, thickness + 2.5f, true);
        if (fraction <= 0f) return;
        Vector2 end = center - half + dir * (length * fraction);
        DrawLine(center - half, end, fill, thickness, true);
    }

    private void DrawPreview(RoadPreview preview)
    {
        if (_projection is null) return;

        bool unaffordable = !preview.Legal && preview.Rejection == RoadRejection.NotEnoughTimber;
        foreach (RoadPlanStep step in preview.Steps)
        {
            Vector2 a = Screen(step.From);
            Vector2 b = Screen(step.To);
            Color color;
            float width;
            switch (step.Kind)
            {
                case RoadWorkKind.Skip:
                    color = new Color(0.85f, 0.85f, 0.80f, 0.42f);
                    width = 3.5f;
                    break;
                case RoadWorkKind.Repair:
                    color = unaffordable ? TokenArt.Danger : TokenArt.Good;
                    width = 6f;
                    break;
                default:
                    color = unaffordable
                        ? TokenArt.Danger
                        : (step.SegmentKind == RoadKind.Bridge
                            ? Color.FromHtml("8fd8f2")
                            : TokenArt.Gold);
                    width = 6f;
                    break;
            }

            if (step.Kind == RoadWorkKind.Skip)
            {
                DrawDashedLine(a, b, new Color(0.03f, 0.035f, 0.04f, 0.7f), width + 2f, 0f);
                DrawDashedLine(a, b, color, width, 1f);
            }
            else
            {
                DrawRoadLine(a, b, new Color(0.03f, 0.035f, 0.04f, 0.85f), width + 4f, (width + 4f) * 0.5f);
                DrawRoadLine(a, b, color, width, width * 0.5f);
            }
        }

        if (preview.Path.Count > 0)
        {
            Vector2 first = Screen(preview.Path[0]);
            Vector2 last = Screen(preview.Path[^1]);
            DrawArc(first, 9f, 0f, Mathf.Tau, 20, TokenArt.Paper, 2.5f, true);
            DrawCircle(last, 5.5f, TokenArt.Ink);
            DrawCircle(last, 3.8f, TokenArt.Paper);
        }
    }

    private static void DrawRoadLine(CanvasItem canvas, Vector2 a, Vector2 b, Color color, float width, float capRadius)
    {
        canvas.DrawLine(a, b, color, width, true);
        if (capRadius <= 0f) return;
        canvas.DrawCircle(a, capRadius, color);
        canvas.DrawCircle(b, capRadius, color);
    }

    private void DrawRoadLine(Vector2 a, Vector2 b, Color color, float width, float capRadius) =>
        DrawRoadLine(this, a, b, color, width, capRadius);

    private void DrawGuardHighlight(HexEdge edge)
    {
        if (_projection is null) return;

        Vector2 a = Screen(edge.A);
        Vector2 b = Screen(edge.B);
        var glow = new Color(TokenArt.Gold.R, TokenArt.Gold.G, TokenArt.Gold.B, 0.30f);
        DrawLine(a, b, glow, 20f, true);
        DrawLine(a, b, TokenArt.Ink, 12f, true);
        DrawLine(a, b, TokenArt.Gold, 6.5f, true);
        DrawCircle(a, 7.5f, TokenArt.Ink);
        DrawCircle(a, 5.2f, TokenArt.Gold);
        DrawCircle(b, 7.5f, TokenArt.Ink);
        DrawCircle(b, 5.2f, TokenArt.Gold);
    }
}
