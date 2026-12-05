namespace SoD2MapViewer;

public sealed record MeshCacheEntry(string Key, long Bytes, long LastAccessTicks);
public sealed record MeshCacheDecision(bool Accept, IReadOnlyList<string> EvictKeys, long ResultingBytes);

public static class MeshCachePolicyPlanner
{
    public static MeshCacheDecision Plan(
        IReadOnlyList<MeshCacheEntry> entries,
        long incomingBytes,
        long maxBytes,
        long nowTicks)
    {
        _ = nowTicks;
        if (maxBytes <= 0 || incomingBytes < 0)
            return new MeshCacheDecision(false, Array.Empty<string>(), 0);

        if (incomingBytes > maxBytes)
            return new MeshCacheDecision(false, Array.Empty<string>(), 0);

        var list = entries ?? Array.Empty<MeshCacheEntry>();
        long existing = 0;
        foreach (var e in list)
        {
            if (e is null) continue;
            existing += e.Bytes < 0 ? 0 : e.Bytes;
        }

        if (existing + incomingBytes <= maxBytes)
            return new MeshCacheDecision(true, Array.Empty<string>(), existing + incomingBytes);

        var ordered = new List<MeshCacheEntry>(list.Count);
        foreach (var e in list)
        {
            if (e is not null) ordered.Add(e);
        }
        ordered.Sort((a, b) =>
        {
            var cmp = a.LastAccessTicks.CompareTo(b.LastAccessTicks);
            if (cmp != 0) return cmp;
            return string.CompareOrdinal(a.Key, b.Key);
        });

        var evict = new List<string>();
        long remaining = existing;
        foreach (var e in ordered)
        {
            if (remaining + incomingBytes <= maxBytes) break;
            evict.Add(e.Key ?? string.Empty);
            var bytes = e.Bytes < 0 ? 0 : e.Bytes;
            remaining -= bytes;
            if (remaining < 0) remaining = 0;
        }

        var resulting = remaining + incomingBytes;
        if (resulting > maxBytes)
            return new MeshCacheDecision(false, Array.Empty<string>(), 0);

        return new MeshCacheDecision(true, evict, resulting);
    }
}
