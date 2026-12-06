using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SoD2MapViewer;

public sealed partial class MainForm
{
    private void InitUi()
    {
        _session = SessionState.Load();
        _sessionSaveTimer.Tick += (_, _) => { _sessionSaveTimer.Stop(); SaveSessionStateLight(); };
        FormClosed += (_, _) => { _sessionSaveTimer.Stop(); SaveSessionState(); _loader.Dispose(); };
        L10n.Language = L10n.NormalizeLanguage(_session.Language);
        L10n.Load();

        // Bundle the one-time startup restore values; keep history refresh dynamic.
        var restorePlan = SessionRestorePlanner.Create(_session);
        foreach (var p in restorePlan.ModifiedMaps) _modifiedMaps.Add(p);

        Text = $"State of Decay 2 — Map Viewer (v{typeof(MainForm).Assembly.GetName().Version?.ToString(3) ?? "?"})";
        Size = new Size(1400, 900);
        MinimumSize = new Size(900, 600);
        StartPosition = FormStartPosition.CenterScreen;
        WindowState = FormWindowState.Maximized;
        KeyPreview = true;
        KeyDown += (s, e) =>
        {
            if (e.KeyCode == Keys.F && ActiveControl is not TextBox)
            {
                _canvas.Fit();
                if (_chkView3D.Checked) _viewport.FitAll();
                e.Handled = true;
            }
            else if (e.Control && e.KeyCode == Keys.Z && ActiveControl is not TextBox)
            {
                UndoLastMove();
                e.Handled = true;
            }
            else if (e.Control && e.KeyCode == Keys.Y && ActiveControl is not TextBox)
            {
                RedoLastMove();
                e.Handled = true;
            }
            else if (_chkView3D.Checked && !e.Control &&
                     (ActiveControl == _viewport || _viewport.ContainsFocus) &&
                     (e.KeyCode == Keys.W || e.KeyCode == Keys.A || e.KeyCode == Keys.S ||
                      e.KeyCode == Keys.D || e.KeyCode == Keys.Z || e.KeyCode == Keys.Y))
            {
                if (e.Alt)
                {
                    var cam = CameraMoveMapper.Map((char)e.KeyCode, (ModifierKeys & Keys.Shift) != 0);
                    if (cam is not null) { _viewport.MoveCamera(cam); e.Handled = true; }
                }
                else
                {
                    var delta = NudgeMapper.Map((char)e.KeyCode, (ModifierKeys & Keys.Shift) != 0);
                    if (delta is not null) { _viewport.NudgeSelection(delta); MarkCurrentMapModified(); e.Handled = true; }
                }
            }
            else if (ActiveControl is not TextBox)
            {
                if (e.KeyCode == Keys.M) { SetMode(MapEditMode.Move); e.Handled = true; }
                else if (e.KeyCode == Keys.R) { SetMode(MapEditMode.Rotate); e.Handled = true; }
                else if (e.KeyCode == Keys.S) { SetMode(MapEditMode.Scale); e.Handled = true; }
                else if (e.KeyCode == Keys.P) { ShowCharacterPosition(); e.Handled = true; }
                else if (e.KeyCode == Keys.V) { OpenMeshViewerDialog(); e.Handled = true; }
                else if (e.KeyCode == Keys.Delete) { _canvas.DeleteSelection(); e.Handled = true; }
                else if (e.KeyCode == Keys.Escape)
                {
                    if (_controller.HasActiveTransform) _viewport.CancelTransform();
                    else _controller.ClearSelection();
                    e.Handled = true;
                }
                else if (_chkView3D.Checked && (e.KeyCode == Keys.Add || e.KeyCode == Keys.Oemplus))
                {
                    _viewport.ZoomBy(120f);
                    e.Handled = true;
                }
                else if (_chkView3D.Checked && (e.KeyCode == Keys.Subtract || e.KeyCode == Keys.OemMinus))
                {
                    _viewport.ZoomBy(-120f);
                    e.Handled = true;
                }
            }
        };

        // left: map filter + map list (grouped by region, collapsible) + legend
        var left = new Panel { Dock = DockStyle.Fill };
        _mapTree = new TreeView
        {
            Dock = DockStyle.Fill,
            Font = new Font("Consolas", 9f),
            BackColor = Color.FromArgb(30, 32, 38),
            ForeColor = Color.Gainsboro,
            LineColor = Color.FromArgb(90, 95, 110),
            BorderStyle = BorderStyle.None,
            HideSelection = false,
            CheckBoxes = true,
            ShowPlusMinus = true,
            ShowRootLines = true,
            FullRowSelect = true,
        };
        _mapTree.AfterSelect += MapTreeSelected;
        _mapTree.AfterCheck += (s, e) =>
        {
            if (_favoriteUpdating || e.Node is not { } node) return;
            _favoriteUpdating = true;
            try
            {
                if (node.Tag is string tag && tag.StartsWith("region:", StringComparison.Ordinal))
                {
                    int childCount = node.Nodes.Count;
                    if (childCount > 0)
                    {
                        var answer = MessageBox.Show(this,
                            $"Favoriten-Status für alle {childCount} Karten in dieser Region setzen?",
                            "Region", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                        if (answer != DialogResult.Yes)
                        {
                            node.Checked = !node.Checked; // revert the toggle
                            return;
                        }
                    }
                    foreach (TreeNode child in node.Nodes) child.Checked = node.Checked;
                    SyncFavoriteMaps(node.Nodes, node.Checked);
                }
                else if (node.Tag is string path && path.Length > 0)
                {
                    SetFavoriteMap(path, node.Checked);
                    if (node.Parent is { } parent)
                    {
                        bool all = parent.Nodes.Cast<TreeNode>().All(n => n.Checked);
                        if (parent.Checked != all) parent.Checked = all;
                    }
                }
            }
            finally { _favoriteUpdating = false; }
            SaveSessionState();
            RefreshFavoritesPanel();
        };
        _legendHost = new Panel { Dock = DockStyle.Bottom, Height = 180, BackColor = Color.FromArgb(32, 34, 40), Visible = false };
        _mapFilter = new TextBox
        {
            Dock = DockStyle.Top,
            PlaceholderText = L10n.T("toolbar.mapFilterPlaceholder", "Karten filtern (Name enthält...)"),
        };
        _mapFilter.TextChanged += (s, e) => ApplyMapFilter();

        left.Controls.Add(_mapTree);
        left.Controls.Add(_legendHost);
        left.Controls.Add(_mapFilter);

        _grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.DisplayedCells,
            RowHeadersVisible = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = true,
            Font = new Font("Consolas", 9f),
            BorderStyle = BorderStyle.None,
            BackgroundColor = Color.FromArgb(30, 32, 38),
            DefaultCellStyle = { ForeColor = Color.Gainsboro, BackColor = Color.FromArgb(30, 32, 38), SelectionForeColor = Color.Black, SelectionBackColor = Color.FromArgb(255, 200, 120) },
            ColumnHeadersDefaultCellStyle = { ForeColor = Color.Gainsboro, BackColor = Color.FromArgb(38, 40, 48) },
            EnableHeadersVisualStyles = false,
        };
        _grid.SelectionChanged += GridSelection;
        // X/Y/Z are stored in UE centimeters; display them in meters (like canvas/tooltip/copy)
        _grid.CellFormatting += (s, e) =>
        {
            if (e.ColumnIndex < 0 || e.RowIndex < 0) return;
            var prop = _grid.Columns[e.ColumnIndex].DataPropertyName;
            if (prop is "X" or "Y" or "Z" && e.Value != null)
            {
                try { e.Value = Convert.ToSingle(e.Value) / 100f; } catch { }
            }
            if (_grid.Rows[e.RowIndex].DataBoundItem is MapObject o && IsFavoriteObject(o))
                e.CellStyle.BackColor = Color.FromArgb(72, 62, 40);
            else
            {
                e.CellStyle.BackColor = Color.FromArgb(30, 32, 38);
                e.CellStyle.ForeColor = Color.Gainsboro;
            }
        };
        _canvas = new MapCanvas { Dock = DockStyle.Fill };
        _canvas.SelectionChanged += CanvasSelection;
        _canvas.ObjectMoved += CanvasObjectMoved;
        _canvas.ObjectsMovedTogether += CanvasObjectsMovedTogether;
        _canvas.ObjectRotated += CanvasObjectRotated;
        _canvas.ObjectScaled += CanvasObjectScaled;
        _canvas.ObjectDeleted += CanvasObjectDeleted;
        _canvas.ObjectsDeleted += CanvasObjectsDeleted;

        _controller.SelectionChanged += ControllerSelectionChanged;
        _controller.History += (kind, detail) => AddHistory(kind, detail);
        _controller.StateChanged += () =>
        {
            if (!IsDisposed)
            {
                _source.ResetBindings(false);
                _grid.Refresh();
            }
            _canvas.Invalidate();
            _viewport?.Invalidate();
        };
        _controller.ModeChanged += _ => ApplyModeToViews();
        _controller.SnapChanged += snap =>
        {
            _syncingMode = true;
            try { _canvas.SnapCm = snap; }
            finally { _syncingMode = false; }
        };
        _controller.EditingChanged += enabled =>
        {
            _syncingMode = true;
            try { _canvas.EditingEnabled = (_regionDisplay == null) ? enabled : false; }
            finally { _syncingMode = false; }
            UpdateInfo();
        };
        _controller.UndoRedoChanged += UpdateUndoRedoButtons;

        _viewport = new MapViewport3D(_controller);
        _viewport.StatusChanged += s => SetStatus(s);

        _viewSplit = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Vertical,
            BackColor = Color.FromArgb(30, 32, 38),
            SplitterWidth = 6,
        };
        _viewSplit.Panel1.Controls.Add(_canvas);
        _viewSplit.Panel2.Controls.Add(_viewport);
        // Panel2Collapsed must not be set before the splitter has a real Width.

        _leftColumn = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            SplitterWidth = 6,
            BackColor = Color.FromArgb(22, 24, 29),
        };
        _leftColumn.Panel1.Controls.Add(left);
        _leftColumn.Panel2.Controls.Add(_grid);

        var chkShowMaps = UiTheme.Check(L10n.T("toolbar.showMaps", "Karten"));
        chkShowMaps.Checked = true;
        _chkShowMaps = chkShowMaps;
        var chkShowLegend = UiTheme.Check(L10n.T("toolbar.showLegend", "Legende"));
        chkShowLegend.Checked = false;
        _chkShowLegend = chkShowLegend;
        chkShowLegend.CheckedChanged += (_, _) => { _legendHost.Visible = chkShowLegend.Checked; ScheduleSessionSave(); };
        var chkShowView = UiTheme.Check(L10n.T("toolbar.showMeshCanvas", "Objektliste"));
        chkShowView.Checked = true;
        _chkShowView = chkShowView;
        chkShowMaps.CheckedChanged += (_, _) =>
        {
            if (!chkShowMaps.Checked && !chkShowView.Checked) { chkShowMaps.Checked = true; return; }
            _leftColumn.Panel1Collapsed = !chkShowMaps.Checked;
            ScheduleSessionSave();
        };
        chkShowView.CheckedChanged += (_, _) =>
        {
            if (!chkShowMaps.Checked && !chkShowView.Checked) { chkShowView.Checked = true; return; }
            _leftColumn.Panel2Collapsed = !chkShowView.Checked;
            ScheduleSessionSave();
        };

        // outer splitter: left column (maps + object list) | right area (2D/3D split view)
        var outer = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Vertical,
            IsSplitterFixed = false,
        };
        _outerSplit = outer;
        outer.Panel1.Controls.Add(_leftColumn);
        outer.Panel2.Controls.Add(_viewSplit);

        // top toolbar (responsive flow layout, no absolute positioning -> no overlaps)
        // Top toolbar: two grouped, auto-sizing rows (no fixed height -> nothing gets clipped)
        var top = new Panel { Dock = DockStyle.Top, AutoSize = true, BackColor = UiTheme.Surface };
        var rowActions = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, WrapContents = true,
            FlowDirection = FlowDirection.LeftToRight,
            Padding = new Padding(8, 2, 8, 2), BackColor = Color.Transparent,
        };
        var rowTools = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, WrapContents = true,
            FlowDirection = FlowDirection.LeftToRight,
            Padding = new Padding(8, 2, 8, 6), BackColor = Color.Transparent,
        };
        var rowMain = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, WrapContents = true,
            FlowDirection = FlowDirection.LeftToRight,
            Padding = new Padding(8, 6, 8, 2), BackColor = Color.Transparent,
        };

        // --- row 1: game + filters ---
        var btnOpen = UiTheme.Button(L10n.T("toolbar.openFolder", "Spielordner wählen..."));
        btnOpen.Click += (s, e) => PickGameDir();
        var labelMap = UiTheme.Label(L10n.T("toolbar.objectFilter", "Objektfilter:"));
        _search = UiTheme.Field(320, L10n.T("toolbar.objectFilterPlaceholder", "Name / Klasse / Mesh enthält..."));
        _search.TextChanged += (s, e) => ApplyFilter();

        // --- row 2: selection + actions ---
        var labelHouse = UiTheme.Label(L10n.T("toolbar.house", "Haus:"));
        _cmbHouses = UiTheme.Combo(300);
        _cmbHouses.DropDownWidth = 420;
        _cmbHouses.SelectedIndexChanged += (s, e) =>
        {
            if (_houseComboUpdating) return;
            if (_cmbHouses.SelectedItem is HouseItem { Obj: { } h })
            {
                var idx = _visible.IndexOf(h);
                if (idx < 0) { SetStatus("Haus nicht in der aktuellen Ansicht — Objektfilter leeren."); return; }
                _canvas.SelectHouseGroup(idx);
                SetStatus($"Hausgruppe ausgewählt: {h.Name} — {_canvas.Selection.Count} Objekte innerhalb von {_canvas.HouseSelectRadiusCm / 100:0} m. " +
                          "Im Modus 'Bewegen' ziehen, dann 'Mod-.pak exportieren', damit das Haus im Spiel am neuen Ort erscheint.");
            }
        };
        var labelSite = UiTheme.Label(L10n.T("toolbar.site", "Site:"));
        _cmbSites = UiTheme.Combo(340);
        _cmbSites.DropDownWidth = 460;
        _cmbSites.SelectionChangeCommitted += async (s, e) =>
        {
            if (_siteComboUpdating) return;
            if (_cmbSites.SelectedItem is not string label) return;
            var entry = _siteEntries.FirstOrDefault(x => x.Label == label);
            if (entry.Index < 0) return;
            // region-wide list: the entry points at another tile — load it first, then select the site
            if (entry.Tile.Length > 0 && (_map == null || !string.Equals(_map.Path, entry.Tile, StringComparison.OrdinalIgnoreCase)))
            {
                _pendingSiteIndex = entry.Index;
                SetStatus($"Lade Tile für Site: {Path.GetFileName(entry.Tile)} ...");
                await LoadMapPathAsync(entry.Tile); // applies _pendingSiteIndex on completion
                return;
            }
            SelectSiteByIndex(entry.Index);
        };
        _chkEdit = UiTheme.Check(L10n.T("toolbar.edit", "Bearbeiten (Objekte ziehen)"));
        _chkEdit.Appearance = Appearance.Button;
        _chkEdit.AutoSize = true;
        _chkEdit.FlatStyle = FlatStyle.Flat;
        _chkEdit.BackColor = UiTheme.Surface;
        _chkEdit.ForeColor = UiTheme.Danger;
        _chkEdit.FlatAppearance.BorderColor = UiTheme.Danger;
        _chkEdit.CheckedChanged += (s, e) =>
        {
            _chkEdit.BackColor = _chkEdit.Checked ? UiTheme.Danger : UiTheme.Surface;
            _chkEdit.ForeColor = _chkEdit.Checked ? Color.Black : UiTheme.Danger;
            _controller.SetEditing(_chkEdit.Checked);
            UpdateInfo();
        };

        var btnExport = UiTheme.Button(L10n.T("toolbar.export", "Mod-.pak exportieren..."));
        btnExport.Click += async (s, e) => await ExportModPakAsync();
        var btnAdjustZ = UiTheme.Button(L10n.T("toolbar.height", "Höhe anpassen (Z)…"));
        btnAdjustZ.Click += (s, e) => AdjustSelectionHeight();
        var btnChar = UiTheme.Button("📍 " + L10n.T("toolbar.showCharacter", "Figur anzeigen (P)"));
        btnChar.BackColor = UiTheme.Accent;
        btnChar.ForeColor = Color.Black;
        btnChar.FlatAppearance.BorderColor = UiTheme.Accent;
        btnChar.Click += (s, e) => ShowCharacterPosition();
        _btnChar = btnChar;
        var btnUndo = UiTheme.Button(L10n.T("toolbar.undo", "Rückgängig"));
        btnUndo.Click += (s, e) => UndoLastMove();
        _btnRedo = UiTheme.Button(L10n.T("toolbar.redo", "Wiederholen"));
        _btnRedo.Click += (s, e) => RedoLastMove();
        var btnMeshViewer = UiTheme.Button(L10n.T("toolbar.meshViewer", "Mesh-Viewer"));
        btnMeshViewer.Click += (s, e) => OpenMeshViewerDialog();

        _btnFavorites = UiTheme.Button(L10n.T("toolbar.favorites", "★ Favoriten ▾"));
        var favMenu = new ContextMenuStrip { Renderer = UiTheme.MenuRenderer, ForeColor = UiTheme.Text };
        favMenu.Items.Add(L10n.T("menu.favMark", "Als Favoriten markieren"), null, (s, e) => SetObjectFavorites(true));
        favMenu.Items.Add(L10n.T("menu.favUnmark", "Favorit entfernen"), null, (s, e) => SetObjectFavorites(false));
        _miFavObjectsOnly = new ToolStripMenuItem(L10n.T("menu.favOnly", "Nur Favoriten anzeigen")) { CheckOnClick = true };
        _miFavObjectsOnly.CheckedChanged += (s, e) => ApplyFilter();
        favMenu.Items.Add(_miFavObjectsOnly);
        favMenu.Items.Add(L10n.T("menu.copyNames", "Namen kopieren"), null, (s, e) => CopySelectedNames());
        _btnFavorites.Click += (s, e) => favMenu.Show(_btnFavorites, new Point(0, _btnFavorites.Height));

        _cmbMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
        _cmbMode.Items.AddRange(new object[]
        {
            L10n.T("toolbar.modeNone", "—"),
            L10n.T("toolbar.move", "Bewegen (M)"),
            L10n.T("toolbar.rotate", "Drehen (R)"),
            L10n.T("toolbar.scale", "Skalieren (S)"),
        });
        _cmbMode.SelectedIndex = 0;
        _cmbMode.SelectedIndexChanged += (_, _) =>
        {
            if (_suppressModeCombo) return;
            var mode = _cmbMode.SelectedIndex switch
            {
                1 => MapEditMode.Move,
                2 => MapEditMode.Rotate,
                3 => MapEditMode.Scale,
                _ => MapEditMode.None,
            };
            _controller.SetMode(mode);
        };

        _cmbSnap = UiTheme.Combo(118,
            L10n.T("toolbar.snapOff", "Raster: Aus"),
            L10n.T("toolbar.snap05", "Raster: 0,5 m"),
            L10n.T("toolbar.snap1", "Raster: 1 m"),
            L10n.T("toolbar.snap5", "Raster: 5 m"));
        _cmbSnap.SelectedIndex = 0;
        _cmbSnap.SelectedIndexChanged += (s, e) =>
        {
            var snap = _cmbSnap.SelectedIndex switch { 1 => 50, 2 => 100, 3 => 500, _ => 0 };
            _controller.SetSnapCm(snap);
            SetStatus(snap == 0 ? "Raster aus." : $"Raster aktiv: {snap / 100:0.#} m.");
        };
        var btnHelp = UiTheme.Button(L10n.T("toolbar.help", "? Hilfe"));
        _btnHelp = btnHelp;
        btnHelp.Click += (s, e) => { using var dlg = new ShortcutHelpDialog(); dlg.ShowDialog(this); };

        var injectMenu = new ContextMenuStrip { Renderer = UiTheme.MenuRenderer, ForeColor = UiTheme.Text };
        injectMenu.Items.Add(L10n.T("menu.injectVehicle", "Fahrzeug einfügen..."), null, (s, e) => OpenInjectDialog(null));
        injectMenu.Items.Add(L10n.T("menu.injectItem", "Gegenstand einfügen..."), null, (s, e) => OpenItemInjectDialog());
        injectMenu.Items.Add(L10n.T("menu.injectAtPlayer", "Am Spieler einfügen"), null, (s, e) =>
        {
            if (_canvas.PlayerWorldPos is { } p)
            {
                // 10m "in front" (default: +X); yaw unknown from save. Adjust in dialog if needed.
                var ahead = new System.Drawing.PointF(p.X + 1000f, p.Y);
                OpenInjectDialog(ahead, _canvas.PlayerWorldZCm, 0f,
                    L10n.T("dialog.injectAtPlayerHint", "Hinweis: Beim Injizieren am Spieler am besten auf freier Fläche stehen (sonst spawnt das Fahrzeug evtl. in einem Objekt). Position/Yaw/Höhe ggf. anpassen."));
                SetStatus("Einfügen: Spieler-Pos + 10 m (X). Tipp: auf freier Fläche stehen. Position/Yaw/Höhe ggf. anpassen.");
            }
            else
                SetStatus("Keine Spielerposition bekannt — zuerst 'Figur anzeigen' klicken.");
        });
        injectMenu.Items.Add(L10n.T("menu.platformAtPlayer", "Plattform an Spieler-Position..."), null, (s, e) => OpenPlatformInjectDialog());

        var btnInjectMenu = UiTheme.Button(L10n.T("toolbar.inject", "Einfügen ▾"));
        btnInjectMenu.Click += (s, e) => injectMenu.Show(btnInjectMenu, new Point(0, btnInjectMenu.Height));
        _chkBg = UiTheme.Check(L10n.T("toolbar.bg", "Hintergrundkarte (Spiel-Asset)"), true);
        _chkBg.CheckedChanged += (s, e) => { _canvas.ShowBgBase = _chkBg.Checked; _canvas.Invalidate(); };
        _canvas.ShowBgBase = true;
        _chkSites = UiTheme.Check(L10n.T("toolbar.sites", "Sites (tgc)"));
        _chkSites.CheckedChanged += (s, e) => { _canvas.ShowSites = _chkSites.Checked; _canvas.Invalidate(); };
        _chkView3D = UiTheme.Check(L10n.T("toolbar.view3d", "3D-Ansicht"));
        _chkView3D.Appearance = Appearance.Button;
        _chkView3D.AutoSize = true;
        _chkView3D.TextAlign = ContentAlignment.MiddleCenter;
        _chkView3D.FlatStyle = FlatStyle.Flat;
        _chkView3D.FlatAppearance.BorderColor = Color.FromArgb(90, 90, 90);
        InitRegionToolbar();
        InitBackgroundAutoFitToolbar();
        _chkWholeMap3D = UiTheme.Check(L10n.T("toolbar.wholeMap3D", "Ganze Karte (Mesh)"));
        _chkWholeMap3D.Enabled = _chkView3D.Checked;
        _chkWholeMap3D.CheckedChanged += (s, e) =>
        {
            _viewport.SetSceneMode(_chkWholeMap3D.Checked ? SceneBuildMode.WholeMap : SceneBuildMode.VisibleOnly);
        };
        _chkView3D.CheckedChanged += (s, e) =>
        {
            _viewSplit.Panel2Collapsed = !_chkView3D.Checked;
            _chkWholeMap3D.Enabled = _chkView3D.Checked;
            UpdateViewToggleStyle();
            if (_chkView3D.Checked)
            {
                var min = _viewSplit.Panel1MinSize;
                var max = _viewSplit.Width - _viewSplit.SplitterWidth - _viewSplit.Panel2MinSize;
                if (max >= min)
                    _viewSplit.SplitterDistance = Math.Clamp(_viewSplit.Width / 2, min, max);
                _viewport.Focus();
                if (_chkWholeMap3D.Checked)
                {
                    if (_viewport.SceneMode == SceneBuildMode.WholeMap)
                        _viewport.FitAll();
                    else
                        _viewport.SetSceneMode(SceneBuildMode.WholeMap);
                }
                else
                {
                    _viewport.SetSceneMode(SceneBuildMode.VisibleOnly);
                    _viewport.FitSelection();
                    _viewport.Invalidate();
                }
            }
            ScheduleSessionSave();
        };
        _chkEditBg = UiTheme.Check(L10n.T("toolbar.fineTune", "Feinjustierung (Drag)"));
        _chkEditBg.CheckedChanged += (s, e) => { _canvas.EditBgOffset = _chkEditBg.Checked; _canvas.Invalidate(); };

        var btnLang = UiTheme.Button(L10n.Language == "en" ? "🌐 EN" : "🌐 DE");
        btnLang.Click += (s, e) =>
        {
            L10n.Language = L10n.Language == "en" ? "de" : "en";
            btnLang.Text = L10n.Language == "en" ? "🌐 EN" : "🌐 DE";
            L10n.Save(_session);
            SessionState.Save(_session);
            Application.Restart();
        };

        var btnUpdate = UiTheme.Button(L10n.T("toolbar.update", "Update?"));
        btnUpdate.Click += (_, _) =>
        {
            using var dlg = new UpdateDialog(_session, ScheduleSessionSave, checkImmediately: true);
            dlg.ShowDialog(this);
        };

        rowMain.Controls.AddRange(new Control[]
        {
            UiTheme.Label(L10n.T("toolbar.game", "Spiel"), bold: true), btnOpen,
            UiTheme.Label(L10n.T("toolbar.filter", "Filter"), bold: true), labelMap, _search,
        });
        rowActions.Controls.AddRange(new Control[]
        {
            UiTheme.Label(L10n.T("toolbar.selection", "Auswahl"), bold: true), labelHouse, _cmbHouses, labelSite, _cmbSites,
            UiTheme.Label(L10n.T("toolbar.actions", "Aktionen"), bold: true), btnChar, btnExport, btnAdjustZ, btnInjectMenu, btnUndo, _btnRedo, btnMeshViewer, _btnFavorites,
        });
        rowTools.Controls.AddRange(new Control[]
        {
            UiTheme.Label(L10n.T("toolbar.mode", "Modus"), bold: true), _cmbMode, _cmbSnap,
        });
        // C23: tooltips for every toolbar action.
        _tips.SetToolTip(btnOpen, "Spielordner mit den .pak-Dateien wählen");
        _tips.SetToolTip(btnChar, "Spielerposition aus dem Save anzeigen (P)");
        _tips.SetToolTip(btnExport, "Änderungen als Mod-.pak exportieren");
        _tips.SetToolTip(btnAdjustZ, "Höhe (Z) der Auswahl anpassen");
        _tips.SetToolTip(btnUndo, "Letzte Änderung rückgängig machen (Ctrl+Z)");
        _tips.SetToolTip(_btnRedo, "Letzte rückgängig gemachte Änderung wiederholen (Ctrl+Y)");
        _tips.SetToolTip(btnMeshViewer, "Mesh-Viewer öffnen (V)");
        _tips.SetToolTip(btnHelp, "Tastenkürzel und Hilfe anzeigen");
        _tips.SetToolTip(btnLang, "Sprache wechseln (DE/EN) – startet den Viewer neu");
        _tips.SetToolTip(btnUpdate, "Auf neue Version prüfen (nur Anzeige, kein Download)");
        _tips.SetToolTip(_cmbMode, "Bearbeitungsmodus wählen (M/R/S, nochmal = aus)");
        _tips.SetToolTip(_chkEdit, "Bearbeitung aktivieren/deaktivieren");
        _tips.SetToolTip(_chkView3D, "3D-Viewport neben der 2D-Karte ein-/ausblenden (schreibgeschützt)");
        _tips.SetToolTip(_chkWholeMap3D, "Zeigt alle Mesh-Objekte der Karte, körperlose Aktoren bleiben in 2D, Auswahl nur für 2D-sichtbare Objekte.");

        InitViewMenus();

        rowTools.Controls.AddRange(new Control[]
        {
            UiTheme.Label(L10n.T("toolbar.view", "Ansicht"), bold: true), _viewMenusToolStrip,
            _chkEdit,
            UiTheme.Label(L10n.T("toolbar.language", "Sprache"), bold: true), btnLang, btnUpdate,
        });

        // WinForms docks the last-added control first: main / actions / tools from top to bottom.
        top.Controls.Add(rowTools);
        top.Controls.Add(rowActions);
        top.Controls.Add(rowMain);
        _canvas.WorldRightClicked += w => OpenInjectDialog(w);
        FormClosing += (s, e) => SaveSessionState();

        // Bottom: ONE area that collects all status messages, plus a compact live info row
        var bottom = new Panel { Dock = DockStyle.Fill, BackColor = UiTheme.SurfaceAlt };
        _status = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            BorderStyle = BorderStyle.None,
            BackColor = UiTheme.SurfaceAlt,
            ForeColor = Color.FromArgb(195, 200, 210),
            Font = UiTheme.DataFont,
            WordWrap = false,
        };
        var infoRow = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 26, BackColor = Color.FromArgb(26, 28, 33), FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = false, Padding = new Padding(4, 0, 0, 0) };
        _infoSelection = UiTheme.InfoLabel(L10n.T("info.selection", "Auswahl: –"), 130);
        _infoZoom = UiTheme.InfoLabel(L10n.T("info.zoom", "Zoom: –"), 120);
        _infoCoords = UiTheme.InfoLabel(L10n.T("info.mouse", "Maus: –"), 340);
        _infoMode = UiTheme.InfoLabel(L10n.T("info.mode", "Modus: –"), 190);
        foreach (var lbl in new[] { _infoSelection, _infoZoom, _infoCoords, _infoMode }) lbl.Dock = DockStyle.None;
        // Add right-to-left so the visual order is Modus | Maus | Zoom | Auswahl.
        infoRow.Controls.Add(_infoMode);
        infoRow.Controls.Add(_infoCoords);
        infoRow.Controls.Add(_infoZoom);
        infoRow.Controls.Add(_infoSelection);

        var logHeader = new Panel { Dock = DockStyle.Top, Height = 26, BackColor = Color.FromArgb(26, 28, 33) };
        var btnClearLog = UiTheme.Button(L10n.T("log.clear", "Leeren"));
        btnClearLog.Dock = DockStyle.Right;
        btnClearLog.Click += (s, e) => _status.Clear();
        logHeader.Controls.Add(UiTheme.Label(L10n.T("log.events", "Ereignisse"), bold: true));
        logHeader.Controls.Add(btnClearLog);

        bottom.Controls.Add(_status);
        bottom.Controls.Add(infoRow);
        bottom.Controls.Add(logHeader);

        // favorites panel (above the event log), both inside a resizable splitter
        _favPanel = new Panel { Dock = DockStyle.Fill, BackColor = UiTheme.SurfaceAlt };
        var favHeader = new Panel { Dock = DockStyle.Top, Height = 26, BackColor = Color.FromArgb(26, 28, 33) };
        favHeader.Controls.Add(UiTheme.Label(L10n.T("favorites.title", "★ Favoriten"), bold: true));
        _favList = new ListBox
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            BackColor = UiTheme.SurfaceAlt,
            ForeColor = Color.FromArgb(195, 200, 210),
            Font = UiTheme.DataFont,
            IntegralHeight = false,
        };
        _favList.AccessibleName = AccessibilityPolicyPlanner.ForControl(L10n.T("favorites.title", "? Favoriten")).Name;
        _favList.DoubleClick += async (s, e) => await ActivateFavoriteEntry();
        _favList.KeyDown += async (s, e) =>
        {
            if (e.KeyCode is Keys.Enter or Keys.Return) { e.Handled = true; await ActivateFavoriteEntry(); }
        };
        _favEmpty = new Label
        {
            Dock = DockStyle.Fill,
            Text = L10n.T("favorites.empty", "(keine Favoriten)"),
            ForeColor = Color.FromArgb(140, 145, 155),
            BackColor = UiTheme.SurfaceAlt,
            Font = UiTheme.DataFont,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(8, 0, 0, 0),
            Visible = false,
        };
        _favPanel.Controls.Add(_favEmpty);
        _favPanel.Controls.Add(_favList);
        _favPanel.Controls.Add(favHeader);

        // History panel (right of the favorites): chronological "what was done" log.
        var historyPanel = new Panel { Dock = DockStyle.Fill, BackColor = UiTheme.SurfaceAlt };
        var historyHeader = new Panel { Dock = DockStyle.Top, Height = 26, BackColor = Color.FromArgb(26, 28, 33) };
        historyHeader.Controls.Add(UiTheme.Label(L10n.T("history.title", "↺ History (was wurde gemacht)"), bold: true));
        _historyList = new ListBox
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            BackColor = UiTheme.SurfaceAlt,
            ForeColor = Color.FromArgb(195, 200, 210),
            Font = UiTheme.DataFont,
            IntegralHeight = false,
        };
        historyPanel.Controls.Add(_historyList);
        historyPanel.Controls.Add(historyHeader);

        var favHistorySplit = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Vertical,
            SplitterDistance = 260,
            Panel1MinSize = 120,
            Panel2MinSize = 120,
            BackColor = UiTheme.SurfaceAlt,
        };
        favHistorySplit.Panel1.Controls.Add(_favPanel);
        favHistorySplit.Panel2.Controls.Add(historyPanel);

        _bottomSplit = new SplitContainer
        {
            Dock = DockStyle.Bottom,
            Orientation = Orientation.Horizontal,
            Height = Math.Clamp(_session.BottomSplitHeight, 120, 700),
            Panel1MinSize = 40,
            Panel2MinSize = 60,
            BackColor = UiTheme.SurfaceAlt,
        };
        _bottomSplit.SplitterDistance = Math.Clamp(_session.FavSplitDistance, 40, _bottomSplit.Height - 60);
        _bottomSplit.Panel1.Controls.Add(favHistorySplit);
        _bottomSplit.Panel2.Controls.Add(bottom);

        Controls.Add(outer);
        Controls.Add(_bottomSplit);
        Controls.Add(top);

        // Persist layout changes (debounced).
        outer.SplitterMoved += (_, _) => ScheduleSessionSave();
        _leftColumn.SplitterMoved += (_, _) => ScheduleSessionSave();
        _viewSplit.SplitterMoved += (_, _) => ScheduleSessionSave();
        _bottomSplit.SplitterMoved += (_, _) => ScheduleSessionSave();

        _canvas.ModeChanged += mode =>
        {
            if (_syncingMode) return;
            _controller.SetMode(mode switch
            {
                MapCanvas.EditMode.Move => MapEditMode.Move,
                MapCanvas.EditMode.Rotate => MapEditMode.Rotate,
                MapCanvas.EditMode.Scale => MapEditMode.Scale,
                _ => MapEditMode.None,
            });
        };
        _canvas.CursorWorldChanged += p => { _lastCursorWorld = p; UpdateInfo(); };
        _controller.SetMode(MapEditMode.Move);
        _controller.SetSnapCm(0);
        _controller.SetEditing(false);
        UpdateModeButtons();
        UpdateUndoRedoButtons();
        UpdateInfo();
        RefreshFavoritesPanel();
        RefreshHistoryList();

        // Set splitter distances once the form's actual size is known
        Load += (s, e) =>
        {
            // Restore persisted layout visibility BEFORE splitter setup.
            _chkShowMaps.Checked = _session.ShowMaps;
            _chkShowView.Checked = _session.ShowObjectList;
            _chkShowLegend.Checked = _session.ShowLegend;
            _legendHost.Visible = _chkShowLegend.Checked;

            // left column: maps (top) / object list (bottom)
            _leftColumn.Panel1MinSize = 120;
            _leftColumn.Panel2MinSize = 180;
            var lcAvail = _leftColumn.Height - _leftColumn.SplitterWidth;
            int lcDist;
            if (_session.LeftColumnSplitRatio.HasValue)
                lcDist = (int)(lcAvail * (_session.LeftColumnSplitRatio.Value / 100.0));
            else
                lcDist = lcAvail / 3;
            SetSplitterSafe(_leftColumn, lcAvail, lcDist);

            // 2D and 3D share the lower area (3D starts collapsed; 2D fills it).
            _viewSplit.Panel1MinSize = Math.Min(200, Math.Max(40, (_viewSplit.Width - _viewSplit.SplitterWidth) / 2));
            _viewSplit.Panel2MinSize = _viewSplit.Panel1MinSize;
            _chkView3D.Checked = _session.View3D;
            _viewSplit.Panel2Collapsed = !_chkView3D.Checked;
            if (!_viewSplit.Panel2Collapsed)
            {
                int vsDist;
                if (_session.ViewSplitRatio.HasValue)
                    vsDist = (int)(_viewSplit.Width * (_session.ViewSplitRatio.Value / 100.0));
                else
                    vsDist = _viewSplit.Width / 2;
                SetSplitterSafe(_viewSplit, _viewSplit.Width - _viewSplit.SplitterWidth, vsDist);
            }
            UpdateViewToggleStyle();

            // outer: left column (maps + object list) | right split view
            outer.Panel1MinSize = 260;
            outer.Panel2MinSize = 320;
            var outerAvail = outer.Width - outer.SplitterWidth;
            int oDist;
            if (_session.OuterSplitRatio.HasValue)
                oDist = (int)(outerAvail * (_session.OuterSplitRatio.Value / 100.0));
            else
                oDist = (int)(outerAvail * 0.42f);
            SetSplitterSafe(outer, outerAvail, oDist);
            UiTheme.ApplyGrid(_grid);
        };

        // Variant A: optionale Updateprüfung beim Start — nur Anzeige, kein Download.
        Shown += async (_, _) =>
        {
            if (!_session.CheckUpdatesOnStartup) return;
            var (info, _) = await UpdateChecker.CheckAsync();
            if (info == null || !UpdateChecker.IsNewer(info.LatestVersion, UpdateChecker.CurrentVersion))
                return;   // offline oder aktuell → keine Störung
            using var dlg = new UpdateDialog(_session, ScheduleSessionSave, prefetched: info);
            dlg.ShowDialog(this);
        };

        // restore session (filters + game dir) before first init
        if (!string.IsNullOrWhiteSpace(restorePlan.ObjectFilter))
            _search.Text = restorePlan.ObjectFilter;
        if (!string.IsNullOrWhiteSpace(restorePlan.MapFilter))
            _mapFilter.Text = restorePlan.MapFilter;
        if (!string.IsNullOrWhiteSpace(restorePlan.GameDir) && System.IO.Directory.Exists(restorePlan.GameDir))
            _loader.GameDirectory = restorePlan.GameDir!;

        BeginInitGame();
    }

    /// <summary>
    /// Assigns a splitter distance only when both panels' minimum sizes fit.
    /// On very small windows max &lt; min; Math.Clamp would throw and assigning min
    /// anyway would be an invalid SplitterDistance. Keep the current layout then.
    /// </summary>
    private static void SetSplitterSafe(SplitContainer sp, int available, int desired)
    {
        var min = sp.Panel1MinSize;
        var max = available - sp.Panel2MinSize;
        if (max < min) return;
        sp.SplitterDistance = Math.Clamp(desired, min, max);
    }
}

