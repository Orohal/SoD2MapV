using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace SoD2MapViewer;

public sealed record SitesUmapPatchResult(
    IReadOnlyList<(string Path, byte[] Data)> Patches,
    IReadOnlyList<string> StatusMessages);

public static class SitesUmapPatchService
{
    public static async Task<SitesUmapPatchResult> Build(
        bool mapReady,
        string? mapPath,
        IReadOnlyList<TgcPatcher.MarkerMove> markers,
        IEnumerable<string> providerFilePaths,
        Func<string, Task<MapModel>> loadMapAsync,
        Func<string, byte[]> readMapBytes)
    {
        var result = new List<(string, byte[])>();
        var status = new List<string>();
        if (markers.Count == 0 || !mapReady || string.IsNullOrEmpty(mapPath)) return new SitesUmapPatchResult(result, status);

        // region = first path segment after /maps/ (e.g. "faustite")
        var p = mapPath.Replace('\\', '/');
        var idx = p.IndexOf("/maps/", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return new SitesUmapPatchResult(result, status);
        var rest = p[(idx + "/maps/".Length)..];
        var slash = rest.IndexOf('/');
        if (slash <= 0) return new SitesUmapPatchResult(result, status);
        var region = rest[..slash];

        // region site umaps: naming differs per region (faustite_sites, danburite_site, ...)
        var candidates = new List<string>();
        foreach (var filePath in providerFilePaths)
        {
            var fp = filePath.Replace('\\', '/');
            if (!fp.EndsWith(".umap", StringComparison.OrdinalIgnoreCase)) continue;
            if (!fp.Contains("/maps/" + region + "/", StringComparison.OrdinalIgnoreCase)) continue;
            if (fp.Contains("LOD", StringComparison.OrdinalIgnoreCase)) continue;
            var name = Path.GetFileNameWithoutExtension(fp);
            if (!name.StartsWith(region, StringComparison.OrdinalIgnoreCase)) continue;
            if (!name.Contains("site", StringComparison.OrdinalIgnoreCase)) continue;
            candidates.Add(fp);
        }
        candidates.Sort();

        foreach (var c in candidates)
        {
            try
            {
                var model = await loadMapAsync(c);   // C9: no UI-thread blocking
                if (model.Error != null) continue;
                var data = readMapBytes(c);
                var tileFrame = TileWorldProjector.FromModel(model);
                var offX = tileFrame.HasOffset ? (float)tileFrame.OffsetXCm : 0f;
                var offY = tileFrame.HasOffset ? (float)tileFrame.OffsetYCm : 0f;
                int patched = 0;
                foreach (var o in model.Objects)
                {
                    if (o.Name == null || !o.HasTransform) continue;
                    if (!o.Name.Contains("TaggedSitePrimaryBuildingMarker", StringComparison.OrdinalIgnoreCase)) continue;
                    float wx = o.X + offX, wy = o.Y + offY;
                    foreach (var mv in markers)
                    {
                        if (MathF.Abs(wx - mv.X) > 200f || MathF.Abs(wy - mv.Y) > 200f) continue;
                        var r = UmapPatcher.PatchLocation(data, o, o.X + mv.Dx, o.Y + mv.Dy, o.Z + mv.Dz);
                        if (r.Error.Length == 0) patched++;
                        else status.Add($"marker patch warning ({Path.GetFileName(c)} {o.Name}): {r.Error}");
                        break;
                    }
                }
                if (patched > 0) result.Add((c, data));
            }
            catch (Exception e)
            {
                status.Add($"site map patch skipped ({Path.GetFileName(c)}): {e.Message}");
            }
        }
        return new SitesUmapPatchResult(result, status);
    }
}
