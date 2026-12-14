using System;
using System.Collections.Generic;
using System.IO;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Pak.Objects;
using CUE4Parse.UE4.Readers;

namespace SoD2MapViewer;

/// <summary>Minimal mip shape for the pure candidate selection.</summary>
public readonly record struct TextureMipInfo(int SizeX, int SizeY);

/// <summary>
/// Resolves texture mip payloads that a cooked package keeps outside the uasset/uexp:
/// generic <c>.ubulk</c> files are pak entries next to the package, and the mip header
/// carries the offset/size inside that file. CUE4Parse already resolves inline payloads
/// and the Landscape/Oodle texture storage providers; this service adds the generic
/// <c>.ubulk</c> fallback on top. WinForms-free, no state - safe on the asset worker thread.
/// </summary>
public static class TextureMipSource
{
    /// <summary>
    /// Ordered mip positions to try for a size cap: original order (largest mip first),
    /// mips above the cap and mips with non-positive dimensions skipped.
    /// </summary>
    public static int[] SelectMipCandidates(IReadOnlyList<TextureMipInfo> mips, int maxSize)
    {
        if (mips is null || mips.Count == 0 || maxSize <= 0) return Array.Empty<int>();
        var result = new List<int>(mips.Count);
        for (var i = 0; i < mips.Count; i++)
        {
            var mip = mips[i];
            if (mip.SizeX <= 0 || mip.SizeY <= 0) continue;
            if (Math.Max(mip.SizeX, mip.SizeY) > maxSize) continue;
            result.Add(i);
        }
        return result.ToArray();
    }

    /// <summary>
    /// Pure bounds guard for a payload slice: the range must be non-empty and lie fully
    /// inside the archive (no overflow, no negative offsets).
    /// </summary>
    public static bool IsRangeValid(long offset, long size, long archiveLength)
        => offset >= 0 && size > 0 && archiveLength >= 0
           && offset <= archiveLength && size <= archiveLength - offset;

    /// <summary>
    /// Returns the raw mip bytes or null. Order: data CUE4Parse can already resolve
    /// (inline payload, Landscape/Oodle provider), then the generic external <c>.ubulk</c>.
    /// Never throws for a single unreadable mip.
    /// </summary>
    public static byte[]? ReadMipBytes(UTexture texture, FTexture2DMipMap mip, int mipIndex,
        IFileProvider? provider)
    {
        if (texture is null || mip is null) return null;
        try
        {
            if (mip.EnsureValidBulkData(texture.MipDataProvider, mipIndex))
            {
                var data = mip.BulkData?.Data;
                if (data is { Length: > 0 }) return data;
            }
        }
        catch
        {
            // Provider-backed payload failed -> try the generic .ubulk below.
        }
        try
        {
            return ReadExternalMip(texture, mip, provider);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Reads one mip from the package's external <c>.ubulk</c> pak entry using the
    /// offset/size from the mip's bulk header. Returns null when the entry, the reader
    /// or a valid range is missing.
    /// </summary>
    public static byte[]? ReadExternalMip(UTexture texture, FTexture2DMipMap mip,
        IFileProvider? provider)
    {
        if (provider is null || texture is null || mip is null) return null;
        var bulk = mip.BulkData;
        if (bulk is null) return null;
        var header = bulk.Header;
        var size = header.SizeOnDisk;
        if (size == 0 || size > int.MaxValue) return null;
        // Only mips that really point outside the package may be read from .ubulk; an inline
        // mip with broken data must not be satisfied from an unrelated bulk range.
        var flags = header.BulkDataFlags;
        if (!flags.HasFlag(EBulkDataFlags.BULKDATA_PayloadInSeperateFile)
            && !flags.HasFlag(EBulkDataFlags.BULKDATA_OptionalPayload)
            && !flags.HasFlag(EBulkDataFlags.BULKDATA_MemoryMappedPayload)) return null;

        foreach (var path in ExternalBulkPaths(texture))
        {
            if (!provider.TryGetGameFile(path, out var file)) continue;

            // 1) Fast path: the pak reader returns exactly the requested mip window when it
            // can decode the compression blocks in isolation. The header range must still
            // lie inside the file; an invalid range falls through to the linked fallback.
            if (IsRangeValid(header.OffsetInFile, size, file.Size)
                && file.TryCreateReader(out var reader, header))
            {
                using (reader)
                {
                    var window = ReadWindow(reader, header);
                    if (window is not null) return window;
                }
            }

            // 2) SoD2 paks use linked LZ4 blocks: a window that starts mid-entry cannot be
            // decoded block-wise. Decode the whole .ubulk entry and slice the mip range.
            if (provider is DefaultFileProvider defaultProvider
                && file is FPakEntry pakEntry
                && Lz4Linked.NeedsLinkedDecode(pakEntry))
            {
                var full = Lz4Linked.Decode(defaultProvider, pakEntry);
                if (IsRangeValid(header.OffsetInFile, size, full.Length))
                    return full.AsSpan((int) header.OffsetInFile, (int) size).ToArray();
            }
        }
        return null;
    }

    /// <summary>Reads the mip slice from an already-created archive. A reader created with
    /// the mip header already contains only that window (position 0); a reader over the
    /// whole file still needs the header offset.</summary>
    private static byte[]? ReadWindow(FArchive reader, FByteBulkDataHeader header)
    {
        var size = header.SizeOnDisk;
        long position;
        if (reader.Length == size) position = 0;
        else if (IsRangeValid(header.OffsetInFile, size, reader.Length)) position = header.OffsetInFile;
        else return null;
        reader.Position = position;
        var data = reader.ReadBytes((int) size);
        return data.Length == (int) size ? data : null;
    }

    /// <summary>Candidate pak paths of the package's <c>.ubulk</c> file (package name
    /// without extension, plus the archive name when it differs).</summary>
    public static IEnumerable<string> ExternalBulkPaths(UTexture texture)
    {
        var owner = texture?.Owner;
        if (owner is null) yield break;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var name = owner.Name;
        if (!string.IsNullOrEmpty(name))
        {
            var path = Path.ChangeExtension(name, ".ubulk");
            if (seen.Add(path)) yield return path;
        }
        var archiveName = owner.ArchiveName;
        if (!string.IsNullOrEmpty(archiveName))
        {
            var path = Path.ChangeExtension(archiveName, ".ubulk");
            if (seen.Add(path)) yield return path;
        }
    }
}
