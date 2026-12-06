using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using CUE4Parse.UE4.Assets.Exports.Component.Landscape;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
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
                Vector4.One);
        }

        return Build(key, vertices, indices, sections, screenSize, materialCount);
    }

    public static RenderMeshAsset FromLandscapeComponent(string key, ULandscapeComponent component)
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
        var mip = heightmapTexture.GetMip(0)
                  ?? throw new InvalidOperationException("heightmap has no mip 0");
        var bulkData = mip.BulkData?.Data
                       ?? throw new InvalidOperationException("heightmap bulk data is null");

        FColor[] heightMipData;
        using (var archive = new FStreamArchive("HeightMap", new MemoryStream(bulkData)))
        {
            heightMipData = archive.ReadArray<FColor>(bulkData.Length / 4);
        }

        var heightmapStride = platformData.SizeX;
        var heightmapOffsetX = (int) (platformData.SizeX * component.HeightmapScaleBias.Z);
        var heightmapOffsetY = (int) (platformData.SizeY * component.HeightmapScaleBias.W);
        var subsectionSizeVerts = component.SubsectionSizeQuads + 1;
        var componentTransform = component.GetComponentTransform();
        var relativeLocation = component.GetRelativeLocation();
        var scale = componentTransform.Scale3D;
        if (MathF.Abs(scale.X) < 1e-6f || MathF.Abs(scale.Y) < 1e-6f || MathF.Abs(scale.Z) < 1e-6f)
            throw new InvalidOperationException(
                $"landscape component scale is degenerate ({scale.X}, {scale.Y}, {scale.Z})");

        var vertices = new RenderVertex[componentVertexCount];
        for (var vertexIndex = 0; vertexIndex < componentVertexCount; vertexIndex++)
        {
            var vertexX = vertexIndex % componentSizeVerts;
            var vertexY = vertexIndex / componentSizeVerts;
            var texel = GetHeightData(heightMipData, vertexX, vertexY,
                subsectionSizeVerts, heightmapStride, heightmapOffsetX, heightmapOffsetY);
            var height = (ushort) ((texel.R << 8) + texel.G);

            var localZ = (height - 32768f) / 128f;
            var position = new FVector(vertexX + relativeLocation.X, vertexY + relativeLocation.Y,
                localZ + relativeLocation.Z);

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

            vertices[vertexIndex] = new RenderVertex(
                ToRender(position.X, position.Y, position.Z),
                NormalizeRenderNormal(normal.X, normal.Y, normal.Z),
                new Vector4(ToRenderNormal(tangent.X, tangent.Y, tangent.Z), 1f),
                new Vector2(vertexX + component.SectionBaseX, 1f - (vertexY + component.SectionBaseY)),
                Vector4.One);
        }

        var sections = new[] { new RenderSection(0, facesPerComponent * 3, 0) };
        return Build(key, vertices, indices, sections, 1f, 1);
    }

    private static FColor GetHeightData(FColor[] data, int localX, int localY,
        int subsectionSizeVerts, int stride, int offsetX, int offsetY)
    {
        VertexXYToTexelXY(localX, localY, subsectionSizeVerts,
            out var texelX, out var texelY);
        return data[texelX + offsetX + (texelY + offsetY) * stride];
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

    private static Vector3 NormalizeRenderNormal(float x, float y, float z)
    {
        var normal = ToRenderNormal(x, y, z);
        return normal.LengthSquared() > 1e-8f ? Vector3.Normalize(normal) : Vector3.UnitY;
    }
}
