namespace SoD2MapViewer;

public sealed record AccessibleLabel(string Name, string? Description);

public static class AccessibilityPolicyPlanner
{
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var s = text.Replace("&", string.Empty).Trim();
        if (s.EndsWith("...", StringComparison.Ordinal))
            s = s[..^3].TrimEnd();
        else if (s.EndsWith("\u2026", StringComparison.Ordinal))
            s = s[..^1].TrimEnd();
        return s;
    }

    public static AccessibleLabel ForControl(string? text, string? tooltip = null)
    {
        var name = Normalize(text);
        var desc = string.IsNullOrWhiteSpace(tooltip) ? null : tooltip;
        return new AccessibleLabel(name, desc);
    }

    public static AccessibleLabel ForToggle(string? text, bool active, string? activeHint = null)
    {
        var name = Normalize(text);
        if (active) name = name.Length == 0 ? "(aktiv)" : name + " (aktiv)";
        var desc = string.IsNullOrWhiteSpace(activeHint) ? null : activeHint;
        return new AccessibleLabel(name, desc);
    }

    public static AccessibleLabel ForFavorite(string? name, bool isFavorite)
    {
        var n = Normalize(name);
        if (isFavorite) n = n.Length == 0 ? "\u2605" : "\u2605 " + n;
        return new AccessibleLabel(n, isFavorite ? "Favorit" : null);
    }
}