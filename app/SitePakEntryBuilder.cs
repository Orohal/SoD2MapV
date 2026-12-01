using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Pak;
using CUE4Parse.UE4.Pak.Objects;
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
                var spe = provider?[sp] as FPakEntry
                    ?? throw new InvalidOperationException("site map is not inside a pak");
                var smp = ((PakFileReader)spe.Vfs).MountPoint;
                smp = smp.StartsWith("../") ? smp : "../../../" + smp;
                entries.Add(new PakWriter.Entry { Path = PakWriter.StripMount(sp, smp), Data = sd });
            }
            catch (Exception e)
            {
                status.Add($"site map patch skipped ({Path.GetFileName(sp)}): {e.Message}");
            }
        }

        return (entries, status);
    }
}
