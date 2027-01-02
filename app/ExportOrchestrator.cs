using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CUE4Parse.FileProvider;

namespace SoD2MapViewer;

public sealed record ExportRequest(
    string? MapPath,
    string? MapError,
    IReadOnlyList<MapObject> Objects,
    DefaultFileProvider? Provider,
    Func<string, byte[]> ReadMapBytes,
    Func<string, PakExportPath> ResolveExportPath,
    Func<(string Path, byte[] Data, List<TgcPatcher.MarkerMove> Markers, List<TgcPatcher.PositionShift> Shifts)?> BuildTgcPatch,
    Func<IReadOnlyList<TgcPatcher.MarkerMove>, Task<IReadOnlyList<(string Path, byte[] Data)>>> BuildSitesUmapPatches,
    Func<IReadOnlyList<TgcPatcher.PositionShift>, (string Path, byte[] Data, int Patched, int Missing)?> BuildCookedTagsPatch,
    Action<string, string, IEnumerable<PakWriter.Entry>> WritePak,
    Action<string, IReadOnlyList<(string Path, byte[] Data)>, string> WriteTgcPak,
    Action<IReadOnlyList<EditJournalEntry>>? RecordEdits = null);
public sealed record ExportUiPorts(
    Action<string, string> ShowInfo,
    Action<string, string> ShowError,
    Func<string, string, bool> ConfirmPatchFailures,
    Func<ExportSaveSpec, string?> PickSavePath,
    Action<string> SetStatus,
    Action SetExportBaseline,
    Action<string, string, bool> ShowSummary);

public enum ExportOutcomeKind
{
    NoMap,
    NoEdits,
    ReadFailed,
    FailuresRejected,
    PathFailed,
    SaveCancelled,
    WriteFailed,
    Success,
}

public sealed record ExportOutcome(ExportOutcomeKind Kind);

/// <summary>
/// WinForms-free export orchestration. Mirrors MainForm.ExportModPakAsync flow:
/// guards, read/patch, P02 failure confirmation, path resolve, save dialog, pak writes,
/// baseline, status, and summary. UI and file-system side effects are injected as ports.
/// </summary>
public static class ExportOrchestrator
{
    public static async Task<ExportOutcome> RunAsync(ExportRequest request, ExportUiPorts ui)
    {
        if (request.MapPath == null || request.MapError != null)
        {
            ui.ShowInfo("Load a map first.", "Export");
            return new ExportOutcome(ExportOutcomeKind.NoMap);
        }

        // Already-deleted objects (loaded from a _P pak with Z=-5000000) are already baked
        // into the map data; re-patching them is unnecessary and would only risk failures.
        // Only objects deleted THIS session (OrigZ != DeleteFarAwayCm) need patching.
        var edited = request.Objects.Where(o =>
            o.Edited || o.EditedRotation || o.EditedScale ||
            (o.Deleted && !(MathF.Abs(o.OrigZ - UmapPatcher.DeleteFarAwayCm) < 1f))).ToList();
        if (edited.Count == 0)
        {
            ui.ShowInfo(
                "No objects were moved, rotated, scaled, or deleted. Enable editing, modify an object, then export.",
                "Export");
            return new ExportOutcome(ExportOutcomeKind.NoEdits);
        }

        byte[] data;
        try
        {
            data = request.ReadMapBytes(request.MapPath);
        }
        catch (Exception e)
        {
            ui.ShowError("Failed to read map bytes:\n" + e.Message, "Export");
            return new ExportOutcome(ExportOutcomeKind.ReadFailed);
        }

        var patchResult = UmapEditPatchService.ApplyEdits(data, edited, request.Objects);
        var failures = patchResult.Failures;
        var warnings = patchResult.Warnings;
        var carried = patchResult.Carried;

        var issues = ExportIssueReporter.Build(warnings, failures);
        foreach (var line in issues.WarningStatusLines) ui.SetStatus(line);

        if (issues.FailureDialogMessage != null)
        {
            // P02: never write a silently incomplete mod pak
            var answer = ui.ConfirmPatchFailures(issues.FailureDialogMessage, "Export – Patch-Fehler");
            if (!answer) return new ExportOutcome(ExportOutcomeKind.FailuresRejected);
            ui.SetStatus(issues.FailureStatusMessage!);
        }

        string mountPoint, rel;
        try
        {
            var exportPath = request.ResolveExportPath(request.MapPath);
            mountPoint = exportPath.MountPoint;
            rel = exportPath.RelativePath;
        }
        catch (Exception e)
        {
            ui.ShowError("Failed to resolve pak mount point:\n" + e.Message, "Export");
            return new ExportOutcome(ExportOutcomeKind.PathFailed);
        }

        var spec = ExportSaveSpecBuilder.Build(request.MapPath);
        var isChunkPatch = spec.IsChunkPatch;
        var savePath = ui.PickSavePath(spec);
        if (savePath == null) return new ExportOutcome(ExportOutcomeKind.SaveCancelled);

        try
        {
            // Site-aware tag database patch (outposts/bases follow their building)
            var tgcPatch = request.BuildTgcPatch();

            var entries = new List<PakWriter.Entry> { new() { Path = rel, Data = data } };

            // auto multi-map: moved site markers -> patch region site umap(s) into the same pak
            var siteMaps = await request.BuildSitesUmapPatches(tgcPatch?.Markers ?? new List<TgcPatcher.MarkerMove>());
            var sitePakEntries = SitePakEntryBuilder.Build(request.Provider, siteMaps);
            foreach (var msg in sitePakEntries.StatusMessages)
                ui.SetStatus(msg);
            entries.AddRange(sitePakEntries.Entries);

            ExportPakHistory? existingHistory = null;
            List<PakWriter.Entry> preservedEntries = new();
            if (File.Exists(savePath))
            {
                try { existingHistory = ExportPakHistoryReader.Read(savePath); }
                catch { existingHistory = null; }
                // Keep every .umap already exported into this chunk patch; only the
                // currently edited maps (entries) are replaced.
                preservedEntries = PakEntryPreserver.ReadExisting(savePath);
                entries = PakEntryPreserver.Merge(preservedEntries, entries);
            }

            request.WritePak(savePath, mountPoint, entries);

            string? tgcPakPath = null;
            int? cookedPatched = null, cookedMissing = null;
            if (tgcPatch != null)
            {
                var dir = Path.GetDirectoryName(savePath) ?? ".";
                var tgcEntries = new List<(string Path, byte[] Data)> { (tgcPatch.Value.Path, tgcPatch.Value.Data) };

                // cooked tag database: what the runtime actually loads — must carry the same shifts
                var cooked = request.BuildCookedTagsPatch(tgcPatch.Value.Shifts);
                if (cooked != null)
                {
                    tgcEntries.Add((cooked.Value.Path, cooked.Value.Data));
                    cookedPatched = cooked.Value.Patched;
                    cookedMissing = cooked.Value.Missing;
                }

                tgcPakPath = Path.Combine(dir, MapChunk.GetTgcChunkPakFileName());
                request.WriteTgcPak(dir, tgcEntries, mountPoint);
            }

            // Persist successful edits into the edit journal (port; no direct file access here).
            // Only kinds that actually patched are recorded; failures are excluded.
            var failedNames = new HashSet<string>(StringComparer.Ordinal);
            var failedKinds = new HashSet<(string Name, string Kind)>();
            foreach (var fn in failures)
            {
                var ci = fn.IndexOf(':');
                var name = ci >= 0 ? fn.Substring(0, ci).Trim() : fn.Trim();
                failedNames.Add(name);
                var rest = ci >= 0 ? fn.Substring(ci + 1).Trim() : string.Empty;
                var kind = rest.StartsWith("delete", StringComparison.OrdinalIgnoreCase) ? "delete"
                    : rest.StartsWith("move", StringComparison.OrdinalIgnoreCase) ? "move"
                    : rest.StartsWith("rotate", StringComparison.OrdinalIgnoreCase) ? "rotate"
                    : rest.StartsWith("scale", StringComparison.OrdinalIgnoreCase) ? "scale"
                    : rest;
                failedKinds.Add((name, kind));
            }
            var journalEntries = new List<EditJournalEntry>();
            foreach (var o in edited)
            {
                if (failedNames.Contains(o.Name)) continue;
                if (o.Deleted)
                {
                    if (failedKinds.Contains((o.Name, "delete"))) continue;
                    journalEntries.Add(new EditJournalEntry
                    {
                        MapPath = request.MapPath!,
                        ObjectName = o.Name,
                        Kind = "delete",
                        Original = new EditJournalTransform
                        {
                            X = o.OrigX, Y = o.OrigY, Z = o.OrigZ,
                            QX = o.OrigQX, QY = o.OrigQY, QZ = o.OrigQZ, QW = o.OrigQW,
                            SX = o.OrigSX, SY = o.OrigSY, SZ = o.OrigSZ,
                        },
                        Target = new EditJournalTransform
                        {
                            X = o.X, Y = o.Y, Z = UmapPatcher.DeleteFarAwayCm,
                            QX = o.QX, QY = o.QY, QZ = o.QZ, QW = o.QW,
                            SX = o.SX, SY = o.SY, SZ = o.SZ,
                        },
                        TimestampUtc = DateTime.UtcNow,
                    });
                }
                else
                {
                    if (o.Edited && !failedKinds.Contains((o.Name, "move")))
                    {
                        journalEntries.Add(new EditJournalEntry
                        {
                            MapPath = request.MapPath!,
                            ObjectName = o.Name,
                            Kind = "move",
                            Original = new EditJournalTransform
                            {
                                X = o.OrigX, Y = o.OrigY, Z = o.OrigZ,
                                QX = o.OrigQX, QY = o.OrigQY, QZ = o.OrigQZ, QW = o.OrigQW,
                                SX = o.OrigSX, SY = o.OrigSY, SZ = o.OrigSZ,
                            },
                            Target = new EditJournalTransform
                            {
                                X = o.X, Y = o.Y, Z = o.Z,
                                QX = o.QX, QY = o.QY, QZ = o.QZ, QW = o.QW,
                                SX = o.SX, SY = o.SY, SZ = o.SZ,
                            },
                            TimestampUtc = DateTime.UtcNow,
                        });
                    }
                    if (o.EditedRotation && !failedKinds.Contains((o.Name, "rotate")))
                    {
                        journalEntries.Add(new EditJournalEntry
                        {
                            MapPath = request.MapPath!,
                            ObjectName = o.Name,
                            Kind = "rotate",
                            Original = new EditJournalTransform
                            {
                                X = o.OrigX, Y = o.OrigY, Z = o.OrigZ,
                                QX = o.OrigQX, QY = o.OrigQY, QZ = o.OrigQZ, QW = o.OrigQW,
                                SX = o.OrigSX, SY = o.OrigSY, SZ = o.OrigSZ,
                            },
                            Target = new EditJournalTransform
                            {
                                X = o.X, Y = o.Y, Z = o.Z,
                                QX = o.QX, QY = o.QY, QZ = o.QZ, QW = o.QW,
                                SX = o.SX, SY = o.SY, SZ = o.SZ,
                            },
                            TimestampUtc = DateTime.UtcNow,
                        });
                    }
                    if (o.EditedScale && !failedKinds.Contains((o.Name, "scale")))
                    {
                        journalEntries.Add(new EditJournalEntry
                        {
                            MapPath = request.MapPath!,
                            ObjectName = o.Name,
                            Kind = "scale",
                            Original = new EditJournalTransform
                            {
                                X = o.OrigX, Y = o.OrigY, Z = o.OrigZ,
                                QX = o.OrigQX, QY = o.OrigQY, QZ = o.OrigQZ, QW = o.OrigQW,
                                SX = o.OrigSX, SY = o.OrigSY, SZ = o.OrigSZ,
                            },
                            Target = new EditJournalTransform
                            {
                                X = o.X, Y = o.Y, Z = o.Z,
                                QX = o.QX, QY = o.QY, QZ = o.QZ, QW = o.QW,
                                SX = o.SX, SY = o.SY, SZ = o.SZ,
                            },
                            TimestampUtc = DateTime.UtcNow,
                        });
                    }
                }
            }
            if (journalEntries.Count > 0)
                request.RecordEdits?.Invoke(journalEntries);

            // establish a new export baseline; dirty state is derived from this point onward
            // Keep the in-memory Orig* in sync with the now-exported pak bytes so a later
            // export in the same session (without a reload) does not try to re-patch objects
            // that are already baked into the _P pak (which would fail with "pattern not found").
            foreach (var o in edited)
            {
                if (failedNames.Contains(o.Name)) continue;
                if (o.Deleted)
                {
                    o.OrigZ = UmapPatcher.DeleteFarAwayCm;
                }
                else
                {
                    if (o.Edited) { o.OrigX = o.X; o.OrigY = o.Y; o.OrigZ = o.Z; }
                    if (o.EditedRotation) { o.OrigQX = o.QX; o.OrigQY = o.QY; o.OrigQZ = o.QZ; o.OrigQW = o.QW;
                        if (o.RotationStoredAsRotator) {
                            var (p, y, r) = UmapPatcher.QuatToRotator(o.QX, o.QY, o.QZ, o.QW);
                            o.OrigPitch = p; o.OrigYaw = y; o.OrigRoll = r;
                        }
                    }
                    if (o.EditedScale) { o.OrigSX = o.SX; o.OrigSY = o.SY; o.OrigSZ = o.SZ; }
                }
                o.Edited = false;
                o.EditedRotation = false;
                o.EditedScale = false;
            }
            ui.SetExportBaseline();

            ui.SetStatus(ExportStatusBuilder.Build(new ExportStatusInput(
                savePath, edited.Count, failures.Count, tgcPakPath, cookedPatched, cookedMissing, siteMaps.Count)));
            var summary = ExportSummaryBuilder.Build(new ExportSummaryInput(
                savePath, isChunkPatch, tgcPakPath, cookedPatched, cookedMissing,
                siteMaps, edited.Count, failures.Count, failures, carried, existingHistory));
            ui.ShowSummary(summary.Message, summary.Title, summary.HasWarnings);
            return new ExportOutcome(ExportOutcomeKind.Success);
        }
        catch (Exception e)
        {
            ui.ShowError("Failed to write pak:\n" + e.Message, "Export");
            return new ExportOutcome(ExportOutcomeKind.WriteFailed);
        }
    }
}
