using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Threading;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Actor;
using CUE4Parse.UE4.Assets.Exports.Component;
using CUE4Parse.UE4.Assets.Exports.Component.Landscape;
using CUE4Parse.UE4.Assets.Exports.Component.SplineMesh;
using CUE4Parse.UE4.Assets.Exports.Component.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Pak.Objects;
using CUE4Parse.UE4.Readers;
using OpenTK.Mathematics;
using Quaternion = OpenTK.Mathematics.Quaternion;

namespace SoD2MapViewer;

/// <summary>
/// Serial background extraction of static meshes and basic materials. CUE4Parse provider
/// access is confined to one worker thread; GPU upload stays on the WinForms UI thread.
/// </summary>
public sealed class MeshAssetService : IDisposable
{
    private sealed record AssetRequest(string Path, string Key, int Generation,
        MapObject? Owner = null, string? MapPath = null, bool IsScene = false);

    private readonly BlockingCollection<AssetRequest> _queue = new();
    private readonly ConcurrentDictionary<string, byte> _requested = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, RenderMeshAsset> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, long> _lastAccess = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<MapObject, byte> _sceneRequested = new(ReferenceEqualityComparer.Instance);
    private readonly ConcurrentDictionary<MapObject, RenderSceneAsset> _sceneCache = new(ReferenceEqualityComparer.Instance);
    private readonly object _stateLock = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Thread _worker;
    // Written on the UI thread (SetProvider) and read by the worker thread.
    private volatile DefaultFileProvider? _provider;
    private int _generation;
    private long _cacheBytes;
    private volatile bool _disposed;

    private const long MaxCacheBytes = 768L * 1024L * 1024L;

    public event Action<RenderMeshAsset>? AssetReady;
    public event Action<RenderSceneAsset>? SceneReady;
    public event Action<string, string>? AssetFailed;
    public event Action? CacheReset;
    public int Generation => Volatile.Read(ref _generation);

    public MeshAssetService()
    {
        _worker = new Thread(WorkerLoop)
        {
            IsBackground = true,
            Name = "SoD2MapV Mesh Assets",
        };
        _worker.Start();
    }

    public void SetProvider(DefaultFileProvider provider) => _provider = provider;

    /// <summary>Queues a mesh extraction. Returns false when already cached or queued.</summary>
    public bool RequestAsset(string meshPath)
    {
        if (_disposed || string.IsNullOrWhiteSpace(meshPath)) return false;
        var key = meshPath.Trim();
        if (_cache.ContainsKey(key) || !_requested.TryAdd(key, 0)) return false;
        _queue.Add(new AssetRequest(key, key, Volatile.Read(ref _generation)));
        return true;
    }

    public bool TryGetCached(string key, out RenderMeshAsset asset)
    {
        if (_cache.TryGetValue(key, out asset!))
        {
            _lastAccess[key] = Stopwatch.GetTimestamp();
            return true;
        }
        return false;
    }

    public void RequestScene(MapObject owner, string mapPath)
    {
        if (_disposed || owner is null || string.IsNullOrWhiteSpace(mapPath)) return;
        if (_sceneCache.ContainsKey(owner) || !_sceneRequested.TryAdd(owner, 0)) return;
        _queue.Add(new AssetRequest(mapPath, owner.Name, Volatile.Read(ref _generation), owner, mapPath, true));
    }

    public bool TryGetCachedScene(MapObject owner, out RenderSceneAsset asset) =>
        _sceneCache.TryGetValue(owner, out asset!);

    public void Reset()
    {
        lock (_stateLock)
        {
            Interlocked.Increment(ref _generation);
            _requested.Clear();
            _cache.Clear();
            _lastAccess.Clear();
            _sceneRequested.Clear();
            _sceneCache.Clear();
            Interlocked.Exchange(ref _cacheBytes, 0);
        }
        while (_queue.TryTake(out _)) { }
        CacheReset?.Invoke();
    }

    private void WorkerLoop()
    {
        while (!_disposed)
        {
            AssetRequest request;
            try { request = _queue.Take(_shutdown.Token); }
            catch (OperationCanceledException) { break; }
            catch (InvalidOperationException) { break; } // includes ObjectDisposedException
            if (_disposed || request.Generation != Volatile.Read(ref _generation)) continue;
            var provider = _provider;
            if (provider is null)
            {
                AssetFailed?.Invoke(request.Key, "CUE4Parse provider is not initialized");
                continue;
            }

            try
            {
                if (request.IsScene)
                {
                    var scene = ExtractScene(provider, request);
                    if (_disposed || request.Generation != Volatile.Read(ref _generation)) continue;
                    PublishScene(request, scene);
                }
                else
                {
                    var asset = Extract(provider, request);
                    if (_disposed || request.Generation != Volatile.Read(ref _generation)) continue;
                    Publish(request, asset);
                }
            }
            catch (Exception ex)
            {
                if (!_disposed && request.Generation == Volatile.Read(ref _generation))
                    AssetFailed?.Invoke(request.Key, ex.Message);
            }
        }
    }

    private void Publish(AssetRequest request, RenderMeshAsset asset)
    {
        lock (_stateLock)
        {
            if (_disposed || request.Generation != Volatile.Read(ref _generation)) return;
            asset.Generation = request.Generation;

            var tick = Stopwatch.GetTimestamp();
            var entries = _cache
                .Where(kv => !string.Equals(kv.Key, asset.Key, StringComparison.OrdinalIgnoreCase))
                .Select(kv => new MeshCacheEntry(
                    kv.Key,
                    kv.Value.ApproxBytes,
                    _lastAccess.TryGetValue(kv.Key, out var last) ? last : 0L))
                .ToList();
            var decision = MeshCachePolicyPlanner.Plan(entries, asset.ApproxBytes, MaxCacheBytes, tick);

            if (decision.Accept)
            {
                foreach (var evictKey in decision.EvictKeys)
                {
                    _cache.TryRemove(evictKey, out _);
                    _lastAccess.TryRemove(evictKey, out _);
                }
                _cache[asset.Key] = asset;
                _lastAccess[asset.Key] = tick;
                Interlocked.Exchange(ref _cacheBytes, decision.ResultingBytes < 0 ? 0 : decision.ResultingBytes);
            }
            // Behavior-preserving: AssetReady still fires for too-large/uncached assets;
            // the viewport can use the asset directly (generation is checked on UI thread).
        }
        AssetReady?.Invoke(asset);
    }

    private void PublishScene(AssetRequest request, RenderSceneAsset scene)
    {
        lock (_stateLock)
        {
            if (_disposed || request.Generation != Volatile.Read(ref _generation)) return;
            scene.Generation = request.Generation;
            _sceneCache[scene.Owner] = scene;
        }
        SceneReady?.Invoke(scene);
    }

    private RenderMeshAsset Extract(DefaultFileProvider provider, AssetRequest request)
    {
        var resolved = MeshViewer.ResolveAssetPath(provider, request.Path)
                      ?? throw new InvalidOperationException("asset not found");
        var exports = LoadExports(provider, resolved);
        var mesh = exports.OfType<UStaticMesh>().FirstOrDefault()
                   ?? throw new InvalidOperationException("no UStaticMesh export");
        return MeshConversion.FromStaticMesh(request.Key, mesh);
    }

    private RenderSceneAsset ExtractScene(DefaultFileProvider provider, AssetRequest request)
    {
        var owner = request.Owner ?? throw new InvalidOperationException("scene request has no owner");
        var mapPath = request.MapPath ?? throw new InvalidOperationException("scene request has no map path");
        var package = LoadPackage(provider, mapPath);
        if (owner.ExportIndex < 0 || package is null)
            throw new InvalidOperationException("actor export index is out of range");
        var actor = package.GetExport(owner.ExportIndex)
                   ?? throw new InvalidOperationException("actor export is null");
        var pointers = new List<FPackageIndex?>();
        void Add(FPackageIndex? pointer)
        {
            if (pointer is not null && !pointer.IsNull) pointers.Add(pointer);
        }
        Add(actor.GetOrDefault<FPackageIndex?>("RootComponent"));
        Add(actor.GetOrDefault<FPackageIndex?>("SplineComponent"));
        foreach (var pointer in actor.GetOrDefault<FPackageIndex?[]>("InstanceComponents", Array.Empty<FPackageIndex?>())) Add(pointer);
        foreach (var pointer in actor.GetOrDefault<FPackageIndex?[]>("BlueprintCreatedComponents", Array.Empty<FPackageIndex?>())) Add(pointer);
        foreach (var pointer in actor.GetOrDefault<FPackageIndex?[]>("LandscapeComponents", Array.Empty<FPackageIndex?>())) Add(pointer);
        if (actor is AInstancedFoliageActor { FoliageInfos: { } foliages })
        {
            foreach (var foliage in foliages.Values)
                if (foliage.Implementation is FFoliageStaticMesh staticMesh)
                    Add(staticMesh.Component);
        }

        // Roads/guardrails are cooked spline mesh components owned by the landscape splines
        // component (a child of the landscape actor), not by the actor's InstanceComponents.
        foreach (var pointer in pointers.ToArray())
        {
            if (pointer is null || pointer.IsNull) continue;
            try
            {
                if (pointer.Load() is ULandscapeSplinesComponent splines)
                    foreach (var meshPointer in splines.GetOrDefault<FPackageIndex?[]>(
                                 "CookedForeignMeshComponents", Array.Empty<FPackageIndex?>()))
                        Add(meshPointer);
            }
            catch
            {
                // Unreadable splines component: the terrain part of the actor still renders.
            }
        }

        USceneComponent? rootScene = null;
        try
        {
            var rootPointer = actor.GetOrDefault<FPackageIndex?>("RootComponent");
            if (rootPointer is not null) rootScene = rootPointer.Load() as USceneComponent;
        }
        catch { }

        var nodes = new List<RenderSceneNode>();
        var generatedMeshes = new List<RenderMeshAsset>();
        var materialResolver = new LandscapeMaterialResolver(provider);
        var seen = new HashSet<int>();
        foreach (var pointer in pointers)
        {
            if (pointer is null || !seen.Add(pointer.Index)) continue;
            try
            {
                var component = pointer.Load();
                if (component is not USceneComponent scene) continue;
                if (scene.TryGetValue(out bool hidden, "bHiddenInGame", "bIsHidden") && hidden) continue;
                var local = ToRenderMatrix(GetActorRelativeTransform(scene, rootScene));
                if (scene is ULandscapeComponent landscape)
                {
                    var key = $"landscape:{mapPath}:{owner.ExportIndex}:{scene.Name}";
                    var part = MeshConversion.FromLandscapeComponent(key, landscape, out var layerPlan);
                    var material = materialResolver.Resolve(landscape, actor, layerPlan);
                    if (material is not null)
                    {
                        part.Materials[0] = material;
                        part.ApproxBytes += material.LayerTextures.Sum(t => t?.ApproxBytes ?? 0);
                    }
                    // One mesh per component: the node carries the component's own transform
                    // (translation in quad units + scale), exactly like the pre-merge path.
                    generatedMeshes.Add(part);
                    nodes.Add(new RenderSceneNode(key, local));
                }
                else if (scene is USplineMeshComponent splineMesh)
                {
                    var mesh = splineMesh.GetStaticMesh();
                    if (mesh is null || mesh.IsNull) continue;
                    // Spline segments are deformed per component (the base mesh alone would
                    // lose the spline direction), so they are generated meshes like terrain.
                    var key = $"spline:{mapPath}:{owner.ExportIndex}:{scene.Name}";
                    var part = MeshConversion.FromSplineMeshComponent(key, splineMesh);
                    generatedMeshes.Add(part);
                    nodes.Add(new RenderSceneNode(key, local));
                }
                else if (scene is UStaticMeshComponent staticMesh)
                {
                    var mesh = staticMesh.GetStaticMesh();
                    if (mesh is null || mesh.IsNull) continue;
                    if (staticMesh is UInstancedStaticMeshComponent instanced)
                    {
                        foreach (var instance in instanced.GetInstances().Take(5000))
                            nodes.Add(new RenderSceneNode(mesh.Name, local * ToRenderMatrix(instance.TransformData)));
                    }
                    else
                    {
                        nodes.Add(new RenderSceneNode(mesh.Name, local));
                    }
                }
            }
            catch
            {
                // One unsupported component must not discard the rest of the actor.
            }
        }

        return new RenderSceneAsset
        {
            Owner = owner,
            Nodes = nodes.ToArray(),
            GeneratedMeshes = generatedMeshes.ToArray(),
        };
    }

    private static FTransform GetActorRelativeTransform(USceneComponent component, USceneComponent? root)
    {
        if (root is not null && ReferenceEquals(component, root)) return FTransform.Identity;
        var result = component.GetRelativeTransform();
        var parent = component.GetAttachParent();
        var guard = 0;
        while (parent is not null && guard++ < 64 && !ReferenceEquals(parent, root))
        {
            // Deliberately result * parent, not the UE FTransform order parent * result:
            // the result is consumed as a row-vector OpenTK matrix (local * root in
            // MapViewport3D), where this order applies the component first and the
            // ancestor chain afterwards. Flipping it moved basalt_x5_y4 spline roads
            // from the tile (x -4.5..513, y 143..199, z -506..-11 m) to ~100 km extents.
            result = result * parent.GetRelativeTransform();
            parent = parent.GetAttachParent();
        }
        return result;
    }

    private static Matrix4 ToRenderMatrix(FTransform transform) =>
        ToRenderMatrix(transform.Translation.X, transform.Translation.Y, transform.Translation.Z,
            transform.Rotation.X, transform.Rotation.Y, transform.Rotation.Z, transform.Rotation.W,
            transform.Scale3D.X, transform.Scale3D.Y, transform.Scale3D.Z);

    private static Matrix4 ToRenderMatrix(float x, float y, float z,
        float qx, float qy, float qz, float qw, float sx, float sy, float sz)
    {
        var q = new Quaternion(qx, qz, -qy, qw);
        if (q.LengthSquared < 1e-8f) q = Quaternion.Identity;
        else q = Quaternion.Normalize(q);
        var scale = new OpenTK.Mathematics.Vector3(sx, sz, sy);
        var position = new OpenTK.Mathematics.Vector3(x * 0.01f, z * 0.01f, -y * 0.01f);
        return Matrix4.CreateScale(scale) * Matrix4.CreateFromQuaternion(q) * Matrix4.CreateTranslation(position);
    }

    private static UObject[] LoadExports(DefaultFileProvider provider, string path) =>
        LoadPackage(provider, path)?.GetExports()?.Where(e => e is not null).ToArray() ?? Array.Empty<UObject>();

    private static IPackage? LoadPackage(DefaultFileProvider provider, string path)
    {
        if (provider.Files.TryGetValue(path, out var gf) && gf is FPakEntry pe && Lz4Linked.NeedsLinkedDecode(pe))
        {
            var data = Lz4Linked.Decode(provider, pe);
            var ar = new FByteArchive(path, data, provider.Versions);
            return new Package(ar, null, null, null, provider, useLazySerialization: true);
        }
        return provider.LoadPackage(path);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _shutdown.Cancel();
        try { _queue.CompleteAdding(); } catch (ObjectDisposedException) { }

        var joined = !_worker.IsAlive || _worker.Join(TimeSpan.FromSeconds(5));
        if (!joined)
        {
            // Best effort: worker should observe cancellation/complete-adding and exit.
            AppLog.Warn("MeshAssetService.Dispose", new TimeoutException("worker did not stop within 5s"));
        }

        try { _queue.Dispose(); } catch { }
        try { _shutdown.Dispose(); } catch { }
        _cache.Clear();
        _lastAccess.Clear();
        _requested.Clear();
        _sceneCache.Clear();
        _sceneRequested.Clear();
    }
}
