using System;
using CUE4Parse.UE4.Objects.Core.Math;

namespace SoD2MapViewer;

/// <summary>
/// Shared transform math for all editors (2D canvas and future 3D viewport).
/// Quaternion components use UE order X/Y/Z/W; rotations stored as FQuat.
/// </summary>
public static class MapTransformService
{
    /// <summary>Extracts yaw (rotation around Z) from a quaternion.</summary>
    public static float YawFromQuat(float x, float y, float z, float w)
        => MathF.Atan2(2f * (w * z + x * y), 1f - 2f * (y * y + z * z));

    /// <summary>Extracts yaw in degrees from a quaternion.</summary>
    public static float YawDegrees(float x, float y, float z, float w)
        => YawFromQuat(x, y, z, w) * 180f / MathF.PI;

    /// <summary>Creates a normalized quaternion from a pure yaw angle (rotation around Z).</summary>
    public static FQuat QuatFromYaw(float yaw)
    {
        float h = yaw * 0.5f;
        return new FQuat(0f, 0f, MathF.Sin(h), MathF.Cos(h));
    }

    /// <summary>Applies the editor snap grid to one coordinate, in UE centimeters.</summary>
    public static float Snap(float value, int snapCm)
        => snapCm > 0 ? MathF.Round(value / snapCm) * snapCm : value;

    /// <summary>Compares transform values with a small tolerance to derive edit flags.</summary>
    public static bool Same(float a, float b) => MathF.Abs(a - b) <= 0.0001f;
}
