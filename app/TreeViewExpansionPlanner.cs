namespace SoD2MapViewer;

public static class TreeViewExpansionPlanner
{
    public static string BuildPath(string? parent, string? nameOrText, int index)
    {
        var segment = !string.IsNullOrWhiteSpace(nameOrText) ? nameOrText! : "#" + index.ToString();
        return string.IsNullOrEmpty(parent) ? segment : parent + "/" + segment;
    }

    public static HashSet<string> ToSet(IEnumerable<string>? paths)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (paths == null) return set;
        foreach (var p in paths)
        {
            if (!string.IsNullOrEmpty(p))
                set.Add(p);
        }
        return set;
    }
}
