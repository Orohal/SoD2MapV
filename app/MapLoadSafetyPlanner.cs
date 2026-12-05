namespace SoD2MapViewer;

public sealed record MapLoadSkip(string Reason, int ExportIndex, string? Detail = null);

public static class MapLoadSafetyPlanner
{
    public static bool IsValidComponentIndex(int rawIndex, int exportCount)
        => rawIndex >= 1 && rawIndex <= exportCount; // 1-basiert -> Index-1

    public static MapLoadSkip? EvaluateRootComponent(
        bool hasRootComponent, bool rootIsNull, bool rootIsExport, int rawIndex, int exportCount, string objectName)
    {
        if (!hasRootComponent)
            return new MapLoadSkip("no RootComponent", -1, objectName);

        if (rootIsNull)
            return new MapLoadSkip("null RootComponent", -1, objectName);

        if (rootIsExport && !IsValidComponentIndex(rawIndex, exportCount))
            return new MapLoadSkip("component index out of range", rawIndex - 1, objectName);

        // rootIsExport && valid -> weiterverarbeiten
        // !rootIsExport (Import) -> weiterverarbeiten; bestehender Pfad FindObject
        return null;
    }
}
