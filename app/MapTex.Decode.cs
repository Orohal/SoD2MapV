using System;
using System.Buffers.Binary;
using AssetRipper.TextureDecoder.Astc;
using AssetRipper.TextureDecoder.Bc;
using AssetRipper.TextureDecoder.Etc;
using AssetRipper.TextureDecoder.Pvrtc;
using AssetRipper.TextureDecoder.Rgb.Formats;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Exceptions;

namespace SoD2MapViewer;

/// <summary>A decoded texture in the same channel layout contract as the former
/// CUE4Parse-Conversion <c>CTexture</c> (RGBA8/BGRA8 or the raw source format).</summary>
internal readonly record struct DecodedTexture(int Width, int Height, EPixelFormat PixelFormat, byte[] Data);

/// <summary>
/// Texture decoding for the <c>--maptex DUMP</c> tool without CUE4Parse-Conversion.
/// Covers the desktop/mobile formats used by the Windows game build (BC, ASTC, ETC,
/// PVRTC, raw and the two custom UE formats) via AssetRipper.TextureDecoder (MIT).
/// Console deswizzling, crunched data and virtual textures stay unsupported.
/// </summary>
internal static class TextureDecode
{
    public static DecodedTexture? Decode(UTexture texture, int maxMipSize, IFileProvider? provider = null)
    {
        if (texture.PlatformData is { FirstMipToSerialize: >= 0, VTData: { } vt } && vt.IsInitialized())
            throw new NotSupportedException("virtual textures are not supported without CUE4Parse-Conversion");

        var mips = texture.PlatformData?.Mips;
        if (mips is null || mips.Length == 0) return null;
        var infos = new TextureMipInfo[mips.Length];
        for (var i = 0; i < mips.Length; i++) infos[i] = new TextureMipInfo(mips[i].SizeX, mips[i].SizeY);

        // Largest readable mip within the cap: inline payloads, provider-backed mips and
        // generic external .ubulk files all resolve through TextureMipSource.
        foreach (var index in TextureMipSource.SelectMipCandidates(infos, maxMipSize))
        {
            var bytes = TextureMipSource.ReadMipBytes(texture, mips[index], index, provider);
            if (bytes is not { Length: > 0 }) continue;
            return DecodeMip(texture, mips[index], bytes);
        }
        return null;
    }

    /// <summary>Decodes already-read mip bytes (same format/channel contract as
    /// <see cref="Decode"/>). Throws for unsupported formats like the former path.</summary>
    public static DecodedTexture? DecodeMip(UTexture texture, FTexture2DMipMap mip, byte[] bytes)
    {
        if (texture.PlatformData is { FirstMipToSerialize: >= 0, VTData: { } vt } && vt.IsInitialized())
            throw new NotSupportedException("virtual textures are not supported without CUE4Parse-Conversion");

        var format = texture.Format;
        if (bytes is not { Length: > 0 })
            throw new ParserException("Supplied MipMap is null or has empty data!");
        if (!PixelFormatUtils.PixelFormats.TryGetValue(format, out var formatInfo) ||
            !formatInfo.Supported || formatInfo.BlockBytes == 0)
            throw new NotImplementedException($"The supplied pixel format {format} is not supported!");

        var sizeX = mip.SizeX;
        var sizeY = mip.SizeY;
        // Block-compressed formats (BC/DXT and ASTC) are decoded per block: align the
        // dimensions to the format's block size so the decoders always see whole blocks.
        if (formatInfo.BlockSizeX > 1 || formatInfo.BlockSizeY > 1)
        {
            sizeX = Align(sizeX, Math.Max(1, formatInfo.BlockSizeX));
            sizeY = Align(sizeY, Math.Max(1, formatInfo.BlockSizeY));
        }

        if (texture.PlatformData?.PixelFormat?.EndsWith("_crunched", StringComparison.OrdinalIgnoreCase) == true)
            throw new NotSupportedException("crunched textures are not supported without CUE4Parse-Conversion");

        DecodeBytes(bytes, sizeX, sizeY, formatInfo, texture.IsNormalMap, out var data, out var pixelFormat);
        return new DecodedTexture(sizeX, sizeY, pixelFormat, data);
    }

    private static void DecodeBytes(byte[] bytes, int sizeX, int sizeY, FPixelFormatInfo formatInfo,
        bool isNormalMap, out byte[] data, out EPixelFormat pixelFormat)
    {
        data = bytes;
        pixelFormat = formatInfo.UnrealFormat;

        switch (formatInfo.UnrealFormat)
        {
            case EPixelFormat.PF_DXT1:
                Bc1.Decompress<ColorRGBA<byte>, byte>(bytes, sizeX, sizeY, out data);
                pixelFormat = EPixelFormat.PF_R8G8B8A8;
                break;
            case EPixelFormat.PF_DXT3:
                Bc2.Decompress<ColorRGBA<byte>, byte>(bytes, sizeX, sizeY, out data);
                pixelFormat = EPixelFormat.PF_R8G8B8A8;
                break;
            case EPixelFormat.PF_DXT5:
                Bc3.Decompress<ColorRGBA<byte>, byte>(bytes, sizeX, sizeY, out data);
                pixelFormat = EPixelFormat.PF_R8G8B8A8;
                break;
            case EPixelFormat.PF_ASTC_4x4:
            case EPixelFormat.PF_ASTC_6x6:
            case EPixelFormat.PF_ASTC_8x8:
            case EPixelFormat.PF_ASTC_10x10:
            case EPixelFormat.PF_ASTC_12x12:
            case EPixelFormat.PF_ASTC_8x5:
            case EPixelFormat.PF_ASTC_8x6:
            case EPixelFormat.PF_ASTC_10x8:
                AstcDecoder.DecodeASTC<ColorRGBA<byte>, byte>(bytes, sizeX, sizeY,
                    formatInfo.BlockSizeX, formatInfo.BlockSizeY, out data);
                pixelFormat = EPixelFormat.PF_R8G8B8A8;
                if (isNormalMap)
                {
                    for (var i = 0; i < sizeX * sizeY * 4; i += 4)
                        data[i + 2] = GetZNormal(data[i], data[i + 1]);
                }
                break;
            case EPixelFormat.PF_BC4:
                Bc4.Decompress<ColorBGRA<byte>, byte>(bytes, sizeX, sizeY, out data);
                // AssetRipper writes the single channel into R; the former decoder
                // produced a grey BGRA image. Replicate that for --maptex output.
                for (var i = 0; i < sizeX * sizeY; i++)
                {
                    var gray = data[i * 4 + 2];
                    data[i * 4] = gray;
                    data[i * 4 + 1] = gray;
                }
                pixelFormat = EPixelFormat.PF_B8G8R8A8;
                break;
            case EPixelFormat.PF_BC5:
                Bc5.Decompress<ColorBGRA<byte>, byte>(bytes, sizeX, sizeY, out data);
                for (var i = 0; i < sizeX * sizeY; i++)
                    data[i * 4] = GetZNormal(data[i * 4 + 2], data[i * 4 + 1]);
                pixelFormat = EPixelFormat.PF_B8G8R8A8;
                break;
            case EPixelFormat.PF_BC6H:
                Bc6h.Decompress<ColorRGBA<byte>, byte>(bytes, sizeX, sizeY, false, out data);
                pixelFormat = EPixelFormat.PF_R8G8B8A8;
                break;
            case EPixelFormat.PF_BC6H_Signed:
                Bc6h.Decompress<ColorRGBA<byte>, byte>(bytes, sizeX, sizeY, true, out data);
                pixelFormat = EPixelFormat.PF_R8G8B8A8;
                break;
            case EPixelFormat.PF_BC7:
                Bc7.Decompress<ColorRGBA<byte>, byte>(bytes, sizeX, sizeY, out data);
                pixelFormat = EPixelFormat.PF_R8G8B8A8;
                break;
            case EPixelFormat.PF_ETC1:
                EtcDecoder.DecompressETC<ColorRGBA<byte>, byte>(bytes, sizeX, sizeY, out data);
                pixelFormat = EPixelFormat.PF_R8G8B8A8;
                break;
            case EPixelFormat.PF_ETC2_RGB:
                EtcDecoder.DecompressETC2<ColorRGBA<byte>, byte>(bytes, sizeX, sizeY, out data);
                pixelFormat = EPixelFormat.PF_R8G8B8A8;
                break;
            case EPixelFormat.PF_ETC2_RGBA:
                EtcDecoder.DecompressETC2A8<ColorRGBA<byte>, byte>(bytes, sizeX, sizeY, out data);
                pixelFormat = EPixelFormat.PF_R8G8B8A8;
                break;
            case EPixelFormat.PF_ETC2_R11:
            case EPixelFormat.PF_ETC2_R11_EAC:
                EtcDecoder.DecompressEACRUnsigned<ColorRGBA<byte>, byte>(bytes, sizeX, sizeY, out data);
                pixelFormat = EPixelFormat.PF_R8G8B8A8;
                break;
            case EPixelFormat.PF_ETC2_RG11_EAC:
                EtcDecoder.DecompressEACRGUnsigned<ColorRGBA<byte>, byte>(bytes, sizeX, sizeY, out data);
                pixelFormat = EPixelFormat.PF_R8G8B8A8;
                break;
            case EPixelFormat.PF_PVRTC2:
                PvrtcDecoder.DecompressPVRTC<ColorRGBA<byte>, byte>(bytes, sizeX, sizeY, true, out data);
                pixelFormat = EPixelFormat.PF_R8G8B8A8;
                break;
            case EPixelFormat.PF_PVRTC4:
                PvrtcDecoder.DecompressPVRTC<ColorRGBA<byte>, byte>(bytes, sizeX, sizeY, false, out data);
                pixelFormat = EPixelFormat.PF_R8G8B8A8;
                break;
            case EPixelFormat.PF_B4G4R4A4:
                data = DecodeB4G4R4A4(bytes, sizeX, sizeY);
                pixelFormat = EPixelFormat.PF_B8G8R8A8;
                break;
            case EPixelFormat.PF_A2B10G10R10:
                data = DecodeA2B10G10R10(bytes, sizeX, sizeY);
                pixelFormat = EPixelFormat.PF_R8G8B8A8;
                break;
            // Raw formats: keep the source data and format.
            case EPixelFormat.PF_A8R8G8B8:
            case EPixelFormat.PF_B8G8R8A8:
            case EPixelFormat.PF_V8U8:
            case EPixelFormat.PF_G8:
            case EPixelFormat.PF_A32B32G32R32F:
            case EPixelFormat.PF_FloatRGB:
            case EPixelFormat.PF_FloatRGBA:
            case EPixelFormat.PF_R32_FLOAT:
            case EPixelFormat.PF_G16R16F:
            case EPixelFormat.PF_G16R16:
            case EPixelFormat.PF_G32R32F:
            case EPixelFormat.PF_A16B16G16R16:
            case EPixelFormat.PF_R16F:
            case EPixelFormat.PF_G16:
            case EPixelFormat.PF_R32G32B32F:
                break;
            case EPixelFormat.PF_R16F_FILTER:
                pixelFormat = EPixelFormat.PF_R16F;
                break;
            case EPixelFormat.PF_G16R16F_FILTER:
                pixelFormat = EPixelFormat.PF_G16R16F;
                break;
            default:
                throw new NotImplementedException($"Unknown pixel format: {formatInfo.UnrealFormat}");
        }
    }

    /// <summary>Integer approximation of the Z component of a tangent-space normal
    /// (same formula as the former CUE4Parse-Conversion BCDecoder).</summary>
    private static byte GetZNormal(byte x, byte y)
    {
        var zval = 4 * (y * (255 - y) + x * (255 - x)) - 65025;
        if (zval <= 0) return 128;
        var sqrt = (int) Math.Sqrt(zval * 16130 + 9999);
        return (byte) ((((sqrt << 8) + sqrt) >> 16) + 128);
    }

    private static byte[] DecodeB4G4R4A4(byte[] input, int sizeX, int sizeY)
    {
        var pixelCount = sizeX * sizeY;
        if (input.Length < pixelCount * 2)
            throw new ArgumentException($"Input length {input.Length} is smaller than expected size {pixelCount * 2}");
        var output = new byte[pixelCount * 4];
        for (var i = 0; i < pixelCount; i++)
        {
            var value = BinaryPrimitives.ReadUInt16LittleEndian(input.AsSpan(i * 2, 2));
            var packed = (uint) ((value & 0x000F) << 4 | (value & 0x00F0) << 8 |
                                 (value & 0x0F00) << 12 | (value & 0xF000) << 16);
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(i * 4, 4), packed);
        }
        return output;
    }

    private static byte[] DecodeA2B10G10R10(byte[] input, int sizeX, int sizeY)
    {
        var pixelCount = sizeX * sizeY;
        if (input.Length < pixelCount * 4)
            throw new ArgumentException($"Input length {input.Length} is smaller than expected size {pixelCount * 4}");
        var output = new byte[pixelCount * 4];
        for (var i = 0; i < pixelCount; i++)
        {
            var value = BinaryPrimitives.ReadUInt32LittleEndian(input.AsSpan(i * 4, 4));
            var packed = (uint) ((value >> 2) & 0xFF | (value >> 4) & 0xFF00 |
                                 (value >> 6) & 0xFF0000 | ((value >> 30) * 85) << 24);
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(i * 4, 4), packed);
        }
        return output;
    }

    private static int Align(int value, int alignment) => (value + alignment - 1) / alignment * alignment;
}
