using BreadAndPowder.Sim;
using Godot;

namespace BreadAndPowder.Game;

/// <summary>Shared screen-space picking geometry for tilted-camera overlays.</summary>
public static class ScreenGeometry
{
    /// <summary>Distance from a point to the segment a-b.</summary>
    public static float DistanceToSegment(Vector2 point, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float lengthSq = ab.LengthSquared();
        if (lengthSq <= 0.0001f) return point.DistanceTo(a);
        float t = Mathf.Clamp((point - a).Dot(ab) / lengthSq, 0f, 1f);
        return point.DistanceTo(a + ab * t);
    }

    /// <summary>Click score (<= 1 hits) over the column from tile base to badge.</summary>
    public static float PickScore(
        MapProjection projection, Hex baseHex, Vector2 badgeScreen, float minRadius, Vector2 screen)
    {
        Vector2 baseCenter = projection.HexToScreen(baseHex, 0.10f);
        float radius = Mathf.Max(minRadius, projection.ScreenHexRadius * 0.55f);
        return DistanceToSegment(screen, baseCenter, badgeScreen) / radius;
    }
}
