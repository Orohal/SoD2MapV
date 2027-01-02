using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace SoD2MapViewer;

/// <summary>
/// Transform snapshot stored in an edit journal entry.
/// </summary>
public record EditJournalTransform
{
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public float QX { get; set; }
    public float QY { get; set; }
    public float QZ { get; set; }
    public float QW { get; set; }
    public float SX { get; set; }
    public float SY { get; set; }
    public float SZ { get; set; }
}

/// <summary>
/// One persisted edit: enough to re-apply a delete/move/rotate/scale after the
/// mod <c>_P</c> pak that carried it has been lost (e.g. Steam repair).
/// </summary>
public sealed record EditJournalEntry
{
    public string MapPath { get; set; } = "";
    public string ObjectName { get; set; } = "";
    public string Kind { get; set; } = ""; // "delete" | "move" | "rotate" | "scale"
    public EditJournalTransform Original { get; set; } = new();
    public EditJournalTransform Target { get; set; } = new();
    public DateTime TimestampUtc { get; set; }

    /// <summary>Alias kept for callers/tests that prefer the nested spelling.</summary>
    public sealed record Transform : EditJournalTransform;
}

/// <summary>
/// Result of applying a journal to a freshly loaded map model.
/// </summary>
public sealed record EditJournalApplyResult(int Applied, int Skipped);

/// <summary>
/// Container persisted as <c>edits.json</c> under %LOCALAPPDATA%\SoD2MapViewer\.
/// </summary>
public sealed class EditJournal
{
    public List<EditJournalEntry> Entries { get; set; } = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    public static string DefaultPath()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var decision = AppDataPathPlanner.Resolve(localAppData, AppContext.BaseDirectory, "edits.json", File.Exists);
        return decision.Path;
    }

    public static string ResolvePath() => DefaultPath();
    public static string GetPath() => DefaultPath();

    public static EditJournal Load(string path)
    {
        var journal = new EditJournal();
        try
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                var json = File.ReadAllText(path);
                var parsed = JsonSerializer.Deserialize<EditJournal>(json, JsonOptions);
                if (parsed != null)
                {
                    journal = parsed;
                    journal.Entries ??= new List<EditJournalEntry>();
                    foreach (var e in journal.Entries)
                    {
                        e.Original ??= new EditJournalTransform();
                        e.Target ??= new EditJournalTransform();
                        e.MapPath ??= string.Empty;
                        e.ObjectName ??= string.Empty;
                        e.Kind ??= string.Empty;
                    }
                }
            }
        }
        catch
        {
            // corrupt/missing -> empty journal, never crash
            journal = new EditJournal();
        }
        journal.Entries ??= new List<EditJournalEntry>();
        return journal;
    }

    public static void Save(string path, EditJournal journal)
    {
        journal ??= new EditJournal();
        journal.Entries ??= new List<EditJournalEntry>();
        try
        {
            var json = JsonSerializer.Serialize(journal, JsonOptions);
            SafeFile.WriteAtomicText(path, json);
        }
        catch
        {
            // best effort
        }
    }

    public static void Save(string path, IEnumerable<EditJournalEntry> entries)
        => Save(path, new EditJournal { Entries = (entries ?? Array.Empty<EditJournalEntry>()).ToList() });

    public static void Append(string path, IEnumerable<EditJournalEntry> entries)
    {
        var incoming = (entries ?? Array.Empty<EditJournalEntry>()).ToList();
        if (incoming.Count == 0) return;
        var existing = Load(path);
        var merged = MergeEntries(existing.Entries, incoming);
        Save(path, new EditJournal { Entries = merged });
    }

    public static void Append(string path, EditJournal journal)
        => Append(path, journal?.Entries ?? (IEnumerable<EditJournalEntry>)Array.Empty<EditJournalEntry>());

    public static List<EditJournalEntry> MergeEntries(IEnumerable<EditJournalEntry>? existing, IEnumerable<EditJournalEntry>? incoming)
    {
        var result = new Dictionary<(string MapPath, string ObjectName, string Kind), EditJournalEntry>(new KeyComparer());
        foreach (var e in existing ?? Array.Empty<EditJournalEntry>())
        {
            if (e == null) continue;
            var key = (e.MapPath ?? string.Empty, e.ObjectName ?? string.Empty, e.Kind ?? string.Empty);
            // keep first occurrence for equal timestamps; incoming overwrites below
            if (!result.ContainsKey(key)) result[key] = e;
            else if (e.TimestampUtc > result[key].TimestampUtc) result[key] = e;
        }
        foreach (var e in incoming ?? Array.Empty<EditJournalEntry>())
        {
            if (e == null) continue;
            var key = (e.MapPath ?? string.Empty, e.ObjectName ?? string.Empty, e.Kind ?? string.Empty);
            if (!result.ContainsKey(key) || e.TimestampUtc >= result[key].TimestampUtc)
                result[key] = e;
        }
        return result.Values
            .OrderBy(e => e.MapPath ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(e => e.ObjectName ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(e => e.Kind ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(e => e.TimestampUtc)
            .ToList();
    }

    private sealed class KeyComparer : IEqualityComparer<(string MapPath, string ObjectName, string Kind)>
    {
        public bool Equals((string MapPath, string ObjectName, string Kind) x, (string MapPath, string ObjectName, string Kind) y)
            => string.Equals(x.MapPath, y.MapPath, StringComparison.Ordinal)
               && string.Equals(x.ObjectName, y.ObjectName, StringComparison.Ordinal)
               && string.Equals(x.Kind, y.Kind, StringComparison.Ordinal);
        public int GetHashCode((string MapPath, string ObjectName, string Kind) obj)
            => HashCode.Combine(obj.MapPath, obj.ObjectName, obj.Kind);
    }

    public static IReadOnlyList<EditJournalEntry> EntriesFor(EditJournal journal, string mapPath)
        => EntriesFor(journal?.Entries, mapPath);

    public static IReadOnlyList<EditJournalEntry> EntriesFor(IEnumerable<EditJournalEntry>? entries, string mapPath)
        => (entries ?? Array.Empty<EditJournalEntry>())
            .Where(e => e != null && string.Equals(e.MapPath, mapPath, StringComparison.OrdinalIgnoreCase))
            .ToList();

    public static IReadOnlyList<EditJournalEntry> EntriesFor(string mapPath)
    {
        var path = DefaultPath();
        return EntriesFor(Load(path).Entries, mapPath);
    }

    public static EditJournalApplyResult Apply(MapModel? model, IEnumerable<EditJournalEntry>? entries)
        => ApplyToModel(model, entries);

    public static EditJournalApplyResult ApplyToModel(MapModel? model, IEnumerable<EditJournalEntry>? entries)
        => ApplyEntries(model, entries);

    public static EditJournalApplyResult ApplyEntries(MapModel? model, IEnumerable<EditJournalEntry>? entries)
        => ApplyJournal(model, entries);

    public static EditJournalApplyResult ApplyJournal(MapModel? model, IEnumerable<EditJournalEntry>? entries)
    {
        if (model == null) return new EditJournalApplyResult(0, entries?.Count() ?? 0);
        var byName = new Dictionary<string, MapObject>(StringComparer.Ordinal);
        foreach (var o in model.Objects ?? new List<MapObject>())
            if (!string.IsNullOrEmpty(o?.Name) && !byName.ContainsKey(o.Name)) byName[o.Name] = o;

        int applied = 0, skipped = 0;
        const float tol = 1e-3f;
        foreach (var e in entries ?? Array.Empty<EditJournalEntry>())
        {
            if (e == null) { skipped++; continue; }
            if (!byName.TryGetValue(e.ObjectName ?? string.Empty, out var obj) || obj == null) { skipped++; continue; }
            // Guard: loaded Orig* must match the journal's original snapshot.
            if (!TransformEquals(obj, e.Original, tol, original: true)) { skipped++; continue; }

            var kind = (e.Kind ?? string.Empty).Trim().ToLowerInvariant();
            bool did = false;
            switch (kind)
            {
                case "delete":
                    if (!(obj.Deleted && MathF.Abs(obj.Z - e.Target.Z) < tol))
                    {
                        obj.X = e.Target.X; obj.Y = e.Target.Y; obj.Z = e.Target.Z;
                        obj.QX = e.Target.QX; obj.QY = e.Target.QY; obj.QZ = e.Target.QZ; obj.QW = e.Target.QW;
                        obj.SX = e.Target.SX; obj.SY = e.Target.SY; obj.SZ = e.Target.SZ;
                        obj.Deleted = true;
                        did = true;
                    }
                    break;
                case "move":
                    if (!(MathF.Abs(obj.X - e.Target.X) < tol && MathF.Abs(obj.Y - e.Target.Y) < tol && MathF.Abs(obj.Z - e.Target.Z) < tol))
                    {
                        obj.X = e.Target.X; obj.Y = e.Target.Y; obj.Z = e.Target.Z;
                        obj.Edited = true;
                        did = true;
                    }
                    break;
                case "rotate":
                    if (!(MathF.Abs(obj.QX - e.Target.QX) < tol && MathF.Abs(obj.QY - e.Target.QY) < tol
                          && MathF.Abs(obj.QZ - e.Target.QZ) < tol && MathF.Abs(obj.QW - e.Target.QW) < tol))
                    {
                        obj.QX = e.Target.QX; obj.QY = e.Target.QY; obj.QZ = e.Target.QZ; obj.QW = e.Target.QW;
                        obj.EditedRotation = true;
                        did = true;
                    }
                    break;
                case "scale":
                    if (!(MathF.Abs(obj.SX - e.Target.SX) < tol && MathF.Abs(obj.SY - e.Target.SY) < tol && MathF.Abs(obj.SZ - e.Target.SZ) < tol))
                    {
                        obj.SX = e.Target.SX; obj.SY = e.Target.SY; obj.SZ = e.Target.SZ;
                        obj.EditedScale = true;
                        did = true;
                    }
                    break;
                default:
                    // Unknown kind: apply full transform, mark edited.
                    obj.X = e.Target.X; obj.Y = e.Target.Y; obj.Z = e.Target.Z;
                    obj.QX = e.Target.QX; obj.QY = e.Target.QY; obj.QZ = e.Target.QZ; obj.QW = e.Target.QW;
                    obj.SX = e.Target.SX; obj.SY = e.Target.SY; obj.SZ = e.Target.SZ;
                    obj.Edited = true;
                    did = true;
                    break;
            }
            if (did) applied++; else skipped++;
        }
        return new EditJournalApplyResult(applied, skipped);
    }

    private static bool TransformEquals(MapObject obj, EditJournalTransform? t, float tol, bool original)
    {
        if (t == null) return false;
        if (original)
        {
            return MathF.Abs(obj.OrigX - t.X) < tol && MathF.Abs(obj.OrigY - t.Y) < tol && MathF.Abs(obj.OrigZ - t.Z) < tol
                && MathF.Abs(obj.OrigQX - t.QX) < tol && MathF.Abs(obj.OrigQY - t.QY) < tol
                && MathF.Abs(obj.OrigQZ - t.QZ) < tol && MathF.Abs(obj.OrigQW - t.QW) < tol
                && MathF.Abs(obj.OrigSX - t.SX) < tol && MathF.Abs(obj.OrigSY - t.SY) < tol
                && MathF.Abs(obj.OrigSZ - t.SZ) < tol;
        }
        return MathF.Abs(obj.X - t.X) < tol && MathF.Abs(obj.Y - t.Y) < tol && MathF.Abs(obj.Z - t.Z) < tol
            && MathF.Abs(obj.QX - t.QX) < tol && MathF.Abs(obj.QY - t.QY) < tol
            && MathF.Abs(obj.QZ - t.QZ) < tol && MathF.Abs(obj.QW - t.QW) < tol
            && MathF.Abs(obj.SX - t.SX) < tol && MathF.Abs(obj.SY - t.SY) < tol
            && MathF.Abs(obj.SZ - t.SZ) < tol;
    }
}