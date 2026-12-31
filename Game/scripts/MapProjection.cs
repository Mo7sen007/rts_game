using BreadAndPowder.Sim;
using Godot;
using System;

namespace BreadAndPowder.Game;

/// <summary>
/// Tilted orthographic 3D map camera plus hex/world/screen conversions.
/// World units match the Kenney hex tiles: pointy-top hexes with a
/// flat-to-flat width of 1.0 (circumradius 1/sqrt(3)), so axial coordinates map
/// to X = q + r/2, Z = r * sqrt(3)/2 and Y is height.
/// The 2D overlay views draw in screen pixels using these helpers.
/// </summary>
public sealed class MapProjection
{
    public const float HexRadius = 0.57735027f;
    private const float HalfSqrt3 = 0.86602540f;
    /// <summary>Screen pixels per world unit (one hex width) at zoom 1.</summary>
    public const float PixelsPerUnitAtZoom1 = 58.88973f;
    /// <summary>Camera elevation above the horizontal, in degrees. Fixed slight tilt.</summary>
    public const float PitchDegrees = 55f;

    private const float CameraDistance = 60f;
    private const float DefaultTargetY = 0.2f;
    private const float DefaultMinZoom = 0.35f;

    /// <summary>Distinct walkable surface heights used for picking under the tilted camera.</summary>
    private static readonly float[] SurfaceHeights = { 0.10f, 0.20f, 0.80f, 1.09f };

    private readonly Camera3D _camera;
    private readonly HexMap _map;
    private readonly Rect2 _boundsXZ;
    private readonly float _fitPadding;
    private readonly float _maxZoom;
    private readonly float _pitchRad;
    private readonly Vector3 _offsetDir;

    private Vector3 _target;
    private float _zoom = 1f;
    private float _orthoSize = 10f;
    private float _minZoom = 0.2f;
    private float _fitZoom = 1f;
    private bool _dirty = true;
    private int _viewRevision;

    /// <summary>Increments whenever the camera transform or zoom changes.</summary>
    public int ViewRevision
    {
        get
        {
            if (_dirty) Apply();
            return _viewRevision;
        }
    }

    public float Zoom => _zoom;
    public float FitZoom => _fitZoom;
    public Vector3 Target => _target;

    /// <summary>Screen radius of a hex (centre to corner) at the current zoom, in pixels.</summary>
    public float ScreenHexRadius
    {
        get
        {
            if (_dirty) Apply();
            float pixelsPerUnit = _camera.GetViewport().GetVisibleRect().Size.Y / Mathf.Max(0.001f, _orthoSize);
            return pixelsPerUnit * HexRadius;
        }
    }

    public float OrthoSize
    {
        get
        {
            if (_dirty) Apply();
            return _orthoSize;
        }
    }

    public MapProjection(Camera3D camera, HexMap map, float fitPadding, float maxZoom)
    {
        _camera = camera;
        _map = map;
        _fitPadding = Mathf.Clamp(fitPadding, 0.5f, 1f);
        _maxZoom = maxZoom;
        _pitchRad = Mathf.DegToRad(PitchDegrees);
        _offsetDir = new Vector3(0f, Mathf.Sin(_pitchRad), Mathf.Cos(_pitchRad));

        _camera.Projection = Camera3D.ProjectionType.Orthogonal;
        _camera.Near = 0.05f;
        _camera.Far = 220f;

        _boundsXZ = ComputeMapBoundsXZ(map);
        _target = new Vector3(_boundsXZ.GetCenter().X, DefaultTargetY, _boundsXZ.GetCenter().Y);
        FitToMap();
    }

    // ------------------------------------------------------------ hex <-> world

    /// <summary>Ground-plane position (X = world x, Y = world z) of a hex centre.</summary>
    public static Vector2 HexXZ(Hex hex) =>
        new(hex.Q + hex.R * 0.5f, hex.R * HalfSqrt3);

    /// <summary>
    /// Walkable ground height of a hex, in the same units as the tile models.
    /// Hills and mountains are raised mounds; forest tiles keep their ground at
    /// grass level with trees above it.
    /// </summary>
    public float GroundHeight(Hex hex)
    {
        TerrainDef? terrain = _map.TerrainAt(hex);
        if (terrain is null) return 0.2f;
        return terrain.Code switch
        {
            'H' => 0.80f,
            'M' => 1.09f,
            '~' => 0.10f,
            'S' => 0.10f,
            _ => 0.20f,
        };
    }

    public Vector3 HexGround(Hex hex, float lift = 0f)
    {
        Vector2 xz = HexXZ(hex);
        return new Vector3(xz.X, GroundHeight(hex) + lift, xz.Y);
    }

    public static Hex WorldXZToHex(float x, float z)
    {
        float fr = z / HalfSqrt3;
        float fq = x - fr * 0.5f;
        float fs = -fq - fr;
        int rq = Mathf.RoundToInt(fq);
        int rr = Mathf.RoundToInt(fr);
        int rs = Mathf.RoundToInt(fs);
        float dq = Mathf.Abs(rq - fq);
        float dr = Mathf.Abs(rr - fr);
        float ds = Mathf.Abs(rs - fs);
        if (dq > dr && dq > ds)
            rq = -rr - rs;
        else if (dr > ds)
            rr = -rq - rs;
        return new Hex(rq, rr);
    }

    // ------------------------------------------------------------ projection

    private void Apply()
    {
        Vector2 view = _camera.GetViewport().GetVisibleRect().Size;
        float height = Mathf.Max(1f, view.Y);
        _orthoSize = height / (PixelsPerUnitAtZoom1 * Mathf.Max(0.01f, _zoom));
        _camera.Size = _orthoSize;
        _camera.Position = _target + _offsetDir * CameraDistance;
        _camera.LookAt(_target, Vector3.Up);
        _dirty = false;
        _viewRevision++;
    }

    public Vector2 HexToScreen(Hex hex, float lift = 0f)
    {
        if (_dirty) Apply();
        return _camera.UnprojectPosition(HexGround(hex, lift));
    }

    public Vector2 GroundToScreen(float x, float z, float y)
    {
        if (_dirty) Apply();
        return _camera.UnprojectPosition(new Vector3(x, y, z));
    }

    public Vector2 GroundToScreen(Vector3 world)
    {
        if (_dirty) Apply();
        return _camera.UnprojectPosition(world);
    }

    /// <summary>Six screen-space corners of a hex, clockwise from top-right.</summary>
    public Vector2[] HexPolygonScreen(Hex hex, float lift = 0.06f, float inset = 0f)
    {
        if (_dirty) Apply();
        Vector2 xz = HexXZ(hex);
        float y = GroundHeight(hex) + lift;
        float radius = Mathf.Max(0.05f, HexRadius - inset);
        var points = new Vector2[6];
        for (int i = 0; i < 6; i++)
        {
            float angle = Mathf.DegToRad(60f * i - 30f);
            points[i] = _camera.UnprojectPosition(new Vector3(
                xz.X + Mathf.Cos(angle) * radius,
                y,
                xz.Y + Mathf.Sin(angle) * radius));
        }
        return points;
    }

    public Vector2 ScreenToGroundXZ(Vector2 screen)
    {
        if (_dirty) Apply();
        Vector3 origin = _camera.ProjectRayOrigin(screen);
        Vector3 normal = _camera.ProjectRayNormal(screen);
        if (Mathf.Abs(normal.Y) < 1e-5f) return new Vector2(origin.X, origin.Z);
        float t = (DefaultTargetY - origin.Y) / normal.Y;
        Vector3 point = origin + normal * t;
        return new Vector2(point.X, point.Z);
    }

    /// <summary>
    /// Screen position to axial hex. Because the camera is tilted and tiles have
    /// different heights, the ray is intersected with each terrain height in turn
    /// and the nearest valid surface under the cursor wins. This is exact for a
    /// click anywhere on a flat tile top, including raised hills and mountains.
    /// </summary>
    public Hex ScreenToHex(Vector2 screen)
    {
        if (_dirty) Apply();

        Vector3 origin = _camera.ProjectRayOrigin(screen);
        Vector3 normal = _camera.ProjectRayNormal(screen);
        if (Mathf.Abs(normal.Y) < 1e-5f) return WorldXZToHex(origin.X, origin.Z);

        Hex best = default;
        float bestT = float.MaxValue;
        bool found = false;
        foreach (float height in SurfaceHeights)
        {
            float t = (height - origin.Y) / normal.Y;
            if (t < 0f || t >= bestT) continue;
            Vector3 point = origin + normal * t;
            Hex hex = WorldXZToHex(point.X, point.Z);
            if (Mathf.Abs(GroundHeight(hex) - height) > 0.02f) continue;

            bestT = t;
            best = hex;
            found = true;
        }
        if (found) return best;

        float fallbackT = (DefaultTargetY - origin.Y) / normal.Y;
        Vector3 fallback = origin + normal * fallbackT;
        return WorldXZToHex(fallback.X, fallback.Z);
    }

    // ------------------------------------------------------------ camera control

    public void OnViewportResized()
    {
        if (_dirty) Apply();
        ClampTarget();
        Apply();
    }

    public void FitToMap()
    {
        Vector2 view = _camera.GetViewport().GetVisibleRect().Size;
        if (view.X < 2f || view.Y < 2f) return;

        _target = new Vector3(_boundsXZ.GetCenter().X, DefaultTargetY, _boundsXZ.GetCenter().Y);
        _zoom = 1f;
        _dirty = true;
        Apply();

        Basis basis = _camera.GlobalTransform.Basis;
        Vector3 right = basis.X;
        Vector3 up = basis.Y;
        float minX = _boundsXZ.Position.X, maxX = _boundsXZ.End.X;
        float minZ = _boundsXZ.Position.Y, maxZ = _boundsXZ.End.Y;
        Vector3[] corners =
        {
            new(minX, DefaultTargetY, minZ),
            new(minX, DefaultTargetY, maxZ),
            new(maxX, DefaultTargetY, minZ),
            new(maxX, DefaultTargetY, maxZ),
        };

        float maxDx = 0.05f;
        float maxDy = 0.05f;
        foreach (Vector3 corner in corners)
        {
            Vector3 delta = corner - _target;
            maxDx = Mathf.Max(maxDx, Mathf.Abs(delta.Dot(right)));
            maxDy = Mathf.Max(maxDy, Mathf.Abs(delta.Dot(up)));
        }

        float aspect = view.X / view.Y;
        float needHeight = maxDy * 2f / _fitPadding;
        float needWidth = maxDx * 2f / _fitPadding / aspect;
        float fitSize = Mathf.Max(needHeight, needWidth);
        _fitZoom = view.Y / (PixelsPerUnitAtZoom1 * fitSize);
        _minZoom = Mathf.Min(DefaultMinZoom, Mathf.Max(0.05f, _fitZoom * 0.85f));
        _zoom = Mathf.Clamp(_fitZoom, _minZoom, _maxZoom);
        _dirty = true;
        Apply();
        ClampTarget();
        Apply();
    }

    public void ZoomAtScreen(Vector2 screen, float factor)
    {
        if (_dirty) Apply();
        float newZoom = Mathf.Clamp(_zoom * factor, _minZoom, _maxZoom);
        if (Mathf.IsEqualApprox(newZoom, _zoom)) return;

        Vector2 before = ScreenToGroundXZ(screen);
        _zoom = newZoom;
        _dirty = true;
        Apply();
        Vector2 after = ScreenToGroundXZ(screen);
        _target.X += before.X - after.X;
        _target.Z += before.Y - after.Y;
        _dirty = true;
        Apply();
        ClampTarget();
        Apply();
    }

    /// <summary>Drags the view so the ground point under fromScreen moves to toScreen.</summary>
    public void PanScreenDrag(Vector2 fromScreen, Vector2 toScreen)
    {
        if (_dirty) Apply();
        Vector2 before = ScreenToGroundXZ(fromScreen);
        Vector2 after = ScreenToGroundXZ(toScreen);
        _target.X += before.X - after.X;
        _target.Z += before.Y - after.Y;
        _dirty = true;
        Apply();
        ClampTarget();
        Apply();
    }

    /// <summary>Pans by a screen-pixel delta (keyboard panning).</summary>
    public void PanByPixels(Vector2 screenDelta)
    {
        if (_dirty) Apply();
        float pixelsPerUnit = _camera.GetViewport().GetVisibleRect().Size.Y / Mathf.Max(0.001f, _orthoSize);
        _target.X += screenDelta.X / pixelsPerUnit;
        _target.Z += screenDelta.Y / (pixelsPerUnit * Mathf.Sin(_pitchRad));
        _dirty = true;
        Apply();
        ClampTarget();
        Apply();
    }

    public void FocusOn(Hex hex)
    {
        Vector2 xz = HexXZ(hex);
        _target = new Vector3(xz.X, DefaultTargetY, xz.Y);
        _dirty = true;
        Apply();
        ClampTarget();
        Apply();
    }

    private void ClampTarget()
    {
        Vector2 view = _camera.GetViewport().GetVisibleRect().Size;
        float aspect = view.X / Mathf.Max(1f, view.Y);
        float halfWidth = _orthoSize * aspect * 0.5f;
        float halfDepth = _orthoSize * 0.5f / Mathf.Sin(_pitchRad);
        Rect2 bounds = _boundsXZ;
        float centerX = bounds.GetCenter().X;
        float centerZ = bounds.GetCenter().Y;
        float minX = bounds.Position.X + halfWidth;
        float maxX = bounds.End.X - halfWidth;
        float minZ = bounds.Position.Y + halfDepth;
        float maxZ = bounds.End.Y - halfDepth;
        float nextX = minX > maxX ? centerX : Mathf.Clamp(_target.X, minX, maxX);
        float nextZ = minZ > maxZ ? centerZ : Mathf.Clamp(_target.Z, minZ, maxZ);
        if (!Mathf.IsEqualApprox(nextX, _target.X) || !Mathf.IsEqualApprox(nextZ, _target.Z))
        {
            _target = new Vector3(nextX, DefaultTargetY, nextZ);
            _dirty = true;
        }
    }

    private static Rect2 ComputeMapBoundsXZ(HexMap map)
    {
        if (map.Tiles.Count == 0) return new Rect2(-1f, -1f, 2f, 2f);
        float minX = float.MaxValue, maxX = float.MinValue;
        float minZ = float.MaxValue, maxZ = float.MinValue;
        foreach (HexMapTile tile in map.Tiles)
        {
            Vector2 xz = HexXZ(tile.Coord);
            minX = Mathf.Min(minX, xz.X);
            maxX = Mathf.Max(maxX, xz.X);
            minZ = Mathf.Min(minZ, xz.Y);
            maxZ = Mathf.Max(maxZ, xz.Y);
        }
        const float padX = 0.55f;
        const float padZ = 0.60f;
        return new Rect2(minX - padX, minZ - padZ, maxX - minX + padX * 2f, maxZ - minZ + padZ * 2f);
    }
}
