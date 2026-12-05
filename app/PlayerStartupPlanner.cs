namespace SoD2MapViewer;

public sealed record PlayerStartupPlan(string? SavePath, string? TilePath, bool ShouldLoadTile, string Reason);

public static class PlayerStartupPlanner
{
    public static PlayerStartupPlan Decide(
        string? lastPlayerSavePath,
        string? lastMapPath,
        (float X, float Y, float Z, string MapArchetype)? playerPos,
        string? bestMap)
    {
        if (string.IsNullOrWhiteSpace(lastPlayerSavePath))
            return new PlayerStartupPlan(lastPlayerSavePath, lastMapPath, false, "no last player save; keep session map");

        if (playerPos == null)
            return new PlayerStartupPlan(lastPlayerSavePath, lastMapPath, false, "no breadcrumb; keep session map");

        if (string.IsNullOrWhiteSpace(bestMap))
            return new PlayerStartupPlan(lastPlayerSavePath, lastMapPath, false, "no matching tile; keep session map");

        var sameAsSession = string.Equals(bestMap, lastMapPath, System.StringComparison.OrdinalIgnoreCase);
        return sameAsSession
            ? new PlayerStartupPlan(lastPlayerSavePath, bestMap, false, "player tile already session map")
            : new PlayerStartupPlan(lastPlayerSavePath, bestMap, true, "player tile from last save");
    }
}
