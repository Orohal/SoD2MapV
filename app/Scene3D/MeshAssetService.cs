using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Pak.Objects;
using CUE4Parse.UE4.Readers;
using CUE4Parse_Conversion.Dto;
using CUE4Parse_Conversion.Options;
using CUE4Parse_Conversion.Textures;

namespace SoD2MapViewer;

/// <summary>
/// Serial background extraction of static meshes and basic materials. CUE4Parse provider
/// access is confined to one worker thread; GPU upload stays on the WinForms UI thread.
/// </summary>
public sealed class MeshAssetService : IDisposable
{
    private sealed record AssetRequest(string Path, string Key, int Generation);

    private readonly BlockingCollection<AssetRequest> _queue = new();
    private readonly ConcurrentDictionary<string, byte> _requested = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, RenderMeshAsset> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ExportOptions _options = new();
    private readonly object _stateLock = new();
    private readonly Thread _worker;
    private DefaultFileProvider? _provider;
    private int _generation;
    private long _cacheBytes;
    private bool _disposed;

    private const long MaxCacheBytes = 768L * 1024L * 1024L;

    public event Action<RenderMeshAsset>? AssetReady;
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

    public bool TryGetCached(string key, out RenderMeshAsset asset) =>
        _cache.TryGetValue(key, out asset!);

    public void Reset()
    {
        lock (_stateLock)
        {
            Interlocked.Increment(ref _generation);
            _requested.Clear();
            _cache.Clear();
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
            try { request = _queue.Take(); }
            catch (InvalidOperationException) { break; }
            if (_disposed || request.Generation != Volatile.Read(ref _generation)) continue;
            var provider = _provider;
            if (provider is null)
            {
                AssetFailed?.Invoke(request.Key, "CUE4Parse provider is not initialized");
                continue;
            }

            try
            {
                var asset = Extract(provider, request);
                if (_disposed || request.Generation != Volatile.Read(ref _generation)) continue;
                Publish(request, asset);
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
            var total = Interlocked.Add(ref _cacheBytes, asset.ApproxBytes);
            if (total <= MaxCacheBytes)
                _cache[asset.Key] = asset;
            else
                Interlocked.Add(ref _cacheBytes, -asset.ApproxBytes);
        }
        // The viewport checks the generation again on the UI thread. A Reset between
        // this event and BeginInvoke therefore cannot revive an old map asset.
        AssetReady?.Invoke(asset);
    }

    private RenderMeshAsset Extract(DefaultFileProvider provider, AssetRequest request)
    {
        var resolved = MeshViewer.ResolveAssetPath(provider, request.Path)
                      ?? throw new InvalidOperationException("asset not found");
        var exports = LoadExports(provider, resolved);
        var mesh = exports.OfType<UStaticMesh>().FirstOrDefault()
                   ?? throw new InvalidOperationException("no UStaticMesh export");

        using var dto = new StaticMeshDto(mesh, _options);
        var lod0 = dto.LODs.FirstOrDefault()
                   ?? throw new InvalidOperationException("mesh has no LOD data");
        if (lod0.Vertices.Length == 0 || lod0.Indices.Length == 0)
            throw new InvalidOperationException("mesh LOD0 is empty");

        var colors = lod0.VertexColors?.FirstOrDefault().Colors;
        var vertices = new RenderVertex[lod0.Vertices.Length];
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        for (var i = 0; i < vertices.Length; i++)
        {
            var v = lod0.Vertices[i];
            var position = ToRender(v.Position.X, v.Position.Y, v.Position.Z);
            var normal = Vector3.Normalize(ToRenderNormal(v.Normal.X, v.Normal.Y, v.Normal.Z));
            var tangent = new Vector4(
                ToRenderNormal(v.Tangent.X, v.Tangent.Y, v.Tangent.Z), v.Tangent.W);
            var color = colors is not null && i < colors.Length
                ? new Vector4(colors[i].R / 255f, colors[i].G / 255f, colors[i].B / 255f, colors[i].A / 255f)
                : Vector4.One;
            vertices[i] = new RenderVertex(position, normal, tangent, new Vector2(v.Uv.U, 1f - v.Uv.V), color);
            min = Vector3.Min(min, position);
            max = Vector3.Max(max, position);
        }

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
            Key = request.Key,
            Lods = lods,
            Materials = materials,
            BoundsMin = min,
            BoundsMax = max,
            ApproxBytes = bytes,
        };
    }

    private RenderMaterial[] ExtractMaterials(IReadOnlyList<MeshMaterialDto> slots)
    {
        var result = new RenderMaterial[slots.Count];
        for (var i = 0; i < slots.Count; i++)
        {
            var material = new RenderMaterial();
            try
            {
                var obj = slots[i].Material?.Load();
                if (obj is UMaterialInterface mi)
                {
                    var parameters = new CMaterialParams2();
                    mi.GetParams(parameters, EMaterialDepth.TopLayerOnly);
                    if (parameters.TryGetLinearColor(out var color, "BaseColor", "Base Color", "Color", "DiffuseColor"))
                        material.BaseColor = new Vector4(color.R, color.G, color.B, color.A);
                    material.TwoSided = mi is UMaterial { TwoSided: true };
                    if (parameters.TryGetTexture2d(out var texture))
                    {
                        var decoded = texture.Decode(1024);
                        material.BaseTexture = ConvertTexture(decoded);
                    }
                }
            }
            catch
            {
                // A material failure must not discard otherwise valid mesh geometry.
            }
            result[i] = material;
        }
        return result;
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

    private static Vector3 ToRender(float x, float y, float z) =>
        new(x * 0.01f, z * 0.01f, -y * 0.01f);

    private static Vector3 ToRenderNormal(float x, float y, float z) =>
        new(x, z, -y);

    private static UObject[] LoadExports(DefaultFileProvider provider, string path)
    {
        IPackage? pkg;
        if (provider.Files.TryGetValue(path, out var gf) && gf is FPakEntry pe && Lz4Linked.NeedsLinkedDecode(pe))
        {
            var data = Lz4Linked.Decode(provider, pe);
            var ar = new FByteArchive(path, data, provider.Versions);
            pkg = new Package(ar, null, null, null, provider, useLazySerialization: true);
        }
        else
        {
            pkg = provider.LoadPackage(path);
        }
        return pkg?.GetExports()?.Where(e => e is not null).ToArray() ?? Array.Empty<UObject>();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _queue.CompleteAdding();
        _worker.Join(TimeSpan.FromSeconds(2));
        _queue.Dispose();
        _cache.Clear();
        _requested.Clear();
    }
}
