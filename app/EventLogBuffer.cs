using System;
using System.Collections.Generic;
using System.Linq;

namespace SoD2MapViewer;

/// <summary>
/// WinForms-free status log: formats one entry and keeps the newest <c>cap</c> lines.
/// The exact format (including the timestamp prefix and separator) is golden behaviour.
/// </summary>
public static class EventLogBuffer
{
    public static string Append(string existing, string text, DateTime now, int cap = 200)
    {
        var line = $"[{now:HH:mm:ss}] {text}";
        var lines = existing.Length == 0
            ? new List<string>()
            : existing.Split(new[] { Environment.NewLine }, StringSplitOptions.None).ToList();
        if (lines.Count >= cap)
            lines = lines.Skip(lines.Count - cap + 1).ToList();
        lines.Add(line);
        return string.Join(Environment.NewLine, lines);
    }
}
