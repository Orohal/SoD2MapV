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

    private TreeView _mapTree = null!;
    private DataGridView _grid = null!;
    private MapCanvas _canvas = null!;
    private TextBox _search = null!;
    private TextBox _status = null!;
    private Label _infoMode = null!;
    private Label _infoCoords = null!;
    private Label _infoZoom = null!;
    private Label _infoSelection = null!;
    private ComboBox _cmbMode = null!;
    private bool _suppressModeCombo;
    private Button _btnRedo = null!;
    private ComboBox _cmbSnap = null!;
    private Button _btnFavorites = null!;
    private ToolStripMenuItem _miFavObjectsOnly = null!;
    private bool _favoriteUpdating;
    private PointF? _lastCursorWorld;
    private Panel _legendHost = null!;
    private SplitContainer _bottomSplit = null!;
    private SplitContainer _viewSplit = null!;
    private SplitContainer _leftColumn = null!;
    private SplitContainer _outerSplit = null!;
    private MapViewport3D _viewport = null!;
    private CheckBox _chkView3D = null!;
    private CheckBox _chkWholeMap3D = null!;
    private Panel _favPanel = null!;
    private ListBox _favList = null!;
    private Label _favEmpty = null!;
    private readonly List<string> _favEntryKeys = new();

    private MapModel? _map;
    private readonly MapLoadCoordinator _mapLoadCoordinator = new();
    private readonly BindingSource _source = new();
    private List<MapObject> _visible = new();
    private string? _gridCapStatus;
    private TextBox _mapFilter = null!;
    private CheckBox _chkEdit = null!;
    private CheckBox _chkBg = null!;
    private CheckBox _chkSites = null!;
    private CheckBox _chkEditBg = null!;
    private ComboBox _cmbHouses = null!;
    private ComboBox _cmbSites = null!;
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
    private ListBox _historyList = null!;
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
        InitUi();
        _controller.Undone += OnEditUndone;
    }
}
