using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Pak;
using CUE4Parse.UE4.Pak.Objects;

namespace SoD2MapViewer;

/// <summary>
/// Preserves all entries of an existing mod <c>_P</c> pak when a re-export overwrites it.
/// ExportOrchestrator writes only the currently edited .umap(s); without merging the old
/// pak's entries, every previously exported tile of the same chunk was silently dropped.
/// </summary>
public static class PakEntryPreserver
{
    /// <summary>
    /// Pure merge: keeps all existing entries except those replaced by <paramref name="incoming"/>
    /// (case-insensitive path match), then appends the incoming entries.
    /// </summary>
    public static List<PakWriter.Entry> Merge(
        IEnumerable<PakWriter.Entry>? existing,
        IEnumerable<PakWriter.Entry> incoming)
    {
        var fresh = (incoming ?? Enumerable.Empty<PakWriter.Entry>()).ToList();
        var replaced = new HashSet<string>(fresh.Select(e => e.Path), StringComparer.OrdinalIgnoreCase);
        var result = new List<PakWriter.Entry>();
        if (existing is not null)
        {
            foreach (var e in existing)
            {
                if (e is null || string.IsNullOrEmpty(e.Path)) continue;
                if (replaced.Contains(e.Path)) continue;
                result.Add(e);
            }
        }
        result.AddRange(fresh);
        return result;
    }

    /// <summary>
    /// Reads all entry bytes from an existing pak so they can be re-written into its replacement.
    /// Returns an empty list if the pak is missing or invalid (never throws to the caller).
    /// </summary>
    public static List<PakWriter.Entry> ReadExisting(string? pakPath)
    {
        var result = new List<PakWriter.Entry>();
        if (string.IsNullOrWhiteSpace(pakPath) || !File.Exists(pakPath)) return result;

        string? tempDir = null;
        try
        {
            tempDir = Path.Combine(Path.GetTempPath(), "sod2-pakpreserve-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            var versions = new CUE4Parse.UE4.Versions.VersionContainer(CUE4Parse.UE4.Versions.EGame.GAME_StateOfDecay2);
            var provider = new DefaultFileProvider(tempDir, SearchOption.AllDirectories, versions, StringComparer.OrdinalIgnoreCase);
            provider.Initialize();
            provider.RegisterVfs(pakPath);
            provider.Mount();

            foreach (var key in provider.Files.Keys)
            {
                try
                {
                    if (provider[key] is not FPakEntry fe) continue;
                    var mountPoint = (fe.Vfs as PakFileReader)?.MountPoint ?? "";
                    byte[] bytes;
                    if (Lz4Linked.NeedsLinkedDecode(fe))
                        bytes = Lz4Linked.Decode(provider, fe);
                    else
                    {
                        using var ar = fe.CreateReader();
                        bytes = ar.ReadBytes((int)fe.Size);
                    }
                    var rel = PakWriter.StripMount(key, mountPoint);
                    if (string.IsNullOrEmpty(rel)) continue;
                    result.Add(new PakWriter.Entry { Path = rel, Data = bytes });
                }
                catch (Exception ex)
                {
                    AppLog.Warn($"PakEntryPreserver: entry {key} skipped", ex);
                }
            }
            provider.Dispose();
        }
        catch (Exception ex)
        {
            AppLog.Warn($"PakEntryPreserver: {pakPath} could not be read", ex);
            result.Clear();
        }
        finally
        {
            if (tempDir != null)
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }
        return result;
    }
}
