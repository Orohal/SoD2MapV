using System;

namespace SoD2MapViewer;

/// <summary>
/// Defensive guards for 3D mesh transforms: clamps extreme scales (outliers) and
/// replaces non-finite values so a single bad actor cannot explode the scene or
/// produce NaN/Inf in the normal matrix.
/// </summary>
public static class MeshTransformGuard
{
    public const float MinScale = 0.001f;
    public const float MaxScale = 1000f;

    public static (float X, float Y, float Z) GuardScale(float sx, float sy, float sz)
    {
        float gx = float.IsFinite(sx) ? Math.Clamp(sx, MinScale, MaxScale) : 1f;
        float gy = float.IsFinite(sy) ? Math.Clamp(sy, MinScale, MaxScale) : 1f;
        float gz = float.IsFinite(sz) ? Math.Clamp(sz, MinScale, MaxScale) : 1f;
        return (gx, gy, gz);
    }

    public static (float X, float Y, float Z, float W) GuardQuaternion(float qx, float qy, float qz, float qw)
    {
        if (!float.IsFinite(qx) || !float.IsFinite(qy) || !float.IsFinite(qz) || !float.IsFinite(qw))
            return (0f, 0f, 0f, 1f);
        float lenSq = qx * qx + qy * qy + qz * qz + qw * qw;
        if (lenSq < 1e-8f)
            return (0f, 0f, 0f, 1f);
        float inv = 1f / MathF.Sqrt(lenSq);
        return (qx * inv, qy * inv, qz * inv, qw * inv);
    }
}
