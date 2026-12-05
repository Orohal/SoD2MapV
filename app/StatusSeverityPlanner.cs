namespace SoD2MapViewer;

public enum StatusSeverity { Info, Warn, Error }

public static class StatusSeverityPlanner
{
    public static System.Drawing.Color ForeColor(StatusSeverity severity) => severity switch
    {
        StatusSeverity.Warn => System.Drawing.Color.Goldenrod,
        StatusSeverity.Error => System.Drawing.Color.IndianRed,
        _ => System.Drawing.Color.FromArgb(150, 150, 155),
    };
}