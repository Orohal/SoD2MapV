using System;
using System.Collections.Generic;
using CUE4Parse.FileProvider;

namespace SoD2MapViewer;

public sealed record CookedTagsPatch(string Path, byte[] Data, int Patched, int Missing);
public sealed record CookedTagsPatchResult(CookedTagsPatch? Patch, string? Status);

public static class CookedTagsPatchService
{
    public static CookedTagsPatchResult Build(
        bool mapReady,
        string? mapPath,
        DefaultFileProvider? provider,
        Func<string, byte[]> readMapBytes,
        IReadOnlyList<TgcPatcher.PositionShift> shifts)
    {
        if (!mapReady || provider == null || mapPath == null) return new CookedTagsPatchResult(null, null);
        var tgcPath = TgcPatcher.FindTgcPath(provider, mapPath);
        if (tgcPath == null) return new CookedTagsPatchResult(null, null);
        var cookedPath = TgcPatcher.FindCookedTagsPath(provider, tgcPath);
        if (cookedPath == null) return new CookedTagsPatchResult(null, null);

        try
        {
            var data = readMapBytes(cookedPath);
            var (patched, missing) = TgcPatcher.PatchCookedTags(data, shifts);
            if (patched == 0)
            {
                return new CookedTagsPatchResult(
                    null,
                    $"cooked tag database patch skipped: no position matched ({missing} missing)");
            }

            var patch = new CookedTagsPatch(cookedPath, data, patched, missing);
            if (missing > 0)
            {
                return new CookedTagsPatchResult(
                    patch,
                    $"cooked tag database: {patched} position(s) patched, {missing} not found");
            }

            return new CookedTagsPatchResult(patch, null);
        }
        catch (Exception e)
        {
            return new CookedTagsPatchResult(null, $"cooked tag database patch skipped: {e.Message}");
        }
    }
}
