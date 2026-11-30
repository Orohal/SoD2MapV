using System;

namespace SoD2MapViewer;

/// <summary>
/// Central plausibility checks for user-entered coordinates. Text parsers accept
/// "NaN"/"Infinity" and may return finite-looking but unusable values; those must
/// never reach a .sav or .umap writer.
/// </summary>
public static class InputValidation
{
    public const double MaxPositionM = 1_000_000d;    // 1000 km
    public const double MaxShiftM = 1_000_000d;
    public const double MaxAngleDeg = 360_000d;
    public const double MaxSizeM = 10_000d;
    public const double MaxCoordinateCm = 1_000_000_000d; // 10,000 km in UE cm

    public static bool Finite(double value, double maxAbs) =>
        double.IsFinite(value) && Math.Abs(value) <= maxAbs;

    public static bool Finite(float value, float maxAbs) =>
        float.IsFinite(value) && Math.Abs(value) <= maxAbs;

    public static bool WorldPosition(double x, double y, double z) =>
        Finite(x, MaxPositionM) && Finite(y, MaxPositionM) && Finite(z, MaxPositionM);

    public static bool Shift(double dx, double dy, double dz) =>
        Finite(dx, MaxShiftM) && Finite(dy, MaxShiftM) && Finite(dz, MaxShiftM);

    public static bool Angle(double degrees) => Finite(degrees, MaxAngleDeg);

    public static bool PlatformSize(float sizeM) => Finite(sizeM, (float)MaxSizeM) && sizeM > 0f;

    public static bool SaveCoordinateCm(float value) => Finite(value, (float)MaxCoordinateCm);

    public static bool SaveTransform(float x, float y, float z, float yawDeg) =>
        SaveCoordinateCm(x) && SaveCoordinateCm(y) && SaveCoordinateCm(z) && Finite(yawDeg, (float)MaxAngleDeg);
}
