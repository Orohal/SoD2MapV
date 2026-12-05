namespace SoD2MapViewer;

public sealed record RegionStabilityPolicy(bool PublishAllowed, string Status, int SkippedNonFinite);

public static class RegionStabilityPlanner
{
    public static RegionStabilityPolicy Evaluate(
        bool regionMode, bool cancelled, bool disposed, bool loadInProgress,
        IReadOnlyList<CompositeObjectView>? objects)
    {
        bool publishAllowed = regionMode && !cancelled && !disposed && !loadInProgress;
        if (objects == null)
            return new RegionStabilityPolicy(publishAllowed, string.Empty, 0);

        int skipped = 0;
        for (int i = 0; i < objects.Count; i++)
        {
            var v = objects[i];
            if (v == null || !float.IsFinite(v.WorldX) || !float.IsFinite(v.WorldY))
                skipped++;
        }

        string status = skipped > 0
            ? $"Regionsansicht: {skipped:N0} Objekt(e) mit ungültigen Koordinaten übersprungen."
            : string.Empty;
        return new RegionStabilityPolicy(publishAllowed, status, skipped);
    }
}
