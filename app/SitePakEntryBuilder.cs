using CUE4Parse.FileProvider;
using System;
using System.Collections.Generic;
using System.IO;

namespace SoD2MapViewer;

public static class SitePakEntryBuilder
{
    public static (IReadOnlyList<PakWriter.Entry> Entries, IReadOnlyList<string> StatusMessages) Build(
        DefaultFileProvider? provider,
        IEnumerable<(string Path, byte[] Data)> siteMaps)
    {
        var entries = new List<PakWriter.Entry>();
        var status = new List<string>();

        foreach (var (sp, sd) in siteMaps)
        {
            try
            {
                var exportPath = PakExportPaths.Resolve(provider, sp, "site map is not inside a pak");
                entries.Add(new PakWriter.Entry { Path = exportPath.RelativePath, Data = sd });
            }
            catch (Exception e)
            {
                status.Add($"site map patch skipped ({Path.GetFileName(sp)}): {e.Message}");
            }
        }

        return (entries, status);
    }
}
