using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SoD2MapViewer;

public sealed partial class MainForm : Form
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
    private readonly ComboBox _cmbMode = null!;
    private bool _suppressModeCombo;
    private readonly Button _btnRedo = null!;
    private readonly ComboBox _cmbSnap = null!;
    private readonly Button _btnFavorites = null!;
    private readonly ToolStripMenuItem _miFavObjectsOnly = null!;
    private bool _favoriteUpdating;
    private PointF? _lastCursorWorld;
    private readonly Panel _legendHost = null!;
    private readonly SplitContainer _bottomSplit = null!;
    private readonly SplitContainer _viewSplit = null!;
    private readonly SplitContainer _leftColumn = null!;
    private readonly MapViewport3D _viewport = null!;
    private readonly CheckBox _chkView3D = null!;
    private CheckBox _chkWholeMap3D = null!;
    private readonly Panel _favPanel = null!;
    private readonly ListBox _favList = null!;
    private readonly Label _favEmpty = null!;
    private readonly List<string> _favEntryKeys = new();

    private MapModel? _map;
    private readonly MapLoadCoordinator _mapLoadCoordinator = new();
    private readonly BindingSource _source = new();
    private List<MapObject> _visible = new();
    private string? _gridCapStatus;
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
        var chkShowLegend = UiTheme.Check(L10n.T("toolbar.showLegend", "Legende"));
        chkShowLegend.Checked = false;
        chkShowLegend.CheckedChanged += (_, _) => _legendHost.Visible = chkShowLegend.Checked;
        var chkShowView = UiTheme.Check(L10n.T("toolbar.showMeshCanvas", "Objektliste"));
        chkShowView.Checked = true;
        chkShowMaps.CheckedChanged += (_, _) =>
        {
            if (!chkShowMaps.Checked && !chkShowView.Checked) { chkShowMaps.Checked = true; return; }
            _leftColumn.Panel1Collapsed = !chkShowMaps.Checked;
        };
        chkShowView.CheckedChanged += (_, _) =>
        {
            if (!chkShowMaps.Checked && !chkShowView.Checked) { chkShowView.Checked = true; return; }
            _leftColumn.Panel2Collapsed = !chkShowView.Checked;
        };

        // outer splitter: left column (maps + object list) | right area (2D/3D split view)
        var outer = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Vertical,
            IsSplitterFixed = false,
        };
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
            UiTheme.Label(L10n.T("toolbar.view", "Ansicht"), bold: true), chkShowMaps, chkShowView, chkShowLegend, _chkBg, _chkSites, _chkView3D, _chkWholeRegion, _chkWholeMap3D, _chkEditBg, _btnAutoFitBg, _chkEdit, btnHelp,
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
        _tips.SetToolTip(_cmbMode, "Bearbeitungsmodus wählen (M/R/S, nochmal = aus)");
        _tips.SetToolTip(_chkEdit, "Bearbeitung aktivieren/deaktivieren");
        _tips.SetToolTip(_chkView3D, "3D-Viewport neben der 2D-Karte ein-/ausblenden (schreibgeschützt)");
        _tips.SetToolTip(_chkWholeMap3D, "Zeigt alle Mesh-Objekte der Karte, körperlose Aktoren bleiben in 2D, Auswahl nur für 2D-sichtbare Objekte.");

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
            // left column: maps (top) / 2D-3D view (bottom)
            _leftColumn.Panel1MinSize = 120;
            _leftColumn.Panel2MinSize = 180;
            var lcAvail = _leftColumn.Height - _leftColumn.SplitterWidth;
            var lcMin = _leftColumn.Panel1MinSize;
            var lcMax = lcAvail - _leftColumn.Panel2MinSize;
            if (lcMax < lcMin) lcMax = lcMin;
            _leftColumn.SplitterDistance = Math.Clamp(lcAvail / 3, lcMin, lcMax);

            // 2D and 3D share the lower area equally (3D starts collapsed; 2D fills it).
            _viewSplit.Panel1MinSize = Math.Min(200, Math.Max(40, (_viewSplit.Width - _viewSplit.SplitterWidth) / 2));
            _viewSplit.Panel2MinSize = _viewSplit.Panel1MinSize;
            _viewSplit.Panel2Collapsed = !_chkView3D.Checked;
            if (!_viewSplit.Panel2Collapsed)
                _viewSplit.SplitterDistance = Math.Clamp(_viewSplit.Width / 2,
                    _viewSplit.Panel1MinSize, _viewSplit.Width - _viewSplit.SplitterWidth - _viewSplit.Panel2MinSize);
            UpdateViewToggleStyle();

            // outer: left column (maps + object list) about 42%, right split view about 58%
            outer.Panel1MinSize = 260;
            outer.Panel2MinSize = 320;
            var outerAvail = outer.Width - outer.SplitterWidth;
            var omin = outer.Panel1MinSize;
            var omax = outerAvail - outer.Panel2MinSize;
            if (omax < omin) omax = omin;
            outer.SplitterDistance = Math.Clamp((int)(outerAvail * 0.42f), omin, omax);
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
        SetStatus($"mounted paks: {res.MountedPaks}, files: {res.TotalFiles:N0}, maps found: {res.MapCount}");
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
                LastPlayerSavePath: _session.LastPlayerSavePath);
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
        SetStatus(viewPlan.Status);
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
        _canvas.SetObjects(visible);
        _controller.SetVisible(visible);
        _viewport?.Invalidate();
        return gridStatus;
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
