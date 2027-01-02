using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SoD2MapViewer;

public sealed partial class MainForm
{
    private void BeginInitGame()
    {
        var dir = _loader.GameDirectory.Length > 0 ? _loader.GameDirectory : DefaultGameDir;
        SetStatus($"Loading paks from {dir} ...");
        var progress = new Progress<string>(s => SetStatus(s));
        Task<MapLoader.InitResult> task;
        try
        {
            task = _loader.InitializeAsync(dir, progress);
        }
        catch (Exception e)
        {
            MessageBox.Show(this, e.ToString(), "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        task.ContinueWith(t => OnInitialized(t.Result), TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void OnInitialized(MapLoader.InitResult res)
    {
        if (res.Error != null)
        {
            MessageBox.Show(this, res.Error, "Load error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            SetStatus("failed to mount paks.", StatusSeverity.Error);
            return;
        }
        var status = $"mounted paks: {res.MountedPaks}, files: {res.TotalFiles:N0}, maps found: {res.MapCount}";
        if (!string.IsNullOrWhiteSpace(_loader.OverridePakPath))
            status += $" | Mod-.pak aktiv: {Path.GetFileName(_loader.OverridePakPath)}";
        SetStatus(status);
        ApplyMapFilter();
        RestoreLastMapSelection();
        _ = RestoreLastPlayerTile();

        if (res.NeedsKey)
        {
            var info = "Encrypted pak files were detected (no AES key available):\n" +
                       string.Join(Environment.NewLine, res.RequiredGuids) +
                       "\n\nPaste the AES key as hex (64 hex digits). Choose Skip for unencrypted installs.";
            using var dlg = new KeyDialog(info);
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                if (AesKeyValidator.IsValidHex64(dlg.KeyHex))
                {
                    foreach (var guid in res.RequiredGuids)
                        _loader.SubmitAesKey(guid, dlg.KeyHex!);
                }
                else
                {
                    SetStatus("AES key must be 64 hex digits.", StatusSeverity.Warn);
                }
            }
        }
    }

    private void ApplyMapFilter()
    {
        var f = _mapFilter.Text?.Trim() ?? "";
        var expanded = CaptureExpandedTreePaths();
        _mapTree.BeginUpdate();
        try
        {
            _mapTree.Nodes.Clear();

            var groups = MapTreeGrouping.Build(_loader.MapPaths, f);

            int shown = 0;
            foreach (var g in groups)
            {
                var node = new TreeNode($"{g.Label} ({g.Maps.Count})")
                {
                    Name = g.IsOther ? "region:__other__" : $"region:{g.Key}",
                    ForeColor = g.IsOther ? Color.FromArgb(180, 180, 180) : Color.FromArgb(255, 220, 150),
                    NodeFont = new Font(_mapTree.Font, FontStyle.Bold),
                };
                if (!g.IsOther)
                    node.Tag = $"region:{g.Key}"; // region-wide Site dropdown on click

                _favoriteUpdating = true;
                foreach (var m in g.Maps)
                {
                    node.Nodes.Add(new TreeNode(m)
                    {
                        Tag = m,
                        Checked = _session.FavoriteMaps.Contains(m),
                        ForeColor = _modifiedMaps.Contains(m) ? Color.FromArgb(255, 90, 90) : Color.FromArgb(110, 210, 120),  // red = edited, green = untouched
                    });
                    shown++;
                }
                node.Checked = g.Maps.Count > 0 && g.Maps.All(_session.FavoriteMaps.Contains);
                _favoriteUpdating = false;
                _mapTree.Nodes.Add(node);
                if (f.Length > 0) node.Expand();
            }

            RestoreExpandedTreePaths(_mapTree.Nodes, "", TreeViewExpansionPlanner.ToSet(expanded));
            SetStatus($"maps shown: {shown:N0} / {_loader.MapPaths.Count:N0}");
        }
        finally
        {
            _mapTree.EndUpdate();
        }
    }

    private List<string> CaptureExpandedTreePaths()
    {
        var list = new List<string>();
        CaptureExpandedTreePaths(_mapTree.Nodes, "", list);
        return list;
    }

    private static void CaptureExpandedTreePaths(TreeNodeCollection nodes, string parent, List<string> list)
    {
        foreach (TreeNode n in nodes)
        {
            var key = n.Name;
            if (string.IsNullOrEmpty(key)) key = n.Tag as string;
            if (string.IsNullOrEmpty(key)) key = n.Text;
            var path = TreeViewExpansionPlanner.BuildPath(parent, key, n.Index);
            if (n.IsExpanded) list.Add(path);
            if (n.Nodes.Count > 0) CaptureExpandedTreePaths(n.Nodes, path, list);
        }
    }

    private static void RestoreExpandedTreePaths(TreeNodeCollection nodes, string parent, HashSet<string> expanded)
    {
        foreach (TreeNode n in nodes)
        {
            var key = n.Name;
            if (string.IsNullOrEmpty(key)) key = n.Tag as string;
            if (string.IsNullOrEmpty(key)) key = n.Text;
            var path = TreeViewExpansionPlanner.BuildPath(parent, key, n.Index);
            if (expanded.Contains(path))
            {
                n.Expand();
                if (n.Nodes.Count > 0) RestoreExpandedTreePaths(n.Nodes, path, expanded);
            }
        }
    }

    private void SaveSessionStateLight()
    {
        try
        {
            var selected = _controller.Selection;
            var names = selected.Select(o => o.Name).ToList();
            var capture = new SessionCapture(
                GameDir: _loader.GameDirectory,
                ObjectFilter: _search?.Text,
                MapFilter: _mapFilter?.Text,
                ModifiedMaps: _modifiedMaps.ToList(),
                BottomSplitHeight: _bottomSplit != null && !_bottomSplit.IsDisposed ? _bottomSplit.Height : null,
                FavSplitDistance: _bottomSplit != null && !_bottomSplit.IsDisposed ? _bottomSplit.SplitterDistance : null,
                MapPath: _map?.Path,
                SelectedNames: names,
                PrimarySelectedName: names.Count > 0 ? names[0] : null,
                LastPlayerSavePath: _session.LastPlayerSavePath,
                OuterSplitRatio: _outerSplit != null && !_outerSplit.IsDisposed && _outerSplit.Width > 0
                    ? (int)Math.Round(100.0 * _outerSplit.SplitterDistance / _outerSplit.Width) : null,
                LeftColumnSplitRatio: _leftColumn != null && !_leftColumn.IsDisposed && _leftColumn.Height > 0
                    ? (int)Math.Round(100.0 * _leftColumn.SplitterDistance / _leftColumn.Height) : null,
                ViewSplitRatio: _viewSplit != null && !_viewSplit.IsDisposed && _viewSplit.Width > 0
                    ? (int)Math.Round(100.0 * _viewSplit.SplitterDistance / _viewSplit.Width) : null,
                ShowMaps: _chkShowMaps != null && !_chkShowMaps.IsDisposed ? _chkShowMaps.Checked : null,
                ShowObjectList: _chkShowView != null && !_chkShowView.IsDisposed ? _chkShowView.Checked : null,
                ShowLegend: _chkShowLegend != null && !_chkShowLegend.IsDisposed ? _chkShowLegend.Checked : null,
                View3D: _chkView3D != null && !_chkView3D.IsDisposed ? _chkView3D.Checked : null);
            SessionCaptureMapper.Apply(_session, capture);
            SessionState.Save(_session);
        }
        catch { }
    }

    private void SaveSessionState() => SaveSessionStateLight();

    /// <summary>C17: coalesce rapid edit notifications into one disk write.</summary>
    private void ScheduleSessionSave()
    {
        _sessionSaveTimer.Stop();
        _sessionSaveTimer.Start();
    }

    private void RestoreLastMapSelection()
    {
        var restore = SessionRestoreMapper.From(_session);
        var path = restore.LastMapPath;
        RefreshFavoritesPanel();
        if (string.IsNullOrWhiteSpace(path)) return;
        var node = FindNodeByTag(_mapTree.Nodes, path);
        if (node == null) return;
        _pendingRestoreSelectionNames = new List<string>(restore.SelectedNames);
        _pendingRestorePrimaryName = restore.PrimarySelectedName;
        node.Parent?.Expand();
        _mapTree.SelectedNode = node;
        node.EnsureVisible();
    }

    private async Task RestoreLastPlayerTile()
    {
        try
        {
            var lastPlayerSavePath = _session.LastPlayerSavePath;
            if (string.IsNullOrWhiteSpace(lastPlayerSavePath))
                return; // no stored player save: keep exact existing startup behavior

            var lastMapPath = SessionRestoreMapper.From(_session).LastMapPath;
            var pos = Savegame.GetPlayerPosition(lastPlayerSavePath);
            string? bestMap = pos.HasValue ? FindBestMapForPlayer(pos.Value) : null;
            var plan = PlayerStartupPlanner.Decide(lastPlayerSavePath, lastMapPath, pos, bestMap);

            if (plan.ShouldLoadTile && !string.IsNullOrWhiteSpace(plan.TilePath))
                await LoadMapPathAsync(plan.TilePath);

            if (!string.IsNullOrWhiteSpace(plan.TilePath))
                SelectTreeNodeForMapPath(plan.TilePath);
        }
        catch (Exception ex)
        {
            try { SetStatus("Startup: player tile restore failed: " + ex.Message, StatusSeverity.Warn); } catch { }
        }
    }

    private static TreeNode? FindNodeByTag(TreeNodeCollection nodes, string tag)
    {
        foreach (TreeNode n in nodes)
        {
            if (n.Tag is string s && string.Equals(s, tag, StringComparison.OrdinalIgnoreCase))
                return n;
            var child = FindNodeByTag(n.Nodes, tag);
            if (child != null) return child;
        }
        return null;
    }

    private void RestorePendingSelection()
    {
        if (_pendingRestoreSelectionNames == null) return;
        var names = _pendingRestoreSelectionNames;
        var primary = _pendingRestorePrimaryName;
        _pendingRestoreSelectionNames = null;
        _pendingRestorePrimaryName = null;
        if (names.Count == 0 && string.IsNullOrEmpty(primary)) return;

        var restored = SelectionRestoreResolver.Resolve(names, primary, _visible);
        if (!restored.Found || restored.Primary is not { } primaryObj) return;

        // select through the shared controller; the views are synced by its event
        _controller.SetSelection(restored.Objects, primaryObj);
        _canvas.CenterOn(primaryObj.X, primaryObj.Y);
        SetStatus($"restored selection: {restored.Objects.Count} object(s)");
    }

    private void PickGameDir()
    {
        using var dlg = new FolderBrowserDialog
        {
            SelectedPath = _loader.GameDirectory.Length > 0 ? _loader.GameDirectory : DefaultGameDir,
            Description = "Select the folder that contains the .pak files (Content\\Paks) or the game root.",
        };
        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            _loader.Dispose();              // C25: release old pak handles
            _loader = new MapLoader();
            _loader.GameDirectory = dlg.SelectedPath;
            BeginInitGame();
        }
    }

    private void OpenModPak()
    {
        if (string.IsNullOrWhiteSpace(_loader.GameDirectory))
        {
            MessageBox.Show(this, "Bitte zuerst einen Spielordner waehlen.", "Mod-.pak oeffnen", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        using var dlg = new OpenFileDialog
        {
            Filter = "PAK archive (*.pak)|*.pak",
            Title = L10n.T("toolbar.openModPak", "Mod-.pak \u00f6ffnen..."),
            CheckFileExists = true,
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var gameDir = _loader.GameDirectory;
        _loader.Dispose();
        _loader = new MapLoader();
        _loader.GameDirectory = gameDir;
        _loader.OverridePakPath = dlg.FileName;
        BeginInitGame();
        SetStatus($"Mod-.pak aktiv: {Path.GetFileName(dlg.FileName)}", StatusSeverity.Info);
    }

    private void CloseModPak()
    {
        var gameDir = _loader.GameDirectory;
        _loader.Dispose();
        _loader = new MapLoader();
        _loader.GameDirectory = gameDir;
        _loader.OverridePakPath = null;
        BeginInitGame();
        SetStatus("Mod-.pak geschlossen - reiner Spielstand.", StatusSeverity.Info);
    }

    private void SelectSiteByIndex(int idx)
    {
        if (idx < 0 || idx >= _canvas.Sites.Count) return;
        var sb = _canvas.Sites[idx];
        int count = _canvas.SelectSite(idx);
        _canvas.CenterOn(sb.X - _canvas.MapWorldOffsetX, sb.Y - _canvas.MapWorldOffsetY);
        var outpostable = sb.Tags != null && sb.Tags.Contains("Outpostable");
        SetStatus(MapDisplayHelpers.SiteSelectionStatus(sb.SiteType, outpostable, count));
        if (_chkView3D.Checked)
            _viewport.FitSelection();
    }


    private async void MapTreeSelected(object? sender, TreeViewEventArgs e)
    {
        try
        {
            // region group node: populate the Site dropdown with ALL sites of the region (region-wide list);
            // selecting one loads its tile automatically
            if (e.Node?.Tag is string rtag && rtag.StartsWith("region:", StringComparison.Ordinal))
            {
                await HandleRegionNodeAsync(rtag["region:".Length..]);
                return;
            }
            if (e.Node?.Tag is not string path) return; // group nodes have no Tag
            if (string.Equals(_map?.Path, path, StringComparison.OrdinalIgnoreCase)) return;
            await LoadMapPathAsync(path);
        }
        catch (Exception ex)
        {
            AppLog.Warn("MapTreeSelected", ex);
            SetStatus($"Fehler beim Laden: {ex.Message}", StatusSeverity.Error);
        }
    }

    private async Task LoadMapPathAsync(string path)
    {
        // Only the most recent selection may win: rapid tree/site clicks must not
        // publish models out of order from overlapping parse tasks.
        // The state machine (CTS, sequence guard, cancel/dispose/finally semantics)
        // lives in MapLoadCoordinator; this wrapper only adapts WinForms callbacks.
        await _mapLoadCoordinator.RunAsync(
            path,
            (p, ct) => _loader.LoadMapAsync(p, ct),
            () => IsDisposed,
            s => SetStatus(s),
            SetMap,
            enabled =>
            {
                _mapTree.Enabled = enabled;
                _cmbSites.Enabled = enabled;
            });
    }

    private void SelectTreeNodeForMapPath(string path)
    {
        foreach (TreeNode region in _mapTree.Nodes)
        {
            foreach (TreeNode n in region.Nodes)
            {
                if (n.Tag is string p && string.Equals(p, path, StringComparison.OrdinalIgnoreCase))
                {
                    _mapTree.SelectedNode = n;
                    n.EnsureVisible();
                    region.Expand();
                    return;
                }
            }
        }
    }

    /// <summary>Populates the Site dropdown with all sites of a region (from the region tgc), across all tiles.</summary>
    private Task PopulateRegionSites(string regionKey)
    {
        var plan = RegionSitesPlanner.Plan(
            regionKey,
            _loader.MapPaths,
            m => TgcPatcher.FindTgcPath(_loader.Provider, m),
            p => TgcPatcher.GetSiteBoxes(TgcPatcher.Parse(_loader.ReadMapBytes(p))));
        if (!plan.Ok)
        {
            SetStatus(plan.Status);
            return Task.CompletedTask;
        }

        _siteComboUpdating = true;
        _cmbSites.Items.Clear();
        _siteEntries.Clear();
        foreach (var en in plan.Entries)
        {
            _siteEntries.Add((en.Label, en.Index, en.Tile));
            _cmbSites.Items.Add(en.Label);
        }
        if (_cmbSites.Items.Count > 0) _cmbSites.SelectedIndex = 0;
        _cmbSites.Enabled = _cmbSites.Items.Count > 0;
        _siteComboUpdating = false;
        SetStatus(plan.Status);
        return Task.CompletedTask;
    }

    private void SetMap(MapModel model)
    {
        ClearRegionDisplayState();
        _map = model;
        _controller.SetModel(model);
        // Re-apply edits persisted in the edit journal (strict guard) so they survive
        // a lost/overwritten _P pak. Baseline already captured above stays pristine.
        var _journalResult = EditJournal.Apply(model, EditJournal.EntriesFor(model.Path));
        _viewport.ResetForMap(_loader.Provider);
        // tiled maps store local object coords; background is anchored automatically to the tile/world offset
        _canvas.MapWorldOffsetX = model.HasWorldTileOffset ? model.WorldTileOffsetX : 0;
        _canvas.MapWorldOffsetY = model.HasWorldTileOffset ? model.WorldTileOffsetY : 0;
        // tile name used to filter the region-wide tgc site boxes to the currently loaded tile
        _canvas.MapTile = MapDisplayHelpers.TileNameFromPath(model.Path);
        // select the matching background region/asset from the map path
        _canvas.MapRegion = MapRegions.FromMapPath(model.Path);
        _canvas.MapPath = model.Path;
        _canvas.BgSource = _loader.Provider;
        var bgRegion = _canvas.MapRegion ?? MapRegions.TrumbullValley;
        var bgAsset = BgMaps.AssetFor(bgRegion, model.Path) ?? "-";
        _canvas.BackgroundInfo = $"Hintergrund: {bgRegion.Display} | Asset: {bgAsset} | Verankerung: automatisch (Tile-Offset)";
        var sitesPlan = SetMapSitesPlanner.Compute(
            model.Path,
            p => TgcPatcher.FindTgcPath(_loader.Provider, p),
            p => TgcPatcher.GetSiteBoxes(TgcPatcher.Parse(_loader.ReadMapBytes(p))),
            model.Objects, _canvas.MapWorldOffsetX, _canvas.MapWorldOffsetY);
        _canvas.Sites = sitesPlan.Sites;

        // site-name dropdown: sites whose box lies within the tile's object bounds (+200 m margin)
        _siteComboUpdating = true;
        _cmbSites.Items.Clear();
        _siteEntries.Clear();
        foreach (var en in sitesPlan.Entries)
        {
            _siteEntries.Add((en.Label, en.Index, en.Tile));
            _cmbSites.Items.Add(en.Label);
        }
        _cmbSites.Enabled = _cmbSites.Items.Count > 0;
        _siteComboUpdating = false;
        var bgMap = BgMaps.Get(_loader.Provider, bgRegion, 1800, model.Path);
        var viewPlan = SetMapViewPlanner.Plan(
            model, bgRegion, bgAsset, _pendingSiteIndex, _canvas.Sites.Count,
            new BgMapInfo(bgMap != null, bgMap?.WorldX0 ?? 0f, bgMap?.WorldX1 ?? 0f, bgMap?.WorldY0 ?? 0f, bgMap?.WorldY1 ?? 0f));
        // a region-wide site selection that triggered this tile load: select + center now
        if (viewPlan.PendingSiteSelectIndex is { } idx)
        {
            _pendingSiteIndex = -1;
            SelectSiteByIndex(idx);
        }
        if (_journalResult.Applied > 0) MarkCurrentMapModified();
        SetStatus(viewPlan.Status);
        if (_journalResult.Applied > 0 || _journalResult.Skipped > 0)
            SetStatus($"Edit-Journal: {_journalResult.Applied} angewendet, {_journalResult.Skipped} übersprungen.");
        ApplyFilter();
        RenderLegend();
        RestorePendingSelection();
        RefreshFavoritesPanel();
        SaveSessionStateLight();
    }

    private void RenderLegend()
    {
        _legendHost.Controls.Clear();
        if (_map == null) return;
        var groups = LegendBuilder.Build(_map.Objects);
        if (groups.Count == 0)
        {
            var none = new Label { Left = 10, Top = 8, AutoSize = true, ForeColor = Color.Gray, Text = "no objects" };
            _legendHost.Controls.Add(none);
            return;
        }
        int y = 8, x = 10, col = 0;
        int maxCols = Math.Max(1, (_legendHost.Width > 0 ? _legendHost.Width : 450) / 150);
        foreach (var (cat, count) in groups)
        {
            var sw = new Panel { Left = x, Top = y + 2, Width = 13, Height = 13, BackColor = LegendColor(cat) };
            var lbl = new Label
            {
                Left = x + 20, Top = y, AutoSize = true,
                Text = $"{cat} ({count:N0})",
                ForeColor = Color.FromArgb(200, 210, 220),
            };
            _legendHost.Controls.Add(sw);
            _legendHost.Controls.Add(lbl);
            y += 24;
            if (++col % maxCols == 0) { y = 8; x += 150; }
        }
    }

    private static Color LegendColor(string cat) => MapCanvas.GetPaletteColor(cat);

    private void ApplyFilter()
    {
        if (_regionDisplay != null)
        {
            ApplyRegionFilter();
            return;
        }
        if (_map == null) return;
        var result = ObjectFilterQuery.Apply(
            _map.Objects,
            _search.Text,
            _miFavObjectsOnly != null && _miFavObjectsOnly.Checked,
            IsFavoriteObject);
        _visible = result.Visible.ToList();

        // house identification: list all house prefabs of the current view for quick selection
        _houseComboUpdating = true;
        _cmbHouses.Items.Clear();
        var houses = result.HouseObjects;
        var fallback = result.HouseFallback;
        if (houses.Count == 0)
            _cmbHouses.Items.Add(new HouseItem { Obj = null, Label = "(no prefabs in this view — check object filter / map)" });
        else
        {
            _cmbHouses.Items.Add(new HouseItem { Obj = null, Label = $"(select a house — {houses.Count} found)" });
            foreach (var o in houses)
                _cmbHouses.Items.Add(new HouseItem { Obj = o, Fallback = fallback });
        }
        _cmbHouses.SelectedIndex = 0;
        _houseComboUpdating = false;

        var gridStatus = BindVisible(_visible, GridRowCapPlanner.DefaultLimit);
        if (!string.IsNullOrEmpty(gridStatus) && !string.Equals(gridStatus, _gridCapStatus, StringComparison.Ordinal))
        {
            _gridCapStatus = gridStatus;
            SetStatus(gridStatus);
        }
        else if (string.IsNullOrEmpty(gridStatus))
        {
            _gridCapStatus = null;
        }
    }

    private string? BindVisible(IReadOnlyList<MapObject> visible, int gridLimit = int.MaxValue)
    {
        string? gridStatus = null;
        List<MapObject> gridObjects;
        if (gridLimit != int.MaxValue)
        {
            var cap = RegionGridCapPlanner.Plan(visible.Count, gridLimit);
            gridObjects = visible.Take(cap.DisplayedCount).ToList();
            gridStatus = string.IsNullOrEmpty(cap.Status) ? null : cap.Status;
        }
        else
        {
            gridObjects = visible.ToList();
        }

        var binding = new BindingList<MapObject>(gridObjects) { AllowNew = false };
        _source.DataSource = binding;
        if (_grid.DataSource == null)
        {
            _grid.DataSource = _source;
        }
        else
        {
            // force refresh keeping old columns
            _grid.DataSource = null;
            _grid.DataSource = _source;
        }
        BalanceColumns();
        UiTheme.ApplyGrid(_grid);
        // Owner-relative actors (containers/interactables under a prefab) are drawn at their
        // composed world position; the region composite supplies explicit display positions.
        _canvas.SetOwnerLookup(!_regionMode && _map != null
            ? MapDisplayTransform.BuildLookup(_map.Objects)
            : null);
        _canvas.SetObjects(visible);
        _controller.SetVisible(visible);
        _viewport?.Invalidate();
        return gridStatus;
    }

    private void BalanceColumns()
    {
        if (_grid.Columns["Name"] is DataGridViewTextBoxColumn cName)
        {
            // Not frozen: the whole list (including Name) scrolls horizontally.
            cName.Frozen = false;
            cName.Width = 200;
        }
        if (_grid.Columns["ClassName"] is DataGridViewTextBoxColumn cc)
            cc.Width = 180;
        if (_grid.Columns["MeshPath"] is DataGridViewTextBoxColumn cm)
            cm.Width = 320;
        foreach (string col in new[] { "X", "Y", "Z", "SX", "SY", "SZ", "QX", "QY", "QZ", "QW" })
            if (_grid.Columns[col] != null) _grid.Columns[col]!.DefaultCellStyle.Format = "0.##";
        foreach (string col in new[] { "X", "Y", "Z" })
            if (_grid.Columns[col] is DataGridViewTextBoxColumn cm2) cm2.HeaderText = col + " (m)";
    }

    private bool IsVisibleIndex(int idx) => idx >= 0 && idx < _visible.Count;

    /// <summary>Append a structured entry to the visible history and mark the map edited.</summary>
    private void MarkCurrentMapModified()
    {
        var p = _map?.Path;
        if (EditHistoryService.MarkModified(p, _modifiedMaps, _session.ModifiedMaps))
        {
            ScheduleSessionSave();
            RefreshMapTreeModifiedColors(p);  // refresh colors without rebuilding tree
        }
    }

    private void RefreshMapTreeModifiedColors(string? modifiedPath)
    {
        if (string.IsNullOrEmpty(modifiedPath)) return;
        foreach (TreeNode group in _mapTree.Nodes)
        {
            foreach (TreeNode leaf in group.Nodes)
            {
                if (leaf.Tag is string path && string.Equals(path, modifiedPath, StringComparison.OrdinalIgnoreCase))
                {
                    leaf.ForeColor = Color.FromArgb(255, 90, 90);
                    return;
                }
            }
        }
    }

    private void UndoLastMove()
    {
        var result = _controller.Undo();
        if (result is null)
        {
            SetStatus(EditStatusFormatter.NothingToUndo());
            return;
        }
        MarkCurrentMapModified();
        SetStatus(EditStatusFormatter.Undo(result.Count, _controller.UndoDepth, _controller.RedoDepth));
    }

    private void RedoLastMove()
    {
        var result = _controller.Redo();
        if (result is null)
        {
            SetStatus(EditStatusFormatter.NothingToRedo());
            return;
        }
        MarkCurrentMapModified();
        SetStatus(EditStatusFormatter.Redo(result.Count, _controller.UndoDepth, _controller.RedoDepth));
    }

    /// <summary>Canvas-originated selection: mirror index selection into the shared controller.</summary>
    private void CanvasSelection(int idx)
    {
        if (_syncingSelection) return;
        var selected = _canvas.Selection
            .Where(IsVisibleIndex)
            .Select(i => _visible[i])
            .ToList();
        var primary = selected.Count > 0 ? selected[0] : null;
        _controller.SetSelection(selected, primary);
        if (_regionMode && _regionDisplay != null && !_routingRegionSelection && primary != null)
            _ = RouteRegionSelectionAsync();
    }

    /// <summary>Controller-originated selection: update both views without feedback loops.</summary>
    private void ControllerSelectionChanged(IReadOnlyList<MapObject> selected)
    {
        if (_syncingSelection) return;
        _syncingSelection = true;
        try
        {
            var mapped = SelectionIndexMapper.FromObjects(selected, _visible);
            _canvas.SetSelectionIndices(mapped.Indices);
            _grid.ClearSelection();
            foreach (var idx in mapped.Indices)
            {
                if (idx >= _grid.Rows.Count) continue;
                _grid.Rows[idx].Selected = true;
                if (idx == mapped.PrimaryIndex)
                {
                    _grid.FirstDisplayedScrollingRowIndex = Math.Max(0, idx - 8);
                    var nameCol = _grid.Columns["X"] ?? _grid.Columns[0];
                    if (nameCol is not null)
                        try { _grid.CurrentCell = _grid.Rows[idx].Cells[nameCol.Index]; } catch { }
                }
            }
            UpdateInfo();
            ScheduleSessionSave();
        }
        finally { _syncingSelection = false; }
    }

    private void GridSelection(object? sender, EventArgs e)
    {
        if (_syncingSelection) return;
        var rows = _grid.SelectedRows
            .Cast<DataGridViewRow>()
            .Where(r => r.Index >= 0 && r.Index < _visible.Count)
            .Select(r => (Index: r.Index, Obj: r.DataBoundItem as MapObject))
            .ToList();
        (int Index, MapObject? Obj)? currentRow = _grid.CurrentRow is { } row && row.Index < _visible.Count
            ? (row.Index, row.DataBoundItem as MapObject)
            : null;
        var mapped = SelectionIndexMapper.FromGrid(rows, currentRow, _visible);
        _controller.SetSelection(mapped.Selected, mapped.Primary);
        if (_regionMode && _regionDisplay != null && !_routingRegionSelection && mapped.Primary != null)
            _ = RouteRegionSelectionAsync();
    }

    private void SetStatus(string text, StatusSeverity severity = StatusSeverity.Info)
    {
        if (IsDisposed || _status.IsDisposed) return;
        _status.ForeColor = StatusSeverityPlanner.ForeColor(severity);
        _status.Text = EventLogBuffer.Append(_status.Text, text, DateTime.Now);
        _status.SelectionStart = _status.TextLength;
        _status.ScrollToCaret();
    }


    private void SetMode(MapEditMode mode) => _controller.ToggleMode(mode);

    private void ApplyModeToViews()
    {
        _syncingMode = true;
        try
        {
            _canvas.Mode = _controller.Mode switch
            {
                MapEditMode.Move => MapCanvas.EditMode.Move,
                MapEditMode.Rotate => MapCanvas.EditMode.Rotate,
                MapEditMode.Scale => MapCanvas.EditMode.Scale,
                _ => MapCanvas.EditMode.None,
            };
        }
        finally { _syncingMode = false; }
        UpdateModeButtons();
        UpdateInfo();
    }

    private void UpdateModeButtons()
    {
        if (_cmbMode is null || _cmbMode.IsDisposed) return;
        var idx = _controller.Mode switch
        {
            MapEditMode.Move => 1,
            MapEditMode.Rotate => 2,
            MapEditMode.Scale => 3,
            _ => 0,
        };
        if (_cmbMode.SelectedIndex == idx) return;
        _suppressModeCombo = true;
        _cmbMode.SelectedIndex = idx;
        _suppressModeCombo = false;
    }

    private void UpdateViewToggleStyle()
    {
        if (_chkView3D is null || _chkView3D.IsDisposed) return;
        _chkView3D.BackColor = _chkView3D.Checked ? UiTheme.Accent : UiTheme.Panel;
        _chkView3D.ForeColor = _chkView3D.Checked ? Color.Black : UiTheme.Text;
        _chkView3D.FlatAppearance.BorderColor = _chkView3D.Checked ? UiTheme.Accent : Color.FromArgb(90, 90, 90);
    }

    private void UpdateUndoRedoButtons()
    {
        if (_btnRedo is null || _btnRedo.IsDisposed) return;
        // Disabled Flat buttons render with a dark system text color on this theme.
        // Keep the button enabled and dim it explicitly instead.
        var active = _controller.CanRedo;
        _btnRedo.Enabled = true;
        _btnRedo.ForeColor = active ? UiTheme.Text : UiTheme.TextDim;
        _btnRedo.BackColor = UiTheme.Surface;
        _btnRedo.FlatAppearance.BorderColor = active ? UiTheme.Active : UiTheme.Surface;
        _btnRedo.FlatAppearance.BorderSize = 1;
        _btnRedo.Cursor = active ? Cursors.Hand : Cursors.Default;
    }


    private void UpdateInfo()
    {
        if (_infoMode == null || _infoMode.IsDisposed) return;
        string mode = _controller.Mode switch
        {
            MapEditMode.Move => "Bewegen",
            MapEditMode.Rotate => "Drehen",
            MapEditMode.Scale => "Skalieren",
            MapEditMode.None => L10n.T("info.modeNone", "Aus"),
            _ => "?",
        };
        _infoMode.Text = _controller.EditingEnabled ? $"Modus: {mode}" : "Modus: Nur Ansicht";
        _infoCoords.Text = _lastCursorWorld is { } p
            ? $"Maus: {p.X / 100:0.#} m N / {p.Y / 100:0.#} m O ({MapDisplayHelpers.CompassDirection(p)})"
            : "Maus: –";
        _infoZoom.Text = $"Zoom: {_canvas.Zoom:0.000}";
        _infoSelection.Text = $"Auswahl: {_controller.Selection.Count}";
    }
}
