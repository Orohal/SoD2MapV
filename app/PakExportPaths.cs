using System;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Pak;
using CUE4Parse.UE4.Pak.Objects;

namespace SoD2MapViewer;

public sealed record PakExportPath(string MountPoint, string RelativePath);

/// <summary>Resolves the pak mount point and strip path used by the export writer.</summary>
public static class PakExportPaths
{
    public static PakExportPath Resolve(
        DefaultFileProvider? provider,
        string gamePath,
        string notInsideMessage = "map is not inside a pak",
        string? overridePakPath = null,
        string? loadedPakPath = null,
        string? preferredPakPath = null)
    {
        var pe = (provider is null ? null : MapLoader.SelectPakEntry(provider, gamePath, overridePakPath, preferredPakPath ?? loadedPakPath))
            ?? throw new InvalidOperationException(notInsideMessage);
        var mp = ((PakFileReader)pe.Vfs).MountPoint;
        var mountPoint = mp.StartsWith("../") ? mp : "../../../" + mp;
        return new PakExportPath(mountPoint, PakWriter.StripMount(gamePath, mp));
    }
}
