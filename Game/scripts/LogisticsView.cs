using BreadAndPowder.Sim;
using Godot;
using System.Collections.Generic;
using System.Linq;

namespace BreadAndPowder.Game;

/// <summary>
/// Draws extractors (circles with a resource icon and a "needs route" badge
/// until an outgoing shipment exists), shipment wagons, drop wagons, loot
/// crates, drop markers and drop-wagon routes. No wagon or crate uses a letter.
/// </summary>
public sealed partial class LogisticsView : Node2D
{
    private const float ExtractorRadius = 18f;
    private static readonly Vector2 ParkedCartOffset = new(15f, 13f);

    private Simulation? _sim;
    private HexMapView? _mapView;
    private DropPreview? _dropGhost;

    public void Initialize(Simulation sim, HexMapView mapView)
    {
        _sim = sim;
        _mapView = mapView;
        QueueRedraw();
    }

    public void SetDropGhost(DropPreview? preview)
    {
        _dropGhost = preview;
        QueueRedraw();
    }

    public override void _Process(double delta)
    {
        if (_sim is not null) QueueRedraw();
    }

    public override void _Draw()
    {
        if (_sim is null || _mapView is null) return;

        DrawDropRoutes();
        foreach (LootCrate crate in _sim.LootCrates)
            DrawLoot(crate);
        DrawDropTargetMarkers();
        foreach (Extractor extractor in _sim.Extractors)
            DrawExtractor(extractor);
        foreach (ShipmentWagon wagon in _sim.EnumerateWagons().OrderBy(w => w.Id))
            DrawShipmentWagon(wagon);
        foreach (DropWagon wagon in _sim.DropWagons)
            DrawDropWagon(wagon);

        if (_dropGhost is not null)
            DrawDropGhost(_dropGhost);
    }

    private void DrawDropRoutes()
    {
        if (_sim is null || _mapView is null) return;

        foreach (DropWagon wagon in _sim.DropWagons)
        {
            if (!wagon.IsMoving) continue;

            var points = new List<Vector2> { VisualWorldPosition(wagon) };
            foreach (Hex step in wagon.Path)
                points.Add(_mapView.HexToWorld(step));
            if (points.Count < 2) continue;

            var color = new Color(TokenArt.Gold.R, TokenArt.Gold.G, TokenArt.Gold.B, 0.30f);
            DrawPolyline(points.ToArray(), color, 2.4f, true);
        }
    }

    private bool ExtractorNeedsRoute(Extractor extractor)
    {
        if (_sim is null) return false;
        return !_sim.Shipments.Any(s =>
            s.Source.IsExtractor && s.Source.ExtractorId == extractor.Id);
    }

    private void DrawExtractor(Extractor extractor)
    {
        if (_mapView is null) return;

        Vector2 center = _mapView.HexToWorld(extractor.Position);
        Color team = TokenArt.Team(extractor.Owner);

        DrawCircle(center + new Vector2(1.5f, 3f), ExtractorRadius * 0.96f, TokenArt.InkShadow);
        DrawCircle(center, ExtractorRadius, TokenArt.Ink);
        DrawArc(center, ExtractorRadius, 0f, Mathf.Tau, 30, team, 3.6f, true);

        TokenArt.DrawResourceIcon(this, extractor.Def.Resource, center, 8.2f);

        TokenArt.DrawBar(
            this,
            new Vector2(center.X - 17f, center.Y + 22f),
            34f,
            5f,
            (float)extractor.Buffer / extractor.Def.BufferCapacity,
            TokenArt.ResourceColor(extractor.Def.Resource));

        if (ExtractorNeedsRoute(extractor))
            DrawNeedsRouteBadge(center, ExtractorRadius, ThemeDB.FallbackFont);
    }

    private void DrawNeedsRouteBadge(Vector2 center, float radius, Font font)
    {
        const string text = "needs route";
        const int fontSize = 11;
        Vector2 size = font.GetStringSize(text, HorizontalAlignment.Left, -1, fontSize);
        float width = size.X + 12f;
        const float height = 17f;
        Vector2 badge = new(center.X, center.Y - radius - 15f);
        var rect = new Rect2(badge.X - width * 0.5f, badge.Y - height * 0.5f, width, height);
        Vector2[] path = TokenArt.RoundedRectPath(rect, 5f);
        var fill = new Vector2[path.Length - 1];
        System.Array.Copy(path, fill, fill.Length);
        DrawColoredPolygon(fill, new Color(0.10f, 0.08f, 0.05f, 0.93f));
        DrawPolyline(path, TokenArt.Warning, 1.6f, true);
        TokenArt.DrawCenteredText(this, font, text, badge, fontSize, Color.FromHtml("ffd9a0"));
        DrawLine(badge + new Vector2(0f, height * 0.5f), center + new Vector2(0f, -radius - 2f),
            new Color(TokenArt.Warning.R, TokenArt.Warning.G, TokenArt.Warning.B, 0.8f), 1.5f, true);
    }

    private void DrawShipmentWagon(ShipmentWagon wagon)
    {
        if (_sim is null) return;

        Vector2 center = VisualWorldPosition(wagon);
        bool parked = !wagon.IsMoving;
        float scale = parked ? 0.84f : 0.92f;
        WagonGroup(wagon, out int index, out int count);
        if (count > 1)
        {
            center += TokenArt.SharedHexOffset(index, count, _sim.Balance.View.SharedHexSpread * 0.75f);
            scale = 0.80f;
        }
        else if (parked)
        {
            center += ParkedCartOffset;
        }

        Color team = TokenArt.Team(wagon.Owner);
        DrawCircle(center + new Vector2(1f, 4f), 13f * scale, TokenArt.InkShadow);
        bool food = wagon.CargoType == ResourceType.Food;
        TokenArt.DrawCart(this, center, scale, team, food, !food);

        TokenArt.DrawBar(
            this,
            new Vector2(center.X - 15f, center.Y + 18f),
            30f, 4f,
            (float)wagon.Cargo / Mathf.Max(1, wagon.Capacity),
            TokenArt.ResourceColor(wagon.CargoType));

        if (wagon.State is ShipmentWagonState.Loading or ShipmentWagonState.Unloading &&
            wagon.TimerTotalTicks > 0)
        {
            float fraction = 1f - Mathf.Clamp((float)wagon.TimerTicks / wagon.TimerTotalTicks, 0f, 1f);
            TokenArt.DrawBar(
                this,
                new Vector2(center.X - 15f, center.Y + 23.5f),
                30f, 3f, fraction, TokenArt.Gold);
        }
    }

    private void WagonGroup(ShipmentWagon wagon, out int index, out int count)
    {
        index = 0;
        count = 0;
        if (_sim is null) return;

        foreach (ShipmentWagon other in _sim.EnumerateWagons())
        {
            if (other.Position != wagon.Position) continue;
            if (other.Id < wagon.Id) index++;
            count++;
        }
    }

    private void DrawDropWagon(DropWagon wagon)
    {
        Vector2 center = VisualWorldPosition(wagon);
        bool parked = !wagon.IsMoving;
        float scale = parked ? 0.84f : 0.92f;
        if (parked) center += ParkedCartOffset;

        Color team = TokenArt.Team(wagon.Owner);
        DrawCircle(center + new Vector2(1f, 4f), 13f * scale, TokenArt.InkShadow);
        TokenArt.DrawCart(this, center, scale, team, food: true, timber: true);

        TokenArt.DrawBar(
            this,
            new Vector2(center.X - 15f, center.Y + 18f),
            30f, 3.4f,
            Mathf.Clamp(wagon.FoodCargo / 40f, 0f, 1f),
            TokenArt.FoodColor);
        TokenArt.DrawBar(
            this,
            new Vector2(center.X - 15f, center.Y + 23f),
            30f, 3.4f,
            Mathf.Clamp(wagon.TimberCargo / 30f, 0f, 1f),
            TokenArt.TimberColor);
    }

    private void DrawLoot(LootCrate crate)
    {
        if (_mapView is null) return;

        Vector2 center = _mapView.HexToWorld(crate.Position);
        const float half = 11.5f;
        DrawRoundedSquareShadow(center, half);
        TokenArt.DrawRoundedSquare(this, center, half, 3.5f,
            Color.FromHtml("5d4426"), Color.FromHtml("dcb56c"), 2.4f);

        DrawLine(center + new Vector2(-half + 2.5f, 0f), center + new Vector2(half - 2.5f, 0f),
            new Color(0.18f, 0.12f, 0.06f, 0.55f), 1.5f, true);

        bool food = crate.Food > 0;
        bool timber = crate.Timber > 0;
        if (food && timber)
        {
            TokenArt.DrawFoodIcon(this, center + new Vector2(-4.9f, -1.5f), 4.0f, TokenArt.FoodIconColor);
            TokenArt.DrawTimberIcon(this, center + new Vector2(4.9f, 2.5f), 4.0f, TokenArt.TimberIconColor);
        }
        else if (food)
        {
            TokenArt.DrawFoodIcon(this, center, 5.6f, TokenArt.FoodIconColor);
        }
        else if (timber)
        {
            TokenArt.DrawTimberIcon(this, center, 5.2f, TokenArt.TimberIconColor);
        }
    }

    private void DrawDropTargetMarkers()
    {
        if (_sim is null || _mapView is null) return;

        foreach (DropWagon wagon in _sim.DropWagons)
        {
            // Only an in-flight drop draws a target here; a delivered drop point is a
            // building token (with its own wait bar) drawn by BuildingView.
            if (wagon.Phase != DropWagonPhase.Outbound) continue;

            Vector2 center = _mapView.HexToWorld(wagon.Target);
            TokenArt.DrawDashedRoundedSquare(this, center, 17f, 6f, TokenArt.Gold, 2.6f);
            TokenArt.DrawSupplyCrate(this, center - new Vector2(0f, 2f), 8f, TokenArt.Gold, incoming: true);
        }
    }

    private void DrawDropGhost(DropPreview preview)
    {
        if (_mapView is null || _sim is null) return;

        Color color = preview.Legal ? TokenArt.Gold : TokenArt.Danger;
        var tint = new Color(color.R, color.G, color.B, 0.14f);
        Vector2 target = _mapView.HexToWorld(preview.Target);
        DrawColoredPolygon(HexMapView.HexPolygon(target, 1f), tint);
        TokenArt.DrawDashedRoundedSquare(this, target, 17f, 6f, color, 2.6f);
        TokenArt.DrawSupplyCrate(this, target - new Vector2(0f, 2f), 8f, color, incoming: true);

        if (preview.Legal && preview.Path is not null && preview.Source is not null)
        {
            var points = new List<Vector2>
            {
                _mapView.HexToWorld(preview.Source.Position),
            };
            foreach (Hex step in preview.Path.Path)
                points.Add(_mapView.HexToWorld(step));
            if (points.Count >= 2)
            {
                var route = new Color(color.R, color.G, color.B, 0.55f);
                DrawPolyline(points.ToArray(), route, 3f, true);
            }
        }
    }

    private Vector2 VisualWorldPosition(ShipmentWagon wagon)
    {
        if (_mapView is null) return Vector2.Zero;

        Vector2 from = _mapView.HexToWorld(wagon.Position);
        if (!wagon.IsMoving || wagon.CurrentStepCost <= 0) return from;

        float t = Mathf.Clamp((float)wagon.StepProgress / wagon.CurrentStepCost, 0f, 1f);
        return from.Lerp(_mapView.HexToWorld(wagon.Path[0]), t);
    }

    private Vector2 VisualWorldPosition(DropWagon wagon)
    {
        if (_mapView is null) return Vector2.Zero;

        Vector2 from = _mapView.HexToWorld(wagon.Position);
        if (!wagon.IsMoving || wagon.CurrentStepCost <= 0) return from;

        float t = Mathf.Clamp((float)wagon.StepProgress / wagon.CurrentStepCost, 0f, 1f);
        return from.Lerp(_mapView.HexToWorld(wagon.Path[0]), t);
    }

    private void DrawRoundedSquareShadow(Vector2 center, float half)
    {
        TokenArt.DrawRoundedSquare(
            this, center + new Vector2(1.5f, 2.5f), half, 3.5f,
            TokenArt.InkShadow, new Color(0, 0, 0, 0), 0f);
    }
}
