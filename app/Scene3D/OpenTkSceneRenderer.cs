using System;
using System.Collections.Generic;
using System.Linq;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace SoD2MapViewer;

public readonly record struct RenderMarker(Vector3 Position, Vector3 Color, float Size);

/// <summary>
/// Minimal OpenGL renderer for the 3D preview: grid, axes, fallback markers,
/// selection boxes, static meshes and basic lit/opaque materials.
/// </summary>
public sealed class OpenTkSceneRenderer : IDisposable
{
    private const string CubeVertex = """
        #version 330 core
        layout(location = 0) in vec3 aPosition;
        layout(location = 1) in vec3 aInstancePosition;
        layout(location = 2) in vec3 aInstanceColor;
        layout(location = 3) in float aInstanceSize;
        uniform mat4 uViewProjection;
        uniform float uMarkerScale;
        out vec3 vColor;
        void main()
        {
            vec3 p = aPosition * (aInstanceSize * uMarkerScale) + aInstancePosition;
            vColor = aInstanceColor;
            gl_Position = vec4(p, 1.0) * uViewProjection;
        }
        """;

    private const string CubeFragment = """
        #version 330 core
        in vec3 vColor;
        layout(location = 0) out vec4 fragColor;
        void main() { fragColor = vec4(vColor, 1.0); }
        """;

    private const string LineVertex = """
        #version 330 core
        layout(location = 0) in vec3 aPosition;
        layout(location = 1) in vec3 aColor;
        uniform mat4 uViewProjection;
        out vec3 vColor;
        void main()
        {
            vColor = aColor;
            gl_Position = vec4(aPosition, 1.0) * uViewProjection;
        }
        """;

    private const string LineFragment = """
        #version 330 core
        in vec3 vColor;
        layout(location = 0) out vec4 fragColor;
        void main() { fragColor = vec4(vColor, 1.0); }
        """;

    private const string MeshVertex = """
        #version 330 core
        layout(location = 0) in vec3 aPosition;
        layout(location = 1) in vec3 aNormal;
        layout(location = 2) in vec2 aUv;
        layout(location = 3) in vec4 aColor;
        layout(location = 4) in vec4 aTangent;
        layout(location = 5) in mat4 aModel;
        layout(location = 9) in vec3 aTint;
        layout(location = 10) in float aSelected;
        layout(location = 12) in vec4 aWeights;
        uniform mat4 uViewProjection;
        out vec3 vNormal;
        out vec2 vUv;
        out vec4 vColor;
        out vec3 vTint;
        out float vSelected;
        out vec4 vWeights;
        out vec3 vWorldPos;
        void main()
        {
            vec4 world = vec4(aPosition, 1.0) * aModel;
            gl_Position = world * uViewProjection;
            mat3 m = mat3(aModel);
            float det = determinant(m);
            mat3 normalMatrix = (abs(det) < 1e-6) ? mat3(1.0) : transpose(inverse(m));
            vec3 n = normalMatrix * aNormal;
            vNormal = (length(n) > 1e-6) ? normalize(n) : vec3(0.0, 1.0, 0.0);
            vUv = aUv;
            vColor = aColor;
            vTint = aTint;
            vSelected = aSelected;
            vWeights = aWeights;
            vWorldPos = world.xyz;
        }
        """;

    private const string MeshFragment = """
        #version 330 core
        in vec3 vNormal;
        in vec2 vUv;
        in vec4 vColor;
        in vec3 vTint;
        in float vSelected;
        in vec4 vWeights;
        in vec3 vWorldPos;
        uniform sampler2D uBaseTexture;
        uniform bool uHasTexture;
        uniform vec4 uBaseColor;
        uniform bool uLayerBlend;
        uniform sampler2D uLayer0;
        uniform sampler2D uLayer1;
        uniform sampler2D uLayer2;
        uniform sampler2D uLayer3;
        uniform float uLayerUvScale;
        uniform vec3 uSunDir;
        uniform vec3 uSunColor;
        uniform vec3 uSkyColor;
        uniform vec3 uGroundColor;
        uniform float uExposure;
        layout(location = 0) out vec4 fragColor;
        void main()
        {
            vec3 albedo;
            if (uLayerBlend)
            {
                // Terrain layers tile in world XZ; weights come from the landscape weightmaps.
                vec2 uv = vWorldPos.xz * uLayerUvScale;
                vec4 w = vWeights;
                float inv = 1.0 / max(w.x + w.y + w.z + w.w, 1e-4);
                vec3 blended = texture(uLayer0, uv).rgb * w.x
                             + texture(uLayer1, uv).rgb * w.y
                             + texture(uLayer2, uv).rgb * w.z
                             + texture(uLayer3, uv).rgb * w.w;
                albedo = blended * inv;
            }
            else
            {
                vec4 texel = uHasTexture ? texture(uBaseTexture, vUv) : vec4(1.0);
                albedo = (uBaseColor * texel * vColor).rgb;
            }
            vec3 n = normalize(vNormal);
            vec3 hemisphere = mix(uGroundColor, uSkyColor, 0.5 + 0.5 * n.y);
            float sun = max(dot(n, -uSunDir), 0.0);
            vec3 light = hemisphere + uSunColor * sun;
            vec3 color = albedo * light * uExposure * vTint;
            color = mix(color, vec3(1.0, 0.78, 0.47), vSelected * 0.38);
            // Manual gamma: the default framebuffer is not sRGB, so do not enable
            // FramebufferSrgb (that would apply the conversion twice).
            color = pow(max(color, vec3(0.0)), vec3(1.0 / 2.2));
            fragColor = vec4(color, 1.0);
        }
        """;

    private const string PickVertex = """
        #version 330 core
        layout(location = 0) in vec3 aPosition;
        layout(location = 5) in mat4 aModel;
        layout(location = 11) in float aPickId;
        uniform mat4 uViewProjection;
        flat out vec4 vPickColor;
        void main()
        {
            gl_Position = (vec4(aPosition, 1.0) * aModel) * uViewProjection;
            uint id = uint(aPickId + 0.5);
            vPickColor = vec4(id & 255u, (id >> 8u) & 255u, (id >> 16u) & 255u, 255u) / 255.0;
        }
        """;

    private const string PickFragment = """
        #version 330 core
        flat in vec4 vPickColor;
        layout(location = 0) out vec4 fragColor;
        void main() { fragColor = vPickColor; }
        """;

    private sealed class GpuMeshAsset : IDisposable
    {
        public OpenTkSceneRenderer Owner = null!;
        public int Vao;
        public int Vbo;
        public int Ebo;
        public int InstanceVbo;
        public int[] Textures = Array.Empty<int>();
        /// <summary>Four layer texture ids per material (landscape blend).</summary>
        public int[][] LayerTextures = Array.Empty<int[]>();
        /// <summary>Texture cache keys acquired by this asset (released on dispose).</summary>
        public string[] TextureKeys = Array.Empty<string>();
        public RenderMeshLod Lod = null!;
        public RenderMaterial[] Materials = Array.Empty<RenderMaterial>();
        public Vector3 BoundsMin;
        public Vector3 BoundsMax;
        public long ApproxGpuBytes;

        public void Dispose()
        {
            GL.DeleteBuffer(Vbo);
            GL.DeleteBuffer(Ebo);
            GL.DeleteBuffer(InstanceVbo);
            GL.DeleteVertexArray(Vao);
            Owner?.ReleaseTextures(TextureKeys);
            TextureKeys = Array.Empty<string>();
        }
    }

    private int _cubeProgram;
    private int _lineProgram;
    private int _meshProgram;
    private int _pickProgram;
    private int _pickFbo;
    private int _pickTexture;
    private int _pickDepth;
    private int _pickWidth;
    private int _pickHeight;
    private int _cubeVao;
    private int _cubeVbo;
    private int _instanceVbo;
    private int _lineVao;
    private int _lineVbo;
    private int _cubeVpLocation = -1;
    private int _cubeMarkerScaleLocation = -1;
    private int _lineVpLocation = -1;
    private int _meshVpLocation = -1;
    private int _pickVpLocation = -1;
    private int _meshBaseColorLocation = -1;
    private int _meshHasTextureLocation = -1;
    private int _meshBaseTextureLocation = -1;
    private int _meshLayerBlendLocation = -1;
    private readonly int[] _meshLayerLocations = { -1, -1, -1, -1 };
    private int _meshLayerUvScaleLocation = -1;
    private int _meshSunDirLocation = -1;
    private int _meshSunColorLocation = -1;
    private int _meshSkyColorLocation = -1;
    private int _meshGroundColorLocation = -1;
    private int _meshExposureLocation = -1;
    private int _whiteTexture;
    private readonly Dictionary<string, (int Id, int Refs)> _textureCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, GpuMeshAsset> _assets = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _assetOrder = new();
    private long _gpuBytes;
    private bool _initialized;
    private const long MaxGpuBytes = 768L * 1024L * 1024L;

    // Daylight defaults for the 3D preview (all meshes share them).
    private static readonly Vector3 SunDir = Vector3.Normalize(new Vector3(-0.35f, -0.85f, -0.40f));
    private static readonly Vector3 SunColor = new Vector3(1.0f, 0.94f, 0.82f) * 1.1f;
    private static readonly Vector3 SkyColor = new(0.42f, 0.55f, 0.75f);
    private static readonly Vector3 GroundColor = new(0.22f, 0.20f, 0.16f);
    private const float Exposure = 1.0f;
    // Landscape layer textures repeat every 8 m of world space: a 64² preview texture then
    // covers ~12.5 cm per texel, which reads well at typical 3D camera distances.
    private const float LandscapeUvScale = 1f / 8f;

    public event Action<string>? AssetEvicted;
    public int VisibleInstanceCount { get; private set; }
    public int CulledInstanceCount { get; private set; }

    public void Initialize()
    {
        if (_initialized) return;
        _cubeProgram = CreateProgram(CubeVertex, CubeFragment);
        _lineProgram = CreateProgram(LineVertex, LineFragment);
        _meshProgram = CreateProgram(MeshVertex, MeshFragment);
        _pickProgram = CreateProgram(PickVertex, PickFragment);
        _cubeVpLocation = GL.GetUniformLocation(_cubeProgram, "uViewProjection");
        _cubeMarkerScaleLocation = GL.GetUniformLocation(_cubeProgram, "uMarkerScale");
        _lineVpLocation = GL.GetUniformLocation(_lineProgram, "uViewProjection");
        _meshVpLocation = GL.GetUniformLocation(_meshProgram, "uViewProjection");
        _pickVpLocation = GL.GetUniformLocation(_pickProgram, "uViewProjection");
        _meshBaseColorLocation = GL.GetUniformLocation(_meshProgram, "uBaseColor");
        _meshHasTextureLocation = GL.GetUniformLocation(_meshProgram, "uHasTexture");
        _meshBaseTextureLocation = GL.GetUniformLocation(_meshProgram, "uBaseTexture");
        _meshLayerBlendLocation = GL.GetUniformLocation(_meshProgram, "uLayerBlend");
        for (var i = 0; i < _meshLayerLocations.Length; i++)
            _meshLayerLocations[i] = GL.GetUniformLocation(_meshProgram, $"uLayer{i}");
        _meshLayerUvScaleLocation = GL.GetUniformLocation(_meshProgram, "uLayerUvScale");
        _meshSunDirLocation = GL.GetUniformLocation(_meshProgram, "uSunDir");
        _meshSunColorLocation = GL.GetUniformLocation(_meshProgram, "uSunColor");
        _meshSkyColorLocation = GL.GetUniformLocation(_meshProgram, "uSkyColor");
        _meshGroundColorLocation = GL.GetUniformLocation(_meshProgram, "uGroundColor");
        _meshExposureLocation = GL.GetUniformLocation(_meshProgram, "uExposure");

        _whiteTexture = CreateWhiteTexture();

        var cube = BuildCube();
        _cubeVao = GL.GenVertexArray();
        GL.BindVertexArray(_cubeVao);
        _cubeVbo = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.ArrayBuffer, _cubeVbo);
        GL.BufferData(BufferTarget.ArrayBuffer, cube.Length * sizeof(float), cube, BufferUsageHint.StaticDraw);
        GL.EnableVertexAttribArray(0);
        GL.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, 0, 0);

        _instanceVbo = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.ArrayBuffer, _instanceVbo);
        const int markerStride = 7 * sizeof(float);
        GL.EnableVertexAttribArray(1);
        GL.VertexAttribPointer(1, 3, VertexAttribPointerType.Float, false, markerStride, 0);
        GL.VertexAttribDivisor(1, 1);
        GL.EnableVertexAttribArray(2);
        GL.VertexAttribPointer(2, 3, VertexAttribPointerType.Float, false, markerStride, 3 * sizeof(float));
        GL.VertexAttribDivisor(2, 1);
        GL.EnableVertexAttribArray(3);
        GL.VertexAttribPointer(3, 1, VertexAttribPointerType.Float, false, markerStride, 6 * sizeof(float));
        GL.VertexAttribDivisor(3, 1);

        _lineVao = GL.GenVertexArray();
        GL.BindVertexArray(_lineVao);
        _lineVbo = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.ArrayBuffer, _lineVbo);
        const int lineStride = 6 * sizeof(float);
        GL.EnableVertexAttribArray(0);
        GL.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, lineStride, 0);
        GL.EnableVertexAttribArray(1);
        GL.VertexAttribPointer(1, 3, VertexAttribPointerType.Float, false, lineStride, 3 * sizeof(float));

        GL.BindVertexArray(0);
        GL.BindBuffer(BufferTarget.ArrayBuffer, 0);

        _pickFbo = GL.GenFramebuffer();
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _pickFbo);
        _pickTexture = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, _pickTexture);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        _pickDepth = GL.GenRenderbuffer();
        GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, _pickDepth);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        GL.BindTexture(TextureTarget.Texture2D, 0);
        GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, 0);
        _initialized = true;
    }

    public bool HasAsset(string key) => _assets.ContainsKey(key);

    public bool TryGetWorldBounds(string key, Matrix4 model, out Vector3 min, out Vector3 max)
    {
        min = new Vector3(float.MaxValue);
        max = new Vector3(float.MinValue);
        if (!_assets.TryGetValue(key, out var asset)) return false;
        for (var i = 0; i < 8; i++)
        {
            var corner = new Vector3(
                (i & 1) == 0 ? asset.BoundsMin.X : asset.BoundsMax.X,
                (i & 2) == 0 ? asset.BoundsMin.Y : asset.BoundsMax.Y,
                (i & 4) == 0 ? asset.BoundsMin.Z : asset.BoundsMax.Z);
            var world = TransformPoint(corner, model);
            if (!float.IsFinite(world.X) || !float.IsFinite(world.Y) || !float.IsFinite(world.Z))
                return false;
            min = Vector3.ComponentMin(min, world);
            max = Vector3.ComponentMax(max, world);
        }
        return float.IsFinite(min.X) && float.IsFinite(max.X);
    }

    public void UploadAsset(RenderMeshAsset asset)
    {
        if (!_initialized) return;
        if (_assets.Remove(asset.Key, out var old))
        {
            // Accounting first: a throwing Dispose must not leave the old asset counted
            // while it is already gone from the dictionary.
            _assetOrder.Remove(asset.Key);
            _gpuBytes -= old.ApproxGpuBytes;
            old.Dispose();
        }
        GpuMeshAsset? gpu = null;
        var acquiredTextures = new List<string>();
        var committed = false;
        try
        {
        var lod = asset.Lods.FirstOrDefault() ?? throw new InvalidOperationException("mesh has no LOD");
        var vertices = BuildVertexData(lod.Vertices);
        gpu = new GpuMeshAsset
        {
            Owner = this,
            Lod = lod,
            Materials = asset.Materials,
            BoundsMin = new Vector3(asset.BoundsMin.X, asset.BoundsMin.Y, asset.BoundsMin.Z),
            BoundsMax = new Vector3(asset.BoundsMax.X, asset.BoundsMax.Y, asset.BoundsMax.Z),
            ApproxGpuBytes = asset.ApproxBytes,
        };
        gpu.Textures = asset.Materials.Select(m => AcquireTexture(m.BaseTexture, acquiredTextures)).ToArray();
        gpu.LayerTextures = asset.Materials.Select(m =>
        {
            var layers = new int[LandscapeLayerPlanner.MaxLayers];
            for (var i = 0; i < layers.Length; i++)
                layers[i] = m.LayerTextures is not null && i < m.LayerTextures.Length
                    ? AcquireTexture(m.LayerTextures[i], acquiredTextures)
                    : 0;
            return layers;
        }).ToArray();
        // Ownership of the acquired cache entries passes to the GPU asset.
        gpu.TextureKeys = acquiredTextures.ToArray();
        acquiredTextures.Clear();

        gpu.Vao = GL.GenVertexArray();
        GL.BindVertexArray(gpu.Vao);

        gpu.Vbo = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.ArrayBuffer, gpu.Vbo);
        GL.BufferData(BufferTarget.ArrayBuffer, vertices.Length * sizeof(float), vertices, BufferUsageHint.StaticDraw);
        const int vertexStride = 20 * sizeof(float);
        GL.EnableVertexAttribArray(0);
        GL.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, vertexStride, 0);
        GL.EnableVertexAttribArray(1);
        GL.VertexAttribPointer(1, 3, VertexAttribPointerType.Float, false, vertexStride, 3 * sizeof(float));
        GL.EnableVertexAttribArray(2);
        GL.VertexAttribPointer(2, 2, VertexAttribPointerType.Float, false, vertexStride, 6 * sizeof(float));
        GL.EnableVertexAttribArray(3);
        GL.VertexAttribPointer(3, 4, VertexAttribPointerType.Float, false, vertexStride, 8 * sizeof(float));
        GL.EnableVertexAttribArray(4);
        GL.VertexAttribPointer(4, 4, VertexAttribPointerType.Float, false, vertexStride, 12 * sizeof(float));
        GL.EnableVertexAttribArray(12);
        GL.VertexAttribPointer(12, 4, VertexAttribPointerType.Float, false, vertexStride, 16 * sizeof(float));

        gpu.Ebo = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.ElementArrayBuffer, gpu.Ebo);
        GL.BufferData(BufferTarget.ElementArrayBuffer, lod.Indices.Length * sizeof(uint), lod.Indices, BufferUsageHint.StaticDraw);

        gpu.InstanceVbo = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.ArrayBuffer, gpu.InstanceVbo);
        const int instanceStride = 21 * sizeof(float);
        for (var location = 5; location <= 8; location++)
        {
            GL.EnableVertexAttribArray(location);
            GL.VertexAttribPointer(location, 4, VertexAttribPointerType.Float, false, instanceStride, (location - 5) * 4 * sizeof(float));
            GL.VertexAttribDivisor(location, 1);
        }
        GL.EnableVertexAttribArray(9);
        GL.VertexAttribPointer(9, 3, VertexAttribPointerType.Float, false, instanceStride, 16 * sizeof(float));
        GL.VertexAttribDivisor(9, 1);
        GL.EnableVertexAttribArray(10);
        GL.VertexAttribPointer(10, 1, VertexAttribPointerType.Float, false, instanceStride, 19 * sizeof(float));
        GL.VertexAttribDivisor(10, 1);
        GL.EnableVertexAttribArray(11);
        GL.VertexAttribPointer(11, 1, VertexAttribPointerType.Float, false, instanceStride, 20 * sizeof(float));
        GL.VertexAttribDivisor(11, 1);

        GL.BindVertexArray(0);
        GL.BindBuffer(BufferTarget.ArrayBuffer, 0);
        GL.BindBuffer(BufferTarget.ElementArrayBuffer, 0);

        while (_gpuBytes + gpu.ApproxGpuBytes > MaxGpuBytes && _assetOrder.Count > 0)
        {
            var oldest = _assetOrder[0];
            _assetOrder.RemoveAt(0);
            if (!_assets.Remove(oldest, out var evicted)) continue;
            _gpuBytes -= evicted.ApproxGpuBytes;
            evicted.Dispose();
            AssetEvicted?.Invoke(oldest);
        }
        _assets[asset.Key] = gpu;
        _assetOrder.Add(asset.Key);
        _gpuBytes += gpu.ApproxGpuBytes;
        committed = true;
        }
        catch
        {
            // The previous asset was already removed above; clean up the partial upload
            // so the caller's RemoveAsset(key) fallback cannot leak these GL objects.
            ReleaseTextures(acquiredTextures);
            // If the failure happened after the dictionary insert but before the byte
            // accounting completed, the asset must not stay registered: the caller's
            // RemoveAsset(key) would otherwise dispose it twice and subtract uncounted bytes.
            if (!committed && gpu is not null
                && _assets.TryGetValue(asset.Key, out var partial)
                && ReferenceEquals(partial, gpu))
            {
                _assets.Remove(asset.Key);
                _assetOrder.Remove(asset.Key);
            }
            gpu?.Dispose();
            throw;
        }
    }

    private int AcquireTexture(RenderTextureAsset? texture, List<string> acquired)
    {
        if (texture is null || texture.Rgba.Length == 0) return 0;
        var key = string.IsNullOrEmpty(texture.Key)
            ? $"{texture.Width}x{texture.Height}:{texture.Rgba.Length}"
            : texture.Key;
        if (_textureCache.TryGetValue(key, out var entry))
        {
            _textureCache[key] = (entry.Id, entry.Refs + 1);
            acquired.Add(key);
            return entry.Id;
        }
        var id = UploadTexture(texture);
        if (id == 0) return 0;
        _textureCache[key] = (id, 1);
        acquired.Add(key);
        return id;
    }

    private void ReleaseTextures(IReadOnlyList<string>? keys)
    {
        if (keys is null) return;
        foreach (var key in keys)
        {
            if (!_textureCache.TryGetValue(key, out var entry)) continue;
            if (entry.Refs <= 1)
            {
                _textureCache.Remove(key);
                GL.DeleteTexture(entry.Id);
            }
            else
            {
                _textureCache[key] = (entry.Id, entry.Refs - 1);
            }
        }
    }

    public void RemoveAsset(string key)
    {
        if (!_initialized || !_assets.Remove(key, out var asset)) return;
        asset.Dispose();
        _assetOrder.Remove(key);
        _gpuBytes -= asset.ApproxGpuBytes;
    }

    public void ClearAssets()
    {
        if (!_initialized) return;
        foreach (var asset in _assets.Values) asset.Dispose();
        _assets.Clear();
        _assetOrder.Clear();
        _gpuBytes = 0;
        // Anything still referenced after disposing all assets is stale.
        foreach (var entry in _textureCache.Values) GL.DeleteTexture(entry.Id);
        _textureCache.Clear();
    }

    public void Render(SceneCamera camera, IReadOnlyList<RenderMarker> fallbackMarkers,
                       IReadOnlyList<RenderMarker> selectedMarkers,
                       IReadOnlyList<RenderMarker> playerMarkers,
                       IReadOnlyList<MeshRenderInstance> instances,
                       Vector3 gridCenter, float gridY,
                       Vector3 gizmoOrigin, GizmoMode gizmoMode, int width, int height)
    {
        if (!_initialized) return;
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        var vp = camera.ViewProjection(width / (float)height);
        VisibleInstanceCount = 0;
        CulledInstanceCount = 0;

        GL.Viewport(0, 0, width, height);
        GL.ClearColor(0.52f, 0.62f, 0.78f, 1f); // daylight sky
        GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
        GL.Enable(EnableCap.DepthTest);
        GL.Disable(EnableCap.CullFace);

        // Smaller camera distance => larger marker scale, so zooming in visibly enlarges objects.
        var markerScale = Math.Clamp(12f - camera.Distance * 0.004f, 1f, 12f);
        var lines = new List<float>(2048 * 6);
        AppendGrid(lines, gridCenter, gridY, camera.Distance);
        AppendSelectionBoxes(lines, selectedMarkers, markerScale);
        TransformGizmo.Append(lines, gizmoOrigin, gizmoMode);
        if (lines.Count > 0)
        {
            GL.UseProgram(_lineProgram);
            GL.UniformMatrix4(_lineVpLocation, true, ref vp);
            GL.BindVertexArray(_lineVao);
            GL.BindBuffer(BufferTarget.ArrayBuffer, _lineVbo);
            GL.BufferData(BufferTarget.ArrayBuffer, lines.Count * sizeof(float), lines.ToArray(), BufferUsageHint.DynamicDraw);
            GL.DrawArrays(PrimitiveType.Lines, 0, lines.Count / 6);
        }

        foreach (var group in instances.GroupBy(i => i.AssetKey, StringComparer.OrdinalIgnoreCase))
        {
            if (!_assets.TryGetValue(group.Key, out var asset)) continue;
            var visible = group.Where(i => IsVisible(i, asset, vp)).ToList();
            CulledInstanceCount += group.Count() - visible.Count;
            VisibleInstanceCount += visible.Count;
            if (visible.Count == 0) continue;
            var data = BuildInstanceData(visible);
            GL.UseProgram(_meshProgram);
            GL.UniformMatrix4(_meshVpLocation, true, ref vp);
            GL.Uniform3(_meshSunDirLocation, SunDir);
            GL.Uniform3(_meshSunColorLocation, SunColor);
            GL.Uniform3(_meshSkyColorLocation, SkyColor);
            GL.Uniform3(_meshGroundColorLocation, GroundColor);
            GL.Uniform1(_meshExposureLocation, Exposure);
            GL.Uniform1(_meshLayerUvScaleLocation, LandscapeUvScale);
            GL.Uniform1(_meshBaseTextureLocation, 0);
            for (var i = 0; i < _meshLayerLocations.Length; i++)
                GL.Uniform1(_meshLayerLocations[i], i);
            GL.BindVertexArray(asset.Vao);
            GL.BindBuffer(BufferTarget.ArrayBuffer, asset.InstanceVbo);
            GL.BufferData(BufferTarget.ArrayBuffer, data.Length * sizeof(float), data, BufferUsageHint.DynamicDraw);

            foreach (var section in asset.Lod.Sections)
            {
                if (section.IndexCount <= 0 || section.FirstIndex < 0) continue;
                var index = section.MaterialIndex >= 0 && section.MaterialIndex < asset.Materials.Length
                    ? section.MaterialIndex : -1;
                var material = index >= 0 ? asset.Materials[index] : null;
                var color = material?.BaseColor ?? new System.Numerics.Vector4(0.75f, 0.75f, 0.75f, 1f);
                GL.Uniform4(_meshBaseColorLocation, color.X, color.Y, color.Z, color.W);
                var layerBlend = material?.LayerBlend == true;
                GL.Uniform1(_meshLayerBlendLocation, layerBlend ? 1 : 0);
                if (layerBlend)
                {
                    var layers = index >= 0 && index < asset.LayerTextures.Length
                        ? asset.LayerTextures[index] : Array.Empty<int>();
                    for (var i = 0; i < _meshLayerLocations.Length; i++)
                    {
                        GL.ActiveTexture(TextureUnit.Texture0 + i);
                        var layerTexture = i < layers.Length ? layers[i] : 0;
                        GL.BindTexture(TextureTarget.Texture2D, layerTexture != 0 ? layerTexture : _whiteTexture);
                    }
                }
                else
                {
                    GL.ActiveTexture(TextureUnit.Texture0);
                    var texture = index >= 0 && index < asset.Textures.Length ? asset.Textures[index] : 0;
                    if (texture != 0) GL.BindTexture(TextureTarget.Texture2D, texture);
                    GL.Uniform1(_meshHasTextureLocation, texture != 0 ? 1 : 0);
                }
                GL.DrawElementsInstanced(PrimitiveType.Triangles, section.IndexCount,
                    DrawElementsType.UnsignedInt, new IntPtr(section.FirstIndex * sizeof(uint)), visible.Count);
            }
            GL.ActiveTexture(TextureUnit.Texture0);
        }

        void DrawMarkers(IReadOnlyList<RenderMarker> list)
        {
            if (list.Count == 0) return;
            var markers = new float[list.Count * 7];
            for (var i = 0; i < list.Count; i++)
            {
                var m = list[i];
                var o = i * 7;
                markers[o + 0] = m.Position.X;
                markers[o + 1] = m.Position.Y;
                markers[o + 2] = m.Position.Z;
                markers[o + 3] = m.Color.X;
                markers[o + 4] = m.Color.Y;
                markers[o + 5] = m.Color.Z;
                markers[o + 6] = m.Size;
            }
            GL.UseProgram(_cubeProgram);
            GL.UniformMatrix4(_cubeVpLocation, true, ref vp);
            GL.Uniform1(_cubeMarkerScaleLocation, markerScale);
            GL.BindVertexArray(_cubeVao);
            GL.BindBuffer(BufferTarget.ArrayBuffer, _instanceVbo);
            GL.BufferData(BufferTarget.ArrayBuffer, markers.Length * sizeof(float), markers, BufferUsageHint.DynamicDraw);
            GL.DrawArraysInstanced(PrimitiveType.Triangles, 0, 36, list.Count);
        }

        DrawMarkers(fallbackMarkers);

        // Player marker is a thin line symbol (ground ring + pin + diamond), drawn last
        // without depth testing so it stays visible without occluding the scene like a cube.
        if (playerMarkers.Count > 0)
        {
            var playerLines = new List<float>(playerMarkers.Count * 64 * 6);
            var radius = Math.Clamp(camera.Distance * 0.012f, 0.7f, 3f);
            foreach (var m in playerMarkers)
                AppendPlayerMarker(playerLines, m, radius);
            GL.Disable(EnableCap.DepthTest);
            DrawLines(playerLines, vp);
            GL.Enable(EnableCap.DepthTest);
        }

        GL.BindVertexArray(0);
        GL.BindBuffer(BufferTarget.ArrayBuffer, 0);
        GL.BindBuffer(BufferTarget.ElementArrayBuffer, 0);
        GL.BindTexture(TextureTarget.Texture2D, 0);
    }

    public int Pick(SceneCamera camera, IReadOnlyList<MeshRenderInstance> instances,
                    int x, int y, int width, int height)
    {
        if (!_initialized) return 0;
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        EnsurePickTarget(width, height);
        var vp = camera.ViewProjection(width / (float)height);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _pickFbo);
        GL.DrawBuffer(DrawBufferMode.ColorAttachment0);
        GL.ReadBuffer(ReadBufferMode.ColorAttachment0);
        GL.Viewport(0, 0, width, height);
        GL.ClearColor(0f, 0f, 0f, 1f);
        GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
        GL.Enable(EnableCap.DepthTest);
        GL.Disable(EnableCap.CullFace);
        GL.Disable(EnableCap.Blend);
        GL.UseProgram(_pickProgram);
        GL.UniformMatrix4(_pickVpLocation, true, ref vp);

        foreach (var group in instances.GroupBy(i => i.AssetKey, StringComparer.OrdinalIgnoreCase))
        {
            if (!_assets.TryGetValue(group.Key, out var asset)) continue;
            var visible = group.Where(i => IsVisible(i, asset, vp)).ToList();
            if (visible.Count == 0) continue;
            var data = BuildInstanceData(visible);
            GL.BindVertexArray(asset.Vao);
            GL.BindBuffer(BufferTarget.ArrayBuffer, asset.InstanceVbo);
            GL.BufferData(BufferTarget.ArrayBuffer, data.Length * sizeof(float), data, BufferUsageHint.DynamicDraw);
            foreach (var section in asset.Lod.Sections)
            {
                if (section.IndexCount <= 0 || section.FirstIndex < 0) continue;
                GL.DrawElementsInstanced(PrimitiveType.Triangles, section.IndexCount,
                    DrawElementsType.UnsignedInt, new IntPtr(section.FirstIndex * sizeof(uint)), visible.Count);
            }
        }

        var pixel = new byte[4];
        GL.ReadPixels(Math.Clamp(x, 0, width - 1), height - 1 - Math.Clamp(y, 0, height - 1),
            1, 1, PixelFormat.Rgba, PixelType.UnsignedByte, pixel);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        // Pick IDs are 1-based (0 = background); decode must not shift them.
        return PickIdCodec.Decode(pixel[0], pixel[1], pixel[2]);
    }

    private void EnsurePickTarget(int width, int height)
    {
        if (_pickWidth == width && _pickHeight == height && _pickTexture != 0 && _pickDepth != 0) return;
        if (_pickTexture != 0) GL.DeleteTexture(_pickTexture);
        if (_pickDepth != 0) GL.DeleteRenderbuffer(_pickDepth);
        _pickWidth = width;
        _pickHeight = height;

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _pickFbo);
        _pickTexture = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, _pickTexture);
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba8,
            width, height, 0, PixelFormat.Rgba, PixelType.UnsignedByte, IntPtr.Zero);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0,
            TextureTarget.Texture2D, _pickTexture, 0);

        _pickDepth = GL.GenRenderbuffer();
        GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, _pickDepth);
        GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer, RenderbufferStorage.DepthComponent24, width, height);
        GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment,
            RenderbufferTarget.Renderbuffer, _pickDepth);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        GL.BindTexture(TextureTarget.Texture2D, 0);
        GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, 0);
    }

    public void Dispose()
    {
        // Clean up whatever was created, even when Initialize() failed halfway through.
        ClearAssets();
        if (_cubeVbo != 0) GL.DeleteBuffer(_cubeVbo);
        if (_instanceVbo != 0) GL.DeleteBuffer(_instanceVbo);
        if (_lineVbo != 0) GL.DeleteBuffer(_lineVbo);
        if (_cubeVao != 0) GL.DeleteVertexArray(_cubeVao);
        if (_lineVao != 0) GL.DeleteVertexArray(_lineVao);
        if (_cubeProgram != 0) GL.DeleteProgram(_cubeProgram);
        if (_lineProgram != 0) GL.DeleteProgram(_lineProgram);
        if (_meshProgram != 0) GL.DeleteProgram(_meshProgram);
        if (_pickProgram != 0) GL.DeleteProgram(_pickProgram);
        if (_pickTexture != 0) GL.DeleteTexture(_pickTexture);
        if (_pickDepth != 0) GL.DeleteRenderbuffer(_pickDepth);
        if (_pickFbo != 0) GL.DeleteFramebuffer(_pickFbo);
        if (_whiteTexture != 0) GL.DeleteTexture(_whiteTexture);
        _cubeVbo = _instanceVbo = _lineVbo = 0;
        _cubeVao = _lineVao = 0;
        _cubeProgram = _lineProgram = _meshProgram = _pickProgram = 0;
        _pickTexture = _pickDepth = _pickFbo = 0;
        _whiteTexture = 0;
        _initialized = false;
    }

    private static bool IsVisible(MeshRenderInstance instance, GpuMeshAsset asset, Matrix4 vp)
    {
        var localCenter = (asset.BoundsMin + asset.BoundsMax) * 0.5f;
        var radius = (asset.BoundsMax - asset.BoundsMin).Length * 0.5f;
        var m = instance.Model;
        var scale = MathHelper.Max(MathF.Abs(m.M11), MathHelper.Max(MathF.Abs(m.M12), MathHelper.Max(MathF.Abs(m.M13),
            MathHelper.Max(MathF.Abs(m.M21), MathHelper.Max(MathF.Abs(m.M22), MathHelper.Max(MathF.Abs(m.M23),
            MathHelper.Max(MathF.Abs(m.M31), MathHelper.Max(MathF.Abs(m.M32), MathF.Abs(m.M33)))))))));
        radius *= scale;
        var world = TransformPoint(localCenter, instance.Model);
        var clip = TransformClip(world, vp);
        if (clip.W <= 0.0001f) return false;
        var nx = clip.X / clip.W;
        var ny = clip.Y / clip.W;
        var nz = clip.Z / clip.W;
        var margin = 1.15f + radius / MathF.Max(0.001f, clip.W);
        return nx >= -margin && nx <= margin && ny >= -margin && ny <= margin && nz >= -margin && nz <= margin;
    }

    private static Vector3 TransformPoint(Vector3 p, Matrix4 m) => new(
        p.X * m.M11 + p.Y * m.M21 + p.Z * m.M31 + m.M41,
        p.X * m.M12 + p.Y * m.M22 + p.Z * m.M32 + m.M42,
        p.X * m.M13 + p.Y * m.M23 + p.Z * m.M33 + m.M43);

    private static Vector4 TransformClip(Vector3 p, Matrix4 m) => new(
        p.X * m.M11 + p.Y * m.M21 + p.Z * m.M31 + m.M41,
        p.X * m.M12 + p.Y * m.M22 + p.Z * m.M32 + m.M42,
        p.X * m.M13 + p.Y * m.M23 + p.Z * m.M33 + m.M43,
        p.X * m.M14 + p.Y * m.M24 + p.Z * m.M34 + m.M44);

    private static float[] BuildVertexData(RenderVertex[] vertices)
    {
        var data = new float[vertices.Length * 20];
        for (var i = 0; i < vertices.Length; i++)
        {
            var v = vertices[i];
            var o = i * 20;
            data[o + 0] = v.Position.X; data[o + 1] = v.Position.Y; data[o + 2] = v.Position.Z;
            data[o + 3] = v.Normal.X; data[o + 4] = v.Normal.Y; data[o + 5] = v.Normal.Z;
            data[o + 6] = v.Uv.X; data[o + 7] = v.Uv.Y;
            data[o + 8] = v.Color.X; data[o + 9] = v.Color.Y; data[o + 10] = v.Color.Z; data[o + 11] = v.Color.W;
            data[o + 12] = v.Tangent.X; data[o + 13] = v.Tangent.Y; data[o + 14] = v.Tangent.Z; data[o + 15] = v.Tangent.W;
            data[o + 16] = v.Weights.X; data[o + 17] = v.Weights.Y; data[o + 18] = v.Weights.Z; data[o + 19] = v.Weights.W;
        }
        return data;
    }

    private static float[] BuildInstanceData(IEnumerable<MeshRenderInstance> instances)
    {
        var list = instances.ToList();
        var data = new float[list.Count * 21];
        for (var i = 0; i < list.Count; i++)
        {
            var instance = list[i];
            var m = instance.Model;
            var o = i * 21;
            // mat4 attributes are column-major; OpenTK matrices are row-major.
            data[o + 0] = m.M11; data[o + 1] = m.M21; data[o + 2] = m.M31; data[o + 3] = m.M41;
            data[o + 4] = m.M12; data[o + 5] = m.M22; data[o + 6] = m.M32; data[o + 7] = m.M42;
            data[o + 8] = m.M13; data[o + 9] = m.M23; data[o + 10] = m.M33; data[o + 11] = m.M43;
            data[o + 12] = m.M14; data[o + 13] = m.M24; data[o + 14] = m.M34; data[o + 15] = m.M44;
            data[o + 16] = 1f; data[o + 17] = 1f; data[o + 18] = 1f;
            data[o + 19] = instance.Selected ? 1f : 0f;
            data[o + 20] = instance.PickId;
        }
        return data;
    }

    /// <summary>Largest accepted texture edge; bigger textures are rejected, not uploaded.</summary>
    private const int MaxTextureDimension = 4096;

    private static int UploadTexture(RenderTextureAsset? texture)
    {
        if (texture is null || texture.Rgba.Length == 0) return 0;
        var label = string.IsNullOrEmpty(texture.Key)
            ? $"{texture.Width}x{texture.Height}"
            : texture.Key;
        if (texture.Width <= 0 || texture.Height <= 0
            || texture.Width > MaxTextureDimension || texture.Height > MaxTextureDimension)
        {
            AppLog.Warn($"OpenTkSceneRenderer.UploadTexture {label}",
                new ArgumentOutOfRangeException(nameof(texture),
                    $"texture size {texture.Width}x{texture.Height} exceeds {MaxTextureDimension}"));
            return 0;
        }
        // long multiplication: width*height*4 must not overflow before the data check.
        var requiredBytes = (long)texture.Width * texture.Height * 4;
        if (requiredBytes > texture.Rgba.Length)
        {
            AppLog.Warn($"OpenTkSceneRenderer.UploadTexture {label}",
                new InvalidOperationException(
                    $"texture data too small: {texture.Rgba.Length} bytes < {requiredBytes} (width*height*4)"));
            return 0;
        }
        var id = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, id);
        var handle = System.Runtime.InteropServices.GCHandle.Alloc(texture.Rgba, System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            // sRGB source textures are uploaded as sRGB so the shader receives linear values
            // (the fragment shader does the single manual gamma encode at the end).
            var internalFormat = texture.Srgb ? PixelInternalFormat.Srgb8Alpha8 : PixelInternalFormat.Rgba8;
            GL.TexImage2D(TextureTarget.Texture2D, 0, internalFormat,
                texture.Width, texture.Height, 0, PixelFormat.Rgba, PixelType.UnsignedByte,
                handle.AddrOfPinnedObject());
        }
        finally { handle.Free(); }
        // Only synthesize a mip chain when the source really carried mip data and the base
        // level is larger than 1x1 (a 64² single-mip preview texture stays linear filtered).
        var generateMips = texture.HasMips && texture.Width > 1 && texture.Height > 1;
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter,
            (int)(generateMips ? TextureMinFilter.LinearMipmapLinear : TextureMinFilter.Linear));
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.Repeat);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.Repeat);
        if (generateMips) GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);
        GL.BindTexture(TextureTarget.Texture2D, 0);
        return id;
    }

    private static int CreateWhiteTexture()
    {
        var id = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, id);
        var white = new byte[] { 255, 255, 255, 255 };
        var handle = System.Runtime.InteropServices.GCHandle.Alloc(white, System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba8,
                1, 1, 0, PixelFormat.Rgba, PixelType.UnsignedByte, handle.AddrOfPinnedObject());
        }
        finally { handle.Free(); }
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        GL.BindTexture(TextureTarget.Texture2D, 0);
        return id;
    }

    private static void AppendSelectionBoxes(List<float> lines, IReadOnlyList<RenderMarker> selected, float markerScale)
    {
        var accent = new Vector3(1f, 0.78f, 0.47f);
        var corners = new Vector3[8];
        int[,] edges = { { 0, 1 }, { 1, 3 }, { 3, 2 }, { 2, 0 }, { 4, 5 }, { 5, 7 }, { 7, 6 }, { 6, 4 }, { 0, 4 }, { 1, 5 }, { 2, 6 }, { 3, 7 } };
        foreach (var m in selected)
        {
            var h = MathF.Max(0.6f, m.Size * 1.8f) * markerScale;
            for (var i = 0; i < 8; i++)
                corners[i] = m.Position + new Vector3((i & 1) == 0 ? -h : h, (i & 2) == 0 ? -h : h, (i & 4) == 0 ? -h : h);
            for (var e = 0; e < 12; e++) AddLine(lines, corners[edges[e, 0]], corners[edges[e, 1]], accent);
        }
    }

    private static void AppendGrid(List<float> lines, Vector3 center, float y, float distance)
    {
        var raw = MathF.Pow(10f, MathF.Floor(MathF.Log10(Math.Max(1f, distance / 8f))));
        var spacing = Math.Clamp(raw, 5f, 250f);
        const int steps = 12;
        var cx = MathF.Floor(center.X / spacing) * spacing;
        var cz = MathF.Floor(center.Z / spacing) * spacing;
        var minor = new Vector3(0.18f, 0.20f, 0.24f);
        var major = new Vector3(0.30f, 0.33f, 0.38f);
        for (var i = -steps; i <= steps; i++)
        {
            var color = i % 5 == 0 ? major : minor;
            var x = cx + i * spacing;
            var z = cz + i * spacing;
            AddLine(lines, new Vector3(x, y, cz - steps * spacing), new Vector3(x, y, cz + steps * spacing), color);
            AddLine(lines, new Vector3(cx - steps * spacing, y, z), new Vector3(cx + steps * spacing, y, z), color);
        }
        var origin = new Vector3(cx, y, cz);
        AddLine(lines, origin, origin + new Vector3(spacing * 2f, 0f, 0f), new Vector3(0.95f, 0.30f, 0.30f));
        AddLine(lines, origin, origin + new Vector3(0f, spacing * 2f, 0f), new Vector3(0.35f, 0.65f, 1f));
        AddLine(lines, origin, origin + new Vector3(0f, 0f, spacing * 2f), new Vector3(0.35f, 0.90f, 0.45f));
    }

    private void DrawLines(List<float> lines, Matrix4 vp)
    {
        if (lines.Count == 0) return;
        GL.UseProgram(_lineProgram);
        GL.UniformMatrix4(_lineVpLocation, true, ref vp);
        GL.BindVertexArray(_lineVao);
        GL.BindBuffer(BufferTarget.ArrayBuffer, _lineVbo);
        GL.BufferData(BufferTarget.ArrayBuffer, lines.Count * sizeof(float), lines.ToArray(), BufferUsageHint.DynamicDraw);
        GL.DrawArrays(PrimitiveType.Lines, 0, lines.Count / 6);
    }

    /// <summary>Ground ring, centre cross, vertical pin and a small octahedron (diamond) head.</summary>
    private static void AppendPlayerMarker(List<float> lines, RenderMarker m, float radius)
    {
        var c = m.Position;
        var color = m.Color;
        const int segments = 28;
        for (var i = 0; i < segments; i++)
        {
            var a0 = i * (MathF.PI * 2f / segments);
            var a1 = (i + 1) * (MathF.PI * 2f / segments);
            AddLine(lines,
                c + new Vector3(MathF.Cos(a0) * radius, 0f, MathF.Sin(a0) * radius),
                c + new Vector3(MathF.Cos(a1) * radius, 0f, MathF.Sin(a1) * radius),
                color);
        }
        // Centre cross on the ground.
        AddLine(lines, c + new Vector3(-radius * 0.45f, 0f, 0f), c + new Vector3(radius * 0.45f, 0f, 0f), color);
        AddLine(lines, c + new Vector3(0f, 0f, -radius * 0.45f), c + new Vector3(0f, 0f, radius * 0.45f), color);

        // Pin up to the diamond head.
        var headCenter = c + new Vector3(0f, radius * 2.2f, 0f);
        AddLine(lines, c + new Vector3(0f, 0.05f, 0f), headCenter, color);

        // Octahedron head: top/bottom apices plus an equator square (12 edges).
        var s = Math.Max(0.18f, radius * 0.35f);
        var top = headCenter + new Vector3(0f, s, 0f);
        var bottom = headCenter - new Vector3(0f, s, 0f);
        var px = headCenter + new Vector3(s, 0f, 0f);
        var nx = headCenter - new Vector3(s, 0f, 0f);
        var pz = headCenter + new Vector3(0f, 0f, s);
        var nz = headCenter - new Vector3(0f, 0f, s);
        foreach (var eq in new[] { px, pz, nx, nz })
        {
            AddLine(lines, top, eq, color);
            AddLine(lines, bottom, eq, color);
        }
        AddLine(lines, px, pz, color);
        AddLine(lines, pz, nx, color);
        AddLine(lines, nx, nz, color);
        AddLine(lines, nz, px, color);
    }

    private static void AddLine(List<float> target, Vector3 a, Vector3 b, Vector3 color)
    {
        target.Add(a.X); target.Add(a.Y); target.Add(a.Z);
        target.Add(color.X); target.Add(color.Y); target.Add(color.Z);
        target.Add(b.X); target.Add(b.Y); target.Add(b.Z);
        target.Add(color.X); target.Add(color.Y); target.Add(color.Z);
    }

    private static int CreateProgram(string vertexSource, string fragmentSource)
    {
        var vertex = Compile(ShaderType.VertexShader, vertexSource);
        var fragment = Compile(ShaderType.FragmentShader, fragmentSource);
        var program = GL.CreateProgram();
        GL.AttachShader(program, vertex);
        GL.AttachShader(program, fragment);
        GL.LinkProgram(program);
        GL.GetProgram(program, GetProgramParameterName.LinkStatus, out var linked);
        if (linked == 0) throw new InvalidOperationException("3D shader link failed: " + GL.GetProgramInfoLog(program));
        GL.DeleteShader(vertex);
        GL.DeleteShader(fragment);
        return program;
    }

    private static int Compile(ShaderType type, string source)
    {
        var shader = GL.CreateShader(type);
        GL.ShaderSource(shader, source);
        GL.CompileShader(shader);
        GL.GetShader(shader, ShaderParameter.CompileStatus, out var compiled);
        if (compiled == 0) throw new InvalidOperationException($"3D shader compile failed ({type}): " + GL.GetShaderInfoLog(shader));
        return shader;
    }

    private static float[] BuildCube()
    {
        const float s = 0.5f;
        var v = new List<float>(108);
        void Tri(float[] a, float[] b, float[] c) { v.AddRange(a); v.AddRange(b); v.AddRange(c); }
        var p = new[]
        {
            new[] { -s, -s, -s }, new[] { s, -s, -s }, new[] { s, s, -s }, new[] { -s, s, -s },
            new[] { -s, -s, s }, new[] { s, -s, s }, new[] { s, s, s }, new[] { -s, s, s },
        };
        Tri(p[4], p[5], p[6]); Tri(p[4], p[6], p[7]); Tri(p[1], p[0], p[3]); Tri(p[1], p[3], p[2]);
        Tri(p[0], p[4], p[7]); Tri(p[0], p[7], p[3]); Tri(p[5], p[1], p[2]); Tri(p[5], p[2], p[6]);
        Tri(p[7], p[6], p[2]); Tri(p[7], p[2], p[3]); Tri(p[0], p[1], p[5]); Tri(p[0], p[5], p[4]);
        return v.ToArray();
    }
}
