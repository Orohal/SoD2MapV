using System;
using System.IO;

namespace SoD2MapViewer;

/// <summary>Pure result of resolving a player breadcrumb into world coordinates and
/// the exact status line shown by <c>MainForm.ShowCharacterPosition</c>.</summary>
public sealed record CharacterPositionResult(
    float WorldX, float WorldY, float WorldZ,
    string Status, bool HasCalibration, string? BestMap);

/// <summary>WinForms-free coordinate/status logic extracted from
/// <c>MainForm.ShowCharacterPosition</c>. The shift is in cm and follows the
/// persisted convention <c>save = world + shift</c>, so <c>world = save - shift</c>
/// (README.md:304). No sign is swapped here.</summary>
public static class CharacterPositionResolver
{
    public static CharacterPositionResult Resolve(
        (float X, float Y, float Z, string MapArchetype) pos,
        string savPath,
        (double? X, double? Y, double? Z)? calibration,
        string? currentMapPath,
        string? bestMap)
    {
        var (sx, sy, sz, arch) = pos;
        // Shift is a double in Calibration.Entry: keep the double subtraction and the
        // final float cast identical to the original inline code.
        double dx = calibration?.X ?? 0d, dy = calibration?.Y ?? 0d, dz = calibration?.Z ?? 0d;
        var wx = (float)(sx - dx);
        var wy = (float)(sy - dy);
        var wz = (float)(sz - dz);

        var calNote = calibration == null
            ? " (keine Kalibrierung — evtl. versetzt; wie bei Fahrzeug-Injektion kalibrieren)"
            : "";
        var mapNote = bestMap != null && string.Equals(currentMapPath, bestMap, StringComparison.OrdinalIgnoreCase)
            ? ""
            : (bestMap == null ? " (passende Karte nicht eindeutig gefunden)" : "");

        var status = $"Character: save({sx / 100:0.#}, {sy / 100:0.#}, {sz / 100:0.#}) m, world({wx / 100:0.#}, {wy / 100:0.#}, {wz / 100:0.#}) m, map={arch}, save={Path.GetFileName(savPath)}{calNote}{mapNote}";
        return new CharacterPositionResult(wx, wy, wz, status, calibration != null, bestMap);
    }
}
