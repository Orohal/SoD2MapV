using System;
using System.Collections.Generic;

namespace SoD2MapViewer;

public static class EditHistoryService
{
    public static string Append(IList<string> history, string action, string detail, DateTime now, int maxEntries = 200)
    {
        var line = $"{now:HH:mm:ss}  {action}: {detail}";
        history.Add(line);
        if (history.Count > maxEntries) history.RemoveAt(0);
        return line;
    }

    public static bool MarkModified(string? mapPath, ISet<string> modifiedMaps, IList<string> sessionModifiedMaps)
    {
        if (string.IsNullOrEmpty(mapPath)) return false;
        var changed = modifiedMaps.Add(mapPath!) || !sessionModifiedMaps.Contains(mapPath!);
        if (changed && !sessionModifiedMaps.Contains(mapPath!))
            sessionModifiedMaps.Add(mapPath!);
        return changed;
    }
}
