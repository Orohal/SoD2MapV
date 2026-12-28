using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using CUE4Parse.UE4.Assets.Exports.Component.Landscape;
using CUE4Parse.UE4.Assets.Exports.Component.SplineMesh;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Readers;

namespace SoD2MapViewer;

/// <summary>
/// Minimal, dependency-free mesh conversion for the 3D viewport: reads LOD0 of a
/// <see cref="UStaticMesh"/> and the geometry of a <see cref="ULandscapeComponent"/>
/// straight from core CUE4Parse data. Replaces the former CUE4Parse-Conversion
/// (StaticMeshDto/LandscapeMeshDto) usage; only geometry needed by the editor is built.
/// </summary>
public static class MeshConversion
{
    private const float SolidMinExtentM = 0.01f;
    private const float SolidMinLargestExtentM = 0.10f;
    private const float SolidMinVolumeM3 = 0.00002f;
    private const float SolidMaxLargestExtentM = 100f;
    private const float SolidMaxCenterOffsetM = 100f;
    private const int SolidMinTriangles = 12;

    public static RenderMeshAsset FromStaticMesh(string key, UStaticMesh mesh)
    {
        var renderData = mesh.RenderData ?? throw new InvalidOperationException("mesh has no LOD data");
        var lods = renderData.LODs ?? throw new InvalidOperationException("mesh has no LOD data");

        var lodIndex = -1;
        for (var i = 0; i < lods.Length; i++)
        {
            if (!lods[i].SkipLod) { lodIndex = i; break; }
        }
        if (lodIndex < 0) throw new InvalidOperationException("mesh has no LOD data");

        var lod = lods[lodIndex];
        var screenSize = lodIndex < renderData.ScreenSize.Length ? renderData.ScreenSize[lodIndex] : 0f;
        var materialCount = mesh.StaticMaterials?.Length ?? 0;

        var indices = lod.IndexBuffer?.Buffer
                      ?? throw new ArgumentNullException("LOD has no index buffer");
        var sections = new List<RenderSection>(lod.Sections?.Length ?? 0);
        if (lod.Sections != null)
        {
            foreach (var section in lod.Sections)
            {
                var materialIndex = section.MaterialIndex;
                if (materialCount > 0) materialIndex = Math.Clamp(materialIndex, 0, materialCount - 1);
                sections.Add(new RenderSection(section.FirstIndex, section.NumTriangles * 3, materialIndex));
            }
        }
        if (sections.Count == 0) throw new InvalidOperationException("mesh has no LOD data");

        var positionBuffer = lod.PositionVertexBuffer
                             ?? throw new ArgumentNullException("LOD has no position vertex buffer");
        var vertexBuffer = lod.VertexBuffer
                           ?? throw new ArgumentNullException("LOD has no vertex buffer");
        var positions = positionBuffer.Verts;
        var uvItems = vertexBuffer.UV;
        if (positions.Length == 0 || indices.Length == 0)
            throw new InvalidOperationException("mesh LOD0 is empty");

        var vertices = new RenderVertex[positions.Length];
        for (var i = 0; i < vertices.Length; i++)
        {
            var position = positions[i];
            var item = uvItems[i];
            var normal = (FVector4) item.Normal[2];
            var tangent = (FVector4) item.Normal[0];
            var uv = item.UV[0];
            // lod.ColorVertexBuffer is available in this CUE4Parse version, but the former
            // Conversion-based path already discarded vertex colours (game colours are often
            // masks/tints and make the editor view unreadable). Keep white to preserve behavior.
            vertices[i] = new RenderVertex(
                ToRender(position.X, position.Y, position.Z),
                NormalizeRenderNormal(normal.X, normal.Y, normal.Z),
                new Vector4(ToRenderNormal(tangent.X, tangent.Y, tangent.Z), tangent.W),
                new Vector2(uv.U, 1f - uv.V),
                Vector4.One,
                Vector4.Zero);
        }

        return Build(key, vertices, indices, sections, screenSize, materialCount);
    }

    /// <summary>
    /// Static-mesh geometry of a landscape spline (road/guardrail) segment, deformed along
    /// the spline like the game's spline mesh vertex shader: the vertex's forward-axis
    /// coordinate selects the spline slice, the remaining cross-section offset is applied
    /// in that slice's frame. Materials/UVs come from the base mesh unchanged.
    /// </summary>
    public static RenderMeshAsset FromSplineMeshComponent(string key, USplineMeshComponent component)
    {
        var meshIndex = component.GetStaticMesh();
        if (meshIndex is null || meshIndex.IsNull)
            throw new InvalidOperationException("spline mesh component has no static mesh");
        var mesh = meshIndex.Load<UStaticMesh>()
                   ?? throw new InvalidOperationException("spline mesh asset not found");

        var source = FromStaticMesh(key, mesh);
        var lod = source.Lods[0];
        var deformed = new RenderVertex[lod.Vertices.Length];
        for (var i = 0; i < deformed.Length; i++)
        {
            var vertex = lod.Vertices[i];
            var local = ToUe(vertex.Position);
            var slice = component.CalcSliceTransform(SplineAxisValue(local, component.ForwardAxis));
            var position = slice.TransformPosition(SplineSliceOffset(local, component.ForwardAxis));
            var normal = slice.TransformVector(ToUeNormal(vertex.Normal));
            var tangent = slice.TransformVector(
                ToUeNormal(new Vector3(vertex.Tangent.X, vertex.Tangent.Y, vertex.Tangent.Z)));
            deformed[i] = vertex with
            {
                Position = ToRender(position.X, position.Y, position.Z),
                Normal = NormalizeRenderNormal(normal.X, normal.Y, normal.Z),
                Tangent = new Vector4(ToRenderNormal(tangent.X, tangent.Y, tangent.Z), vertex.Tangent.W),
            };
        }
        return Build(key, deformed, lod.Indices, lod.Sections, lod.ScreenSize, source.Materials.Length);
    }

    /// <summary>Forward-axis coordinate of a local vertex: its distance along the spline slice.</summary>
    public static float SplineAxisValue(FVector local, ESplineMeshAxis forwardAxis) => forwardAxis switch
    {
        ESplineMeshAxis.Y => local.Y,
        ESplineMeshAxis.Z => local.Z,
        _ => local.X,
    };

    /// <summary>Cross-section offset of a local vertex: the forward-axis component is removed
    /// because the slice transform already places the vertex on the spline.</summary>
    public static FVector SplineSliceOffset(FVector local, ESplineMeshAxis forwardAxis) => forwardAxis switch
    {
        ESplineMeshAxis.Y => new FVector(local.X, 0f, local.Z),
        ESplineMeshAxis.Z => new FVector(local.X, local.Y, 0f),
        _ => new FVector(0f, local.Y, local.Z),
    };

    public static RenderMeshAsset FromLandscapeComponent(string key, ULandscapeComponent component,
        out LandscapeLayerPlan layerPlan)
    {
        var sizeQuads = component.ComponentSizeQuads;
        if (sizeQuads <= 0) throw new InvalidOperationException("landscape component has no quads");
        var componentSizeVerts = sizeQuads + 1;
        var componentVertexCount = componentSizeVerts * componentSizeVerts;
        var facesPerComponent = sizeQuads * sizeQuads * 2;

        var indices = new uint[facesPerComponent * 3];
        var write = 0;
        for (var y = 0; y < sizeQuads; y++)
        {
            for (var x = 0; x < sizeQuads; x++)
            {
                var w1 = (uint) (x + y * componentSizeVerts);
                var w2 = (uint) ((x + 1) + (y + 1) * componentSizeVerts);
                var w3 = (uint) ((x + 1) + y * componentSizeVerts);
                indices[write++] = w1;
                indices[write++] = w2;
                indices[write++] = w3;

                var w4 = (uint) (x + y * componentSizeVerts);
                var w5 = (uint) (x + (y + 1) * componentSizeVerts);
                var w6 = (uint) ((x + 1) + (y + 1) * componentSizeVerts);
                indices[write++] = w4;
                indices[write++] = w5;
                indices[write++] = w6;
            }
        }

        var heightmapTexture = component.GetHeightmap()
                               ?? throw new InvalidOperationException("landscape component has no heightmap");
        var platformData = heightmapTexture.PlatformData
                           ?? throw new InvalidOperationException("heightmap has no platform data");
        // SoD2 stores the heightmap as 4-byte BGRA (PF_B8G8R8A8). The FColor reinterpretation
        // below (R = high byte, G = low byte) is only valid for that byte layout; it matched the
        // former Conversion-based path bit-identically for all smoke-tested maps. Reject anything
        // else instead of silently producing garbage heights.
        if (platformData.PixelFormat is not ("PF_B8G8R8A8" or "PF_A8R8G8B8"))
            throw new NotSupportedException(
                $"landscape heightmap format {platformData.PixelFormat} is not supported (expected 4-byte BGRA like PF_B8G8R8A8)");
        // The full-resolution heightmap mips may live in a separate bulk file (not loadable
        // here); the largest mip with inline data is used and the texel coordinates are
        // scaled from the full platform size down to that mip.
        var heightSample = GetLargestReadableMip(heightmapTexture, platformData.SizeX, platformData.SizeY)
                           ?? throw new InvalidOperationException("heightmap has no readable mip");

        FColor[] heightMipData;
        using (var archive = new FStreamArchive("HeightMap", new MemoryStream(heightSample.Data)))
        {
            heightMipData = archive.ReadArray<FColor>(heightSample.Data.Length / 4);
        }

        var heightmapStride = heightSample.SizeX;
        var heightmapOffsetX = platformData.SizeX * component.HeightmapScaleBias.Z;
        var heightmapOffsetY = platformData.SizeY * component.HeightmapScaleBias.W;
        var heightmapScaleX = heightSample.ScaleX;
        var heightmapScaleY = heightSample.ScaleY;
        var subsectionSizeVerts = component.SubsectionSizeQuads + 1;
        var scale = component.GetComponentTransform().Scale3D;
        // The component's own relative transform (translation in quad units, scale 1 in the
        // cooked SoD2 tiles) is part of the placement: SectionBaseX/Y additionally carries the
        // landscape section offset and must not be used as the vertex position. The scene node
        // keeps the full component transform (see MeshAssetService.ExtractScene).
        // relativeLocation is carried by the scene node's component transform (MeshAssetService),
        // NOT baked into the vertices — baking it here doubled the section offset and fragmented
        // the terrain (components shifted by 2x, gaps between them).
        if (MathF.Abs(scale.X) < 1e-6f || MathF.Abs(scale.Y) < 1e-6f || MathF.Abs(scale.Z) < 1e-6f)
            throw new InvalidOperationException(
                $"landscape component scale is degenerate ({scale.X}, {scale.Y}, {scale.Z})");

        // Weightmaps: raw per-vertex layer weights -> top-4 plan (texture slots). The plan is
        // chosen once per component from the average weights so all vertices share the same
        // four texture slots; per-vertex weights are normalised against that plan.
        var allocations = ReadLayerAllocations(component);
        var rawWeights = ReadWeightmapWeights(component, allocations, componentSizeVerts, subsectionSizeVerts);
        var averageWeights = new float[allocations.Length];
        if (allocations.Length > 0)
        {
            for (var i = 0; i < allocations.Length; i++)
            {
                double sum = 0;
                for (var v = 0; v < componentVertexCount; v++) sum += rawWeights[v * allocations.Length + i];
                averageWeights[i] = (float) (sum / componentVertexCount);
            }
        }
        layerPlan = LandscapeLayerPlanner.Plan(allocations, averageWeights);

        var vertices = new RenderVertex[componentVertexCount];
        for (var vertexIndex = 0; vertexIndex < componentVertexCount; vertexIndex++)
        {
            var vertexX = vertexIndex % componentSizeVerts;
            var vertexY = vertexIndex / componentSizeVerts;
            var texel = GetHeightData(heightMipData, vertexX, vertexY,
                subsectionSizeVerts, heightmapStride, heightmapOffsetX, heightmapOffsetY,
                heightmapScaleX, heightmapScaleY);
            var height = (ushort) ((texel.R << 8) + texel.G);

            var localZ = (height - 32768f) / 128f;
            // Landscape-local space in quad units (vertex only). The component's relative
            // location (section offset) is applied by the scene node's component transform
            // (MeshAssetService), not baked in here — baking it doubled the offset and
            // fragmented the terrain. The actor transform is applied later by the instance matrix.
            var position = new FVector(vertexX, vertexY, localZ);

            // Same math as the former LandscapeDataAccess.GetLocalTangentVectors.
            var normalX = 2f * texel.B / 255f - 1f;
            var normalY = 2f * texel.A / 255f - 1f;
            var normalZ = MathF.Sqrt(MathF.Max(0f, 1f - (normalX * normalX + normalY * normalY)));
            var normal = new FVector(normalX, normalY, normalZ);
            normal = new FVector(normal.X / scale.X, normal.Y / scale.Y, normal.Z / scale.Z);
            normal.Normalize();
            if (normal.ContainsNaN()) normal = FVector.UpVector;

            var tangent = new FVector(-normalZ, 0f, normalX);
            tangent = new FVector(tangent.X / scale.X, tangent.Y / scale.Y, tangent.Z / scale.Z);
            tangent.Normalize();
            if (tangent.ContainsNaN()) tangent = FVector.RightVector;

            var weights = allocations.Length > 0
                ? LandscapeLayerPlanner.Blend(layerPlan,
                    new ArraySegment<float>(rawWeights, vertexIndex * allocations.Length, allocations.Length))
                : Vector4.Zero;

            vertices[vertexIndex] = new RenderVertex(
                ToRender(position.X, position.Y, position.Z),
                NormalizeRenderNormal(normal.X, normal.Y, normal.Z),
                new Vector4(ToRenderNormal(tangent.X, tangent.Y, tangent.Z), 1f),
                new Vector2(vertexX + component.SectionBaseX, 1f - (vertexY + component.SectionBaseY)),
                Vector4.One,
                weights);
        }

        var sections = new[] { new RenderSection(0, facesPerComponent * 3, 0) };
        return Build(key, vertices, indices, sections, 1f, 1);
    }

    private static LandscapeLayerAllocation[] ReadLayerAllocations(ULandscapeComponent component)
    {
        try
        {
            var allocations = component.GetWeightmapLayerAllocations();
            if (allocations is null || allocations.Length == 0) return Array.Empty<LandscapeLayerAllocation>();
            var result = new LandscapeLayerAllocation[allocations.Length];
            for (var i = 0; i < allocations.Length; i++)
            {
                var allocation = allocations[i];
                result[i] = new LandscapeLayerAllocation(allocation.GetLayerName(),
                    allocation.WeightmapTextureIndex, allocation.WeightmapTextureChannel);
            }
            return result;
        }
        catch
        {
            return Array.Empty<LandscapeLayerAllocation>();
        }
    }

    /// <summary>Reads the raw weightmap value of every vertex/layer pair (row-major
    /// vertexIndex * layerCount + layerIndex). Missing weightmaps leave all values 0.</summary>
    private static float[] ReadWeightmapWeights(ULandscapeComponent component,
        LandscapeLayerAllocation[] allocations, int componentSizeVerts, int subsectionSizeVerts)
    {
        var layerCount = allocations.Length;
        if (layerCount == 0) return Array.Empty<float>();
        var raw = new float[componentSizeVerts * componentSizeVerts * layerCount];

        UTexture2D[] textures;
        try { textures = component.GetWeightmapTextures(); }
        catch { return raw; }
        if (textures is null || textures.Length == 0) return raw;

        var samples = new MipSample?[textures.Length];
        var format = new string?[textures.Length];
        var offsetX = new float[textures.Length];
        var offsetY = new float[textures.Length];
        for (var t = 0; t < textures.Length; t++)
        {
            try
            {
                var texture = textures[t];
                var platformData = texture?.PlatformData;
                if (platformData is null) continue;
                samples[t] = GetLargestReadableMip(texture!, platformData.SizeX, platformData.SizeY);
                if (samples[t] is null) continue;
                format[t] = platformData.PixelFormat;
                offsetX[t] = platformData.SizeX * component.WeightmapScaleBias.Z;
                offsetY[t] = platformData.SizeY * component.WeightmapScaleBias.W;
            }
            catch
            {
                // One unreadable weightmap must not discard the whole component.
            }
        }

        // VertexXYToTexelXY lays out the subsections with a stride of SubsectionSizeQuads+1
        // texels, which is exactly WeightmapSubsectionOffset * weightmap size in UE, so the
        // component's WeightmapSubsectionOffset is implicitly honoured here. The per-mip
        // offset from WeightmapScaleBias.Z/W is converted to the selected mip below.
        for (var vertexIndex = 0; vertexIndex < componentSizeVerts * componentSizeVerts; vertexIndex++)
        {
            var vertexX = vertexIndex % componentSizeVerts;
            var vertexY = vertexIndex / componentSizeVerts;
            VertexXYToTexelXY(vertexX, vertexY, subsectionSizeVerts, out var texelX, out var texelY);
            for (var l = 0; l < layerCount; l++)
            {
                var t = allocations[l].TextureIndex;
                if (t < 0 || t >= textures.Length || samples[t] is not { } sample) continue;
                raw[vertexIndex * layerCount + l] = ReadWeightChannel(sample.Data, sample.SizeX,
                    (int) ((texelX + offsetX[t]) * sample.ScaleX),
                    (int) ((texelY + offsetY[t]) * sample.ScaleY),
                    format[t], allocations[l].Channel);
            }
        }
        return raw;
    }

    private static float ReadWeightChannel(byte[] data, int stride, int x, int y, string? format, int channel)
    {
        if (x < 0 || y < 0 || stride <= 0) return 0f;
        var texel = x + y * stride;
        if (format is "PF_B8G8R8A8" or "PF_A8R8G8B8")
        {
            var offset = texel * 4;
            if (offset + 3 >= data.Length) return 0f;
            return data[offset + LandscapeLayerPlanner.ChannelByteOffset(channel, true)] / 255f;
        }
        if (format is "PF_R8G8B8A8")
        {
            var offset = texel * 4;
            if (offset + 3 >= data.Length) return 0f;
            return data[offset + LandscapeLayerPlanner.ChannelByteOffset(channel, false)] / 255f;
        }
        if (format is "PF_G8")
        {
            if (texel >= data.Length) return 0f;
            return channel == 0 ? data[texel] / 255f : 0f;
        }
        // Unknown single/multi-channel format: assume 4-byte BGRA when the data allows it.
        var fallback = texel * 4;
        if (fallback + 3 < data.Length)
            return data[fallback + LandscapeLayerPlanner.ChannelByteOffset(channel, true)] / 255f;
        return 0f;
    }

    private readonly record struct MipSample(byte[] Data, int SizeX, int SizeY, float ScaleX, float ScaleY);

    /// <summary>Largest mip (highest resolution) whose bulk data is readable in this session.
    /// ScaleX/Y convert full-platform texel coordinates to this mip's coordinates.</summary>
    private static MipSample? GetLargestReadableMip(UTexture2D texture, int fullSizeX, int fullSizeY)
    {
        var mips = texture?.PlatformData?.Mips;
        if (mips is null) return null;
        for (var i = 0; i < mips.Length; i++)
        {
            try
            {
                var mip = texture!.GetMip(i);
                var data = mip?.BulkData?.Data;
                if (data is not { Length: > 0 }) continue;
                return new MipSample(data, mip!.SizeX, mip.SizeY,
                    fullSizeX > 0 ? mip.SizeX / (float) fullSizeX : 1f,
                    fullSizeY > 0 ? mip.SizeY / (float) fullSizeY : 1f);
            }
            catch
            {
                // Unreadable mip (separate bulk file) -> try the next smaller one.
            }
        }
        return null;
    }

    private static FColor GetHeightData(FColor[] data, int localX, int localY,
        int subsectionSizeVerts, int stride, float offsetX, float offsetY, float scaleX, float scaleY)
    {
        VertexXYToTexelXY(localX, localY, subsectionSizeVerts,
            out var texelX, out var texelY);
        var x = (int) ((texelX + offsetX) * scaleX);
        var y = (int) ((texelY + offsetY) * scaleY);
        var index = x + y * stride;
        return index >= 0 && index < data.Length ? data[index] : default;
    }

    private static void VertexXYToTexelXY(int vertexX, int vertexY,
        int subsectionSizeVerts, out int texelX, out int texelY)
    {
        ComponentXYToSubsectionXY(vertexX, vertexY, subsectionSizeVerts, out var subNumX, out var subNumY,
            out var subX, out var subY);
        texelX = subNumX * subsectionSizeVerts + subX;
        texelY = subNumY * subsectionSizeVerts + subY;
    }

    private static void ComponentXYToSubsectionXY(int componentX, int componentY, int subsectionSizeVerts,
        out int subNumX, out int subNumY, out int subX, out int subY)
    {
        // Same calculation as UE/the former FLandscapeComponentDataInterface: compute as if
        // looking for the previous vertex so the shared edge vertex maps into the last subsection.
        var denom = subsectionSizeVerts - 1;
        subNumX = denom != 0 ? (componentX - 1) / denom : 0;
        subNumY = denom != 0 ? (componentY - 1) / denom : 0;
        subX = denom != 0 ? (componentX - 1) % denom + 1 : 0;
        subY = denom != 0 ? (componentY - 1) % denom + 1 : 0;
        if (subNumX < 0) { subNumX = 0; subX = 0; }
        if (subNumY < 0) { subNumY = 0; subY = 0; }
    }

    private static RenderMeshAsset Build(string key, RenderVertex[] vertices, uint[] indices,
        IReadOnlyList<RenderSection> sections, float screenSize, int materialCount)
    {
        for (var i = 0; i < indices.Length; i++)
        {
            var index = indices[i];
            if ((long) index < 0 || (long) index >= vertices.Length)
                throw new InvalidDataException(
                    $"mesh index {index} at position {i} is outside the vertex range 0..{vertices.Length - 1} (asset '{key}')");
        }
        for (var i = 0; i < sections.Count; i++)
        {
            var section = sections[i];
            if (section.FirstIndex < 0 || section.IndexCount < 0 ||
                (long) section.FirstIndex + section.IndexCount > indices.Length)
                throw new ArgumentOutOfRangeException(nameof(sections),
                    $"mesh section {i} (first={section.FirstIndex}, count={section.IndexCount}) exceeds index buffer length {indices.Length} (asset '{key}')");
        }

        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var vertex in vertices)
        {
            var position = vertex.Position;
            if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z)
                || MathF.Abs(position.X) > 1_000_000f || MathF.Abs(position.Y) > 1_000_000f || MathF.Abs(position.Z) > 1_000_000f)
                throw new InvalidOperationException("mesh vertex out of range");
            min = Vector3.Min(min, position);
            max = Vector3.Max(max, position);
        }
        if ((max - min).Length() > 200_000f)
            throw new InvalidOperationException("mesh bounds out of range");

        var meshCenter = (min + max) * 0.5f;
        var isSolid = IsSolidBounds(min, max)
                      && meshCenter.Length() <= SolidMaxCenterOffsetM
                      && indices.Length / 3 >= SolidMinTriangles;

        var materials = new RenderMaterial[materialCount];
        for (var i = 0; i < materials.Length; i++)
        {
            materials[i] = new RenderMaterial
            {
                BaseColor = new Vector4(0.60f, 0.64f, 0.70f, 1f),
                BaseTexture = null,
            };
        }

        return new RenderMeshAsset
        {
            Key = key,
            Lods = new[]
            {
                new RenderMeshLod
                {
                    Indices = indices,
                    Vertices = vertices,
                    Sections = sections.ToArray(),
                    ScreenSize = screenSize,
                },
            },
            Materials = materials,
            BoundsMin = min,
            BoundsMax = max,
            IsSolid = isSolid,
            ApproxBytes = (long) vertices.Length * 64 + (long) indices.Length * 4,
        };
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

    private static Vector3 ToRender(float x, float y, float z) => new(x * 0.01f, z * 0.01f, -y * 0.01f);

    private static Vector3 ToRenderNormal(float x, float y, float z) => new(x, z, -y);

    /// <summary>Inverse of <see cref="ToRender"/>: render space (m, Y-up) back to UE space (cm, Z-up).</summary>
    private static FVector ToUe(Vector3 render) => new(render.X * 100f, -render.Z * 100f, render.Y * 100f);

    /// <summary>Inverse of <see cref="ToRenderNormal"/>.</summary>
    private static FVector ToUeNormal(Vector3 renderNormal) => new(renderNormal.X, -renderNormal.Z, renderNormal.Y);

    private static Vector3 NormalizeRenderNormal(float x, float y, float z)
    {
        var normal = ToRenderNormal(x, y, z);
        return normal.LengthSquared() > 1e-8f ? Vector3.Normalize(normal) : Vector3.UnitY;
    }
}
