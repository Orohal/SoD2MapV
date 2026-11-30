using System;
using System.Globalization;
using System.IO;

namespace SoD2MapViewer;

/// <summary>
/// Atomic file replacement with an explicit backup and automatic rollback.
/// Used for savegame writes so an interrupted copy can never leave a corrupt .sav.
/// </summary>
internal static class SafeFile
{
    /// <summary>Builds a collision-free backup name (milliseconds + random suffix).</summary>
    public static string UniqueBackupPath(string target, string backupDirectory)
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        return Path.Combine(backupDirectory,
            Path.GetFileName(target) + ".bak-" + stamp + "-" + Guid.NewGuid().ToString("N")[..8]);
    }

    /// <summary>
    /// Replaces <paramref name="target"/> with <paramref name="source"/> atomically
    /// (NTFS File.Replace on the same volume) and keeps the original at
    /// <paramref name="backup"/>. On any failure the original is restored.
    /// </summary>
    public static void ReplaceWithBackup(string source, string target, string backup)
    {
        if (!File.Exists(source)) throw new FileNotFoundException("source file missing", source);
        if (!File.Exists(target)) throw new FileNotFoundException("target file missing", target);
        // Never treat a leftover backup as the backup for this write: a rollback would
        // restore the wrong state. Callers must generate a unique backup path.
        if (File.Exists(backup))
            throw new IOException($"backup already exists: {backup}");

        var dir = Path.GetDirectoryName(Path.GetFullPath(target))!;
        var staged = Path.Combine(dir, "." + Path.GetFileName(target) + ".stage-" + Guid.NewGuid().ToString("N"));
        var backupCreated = false;
        try
        {
            // 1) keep an explicit, unique backup before touching the target
            File.Copy(target, backup, overwrite: false);
            backupCreated = true;

            // 2) stage the new file on the SAME volume so File.Replace stays atomic
            File.Copy(source, staged, overwrite: false);

            // 3) atomic swap (no backup argument — we already made one)
            File.Replace(staged, target, null, ignoreMetadataErrors: true);
        }
        catch
        {
            // rollback only from a backup created by THIS call, never from a stale one
            if (backupCreated)
                try { File.Copy(backup, target, overwrite: true); }
                catch { /* keep the original exception */ }
            throw;
        }
        finally
        {
            try { if (File.Exists(staged)) File.Delete(staged); }
            catch { }
        }
    }

    /// <summary>Writes bytes atomically (stage in the target directory, then replace/move).
    /// No backup — used for CLI output files, unlike the savegame dialogs.</summary>
    public static void WriteAtomicBytes(string path, byte[] content)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(dir);
        var staged = Path.Combine(dir, "." + Path.GetFileName(path) + ".stage-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllBytes(staged, content);
            if (File.Exists(path)) File.Replace(staged, path, null, ignoreMetadataErrors: true);
            else File.Move(staged, path);
        }
        finally
        {
            try { if (File.Exists(staged)) File.Delete(staged); }
            catch { }
        }
    }

    /// <summary>Writes text atomically (stage in the target directory, then replace/move).</summary>
    public static void WriteAtomicText(string path, string content)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(dir);
        var staged = Path.Combine(dir, "." + Path.GetFileName(path) + ".stage-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllText(staged, content);
            if (File.Exists(path)) File.Replace(staged, path, null, ignoreMetadataErrors: true);
            else File.Move(staged, path);
        }
        finally
        {
            try { if (File.Exists(staged)) File.Delete(staged); }
            catch { }
        }
    }
}
