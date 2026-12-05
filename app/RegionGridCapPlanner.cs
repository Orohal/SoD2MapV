namespace SoD2MapViewer;

/// <summary>
/// WinForms-free planner that caps the number of rows bound to the region object grid.
/// The canvas/controller must still receive the full visible list; only the grid is capped.
/// </summary>
public sealed record RegionGridCap(int Limit, int TotalCount, int DisplayedCount, string Status);

public static class RegionGridCapPlanner
{
    public const int DefaultLimit = 5000;

    public static RegionGridCap Plan(int totalCount, int limit = DefaultLimit)
    {
        var safeTotal = totalCount < 0 ? 0 : totalCount;
        if (limit <= 0)
            return new RegionGridCap(limit, safeTotal, 0, $"Grid zeigt 0 von {safeTotal:N0}");

        if (safeTotal <= limit)
            return new RegionGridCap(limit, safeTotal, safeTotal, string.Empty);

        return new RegionGridCap(limit, safeTotal, limit, $"Grid zeigt {limit:N0} von {safeTotal:N0}");
    }
}