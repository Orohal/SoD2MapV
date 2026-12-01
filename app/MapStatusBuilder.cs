using System;
using System.IO;

namespace SoD2MapViewer;

public sealed record MapStatusInput(
    string MapPath,
    int TotalExports,
    int ObjectCount,
    int FailedExports,
    long LoadMs,
    string RegionDisplay,
    string BgAsset,
    bool HasWorldTileOffset,
    float WorldTileOffsetX,
    float WorldTileOffsetY,
    bool HasBgMap,
    float WorldX0, float WorldX1, float WorldY0, float WorldY1,
    string? Error);

/// <summary>Builds the status-bar text for the currently loaded map (SetMap path).</summary>
public static class MapStatusBuilder
{
    public static string Build(MapStatusInput input)
    {
        var ok = input.Error == null;
        // The source model stores the offsets as int cm; keep its integer-division semantics.
        int offsetXCm = (int)input.WorldTileOffsetX;
        int offsetYCm = (int)input.WorldTileOffsetY;
        if (input.HasBgMap)
            return $"map: {Path.GetFileName(input.MapPath)}  |  exports: {input.TotalExports:N0}  objects: {input.ObjectCount:N0}  " +
                   $"without position: {Math.Max(0, input.FailedExports):N0}  parse time: {input.LoadMs} ms  " +
                   $"|  Hintergrund: {input.RegionDisplay} ({input.BgAsset})  WorldRect X {input.WorldX0:0}..{input.WorldX1:0} Y {input.WorldY0:0}..{input.WorldY1:0}  " +
                   $"Verankerung: automatisch" +
                   (input.HasWorldTileOffset ? $" (Tile-Offset {offsetXCm / 100:0.#},{offsetYCm / 100:0.#} m)" : "") +
                   (ok ? "" : $"  |  ERROR: {input.Error}") +
                   (ok && !input.HasWorldTileOffset && input.MapPath.Contains("maps/", StringComparison.OrdinalIgnoreCase)
                       ? "  |  kein Kachel-Offset (kein WorldTileInfo) — Hintergrund evtl. versetzt"
                       : "");
        return $"map: {Path.GetFileName(input.MapPath)}  |  {input.ObjectCount:N0} Objekte  |  Hintergrund: {input.RegionDisplay} ({input.BgAsset})" +
               (ok ? "" : $"  |  ERROR: {input.Error}");
    }
}
