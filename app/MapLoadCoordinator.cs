using System.IO;

namespace SoD2MapViewer;

/// <summary>Observable result of one map-load attempt (P6). MainForm ignores it; golden checks pin it.</summary>
public sealed record MapLoadOutcome(bool Published, bool Cancelled, bool Failed, string? Error);

/// <summary>
/// WinForms-free owner of the map-load concurrency state machine extracted from MainForm.LoadMapPathAsync.
/// Only the most recent load may publish: older attempts are cancelled by their successor, their result is
/// discarded, and they never touch the controls or emit an error status.
/// </summary>
public sealed class MapLoadCoordinator
{
    private CancellationTokenSource? _cts;
    private int _sequence;

    public async Task<MapLoadOutcome> RunAsync(
        string path,
        Func<string, CancellationToken, Task<MapModel>> load,
        Func<bool> isDisposed,
        Action<string> status,
        Action<MapModel> publish,
        Action<bool> setControlsEnabled)
    {
        _cts?.Cancel();
        var cts = new CancellationTokenSource();
        _cts = cts;
        var sequence = ++_sequence;
        setControlsEnabled(false);

        var published = false;
        var cancelled = false;
        var failed = false;
        string? error = null;
        try
        {
            status($"parsing {Path.GetFileName(path)} ...");
            var model = await load(path, cts.Token);
            if (cts.IsCancellationRequested || sequence != _sequence || isDisposed())
                return new MapLoadOutcome(false, cts.IsCancellationRequested, false, null);
            publish(model);
            published = true;
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        catch (Exception ex)
        {
            // Same guard as the original MainForm code: a stale or disposed load must not
            // overwrite the status of the current selection.
            if (sequence == _sequence && !isDisposed())
            {
                failed = true;
                error = $"Karte konnte nicht geladen werden: {ex.Message}";
                status(error);
            }
        }
        finally
        {
            if (sequence == _sequence)
            {
                setControlsEnabled(true);
                if (ReferenceEquals(_cts, cts)) _cts = null;
            }
            cts.Dispose();
        }
        return new MapLoadOutcome(published, cancelled, failed, error);
    }
}
