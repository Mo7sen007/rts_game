using BreadAndPowder.Sim;
using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

namespace BreadAndPowder.Game;

/// <summary>Overlay data for the route draft (picking endpoints, editing waypoints).</summary>
public sealed record RouteDraftOverlay(
    IReadOnlyList<Hex> Highlights,
    Hex? SourceHex,
    IReadOnlyList<Hex>? Path,
    bool PathLegal,
    IReadOnlyList<Hex> Waypoints,
    Hex? ActiveWaypoint);

/// <summary>
/// Draws shipment routes in screen space over the 3D map as arrowed lines in
/// team colours, warning badges with the reason for paused / blocked / starved
/// routes, and the route draft (candidate endpoints, suggested path, waypoint
/// handles).
/// </summary>
public sealed partial class ShipmentView : Node2D
{
    public const float RouteLift = 0.16f;

    private Simulation? _sim;
    private long _lastTick = -1;
    private int _lastViewRev = -1;
    private MapProjection? _projection;
    private int _selectedShipmentId;
    private int _hoveredShipmentId;
    private HashSet<int> _focused = new();
    private RouteDraftOverlay? _draft;

    public void Initialize(Simulation sim, MapProjection projection)
    {
        _sim = sim;
        _projection = projection;
        QueueRedraw();
    }

    public void SetSelectedShipment(int id)
    {
        if (_selectedShipmentId == id) return;
        _selectedShipmentId = id;
        QueueRedraw();
    }

    /// <summary>Routes highlighted because they are hovered or related to the current selection.</summary>
    public void SetFocus(int hoveredShipmentId, HashSet<int> focusedShipmentIds)
    {
        if (_hoveredShipmentId == hoveredShipmentId && _focused.SetEquals(focusedShipmentIds)) return;
        _hoveredShipmentId = hoveredShipmentId;
        _focused.Clear();
        _focused.UnionWith(focusedShipmentIds);
        QueueRedraw();
    }

    private bool IsFocused(Shipment shipment) =>
        shipment.Id == _selectedShipmentId ||
        shipment.Id == _hoveredShipmentId ||
        _focused.Contains(shipment.Id);

    public void SetDraft(RouteDraftOverlay? overlay)
    {
        _draft = overlay;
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

        DrawDraftHighlights();

        foreach (Shipment shipment in _sim.Shipments.OrderBy(s => s.Id))
            DrawRoute(shipment);
        foreach (Shipment shipment in _sim.Shipments.OrderBy(s => s.Id))
            DrawWarning(shipment);

        DrawWagonProgress();
        DrawDraftPath();
    }

    /// <summary>
    /// A small progress ring over wagons that are loading or unloading, so the
    /// unload beat is visibly doing something instead of looking stuck.
    /// </summary>
    private void DrawWagonProgress()
    {
        if (_sim is null || _projection is null) return;

        foreach (ShipmentWagon wagon in _sim.EnumerateWagons())
        {
            if (wagon.State is not (ShipmentWagonState.Loading or ShipmentWagonState.Unloading))
                continue;
            if (wagon.TimerTotalTicks <= 0) continue;

            float progress = 1f - (float)wagon.TimerTicks / wagon.TimerTotalTicks;
            Vector2 center = _projection.HexToScreen(wagon.Position, 0.30f) + new Vector2(0f, -16f);
            Color color = wagon.State == ShipmentWagonState.Unloading
                ? TokenArt.Good
                : TokenArt.Gold;
            DrawArc(center, 11f, 0f, Mathf.Tau, 24,
                new Color(0.02f, 0.03f, 0.035f, 0.65f), 4.2f, true);
            DrawArc(center, 11f, -Mathf.Pi * 0.5f,
                -Mathf.Pi * 0.5f + Mathf.Tau * Mathf.Clamp(progress, 0f, 1f), 24,
                color, 2.8f, true);
        }
    }

    // ------------------------------------------------------------ routes

    private void DrawRoute(Shipment shipment)
    {
        if (shipment.Path.Count == 0) return;

        var points = new List<Vector2> { _projection!.HexToScreen(shipment.SourcePosition, RouteLift) };
        foreach (Hex hex in shipment.Path)
            points.Add(_projection.HexToScreen(hex, RouteLift));
        if (points.Count < 2) return;

        bool selected = shipment.Id == _selectedShipmentId;
        bool hovered = shipment.Id == _hoveredShipmentId;
        bool focused = IsFocused(shipment);
        bool paused = shipment.IsPaused;
        bool blocked = shipment.IsRouteBlocked;
        Color team = TokenArt.Team(shipment.Owner);
        ViewRules view = _sim!.Balance.View;

        float alpha = (focused ? view.FocusedRouteAlphaPermille : view.UnfocusedRouteAlphaPermille) / 1000f;
        if (!focused && shipment.Owner == Faction.Enemy) alpha *= 0.8f;

        Color line = paused
            ? new Color(0.62f, 0.66f, 0.65f, alpha * 0.85f)
            : new Color(team.R, team.G, team.B, alpha);
        if (blocked && !paused)
            line = new Color(TokenArt.Danger.R, TokenArt.Danger.G, TokenArt.Danger.B, alpha);

        Vector2[] polyline = points.ToArray();
        if (selected)
            DrawPolyline(polyline, new Color(TokenArt.Gold.R, TokenArt.Gold.G, TokenArt.Gold.B, 0.42f), 9.5f, true);
        else if (hovered)
            DrawPolyline(polyline, new Color(TokenArt.Gold.R, TokenArt.Gold.G, TokenArt.Gold.B, 0.22f), 8f, true);

        float width = selected ? 3.8f : focused ? 3.2f : 1.9f;
        float underlayWidth = selected ? 6.6f : focused ? 6.0f : 3.8f;
        DrawPolyline(polyline, new Color(0.02f, 0.025f, 0.03f, focused ? 0.40f : 0.14f), underlayWidth, true);
        DrawPolyline(polyline, line, width, true);
        DrawArrows(points, line,
            spacing: focused ? 96f : 150f,
            size: focused ? 8.2f : 5.6f);
    }

    private void DrawArrows(IReadOnlyList<Vector2> points, Color color, float spacing, float size)
    {
        float nextAt = spacing * 0.6f;
        float travelled = 0f;

        for (int i = 0; i < points.Count - 1; i++)
        {
            Vector2 a = points[i];
            Vector2 b = points[i + 1];
            float length = a.DistanceTo(b);
            if (length < 0.01f) continue;

            Vector2 dir = (b - a) / length;
            Vector2 perp = new(-dir.Y, dir.X);
            while (nextAt <= travelled + length)
            {
                float t = (nextAt - travelled) / length;
                Vector2 pos = a.Lerp(b, t);
                Vector2 tip = pos + dir * size;
                Vector2 left = pos - dir * (size * 0.62f) + perp * (size * 0.72f);
                Vector2 right = pos - dir * (size * 0.62f) - perp * (size * 0.72f);
                DrawColoredPolygon(new[] { tip, left, right }, color);
                nextAt += spacing;
            }
            travelled += length;
        }
    }

    // ------------------------------------------------------------ warnings

    private void DrawWarning(Shipment shipment)
    {
        if (shipment.Warning == ShipmentWarning.None) return;

        string text;
        Color color;
        Vector2 anchor;

        switch (shipment.Warning)
        {
            case ShipmentWarning.Paused:
                text = "PAUSED";
                color = new Color(0.74f, 0.78f, 0.76f, 0.95f);
                anchor = RouteMidpoint(shipment);
                break;
            case ShipmentWarning.BlockedCut:
                text = "BLOCKED \u00b7 road cut \u2014 waiting for repair";
                color = TokenArt.Danger;
                anchor = FirstCutAnchor(shipment);
                break;
            case ShipmentWarning.BlockedNoPath:
                text = "BLOCKED \u00b7 no route";
                color = TokenArt.Danger;
                anchor = _projection!.HexToScreen(shipment.DestinationPosition, RouteLift);
                break;
            case ShipmentWarning.SourceEmpty:
                text = "STARVED \u00b7 source empty";
                color = TokenArt.Warning;
                anchor = _projection!.HexToScreen(shipment.SourcePosition, RouteLift);
                break;
            case ShipmentWarning.DestinationFull:
                text = "FULL \u00b7 destination full";
                color = TokenArt.Warning;
                anchor = _projection!.HexToScreen(shipment.DestinationPosition, RouteLift);
                break;
            default:
                return;
        }

        bool focused = IsFocused(shipment);
        if (!focused)
        {
            // Unfocused warnings collapse to a small "!" icon so the map stays readable;
            // the full reason appears when the route is selected, hovered or related.
            DrawWarningIcon(anchor + new Vector2(0f, -24f), color);
            return;
        }

        Vector2 center = anchor + new Vector2(0f, -36f);
        DrawLine(anchor, center + new Vector2(0f, 12f), new Color(color.R, color.G, color.B, 0.7f), 2f, true);
        DrawBadge(center, text, color);
    }

    private void DrawWarningIcon(Vector2 center, Color color)
    {
        Font font = ThemeDB.FallbackFont;
        DrawCircle(center, 12.5f, new Color(0.045f, 0.055f, 0.062f, 0.92f));
        DrawArc(center, 12.5f, 0f, Mathf.Tau, 24, color, 2.4f, true);
        TokenArt.DrawCenteredText(this, font, "!", center, 15, color.Lightened(0.2f));
    }

    private Vector2 RouteMidpoint(Shipment shipment)
    {
        if (_projection is null) return Vector2.Zero;
        if (shipment.Path.Count == 0) return _projection.HexToScreen(shipment.SourcePosition, RouteLift);
        return _projection.HexToScreen(shipment.Path[shipment.Path.Count / 2], RouteLift);
    }

    private Vector2 FirstCutAnchor(Shipment shipment)
    {
        if (_projection is null || _sim is null) return Vector2.Zero;
        foreach (HexEdge edge in shipment.CommittedRoadEdges)
        {
            if (_sim.Roads.HasActiveRoad(edge)) continue;
            return _projection.HexToScreen(edge.A, RouteLift).Lerp(_projection.HexToScreen(edge.B, RouteLift), 0.5f);
        }
        return _projection.HexToScreen(shipment.DestinationPosition, RouteLift);
    }

    private void DrawBadge(Vector2 center, string text, Color color)
    {
        Font font = ThemeDB.FallbackFont;
        const int fontSize = 13;
        Vector2 size = font.GetStringSize(text, HorizontalAlignment.Left, -1, fontSize);
        float width = size.X + 20f;
        const float height = 23f;
        var rect = new Rect2(center.X - width * 0.5f, center.Y - height * 0.5f, width, height);
        Vector2[] path = TokenArt.RoundedRectPath(rect, 6f);
        var fill = new Vector2[path.Length - 1];
        Array.Copy(path, fill, fill.Length);
        DrawColoredPolygon(fill, new Color(0.045f, 0.055f, 0.062f, 0.94f));
        DrawPolyline(path, color, 1.8f, true);
        TokenArt.DrawCenteredText(this, font, text, center, fontSize, color.Lightened(0.22f));
    }

    // ------------------------------------------------------------ draft

    private Vector2 DraftAnchor(Hex hex) => _projection!.HexToScreen(hex, 0.12f);

    private void DrawDraftHighlights()
    {
        if (_draft is null || _projection is null) return;

        foreach (Hex hex in _draft.Highlights)
        {
            Vector2 center = DraftAnchor(hex);
            TokenArt.DrawDashedCircle(this, center, 23f,
                new Color(TokenArt.Gold.R, TokenArt.Gold.G, TokenArt.Gold.B, 0.85f), 2.4f, 14);
        }

        if (_draft.SourceHex is { } sourceHex)
        {
            Vector2 center = DraftAnchor(sourceHex);
            DrawArc(center, 26f, 0f, Mathf.Tau, 28, new Color(TokenArt.PlayerTeam.R, TokenArt.PlayerTeam.G, TokenArt.PlayerTeam.B, 0.9f), 3f, true);
        }
    }

    private void DrawDraftPath()
    {
        if (_draft is null || _projection is null || _draft.SourceHex is not { } sourceHex) return;
        if (_draft.Path is not { Count: > 0 } path) return;

        Color color = _draft.PathLegal ? TokenArt.Gold : TokenArt.Danger;
        var points = new List<Vector2> { DraftAnchor(sourceHex) };
        foreach (Hex hex in path)
            points.Add(DraftAnchor(hex));
        if (points.Count < 2) return;

        Vector2[] polyline = points.ToArray();
        DrawPolyline(polyline, new Color(0.02f, 0.025f, 0.03f, 0.45f), 7f, true);
        DrawPolyline(polyline, new Color(color.R, color.G, color.B, 0.88f), 4f, true);
        DrawArrows(points, new Color(color.R, color.G, color.B, 0.92f), spacing: 92f, size: 9f);

        Vector2 dest = points[^1];
        DrawArc(dest, 16f, 0f, Mathf.Tau, 24, color, 2.8f, true);

        foreach (Hex waypoint in _draft.Waypoints)
        {
            Vector2 center = DraftAnchor(waypoint);
            bool active = _draft.ActiveWaypoint == waypoint;
            float half = active ? 11f : 8.5f;
            var diamond = new[]
            {
                center + new Vector2(0f, -half),
                center + new Vector2(half, 0f),
                center + new Vector2(0f, half),
                center + new Vector2(-half, 0f),
            };
            DrawColoredPolygon(diamond, active ? TokenArt.Paper : TokenArt.Gold);
            var closed = new[] { diamond[0], diamond[1], diamond[2], diamond[3], diamond[0] };
            DrawPolyline(closed, TokenArt.Ink, 2.6f, true);
            if (active)
                DrawArc(center, half + 4f, 0f, Mathf.Tau, 24, TokenArt.Paper, 2f, true);
        }
    }
}
