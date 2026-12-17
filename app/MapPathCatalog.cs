namespace SoD2MapViewer;

/// <summary>
/// Builds the ordered .umap catalog from provider keys.
/// The provider can list the same entry more than once (the same .umap shipped by
/// several paks, e.g. base package plus a <c>_P</c> patch package). Without this
/// dedupe the map tree showed duplicate entries and region loading loaded the same
/// tile twice.
/// </summary>
public static class MapPathCatalog
{
    public static List<string> Collect(IEnumerable<string?> keys)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (keys is not null)
        {
            foreach (var key in keys)
            {
                if (string.IsNullOrEmpty(key)) continue;
                if (!key.EndsWith(".umap", StringComparison.OrdinalIgnoreCase)) continue;
                set.Add(key);
            }
        }
        var list = set.ToList();
        list.Sort(StringComparer.OrdinalIgnoreCase);
        return list;
    }
}
