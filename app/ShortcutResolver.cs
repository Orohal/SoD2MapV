namespace SoD2MapViewer;

/// <summary>Keyboard keys the shortcut scope matrix distinguishes.</summary>
public enum ShortcutKey
{
    None,
    A,
    D,
    F,
    M,
    P,
    R,
    S,
    V,
    W,
    Y,
    Z,
    Delete,
    Escape,
    Plus,
    Minus,
}

/// <summary>Resolved shortcut action kinds.</summary>
public enum ShortcutActionKind
{
    None,
    Fit,
    Undo,
    Redo,
    CameraMove,
    Nudge,
    ModeMove,
    ModeRotate,
    ModeScale,
    ShowCharacter,
    MeshViewer,
    DeleteSelection,
    CancelTransform,
    ClearSelection,
    ZoomIn,
    ZoomOut,
}

/// <summary>
/// Primitive shortcut input: key + modifiers + scope flags. Deliberately free of
/// UI-toolkit types so the scope rules stay headless-testable.
/// </summary>
public sealed record ShortcutInput(
    ShortcutKey Key,
    bool Ctrl = false,
    bool Alt = false,
    bool Shift = false,
    bool IsTextInput = false,
    bool View3DActive = false,
    bool ViewportFocused = false,
    bool HasActiveTransform = false);

/// <summary>
/// Resolved shortcut: the action kind plus the optional 3D deltas for
/// <see cref="ShortcutActionKind.CameraMove"/> / <see cref="ShortcutActionKind.Nudge"/>.
/// </summary>
public sealed record ShortcutAction(
    ShortcutActionKind Kind,
    CameraMoveDelta? Camera = null,
    NudgeDelta? Nudge = null)
{
    public static readonly ShortcutAction None = new(ShortcutActionKind.None);

    public bool IsHandled => Kind != ShortcutActionKind.None;
}

/// <summary>
/// WinForms-free resolver for the form-wide shortcuts. Scope rules:
/// text input swallows every shortcut; 3D camera/nudge only while the 3D view is
/// active and its viewport has focus (Ctrl is never a 3D key); the remaining keys
/// work outside text input, +/- only while the 3D view is active.
/// Key semantics mirror the previous inline KeyDown handler.
/// </summary>
public static class ShortcutResolver
{
    public static ShortcutAction Resolve(ShortcutInput input)
    {
        // Scope fix: any text editor owns its keys (typing, Ctrl+Z/Y, Delete, ...).
        if (input.IsTextInput) return ShortcutAction.None;

        if (input.Key == ShortcutKey.F) return new ShortcutAction(ShortcutActionKind.Fit);
        if (input.Ctrl && input.Key == ShortcutKey.Z) return new ShortcutAction(ShortcutActionKind.Undo);
        if (input.Ctrl && input.Key == ShortcutKey.Y) return new ShortcutAction(ShortcutActionKind.Redo);

        if (input.View3DActive && input.ViewportFocused && !input.Ctrl &&
            TryNavigationChar(input.Key, out var keyChar))
        {
            if (input.Alt)
            {
                var camera = CameraMoveMapper.Map(keyChar, input.Shift);
                return camera is null
                    ? ShortcutAction.None
                    : new ShortcutAction(ShortcutActionKind.CameraMove, Camera: camera);
            }

            var nudge = NudgeMapper.Map(keyChar, input.Shift);
            return nudge is null
                ? ShortcutAction.None
                : new ShortcutAction(ShortcutActionKind.Nudge, Nudge: nudge);
        }

        return input.Key switch
        {
            ShortcutKey.M => new ShortcutAction(ShortcutActionKind.ModeMove),
            ShortcutKey.R => new ShortcutAction(ShortcutActionKind.ModeRotate),
            ShortcutKey.S => new ShortcutAction(ShortcutActionKind.ModeScale),
            ShortcutKey.P => new ShortcutAction(ShortcutActionKind.ShowCharacter),
            ShortcutKey.V => new ShortcutAction(ShortcutActionKind.MeshViewer),
            ShortcutKey.Delete => new ShortcutAction(ShortcutActionKind.DeleteSelection),
            ShortcutKey.Escape => new ShortcutAction(input.HasActiveTransform
                ? ShortcutActionKind.CancelTransform
                : ShortcutActionKind.ClearSelection),
            ShortcutKey.Plus when input.View3DActive => new ShortcutAction(ShortcutActionKind.ZoomIn),
            ShortcutKey.Minus when input.View3DActive => new ShortcutAction(ShortcutActionKind.ZoomOut),
            _ => ShortcutAction.None,
        };
    }

    private static bool TryNavigationChar(ShortcutKey key, out char keyChar)
    {
        keyChar = key switch
        {
            ShortcutKey.W => 'W',
            ShortcutKey.A => 'A',
            ShortcutKey.S => 'S',
            ShortcutKey.D => 'D',
            ShortcutKey.Z => 'Z',
            ShortcutKey.Y => 'Y',
            _ => '\0',
        };
        return keyChar != '\0';
    }
}
