namespace SoD2MapViewer;

public sealed record ScenePickCandidate(MapObject Object, float ScreenX, float ScreenY, float ClipW);

/// <summary>
/// Pure resolver for 3D fallback picking: selects the nearest in-screen candidate
/// within radius, ignoring behind-camera points. Tie-break: closer depth (smaller ClipW).
/// </summary>
public static class ScenePickResolver
{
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
