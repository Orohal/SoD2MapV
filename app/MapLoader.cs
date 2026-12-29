using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CUE4Parse.FileProvider;
using CUE4Parse.FileProvider.Vfs;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Pak;
using CUE4Parse.UE4.Pak.Objects;
using CUE4Parse.UE4.Readers;
using CUE4Parse.UE4.Versions;

namespace SoD2MapViewer;

/// <summary>Reads the game's .pak archives and parses cooked .umap levels into MapModels.</summary>
public sealed class MapLoader : IDisposable
{
    private DefaultFileProvider? _provider;
    public DefaultFileProvider Provider => _provider ?? throw new InvalidOperationException("not initialized");

    private readonly object _refreshLock = new();
    private DateTime _pakMaxWriteUtc = DateTime.MinValue;

    public string GameDirectory = "";
    public string? OverridePakPath;
    public readonly List<string> MapPaths = new();

    /// <summary>C25: release mounted pak file handles when switching game dir / closing.</summary>
    public void Dispose()
    {
        _provider?.Dispose();
        _provider = null;
    }

    public sealed class InitResult
    {
        public int MountedPaks;
        public int TotalFiles;
        public int MapCount;
        public bool NeedsKey;
        public List<string> RequiredGuids = new();
        public string? Error;
    }

    public async Task<InitResult> InitializeAsync(string gameDir, IProgress<string> progress)
        => await InitializeAsync(gameDir, OverridePakPath, progress).ConfigureAwait(false);

    public async Task<InitResult> InitializeAsync(string gameDir, string? overridePakPath, IProgress<string> progress)
    {
        GameDirectory = gameDir;
        OverridePakPath = overridePakPath;
        var result = new InitResult();
        return await Task.Run(() =>
        {
            try
            {
                progress.Report("Opening game directory...");
                var versions = new VersionContainer(EGame.GAME_StateOfDecay2);
                _provider = new DefaultFileProvider(gameDir, SearchOption.AllDirectories, versions, StringComparer.OrdinalIgnoreCase);
                progress.Report("Scanning files / reading pak index...");
                _provider.Initialize();
                progress.Report("Mounting paks (index only)...");
                result.MountedPaks = _provider.Mount();
                result.TotalFiles = _provider.Files.Count;

                // Optional override layer: mount an explicitly opened mod .pak with highest priority.
                if (!string.IsNullOrWhiteSpace(OverridePakPath) && File.Exists(OverridePakPath))
                {
                    try
                    {
                        _provider.RegisterVfs(OverridePakPath);
                        result.MountedPaks += _provider.Mount();
                        result.TotalFiles = _provider.Files.Count;
                    }
                    catch (Exception ex)
                    {
                        AppLog.Warn("MapLoader.Initialize override mount", ex);
                    }
                }

                MapPaths.Clear();
                MapPaths.AddRange(MapPathCatalog.Collect(_provider.Files.Keys));
                result.MapCount = MapPaths.Count;

                _pakMaxWriteUtc = ComputePakMaxWriteUtc();

                if (_provider is AbstractVfsFileProvider vfs && vfs.UnloadedVfs.Count > 0)
                {
                    result.NeedsKey = true;
                    foreach (var r in vfs.UnloadedVfs)
                        result.RequiredGuids.Add(r.EncryptionKeyGuid.ToString());
                }
            }
            catch (Exception e)
            {
                result.Error = e.ToString();
            }
            progress.Report("Ready.");
            return result;
        }).ConfigureAwait(false);
    }

    public void SubmitAesKey(string guid, string key)
        => Provider.SubmitKey(new FGuid(guid), new FAesKey(key));

    private DateTime ComputePakMaxWriteUtc()
    {
        try
        {
            var max = DateTime.MinValue;
            if (!string.IsNullOrEmpty(GameDirectory) && Directory.Exists(GameDirectory))
            {
                max = Directory.EnumerateFiles(GameDirectory, "*.pak", SearchOption.AllDirectories)
                    .Select(f => File.GetLastWriteTimeUtc(f))
                    .DefaultIfEmpty(DateTime.MinValue)
                    .Max();
            }
            if (!string.IsNullOrWhiteSpace(OverridePakPath) && File.Exists(OverridePakPath))
            {
                var o = File.GetLastWriteTimeUtc(OverridePakPath);
                if (o > max) max = o;
            }
            return max;
        }
        catch
        {
            return DateTime.MinValue;
        }
    }

    private bool IsStale()
    {
        if (_provider is null || string.IsNullOrEmpty(GameDirectory)) return false;
        var current = ComputePakMaxWriteUtc();
        return current > _pakMaxWriteUtc.AddSeconds(1);
    }

    private void RefreshIfStale()
    {
        if (!IsStale()) return;
        lock (_refreshLock)
        {
            if (!IsStale()) return;
            _provider?.Dispose();
            _provider = null;
            var progress = new Progress<string>(_ => { });
            var result = InitializeAsync(GameDirectory, progress).GetAwaiter().GetResult();
            if (result.Error != null)
                throw new InvalidOperationException(result.Error);
        }
    }

    /// <summary>Full decoded bytes of a pak entry (.umap = uasset+uexp in one file for SoD2).</summary>
    /// <summary>
    /// C21: returns the whole decompressed image as one byte[] (Large Object Heap for
    /// large maps). This is an accepted trade-off: UmapPatcher does byte-level surgery
    /// with random access; a stream-based redesign would be needed to avoid it.
    /// </summary>
    public byte[] ReadMapBytes(string mapPath)
    {
        RefreshIfStale();
        return ReadMapBytes(Provider, mapPath, OverridePakPath);
    }

    /// <summary>Static core of <see cref="ReadMapBytes"/>: also used by the header read in
    /// <see cref="ParseMap"/> when the package was loaded without a byte image.</summary>
    /// <summary>Selects the highest-priority pak entry for <paramref name="mapPath"/> across all mounted
    /// paks (patch <c>_P</c> over base). Falls back to the provider indexer when no mounted vfs
    /// contains the path (e.g. loose files or baseline wrap providers).</summary>
    public static FPakEntry? SelectPakEntry(DefaultFileProvider provider, string mapPath, string? overridePakPath = null)
    {
        var candidates = new List<(FPakEntry entry, PakCandidate cand)>();
        try
        {
            foreach (var v in provider.MountedVfs)
            {
                var files = v.GetType().GetProperty("Files")?.GetValue(v) as System.Collections.IDictionary;
                if (files is null || !files.Contains(mapPath)) continue;
                if (files[mapPath] is not FPakEntry fe) continue;
                bool isOverride = !string.IsNullOrWhiteSpace(overridePakPath)
                    && string.Equals(v.Path, overridePakPath, StringComparison.OrdinalIgnoreCase);
                candidates.Add((fe, new PakCandidate(v.Name, Convert.ToInt32(v.ReadOrder), isOverride)));
            }
        }
        catch
        {
            // fall through to provider indexer
        }
        if (candidates.Count == 0)
            return provider[mapPath] as FPakEntry;
        var best = PakSelection.SelectBest(candidates.Select(c => c.cand));
        if (best is null) return candidates[0].entry;
        var matching = candidates.Where(c =>
            c.cand.Name == best.Value.Name && c.cand.ReadOrder == best.Value.ReadOrder
            && c.cand.IsOverride == best.Value.IsOverride).ToList();
        if (matching.Count <= 1) return matching.FirstOrDefault().entry ?? candidates[0].entry;
        // Multiple paks with identical priority (e.g. a stale duplicate _P pak in a different
        // folder): prefer the most recently written one, then the one under a "Paks" folder,
        // then a stable path order. This keeps exports (which overwrite the _P pak in
        // Content\\Paks) authoritative over stale copies.
        return matching
            .OrderByDescending(c => SafeLastWriteUtc(c.entry.Vfs is PakFileReader r ? r.Path : null))
            .ThenByDescending(c => (c.entry.Vfs is PakFileReader r2 && r2.Path != null
                && r2.Path.IndexOf("\\Paks\\", StringComparison.OrdinalIgnoreCase) >= 0))
            .ThenBy(c => c.entry.Vfs is PakFileReader r3 ? r3.Path ?? "" : "", StringComparer.OrdinalIgnoreCase)
            .First().entry;
    }

    private static DateTime SafeLastWriteUtc(string? path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return DateTime.MinValue;
            return File.GetLastWriteTimeUtc(path);
        }
        catch
        {
            return DateTime.MinValue;
        }
    }

    private static byte[] ReadMapBytes(DefaultFileProvider provider, string mapPath, string? overridePakPath = null)
    {
        var pe = SelectPakEntry(provider, mapPath, overridePakPath);
        if (pe != null && Lz4Linked.NeedsLinkedDecode(pe))
            return Lz4Linked.Decode(provider, pe);
        var f = pe ?? provider[mapPath];
        using var ar = f.CreateReader();
        return ar.ReadBytes((int)f.Size);
    }

    /// <summary>Parses a cooked map into a flat object list (positions of actors via root components).</summary>
    public async Task<MapModel> LoadMapAsync(string mapPath, CancellationToken ct = default)
    {
        RefreshIfStale();
        return await Task.Run(() => ParseMap(Provider, mapPath, ct, OverridePakPath), ct).ConfigureAwait(false);
    }

    /// <summary>Static parse core - works on any provider (game dir, baseline wrap pak, ...).</summary>
    public static MapModel ParseMap(DefaultFileProvider provider, string mapPath, CancellationToken ct = default, string? overridePakPath = null)
    {
        var model = new MapModel { Path = mapPath };
        var sw = Stopwatch.StartNew();
        ct.ThrowIfCancellationRequested();

        IPackage? package = null;
        UObject[] exports;
        byte[]? pkgData = null;
        try
        {
            // SoD2's LZ4 entries use linked blocks (backrefs into the previous block's output),
            // which CUE4Parse cannot decode; decode ourselves and hand the bytes to a Package.
            var selectedEntry = SelectPakEntry(provider, mapPath, overridePakPath);
            if (selectedEntry is FPakEntry pe && Lz4Linked.NeedsLinkedDecode(pe))
            {
                pkgData = Lz4Linked.Decode(provider, pe);
                ct.ThrowIfCancellationRequested();
                var uasset = new FByteArchive(mapPath, pkgData, provider.Versions);
                package = new Package(uasset, null, null, null, provider, useLazySerialization: true);
            }
            else
            {
                if (selectedEntry is FPakEntry selectedPakEntry)
                    package = provider.LoadPackage(selectedPakEntry);
                else
                    package = provider.LoadPackage(mapPath);
                ct.ThrowIfCancellationRequested();
                // raw bytes needed below for the WorldTileInfo offset (package header).
                // Read from the SAME pak entry that was parsed, so objects and bytes never
                // diverge (e.g. base pak vs. _P patch pak).
                if (package != null)
                {
                    try { pkgData = ReadMapBytes(provider, mapPath, overridePakPath); }
                    catch
                    {
                        if (provider.TrySavePackage(mapPath, out var saved))
                        {
                            foreach (var (p, d) in saved)
                                if (string.Equals(p, mapPath, StringComparison.OrdinalIgnoreCase)
                                    || p.EndsWith(Path.GetFileName(mapPath), StringComparison.OrdinalIgnoreCase))
                                { pkgData = d; break; }
                        }
                    }
                }
            }
            if (package == null)
            {
                model.FailedExports = -1;
                model.Error = "Failed to load package";
                model.LoadMs = sw.ElapsedMilliseconds;
                return model;
            }
            exports = package.GetExports().ToArray();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception e)
        {
            model.FailedExports = -1;
            model.Error = e.Message;
            model.LoadMs = sw.ElapsedMilliseconds;
            return model;
        }
        model.TotalExports = exports.Length;
        ct.ThrowIfCancellationRequested();

            for (var ei = 0; ei < exports.Length; ei++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var e = exports[ei];
                    if (e == null) continue;
                    string className = e.ExportType;

                    // Treat as actor only when it carries a RootComponent reference.
                    if (!e.TryGet<FPackageIndex>("RootComponent", out var rootIdx))
                    {
                        model.FailedExports++;
                        continue;
                    }

                    var skip = MapLoadSafetyPlanner.EvaluateRootComponent(
                        hasRootComponent: true,
                        rootIsNull: rootIdx.IsNull,
                        rootIsExport: rootIdx.IsExport,
                        rawIndex: rootIdx.Index,
                        exportCount: exports.Length,
                        objectName: e.Name);
                    if (skip != null)
                    {
                        model.FailedExports++;
                        continue;
                    }

                    var obj = new MapObject
                    {
                        Name = e.Name,
                        ClassName = className,
                        ExportIndex = ei,
                    };

                    UObject? comp = null;
                    if (!rootIdx.IsNull)
                    {
                        if (rootIdx.IsExport)
                        {
                            // FPackageIndex is 1-based for exports (raw value = 0-based index + 1);
                            // using the raw value directly resolved the NEIGHBORING component's transform.
                            comp = package.GetExport(rootIdx.Index - 1);
                            obj.ComponentExportIndex = rootIdx.Index - 1;
                            if (package is Package pkg)
                            {
                                var cexp = pkg.ExportMap[rootIdx.Index - 1];
                                obj.ComponentSerialOffset = cexp.SerialOffset;
                                obj.ComponentSerialSize = cexp.SerialSize;
                            }
                        }
                        else if (rootIdx.IsImport)
                            comp = package.FindObject(rootIdx)?.Value; // rarely: root comp outside map package
                    }

                    if (comp != null && TryGetComponentTransform(comp, out var tf))
                    {
                        obj.HasTransform = true;
                        obj.X = obj.OrigX = tf.Translation.X; obj.Y = obj.OrigY = tf.Translation.Y; obj.Z = obj.OrigZ = tf.Translation.Z;
                        obj.QX = obj.OrigQX = tf.Rotation.X; obj.QY = obj.OrigQY = tf.Rotation.Y; obj.QZ = obj.OrigQZ = tf.Rotation.Z; obj.QW = obj.OrigQW = tf.Rotation.W;
                        obj.SX = obj.OrigSX = tf.Scale3D.X; obj.SY = obj.OrigSY = tf.Scale3D.Y; obj.SZ = obj.OrigSZ = tf.Scale3D.Z;

                        if (comp.TryGet<FPackageIndex>("StaticMesh", out var meshIdx)
                            && meshIdx != null && !meshIdx.IsNull)
                            obj.MeshPath = meshIdx.Name;

                        // Owner reference (FPackageIndex): outpost/homesite interactables point at
                        // their building prefab - used to move the "function" together with the mesh.
                        if (e.TryGet<FPackageIndex>("Owner", out var ownerIdx)
                            && ownerIdx != null && !ownerIdx.IsNull)
                        {
                            if (ownerIdx.IsExport)
                                obj.Owner = package.GetExport(ownerIdx.Index - 1)?.Name ?? "";
                            else if (ownerIdx.IsImport)
                                obj.Owner = package.FindObject(ownerIdx)?.Value?.Name ?? "";
                        }

                        obj.ComponentClass = comp.ExportType ?? "";
                    }
                    else
                    {
                        model.FailedExports++;
                    }
                    model.Objects.Add(obj);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    model.FailedExports++;
                    AppLog.Warn($"MapLoader.Parse {Path.GetFileName(mapPath)} export {ei}", ex);
                }
            }

            model.LoadMs = sw.ElapsedMilliseconds;
            ct.ThrowIfCancellationRequested();
            ReadWorldTileOffset(provider, mapPath, pkgData, provider.Versions, model, overridePakPath);
            return model;
    }

    /// <summary>
    /// Reads FWorldTileInfo.Position (FIntPoint X/Y, cm) from the package header: tiled world maps
    /// store their actors with tile-local transforms; the true world position = local + this offset.
    /// Location comes from the saved WorldTileInfoDataOffset (verified byte-exact against
    /// faustite_x2_y3 = (49600, -99200)). Best-effort: never fails the map parse.
    /// A missing byte image (<paramref name="data"/> null, e.g. an uncompressed pak entry or the
    /// same .umap shipped by several paks where TrySavePackage fails) is re-read from the pak:
    /// otherwise the offset is silently lost and objects stay tile-local while the background
    /// map and player marker are drawn in world coordinates.
    /// </summary>
    private static void ReadWorldTileOffset(
        DefaultFileProvider provider, string name, byte[]? data, VersionContainer vc, MapModel model, string? overridePakPath = null)
    {
        if (data == null)
        {
            try { data = ReadMapBytes(provider, name, overridePakPath); }
            catch { return; }
        }
        if (TryReadWorldTileOffset(name, data, vc, out var x, out var y))
        {
            model.WorldTileOffsetX = x;
            model.WorldTileOffsetY = y;
            model.HasWorldTileOffset = true;
        }
    }

    /// <summary>Header-only tile offset read for diagnostics (--tileinfo).</summary>
    public static bool TryReadWorldTileOffset(string name, byte[]? data, VersionContainer vc, out int x, out int y)
    {
        x = 0; y = 0;
        try
        {
            if (data == null) return false;
            var uasset = new FByteArchive(name, data, vc);
            var ar = new CUE4Parse.UE4.Assets.Readers.FAssetArchive(uasset, null);
            var s = new CUE4Parse.UE4.Objects.UObject.FPackageFileSummary(ar);
            var off = s.WorldTileInfoDataOffset;
            if (off <= 0 || off + 8 > data.Length) return false;
            x = BitConverter.ToInt32(data, off);
            y = BitConverter.ToInt32(data, off + 4);
            // sanity: a plausible tile world position (< 200 km, keeps garbage readings out)
            if (Math.Abs(x) > 20_000_000 || Math.Abs(y) > 20_000_000) return false;
            return true;
        }
        catch
        {
            // header variants without tile info — ignore
            return false;
        }
    }

    public static bool TryGetComponentTransform(UObject comp, out FTransform tf)
    {
        tf = FTransform.Identity;
        if (comp.TryGet<FTransform>("Transform", out var t))
        {
            tf = t;
            return true;
        }

        // older cooked serialization: RelativeLocation / RelativeRotation / RelativeScale3D
        bool hasAny = false;
        var loc = FVector.ZeroVector;
        var rot = FQuat.Identity;
        var scl = FVector.OneVector;

        if (comp.TryGet<FVector>("RelativeLocation", out var l))
        {
            loc = l; hasAny = true;
        }
        if (comp.TryGet<FQuat>("RelativeRotation", out var q))
        {
            rot = q; hasAny = true;
        }
        else if (comp.TryGet<FRotator>("RelativeRotation", out var r))
        {
            rot = QuatFromRotator(r); hasAny = true;
        }
        if (comp.TryGet<FVector>("RelativeScale3D", out var s))
        {
            scl = s; hasAny = true;
        }

        if (!hasAny) return false;
        tf = new FTransform
        {
            Rotation = rot,
            Translation = loc,
            Scale3D = scl,
        };
        return true;
    }

    /// <summary>UE FRotator(pitch, yaw, roll) -> quaternion (engine formula).</summary>
    private static FQuat QuatFromRotator(FRotator rot)
    {
        // canonical UE FRotator::Quaternion() (half angles, UE axis conventions)
        float pitch = (rot.Pitch * 0.5f) * MathF.PI / 180f;
        float yaw = (rot.Yaw * 0.5f) * MathF.PI / 180f;
        float roll = (rot.Roll * 0.5f) * MathF.PI / 180f;
        float sp = MathF.Sin(pitch), cp = MathF.Cos(pitch);
        float sy = MathF.Sin(yaw), cy = MathF.Cos(yaw);
        float sr = MathF.Sin(roll), cr = MathF.Cos(roll);
        return new FQuat(
            cr * sp * sy - sr * cp * cy,
            -(cr * sp * cy + sr * cp * sy),
            cr * cp * sy - sr * sp * cy,
            cr * cp * cy + sr * sp * sy
        );
    }
}
