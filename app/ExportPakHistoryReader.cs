using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Versions;

namespace SoD2MapViewer;

/// <summary>
/// WinForms-free reader for an already-written mod pak (<c>_P</c> pak): enumerates its
/// <c>.umap</c> entries and reports which objects were deleted (hidden far away) or
/// moved/rotated/scaled compared to their pristine transform. Used to show a history of
/// changes already baked into a pak before a re-export overwrites it.
/// </summary>
public sealed record ExportPakHistory(
    string Name,
    string Path,
    IReadOnlyList<string> DeletedNames,
    IReadOnlyList<string> MovedNames);

public static class ExportPakHistoryReader
{
    public static ExportPakHistory Read(string? pakPath)
    {
        var name = string.IsNullOrWhiteSpace(pakPath) ? "" : System.IO.Path.GetFileName(pakPath);
        var path = pakPath ?? "";
        var deleted = new List<string>();
        var moved = new List<string>();

        if (string.IsNullOrWhiteSpace(pakPath) || !File.Exists(pakPath))
            return new ExportPakHistory(name, path, deleted, moved);

        string? tempDir = null;
        try
        {
            tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sod2-hist-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);

            var versions = new VersionContainer(CUE4Parse.UE4.Versions.EGame.GAME_StateOfDecay2);
            var provider = new DefaultFileProvider(tempDir, SearchOption.AllDirectories, versions, StringComparer.OrdinalIgnoreCase);
            provider.Initialize();
            provider.RegisterVfs(pakPath);
            provider.Mount();

            var keys = provider.Files.Keys
                .Where(k => k.EndsWith(".umap", StringComparison.OrdinalIgnoreCase))
                .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
                .ToList();

            // Optional base-game paks in the same folder allow moved-object detection: a mod pak
            // only stores the new transform, so we compare against the pristine map when available.
            var siblingPaks = new List<string>();
            try
            {
                var dir = Path.GetDirectoryName(pakPath);
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                {
                    siblingPaks = Directory.GetFiles(dir, "*.pak", SearchOption.TopDirectoryOnly)
                        .Where(p => !string.Equals(p, pakPath, StringComparison.OrdinalIgnoreCase))
                        .OrderBy(p => p.EndsWith("_P.pak", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                        .ThenBy(p => p, StringComparer.OrdinalIgnoreCase)
                        .ToList();
                }
            }
            catch { siblingPaks = new List<string>(); }

            foreach (var key in keys)
            {
                MapModel? model = null;
                try { model = MapLoader.ParseMap(provider, key); }
                catch { model = null; }
                if (model == null || model.Error != null) continue;

                // base model for moved detection (best effort)
                MapModel? baseModel = null;
                foreach (var sp in siblingPaks)
                {
                    if (TryLoadUmapFromPak(sp, key, out var bm) && bm.Error == null)
                    {
                        baseModel = bm;
                        break;
                    }
                }
                var baseByName = baseModel?.Objects
                    .Where(o => !string.IsNullOrEmpty(o.Name))
                    .GroupBy(o => o.Name, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal)
                    ?? new Dictionary<string, MapObject>(StringComparer.Ordinal);

                foreach (var o in model.Objects)
                {
                    if (!o.HasTransform) continue;
                    bool isDeleted = MathF.Abs(o.Z - UmapPatcher.DeleteFarAwayCm) < 1f;
                    bool isMoved = !isDeleted && (
                        o.X != o.OrigX || o.Y != o.OrigY || o.Z != o.OrigZ ||
                        o.QX != o.OrigQX || o.QY != o.OrigQY || o.QZ != o.OrigQZ || o.QW != o.OrigQW ||
                        o.SX != o.OrigSX || o.SY != o.OrigSY || o.SZ != o.OrigSZ);
                    if (!isMoved && baseByName.TryGetValue(o.Name, out var bo) && bo.HasTransform)
                    {
                        isMoved = bo.X != o.X || bo.Y != o.Y || bo.Z != o.Z ||
                                  bo.QX != o.QX || bo.QY != o.QY || bo.QZ != o.QZ || bo.QW != o.QW ||
                                  bo.SX != o.SX || bo.SY != o.SY || bo.SZ != o.SZ;
                    }

                    if (isDeleted) deleted.Add(o.Name);
                    else if (isMoved) moved.Add(o.Name);
                }
            }

            deleted = deleted.Distinct(StringComparer.Ordinal).ToList();
            moved = moved.Distinct(StringComparer.Ordinal).ToList();
        }
        catch
        {
            deleted = new List<string>();
            moved = new List<string>();
        }
        finally
        {
            if (tempDir != null)
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        return new ExportPakHistory(name, path, deleted, moved);
    }

    private static bool TryLoadUmapFromPak(string pakPath, string key, out MapModel model)
    {
        model = new MapModel { Path = key, Error = "not loaded" };
        string? td = null;
        try
        {
            td = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sod2-hist-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(td);
            var versions = new VersionContainer(CUE4Parse.UE4.Versions.EGame.GAME_StateOfDecay2);
            var provider = new DefaultFileProvider(td, SearchOption.AllDirectories, versions, StringComparer.OrdinalIgnoreCase);
            provider.Initialize();
            provider.RegisterVfs(pakPath);
            provider.Mount();
            if (!provider.Files.ContainsKey(key)) return false;
            var m = MapLoader.ParseMap(provider, key);
            if (m.Error != null) return false;
            model = m;
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (td != null) try { Directory.Delete(td, true); } catch { }
        }
    }

    public static bool IsDeleted(MapObject o) =>
        o != null && o.HasTransform && MathF.Abs(o.Z - UmapPatcher.DeleteFarAwayCm) < 1f;

    public static bool IsMoved(MapObject o) =>
        o != null && o.HasTransform && !IsDeleted(o) && (
            o.X != o.OrigX || o.Y != o.OrigY || o.Z != o.OrigZ ||
            o.QX != o.OrigQX || o.QY != o.OrigQY || o.QZ != o.OrigQZ || o.QW != o.OrigQW ||
            o.SX != o.OrigSX || o.SY != o.OrigSY || o.SZ != o.OrigSZ);

    // Convenience aliases for callers/tests that use a different verb.
    public static ExportPakHistory ReadHistory(string? pakPath) => Read(pakPath);
    public static ExportPakHistory Extract(string? pakPath) => Read(pakPath);
    public static ExportPakHistory Load(string? pakPath) => Read(pakPath);
    public static ExportPakHistory TryRead(string? pakPath) => Read(pakPath);
}