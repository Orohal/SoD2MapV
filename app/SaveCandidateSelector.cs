using System;
using System.Collections.Generic;

namespace SoD2MapViewer;

/// <summary>Result of picking a savegame file: <see cref="Path"/> is null when the
/// (external) picker was cancelled. <see cref="Status"/> mirrors the original
/// call site, which never emitted a status for the 0/1/n paths.</summary>
public sealed record SaveCandidateChoice(string? Path, string? Status);

/// <summary>WinForms-free savegame choice logic extracted from
/// <c>MainForm.ShowCharacterPosition</c>. The OpenFileDialog stays in the UI layer
/// and is supplied through <paramref name="pickDialog"/>.</summary>
public static class SaveCandidateSelector
{
    public static SaveCandidateChoice Choose(
        IReadOnlyList<(string Path, string? Directory)> saves,
        Func<string?>? pickDialog)
    {
        // Original: exactly one candidate is used without asking the user.
        if (saves.Count == 1)
            return new SaveCandidateChoice(saves[0].Path, null);

        // Original: 0 candidates still opened the picker (with InitialDirectory=null),
        // and >1 candidates opened it with the first candidate's directory. Cancel
        // returned from ShowCharacterPosition without setting a status. The directory
        // choice remains with the caller, which owns the dialog.
        return new SaveCandidateChoice(pickDialog?.Invoke(), null);
    }
}
