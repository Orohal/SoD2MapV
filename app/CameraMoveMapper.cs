namespace SoD2MapViewer;

/// <summary>Camera movement delta in render-space metres (Right, WorldUp, ForwardHorizontal).</summary>
public sealed record CameraMoveDelta(float Right, float Up, float Forward);

/// <summary>
/// WinForms-free mapping of 3D camera movement keys to camera-local deltas.
/// Alt+WASD moves camera horizontally, Alt+Z/Y moves camera vertically.
/// Normal step = 2m, Shift = 0.5m.
/// </summary>
public static class CameraMoveMapper
{
    public const float NormalStepM = 2f;
    public const float FineStepM = 0.5f;

    public static CameraMoveDelta? Map(char key, bool shift)
    {
        var step = shift ? FineStepM : NormalStepM;
        return char.ToUpperInvariant(key) switch
        {
            'W' => new CameraMoveDelta(0f, 0f, step),
            'S' => new CameraMoveDelta(0f, 0f, -step),
            'A' => new CameraMoveDelta(-step, 0f, 0f),
            'D' => new CameraMoveDelta(step, 0f, 0f),
            'Z' => new CameraMoveDelta(0f, step, 0f),
            'Y' => new CameraMoveDelta(0f, -step, 0f),
            _ => null,
        };
    }
}
