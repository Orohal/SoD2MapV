namespace SoD2MapViewer;

public sealed record ExportSummaryInput(
    string PakPath,
    bool IsChunkPatch,
    string? TgcPakPath,
    int? CookedPatched,
    int? CookedMissing,
    IReadOnlyList<(string Path, byte[] Data)> SiteMaps,
    int EditedCount,
    int FailureCount,
    IReadOnlyList<string> Failures,
    int Carried,
    ExportPakHistory? ExistingHistory = null);

public sealed record ExportSummary(string Message, string Title, bool HasWarnings);

public static class ExportSummaryBuilder
{
    public static ExportSummary Build(ExportSummaryInput input)
    {
        var installHint = input.IsChunkPatch
            ? "To use it in the game, copy the file into the game's Content\\Paks folder as a chunk patch\n" +
              "(same folder as pakchunk*.pak, e.g. <game>\\StateOfDecay2\\Content\\Paks).\n" +
              "Use the exact chunk-patch filename so SoD2 loads it for this map tile.\n" +
              (input.TgcPakPath != null
                ? $"Copy BOTH files: the map patch AND '{MapChunk.GetTgcChunkPakFileName()}' (tag database JSON + cooked asset, chunk 1095).\n"
                : "") +
              "Remove the file(s) again to revert."
            : "To use it in the game, copy the file to:\n" +
              "%LocalAppData%\\StateOfDecay2\\Saved\\Paks\n" +
              "(Steam/Epic mod folder — Win+R: %LocalAppData%\\StateOfDecay2\\Saved\\Paks)";

        var message =
            $"Mod pak written:\n{input.PakPath}\n" +
            (input.TgcPakPath != null ? $"\nTag database patch (site box/rooms/containers follow the building):\n{input.TgcPakPath}" +
                (input.CookedPatched != null ? $"\n  cooked asset: {input.CookedPatched} position(s) shifted{(input.CookedMissing > 0 ? $", {input.CookedMissing} not found (check status bar)" : "")}" : "") : "") +
            (input.SiteMaps.Count > 0 ? $"\nAuto multi-map: {input.SiteMaps.Count} region site map(s) patched (map markers follow):\n{string.Join("\n", input.SiteMaps.Select(m => Path.GetFileName(m.Path)))}\n" : "") +
            $"\nObjects modified: {input.EditedCount - input.FailureCount:N0} / {input.EditedCount:N0}\n" +
            (input.Carried > 0 ? $"\nAttached child actor(s) left to follow their building (doors/terminals/containers): {input.Carried}\n" : "") +
            (input.ExistingHistory != null &&
             (input.ExistingHistory.DeletedNames.Count > 0 || input.ExistingHistory.MovedNames.Count > 0)
                ? $"\nBereits in dieser Pak verändert (vor diesem Export): {input.ExistingHistory.DeletedNames.Count} gelöscht, {input.ExistingHistory.MovedNames.Count} verschoben: {FormatHistoryNames(input.ExistingHistory)}\n"
                : "") +
            (input.FailureCount > 0
                ? "\nUn-patched (stayed at original position):\n" + string.Join("\n", input.Failures.Take(8)) + (input.FailureCount > 8 ? $"\n... and {input.FailureCount - 8} more" : "")
                : "") +
            "\n\n" + installHint + "\n\n" +
            "The '_P' suffix makes the game prefer this pak over the original map.";

        var hasWarnings = input.FailureCount > 0;
        var title = hasWarnings ? "Export complete (with warnings)" : "Export complete";
        return new ExportSummary(message, title, hasWarnings);
    }

    private static string FormatHistoryNames(ExportPakHistory history)
    {
        var parts = new List<string>();
        if (history.DeletedNames.Count > 0)
        {
            var shown = history.DeletedNames.Take(10).ToList();
            var s = string.Join(", ", shown);
            if (history.DeletedNames.Count > 10)
                s += $", ... und {history.DeletedNames.Count - 10} weitere";
            parts.Add(s);
        }
        if (history.MovedNames.Count > 0)
        {
            var shown = history.MovedNames.Take(10).ToList();
            var s = string.Join(", ", shown);
            if (history.MovedNames.Count > 10)
                s += $", ... und {history.MovedNames.Count - 10} weitere";
            parts.Add(s);
        }
        return string.Join(" | ", parts);
    }
}
