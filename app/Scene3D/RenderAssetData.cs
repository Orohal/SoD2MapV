using System;
using System.Numerics;

namespace SoD2MapViewer;

/// <summary>Renderer-independent static mesh asset extracted from CUE4Parse.</summary>
public sealed class RenderMeshAsset
{
    public string Key = "";
    public RenderMeshLod[] Lods = Array.Empty<RenderMeshLod>();
    public RenderMaterial[] Materials = Array.Empty<RenderMaterial>();
    public Vector3 BoundsMin;
    public Vector3 BoundsMax;
    public bool IsSolid;
    public long ApproxBytes;
    internal int Generation;
}

public sealed class RenderMeshLod
{
    public uint[] Indices = Array.Empty<uint>();
    public RenderVertex[] Vertices = Array.Empty<RenderVertex>();
    public RenderSection[] Sections = Array.Empty<RenderSection>();
    public float ScreenSize;
}

public readonly record struct RenderVertex(
    Vector3 Position,
    Vector3 Normal,
    Vector4 Tangent,
    Vector2 Uv,
    Vector4 Color,
    Vector4 Weights);

public readonly record struct RenderSection(int FirstIndex, int IndexCount, int MaterialIndex);

public sealed class RenderMaterial
{
    public Vector4 BaseColor = new(0.75f, 0.75f, 0.75f, 1f);
    public RenderTextureAsset? BaseTexture;
    public bool TwoSided;
    /// <summary>Blend the four <see cref="LayerTextures"/> by the vertex weights (landscape).</summary>
    public bool LayerBlend;
    public RenderTextureAsset?[] LayerTextures = Array.Empty<RenderTextureAsset?>();
}

public sealed class RenderTextureAsset
{
    /// <summary>Stable identity for renderer-side texture dedupe (package + object name).</summary>
    public string Key = "";
    public int Width;
    public int Height;
    public byte[] Rgba = Array.Empty<byte>();
    /// <summary>Source texture is sRGB (UTexture.SRGB) - upload as Srgb8Alpha8.</summary>
    public bool Srgb = true;
    /// <summary>The source texture had a mip chain; the renderer generates it with
    /// GenerateMipmap after uploading the base level.</summary>
    public bool HasMips;
    public long ApproxBytes;
}

/// <summary>One actor instance of an extracted mesh in the current scene.</summary>
public readonly record struct MeshRenderInstance(string AssetKey, OpenTK.Mathematics.Matrix4 Model, bool Selected, int PickId);

/// <summary>Component/instance nodes belonging to one editable MapObject.</summary>
public sealed class RenderSceneAsset
{
    public MapObject Owner = null!;
    public RenderSceneNode[] Nodes = Array.Empty<RenderSceneNode>();
    /// <summary>Meshes generated from the owner's components (landscape terrain). Their keys
    /// also appear as <see cref="Nodes"/> entries and must not be requested as static meshes.</summary>
    public RenderMeshAsset[] GeneratedMeshes = Array.Empty<RenderMeshAsset>();
    internal int Generation;
}

/// <summary>Mesh placement relative to the editable actor root.</summary>
public readonly record struct RenderSceneNode(string MeshPath, OpenTK.Mathematics.Matrix4 LocalModel);
