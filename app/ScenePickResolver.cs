namespace SoD2MapViewer;

public sealed record ScenePickCandidate(MapObject Object, float ScreenX, float ScreenY, float ClipW);

/// <summary>
/// Pure resolver for 3D fallback picking: selects the nearest in-screen candidate
/// within radius, ignoring behind-camera points. Tie-break: closer depth (smaller ClipW).
/// </summary>
public static class ScenePickResolver
{
    /// <summary>
    /// Like <see cref="PickBest(IReadOnlyList{ScenePickCandidate}, float, float, float)"/>, but also
    /// rejects candidates whose screen distance converts to more than
    /// <paramref name="maxWorldMeters"/> at their depth
    /// (metersPerPixel = 2 * ClipW * tanHalfFov / viewportHeightPx).
    /// This prevents far-away objects (e.g. WholeMap fit at ~4700 m, where 14 px ≈ 100 m)
    /// from being selected by a fallback click near their projected origin.
    /// </summary>
    public static MapObject? PickBest(
        IReadOnlyList<ScenePickCandidate> candidates,
        float clickX, float clickY, float radiusPx,
        float viewportHeightPx, float tanHalfFov, float maxWorldMeters)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        if (radiusPx < 0) radiusPx = 0;
        if (!float.IsFinite(maxWorldMeters) || maxWorldMeters < 0) maxWorldMeters = 0;
        if (!float.IsFinite(tanHalfFov) || tanHalfFov < 0) tanHalfFov = 0;
        var height = viewportHeightPx > 0 ? viewportHeightPx : 1f;
        var radius2 = radiusPx * radiusPx;
        MapObject? best = null;
        float bestD2 = float.PositiveInfinity;
        float bestW = float.PositiveInfinity;
        for (var i = 0; i < candidates.Count; i++)
        {
            var c = candidates[i];
            if (c.Object is null) continue;
            if (!(c.ClipW > 1e-6f)) continue; // behind camera / invalid
            var dx = c.ScreenX - clickX;
            var dy = c.ScreenY - clickY;
            var d2 = dx * dx + dy * dy;
            if (d2 > radius2) continue;
            var metersPerPixel = 2f * c.ClipW * tanHalfFov / height;
            if (MathF.Sqrt(d2) * metersPerPixel > maxWorldMeters) continue;
            bool better = best is null
                || d2 < bestD2 - 1e-4f
                || (MathF.Abs(d2 - bestD2) <= 1e-4f && c.ClipW < bestW);
            if (better)
            {
                best = c.Object;
                bestD2 = d2;
                bestW = c.ClipW;
            }
        }
        return best;
    }

    public static MapObject? PickBest(IReadOnlyList<ScenePickCandidate> candidates, float clickX, float clickY, float radiusPx)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        if (radiusPx < 0) radiusPx = 0;
        var radius2 = radiusPx * radiusPx;
        MapObject? best = null;
        float bestD2 = float.PositiveInfinity;
        float bestW = float.PositiveInfinity;
        for (var i = 0; i < candidates.Count; i++)
        {
            var c = candidates[i];
            if (c.Object is null) continue;
            if (!(c.ClipW > 1e-6f)) continue; // behind camera / invalid
            var dx = c.ScreenX - clickX;
            var dy = c.ScreenY - clickY;
            var d2 = dx * dx + dy * dy;
            if (d2 > radius2) continue;
            bool better = best is null
                || d2 < bestD2 - 1e-4f
                || (MathF.Abs(d2 - bestD2) <= 1e-4f && c.ClipW < bestW);
            if (better)
            {
                best = c.Object;
                bestD2 = d2;
                bestW = c.ClipW;
            }
        }
        return best;
    }
}
