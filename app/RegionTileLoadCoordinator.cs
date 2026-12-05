namespace SoD2MapViewer;

public sealed record RegionTileLoadResult(string TilePath, MapModel? Model, string? Error);
public sealed record RegionTileLoadOutcome(
    bool Published, bool Cancelled, IReadOnlyList<RegionTileLoadResult> Tiles);

/// <summary>
/// WinForms-free owner of the multi-tile load concurrency state machine (Lesart A).
/// Only the most recent run may publish: older runs are cancelled by their successor,
/// their results are discarded, and no state is published. Partial per-tile load errors
/// are captured as results while the remaining tiles continue loading.
/// </summary>
public sealed class RegionTileLoadCoordinator
{
    private CancellationTokenSource? _cts;
    private int _sequence;

    public void Cancel() => _cts?.Cancel();

    public async Task<RegionTileLoadOutcome> RunAsync(
        IReadOnlyList<string> paths,
        Func<string, CancellationToken, Task<MapModel>> load,
        Func<bool> isDisposed,
        Action<int, int>? onProgress = null)
    {
        if (paths == null || paths.Count == 0)
            return new RegionTileLoadOutcome(true, false, Array.Empty<RegionTileLoadResult>());

        _cts?.Cancel();
        var cts = new CancellationTokenSource();
        _cts = cts;
        var sequence = ++_sequence;
        var results = new List<RegionTileLoadResult>(paths.Count);
        try
        {
            foreach (var path in paths)
            {
                if (cts.IsCancellationRequested || sequence != _sequence || isDisposed())
                    return new RegionTileLoadOutcome(false, true, Array.Empty<RegionTileLoadResult>());

                try
                {
                    var model = await load(path, cts.Token);
                    if (cts.IsCancellationRequested || sequence != _sequence || isDisposed())
                        return new RegionTileLoadOutcome(false, true, Array.Empty<RegionTileLoadResult>());
                    results.Add(new RegionTileLoadResult(path, model, null));
                    onProgress?.Invoke(results.Count, paths.Count);
                }
                catch (OperationCanceledException)
                {
                    return new RegionTileLoadOutcome(false, true, Array.Empty<RegionTileLoadResult>());
                }
                catch (Exception ex)
                {
                    // Partial error: record and continue unless this run is no longer current.
                    if (sequence != _sequence || isDisposed())
                        return new RegionTileLoadOutcome(false, true, Array.Empty<RegionTileLoadResult>());
                    results.Add(new RegionTileLoadResult(path, null, ex.Message));
                    onProgress?.Invoke(results.Count, paths.Count);
                }
            }

            if (sequence == _sequence && !isDisposed() && !cts.IsCancellationRequested)
                return new RegionTileLoadOutcome(true, false, results);

            return new RegionTileLoadOutcome(false, true, Array.Empty<RegionTileLoadResult>());
        }
        finally
        {
            cts.Dispose();
            if (sequence == _sequence && ReferenceEquals(_cts, cts))
                _cts = null;
        }
    }
}
