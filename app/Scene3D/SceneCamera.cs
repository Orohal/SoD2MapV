using System;
using System.Collections.Generic;
using OpenTK.Mathematics;

namespace SoD2MapViewer;

/// <summary>
/// Simple orbit camera for the 3D preview. Positions are in renderer metres:
/// UE X -&gt; render X, UE Z -&gt; render Y, UE Y -&gt; -render Z.
/// OpenTK matrices are row-major; shaders use row-vector multiplication.
/// </summary>
public sealed class SceneCamera
{
    private const float Fov = MathF.PI / 3f;

    /// <summary>Tangent of half the vertical field of view (for meters-per-pixel at a depth).</summary>
    public static float TanHalfFov => MathF.Tan(Fov * 0.5f);

    public Vector3 Target { get; private set; } = Vector3.Zero;
    public float YawDeg { get; private set; } = 35f;
    public float PitchDeg { get; private set; } = 45f;
    public float Distance { get; private set; } = 120f;

    public Matrix4 ViewProjection(float aspect)
    {
        var yaw = YawDeg * MathF.PI / 180f;
        var pitch = PitchDeg * MathF.PI / 180f;
        var cp = MathF.Cos(pitch);
        var offset = new Vector3(
            MathF.Sin(yaw) * cp,
            MathF.Sin(pitch),
            MathF.Cos(yaw) * cp) * Distance;
        var eye = Target + offset;
        var view = Matrix4.LookAt(eye, Target, Vector3.UnitY);
        var projection = Matrix4.CreatePerspectiveFieldOfView(Fov, MathF.Max(0.01f, aspect), 0.05f, 20000f);
        return view * projection;
    }

    public void Orbit(float dx, float dy)
    {
        YawDeg -= dx * 0.35f;
        PitchDeg = Math.Clamp(PitchDeg - dy * 0.35f, -85f, 85f);
    }

    public void Pan(float dx, float dy, int viewportHeight)
    {
        if (viewportHeight <= 0) return;
        var yaw = YawDeg * MathF.PI / 180f;
        var pitch = PitchDeg * MathF.PI / 180f;
        var right = new Vector3(MathF.Cos(yaw), 0f, -MathF.Sin(yaw));
        var forward = new Vector3(
            -MathF.Sin(yaw) * MathF.Cos(pitch),
            -MathF.Sin(pitch),
            -MathF.Cos(yaw) * MathF.Cos(pitch));
        var up = Vector3.Cross(right, forward).Normalized();
        var worldPerPixel = 2f * Distance * MathF.Tan(Fov * 0.5f) / viewportHeight;
        Target -= right * (dx * worldPerPixel);
        Target += up * (dy * worldPerPixel);
    }

    /// <summary>Moves the camera target in camera-local axes (metres). Used by keyboard camera control.</summary>
    public void MoveTarget(float rightMeters, float upMeters, float forwardMeters)
    {
        var yaw = YawDeg * MathF.PI / 180f;
        var right = new Vector3(MathF.Cos(yaw), 0f, -MathF.Sin(yaw));
        var forward = new Vector3(-MathF.Sin(yaw), 0f, -MathF.Cos(yaw));
        Target += right * rightMeters;
        Target += Vector3.UnitY * upMeters;
        Target += forward * forwardMeters;
    }

    public void Zoom(float wheelDelta)
    {
        var factor = wheelDelta > 0 ? 0.88f : 1.12f;
        Distance = Math.Clamp(Distance * factor, 0.5f, 10000f);
    }

    public float WorldPerPixel(int viewportHeight) =>
        2f * Distance * MathF.Tan(Fov * 0.5f) / Math.Max(1, viewportHeight);

    public void Fit(IReadOnlyList<Vector3> points, float aspect)
    {
        var finite = new List<Vector3>(points.Count);
        foreach (var p in points)
        {
            if (float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z))
                finite.Add(p);
        }
        if (finite.Count == 0) return;
        var min = finite[0];
        var max = finite[0];
        if (finite.Count >= 20)
        {
            var xs = finite.Select(p => p.X).OrderBy(v => v).ToArray();
            var ys = finite.Select(p => p.Y).OrderBy(v => v).ToArray();
            var zs = finite.Select(p => p.Z).OrderBy(v => v).ToArray();
            var lo = Math.Max(0, (int)(xs.Length * 0.10f));
            var hi = Math.Min(xs.Length - 1, (int)MathF.Ceiling(xs.Length * 0.90f) - 1);
            min = new Vector3(xs[lo], ys[lo], zs[lo]);
            max = new Vector3(xs[hi], ys[hi], zs[hi]);
        }
        else
        {
            for (var i = 1; i < finite.Count; i++)
            {
                min = Vector3.ComponentMin(min, finite[i]);
                max = Vector3.ComponentMax(max, finite[i]);
            }
        }
        FitBounds(min, max);
        _ = aspect;
    }

    public void SetView(Vector3 target, float distance)
    {
        Target = target;
        Distance = Math.Clamp(distance, 0.5f, 10000f);
    }

    public void FitBounds(Vector3 min, Vector3 max)
    {
        if (!float.IsFinite(min.X) || !float.IsFinite(min.Y) || !float.IsFinite(min.Z)
            || !float.IsFinite(max.X) || !float.IsFinite(max.Y) || !float.IsFinite(max.Z))
            return;
        Target = (min + max) * 0.5f;
        var span = MathHelper.Max(max.X - min.X, MathHelper.Max(max.Y - min.Y, max.Z - min.Z));
        if (!float.IsFinite(span) || span <= 1e-6f) span = 10f;
        Distance = Math.Clamp(span / (2f * MathF.Tan(Fov * 0.5f)) * 1.35f, 2f, 10000f);
    }

    /// <summary>Row-vector multiplication used by the shaders of the spike.</summary>
    public static Vector4 Project(Vector3 point, Matrix4 viewProjection)
    {
        var v = new Vector4(point, 1f);
        return new Vector4(
            v.X * viewProjection.M11 + v.Y * viewProjection.M21 + v.Z * viewProjection.M31 + v.W * viewProjection.M41,
            v.X * viewProjection.M12 + v.Y * viewProjection.M22 + v.Z * viewProjection.M32 + v.W * viewProjection.M42,
            v.X * viewProjection.M13 + v.Y * viewProjection.M23 + v.Z * viewProjection.M33 + v.W * viewProjection.M43,
            v.X * viewProjection.M14 + v.Y * viewProjection.M24 + v.Z * viewProjection.M34 + v.W * viewProjection.M44);
    }
}
