using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SoD2MapViewer;

public sealed partial class MainForm
{
    private bool _regionMode;
    private bool _regionLoadInProgress;
    private RegionMapPlan? _regionPlan;
    private RegionCompositePlan? _regionComposite;
    private RegionDisplayPlan? _regionDisplay;
    private readonly Dictionary<string, MapModel> _regionModels = new(StringComparer.OrdinalIgnoreCase);
    private readonly RegionTileLoadCoordinator _regionLoadCoordinator = new();
    private CheckBox _chkWholeRegion = null!;
    private bool _routingRegionSelection;

    private void InitRegionToolbar()
    {
        _chkWholeRegion = UiTheme.Check(L10n.T("toolbar.wholeRegion", "Ganze Region"));
        _chkWholeRegion.CheckedChanged += WholeRegionCheckedChanged;
        _tips.SetToolTip(_chkWholeRegion, "Alle Basis-Tiles der Region anzeigen; Bearbeitung wird auf das Quell-Tile geleitet");
    }

    private async void WholeRegionCheckedChanged(object? sender, EventArgs e)
    {
        try
        {
            await WholeRegionToggledAsync();
        }
        catch (Exception ex)
        {
            AppLog.Warn("WholeRegionToggle", ex);
            SetStatus($"Regionsansicht-Fehler: {ex.Message}");
        }
    }

    private async Task HandleRegionNodeAsync(string regionKey)
    {
        if (_regionMode)
        {
            await LoadRegionComposite(regionKey);
            return;
        }
        await PopulateRegionSites(regionKey);
    }

    private void ClearRegionDisplayState()
    {
        _regionPlan = null;
        _regionComposite = null;
        _regionDisplay = null;
        _regionModels.Clear();
        _canvas.SetDisplayPositions(null);
        SyncRegionWorldOffset();
        if (_controller != null && _canvas != null) _canvas.EditingEnabled = _controller.EditingEnabled;
    }

    /// <summary>
    /// Region composite positions are already world coordinates (the tile offset is applied by
    /// RegionCompositePlanner), so the single-tile world offset must be zero while the composite
    /// is shown - otherwise background, site boxes and the player marker are shifted by the
    /// offset of the last loaded tile. In single-tile mode the loaded tile's offset applies again.
    /// </summary>
    private void SyncRegionWorldOffset()
    {
        var regionShown = _regionMode && _regionDisplay != null;
        var useTileOffset = !regionShown && _map is { HasWorldTileOffset: true };
        _canvas.MapWorldOffsetX = useTileOffset ? _map!.WorldTileOffsetX : 0;
        _canvas.MapWorldOffsetY = useTileOffset ? _map!.WorldTileOffsetY : 0;
    }

    private async Task WholeRegionToggledAsync()
    {
        try
        {
            _regionMode = _chkWholeRegion.Checked;
            if (_regionMode)
            {
                if (_mapTree.SelectedNode?.Tag is string rtag && rtag.StartsWith("region:", StringComparison.Ordinal))
                    await LoadRegionComposite(rtag["region:".Length..]);
                else
                    SetStatus("Regionsansicht: bitte einen Regionsknoten auswählen.");
                return;
            }

            if (_regionLoadInProgress)
                _regionLoadCoordinator.Cancel();
            ClearRegionDisplayState();
            ApplyFilter();
        }
        catch (Exception ex)
        {
            AppLog.Warn("WholeRegionToggle", ex);
            SetStatus($"Regionsansicht-Fehler: {ex.Message}");
        }
    }

    private async Task LoadRegionComposite(string regionKey)
    {
        _regionLoadInProgress = true;
        try
        {
            var plan = RegionMapPlanner.Build(regionKey, _loader.MapPaths, includeLods: false);
            _regionPlan = plan;
            if (plan.Tiles.Count == 0)
            {
                ClearRegionDisplayState();
                _regionPlan = plan;
                SetStatus($"Region '{plan.RegionDisplay}': keine Basis-Tiles gefunden.");
                return;
            }

            _mapTree.Enabled = false;
            _cmbSites.Enabled = false;
            SetStatus(L10n.T("region.loading", "Lade Region …"));

            var outcome = await _regionLoadCoordinator.RunAsync(
                plan.Tiles.Select(t => t.MapPath).ToList(),
                (p, ct) => _loader.LoadMapAsync(p, ct),
                () => IsDisposed,
                (loaded, total) => SetStatus(string.Format(L10n.T("region.progress", "Region: {0}/{1} Tiles geladen"), loaded, total)));

            if (!outcome.Published)
            {
                if (outcome.Cancelled)
                    SetStatus($"Region '{plan.RegionDisplay}': Laden abgebrochen.");
                return;
            }

            _regionModels.Clear();
            var pairs = new List<(string TilePath, MapModel Model)>();
            var loadWarnings = new List<string>();
            foreach (var r in outcome.Tiles)
            {
                if (r.Model != null && r.Error == null)
                {
                    _regionModels[r.TilePath] = r.Model;
                    pairs.Add((r.TilePath, r.Model));
                }
                else if (r.Error != null)
                {
                    loadWarnings.Add($"{Path.GetFileName(r.TilePath)}: {r.Error}");
                }
            }

            var selectedRefs = CrossTileSelectionMapper.ToRefs(_controller.Selection, o => ResolveTilePathFor(o) ?? string.Empty);
            _regionComposite = RegionCompositePlanner.Build(plan, pairs, selectedRefs);
            var display = RegionDisplayPlanner.Build(_regionComposite);

            var policy = RegionStabilityPlanner.Evaluate(_regionMode, outcome.Cancelled, IsDisposed, false, display.Objects);
            if (!policy.PublishAllowed)
                return;

            string? gridStatus = null;
            _routingRegionSelection = true;
            try
            {
                var usable = display.Objects
                    .Where(v => v != null && float.IsFinite(v.WorldX) && float.IsFinite(v.WorldY))
                    .ToList();
                _visible = usable.Select(v => v.Object).ToList();
                gridStatus = BindVisible(_visible, RegionGridCapPlanner.DefaultLimit);
                _canvas.SetDisplayPositions(usable.Select(v => (v.WorldX, v.WorldY)).ToList());
                SyncRegionWorldOffset();
                _canvas.Fit();
                _canvas.EditingEnabled = false; // composite is routed overview; no cross-tile patching
                _regionDisplay = display;
            }
            finally
            {
                _routingRegionSelection = false;
            }

            var warnText = loadWarnings.Count > 0 ? $" Warnungen: {loadWarnings.Count}." : string.Empty;
            var planWarn = _regionDisplay.Warnings.Count > 0 ? $" Plan-Hinweise: {_regionDisplay.Warnings.Count}." : string.Empty;
            var gridText = string.IsNullOrEmpty(gridStatus) ? string.Empty : $"{gridStatus}. ";
            var policyText = string.IsNullOrEmpty(policy.Status) ? string.Empty : $" {policy.Status}";
            SetStatus($"Region '{plan.RegionDisplay}': {gridText}{_regionDisplay.Objects.Count} Objekt(e) aus {_regionModels.Count}/{plan.Tiles.Count} Tile(s).{warnText}{planWarn}{policyText} Bearbeitung wird auf Quell-Tile geleitet.");
        }
        catch (Exception ex)
        {
            SetStatus($"Region load failed: {ex.Message}");
        }
        finally
        {
            _regionLoadInProgress = false;
            if (!IsDisposed)
            {
                _mapTree.Enabled = true;
                _cmbSites.Enabled = true;
            }
        }
    }

    private string? ResolveTilePathFor(MapObject obj)
    {
        if (obj == null) return null;
        if (_regionDisplay != null)
        {
            foreach (var v in _regionDisplay.Objects)
            {
                if (v != null && ReferenceEquals(v.Object, obj))
                    return v.TilePath;
            }
        }
        foreach (var kv in _regionModels)
        {
            var list = kv.Value.Objects;
            if (list == null) continue;
            for (int i = 0; i < list.Count; i++)
                if (ReferenceEquals(list[i], obj)) return kv.Key;
        }
        if (_map?.Objects != null)
        {
            for (int i = 0; i < _map.Objects.Count; i++)
                if (ReferenceEquals(_map.Objects[i], obj)) return _map.Path ?? string.Empty;
        }
        return null;
    }

    private static MapObject? FindObjectInMap(MapModel map, CrossTileObjectRef reference)
    {
        if (map.Objects == null || reference == null) return null;
        if (reference.ExportIndex >= 0 && reference.ComponentExportIndex >= 0)
        {
            foreach (var obj in map.Objects)
            {
                if (obj == null) continue;
                if (obj.ExportIndex == reference.ExportIndex && obj.ComponentExportIndex == reference.ComponentExportIndex)
                    return obj;
            }
        }
        foreach (var obj in map.Objects)
        {
            if (obj == null) continue;
            if (string.Equals(obj.Name, reference.ObjectName, StringComparison.OrdinalIgnoreCase))
                return obj;
        }
        return null;
    }

    private async Task RouteRegionSelectionAsync()
    {
        if (!_regionMode || _regionDisplay == null || _routingRegionSelection) return;
        var selected = _controller.Selection;
        if (selected == null || selected.Count == 0) return;

        var primary = selected[0];
        var tilePath = ResolveTilePathFor(primary);
        if (string.IsNullOrEmpty(tilePath)) return;

        var objectsByTile = new Dictionary<string, IReadOnlyList<MapObject>>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in _regionModels)
            objectsByTile[kv.Key] = kv.Value.Objects ?? new List<MapObject>();

        var selectedRefs = CrossTileSelectionMapper.ToRefs(selected, o => ResolveTilePathFor(o) ?? string.Empty);
        var composite = RegionCompositePlanner.Build(_regionPlan, _regionModels.Select(kv => (kv.Key, kv.Value)).ToList(), selectedRefs);
        var routePlan = RegionEditRouter.Build(composite, objectsByTile, sourceTileLoaded: true);
        var route = routePlan.Routes.FirstOrDefault();
        if (route == null) return;

        if (route.Kind == EditRouteKind.Blocked)
        {
            SetStatus($"Region: {route.Message}");
            return;
        }

        _routingRegionSelection = true;
        try
        {
            SetStatus($"Region: {route.Message}");
            if (!string.Equals(_map?.Path, route.TilePath, StringComparison.OrdinalIgnoreCase))
                await LoadMapPathAsync(route.TilePath);

            if (_map != null)
            {
                var obj = FindObjectInMap(_map, route.Ref);
                if (obj != null)
                {
                    _controller.SetSelection(new[] { obj }, obj);
                    var idx = SelectionIndexMapper.FromObjects(new[] { obj }, _visible);
                    _canvas.SetSelectionIndices(idx.Indices, centerOnSelection: true);
                }
            }
        }
        finally
        {
            _routingRegionSelection = false;
        }
    }

    private void ApplyRegionFilter()
    {
        var all = _regionDisplay!.Objects
            .Where(v => v != null && float.IsFinite(v.WorldX) && float.IsFinite(v.WorldY))
            .Select(v => v.Object)
            .ToList();
        var result = ObjectFilterQuery.Apply(
            all,
            _search.Text,
            _miFavObjectsOnly != null && _miFavObjectsOnly.Checked,
            IsFavoriteObject);
        _visible = result.Visible.ToList();
        BindVisible(_visible, RegionGridCapPlanner.DefaultLimit);

        var posByObj = new Dictionary<MapObject, (float X, float Y)>(System.Collections.Generic.ReferenceEqualityComparer.Instance);
        foreach (var v in _regionDisplay.Objects)
        {
            if (v?.Object == null) continue;
            if (!float.IsFinite(v.WorldX) || !float.IsFinite(v.WorldY)) continue;
            if (!posByObj.ContainsKey(v.Object))
                posByObj[v.Object] = (v.WorldX, v.WorldY);
        }
        var pos = new List<(float X, float Y)>(_visible.Count);
        foreach (var o in _visible)
            pos.Add(posByObj.TryGetValue(o, out var p) ? p : (o.X, o.Y));
        _canvas.SetDisplayPositions(pos);
        SyncRegionWorldOffset();
        _canvas.Fit();
        _canvas.EditingEnabled = false;
    }
}
