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

    /// <summary>
    /// Path of the pak from which the currently loaded map was read (result of
    /// <see cref="SelectPakEntry"/>). ReadMapBytes prefers this pak so exports read
    /// from the same archive the map was parsed from. Reset on re-init.
    /// </summary>
    public string? LoadedPakPath { get; private set; }

    private readonly MapLoadCache _mapCache = new(8);

    /// <summary>C25: release mounted pak file handles when switching game dir / closing.</summary>
    public void Dispose()
    {
        _provider?.Dispose();
        _provider = null;
        LoadedPakPath = null;
        _mapCache.Clear();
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
        LoadedPakPath = null;
        _mapCache.Clear();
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

    /// <summary>
    /// Forces the next read/load to re-initialize the provider. Call after an export has
    /// overwritten a mounted <c>_P</c> pak so the in-memory provider cannot keep stale
    /// offsets (see RefreshIfStale). WinForms-free.
    /// </summary>
    /// <summary>
    /// Pure decision: does the provider need a full re-init? Only when no pak is remembered
    /// (otherwise re-init would discard the remembered path) AND a pak on disk is genuinely
    /// newer than the stored max write time. WinForms-free; pinned by characterization.
    /// </summary>
    public static bool NeedsPakProviderReinit(DateTime currentMaxWriteUtc, DateTime storedMaxWriteUtc, bool loadedPakPathExists)
        => !loadedPakPathExists && currentMaxWriteUtc > storedMaxWriteUtc;

    /// <summary>
    /// Forces the next read/load to re-evaluate provider staleness. Unlike the old
    /// implementation this does NOT reset <c>_pakMaxWriteUtc</c> to <see cref="DateTime.MinValue"/>
    /// (which made every subsequent read look stale and triggered expensive full re-inits
    /// of all 892 paks); instead it records the current max pak mtime as "up to date" and
    /// clears the session map cache so re-loads re-parse from the (possibly overwritten) paks.
    /// Call after an export has overwritten a mounted <c>_P</c> pak. WinForms-free.
    /// </summary>
    public void InvalidatePakCache()
    {
        lock (_refreshLock)
        {
            _mapCache.Clear();
            _pakMaxWriteUtc = ComputePakMaxWriteUtc();
        }
    }

    private void RefreshIfStale()
    {
        bool loadedExists = !string.IsNullOrWhiteSpace(LoadedPakPath) && File.Exists(LoadedPakPath);
        // If a loaded pak is remembered and still exists on disk, never re-init the provider
        // (which would lose the remembered path). Only a non-binding mtime check is logged.
        if (loadedExists)
        {
            try
            {
                var current = ComputePakMaxWriteUtc();
                if (current > _pakMaxWriteUtc)
                    AppLog.Warn($"MapLoader.RefreshIfStale: newer pak mtime ({current:O}) than init ({_pakMaxWriteUtc:O}); keeping LoadedPakPath={LoadedPakPath}");
            }
            catch { }
            return;
        }
        if (!NeedsPakProviderReinit(ComputePakMaxWriteUtc(), _pakMaxWriteUtc, loadedExists)) return;
        lock (_refreshLock)
        {
            if (!string.IsNullOrWhiteSpace(LoadedPakPath) && File.Exists(LoadedPakPath)) return;
            if (!NeedsPakProviderReinit(ComputePakMaxWriteUtc(), _pakMaxWriteUtc, false)) return;
            LoadedPakPath = null;
            _mapCache.Clear();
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
        if (string.IsNullOrWhiteSpace(LoadedPakPath) || !File.Exists(LoadedPakPath))
        {
            RefreshIfStale();
        }
        else
        {
            try
            {
                var current = ComputePakMaxWriteUtc();
                if (current > _pakMaxWriteUtc)
                    AppLog.Warn($"MapLoader.ReadMapBytes: newer pak mtime ({current:O}) than init ({_pakMaxWriteUtc:O}); using LoadedPakPath={LoadedPakPath}");
            }
            catch { }
        }
        return ReadMapBytes(Provider, mapPath, OverridePakPath, LoadedPakPath);
    }

    /// <summary>Static core of <see cref="ReadMapBytes"/>: also used by the header read in
    /// <see cref="ParseMap"/> when the package was loaded without a byte image.</summary>
    /// <summary>Selects the highest-priority pak entry for <paramref name="mapPath"/> across all mounted
    /// paks (patch <c>_P</c> over base). Falls back to the provider indexer when no mounted vfs
    /// contains the path (e.g. loose files or baseline wrap providers).</summary>
    public static FPakEntry? SelectPakEntry(DefaultFileProvider provider, string mapPath, string? overridePakPath = null, string? preferredPakPath = null)
    {
        // Preferred (remembered) pak wins outright when it still contains the entry.
        if (!string.IsNullOrWhiteSpace(preferredPakPath))
        {
            try
            {
                foreach (var v in provider.MountedVfs)
                {
                    if (!string.Equals(v.Path, preferredPakPath, StringComparison.OrdinalIgnoreCase)) continue;
                    var files = v.GetType().GetProperty("Files")?.GetValue(v) as System.Collections.IDictionary;
                    if (files is null || !files.Contains(mapPath)) continue;
                    if (files[mapPath] is FPakEntry fe) return fe;
                }
            }
            catch { }
        }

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

    private static DateTime NewestPatchPakMtimeOnDisk(DefaultFileProvider provider, string? overridePakPath)
    {
        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(overridePakPath))
        {
            var d = Path.GetDirectoryName(overridePakPath);
            if (!string.IsNullOrWhiteSpace(d)) dirs.Add(d!);
        }
        try
        {
            foreach (var v in provider.MountedVfs)
            {
                if (v is PakFileReader r && !string.IsNullOrWhiteSpace(r.Path))
                {
                    var d = Path.GetDirectoryName(r.Path);
                    if (!string.IsNullOrWhiteSpace(d)) dirs.Add(d!);
                }
            }
        }
        catch { }
        var newest = DateTime.MinValue;
        foreach (var d in dirs)
        {
            try
            {
                if (!Directory.Exists(d)) continue;
                foreach (var p in Directory.EnumerateFiles(d, "*_P.pak", SearchOption.AllDirectories))
                {
                    var m = SafeLastWriteUtc(p);
                    if (m > newest) newest = m;
                }
            }
            catch { }
        }
        return newest;
    }

    private static byte[] ReadMapBytes(DefaultFileProvider provider, string mapPath, string? overridePakPath = null, string? preferredPakPath = null)
    {
        var pe = SelectPakEntry(provider, mapPath, overridePakPath, preferredPakPath);

        // Robustness: if SelectPakEntry did not resolve a patch (_P) pak (e.g. because the
        // provider is stale or the _P pak is not mounted), fall back to the file system and
        // read the map entry directly from the most recent _P pak in the same folder(s).
        // Also fall back when the provider's selected _P pak is older than the newest _P pak
        // on disk (e.g. after an export overwrote the _P pak while the in-memory provider
        // kept stale offsets) so an export never silently builds on a stale stand and drops
        // edits baked into a previous _P pak.
        bool tryDisk = pe is null || !IsPatchPakEntry(pe);
        if (!tryDisk && pe is FPakEntry selectedPe)
        {
            var selMtime = SafeLastWriteUtc(selectedPe.Vfs is PakFileReader r ? r.Path : null);
            var diskMtime = NewestPatchPakMtimeOnDisk(provider, overridePakPath);
            if (diskMtime > selMtime) tryDisk = true;
        }
        if (tryDisk)
        {
            var fromDisk = TryReadMapBytesFromPatchPakOnDisk(provider, mapPath, overridePakPath);
            if (fromDisk != null) return fromDisk;
        }

        if (pe != null && Lz4Linked.NeedsLinkedDecode(pe))
            return Lz4Linked.Decode(provider, pe);
        var f = pe ?? provider[mapPath];
        using var ar = f.CreateReader();
        return ar.ReadBytes((int)f.Size);
    }

    private static bool IsPatchPakEntry(FPakEntry? pe)
    {
        if (pe?.Vfs is not PakFileReader r || string.IsNullOrWhiteSpace(r.Path))
            return false;
        return Path.GetFileName(r.Path).EndsWith("_P.pak", StringComparison.OrdinalIgnoreCase);
    }

    private static byte[]? TryReadMapBytesFromPatchPakOnDisk(
        DefaultFileProvider provider, string mapPath, string? overridePakPath)
    {
        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(overridePakPath))
        {
            var d = Path.GetDirectoryName(overridePakPath);
            if (!string.IsNullOrWhiteSpace(d)) dirs.Add(d!);
        }
        try
        {
            foreach (var v in provider.MountedVfs)
            {
                if (v is PakFileReader r && !string.IsNullOrWhiteSpace(r.Path))
                {
                    var d = Path.GetDirectoryName(r.Path);
                    if (!string.IsNullOrWhiteSpace(d)) dirs.Add(d!);
                }
            }
        }
        catch { }

        var candidates = new List<string>();
        foreach (var d in dirs)
        {
            try
            {
                if (!Directory.Exists(d)) continue;
                candidates.AddRange(Directory.EnumerateFiles(d, "*_P.pak", SearchOption.AllDirectories));
            }
            catch { }
        }
        candidates = candidates.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        candidates = candidates
            .OrderByDescending(p => SafeLastWriteUtc(p))
            .ThenBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var pakPath in candidates)
        {
            var bytes = TryExtractMapEntryFromPakFile(pakPath, mapPath, provider.Versions);
            if (bytes != null) return bytes;
        }
        return null;
    }

    private static byte[]? TryExtractMapEntryFromPakFile(string pakPath, string mapPath, VersionContainer versions)
    {
        string? tempDir = null;
        try
        {
            tempDir = Path.Combine(Path.GetTempPath(), "sod2-readmap-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            var tempProvider = new DefaultFileProvider(tempDir, SearchOption.AllDirectories, versions, StringComparer.OrdinalIgnoreCase);
            tempProvider.Initialize();
            tempProvider.RegisterVfs(pakPath);
            tempProvider.Mount();
            if (!tempProvider.Files.TryGetValue(mapPath, out var gf) || gf is not FPakEntry pe)
                return null;
            if (Lz4Linked.NeedsLinkedDecode(pe))
                return Lz4Linked.Decode(tempProvider, pe);
            using var ar = pe.CreateReader();
            return ar.ReadBytes((int)pe.Size);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (tempDir != null)
                try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    /// <summary>Parses a cooked map into a flat object list (positions of actors via root components).</summary>
    public async Task<MapModel> LoadMapAsync(string mapPath, CancellationToken ct = default)
    {
        // Refresh policy (no re-init when a loaded pak is remembered).
        if (string.IsNullOrWhiteSpace(LoadedPakPath) || !File.Exists(LoadedPakPath))
        {
            RefreshIfStale();
        }
        else
        {
            try
            {
                var current = ComputePakMaxWriteUtc();
                if (current > _pakMaxWriteUtc)
                    AppLog.Warn($"MapLoader.LoadMapAsync: newer pak mtime ({current:O}) than init ({_pakMaxWriteUtc:O}); keeping LoadedPakPath={LoadedPakPath}");
            }
            catch { }
        }

        // Session cache: reuse the (possibly edited) model instead of re-parsing.
        if (_mapCache.TryGet(mapPath, out var cached) && cached is not null)
        {
            return cached;
        }

        var model = await Task.Run(() => ParseMap(Provider, mapPath, ct, OverridePakPath, LoadedPakPath), ct).ConfigureAwait(false);

        // Remember the pak the map was read from.
        try
        {
            var selected = SelectPakEntry(Provider, mapPath, OverridePakPath, LoadedPakPath);
            if (selected is FPakEntry fe && fe.Vfs is PakFileReader r && !string.IsNullOrWhiteSpace(r.Path))
                LoadedPakPath = r.Path;
        }
        catch { }

        _mapCache.Put(mapPath, model);
        return model;
    }

    /// <summary>Static parse core - works on any provider (game dir, baseline wrap pak, ...).</summary>
    public static MapModel ParseMap(DefaultFileProvider provider, string mapPath, CancellationToken ct = default, string? overridePakPath = null, string? loadedPakPath = null)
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
            var selectedEntry = SelectPakEntry(provider, mapPath, overridePakPath, loadedPakPath);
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
                    try { pkgData = ReadMapBytes(provider, mapPath, overridePakPath, loadedPakPath); }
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

                        // Remember how the rotation is serialized in the component data so the
                        // patcher can rewrite the right bytes (FQuat vs. FRotator degrees).
                        if (comp.TryGet<FTransform>("Transform", out _))
                        {
                            obj.RotationStoredAsRotator = false;
                        }
                        else if (comp.TryGet<FRotator>("RelativeRotation", out var rr))
                        {
                            obj.RotationStoredAsRotator = true;
                            obj.OrigPitch = rr.Pitch;
                            obj.OrigYaw = rr.Yaw;
                            obj.OrigRoll = rr.Roll;
                        }
                        else
                        {
                            obj.RotationStoredAsRotator = false;
                        }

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
                    // A cooked object stored far away (Z == DeleteFarAwayCm) is a previously
                    // deleted object baked into a _P pak: mark it deleted so it is hidden in
                    // the app and not re-exported as a live object after a restart.
                    if (obj.HasTransform && MathF.Abs(obj.Z - UmapPatcher.DeleteFarAwayCm) < 1f)
                        obj.Deleted = true;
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
            ReadWorldTileOffset(provider, mapPath, pkgData, provider.Versions, model, overridePakPath, loadedPakPath);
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
        DefaultFileProvider provider, string name, byte[]? data, VersionContainer vc, MapModel model, string? overridePakPath = null, string? loadedPakPath = null)
    {
        if (data == null)
        {
            try { data = ReadMapBytes(provider, name, overridePakPath, loadedPakPath); }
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
