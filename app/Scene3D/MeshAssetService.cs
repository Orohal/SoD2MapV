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
using CUE4Parse.UE4.Assets.Exports.Component.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Pak.Objects;
using CUE4Parse.UE4.Readers;
using CUE4Parse_Conversion.Dto;
using CUE4Parse_Conversion.Options;
using CUE4Parse_Conversion.Textures;
using OpenTK.Mathematics;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;
using Vector4 = System.Numerics.Vector4;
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
    private readonly ExportOptions _options = new();
    private readonly object _stateLock = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Thread _worker;
    private DefaultFileProvider? _provider;
    private int _generation;
    private long _cacheBytes;
    private volatile bool _disposed;

    private const long MaxCacheBytes = 768L * 1024L * 1024L;
    private const float SolidMinExtentM = 0.01f;
    private const float SolidMinLargestExtentM = 0.10f;
    private const float SolidMinVolumeM3 = 0.00002f;
    private const float SolidMaxLargestExtentM = 100f;
    private const float SolidMaxCenterOffsetM = 100f;
    private const int SolidMinTriangles = 12;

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

    public void RequestAsset(string meshPath)
    {
        if (_disposed || string.IsNullOrWhiteSpace(meshPath)) return;
        var key = meshPath.Trim();
        if (_cache.ContainsKey(key) || !_requested.TryAdd(key, 0)) return;
        _queue.Add(new AssetRequest(key, key, Volatile.Read(ref _generation)));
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

        using var dto = new StaticMeshDto(mesh, _options);
        return ConvertStaticMesh(request.Key, dto);
    }

    private RenderMeshAsset ConvertStaticMesh(string key, StaticMeshDto dto)
    {
        var lod0 = dto.LODs.FirstOrDefault()
                   ?? throw new InvalidOperationException("mesh has no LOD data");
        if (lod0.Vertices.Length == 0 || lod0.Indices.Length == 0)
            throw new InvalidOperationException("mesh LOD0 is empty");

        var vertices = new RenderVertex[lod0.Vertices.Length];
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        for (var i = 0; i < vertices.Length; i++)
        {
            var v = lod0.Vertices[i];
            if (!float.IsFinite(v.Position.X) || !float.IsFinite(v.Position.Y) || !float.IsFinite(v.Position.Z)
                || MathF.Abs(v.Position.X) > 1_000_000f || MathF.Abs(v.Position.Y) > 1_000_000f || MathF.Abs(v.Position.Z) > 1_000_000f)
                throw new InvalidOperationException("mesh vertex out of range");
            var position = ToRender(v.Position.X, v.Position.Y, v.Position.Z);
            var rawNormal = ToRenderNormal(v.Normal.X, v.Normal.Y, v.Normal.Z);
            var normal = rawNormal.LengthSquared() > 1e-8f
                ? Vector3.Normalize(rawNormal)
                : Vector3.UnitY;
            var tangent = new Vector4(ToRenderNormal(v.Tangent.X, v.Tangent.Y, v.Tangent.Z), v.Tangent.W);
            // Game vertex colours are often masks/tints and make the editor view unreadable.
            var color = Vector4.One;
            vertices[i] = new RenderVertex(position, normal, tangent, new Vector2(v.Uv.U, 1f - v.Uv.V), color);
            min = Vector3.Min(min, position);
            max = Vector3.Max(max, position);
        }

        if ((max - min).Length() > 200_000f)
            throw new InvalidOperationException("mesh bounds out of range");
        var meshCenter = (min + max) * 0.5f;
        var isSolid = IsSolidBounds(min, max)
                      && meshCenter.Length() <= SolidMaxCenterOffsetM
                      && lod0.Indices.Length / 3 >= SolidMinTriangles;
        var sections = lod0.Sections.Select(s => new RenderSection(s.FirstIndex, s.NumFaces * 3, s.MaterialIndex)).ToArray();
        var materials = ExtractMaterials(dto.Materials);
        var lods = new[] { new RenderMeshLod
        {
            Indices = lod0.Indices,
            Vertices = vertices,
            Sections = sections,
            ScreenSize = lod0.ScreenSize,
        } };
        var bytes = (long)vertices.Length * 64 + (long)lod0.Indices.Length * 4
                    + materials.Sum(m => (long)(m.BaseTexture?.Rgba.Length ?? 0));
        return new RenderMeshAsset
        {
            Key = key,
            Lods = lods,
            Materials = materials,
            BoundsMin = min,
            BoundsMax = max,
            IsSolid = isSolid,
            ApproxBytes = bytes,
        };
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

        USceneComponent? rootScene = null;
        try
        {
            var rootPointer = actor.GetOrDefault<FPackageIndex?>("RootComponent");
            if (rootPointer is not null) rootScene = rootPointer.Load() as USceneComponent;
        }
        catch { }

        var nodes = new List<RenderSceneNode>();
        RenderMeshAsset? generatedMesh = null;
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
                    using var dto = new LandscapeMeshDto(landscape, _options);
                    var key = $"landscape:{mapPath}:{owner.ExportIndex}:{scene.Name}";
                    generatedMesh = ConvertStaticMesh(key, dto);
                    foreach (var material in generatedMesh.Materials)
                    {
                        material.BaseColor = new Vector4(0.30f, 0.33f, 0.37f, 1f);
                        material.BaseTexture = null;
                    }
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
        return new RenderSceneAsset { Owner = owner, Nodes = nodes.ToArray(), GeneratedMesh = generatedMesh };
    }

    private static FTransform GetActorRelativeTransform(USceneComponent component, USceneComponent? root)
    {
        if (root is not null && ReferenceEquals(component, root)) return FTransform.Identity;
        var result = component.GetRelativeTransform();
        var parent = component.GetAttachParent();
        var guard = 0;
        while (parent is not null && guard++ < 64 && !ReferenceEquals(parent, root))
        {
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

    private RenderMaterial[] ExtractMaterials(IReadOnlyList<MeshMaterialDto> slots)
    {
        // Raw game materials are not editor-friendly: masks and packed parameters produce
        // extreme colours. Until a proper material approximation exists, use neutral geometry.
        return Enumerable.Range(0, slots.Count)
            .Select(_ => new RenderMaterial
            {
                BaseColor = new Vector4(0.60f, 0.64f, 0.70f, 1f),
                BaseTexture = null,
            })
            .ToArray();
    }

    private static RenderTextureAsset? ConvertTexture(CTexture? texture)
    {
        if (texture is null || texture.Width <= 0 || texture.Height <= 0) return null;
        var bgra = texture.PixelFormat is EPixelFormat.PF_B8G8R8A8 or EPixelFormat.PF_A8R8G8B8;
        var rgba = texture.PixelFormat == EPixelFormat.PF_R8G8B8A8 || bgra;
        if (!rgba || texture.Data.Length < texture.Width * texture.Height * 4) return null;

        var data = new byte[texture.Width * texture.Height * 4];
        for (var i = 0; i < data.Length; i += 4)
        {
            data[i + 0] = texture.Data[i + (bgra ? 2 : 0)];
            data[i + 1] = texture.Data[i + 1];
            data[i + 2] = texture.Data[i + (bgra ? 0 : 2)];
            data[i + 3] = texture.Data[i + 3];
        }
        return new RenderTextureAsset { Width = texture.Width, Height = texture.Height, Rgba = data };
    }

    private static bool IsSolidBounds(Vector3 min, Vector3 max)
    {
        var extent = max - min;
        if (!float.IsFinite(extent.X) || !float.IsFinite(extent.Y) || !float.IsFinite(extent.Z)) return false;
        var smallest = MathF.Min(extent.X, MathF.Min(extent.Y, extent.Z));
        var largest = MathF.Max(extent.X, MathF.Max(extent.Y, extent.Z));
        return smallest >= SolidMinExtentM
               && largest >= SolidMinLargestExtentM
               && largest <= SolidMaxLargestExtentM
               && extent.X * extent.Y * extent.Z >= SolidMinVolumeM3;
    }

    private static Vector3 ToRender(float x, float y, float z) =>
        new(x * 0.01f, z * 0.01f, -y * 0.01f);

    private static Vector3 ToRenderNormal(float x, float y, float z) =>
        new(x, z, -y);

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
