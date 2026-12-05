namespace SoD2MapViewer;

/// <summary>
/// WinForms-free planner that caps the number of rows bound to an object grid.
/// The canvas/controller must still receive the full visible list; only the grid is capped.
/// </summary>
public sealed record GridRowCap(int Limit, int TotalCount, int DisplayedCount, string Status);

public static class GridRowCapPlanner
{
    public const int DefaultLimit = 5000;

    public static GridRowCap Plan(int totalCount, int limit = DefaultLimit)
    {
        var safeTotal = totalCount < 0 ? 0 : totalCount;
        if (limit <= 0)
            return new GridRowCap(limit, safeTotal, 0, string.Empty);

        if (safeTotal <= limit)
            return new GridRowCap(limit, safeTotal, safeTotal, string.Empty);

        return new GridRowCap(limit, safeTotal, limit, $"Grid zeigt {limit:N0} von {safeTotal:N0}");
    }
}