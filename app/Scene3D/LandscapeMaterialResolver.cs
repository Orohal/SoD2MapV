using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Component.Landscape;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.UObject;

namespace SoD2MapViewer;

/// <summary>
/// Resolves the material chain of a landscape component and turns the top-4 blend layers
/// into RGBA textures for the 3D preview. CUE4Parse access stays on the asset worker
/// thread; WinForms is not involved. Every step degrades to "no material" (grey fallback)
/// instead of throwing.
/// </summary>
public sealed class LandscapeMaterialResolver
{
    // 512² keeps the GPU budget small while still being 64x sharper than the old inline
    // 64² mips: 512² RGBA8 = 1 MB per layer (vs. 16 MB for the source 2048² texture).
    private const int MaxLayerTextureSize = 512;

    private readonly IFileProvider? _provider;
    private readonly Dictionary<UMaterialInterface, CMaterialParams2?> _paramsCache =
        new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<UTexture, RenderTextureAsset?> _textureCache =
        new(ReferenceEqualityComparer.Instance);

    public LandscapeMaterialResolver(IFileProvider? provider = null)
    {
        _provider = provider;
    }

    /// <summary>
    /// Builds the blend material for one component. Returns null when the layer plan is empty
    /// or no layer texture could be resolved (caller keeps the grey default material).
    /// </summary>
    public RenderMaterial? Resolve(ULandscapeComponent component, UObject actor, LandscapeLayerPlan plan)
    {
        if (component is null || plan is null || plan.Slots.Count == 0) return null;
        try
        {
            var material = ResolveMaterialInterface(component, actor);
            if (material is null) return null;
            var parameters = GetParameters(material);
            if (parameters is null || parameters.IsNull) return null;

            var available = parameters.Textures.Keys.ToList();
            var layerTextures = new RenderTextureAsset?[LandscapeLayerPlanner.MaxLayers];
            var any = false;
            for (var i = 0; i < plan.Slots.Count && i < layerTextures.Length; i++)
            {
                var parameter = LandscapeLayerPlanner.ResolveTextureParameter(plan.Slots[i].LayerName, available);
                if (parameter is null || !parameters.TryGetTexture2d(out var texture, parameter)) continue;
                var decoded = DecodeTexture(texture);
                if (decoded is null) continue;
                layerTextures[i] = decoded;
                any = true;
            }
            if (!any) return null;
            return new RenderMaterial
            {
                BaseColor = Vector4.One,
                BaseTexture = null,
                LayerBlend = true,
                LayerTextures = layerTextures,
            };
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Material chain: component MaterialInstances[0], then OverrideMaterials,
    /// then the component's OverrideMaterial, then the actor's LandscapeMaterial.</summary>
    private static UMaterialInterface? ResolveMaterialInterface(ULandscapeComponent component, UObject actor)
    {
        try
        {
            var instances = component.GetOrDefault<FPackageIndex[]?>("MaterialInstances", null);
            if (instances is not null)
                foreach (var pointer in instances)
                {
                    var material = LoadMaterial(pointer);
                    if (material is not null) return material;
                }
        }
        catch { }

        try
        {
            var overrideMaterials = component.GetOrDefault<FPackageIndex[]?>("OverrideMaterials", null);
            if (overrideMaterials is not null)
                foreach (var pointer in overrideMaterials)
                {
                    var material = LoadMaterial(pointer);
                    if (material is not null) return material;
                }
        }
        catch { }

        try
        {
            var material = LoadMaterial(component.OverrideMaterial);
            if (material is not null) return material;
        }
        catch { }

        try
        {
            return LoadMaterial(actor.GetOrDefault<FPackageIndex?>("LandscapeMaterial", null));
        }
        catch
        {
            return null;
        }
    }

    private static UMaterialInterface? LoadMaterial(FPackageIndex? pointer)
    {
        if (pointer is null || pointer.IsNull) return null;
        try
        {
            return pointer.Load() as UMaterialInterface;
        }
        catch
        {
            return null;
        }
    }

    private CMaterialParams2? GetParameters(UMaterialInterface material)
    {
        if (_paramsCache.TryGetValue(material, out var cached)) return cached;
        CMaterialParams2? result = null;
        try
        {
            var parameters = new CMaterialParams2();
            material.GetParams(parameters, EMaterialDepth.AllLayers);
            result = parameters;
        }
        catch
        {
            result = null;
        }
        _paramsCache[material] = result;
        return result;
    }

    private RenderTextureAsset? DecodeTexture(UTexture texture)
    {
        if (texture is null) return null;
        if (_textureCache.TryGetValue(texture, out var cached)) return cached;
        RenderTextureAsset? result = null;
        try
        {
            var decoded = DecodeBestMip(texture);
            if (decoded is { } value)
                result = ToRenderTexture(TextureKey(texture), texture, value);
        }
        catch
        {
            result = null;
        }
        _textureCache[texture] = result;
        return result;
    }

    /// <summary>
    /// Decodes the largest mip within <see cref="MaxLayerTextureSize"/>. External mips are read
    /// from the package's <c>.ubulk</c> pak entry via <see cref="TextureMipSource"/>; the
    /// 64²-style inline mips remain the fallback when no bulk file is available.
    /// </summary>
    private DecodedTexture? DecodeBestMip(UTexture texture)
    {
        var mips = texture.PlatformData?.Mips;
        if (mips is null || mips.Length == 0) return null;

        var infos = new TextureMipInfo[mips.Length];
        for (var i = 0; i < mips.Length; i++) infos[i] = new TextureMipInfo(mips[i].SizeX, mips[i].SizeY);
        foreach (var index in TextureMipSource.SelectMipCandidates(infos, MaxLayerTextureSize))
        {
            try
            {
                var bytes = TextureMipSource.ReadMipBytes(texture, mips[index], index, _provider);
                if (bytes is not { Length: > 0 }) continue;
                var decoded = TextureDecode.DecodeMip(texture, mips[index], bytes);
                if (decoded is not null) return decoded;
            }
            catch
            {
                // One unreadable/undecodable mip must not discard the next smaller one.
            }
        }
        return null;
    }

    private static string TextureKey(UTexture texture)
    {
        var owner = texture.Owner?.Name ?? "";
        return owner.Length > 0 ? owner + ":" + texture.Name : texture.Name;
    }

    /// <summary>Converts a decoded texture to RGBA8 (BGRA swap like the --maptex PNG output).</summary>
    private static RenderTextureAsset? ToRenderTexture(string key, UTexture source, DecodedTexture decoded)
    {
        var width = decoded.Width;
        var height = decoded.Height;
        if (width <= 0 || height <= 0) return null;
        var pixels = width * height;
        var rgba = new byte[pixels * 4];
        var data = decoded.Data;
        switch (decoded.PixelFormat)
        {
            case EPixelFormat.PF_R8G8B8A8:
                if (data.Length < pixels * 4) return null;
                Array.Copy(data, rgba, pixels * 4);
                break;
            case EPixelFormat.PF_B8G8R8A8:
            case EPixelFormat.PF_A8R8G8B8:
                if (data.Length < pixels * 4) return null;
                for (var i = 0; i < pixels; i++)
                {
                    rgba[i * 4] = data[i * 4 + 2];
                    rgba[i * 4 + 1] = data[i * 4 + 1];
                    rgba[i * 4 + 2] = data[i * 4];
                    rgba[i * 4 + 3] = data[i * 4 + 3];
                }
                break;
            case EPixelFormat.PF_G8:
                if (data.Length < pixels) return null;
                for (var i = 0; i < pixels; i++)
                {
                    var gray = data[i];
                    rgba[i * 4] = gray;
                    rgba[i * 4 + 1] = gray;
                    rgba[i * 4 + 2] = gray;
                    rgba[i * 4 + 3] = 255;
                }
                break;
            default:
                return null;
        }
        return new RenderTextureAsset
        {
            Key = key,
            Width = width,
            Height = height,
            Rgba = rgba,
            Srgb = source.SRGB,
            // Only the base level is uploaded; the renderer generates the chain with
            // GenerateMipmap when the source really had mips (minification quality).
            HasMips = source.PlatformData?.Mips is { Length: > 1 },
            ApproxBytes = rgba.Length,
        };
    }
}
