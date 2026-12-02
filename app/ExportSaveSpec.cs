namespace SoD2MapViewer;

/// <summary>WinForms-free inputs for the "Save mod pak" dialog of MainForm.ExportModPakAsync.</summary>
public sealed record ExportSaveSpec(string Title, string Filter, string FileName, bool IsChunkPatch);

public static class ExportSaveSpecBuilder
{
    public static ExportSaveSpec Build(string mapPath)
    {
        var mapName = Path.GetFileNameWithoutExtension(mapPath);
        var chunkPak = MapChunk.GetChunkPakFileName(mapPath);
        return new ExportSaveSpec(
            "Save mod pak",
            "PAK archive (*.pak)|*.pak",
            chunkPak ?? $"mod_{mapName}_P.pak",
            chunkPak != null);
    }
}
