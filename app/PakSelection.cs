namespace SoD2MapViewer;

/// <summary>
/// Pure selection logic for choosing the highest-priority pak entry when the same game path is
/// shipped by several paks (e.g. base package plus a <c>_P</c> patch package). Higher
/// <c>ReadOrder</c> wins (patch paks are mounted after base paks); on a tie a <c>_P</c> patch
/// wins over a base pak, then the name for determinism. WinForms-free.
/// </summary>
public readonly record struct PakCandidate(string Name, int ReadOrder, bool IsOverride = false);

public static class PakSelection
{
    public static PakCandidate? SelectBest(IEnumerable<PakCandidate>? candidates)
    {
        if (candidates is null) return null;
        PakCandidate? best = null;
        foreach (var c in candidates)
        {
            if (best is null || IsHigherPriority(c, best.Value))
                best = c;
        }
        return best;
    }

    public static bool IsHigherPriority(PakCandidate candidate, PakCandidate current)
    {
        if (candidate.IsOverride != current.IsOverride)
            return candidate.IsOverride;

        if (candidate.ReadOrder != current.ReadOrder)
            return candidate.ReadOrder > current.ReadOrder;

        bool candPatch = candidate.Name.EndsWith("_P.pak", StringComparison.OrdinalIgnoreCase);
        bool currPatch = current.Name.EndsWith("_P.pak", StringComparison.OrdinalIgnoreCase);
        if (candPatch != currPatch)
            return candPatch;

        return string.Compare(candidate.Name, current.Name, StringComparison.OrdinalIgnoreCase) > 0;
    }
}