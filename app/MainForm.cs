using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SoD2MapViewer;

public sealed class MainForm : Form
{
    private MapLoader _loader = new();   // C25: replaceable so old providers can be disposed
    private static readonly string DefaultGameDir = @"D:\Games\State of Decay 2\StateOfDecay2";

    private readonly TreeView _mapTree = null!;
    private readonly DataGridView _grid = null!;
    private readonly MapCanvas _canvas = null!;
    private readonly TextBox _search = null!;
    private readonly TextBox _status = null!;
    private readonly Label _infoMode = null!;
    private readonly Label _infoCoords = null!;
    private readonly Label _infoZoom = null!;
    private readonly Label _infoSelection = null!;
    private readonly Button _btnModeMove = null!;
    private readonly Button _btnModeRotate = null!;
    private readonly Button _btnModeScale = null!;
    private readonly Button _btnRedo = null!;
    private readonly ComboBox _cmbSnap = null!;
    private readonly Button _btnFavorites = null!;
    private readonly ToolStripMenuItem _miFavObjectsOnly = null!;
    private bool _favoriteUpdating;
    private PointF? _lastCursorWorld;
    private readonly Panel _legendHost = null!;
    private readonly SplitContainer _bottomSplit = null!;
    private readonly SplitContainer _viewSplit = null!;
    private readonly MapViewport3D _viewport = null!;
    private readonly CheckBox _chkView3D = null!;
    private readonly Panel _favPanel = null!;
    private readonly ListBox _favList = null!;
    private readonly Label _favEmpty = null!;
    private readonly List<string> _favEntryKeys = new();

    private MapModel? _map;
    private CancellationTokenSource? _mapLoadCts;
    private int _mapLoadSequence;
    private readonly BindingSource _source = new();
    private List<MapObject> _visible = new();
    private readonly TextBox _mapFilter = null!;
    private readonly CheckBox _chkEdit = null!;
    private CheckBox _chkBg = null!;
    private CheckBox _chkSites = null!;
    private CheckBox _chkEditBg = null!;
    private readonly ComboBox _cmbHouses = null!;
    private readonly ComboBox _cmbSites = null!;
    private bool _houseComboUpdating;
    private bool _siteComboUpdating;
    private readonly List<(string Label, int Index, string Tile)> _siteEntries = new(); // Tile = "" -> current tile (_canvas.Sites), else tile map path (region-wide list)
    private int _pendingSiteIndex = -1; // site to select after the pending tile load finishes
    private readonly MapEditController _controller = new();
    private bool _syncingSelection;
    private bool _syncingMode;
    /// <summary>Map paths edited at least once this session (red in the map filter).</summary>
    private readonly HashSet<string> _modifiedMaps = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Structured edit history: what was done, von -&gt; nach.</summary>
    private readonly ListBox _historyList = null!;
    private SessionStateData _session = null!;
    // C17: debounce session writes — edits fire many times per drag.
    private readonly System.Windows.Forms.Timer _sessionSaveTimer = new() { Interval = 500 };
    private readonly ToolTip _tips = new();   // C23
    private List<string>? _pendingRestoreSelectionNames;
    private string? _pendingRestorePrimaryName;

    private sealed class HouseItem
    {
        public MapObject? Obj;
        public bool Fallback;     // listed via generic prefab fallback (not house/home-named)
        public string? Label;
        public override string ToString()
        {
            if (Obj == null) return Label ?? "(house: none — click or right-click the map)";
            return (Fallback ? "[prefab] " : "") + $"{Obj.Name}  ({Obj.X / 100:0.#}, {Obj.Y / 100:0.#} m)";
        }
    }

    public MainForm()
    {
        _session = SessionState.Load();
        _sessionSaveTimer.Tick += (_, _) => { _sessionSaveTimer.Stop(); SaveSessionStateLight(); };
        FormClosed += (_, _) => { _sessionSaveTimer.Stop(); SaveSessionState(); _loader.Dispose(); };
        L10n.Language = L10n.NormalizeLanguage(_session.Language);
        L10n.Load();

        // Restore modified-map markers and the edit history from the last session.
        foreach (var p in _session.ModifiedMaps) _modifiedMaps.Add(p);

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
        _legendHost = new Panel { Dock = DockStyle.Bottom, Height = 180, BackColor = Color.FromArgb(32, 34, 40) };
        _mapFilter = new TextBox
        {
            Dock = DockStyle.Top,
            PlaceholderText = L10n.T("toolbar.mapFilterPlaceholder", "Karten filtern (Name enthält...)"),
        };
        _mapFilter.TextChanged += (s, e) => ApplyMapFilter();

        left.Controls.Add(_mapTree);
        left.Controls.Add(_legendHost);
        left.Controls.Add(_mapFilter);

        // right: grid (top) + canvas (bottom)
        var right = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Vertical,
            IsSplitterFixed = false,
        };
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
            try { _canvas.EditingEnabled = enabled; }
            finally { _syncingMode = false; }
            UpdateInfo();
        };
        _controller.UndoRedoChanged += UpdateUndoRedoButtons;

        _viewport = new MapViewport3D(_controller);
        _viewport.StatusChanged += SetStatus;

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

        right.Panel1.Controls.Add(_grid);
        right.Panel2.Controls.Add(_viewSplit);

        // outer splitter: left panel (maps) | right area (grid + canvas)
        var outer = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Vertical,
            IsSplitterFixed = false,
        };
        outer.Panel1.Controls.Add(left);
        outer.Panel2.Controls.Add(right);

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
        _chkEdit.ForeColor = UiTheme.Danger;
        _chkEdit.CheckedChanged += (s, e) => { _controller.SetEditing(_chkEdit.Checked); UpdateInfo(); };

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

        _btnModeMove = UiTheme.Button(L10n.T("toolbar.move", "Bewegen (M)"));
        _btnModeRotate = UiTheme.Button(L10n.T("toolbar.rotate", "Drehen (R)"));
        _btnModeScale = UiTheme.Button(L10n.T("toolbar.scale", "Skalieren (S)"));
        _btnModeMove.Click += (s, e) => SetMode(MapEditMode.Move);
        _btnModeRotate.Click += (s, e) => SetMode(MapEditMode.Rotate);
        _btnModeScale.Click += (s, e) => SetMode(MapEditMode.Scale);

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
        _chkView3D.CheckedChanged += (s, e) =>
        {
            _viewSplit.Panel2Collapsed = !_chkView3D.Checked;
            if (_chkView3D.Checked)
            {
                var min = _viewSplit.Panel1MinSize;
                var max = _viewSplit.Width - _viewSplit.SplitterWidth - _viewSplit.Panel2MinSize;
                if (max >= min)
                    _viewSplit.SplitterDistance = Math.Clamp(_viewSplit.Width * 3 / 5, min, max);
                _viewport.FitSelection();
                _viewport.Invalidate();
            }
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
            UiTheme.Label(L10n.T("toolbar.mode", "Modus"), bold: true), _btnModeMove, _btnModeRotate, _btnModeScale, _cmbSnap,
            UiTheme.Label(L10n.T("toolbar.view", "Ansicht"), bold: true), _chkBg, _chkSites, _chkView3D, _chkEditBg, _chkEdit, btnHelp,
            UiTheme.Label(L10n.T("toolbar.language", "Sprache"), bold: true), btnLang, btnUpdate,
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
        _tips.SetToolTip(_btnModeMove, "Objekte verschieben (M, nochmal = aus)");
        _tips.SetToolTip(_btnModeRotate, "Objekte drehen (R, nochmal = aus)");
        _tips.SetToolTip(_btnModeScale, "Objekte skalieren (S, nochmal = aus)");
        _tips.SetToolTip(_chkEdit, "Bearbeitung aktivieren/deaktivieren");
        _tips.SetToolTip(_chkView3D, "Zusätzlichen 3D-Viewport mit Spiele-Meshes neben der 2D-Karte anzeigen (schreibgeschützt)");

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
        var infoRow = new Panel { Dock = DockStyle.Bottom, Height = 26, BackColor = Color.FromArgb(26, 28, 33) };
        _infoSelection = UiTheme.InfoLabel(L10n.T("info.selection", "Auswahl: –"), 130);
        _infoZoom = UiTheme.InfoLabel(L10n.T("info.zoom", "Zoom: –"), 120);
        _infoCoords = UiTheme.InfoLabel(L10n.T("info.mouse", "Maus: –"), 340);
        _infoMode = UiTheme.InfoLabel(L10n.T("info.mode", "Modus: –"), 190);
        // Add right-to-left so the visual order is Modus | Maus | Zoom | Auswahl.
        infoRow.Controls.Add(_infoSelection);
        infoRow.Controls.Add(_infoZoom);
        infoRow.Controls.Add(_infoCoords);
        infoRow.Controls.Add(_infoMode);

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
        _favList.DoubleClick += async (s, e) => await ActivateFavoriteEntry();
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
            // inner: grid vs canvas height
            right.Panel1MinSize = 200;
            right.Panel2MinSize = 300;
            var innerAvail = right.Height - right.SplitterWidth;
            var innerMin = right.Panel1MinSize;
            var innerMax = innerAvail - right.Panel2MinSize;
            if (innerMax < innerMin) innerMax = innerMin;
            right.SplitterDistance = Math.Clamp(420, innerMin, innerMax);

            // 3D panel starts collapsed; min sizes and collapse need the final Width first.
            _viewSplit.Panel1MinSize = Math.Min(240, Math.Max(40, (_viewSplit.Width - _viewSplit.SplitterWidth) / 2));
            _viewSplit.Panel2MinSize = _viewSplit.Panel1MinSize;
            _viewSplit.Panel2Collapsed = !_chkView3D.Checked;

            // outer: left panel width
            outer.Panel1MinSize = 250;
            outer.Panel2MinSize = 400;
            var outerAvail = outer.Width - outer.SplitterWidth;
            var omin = outer.Panel1MinSize;
            var omax = outerAvail - outer.Panel2MinSize;
            if (omax < omin) omax = omin;
            outer.SplitterDistance = Math.Clamp(360, omin, omax);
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
        if (!string.IsNullOrWhiteSpace(_session.LastObjectFilter))
            _search.Text = _session.LastObjectFilter;
        if (!string.IsNullOrWhiteSpace(_session.LastMapFilter))
            _mapFilter.Text = _session.LastMapFilter;
        if (!string.IsNullOrWhiteSpace(_session.LastGameDir) && System.IO.Directory.Exists(_session.LastGameDir))
            _loader.GameDirectory = _session.LastGameDir!;

        BeginInitGame();
    }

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
            SetStatus("failed to mount paks.");
            return;
        }
        SetStatus($"mounted paks: {res.MountedPaks}, files: {res.TotalFiles:N0}, maps found: {res.MapCount}");
        ApplyMapFilter();
        RestoreLastMapSelection();

        if (res.NeedsKey)
        {
            var info = "Encrypted pak files were detected (no AES key available):\n" +
                       string.Join(Environment.NewLine, res.RequiredGuids) +
                       "\n\nPaste the AES key as hex (64 hex digits). Choose Skip for unencrypted installs.";
            using var dlg = new KeyDialog(info);
            if (dlg.ShowDialog(this) == DialogResult.OK && dlg.KeyHex is { Length: 64 })
            {
                foreach (var guid in res.RequiredGuids)
                    _loader.SubmitAesKey(guid, dlg.KeyHex);
            }
        }
    }

    private void ApplyMapFilter()
    {
        var f = _mapFilter.Text?.Trim() ?? "";
        _mapTree.BeginUpdate();
        try
        {
            _mapTree.Nodes.Clear();

            var filtered = _loader.MapPaths
                .Where(m => f.Length == 0 || m.Contains(f, StringComparison.OrdinalIgnoreCase))
                .ToList();

            // Group by region (known regions first, in MapRegions.All order, then "Other")
            var groups = new Dictionary<string, (string label, List<string> maps)>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in MapRegions.All)
                groups[r.Key] = (r.Display, new List<string>());
            const string otherKey = "__other__";
            groups[otherKey] = ("Other", new List<string>());

            foreach (var m in filtered)
            {
                var region = MapRegions.FromMapPath(m);
                var key = region?.Key ?? otherKey;
                if (!groups.TryGetValue(key, out var g))
                    g = groups[otherKey];
                g.maps.Add(m);
            }

            int shown = 0;
            // Add known regions in order, then Other
            foreach (var r in MapRegions.All)
            {
                if (!groups.TryGetValue(r.Key, out var g) || g.maps.Count == 0) continue;
                var node = new TreeNode($"{g.label} ({g.maps.Count})")
                {
                    ForeColor = Color.FromArgb(255, 220, 150),
                    NodeFont = new Font(_mapTree.Font, FontStyle.Bold),
                    Tag = $"region:{r.Key}", // region-wide Site dropdown on click
                };
                _favoriteUpdating = true;
                foreach (var m in g.maps)
                {
                    node.Nodes.Add(new TreeNode(m)
                    {
                        Tag = m,
                        Checked = _session.FavoriteMaps.Contains(m),
                        ForeColor = _modifiedMaps.Contains(m) ? Color.FromArgb(255, 90, 90) : Color.FromArgb(110, 210, 120),  // red = edited, green = untouched
                    });
                    shown++;
                }
                node.Checked = g.maps.Count > 0 && g.maps.All(_session.FavoriteMaps.Contains);
                _favoriteUpdating = false;
                _mapTree.Nodes.Add(node);
                if (f.Length > 0) node.Expand();
            }
            if (groups.TryGetValue(otherKey, out var other) && other.maps.Count > 0)
            {
                var node = new TreeNode($"{other.label} ({other.maps.Count})")
                {
                    ForeColor = Color.FromArgb(180, 180, 180),
                    NodeFont = new Font(_mapTree.Font, FontStyle.Bold),
                };
                _favoriteUpdating = true;
                foreach (var m in other.maps)
                {
                    node.Nodes.Add(new TreeNode(m)
                    {
                        Tag = m,
                        Checked = _session.FavoriteMaps.Contains(m),
                        ForeColor = _modifiedMaps.Contains(m) ? Color.FromArgb(255, 90, 90) : Color.FromArgb(110, 210, 120),  // red = edited, green = untouched
                    });
                    shown++;
                }
                node.Checked = other.maps.Count > 0 && other.maps.All(_session.FavoriteMaps.Contains);
                _favoriteUpdating = false;
                _mapTree.Nodes.Add(node);
                if (f.Length > 0) node.Expand();
            }

            SetStatus($"maps shown: {shown:N0} / {_loader.MapPaths.Count:N0}");
        }
        finally
        {
            _mapTree.EndUpdate();
        }
    }

    private void SaveSessionStateLight()
    {
        try
        {
            _session.LastGameDir = _loader.GameDirectory;
            _session.LastObjectFilter = _search?.Text;
            _session.LastMapFilter = _mapFilter?.Text;
            _session.ModifiedMaps = _modifiedMaps.ToList();
            if (_bottomSplit != null && !_bottomSplit.IsDisposed)
            {
                _session.BottomSplitHeight = _bottomSplit.Height;
                _session.FavSplitDistance = _bottomSplit.SplitterDistance;
            }
            if (_map != null) _session.LastMapPath = _map.Path;
            var selected = _controller.Selection;
            var names = selected.Select(o => o.Name).ToList();
            _session.SelectedNames = names;
            _session.PrimarySelectedName = names.Count > 0 ? names[0] : null;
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
        var path = _session.LastMapPath;
        RefreshFavoritesPanel();
        if (string.IsNullOrWhiteSpace(path)) return;
        var node = FindNodeByTag(_mapTree.Nodes, path);
        if (node == null) return;
        _pendingRestoreSelectionNames = _session.SelectedNames != null ? new List<string>(_session.SelectedNames) : null;
        _pendingRestorePrimaryName = _session.PrimarySelectedName;
        node.Parent?.Expand();
        _mapTree.SelectedNode = node;
        node.EnsureVisible();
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

        // try to select primary; if multiple, select group via multi-select logic
        int primaryIdx = -1;
        var idxs = new List<int>();
        for (int i = 0; i < _visible.Count; i++)
        {
            if (names.Contains(_visible[i].Name, StringComparer.OrdinalIgnoreCase) ||
                (!string.IsNullOrEmpty(primary) && string.Equals(_visible[i].Name, primary, StringComparison.OrdinalIgnoreCase)))
            {
                idxs.Add(i);
            }
        }
        if (idxs.Count == 0) return;
        if (!string.IsNullOrEmpty(primary))
            primaryIdx = idxs.FirstOrDefault(i => string.Equals(_visible[i].Name, primary, StringComparison.OrdinalIgnoreCase));
        if (primaryIdx < 0) primaryIdx = idxs[0];

        // select through the shared controller; the views are synced by its event
        var objects = idxs.Select(i => _visible[i]).ToList();
        var primaryObj = _visible[primaryIdx];
        _controller.SetSelection(objects, primaryObj);
        _canvas.CenterOn(primaryObj.X, primaryObj.Y);
        SetStatus($"restored selection: {idxs.Count} object(s)");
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

    private void SelectSiteByIndex(int idx)
    {
        if (idx < 0 || idx >= _canvas.Sites.Count) return;
        var sb = _canvas.Sites[idx];
        int count = _canvas.SelectSite(idx);
        _canvas.CenterOn(sb.X - _canvas.MapWorldOffsetX, sb.Y - _canvas.MapWorldOffsetY);
        var tag = sb.Tags != null && sb.Tags.Contains("Outpostable") ? " (outpostable)" : "";
        SetStatus($"site {sb.SiteType}{tag} selected: {count} object(s) in the tile. " +
                  "Drag in Move mode to relocate; 'Export mod .pak' writes map + tgc patch so the claim follows.");
    }

    private static string TileNameFromPath(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path ?? "");
        // strip LOD suffix (e.g. "faustite_x3_y2_LOD1" -> "faustite_x3_y2")
        var m = System.Text.RegularExpressions.Regex.Match(name, @"^(.*_x\d+_y\d+)(?:_LOD\d+)?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : name;
    }

    private static string SiteLabelCore(TgcPatcher.SiteBox s)
    {
        var outp = s.Tags?.Contains("Outpostable") ?? false;
        var type = string.IsNullOrEmpty(s.SiteType) ? "Site" : s.SiteType;
        var g = s.Guid.Length >= 8 ? s.Guid[..8] : s.Guid;
        return $"{(outp ? "OUT " : "")}{type} ({g})";
    }

    private static void SortSiteEntries(List<(string Label, int Index, string Tile)> entries)
    {
        // alphabetical by type name (OUT prefix ignored)
        entries.Sort((a, b) =>
        {
            var ta = a.Label.StartsWith("OUT ") ? a.Label[4..] : a.Label;
            var tb = b.Label.StartsWith("OUT ") ? b.Label[4..] : b.Label;
            return string.Compare(ta, tb, StringComparison.OrdinalIgnoreCase);
        });
    }

    private async void MapTreeSelected(object? sender, TreeViewEventArgs e)
    {
        // region group node: populate the Site dropdown with ALL sites of the region (region-wide list);
        // selecting one loads its tile automatically
        if (e.Node?.Tag is string rtag && rtag.StartsWith("region:", StringComparison.Ordinal))
        {
            await PopulateRegionSites(rtag["region:".Length..]);
            return;
        }
        if (e.Node?.Tag is not string path) return; // group nodes have no Tag
        if (string.Equals(_map?.Path, path, StringComparison.OrdinalIgnoreCase)) return;
        await LoadMapPathAsync(path);
    }

    private async Task LoadMapPathAsync(string path)
    {
        // Only the most recent selection may win: rapid tree/site clicks must not
        // publish models out of order from overlapping parse tasks.
        _mapLoadCts?.Cancel();
        var cts = new CancellationTokenSource();
        _mapLoadCts = cts;
        var sequence = ++_mapLoadSequence;
        _mapTree.Enabled = false;
        _cmbSites.Enabled = false;
        try
        {
            SetStatus($"parsing {Path.GetFileName(path)} ...");
            var model = await _loader.LoadMapAsync(path);
            if (cts.IsCancellationRequested || sequence != _mapLoadSequence || IsDisposed) return;
            SetMap(model);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (sequence == _mapLoadSequence && !IsDisposed)
                SetStatus($"Karte konnte nicht geladen werden: {ex.Message}");
        }
        finally
        {
            if (sequence == _mapLoadSequence)
            {
                _mapTree.Enabled = true;
                _cmbSites.Enabled = true;
                if (ReferenceEquals(_mapLoadCts, cts)) _mapLoadCts = null;
            }
            cts.Dispose();
        }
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
        // any tile umap of this region provides the tgc path
        var anyMap = _loader.MapPaths.FirstOrDefault(m =>
            m.EndsWith(".umap", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(MapRegions.FromMapPath(m)?.Key, regionKey, StringComparison.OrdinalIgnoreCase));
        if (anyMap == null) { SetStatus($"region '{regionKey}': no tile maps found."); return Task.CompletedTask; }
        var tgcPath = TgcPatcher.FindTgcPath(_loader.Provider, anyMap);
        if (tgcPath == null) { SetStatus($"region '{regionKey}': no .tgc tag database found."); return Task.CompletedTask; }

        List<TgcPatcher.SiteBox> boxes;
        try { boxes = TgcPatcher.GetSiteBoxes(TgcPatcher.Parse(_loader.ReadMapBytes(tgcPath))); }
        catch (Exception ex) { SetStatus($"region '{regionKey}': tgc parse failed: {ex.Message}"); return Task.CompletedTask; }

        _siteComboUpdating = true;
        _cmbSites.Items.Clear();
        _siteEntries.Clear();
        var entries = new List<(string Label, int Index, string Tile)>();
        for (int i = 0; i < boxes.Count; i++)
        {
            var s = boxes[i];
            if (s.Tile.Length == 0) continue; // cannot locate its tile
            var tileMap = _loader.MapPaths.FirstOrDefault(m =>
                m.EndsWith(".umap", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(Path.GetFileNameWithoutExtension(m), s.Tile, StringComparison.OrdinalIgnoreCase));
            if (tileMap == null) continue;
            var label = SiteLabelCore(s) + $"  @ {s.Tile}";
            entries.Add((label, i, tileMap));
        }
        SortSiteEntries(entries);
        foreach (var en in entries)
        {
            _siteEntries.Add(en);
            _cmbSites.Items.Add(en.Label);
        }
        if (_cmbSites.Items.Count > 0) _cmbSites.SelectedIndex = 0;
        _cmbSites.Enabled = _cmbSites.Items.Count > 0;
        _siteComboUpdating = false;
        SetStatus($"region '{MapRegions.FromMapPath(anyMap)?.Display ?? regionKey}': {entries.Count} site(s) across all tiles. " +
                  "Selecting a site loads its tile automatically and jumps to it.");
        return Task.CompletedTask;
    }

    private void SetMap(MapModel model)
    {
        _map = model;
        _controller.SetModel(model);
        _viewport.ResetForMap(_loader.Provider);
        // tiled maps store local object coords; background is anchored automatically to the tile/world offset
        _canvas.MapWorldOffsetX = model.HasWorldTileOffset ? model.WorldTileOffsetX : 0;
        _canvas.MapWorldOffsetY = model.HasWorldTileOffset ? model.WorldTileOffsetY : 0;
        // tile name used to filter the region-wide tgc site boxes to the currently loaded tile
        _canvas.MapTile = TileNameFromPath(model.Path);
        // select the matching background region/asset from the map path
        _canvas.MapRegion = MapRegions.FromMapPath(model.Path);
        _canvas.MapPath = model.Path;
        _canvas.BgSource = _loader.Provider;
        var bgRegion = _canvas.MapRegion ?? MapRegions.TrumbullValley;
        var bgAsset = BgMaps.AssetFor(bgRegion, model.Path) ?? "-";
        _canvas.BackgroundInfo = $"Hintergrund: {bgRegion.Display} | Asset: {bgAsset} | Verankerung: automatisch (Tile-Offset)";
        // tgc site/outpostable overlay data
        try
        {
            var tgcPath = TgcPatcher.FindTgcPath(_loader.Provider, model.Path);
            if (tgcPath != null)
                _canvas.Sites = TgcPatcher.GetSiteBoxes(TgcPatcher.Parse(_loader.ReadMapBytes(tgcPath)));
            else
                _canvas.Sites = Array.Empty<TgcPatcher.SiteBox>();
        }
        catch { _canvas.Sites = Array.Empty<TgcPatcher.SiteBox>(); }

        // site-name dropdown: sites whose box lies within the tile's object bounds (+200 m margin)
        _siteComboUpdating = true;
        _cmbSites.Items.Clear();
        _siteEntries.Clear();
        {
            float minX = float.MaxValue, maxX = float.MinValue, minY = float.MaxValue, maxY = float.MinValue;
            foreach (var o in model.Objects)
                if (o.HasTransform)
                {
                    if (o.X < minX) minX = o.X; if (o.X > maxX) maxX = o.X;
                    if (o.Y < minY) minY = o.Y; if (o.Y > maxY) maxY = o.Y;
                }
            const float margin = 20000f; // 200 m
            var entries = new List<(string Label, int Index, string Tile)>();
            var currentTile = TileNameFromPath(model.Path);
            for (int i = 0; i < _canvas.Sites.Count; i++)
            {
                var s = _canvas.Sites[i];
                // only sites of the currently loaded tile (region tgc covers many tiles)
                if (!string.IsNullOrEmpty(s.Tile) && !string.Equals(s.Tile, currentTile, StringComparison.OrdinalIgnoreCase)) continue;
                var lx = s.X - _canvas.MapWorldOffsetX;
                var ly = s.Y - _canvas.MapWorldOffsetY;
                if (minX != float.MaxValue &&
                    (lx < minX - margin || lx > maxX + margin || ly < minY - margin || ly > maxY + margin))
                    continue;
                // zoom-independent containment (same rotation convention as MapCanvas.InSiteBoxScreen)
                int count = 0;
                double rad = s.Yaw * Math.PI / 180.0;
                double cos = Math.Cos(rad), sin = Math.Sin(rad);
                foreach (var o in model.Objects)
                {
                    if (!o.HasTransform || o.Deleted) continue;
                    float dx = o.X - lx, dy = o.Y - ly;
                    double qx = dx * cos - dy * sin;
                    double qy = dx * sin + dy * cos;
                    if (Math.Abs(qx) <= s.ExtentX && Math.Abs(qy) <= s.ExtentY) count++;
                }
                if (count == 0) continue; // empty box (e.g. tgc/map state mismatch) — not selectable
                var label = SiteLabelCore(s) + $"  {count} obj";
                entries.Add((label, i, ""));
            }
            SortSiteEntries(entries);
            foreach (var en in entries)
            {
                _siteEntries.Add(en);
                _cmbSites.Items.Add(en.Label);
            }
            _cmbSites.Enabled = _cmbSites.Items.Count > 0;
        }
        _siteComboUpdating = false;
        // a region-wide site selection that triggered this tile load: select + center now
        if (_pendingSiteIndex >= 0 && _pendingSiteIndex < _canvas.Sites.Count)
        {
            var idx = _pendingSiteIndex;
            _pendingSiteIndex = -1;
            SelectSiteByIndex(idx);
        }
        var ok = model.Error == null;
        var bgMap = BgMaps.Get(_loader.Provider, bgRegion, 1800, model.Path);
        if (bgMap != null)
            SetStatus($"map: {Path.GetFileName(model.Path)}  |  exports: {model.TotalExports:N0}  objects: {model.Objects.Count:N0}  " +
                $"without position: {Math.Max(0, model.FailedExports):N0}  parse time: {model.LoadMs} ms  " +
                $"|  Hintergrund: {bgRegion.Display} ({bgAsset})  WorldRect X {bgMap.WorldX0:0}..{bgMap.WorldX1:0} Y {bgMap.WorldY0:0}..{bgMap.WorldY1:0}  " +
                $"Verankerung: automatisch" +
                (model.HasWorldTileOffset ? $" (Tile-Offset {model.WorldTileOffsetX / 100:0.#},{model.WorldTileOffsetY / 100:0.#} m)" : "") +
                (ok ? "" : $"  |  ERROR: {model.Error}") +
                (ok && !model.HasWorldTileOffset && model.Path.Contains("maps/", StringComparison.OrdinalIgnoreCase)
                    ? "  |  kein Kachel-Offset (kein WorldTileInfo) — Hintergrund evtl. versetzt"
                    : ""));
        else
            SetStatus($"map: {Path.GetFileName(model.Path)}  |  {model.Objects.Count:N0} Objekte  |  Hintergrund: {bgRegion.Display} ({bgAsset})" +
                (ok ? "" : $"  |  ERROR: {model.Error}"));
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
        var groups = _map.Objects
            .GroupBy(o => ClassCategory.From(o.ClassName))
            .Select(w => (cat: w.Key, count: w.Count()))
            .OrderByDescending(t => t.count)
            .ToList();
        if (groups.Count == 0)
        {
            var none = new Label { Left = 10, Top = 8, AutoSize = true, ForeColor = Color.Gray, Text = "no objects" };
            _legendHost.Controls.Add(none);
            return;
        }
        int y = 8, x = 10, col = 0;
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
            if (++col % 6 == 0) { y = 8; x += 150; }
        }
    }

    private static Color LegendColor(string cat) => MapCanvas.GetPaletteColor(cat);

    private void ApplyFilter()
    {
        if (_map == null) return;
        var filter = _search.Text?.Trim() ?? "";
        IEnumerable<MapObject> q = _map.Objects;
        if (_miFavObjectsOnly != null && _miFavObjectsOnly.Checked)
            q = q.Where(IsFavoriteObject);
        if (filter.Length > 0)
        {
            q = q.Where(o =>
                o.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                o.ClassName.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                o.ComponentClass.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                o.MeshPath.Contains(filter, StringComparison.OrdinalIgnoreCase));
        }
        _visible = q.ToList();

        // house identification: list all house prefabs of the current view for quick selection
        _houseComboUpdating = true;
        _cmbHouses.Items.Clear();
        var houses = _visible.Where(ClassCategory.IsHousePrefab).ToList();
        var fallback = false;
        if (houses.Count == 0)
        {
            // map without house/home-prefixed names: offer all building prefabs instead
            houses = _visible.Where(ClassCategory.IsPrefabBuilding).ToList();
            fallback = houses.Count > 0;
        }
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

        var binding = new BindingList<MapObject>(_visible) { AllowNew = false };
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
        _canvas.SetObjects(_visible);
        _controller.SetVisible(_visible);
        _viewport?.Invalidate();
    }

    private void BalanceColumns()
    {
        if (_grid.Columns["Name"] is DataGridViewTextBoxColumn cName)
        {
            cName.Frozen = true;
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
    private void AddHistory(string action, string detail)
    {
        var line = $"{DateTime.Now:HH:mm:ss}  {action}: {detail}";
        _session.History.Add(line);
        if (_session.History.Count > 200) _session.History.RemoveAt(0);  // cap
        RefreshHistoryList();
        ScheduleSessionSave();
    }

    private void RefreshHistoryList()
    {
        _historyList.BeginUpdate();
        _historyList.Items.Clear();
        foreach (var h in _session.History) _historyList.Items.Add(h);
        if (_session.History.Count > 0) _historyList.SelectedIndex = _historyList.Items.Count - 1;
        _historyList.EndUpdate();
    }

    /// <summary>Mark the currently loaded map as edited (red in the map filter).</summary>
    private void MarkCurrentMapModified()
    {
        var p = _map?.Path;
        if (string.IsNullOrEmpty(p)) return;
        if (_modifiedMaps.Add(p!) || !_session.ModifiedMaps.Contains(p!))
        {
            if (!_session.ModifiedMaps.Contains(p!)) _session.ModifiedMaps.Add(p!);
            ScheduleSessionSave();
            ApplyMapFilter();  // refresh colors
        }
    }

    private void CanvasObjectMoved(int idx, float oldX, float oldY)
    {
        if (!IsVisibleIndex(idx)) return;
        var result = _controller.CommitMove(new[] { (_visible[idx], oldX, oldY) });
        MarkCurrentMapModified();
        SetStatus($"moved {result.Detail}   |   undo: {_controller.UndoDepth}  (Ctrl+Z)");
    }

    private void CanvasObjectsMovedTogether(IReadOnlyList<(int Idx, float OldX, float OldY)> moves)
    {
        var changes = moves.Where(m => IsVisibleIndex(m.Idx))
            .Select(m => (_visible[m.Idx], m.OldX, m.OldY))
            .ToList();
        var result = _controller.CommitMove(changes);
        if (result.Count == 0) return;
        MarkCurrentMapModified();
        SetStatus($"moved {result.Count} objects together   |   undo: {_controller.UndoDepth}  (Ctrl+Z)");
    }

    private void CanvasObjectRotated(int idx, float oldQX, float oldQY, float oldQZ, float oldQW)
    {
        if (!IsVisibleIndex(idx)) return;
        var result = _controller.CommitRotate(_visible[idx], oldQX, oldQY, oldQZ, oldQW);
        MarkCurrentMapModified();
        SetStatus($"rotated {result.Detail}   |   undo: {_controller.UndoDepth}  (Ctrl+Z)");
    }

    private void CanvasObjectScaled(int idx, float oldSX, float oldSY, float oldSZ)
    {
        if (!IsVisibleIndex(idx)) return;
        var result = _controller.CommitScale(_visible[idx], oldSX, oldSY, oldSZ);
        MarkCurrentMapModified();
        SetStatus($"scaled {result.Detail}   |   undo: {_controller.UndoDepth}  (Ctrl+Z)");
    }

    private void CanvasObjectDeleted(int idx)
    {
        if (!IsVisibleIndex(idx)) return;
        var result = _controller.CommitDelete(new[] { _visible[idx] });
        MarkCurrentMapModified();
        SetStatus($"deleted {result.Detail} (component data will be zeroed on export)   |   undo: {_controller.UndoDepth}  (Ctrl+Z)");
    }

    private void CanvasObjectsDeleted(IReadOnlyList<int> idxs)
    {
        var objects = idxs.Where(IsVisibleIndex).Select(i => _visible[i]).ToList();
        var result = _controller.CommitDelete(objects);
        if (result.Count == 0) return;
        MarkCurrentMapModified();
        SetStatus($"deleted {result.Count} objects (selection)   |   undo: {_controller.UndoDepth}  (Ctrl+Z)");
    }

    private void OpenInjectDialog(System.Drawing.PointF? worldCm, float? zCm = null, float yawDeg = 0f, string? hint = null) =>
        new InjectDialog(worldCm, zCm, yawDeg, hint).ShowDialog(this);

    private void OpenItemInjectDialog() =>
        new ItemInjectDialog().ShowDialog(this);

    private void OpenPlatformInjectDialog()
    {
        if (_loader.Provider == null || string.IsNullOrWhiteSpace(_loader.GameDirectory))
        {
            MessageBox.Show(this, "Spielverzeichnis/Paks noch nicht geladen. Bitte zuerst \"Choose game folder...\" verwenden.",
                "Plattform an Spieler-Position", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        using var dlg = new PlatformInjectDialog(_loader.Provider, _loader.GameDirectory);
        dlg.ShowDialog(this);
    }

    private void OpenMeshViewerDialog()
    {
        if (_loader.Provider == null)
        {
            MessageBox.Show(this, "Provider noch nicht geladen. Bitte zuerst ein Spielverzeichnis wählen/laden.",
                "Mesh-Viewer", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        using var dlg = new MeshViewer.MeshViewDialog(_loader.Provider);
        dlg.ShowDialog(this);
    }

    private Button? _btnChar;

    private async void ShowCharacterPosition()
    {
        try
        {
            // toggle: if the marker is currently visible, hide it instead of re-reading the save
            if (_canvas.PlayerWorldPos != null)
            {
                _canvas.PlayerWorldPos = null;
                _canvas.PlayerLabel = "Player";
                _canvas.Invalidate();
                if (_btnChar != null) _btnChar.Text = "📍 " + L10n.T("toolbar.showCharacter", "Figur anzeigen (P)");
                SetStatus("Character marker hidden.");
                return;
            }
            var saves = Savegame.FindSavegames();
            string? savPath = null;
            if (saves.Length == 1)
            {
                savPath = saves[0].FullName;
            }
            else
            {
                using var dlg = new OpenFileDialog
                {
                    Title = "Select savegame (.sav) — shows last player breadcrumb",
                    Filter = "Savegame (*.sav)|*.sav|All files (*.*)|*.*",
                    CheckFileExists = true,
                };
                if (saves.Length > 0)
                    dlg.InitialDirectory = Path.GetDirectoryName(saves[0].FullName);
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                savPath = dlg.FileName;
            }

            var pos = Savegame.GetPlayerPosition(savPath);
            if (pos == null)
            {
                _canvas.PlayerWorldPos = null;
                _canvas.Invalidate();
                SetStatus("Character position: no PlayerBreadcrumbs found in this save.");
                return;
            }

            // auto-load the most likely map (tile) for the player's position before showing marker
            var bestMap = FindBestMapForPlayer(pos.Value);
            if (bestMap != null && !string.Equals(_map?.Path, bestMap, StringComparison.OrdinalIgnoreCase))
            {
                await LoadMapPathAsync(bestMap);
                SelectTreeNodeForMapPath(bestMap);
            }

            var (sx, sy, sz, arch) = pos.Value; // save coords, cm
            var cal = Calibration.Get(savPath);
            double dx = cal?.ShiftX ?? 0, dy = cal?.ShiftY ?? 0, dz = cal?.ShiftZ ?? 0; // shift cm: save = world + shift => world = save - shift
            var wx = (float)(sx - dx);
            var wy = (float)(sy - dy);
            var wz = (float)(sz - dz);
            _canvas.PlayerWorldPos = new System.Drawing.PointF(wx, wy);
            _canvas.PlayerWorldZCm = wz;
            _canvas.PlayerLabel = "Player";
            if (_btnChar != null) _btnChar.Text = "📍 " + L10n.T("toolbar.hideCharacter", "Figur ausblenden (P)");
            // canvas centers/edits in tile-local coords for tiled maps (world = local + offset)
            _canvas.CenterOn(wx - _canvas.MapWorldOffsetX, wy - _canvas.MapWorldOffsetY);
            _canvas.Invalidate();
            var calNote = cal == null ? " (keine Kalibrierung — evtl. versetzt; wie bei Fahrzeug-Injektion kalibrieren)" : "";
            var mapNote = bestMap != null && string.Equals(_map?.Path, bestMap, StringComparison.OrdinalIgnoreCase) ? "" : (bestMap == null ? " (passende Karte nicht eindeutig gefunden)" : "");
            SetStatus($"Character: save({sx / 100:0.#}, {sy / 100:0.#}, {sz / 100:0.#}) m, world({wx / 100:0.#}, {wy / 100:0.#}, {wz / 100:0.#}) m, map={arch}, save={Path.GetFileName(savPath)}{calNote}{mapNote}");
        }
        catch (Exception ex)
        {
            SetStatus("Character position error: " + ex.Message);
        }
    }

    /// <summary>Best-effort: find the tile .umap that matches the player's breadcrumb (by archetype name, else by region+tile offset).</summary>
    private string? FindBestMapForPlayer((float X, float Y, float Z, string MapArchetype) pos)
    {
        var arch = pos.MapArchetype ?? "";
        var paths = _loader.MapPaths.Where(p => p.EndsWith(".umap", StringComparison.OrdinalIgnoreCase)).ToList();
        if (paths.Count == 0) return null;

        // 1) direct filename token match from MapArchetype (e.g. tile name like faustite_x2_y3)
        if (!string.IsNullOrWhiteSpace(arch))
        {
            string best = "";
            int bestScore = 0;
            foreach (var p in paths)
            {
                var name = Path.GetFileNameWithoutExtension(p);
                if (name.Length < 4) continue;
                if (arch.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0 && name.Length > bestScore)
                { best = p; bestScore = name.Length; }
            }
            if (bestScore >= 5) return best;
        }

        // 2) infer region, then pick tile whose world offset best contains the player position
        MapRegion? region = null;
        var a = arch.ToLowerInvariant();
        if (a.Contains("faustite") || a.Contains("trumbull")) region = MapRegions.All.FirstOrDefault(r => r.Key == "trumbull-valley");
        else if (a.Contains("amethyst") || a.Contains("cascade")) region = MapRegions.All.FirstOrDefault(r => r.Key == "cascade-hills");
        else if (a.Contains("basalt") || a.Contains("drucker")) region = MapRegions.All.FirstOrDefault(r => r.Key == "drucker-county");
        else if (a.Contains("copper") || a.Contains("meagher")) region = MapRegions.All.FirstOrDefault(r => r.Key == "meagher-valley");
        else if (a.Contains("danburite") || a.Contains("providence")) region = MapRegions.All.FirstOrDefault(r => r.Key == "providence-ridge");

        if (region == null) return null;
        var candidates = paths.Where(p => string.Equals(MapRegions.FromMapPath(p)?.Key, region.Key, StringComparison.OrdinalIgnoreCase)).ToList();
        if (candidates.Count == 0) return null;

        // world coords: use calibrated world if current save/cal context unknown here; pos.X/Y are save coords (cm).
        // best-effort: choose tile whose offset is closest with player "in front" of offset (local >= 0 small) — approximation.
        string? bestTile = null;
        double bestDist = double.MaxValue;
        var vc = _loader.Provider.Versions;
        foreach (var p in candidates)
        {
            try
            {
                var data = _loader.ReadMapBytes(p);
                if (!MapLoader.TryReadWorldTileOffset(p, data, vc, out var ox, out var oy)) continue;
                var lx = pos.X - ox; var ly = pos.Y - oy;
                // prefer tiles where player lies within a plausible tile extent (~49600 cm) of the offset
                var inExtent = lx >= -10000 && lx <= 70000 && ly >= -10000 && ly <= 70000;
                var dist = Math.Abs(lx) + Math.Abs(ly);
                var score = inExtent ? dist : dist + 1e9;
                if (score < bestDist) { bestDist = score; bestTile = p; }
            }
            catch { }
        }
        return bestTile ?? candidates.FirstOrDefault();
    }

    private void AdjustSelectionHeight()
    {
        if (_map == null)
        {
            MessageBox.Show(this, "Load a map first.", "Adjust height", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var sel = _canvas.Selection;
        if (sel.Count == 0)
        {
            MessageBox.Show(this, "Select one or more objects first (click the map or pick a house group).", "Adjust height", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        using var dlg = new Form
        {
            Text = "Adjust height (Z)",
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(360, 150),
            MaximizeBox = false,
            MinimizeBox = false,
        };
        var lbl = new Label
        {
            AutoSize = false,
            Text = $"Delta Z for {sel.Count} selected object(s) in meters\n(positive = up, negative = down). Use ',' or '.'.",
            Left = 12, Top = 12, Width = 336, Height = 40,
        };
        var tb = new TextBox { Left = 12, Top = 56, Width = 336, Text = "0" };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Left = 192, Top = 100, Width = 75 };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = 273, Top = 100, Width = 75 };
        dlg.Controls.AddRange(new Control[] { lbl, tb, ok, cancel });
        dlg.AcceptButton = ok;
        dlg.CancelButton = cancel;
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        var s = (tb.Text ?? "").Trim().Replace(',', '.');
        if (!float.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var dzM))
        {
            MessageBox.Show(this, "Invalid number.", "Adjust height", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var dzCm = dzM * 100f;
        if (Math.Abs(dzCm) < 0.0001f)
        {
            SetStatus("height unchanged (delta 0)");
            return;
        }

        var changes = new List<(MapObject Obj, float OldZ)>();
        var touched = new HashSet<int>(sel);
        foreach (var idx in sel)
        {
            if (!IsVisibleIndex(idx)) continue;
            var o = _visible[idx];
            if (o.Deleted) continue;
            changes.Add((o, o.Z));
            o.Z += dzCm;
            // owner-linked function actors (outpost/homesite interactables) follow the height
            foreach (var li in _canvas.FindOwnerLinked(idx))
            {
                if (!IsVisibleIndex(li)) continue;
                if (!touched.Add(li)) continue;
                var lo = _visible[li];
                if (lo.Deleted) continue;
                changes.Add((lo, lo.Z));
                lo.Z += dzCm;
            }
        }
        if (changes.Count == 0)
        {
            SetStatus("no editable objects in selection");
            return;
        }
        var result = _controller.CommitHeight(changes, dzCm);
        MarkCurrentMapModified();
        var sign = dzCm >= 0 ? "+" : "";
        SetStatus($"height adjusted: {result.Count} object(s) by {sign}{dzM:0.###} m   |   undo: {_controller.UndoDepth}  (Ctrl+Z)");
    }

    /// <summary>
    /// Builds a patch for the region tag database (.tgc) so a moved building's site box, rooms,
    /// containers and spawn points follow it. Returns null when the map has no tag database or
    /// no moved object is part of one. Translation only (rotation edits stay in the umap).
    /// Also returns the moved primary-building markers (original world position + delta) so the
    /// region sites umap can be patched automatically (auto multi-map).
    /// </summary>
    private (string Path, byte[] Data, List<TgcPatcher.MarkerMove> Markers, List<TgcPatcher.PositionShift> Shifts)? BuildTgcPatch()
    {
        if (_map == null || _map.Error != null) return null;
        var tgcPath = TgcPatcher.FindTgcPath(_loader.Provider, _map.Path);
        if (tgcPath == null) return null;

        var moves = new List<TgcPatcher.MoveGroup>();
        foreach (var o in _map.Objects)
        {
            if (!o.Edited || o.Deleted) continue;
            moves.Add(new TgcPatcher.MoveGroup(o.Name, o.X - o.OrigX, o.Y - o.OrigY, o.Z - o.OrigZ));
        }
        if (moves.Count == 0) return null;

        try
        {
            var root = TgcPatcher.Parse(_loader.ReadMapBytes(tgcPath));
            var tile = Path.GetFileNameWithoutExtension(_map.Path);
            var markers = new List<TgcPatcher.MarkerMove>();
            var shifts = new List<TgcPatcher.PositionShift>();
            var moved = TgcPatcher.ShiftBuildings(root, tile, moves, markers, shifts);
            if (moved == 0) return null;
            return (tgcPath, TgcPatcher.Serialize(root), markers, shifts);
        }
        catch (Exception e)
        {
            SetStatus($"tgc patch skipped: {e.Message}");
            return null;
        }
    }

    /// <summary>
    /// Builds the patch for the cooked tag database (Tagged/Cooked/&lt;region&gt;_Tags.uasset).
    /// The runtime loads this asset — not the Compiled JSON — so it must carry the same shifts
    /// or claim terminals/doors/containers stay at the original position in game.
    /// Returns null when there is nothing to shift or the asset is absent.
    /// </summary>
    private (string Path, byte[] Data, int Patched, int Missing)? BuildCookedTagsPatch(List<TgcPatcher.PositionShift> shifts)
    {
        if (_map == null || _map.Error != null) return null;
        var tgcPath = TgcPatcher.FindTgcPath(_loader.Provider, _map.Path);
        if (tgcPath == null) return null;
        var cookedPath = TgcPatcher.FindCookedTagsPath(_loader.Provider, tgcPath);
        if (cookedPath == null) return null;

        try
        {
            var data = _loader.ReadMapBytes(cookedPath);
            var (patched, missing) = TgcPatcher.PatchCookedTags(data, shifts);
            if (patched == 0)
            {
                SetStatus($"cooked tag database patch skipped: no position matched ({missing} missing)");
                return null;
            }
            if (missing > 0) SetStatus($"cooked tag database: {patched} position(s) patched, {missing} not found");
            return (cookedPath, data, patched, missing);
        }
        catch (Exception e)
        {
            SetStatus($"cooked tag database patch skipped: {e.Message}");
            return null;
        }
    }

    /// <summary>
    /// Auto multi-map: when site primary-building markers moved with their sites, patch the
    /// matching TaggedSitePrimaryBuildingMarker actors in the region's site umap(s) so the
    /// in-game map display follows, without the user having to load and edit that map manually.
    /// Returns the patched (path, data) pairs; empty when no markers moved or nothing matched.
    /// </summary>
    private async Task<List<(string Path, byte[] Data)>> BuildSitesUmapPatches(List<TgcPatcher.MarkerMove> markers)
    {
        var result = new List<(string, byte[])>();
        if (markers.Count == 0 || _map == null || _map.Error != null) return result;

        // region = first path segment after /maps/ (e.g. "faustite")
        var p = _map.Path.Replace('\\', '/');
        var idx = p.IndexOf("/maps/", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return result;
        var rest = p[(idx + "/maps/".Length)..];
        var slash = rest.IndexOf('/');
        if (slash <= 0) return result;
        var region = rest[..slash];

        // region site umaps: naming differs per region (faustite_sites, danburite_site, ...)
        var candidates = new List<string>();
        foreach (var f in _loader.Provider.Files.Values)
        {
            var fp = f.Path.Replace('\\', '/');
            if (!fp.EndsWith(".umap", StringComparison.OrdinalIgnoreCase)) continue;
            if (!fp.Contains("/maps/" + region + "/", StringComparison.OrdinalIgnoreCase)) continue;
            if (fp.Contains("LOD", StringComparison.OrdinalIgnoreCase)) continue;
            var name = Path.GetFileNameWithoutExtension(fp);
            if (!name.StartsWith(region, StringComparison.OrdinalIgnoreCase)) continue;
            if (!name.Contains("site", StringComparison.OrdinalIgnoreCase)) continue;
            candidates.Add(fp);
        }
        candidates.Sort();

        foreach (var c in candidates)
        {
            try
            {
                var model = await _loader.LoadMapAsync(c);   // C9: no UI-thread blocking
                if (model.Error != null) continue;
                var data = _loader.ReadMapBytes(c);
                var offX = model.HasWorldTileOffset ? model.WorldTileOffsetX : 0f;
                var offY = model.HasWorldTileOffset ? model.WorldTileOffsetY : 0f;
                int patched = 0;
                foreach (var o in model.Objects)
                {
                    if (o.Name == null || !o.HasTransform) continue;
                    if (!o.Name.Contains("TaggedSitePrimaryBuildingMarker", StringComparison.OrdinalIgnoreCase)) continue;
                    float wx = o.X + offX, wy = o.Y + offY;
                    foreach (var mv in markers)
                    {
                        if (MathF.Abs(wx - mv.X) > 200f || MathF.Abs(wy - mv.Y) > 200f) continue;
                        var r = UmapPatcher.PatchLocation(data, o, o.X + mv.Dx, o.Y + mv.Dy, o.Z + mv.Dz);
                        if (r.Error.Length == 0) patched++;
                        else SetStatus($"marker patch warning ({Path.GetFileName(c)} {o.Name}): {r.Error}");
                        break;
                    }
                }
                if (patched > 0) result.Add((c, data));
            }
            catch (Exception e)
            {
                SetStatus($"site map patch skipped ({Path.GetFileName(c)}): {e.Message}");
            }
        }
        return result;
    }

    /// <summary>Copies tag-database patch entries (Compiled JSON + cooked asset) into the standalone chunk-1095 pak.</summary>
    private static void WriteTgcPakFor(string directory, IReadOnlyList<(string Path, byte[] Data)> entries, string mountPoint)
    {
        var path = Path.Combine(directory, MapChunk.GetTgcChunkPakFileName());
        var pak = entries.Select(e => new PakWriter.Entry { Path = PakWriter.StripMount(e.Path, mountPoint), Data = e.Data });
        PakWriter.Write(path, mountPoint, pak);
    }

    private async Task ExportModPakAsync()
    {
        if (_map == null || _map.Error != null)
        {
            MessageBox.Show(this, "Load a map first.", "Export", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var edited = _map.Objects.Where(o => o.Edited || o.EditedRotation || o.EditedScale || o.Deleted).ToList();
        if (edited.Count == 0)
        {
            MessageBox.Show(this, "No objects were moved, rotated, scaled, or deleted. Enable editing, modify an object, then export.",
                "Export", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        byte[] data;
        try
        {
            data = _loader.ReadMapBytes(_map.Path);
        }
        catch (Exception e)
        {
            MessageBox.Show(this, "Failed to read map bytes:\n" + e.Message, "Export", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        var failures = new List<string>();
        var warnings = new List<string>();   // P13: ambiguous multi-hit patches

        // name -> object map for owner-frame conversion: child actors nested under a (rotated)
        // building prefab store transforms relative to it — see UmapPatcher.OwnerLocalLocation.
        var owners = new Dictionary<string, MapObject>(StringComparer.Ordinal);
        foreach (var p in _map.Objects)
            if (!string.IsNullOrEmpty(p.Name) && p.HasTransform && !owners.ContainsKey(p.Name))
                owners[p.Name] = p;
        var carried = 0;

        foreach (var o in edited)
        {
            if (o.Deleted)
            {
                var r = UmapPatcher.PatchErase(data, o);
                if (r.Error.Length > 0) failures.Add($"{o.Name}: erase: {r.Error}");
                continue;
            }
            if (o.Edited)
            {
                var (lx, ly, lz) = UmapPatcher.OwnerLocalLocation(o, owners);
                if (lx == o.OrigX && ly == o.OrigY && lz == o.OrigZ && (o.X != o.OrigX || o.Y != o.OrigY || o.Z != o.OrigZ))
                    carried++;
                var r = UmapPatcher.PatchLocation(data, o, lx, ly, lz);
                if (r.Error.Length > 0) failures.Add($"{o.Name}: move: {r.Error}");
                if (r.Warning.Length > 0) warnings.Add($"{o.Name}: move: {r.Warning}");
            }
            if (o.EditedRotation)
            {
                var r = UmapPatcher.PatchRotation(data, o, o.QX, o.QY, o.QZ, o.QW);
                if (r.Error.Length > 0) failures.Add($"{o.Name}: rotate: {r.Error}");
                if (r.Warning.Length > 0) warnings.Add($"{o.Name}: rotate: {r.Warning}");
            }
            if (o.EditedScale)
            {
                var r = UmapPatcher.PatchScale(data, o, o.SX, o.SY, o.SZ);
                if (r.Error.Length > 0) failures.Add($"{o.Name}: scale: {r.Error}");
                if (r.Warning.Length > 0) warnings.Add($"{o.Name}: scale: {r.Warning}");
            }
        }

        if (warnings.Count > 0)
        {
            foreach (var w in warnings.Take(8)) SetStatus("WARN " + w);
            if (warnings.Count > 8) SetStatus($"… und {warnings.Count - 8} weitere Warnungen");
        }

        if (failures.Count > 0)
        {
            // P02: never write a silently incomplete mod pak
            var detail = string.Join(Environment.NewLine, failures.Take(12));
            if (failures.Count > 12)
                detail += Environment.NewLine + $"… und {failures.Count - 12} weitere";
            var answer = MessageBox.Show(this,
                $"{failures.Count} Objekt(e) konnten nicht gepatcht werden:" +
                Environment.NewLine + Environment.NewLine + detail +
                Environment.NewLine + Environment.NewLine +
                "Trotzdem ein unvollständiges Mod-.pak exportieren?",
                "Export – Patch-Fehler", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;
            SetStatus($"export: {failures.Count} object(s) unpatched — proceeding by user request");
        }

        string mountPoint, rel;
        try
        {
            var pe = _loader.Provider[_map.Path] as CUE4Parse.UE4.Pak.Objects.FPakEntry
                ?? throw new InvalidOperationException("map is not inside a pak");
            var mp = ((CUE4Parse.UE4.Pak.PakFileReader)pe.Vfs).MountPoint;
            mountPoint = mp.StartsWith("../") ? mp : "../../../" + mp;
            rel = PakWriter.StripMount(_map.Path, mp);
        }
        catch (Exception e)
        {
            MessageBox.Show(this, "Failed to resolve pak mount point:\n" + e.Message, "Export", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        var mapName = Path.GetFileNameWithoutExtension(_map.Path);
        var chunkPak = MapChunk.GetChunkPakFileName(_map.Path);
        var isChunkPatch = chunkPak != null;
        using var dlg = new SaveFileDialog
        {
            Title = "Save mod pak",
            Filter = "PAK archive (*.pak)|*.pak",
            FileName = chunkPak ?? $"mod_{mapName}_P.pak",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        try
        {
            // Site-aware tag database patch (outposts/bases follow their building)
            var tgcPatch = BuildTgcPatch();

            var entries = new List<PakWriter.Entry> { new() { Path = rel, Data = data } };

            // auto multi-map: moved site markers -> patch region site umap(s) into the same pak
            var siteMaps = await BuildSitesUmapPatches(tgcPatch?.Markers ?? new List<TgcPatcher.MarkerMove>());
            foreach (var (sp, sd) in siteMaps)
            {
                try
                {
                    var spe = _loader.Provider[sp] as CUE4Parse.UE4.Pak.Objects.FPakEntry
                        ?? throw new InvalidOperationException("site map is not inside a pak");
                    var smp = ((CUE4Parse.UE4.Pak.PakFileReader)spe.Vfs).MountPoint;
                    smp = smp.StartsWith("../") ? smp : "../../../" + smp;
                    entries.Add(new PakWriter.Entry { Path = PakWriter.StripMount(sp, smp), Data = sd });
                }
                catch (Exception e)
                {
                    SetStatus($"site map patch skipped ({Path.GetFileName(sp)}): {e.Message}");
                }
            }

            PakWriter.Write(dlg.FileName, mountPoint, entries);

            string? tgcPakPath = null;
            int? cookedPatched = null, cookedMissing = null;
            if (tgcPatch != null)
            {
                var dir = Path.GetDirectoryName(dlg.FileName) ?? ".";
                var tgcEntries = new List<(string Path, byte[] Data)> { (tgcPatch.Value.Path, tgcPatch.Value.Data) };

                // cooked tag database: what the runtime actually loads — must carry the same shifts
                var cooked = BuildCookedTagsPatch(tgcPatch.Value.Shifts);
                if (cooked != null)
                {
                    tgcEntries.Add((cooked.Value.Path, cooked.Value.Data));
                    cookedPatched = cooked.Value.Patched;
                    cookedMissing = cooked.Value.Missing;
                }

                tgcPakPath = Path.Combine(dir, MapChunk.GetTgcChunkPakFileName());
                WriteTgcPakFor(dir, tgcEntries, mountPoint);
            }

            // establish a new export baseline; dirty state is derived from this point onward
            _controller.SetExportBaseline();

            SetStatus($"exported {edited.Count - failures.Count}/{edited.Count:N0} object(s) -> {dlg.FileName}" +
                      (tgcPakPath != null ? $" + tag database (JSON+cooked{(cookedPatched != null ? $", {cookedPatched} position(s)" : "")}) -> {tgcPakPath}" : "") +
                      (siteMaps.Count > 0 ? $" + {siteMaps.Count} site map(s) (auto multi-map)" : ""));
            var installHint = isChunkPatch
                ? "To use it in the game, copy the file into the game's Content\\Paks folder as a chunk patch\n" +
                  "(same folder as pakchunk*.pak, e.g. <game>\\StateOfDecay2\\Content\\Paks).\n" +
                  "Use the exact chunk-patch filename so SoD2 loads it for this map tile.\n" +
                  (tgcPakPath != null
                    ? $"Copy BOTH files: the map patch AND '{MapChunk.GetTgcChunkPakFileName()}' (tag database JSON + cooked asset, chunk 1095).\n"
                    : "") +
                  "Remove the file(s) again to revert."
                : "To use it in the game, copy the file to:\n" +
                  "%LocalAppData%\\StateOfDecay2\\Saved\\Paks\n" +
                  "(Steam/Epic mod folder — Win+R: %LocalAppData%\\StateOfDecay2\\Saved\\Paks)";
            MessageBox.Show(this,
                $"Mod pak written:\n{dlg.FileName}\n" +
                (tgcPakPath != null ? $"\nTag database patch (site box/rooms/containers follow the building):\n{tgcPakPath}" +
                    (cookedPatched != null ? $"\n  cooked asset: {cookedPatched} position(s) shifted{(cookedMissing > 0 ? $", {cookedMissing} not found (check status bar)" : "")}" : "") : "") +
                (siteMaps.Count > 0 ? $"\nAuto multi-map: {siteMaps.Count} region site map(s) patched (map markers follow):\n{string.Join("\n", siteMaps.Select(m => Path.GetFileName(m.Path)))}\n" : "") +
                $"\nObjects modified: {edited.Count - failures.Count:N0} / {edited.Count:N0}\n" +
                (carried > 0 ? $"\nAttached child actor(s) left to follow their building (doors/terminals/containers): {carried}\n" : "") +
                (failures.Count > 0
                    ? "\nUn-patched (stayed at original position):\n" + string.Join("\n", failures.Take(8)) + (failures.Count > 8 ? $"\n... and {failures.Count - 8} more" : "")
                    : "") +
                "\n\n" + installHint + "\n\n" +
                "The '_P' suffix makes the game prefer this pak over the original map.",
                failures.Count > 0 ? "Export complete (with warnings)" : "Export complete",
                MessageBoxButtons.OK,
                failures.Count > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
        }
        catch (Exception e)
        {
            MessageBox.Show(this, "Failed to write pak:\n" + e.Message, "Export", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
    }

    private void UndoLastMove()
    {
        var result = _controller.Undo();
        if (result is null)
        {
            SetStatus("nothing to undo");
            return;
        }
        MarkCurrentMapModified();
        SetStatus($"undo: {result.Count} object(s) restored   |   undo: {_controller.UndoDepth}, redo: {_controller.RedoDepth}  (Ctrl+Y)");
    }

    private void RedoLastMove()
    {
        var result = _controller.Redo();
        if (result is null)
        {
            SetStatus("nothing to redo");
            return;
        }
        MarkCurrentMapModified();
        SetStatus($"redo: {result.Count} object(s) reapplied   |   undo: {_controller.UndoDepth}, redo: {_controller.RedoDepth}");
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
    }

    /// <summary>Controller-originated selection: update both views without feedback loops.</summary>
    private void ControllerSelectionChanged(IReadOnlyList<MapObject> selected)
    {
        if (_syncingSelection) return;
        _syncingSelection = true;
        try
        {
            var indices = new List<int>(selected.Count);
            foreach (var o in selected)
            {
                var idx = _visible.IndexOf(o);
                if (idx >= 0) indices.Add(idx);
            }
            _canvas.SetSelectionIndices(indices);
            _grid.ClearSelection();
            foreach (var idx in indices)
            {
                if (idx >= _grid.Rows.Count) continue;
                _grid.Rows[idx].Selected = true;
                if (idx == indices[0])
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
        var selected = _grid.SelectedRows
            .Cast<DataGridViewRow>()
            .Where(r => r.Index >= 0 && r.Index < _visible.Count)
            .Select(r => r.DataBoundItem as MapObject)
            .Where(o => o is not null)
            .Select(o => o!)
            .ToList();
        var primary = _grid.CurrentRow is { } row && row.Index < _visible.Count
            ? row.DataBoundItem as MapObject
            : selected.FirstOrDefault();
        _controller.SetSelection(selected, primary);
    }

    private const int LogMaxLines = 200;

    private void SetStatus(string text)
    {
        if (IsDisposed || _status.IsDisposed) return;
        var line = $"[{DateTime.Now:HH:mm:ss}] {text}";
        var lines = _status.Lines;
        if (lines.Length >= LogMaxLines)
        {
            var keep = lines.Skip(lines.Length - LogMaxLines + 1).ToList();
            keep.Add(line);
            _status.Lines = keep.ToArray();
        }
        else
        {
            _status.AppendText((_status.TextLength > 0 ? Environment.NewLine : "") + line);
        }
        _status.SelectionStart = _status.TextLength;
        _status.ScrollToCaret();
    }

    private static readonly string[] CompassNames =
    {
        "N", "NNO", "NO", "ONO", "O", "OSO", "SO", "SSO",
        "S", "SSW", "SW", "WSW", "W", "WNW", "NW", "NNW",
    };

    // +X = Norden, +Y = Osten (im Spiel verifiziert); 16-teilige Windrose.
    // P22: duplicate of SOD2InGameOverlay/src/overlay.cpp:Compass — keep in sync.
    private static string CompassDirection(PointF p)
    {
        if (MathF.Abs(p.X) < 1f && MathF.Abs(p.Y) < 1f) return "–";
        double deg = Math.Atan2(p.Y, p.X) * 180.0 / Math.PI;
        if (deg < 0) deg += 360.0;
        // AwayFromZero matches C++ std::lround in SOD2InGameOverlay/src/overlay.cpp.
        return CompassNames[(int)Math.Round(deg / 22.5, MidpointRounding.AwayFromZero) % 16];
    }

    private string ObjectFavKey(MapObject o) => $"{_map?.Path}|{o.Name}";

    private bool IsFavoriteObject(MapObject o) => _session.FavoriteObjects.Contains(ObjectFavKey(o));

    private void SetFavoriteMap(string path, bool fav)
    {
        if (fav) { if (!_session.FavoriteMaps.Contains(path)) _session.FavoriteMaps.Add(path); }
        else _session.FavoriteMaps.Remove(path);
    }

    private void SyncFavoriteMaps(TreeNodeCollection nodes, bool fav)
    {
        foreach (TreeNode n in nodes)
            if (n.Tag is string p && p.Length > 0 && !p.StartsWith("region:", StringComparison.Ordinal))
                SetFavoriteMap(p, fav);
    }

    private void SetObjectFavorites(bool fav)
    {
        int count = 0;
        foreach (DataGridViewRow row in _grid.SelectedRows)
        {
            if (row.DataBoundItem is not MapObject o) continue;
            var key = ObjectFavKey(o);
            if (fav) { if (!_session.FavoriteObjects.Contains(key)) _session.FavoriteObjects.Add(key); }
            else _session.FavoriteObjects.Remove(key);
            count++;
        }
        SaveSessionState();
        _grid.Refresh();
        if (_miFavObjectsOnly.Checked) ApplyFilter();
        RefreshFavoritesPanel();
        SetStatus(count == 0 ? "Keine Objekte ausgewählt." : $"{count} Objekt(e) {(fav ? "als Favorit markiert" : "aus Favoriten entfernt")}.");
    }

    private void CopySelectedNames()
    {
        var names = new List<string>();
        foreach (DataGridViewRow row in _grid.SelectedRows)
            if (row.DataBoundItem is MapObject o) names.Add(o.Name);
        foreach (var parent in _mapTree.Nodes.Cast<TreeNode>())
            foreach (TreeNode n in parent.Nodes.Cast<TreeNode>())
                if (n.Checked && n.Tag is string p && p.Length > 0) names.Add(Path.GetFileName(p));
        names = names.Distinct().ToList();
        if (names.Count == 0) { SetStatus("Nichts ausgewählt — bitte Zeilen oder Karten markieren."); return; }
        Clipboard.SetText(string.Join(Environment.NewLine, names));
        SetStatus($"{names.Count} Name(n) in die Zwischenablage kopiert.");
    }

    private void RefreshFavoritesPanel()
    {
        if (_favList == null || _favList.IsDisposed) return;
        _favEntryKeys.Clear();
        _favList.BeginUpdate();
        try
        {
            _favList.Items.Clear();
            var entries = new List<(string Display, string Key, int Kind)>();
            foreach (var path in _session.FavoriteMaps.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(path)) continue;
                entries.Add(("🗺 " + Path.GetFileName(path), path, 0));
            }
            foreach (var key in _session.FavoriteObjects.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(key)) continue;
                var sep = key.IndexOf('|');
                if (sep <= 0 || sep >= key.Length - 1) continue;
                var mapPath = key[..sep];
                var objName = key[(sep + 1)..];
                entries.Add(("📍 " + objName + " (" + Path.GetFileName(mapPath) + ")", key, 1));
            }
            entries.Sort((a, b) =>
            {
                var c = string.Compare(a.Display, b.Display, StringComparison.CurrentCultureIgnoreCase);
                return c != 0 ? c : string.Compare(a.Key, b.Key, StringComparison.OrdinalIgnoreCase);
            });
            foreach (var e in entries)
            {
                _favList.Items.Add(e.Display);
                _favEntryKeys.Add(e.Key);
            }
            var empty = _favList.Items.Count == 0;
            _favList.Visible = !empty;
            _favEmpty.Visible = empty;
        }
        finally { _favList.EndUpdate(); }
    }

    private async Task ActivateFavoriteEntry()
    {
        if (_favList == null) return;
        var i = _favList.SelectedIndex;
        if (i < 0 || i >= _favEntryKeys.Count) return;
        var key = _favEntryKeys[i];
        var sep = key.IndexOf('|');
        if (sep > 0 && sep < key.Length - 1)
        {
            var mapPath = key[..sep];
            var objName = key[(sep + 1)..];
            if (_map == null || !string.Equals(_map.Path, mapPath, StringComparison.OrdinalIgnoreCase))
            {
                SetStatus(L10n.T("favorites.objectNotVisible", "Favoriten-Objekt ist in der aktuellen Ansicht nicht sichtbar (ggf. Karte laden oder Filter leeren)."));
                return;
            }
            var idx = _visible.FindIndex(o => string.Equals(o.Name, objName, StringComparison.OrdinalIgnoreCase));
            if (idx < 0)
            {
                SetStatus(L10n.T("favorites.objectNotVisible", "Favoriten-Objekt ist in der aktuellen Ansicht nicht sichtbar (ggf. Karte laden oder Filter leeren)."));
                return;
            }
            var obj = _visible[idx];
            _controller.SetSelection(new[] { obj }, obj);
            _canvas.CenterOn(obj.X, obj.Y);
            SetStatus(L10n.T("favorites.objectSelected", "Favoriten-Objekt ausgewählt: ") + objName);
            return;
        }

        if (_map != null && string.Equals(_map.Path, key, StringComparison.OrdinalIgnoreCase))
        {
            SetStatus(L10n.T("favorites.mapAlready", "Favoriten-Karte ist bereits geladen: ") + Path.GetFileName(key));
            return;
        }
        var node = FindNodeByTag(_mapTree.Nodes, key);
        if (node != null)
        {
            node.Parent?.Expand();
            _mapTree.SelectedNode = node;
            node.EnsureVisible();
            return;
        }
        await LoadMapPathAsync(key);
    }

    // Clicking the active mode again (or pressing its key twice) switches it off.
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
        MarkModeButton(_btnModeMove, _controller.Mode == MapEditMode.Move);
        MarkModeButton(_btnModeRotate, _controller.Mode == MapEditMode.Rotate);
        MarkModeButton(_btnModeScale, _controller.Mode == MapEditMode.Scale);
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

    private static void MarkModeButton(Button button, bool active)
    {
        button.BackColor = active ? UiTheme.Active : UiTheme.Surface;
        button.ForeColor = active ? Color.White : UiTheme.Text;
        button.FlatAppearance.BorderColor = active ? UiTheme.Accent : UiTheme.Surface;
        button.FlatAppearance.BorderSize = active ? 2 : 1;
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
            ? $"Maus: {p.X / 100:0.#} m N / {p.Y / 100:0.#} m O ({CompassDirection(p)})"
            : "Maus: –";
        _infoZoom.Text = $"Zoom: {_canvas.Zoom:0.000}";
        _infoSelection.Text = $"Auswahl: {_controller.Selection.Count}";
    }
}

internal sealed class KeyDialog : Form
{
    public string? KeyHex;
    public KeyDialog(string info)
    {
        Text = L10n.T("dialog.keyTitle", "Verschlüsseltes Pak — AES-Key erforderlich");
        Size = new Size(620, 280);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        var lbl = new Label { Left = 12, Top = 12, Width = 580, Height = 150, Text = info };
        var box = new TextBox { Left = 12, Top = 170, Width = 580, Font = new Font("Consolas", 11f) };
        var ok = new Button { Text = L10n.T("dialog.ok", "OK"), Left = 404, Top = 210, Width = 80, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = L10n.T("dialog.skip", "Überspringen"), Left = 494, Top = 210, Width = 80, DialogResult = DialogResult.Cancel };
        ok.Click += (s, e) => KeyHex = box.Text.Trim();
        Controls.AddRange(new Control[] { lbl, box, ok, cancel });
        UiTheme.Apply(this);
        UiTheme.ApplyTree(this);
        AcceptButton = ok;
        CancelButton = cancel;
    }
}
