namespace SoD2MapViewer;

/// <summary>World-axis keyboard nudge delta in centimetres.</summary>
public sealed record NudgeDelta(float X, float Y, float Z);

/// <summary>
/// WinForms-free mapping of the 3D-viewport nudge keys to world-axis deltas.
/// Normal step = 100 cm (1 m), Shift = 10 cm (0.1 m). Shift+Z nudges down.
/// </summary>
public static class NudgeMapper
{
    public const float NormalStepCm = 100f;
    public const float FineStepCm = 10f;

    public static NudgeDelta? Map(char key, bool shift)
    {
        var step = shift ? FineStepCm : NormalStepCm;
        return char.ToUpperInvariant(key) switch
        {
            'W' => new NudgeDelta(step, 0f, 0f),
            'S' => new NudgeDelta(-step, 0f, 0f),
            'A' => new NudgeDelta(0f, -step, 0f),
            'D' => new NudgeDelta(0f, step, 0f),
            'Z' => new NudgeDelta(0f, 0f, shift ? -FineStepCm : NormalStepCm),
            _ => null,
        };
    }
}
