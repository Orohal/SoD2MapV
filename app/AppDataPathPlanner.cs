using System;
using System.IO;

namespace SoD2MapViewer;

public sealed record AppDataPathDecision(string Path, bool MigrateFromBaseDirectory, string Reason);

public static class AppDataPathPlanner
{
    public const string AppFolder = "SoD2MapViewer";

    public static AppDataPathDecision Resolve(
        string localAppDataDir, string baseDirectory, string fileName, Func<string, bool> exists)
    {
        string local = CombineSafe(localAppDataDir, AppFolder, fileName);
        string basePath = CombineSafe(baseDirectory, fileName);
        var probe = exists ?? (_ => false);

        bool hasLocal = SafeExists(probe, local);
        if (hasLocal)
            return new AppDataPathDecision(local, false, "existing-local");

        bool hasBase = SafeExists(probe, basePath);
        if (hasBase)
            return new AppDataPathDecision(local, true, "migrate-from-base");

        return new AppDataPathDecision(local, false, "new-local");
    }

    private static string CombineSafe(string dir, string fileName)
    {
        dir ??= string.Empty;
        fileName ??= string.Empty;
        if (dir.Length == 0) return fileName;
        if (fileName.Length == 0) return dir;
        try { return Path.Combine(dir, fileName); }
        catch { return fileName; }
    }

    private static string CombineSafe(string localAppDataDir, string appFolder, string fileName)
    {
        localAppDataDir ??= string.Empty;
        fileName ??= string.Empty;
        if (localAppDataDir.Length == 0) return CombineSafe(appFolder, fileName);
        try { return Path.Combine(localAppDataDir, appFolder, fileName); }
        catch { return CombineSafe(appFolder, fileName); }
    }

    private static bool SafeExists(Func<string, bool> exists, string path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        try { return exists(path); }
        catch { return false; }
    }
}