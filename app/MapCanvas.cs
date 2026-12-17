using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using CUE4Parse.UE4.Objects.Core.Math;

namespace SoD2MapViewer;

    /// <summary>Top-down (world X/Y) canvas with pan & zoom for map objects.</summary>
    public sealed class MapCanvas : Control
    {
        public IReadOnlyList<MapObject> Objects = Array.Empty<MapObject>();
        private float _zoom = 1f;               // pixels per world unit (world unit = UE cm)
        private PointF _center = new(0, 0);     // world coords at control center
        private int _selected = -1;
        private int _selectedSite = -1;   // site box clicked last (enables box-drag)
        private readonly HashSet<int> _multi = new(); // additional selected indices (group selection)
        private int _hover = -1;
        private bool _panning;
        private Point _panStart;
        private PointF _panStartCenter;

        /// <summary>Current edit mode: Move (position), Rotate (yaw), Scale (uniform).</summary>
        public enum EditMode { None, Move, Rotate, Scale }

        private EditMode _mode = EditMode.Move;

        /// <summary>Current edit mode.</summary>
        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public EditMode Mode
        {
            get => _mode;
            set
            {
                if (_mode == value) return;
                _mode = value;
                ModeChanged?.Invoke(_mode);
                Invalidate();
            }
        }

        /// <summary>Fired whenever the edit mode changes (toolbar buttons stay in sync).</summary>
        public event Action<EditMode>? ModeChanged;

        /// <summary>Snap grid for moving objects in cm. 0 = off, 50/100/500 = 0.5/1/5 m.</summary>
        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int SnapCm { get; set; }

        /// <summary>Current zoom (pixels per cm), exposed for the status info row.</summary>
        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public float Zoom => _zoom;

        /// <summary>Fired when the world position under the mouse changes (UE cm, tile-local + map offset).</summary>
        public event Action<PointF?>? CursorWorldChanged;
        private PointF? _lastCursorWorld;

        private float Snap(float v) => SnapCm > 0 ? MathF.Round(v / SnapCm) * SnapCm : v;

        /// <summary>Shift (cm) applied to the background basemaps: the basemaps live in true world
        /// coordinates, but tiled maps store their objects with tile-local transforms.
        /// world = local + offset, so basemaps are drawn at world − offset to match the canvas frame.
        /// Set from MapModel.WorldTileOffset* after loading a map.</summary>
        [System.ComponentModel.Browsable(false)]
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public float MapWorldOffsetX { get; set; }  // cm, default 0
        [System.ComponentModel.Browsable(false)]
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public float MapWorldOffsetY { get; set; }  // cm
    [System.ComponentModel.Browsable(false)]
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string MapTile { get; set; } = "";  // current tile name (e.g. "faustite_x3_y2"); filters which tgc boxes are drawn
        /// <summary>Region matching the currently loaded map (null = keep last / Trumbull).</summary>
        [System.ComponentModel.Browsable(false)]
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public MapRegion? MapRegion { get; set; }
        /// <summary>Loaded map path (used to pick the correct background asset variant).</summary>
        [System.ComponentModel.Browsable(false)]
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string? MapPath { get; set; }

        /// <summary>Draw the vector basemap rendered from the game's own MapBackgroundData assets
        /// (StateOfDecay2/Content/maps/Backgrounds/*) - authentic and fully offline. Needs BgSource.</summary>
        [System.ComponentModel.Browsable(false)]
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool ShowBgBase { get; set; } = true;

        /// <summary>When true, dragging pans the base-map layer (Bg) instead of the view, so its
        /// world offset can be tuned interactively. Commit happens on mouse-up (writes override file).</summary>
        [System.ComponentModel.Browsable(false)]
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool EditBgOffset { get; set; }

        /// <summary>Live drag offset (cm) applied to the base-map layer while EditBgOffset is active.</summary>
        [System.ComponentModel.Browsable(false)]
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public float BgNudgeX { get; set; }
        [System.ComponentModel.Browsable(false)]
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public float BgNudgeY { get; set; }

        [System.ComponentModel.Browsable(false)]
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool ShowSites { get; set; } = false;

        [System.ComponentModel.Browsable(false)]
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public IReadOnlyList<TgcPatcher.SiteBox> Sites { get; set; } = Array.Empty<TgcPatcher.SiteBox>();

        [System.ComponentModel.Browsable(false)]
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool SitesOutpostableOnly { get; set; } = true;
        [System.ComponentModel.Browsable(false)]
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string BackgroundInfo { get; set; } = "";

        /// <summary>File provider used to load/render the vector basemap assets; null = disabled.</summary>
        [System.ComponentModel.Browsable(false)]
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public CUE4Parse.FileProvider.DefaultFileProvider? BgSource { get; set; }

        public event Action<int>? SelectionChanged; // index of selected object, -1 = none

        /// <summary>Radius (cm) used by "Select house group" around the clicked anchor object. Default 40 m.</summary>
        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public float HouseSelectRadiusCm { get; set; } = 4000f;

        /// <summary>Indices currently selected (primary selection first). Read-only copy.</summary>
        public IReadOnlyList<int> Selection
        {
            get
            {
                if (_selected < 0 && _multi.Count == 0) return Array.Empty<int>();
                var list = new List<int>(_multi.Count + 1);
                if (_selected >= 0) list.Add(_selected);
                list.AddRange(_multi);
                return list;
            }
        }


        /// <summary>Optional player/character marker position in canvas-world cm (null = hidden).</summary>
        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public PointF? PlayerWorldPos { get; set; }
        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public float? PlayerWorldZCm { get; set; }
        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string PlayerLabel { get; set; } = "Player";

        /// <summary>Fired after a drag moved an object: (index, oldX, oldY). Editing only.</summary>
        public event Action<int, float, float>? ObjectMoved;

        /// <summary>Fired after a group drag moved several objects together (Move mode;
        /// list of (index, oldX, oldY)). Editing only.</summary>
        public event Action<IReadOnlyList<(int Idx, float OldX, float OldY)>>? ObjectsMovedTogether;

        /// <summary>Fired after a drag rotated an object: (index, oldQX, oldQY, oldQZ, oldQW). Editing only.</summary>
        public event Action<int, float, float, float, float>? ObjectRotated;

        /// <summary>Fired after a drag scaled an object: (index, oldSX, oldSY, oldSZ). Editing only.</summary>
        public event Action<int, float, float, float>? ObjectScaled;

        /// <summary>Fired when the selected object is deleted: (index). Editing only.</summary>
        public event Action<int>? ObjectDeleted;

        /// <summary>Fired when the whole selection is deleted (list of indices). Editing only.</summary>
        public event Action<IReadOnlyList<int>>? ObjectsDeleted;

        /// <summary>Model lifecycle (undoable): duplicate the given indices.</summary>
        public event Action<IReadOnlyList<int>>? DuplicateRequested;

        /// <summary>Model lifecycle (undoable): remove the given indices from the model.</summary>
        public event Action<IReadOnlyList<int>>? RemoveRequested;

        /// <summary>When true, dragging an object edits it instead of panning the view.</summary>
        public bool EditingEnabled;

        private bool _dragging;
        private int _dragIndex = -1;
        private bool _dragMoved;
        private PointF _dragGrabOffset; // world offset mouse -> object at drag start
        private float _dragOldX, _dragOldY;

        // group drag state: all selected members move by the same delta in Move mode
        private readonly List<int> _dragMembers = new();
        private readonly List<(PointF Grab, float OldX, float OldY)> _dragMemberSnap = new();

        // owner-linked function actors (e.g. OutpostInteractable_C owned by a building prefab):
        // not part of the visual selection, but moved by the same delta so the claim/outpost
        // function follows the building mesh
        private readonly List<int> _dragLinks = new();
        private readonly List<(int Idx, float OldX, float OldY)> _dragLinkSnap = new();

        // rubber-band box selection state (Shift+Drag on empty space)
        private bool _boxSelecting;
        private Point _boxStart;
        private Point _boxEnd;
        private bool _boxAdditive;

        // rotate / scale drag state
        private float _dragOldQX, _dragOldQY, _dragOldQZ, _dragOldQW;
        private float _dragOldSX, _dragOldSY, _dragOldSZ;
        private Point _dragStartScreen;
        private float _dragStartYaw;
        private float _dragStartDist;

    private readonly Dictionary<string, Brush> _brushCache = new();
    private readonly ToolTip _tip = new() { InitialDelay = 300, ReshowDelay = 100 };

    private static readonly Color[] Palette =
    {
        Color.FromArgb(120, 190, 255), Color.FromArgb(255, 160, 100), Color.FromArgb(150, 255, 160),
        Color.FromArgb(255, 240, 120), Color.FromArgb(30, 100, 255), Color.FromArgb(120, 255, 255),
        Color.FromArgb(30, 100, 255), Color.FromArgb(180, 220, 255), Color.FromArgb(230, 230, 230),
        Color.FromArgb(160, 255, 200), Color.FromArgb(255, 200, 150), Color.FromArgb(200, 200, 255),
    };

    public MapCanvas()
    {
        DoubleBuffered = true;
        BackColor = Color.FromArgb(24, 26, 32);
        Cursor = Cursors.Cross;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var brush in _brushCache.Values)
                brush.Dispose();
            _brushCache.Clear();
            _tip?.Dispose();
        }
        base.Dispose(disposing);
    }

    private IReadOnlyList<(float X, float Y)>? _displayPositions;
    private CanvasSpatialIndex? _spatialIndex;
    private IReadOnlyDictionary<string, MapObject>? _ownerLookup;

    /// <summary>
    /// Optional name -> object lookup of the FULL map used to compose display positions of
    /// owner-relative actors (containers/interactables nested under a prefab). Only consulted
    /// when no explicit <see cref="SetDisplayPositions"/> overlay is set. Null = previous
    /// behaviour (draw at the stored local X/Y).
    /// </summary>
    public void SetOwnerLookup(IReadOnlyDictionary<string, MapObject>? lookup)
    {
        _ownerLookup = lookup;
        if (_displayPositions is null)
            RebuildSpatialIndex();
        Invalidate();
    }

    /// <summary>
    /// Optional overlay positions (world-space) for drawing/hit-testing/selection.
    /// Same length/order as <see cref="Objects"/>. Null = use object-local X/Y (default).
    /// </summary>
    public void SetDisplayPositions(IReadOnlyList<(float X, float Y)>? positions)
    {
        _displayPositions = positions;
        if (positions is null)
            RebuildSpatialIndex();
        Invalidate();
    }

    private (float X, float Y) PosOf(int index)
    {
        if (_displayPositions != null && index >= 0 && index < _displayPositions.Count)
        {
            var p = _displayPositions[index];
            if (float.IsFinite(p.X) && float.IsFinite(p.Y))
                return p;
            // Deterministic fallback: non-finite overlay coords must not leak into GDI+ paint.
            if (index >= 0 && index < Objects.Count)
            {
                var obj = Objects[index];
                if (float.IsFinite(obj.X) && float.IsFinite(obj.Y))
                    return (obj.X, obj.Y);
            }
            return (_center.X, _center.Y);
        }
        var o = Objects[index];
        if (_ownerLookup is { Count: > 0 } && o.Owner.Length > 0)
        {
            var p = MapDisplayTransform.Position(o, _ownerLookup);
            if (float.IsFinite(p.X) && float.IsFinite(p.Y))
                return p;
        }
        return (o.X, o.Y);
    }

    public void SetObjects(IReadOnlyList<MapObject> objects)
    {
        Objects = objects;
        _displayPositions = null;
        RebuildSpatialIndex();
        _selected = -1;
        _selectedSite = -1;
        _multi.Clear();
        _hover = -1;
        FitToObjects();
        Invalidate();
    }

    private void RebuildSpatialIndex()
    {
        var objects = Objects;
        var entries = new List<(int, float, float)>(objects.Count);
        for (int i = 0; i < objects.Count; i++)
        {
            if (!objects[i].HasTransform) continue;
            var pos = PosOf(i);
            if (!float.IsFinite(pos.X) || !float.IsFinite(pos.Y)) continue;
            entries.Add((i, pos.X, pos.Y));
        }
        _spatialIndex = new CanvasSpatialIndex(5000f);
        _spatialIndex.Build(entries);
    }

    /// <summary>Re-fits the view so all objects are visible.</summary>
    public void Fit()
    {
        FitToObjects();
        Invalidate();
    }

    public void SelectIndex(int index, bool centerOnSelection = true)
        => SetSelectionIndices(index >= 0 ? new[] { index } : Array.Empty<int>(), centerOnSelection);

    /// <summary>
    /// Applies a selection coming from the shared controller without raising SelectionChanged.
    /// This keeps Grid/Canvas/3D selection in sync without event feedback loops.
    /// </summary>
    public void SetSelectionIndices(IEnumerable<int> indices, bool centerOnSelection = false)
    {
        var list = indices.Where(i => i >= 0 && i < Objects.Count).Distinct().ToList();
        _selected = list.Count > 0 ? list[0] : -1;
        _multi.Clear();
        foreach (var i in list.Skip(1)) _multi.Add(i);
        _selectedSite = -1;
        if (centerOnSelection && _selected >= 0)
        {
            var p = PosOf(_selected);
            _center = new PointF(p.X, p.Y);
        }
        Invalidate();
    }

    /// <summary>Clears the whole selection (primary + group members).</summary>
    public void ClearSelection()
    {
        _selected = -1;
        _multi.Clear();
        SelectionChanged?.Invoke(-1);
        Invalidate();
    }

    /// <summary>Adds/removes a single object from the group selection (Ctrl+Click toggle).</summary>
    public void ToggleSelected(int index)
    {
        if (index < 0 || index >= Objects.Count) return;
        _selectedSite = -1;
        if (_multi.Contains(index)) _multi.Remove(index);
        else
        {
            _multi.Add(index);
            if (_selected < 0) _selected = index;
        }
        SelectionChanged?.Invoke(_selected);
        Invalidate();
    }

    /// <summary>Objects whose Owner references the given object (e.g. OutpostInteractable_C /
    /// HomesiteInteractable_C owned by a building prefab). These carry the claim/outpost function
    /// and are moved together with their owner when the owner is dragged.</summary>
    public List<int> FindOwnerLinked(int ownerIndex)
    {
        var result = new List<int>();
        if (ownerIndex < 0 || ownerIndex >= Objects.Count) return result;
        var owner = Objects[ownerIndex].Name;
        if (owner.Length == 0) return result;
        for (int i = 0; i < Objects.Count; i++)
        {
            if (i == ownerIndex) continue;
            var o = Objects[i];
            if (!o.HasTransform) continue;
            if (o.Owner.Length > 0 && string.Equals(o.Owner, owner, StringComparison.Ordinal))
                result.Add(i);
        }
        return result;
    }

    /// <summary>Selects the anchor object plus every object within HouseSelectRadiusCm of it
    /// ("complete house" = house prefab + surrounding scatter objects), then zooms to fit
    /// the selected group ("autofit").</summary>
    public void SelectHouseGroup(int anchorIndex)
    {
        if (anchorIndex < 0 || anchorIndex >= Objects.Count) return;
        var a = Objects[anchorIndex];
        var ap = PosOf(anchorIndex);
        _selected = anchorIndex;
        _selectedSite = -1;
        _multi.Clear();
        float r2 = HouseSelectRadiusCm * HouseSelectRadiusCm;
        for (int i = 0; i < Objects.Count; i++)
        {
            if (i == anchorIndex) continue;
            var o = Objects[i];
            if (!o.HasTransform) continue;
            var p = PosOf(i);
            float dx = p.X - ap.X, dy = p.Y - ap.Y;
            if (dx * dx + dy * dy <= r2) _multi.Add(i);
        }
        SelectionChanged?.Invoke(anchorIndex);
        ZoomToSelection();
        _tip.SetToolTip(this, $"house group: {_multi.Count + 1} object(s) within {HouseSelectRadiusCm / 100:0} m of {a.Name}");
    }

    /// <summary>Zooms so the whole current selection fits in the view.</summary>
    public void ZoomToSelection()
    {
        var sel = Selection;
        if (sel.Count == 0) return;
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        foreach (var i in sel)
        {
            if (i < 0 || i >= Objects.Count) continue;
            var o = Objects[i];
            if (!o.HasTransform) continue;
            var p = PosOf(i);
            if (p.X < minX) minX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.X > maxX) maxX = p.X;
            if (p.Y > maxY) maxY = p.Y;
        }
        if (minX > maxX) return;
        _center = new PointF((minX + maxX) / 2f, (minY + maxY) / 2f);
        float span = MathF.Max(maxX - minX, maxY - minY);
        if (span <= 0) span = 1000;
        _zoom = MathF.Min(Width, Height) / span * 0.55f;
        if (!float.IsFinite(_zoom) || _zoom <= 0) _zoom = 0.01f;
        Invalidate();
    }

    /// <summary>Marks the selected object as deleted (flag only; canvas updates on next paint).</summary>
    public void DeleteSelected()
    {
        if (!EditingEnabled) return;
        DeleteSelection();
    }

    /// <summary>Deletes the whole selection (all group members or just the primary object).
    /// The canvas does NOT set flags itself — the caller (MainForm) records undo state and
    /// marks the objects, so undo can restore the pre-delete state.</summary>
    public void DeleteSelection()
    {
        if (!EditingEnabled) return;
        var sel = Selection;
        if (sel.Count == 0) return;
        if (sel.Count == 1)
            ObjectDeleted?.Invoke(sel[0]);
        else
            ObjectsDeleted?.Invoke(sel);
    }

    public void CenterOn(float worldX, float worldY)
    {
        _center = new PointF(worldX, worldY);
        Invalidate();
    }

    public IReadOnlyDictionary<string, Color> Legend()
    {
        return Objects
            .GroupBy(o => ClassCategory.From(o.ClassName))
            .ToDictionary(w => w.Key, w => ColorFor(w.Key));
    }

    private Brush BrushFor(string category)
    {
        if (!_brushCache.TryGetValue(category, out var b))
        {
            b = new SolidBrush(ColorFor(category));
            _brushCache[category] = b;
        }
        return b;
    }

    private static Color ColorFor(string category)
    {
        var idx = category.Aggregate(0, (h, s) => h * 31 + s);
        if (idx < 0) idx = -idx;
        return Palette[idx % Palette.Length];
    }

    public static Color GetPaletteColor(string category) => ColorFor(category);

    private void FitToObjects()
    {
        if (Objects.Count == 0) return;
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        for (int i = 0; i < Objects.Count; i++)
        {
            var o = Objects[i];
            if (!o.HasTransform) continue;
            var p = PosOf(i);
            if (p.X < minX) minX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.X > maxX) maxX = p.X;
            if (p.Y > maxY) maxY = p.Y;
        }
        if (minX > maxX) return;
        _center = new PointF((minX + maxX) / 2f, (minY + maxY) / 2f);
        float span = MathF.Max(maxX - minX, maxY - minY);
        if (span <= 0) span = 1000;
        _zoom = MathF.Min(Width, Height) / span * 0.9f;
        if (!float.IsFinite(_zoom) || _zoom <= 0) _zoom = 0.01f;
    }

    private static float ClampF(float v, float min, float max) => v < min ? min : (v > max ? max : v);

    /// <summary>Draws the Wand background: picks the zoom whose tile ≈ 256 px on screen,
    /// requests + draws every tile intersecting the viewport. Coarse level first, fine level
    /// on top — so loaded fine tiles cover the coarse filler (gap-free pyramid look).</summary>
    /// <summary>Draws the embedded fandom blank-map image at its calibrated world rect —
    /// purely offline (image is embedded in the EXE). Serves as the complete base layer
    /// beneath the (often hole-ridden) WeMod tile pyramid.</summary>
    /// <summary>Vector basemap drawn straight from the game's MapBackgroundData assets.
    /// Rendered lazily on first paint of a region (few seconds), cached per provider+region.</summary>
    private void DrawBgBasemap(Graphics g)
    {
        if (BgSource == null) return;
        try
        {
            var region = MapRegion ?? MapRegions.TrumbullValley;
            var bm = BgMaps.Get(BgSource, region, 1800, MapPath);
            if (bm == null) return;
            // anchor world rect to screen (automatic tile/world-offset coupling + optional nudge)
            var wx0 = bm.WorldX0 + BgNudgeX - MapWorldOffsetX;
            var wy0 = bm.WorldY0 + BgNudgeY - MapWorldOffsetY;
            var wx1 = bm.WorldX1 + BgNudgeX - MapWorldOffsetX;
            var wy1 = bm.WorldY1 + BgNudgeY - MapWorldOffsetY;
            var p0 = WorldToScreen(wx0, wy0);
            var p1 = WorldToScreen(wx1, wy1);
            var x = MathF.Min(p0.X, p1.X);
            var y = MathF.Min(p0.Y, p1.Y);
            var right = MathF.Max(p0.X, p1.X);
            var bottom = MathF.Max(p0.Y, p1.Y);
            var w = right - x;
            var h = bottom - y;
            if (right < -50 || x > Width + 50 || bottom < -50 || y > Height + 50) return;
            if (w <= 0 || h <= 0) return;
            // bitmap col 0 = widget minX, row 0 = widget maxY (BgMaps.Render); world corners
            // are (wx0,wy0)=widget min and (wx1,wy1)=widget max. Flip only when the bitmap
            // edge would land on the wrong world corner (screen Y is inverted vs world Y,
            // so the Y test is the opposite of the X test - see BgMaps.SourceFlipFor).
            var srcW = bm.Bitmap.Width; var srcH = bm.Bitmap.Height;
            var dest = new RectangleF(x, y, w, h);
            var src = new RectangleF(0, 0, srcW, srcH);
            var (flipX, flipY) = BgMaps.SourceFlipFor(wx0, wy0, wx1, wy1);
            if (flipX) { src.X = srcW; src.Width = -srcW; }
            if (flipY) { src.Y = srcH; src.Height = -srcH; }
            var prevInterp = g.InterpolationMode;
            g.InterpolationMode = (MathF.Abs(w) > 3 * srcW || MathF.Abs(h) > 3 * srcH)
                ? System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor
                : System.Drawing.Drawing2D.InterpolationMode.Bilinear;
            g.DrawImage(bm.Bitmap, dest, src, GraphicsUnit.Pixel);
            g.InterpolationMode = prevInterp;
        }
        catch (Exception ex)
        {
            using var f = new Font("Segoe UI", 8f);
            g.DrawString("Vector basemap error: " + ex.Message, f, Brushes.OrangeRed, 8, 32);
        }
    }

    private void DrawSites(Graphics g)
    {
        // edited objects (for the live-follow of site boxes): screen pos + delta
        List<(PointF sp, float dx, float dy)>? edited = null;
        foreach (var o in Objects)
        {
            if (!o.HasTransform || !o.Edited || o.Deleted) continue;
            (edited ??= new()).Add((WorldToScreen(o.X, o.Y), o.X - o.OrigX, o.Y - o.OrigY));
        }

        for (int si = 0; si < Sites.Count; si++)
        {
            var s = Sites[si];
            if (SitesOutpostableOnly && !(s.Tags?.Any(t => t == "Outpostable") ?? false)) continue;
            // only draw boxes that belong to the currently loaded tile (region-wide tgc covers many tiles)
            if (!string.IsNullOrEmpty(MapTile) && !string.IsNullOrEmpty(s.Tile) && !string.Equals(s.Tile, MapTile, StringComparison.Ordinal)) continue;

            // live-follow: average delta of edited objects contained in this box (screen-space)
            float fdx = 0f, fdy = 0f;
            if (edited != null)
            {
                int n = 0;
                foreach (var (sp, dx, dy) in edited)
                {
                    if (InSiteBoxScreen(si, sp)) { fdx += dx; fdy += dy; n++; }
                }
                if (n > 0) { fdx /= n; fdy /= n; }
            }

            // world -> local canvas frame (+ live-follow delta)
            var p = WorldToScreen(s.X + fdx - MapWorldOffsetX, s.Y + fdy - MapWorldOffsetY);
            if (p.X < -60 || p.Y < -60 || p.X > Width + 60 || p.Y > Height + 60) continue;

            bool outpostable = s.Tags?.Contains("Outpostable") ?? false;
            var fill = outpostable ? Color.FromArgb(150, 255, 140, 0) : Color.FromArgb(120, 100, 180, 255);
            var pen = outpostable ? new Pen(Color.OrangeRed, 1.5f) : new Pen(Color.SteelBlue, 1f);

            float w = Math.Max(4f, s.ExtentX * 2f * _zoom);
            float h = Math.Max(4f, s.ExtentY * 2f * _zoom);

            g.TranslateTransform(p.X, p.Y);
            g.RotateTransform(-s.Yaw); // screen Y is inverted relative to world; negate to match
            using (var b = new SolidBrush(fill))
                g.FillRectangle(b, -w / 2, -h / 2, w, h);
            g.DrawRectangle(pen, -w / 2, -h / 2, w, h);
            g.ResetTransform();

            pen.Dispose();

            if (_zoom > 0.004f)
            {
                using var f = new Font("Segoe UI", 8f);
                var label = string.IsNullOrEmpty(s.SiteType) ? "Site" : s.SiteType;
                var sz = g.MeasureString(label, f);
                g.DrawString(label, f, Brushes.White, p.X + w / 2 + 2, p.Y - sz.Height / 2);
            }
        }
    }

    /// <summary>True if the screen point lies inside the (rotated) site box as drawn.</summary>
    private bool InSiteBoxScreen(int siteIndex, PointF sp)
    {
        if (siteIndex < 0 || siteIndex >= Sites.Count) return false;
        var s = Sites[siteIndex];
        if (!string.IsNullOrEmpty(MapTile) && !string.IsNullOrEmpty(s.Tile) && !string.Equals(s.Tile, MapTile, StringComparison.Ordinal)) return false;
        var p = WorldToScreen(s.X - MapWorldOffsetX, s.Y - MapWorldOffsetY);
        float w = Math.Max(4f, s.ExtentX * 2f * _zoom) / 2f;
        float h = Math.Max(4f, s.ExtentY * 2f * _zoom) / 2f;
        float dx = sp.X - p.X, dy = sp.Y - p.Y;
        double rad = s.Yaw * Math.PI / 180.0;
        double cos = Math.Cos(rad), sin = Math.Sin(rad);
        double qx = dx * cos - dy * sin;   // inverse of the GDI rotate(-yaw) used for drawing
        double qy = dx * sin + dy * cos;
        return Math.Abs(qx) <= w && Math.Abs(qy) <= h;
    }

    /// <summary>Index of the topmost site box (or its name label) under the screen point, or -1.</summary>
    private int SiteHitTest(Point screen)
    {
        if (!ShowSites || Sites.Count == 0) return -1;
        var sp = new PointF(screen.X, screen.Y);
        // prefer the smallest matching box (most specific)
        int best = -1; float bestArea = float.MaxValue;
        for (int i = Sites.Count - 1; i >= 0; i--)
        {
            if (SitesOutpostableOnly && !(Sites[i].Tags?.Any(t => t == "Outpostable") ?? false)) continue;
            bool hit = InSiteBoxScreen(i, sp);
            if (!hit)
            {
                // clicking the site's drawn name label (e.g. "Autoshop") also selects it
                var r = SiteLabelRectScreen(i);
                if (!r.IsEmpty && r.Contains(sp.X, sp.Y)) hit = true;
            }
            if (!hit) continue;
            float area = Math.Max(1f, Sites[i].ExtentX * Sites[i].ExtentY);
            if (area < bestArea) { bestArea = area; best = i; }
        }
        return best;
    }

    private static readonly Font SiteLabelFont = new("Segoe UI", 8f);

    /// <summary>Screen rect of a site's name label as drawn next to the box; empty when not visible.</summary>
    private RectangleF SiteLabelRectScreen(int siteIndex)
    {
        if (siteIndex < 0 || siteIndex >= Sites.Count || _zoom <= 0.004f) return RectangleF.Empty;
        var s = Sites[siteIndex];
        if (!string.IsNullOrEmpty(MapTile) && !string.IsNullOrEmpty(s.Tile) && !string.Equals(s.Tile, MapTile, StringComparison.Ordinal)) return RectangleF.Empty;
        var p = WorldToScreen(s.X - MapWorldOffsetX, s.Y - MapWorldOffsetY);
        if (p.X < -60 || p.Y < -60 || p.X > Width + 60 || p.Y > Height + 60) return RectangleF.Empty;
        float w = Math.Max(4f, s.ExtentX * 2f * _zoom);
        var label = string.IsNullOrEmpty(s.SiteType) ? "Site" : s.SiteType;
        var sz = TextRenderer.MeasureText(label, SiteLabelFont);
        return new RectangleF(p.X + w / 2f + 2f, p.Y - sz.Height / 2f - 2f, sz.Width + 6, sz.Height + 4);
    }

    /// <summary>Selects all objects contained in the site box under the click point. Returns count.</summary>
    private int SelectSiteObjects(int siteIndex)
    {
        int count = 0; int first = -1;
        _multi.Clear(); _selected = -1;
        for (int i = 0; i < Objects.Count; i++)
        {
            var o = Objects[i];
            if (!o.HasTransform || o.Deleted) continue;
            var pos = PosOf(i);
            var p = WorldToScreen(pos.X, pos.Y);
            if (!InSiteBoxScreen(siteIndex, p)) continue;
            if (first < 0) first = i;
            _multi.Add(i);
            count++;
        }
        if (first >= 0) { _selected = first; _multi.Remove(first); }
        return count;
    }

    /// <summary>Smallest selected index across _selected + _multi, or -1.</summary>
    private int FirstSelectedIndex()
    {
        int best = _selected;
        foreach (var m in _multi)
            if (best < 0 || m < best) best = m;
        return best;
    }

    /// <summary>Selects all objects of a site by its box index (used by the site-name dropdown).</summary>
    public int SelectSite(int siteIndex)
    {
        if (siteIndex < 0 || siteIndex >= Sites.Count) return 0;
        int count = SelectSiteObjects(siteIndex);
        if (count > 0) _selectedSite = siteIndex;
        SelectionChanged?.Invoke(_selected);
        Invalidate();
        return count;
    }


    private PointF WorldToScreen(float x, float y) => new(
        Width / 2f + (x - _center.X) * _zoom,
        Height / 2f - (y - _center.Y) * _zoom); // Y up

    private PointF ScreenToWorld(float sx, float sy) => new(
        _center.X + (sx - Width / 2f) / _zoom,
        _center.Y - (sy - Height / 2f) / _zoom);

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;

        // single background map (vector, game asset), automatically anchored to map/tile offset
        if (ShowBgBase)
            DrawBgBasemap(g);

        if (ShowBgBase && !string.IsNullOrEmpty(BackgroundInfo))
        {
            using var idFont = new Font("Segoe UI", 8f);
            var sz = g.MeasureString(BackgroundInfo, idFont);
            var pad = 4f;
            var x = 8f; var y = Height - sz.Height - 10f;
            using var idBg = new SolidBrush(Color.FromArgb(160, 20, 24, 30));
            using var idFg = new SolidBrush(Color.FromArgb(220, 220, 220));
            g.FillRectangle(idBg, x - pad, y - pad / 2, sz.Width + pad * 2, sz.Height + pad);
            g.DrawString(BackgroundInfo, idFont, idFg, x, y);
        }

        // grid lines in 10 m steps
        const float gridStep = 1000f; // 10 meters in cm
        if (_zoom > 0.002f)
        {
            var tl = ScreenToWorld(0, 0);
            var br = ScreenToWorld(Width, Height);
            var x0 = MathF.Floor(tl.X / gridStep) * gridStep;
            var y0 = MathF.Floor(br.Y / gridStep) * gridStep;
            using var gridPen = new Pen(Color.FromArgb(34, 38, 46));
            for (float x = x0; x < br.X; x += gridStep)
                g.DrawLine(gridPen, WorldToScreen(x, 0).X, 0, WorldToScreen(x, 0).X, Height);
            for (float y = y0; y < tl.Y; y += gridStep)
                g.DrawLine(gridPen, 0, WorldToScreen(0, y).Y, Width, WorldToScreen(0, y).Y);
        }

        var dot = ClampF(0.2f * _zoom, 5f, 16f);
        using var dotOutline = new Pen(Color.FromArgb(200, 8, 10, 14), 1f); // dark rim so dots pop on any background
        IEnumerable<int> candidateIndices;
        if (_spatialIndex is not null)
        {
            // visible world rect from screen corners; margin covers the largest dot
            // (half size + outline) in world units at the current zoom.
            var margin = (dot * 2f + 40f) / MathF.Max(_zoom, 1e-6f);
            var tl = ScreenToWorld(0, 0);
            var br = ScreenToWorld(Width, Height);
            var minX = MathF.Min(tl.X, br.X) - margin;
            var maxX = MathF.Max(tl.X, br.X) + margin;
            var minY = MathF.Min(tl.Y, br.Y) - margin;
            var maxY = MathF.Max(tl.Y, br.Y) + margin;
            candidateIndices = _spatialIndex.Query(minX, maxX, minY, maxY);
        }
        else
        {
            candidateIndices = Enumerable.Range(0, Objects.Count);
        }
        foreach (var i in candidateIndices)
        {
            var o = Objects[i];
            if (!o.HasTransform) continue;
            var pos = PosOf(i);
            var p = WorldToScreen(pos.X, pos.Y);
            if (p.X < -30 || p.Y < -30 || p.X > Width + 30 || p.Y > Height + 30) continue;

            var cat = ClassCategory.From(o.ClassName);
            // P14a: cache the common brush; allocate only for the few highlighted objects.
            bool plain = !(i == _hover || i == _selected || _multi.Contains(i) || o.Deleted);
            Brush b = plain
                ? BrushFor(cat)
                : new SolidBrush(o.Deleted
                    ? Color.FromArgb(120, 120, 120)
                    : Color.FromArgb(255, ColorFor(cat)));
            var size = dot;
            if (i == _selected) size = dot * 2f + 4f;
            else if (i == _hover) size = dot * 1.5f + 2f;
            int dsz = Math.Max(2, (int)size);
            g.FillRectangle(b, p.X - dsz / 2, p.Y - dsz / 2, dsz, dsz);
            if (!plain) b.Dispose();   // never dispose a cached brush
            g.DrawRectangle(dotOutline, p.X - dsz / 2, p.Y - dsz / 2, dsz, dsz);

            if (o.Deleted)
            {
                using var strike = new Pen(Color.Red, 2f);
                g.DrawLine(strike, p.X - size / 2 - 2, p.Y, p.X + size / 2 + 2, p.Y);
                g.DrawLine(strike, p.X - 2, p.Y - size / 2 - 2, p.X + 2, p.Y + size / 2 + 2);
            }

            // selection highlight + edit-mode visualizations
            if (EditingEnabled && !o.Deleted && (i == _selected || (_multi.Contains(i) && _multi.Count > 0)))
            {
                if (i == _selected)
                {
                    using var hl = new Pen(Color.White, 2f);
                    g.DrawEllipse(hl, p.X - size, p.Y - size, size * 2, size * 2);

                    if (Mode == EditMode.Rotate)
                    {
                        // yaw arrow pointing in the object's forward direction
                        float yaw = YawFromQuat(o.QX, o.QY, o.QZ, o.QW);
                        float arrowLen = MathF.Max(dot * 3f, 12f);
                        var end = new PointF(p.X + MathF.Cos(yaw) * arrowLen, p.Y - MathF.Sin(yaw) * arrowLen);
                        using var arr = new Pen(Color.Yellow, 2f);
                        g.DrawLine(arr, p.X, p.Y, end.X, end.Y);
                        using var yellowBrush = new SolidBrush(Color.Yellow);
                        g.FillEllipse(yellowBrush, end.X - 3, end.Y - 3, 6, 6);
                    }
                    else if (Mode == EditMode.Scale)
                    {
                        // scale indicator: square around the object sized by average scale
                        float avgScale = (o.SX + o.SY + o.SZ) / 3f;
                        float s = MathF.Max(dot * avgScale * 1.5f, 8f);
                        using var sq = new Pen(Color.Cyan, 1.5f);
                        g.DrawRectangle(sq, p.X - s / 2, p.Y - s / 2, s, s);
                    }
                }
                else
                {
                    // group member: smaller orange dashed ring
                    var selSize = (int)Math.Max(dot * 1.5f + 3f, 6f);
                    using var hl2 = new Pen(Color.OrangeRed, 1.5f) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash };
                    g.DrawEllipse(hl2, p.X - selSize, p.Y - selSize, selSize * 2, selSize * 2);
                }
            }
        }

        // dashed bounding box around the whole group selection
        if (_multi.Count > 1)
        {
            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            var ok = false;
            foreach (var i in _multi)
            {
                if (i < 0 || i >= Objects.Count) continue;
                var mo = Objects[i];
                if (!mo.HasTransform) continue;
                var mp = PosOf(i);
                var sp = WorldToScreen(mp.X, mp.Y);
                minX = MathF.Min(minX, sp.X); minY = MathF.Min(minY, sp.Y);
                maxX = MathF.Max(maxX, sp.X); maxY = MathF.Max(maxY, sp.Y);
                ok = true;
            }
            if (ok)
            {
                minX -= 12; minY -= 12; maxX += 12; maxY += 12;
                using var grpPen = new Pen(Color.FromArgb(255, 140, 80), 1.5f)
                    { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash };
                g.DrawRectangle(grpPen, minX, minY, maxX - minX, maxY - minY);
            }
        }

        // rubber-band box selection overlay
        if (_boxSelecting)
        {
            var r = BoxRect(_boxStart, _boxEnd);
            using var boxPen = new Pen(Color.White, 1f) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash };
            using var boxFill = new SolidBrush(Color.FromArgb(30, 255, 255, 255));
            g.FillRectangle(boxFill, r);
            g.DrawRectangle(boxPen, r.X, r.Y, r.Width, r.Height);
        }

        // tgc site/outpostable overlay (claimable buildings at their real positions)
        if (ShowSites && Sites.Count > 0)
            DrawSites(g);

        // player/character marker (on top)
        // PlayerWorldPos is in save/world coords; tiled maps draw objects in tile-local
        // coords (world = local + MapWorldOffset) → shift the marker into object space.
        if (PlayerWorldPos is { } pw)
        {
            var pp = WorldToScreen(pw.X - MapWorldOffsetX, pw.Y - MapWorldOffsetY);
            float r = Math.Max(7f, 10f * _zoom < 1f ? 8f : Math.Min(14f, 8f + _zoom * 200f));
            using var fill = new SolidBrush(Color.FromArgb(230, 60, 220, 255));
            using var pen = new Pen(Color.White, 2f);
            using var pen2 = new Pen(Color.FromArgb(200, 0, 40, 60), 3f);
            g.FillEllipse(fill, pp.X - r, pp.Y - r, r * 2, r * 2);
            g.DrawEllipse(pen2, pp.X - r, pp.Y - r, r * 2, r * 2);
            g.DrawEllipse(pen, pp.X - r, pp.Y - r, r * 2, r * 2);
            g.DrawLine(pen, pp.X - r - 4, pp.Y, pp.X + r + 4, pp.Y);
            g.DrawLine(pen, pp.X, pp.Y - r - 4, pp.X, pp.Y + r + 4);
            using var lf = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            var zPart = PlayerWorldZCm is float zcm ? $", Z {zcm / 100:0.#}" : "";
            var label = $"{PlayerLabel} ({pw.X / 100:0.#}, {pw.Y / 100:0.#}{zPart} m)";
            var sz = g.MeasureString(label, lf);
            var lx = pp.X + r + 5; var ly = pp.Y - sz.Height / 2;
            using var bg = new SolidBrush(Color.FromArgb(180, 20, 24, 30));
            g.FillRectangle(bg, lx - 2, ly - 1, sz.Width + 4, sz.Height + 2);
            g.DrawString(label, lf, Brushes.White, lx, ly);
        }

        // Compact HUD: the full shortcut list lives in the '? Hilfe' dialog now.
        using var hudFont = new Font("Segoe UI", 10f);
        using var hudBrush = new SolidBrush(Color.FromArgb(205, 215, 230));
        var hud = string.Format(L10n.T("canvas.hud", "Zoom {0:0.000}   Zentrum [{1:0.#} / {2:0.#}] m   Modus {3}   Auswahl {4}   hover: {5}"),
            _zoom, _center.X / 100, _center.Y / 100,
            Mode == EditMode.None ? L10n.T("info.modeNone", "Aus") : Mode.ToString(),
            Selection.Count, (_hover >= 0 ? Objects[_hover].Name : "–"));
        var hudSize = g.MeasureString(hud, hudFont);
        using var hudBg = new SolidBrush(Color.FromArgb(170, 20, 24, 30));
        g.FillRectangle(hudBg, 4, Height - hudSize.Height - 8, hudSize.Width + 12, hudSize.Height + 4);
        g.DrawString(hud, hudFont, hudBrush, new PointF(10, Height - hudSize.Height - 6));
    }

    protected override void OnDoubleClick(EventArgs e)
    {
        base.OnDoubleClick(e);
        var p = PointToClient(Cursor.Position);
        ZoomAt(p.X, p.Y, 3f);
    }

    private void ZoomAt(int sx, int sy, float factor)
    {
        var before = ScreenToWorld(sx, sy);
        _zoom = ClampF(_zoom * factor, 1e-6f, 50f);
        var after = ScreenToWorld(sx, sy);
        _center = new PointF(_center.X + before.X - after.X, _center.Y + before.Y - after.Y);
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        ZoomAt(e.X, e.Y, e.Delta > 0 ? 1.25f : 0.8f);
    }

    private bool _bgPanning;
    private float _bgNudgeStartX, _bgNudgeStartY;

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left && EditBgOffset && ShowBgBase)
        {
            _bgPanning = true;
            _panStart = e.Location;
            _bgNudgeStartX = BgNudgeX; _bgNudgeStartY = BgNudgeY;
            Cursor = Cursors.SizeAll;
            return;
        }
        if (e.Button == MouseButtons.Left)
        {
            bool ctrl = (ModifierKeys & Keys.Control) != 0;
            bool shift = (ModifierKeys & Keys.Shift) != 0;
            int hit = EditingEnabled && Mode != EditMode.None ? PickObject(e.Location) : -1;
            // clicked inside the selected site's box (not on an object dot): drag the whole site group
            if (hit < 0 && EditingEnabled && Mode == EditMode.Move && _selectedSite >= 0 && InSiteBoxScreen(_selectedSite, e.Location))
                hit = FirstSelectedIndex();
            if (EditingEnabled && hit >= 0)
            {
                if (ctrl && !shift)
                {
                    // Ctrl+Click = toggle group membership (no drag)
                    ToggleSelected(hit);
                    return;
                }
                var o = Objects[hit];
                var w = ScreenToWorld(e.X, e.Y);
                _dragging = true;
                _dragMoved = false;
                _dragIndex = hit;
                _dragStartScreen = e.Location;
                _dragGrabOffset = new PointF(o.X - w.X, o.Y - w.Y);
                _dragOldX = o.X;
                _dragOldY = o.Y;
                _dragOldQX = o.QX; _dragOldQY = o.QY; _dragOldQZ = o.QZ; _dragOldQW = o.QW;
                _dragOldSX = o.SX; _dragOldSY = o.SY; _dragOldSZ = o.SZ;

                // snapshot group members (Move mode): everyone moves together
                _dragMembers.Clear();
                _dragMemberSnap.Clear();
                _dragLinks.Clear();
                _dragLinkSnap.Clear();
                if (Mode == EditMode.Move)
                {
                    var grab = new PointF(o.X - w.X, o.Y - w.Y);
                    _dragMembers.Add(hit);
                    _dragMemberSnap.Add((grab, o.X, o.Y));
                    foreach (var m in _multi)
                    {
                        if (m == hit) continue;
                        var mo = Objects[m];
                        _dragMembers.Add(m);
                        _dragMemberSnap.Add((new PointF(mo.X - w.X, mo.Y - w.Y), mo.X, mo.Y));
                    }
                    // owner-linked function actors (outpost/homesite interactables) follow their
                    // building prefab so the claim/outpost function moves with the mesh
                    var movedSet = new HashSet<int>(_dragMembers);
                    foreach (var mi in _dragMembers)
                    {
                        foreach (var li in FindOwnerLinked(mi))
                        {
                            if (!movedSet.Add(li)) continue;
                            _dragLinks.Add(li);
                            _dragLinkSnap.Add((li, Objects[li].X, Objects[li].Y));
                        }
                    }
                }

                if (Mode == EditMode.Rotate)
                {
                    _dragStartYaw = YawFromQuat(o.QX, o.QY, o.QZ, o.QW);
                }
                else if (Mode == EditMode.Scale)
                {
                    var sp = PosOf(hit);
                    var selPos = WorldToScreen(sp.X, sp.Y);
                    _dragStartDist = (float)MathF.Sqrt((e.X - selPos.X) * (e.X - selPos.X) + (e.Y - selPos.Y) * (e.Y - selPos.Y));
                }

                Cursor = Cursors.SizeAll;
                return;
            }
            if (shift)
            {
                // Shift+Drag on empty space = rubber-band box selection
                _boxSelecting = true;
                _boxAdditive = ctrl;
                _selectedSite = -1;
                _boxStart = e.Location;
                _boxEnd = e.Location;
                Cursor = Cursors.Cross;
                return;
            }
            _panning = true;
            _panStart = e.Location;
            _panStartCenter = _center;
        }
        else if (e.Button == MouseButtons.Right && _hover >= 0)
        {
            var o = Objects[_hover];
            var cm = new ContextMenuStrip { Renderer = UiTheme.MenuRenderer, ForeColor = UiTheme.Text };
            cm.Items.Add(L10n.T("canvas.copyCm", "Position kopieren (cm)"), null, (s, ev) => Clipboard.SetText($"{o.X:0},{o.Y:0},{o.Z:0}"));
            cm.Items.Add(L10n.T("canvas.copyM", "Position kopieren (m)"), null, (s, ev) => Clipboard.SetText($"{o.X / 100:0.##},{o.Y / 100:0.##},{o.Z / 100:0.##}"));
            cm.Items.Add("-");
            cm.Items.Add(L10n.T("canvas.modeMove", "Modus: Bewegen (M)"), null, (s, ev) => { Mode = EditMode.Move; Invalidate(); });
            cm.Items.Add(L10n.T("canvas.modeRotate", "Modus: Drehen (R)"), null, (s, ev) => { Mode = EditMode.Rotate; Invalidate(); });
            cm.Items.Add(L10n.T("canvas.modeScale", "Modus: Skalieren (S)"), null, (s, ev) => { Mode = EditMode.Scale; Invalidate(); });
            cm.Items.Add("-");
            cm.Items.Add(string.Format(L10n.T("canvas.selectHouse", "Hausgruppe auswählen ({0:0} m um Objekt)"), HouseSelectRadiusCm / 100),
                null, (s, ev) => SelectHouseGroup(_hover));
            if (_multi.Count > 0)
            {
                cm.Items.Add(L10n.T("canvas.zoomSelection", "Auf Auswahl zoomen"), null, (s, ev) => ZoomToSelection());
                cm.Items.Add(L10n.T("canvas.clearSelection", "Auswahl aufheben (Esc)"), null, (s, ev) => ClearSelection());
            }
            cm.Items.Add("-");
            cm.Items.Add(Selection.Count > 1
                ? string.Format(L10n.T("canvas.deleteSelection", "Auswahl löschen ({0}, Entf)"), Selection.Count)
                : L10n.T("canvas.deleteObject", "Objekt löschen (Entf)"),
                null, (s, ev) => DeleteSelection());
            var targetIndices = Selection.Contains(_hover) ? Selection.ToList() : new List<int> { _hover };
            cm.Items.Add("-");
            cm.Items.Add(L10n.T("canvas.duplicate", "Duplizieren"), null, (s, ev) => DuplicateRequested?.Invoke(targetIndices));
            cm.Items.Add(L10n.T("canvas.removeFromModel", "Aus Modell entfernen"), null, (s, ev) => RemoveRequested?.Invoke(targetIndices));
            cm.Show(this, e.Location);
        }
    }

    private static RectangleF BoxRect(Point a, Point b)
    {
        var x = MathF.Min(a.X, b.X);
        var y = MathF.Min(a.Y, b.Y);
        return new RectangleF(x, y, MathF.Abs(a.X - b.X), MathF.Abs(a.Y - b.Y));
    }

    /// <summary>Nearest object within pick radius (screen px), or -1.</summary>
    private int PickObject(Point p)
    {
        int best = -1;
        float bd = 14 * 14;
        // Narrow the scan to the pick rect via the spatial index (same cell grid as paint).
        IEnumerable<int> candidates;
        if (_spatialIndex is not null)
        {
            var w = ScreenToWorld(p.X, p.Y);
            var r = 14f / MathF.Max(_zoom, 1e-6f);
            candidates = _spatialIndex.Query(w.X - r, w.X + r, w.Y - r, w.Y + r);
        }
        else
        {
            candidates = Enumerable.Range(0, Objects.Count);
        }
        foreach (var i in candidates)
        {
            if (i < 0 || i >= Objects.Count) continue;
            var o = Objects[i];
            if (!o.HasTransform) continue;
            var pos = PosOf(i);
            var s = WorldToScreen(pos.X, pos.Y);
            float d = (s.X - p.X) * (s.X - p.X) + (s.Y - p.Y) * (s.Y - p.Y);
            if (d < bd) { bd = d; best = i; }
        }
        return best;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left)
        {
            if (_dragging)
            {
                _dragging = false;
                Cursor = Cursors.Cross;
                if (_dragMoved)
                {
                    var o = Objects[_dragIndex];
                    if (Mode == EditMode.Move && (_dragMembers.Count > 1 || _dragLinks.Count > 0))
                    {
                        // group drag: fire one combined event so MainForm pushes a single undo entry;
                        // includes owner-linked function actors (outpost/homesite interactables)
                        var moves = new List<(int Idx, float OldX, float OldY)>(_dragMembers.Count + _dragLinks.Count);
                        for (var k = 0; k < _dragMembers.Count; k++)
                            moves.Add((_dragMembers[k], _dragMemberSnap[k].OldX, _dragMemberSnap[k].OldY));
                        for (var k = 0; k < _dragLinks.Count; k++)
                            moves.Add((_dragLinkSnap[k].Idx, _dragLinkSnap[k].OldX, _dragLinkSnap[k].OldY));
                        ObjectsMovedTogether?.Invoke(moves);
                    }
                    else if (Mode == EditMode.Move)
                        ObjectMoved?.Invoke(_dragIndex, _dragOldX, _dragOldY);
                    else if (Mode == EditMode.Rotate)
                        ObjectRotated?.Invoke(_dragIndex, _dragOldQX, _dragOldQY, _dragOldQZ, _dragOldQW);
                    else if (Mode == EditMode.Scale)
                        ObjectScaled?.Invoke(_dragIndex, _dragOldSX, _dragOldSY, _dragOldSZ);
                }
                else
                {
                    // click without move on a grabbed object = select it (single)
                    _selected = _dragIndex;
                    _multi.Clear();
                    SelectionChanged?.Invoke(_dragIndex);
                    Invalidate();
                }
                _dragMembers.Clear();
                _dragMemberSnap.Clear();
                _dragLinks.Clear();
                _dragLinkSnap.Clear();
                return;
            }
            if (_boxSelecting)
            {
                _boxSelecting = false;
                Cursor = Cursors.Cross;
                var r = BoxRect(_boxStart, e.Location);
                if (r.Width < 5 && r.Height < 5)
                {
                    // tiny box = plain click
                    var best = PickObject(e.Location);
                    if ((ModifierKeys & Keys.Control) != 0 && best >= 0) ToggleSelected(best);
                    else { _selected = best; _multi.Clear(); SelectionChanged?.Invoke(best); }
                    Invalidate();
                    return;
                }
                if (!_boxAdditive) _multi.Clear();
                var count = 0;
                for (int i = 0; i < Objects.Count; i++)
                {
                    var o = Objects[i];
                    if (!o.HasTransform) continue;
                    var pos = PosOf(i);
                    var s = WorldToScreen(pos.X, pos.Y);
                    if (r.Contains(s)) { _multi.Add(i); count++; }
                }
                _selected = _multi.Count > 0 ? _multi.Min() : _selected;
                // drop primary duplicate
                _multi.Remove(_selected);
                SelectionChanged?.Invoke(_selected);
                _tip.SetToolTip(this, $"selected {count} object(s) by box");
                Invalidate();
                return;
            }
            if (_bgPanning)
            {
                _bgPanning = false;
                Cursor = Cursors.Cross;
                var region = MapRegion ?? MapRegions.TrumbullValley;
                var asset = BgMaps.AssetFor(region, MapPath);
                var cur = BgCalib.Get(region.Key, asset);
                double newOx = cur.OX + BgNudgeX;
                double newOy = cur.OY + BgNudgeY;
                BgCalib.SetOverride(region.Key, cur.SX, cur.SY, newOx, newOy, asset);
                BgMaps.ClearCache();
                BgNudgeX = 0; BgNudgeY = 0;
                _tip.SetToolTip(this, string.Format(L10n.T("canvas.bgAppliedTip", "Hintergrund übernommen: ox={0} oy={1} cm"), newOx, newOy));
                System.Windows.Forms.MessageBox.Show(
                    string.Format(L10n.T("canvas.bgAppliedBody", "Hintergrund übernommen:\nox = {0}\noy = {1} cm"), newOx, newOy),
                    L10n.T("canvas.fineTune", "Feinjustierung"),
                    System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Information);
                Invalidate();
                return;
            }
            _panning = false;
            if (Math.Abs(e.X - _panStart.X) < 3 && Math.Abs(e.Y - _panStart.Y) < 3)
            {
                int best = PickObject(e.Location);
                if ((ModifierKeys & Keys.Control) != 0 && EditingEnabled && best >= 0)
                    ToggleSelected(best);
                else if (best < 0)
                {
                    // site-box click: select all objects of that site (then drag as group)
                    int site = SiteHitTest(e.Location);
                    if (site >= 0)
                    {
                        int count = SelectSiteObjects(site);
                        var s = Sites[site];
                        var tag = s.Tags != null && s.Tags.Contains("Outpostable") ? " (outpostable)" : "";
                        _tip.SetToolTip(this, $"Site {s.SiteType}{tag} — {count} Objekt(e) ausgewählt; GUID {s.Guid[..Math.Min(8, s.Guid.Length)]}…");
                        _selectedSite = site;
                        SelectionChanged?.Invoke(_selected);
                    }
                    else
                    {
                        _selected = -1;
                        _selectedSite = -1;
                        _multi.Clear();
                        SelectionChanged?.Invoke(-1);
                    }
                }
                else
                {
                    _selected = best;
                    _selectedSite = -1;
                    _multi.Clear();
                    SelectionChanged?.Invoke(best);
                }
                Invalidate();
            }
        }
        else if (e.Button == MouseButtons.Right)
        {
            // world position inject (MainForm opens an Inject dialog) only on empty map background;
            // when an object is under the cursor the object/house context menu wins instead
            if (_hover < 0 && PickObject(e.Location) < 0)
            {
                var w = ScreenToWorld(e.X, e.Y);
                // canvas space is tile-local for tiled maps; the inject dialog expects save/world coords
                WorldRightClicked?.Invoke(new PointF(w.X + MapWorldOffsetX, w.Y + MapWorldOffsetY));
            }
        }
    }

    /// <summary>Fired on right-click with the world position (UE cm) under the cursor.</summary>
    public event Action<PointF>? WorldRightClicked;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);

        // live cursor position for the status info row (world/save coordinates)
        var cw = ScreenToWorld(e.X, e.Y);
        float cwx = cw.X + MapWorldOffsetX, cwy = cw.Y + MapWorldOffsetY;
        if (_lastCursorWorld is not { } last || MathF.Abs(last.X - cwx) > 1f || MathF.Abs(last.Y - cwy) > 1f)
        {
            _lastCursorWorld = new PointF(cwx, cwy);
            CursorWorldChanged?.Invoke(_lastCursorWorld);
        }

        if (_dragging)
        {
            var w = ScreenToWorld(e.X, e.Y);
            var o = Objects[_dragIndex];

            if (Mode == EditMode.Move)
            {
                var nx = Snap(w.X + _dragGrabOffset.X);
                var ny = Snap(w.Y + _dragGrabOffset.Y);
                if (MathF.Abs(nx - o.X) > 0.01f || MathF.Abs(ny - o.Y) > 0.01f)
                {
                    float ddx = nx - _dragOldX, ddy = ny - _dragOldY;
                    o.X = nx;
                    o.Y = ny;
                    _dragMoved = true;
                    // move the whole group by the same (snapped) delta
                    if (_dragMembers.Count > 1)
                    {
                        for (var k = 1; k < _dragMembers.Count; k++)
                        {
                            var mo = Objects[_dragMembers[k]];
                            mo.X = _dragMemberSnap[k].OldX + ddx;
                            mo.Y = _dragMemberSnap[k].OldY + ddy;
                        }
                    }
                    // owner-linked function actors (outpost/homesite interactables) follow the same delta
                    if (_dragLinks.Count > 0)
                    {
                        for (var k = 0; k < _dragLinks.Count; k++)
                        {
                            var lo = Objects[_dragLinks[k]];
                            lo.X = _dragLinkSnap[k].OldX + ddx;
                            lo.Y = _dragLinkSnap[k].OldY + ddy;
                        }
                    }
                    _tip.SetToolTip(this, Describe(o) + (_dragMembers.Count > 1 ? $"  [{_dragMembers.Count} objects]" : "")
                        + (_dragLinks.Count > 0 ? $"  (+{_dragLinks.Count} function actor(s))" : "")
                        + "\n(release to drop, Ctrl+Z to undo)");
                }
            }
            else if (Mode == EditMode.Rotate)
            {
                float dx = e.X - _dragStartScreen.X;
                float dy = e.Y - _dragStartScreen.Y;
                float sensitivity = 0.005f; // rad per pixel
                float newYaw = _dragStartYaw + dx * sensitivity - dy * sensitivity;
                var q = QuatFromYaw(newYaw);
                if (MathF.Abs(q.X - o.QX) > 0.0001f || MathF.Abs(q.Y - o.QY) > 0.0001f ||
                    MathF.Abs(q.Z - o.QZ) > 0.0001f || MathF.Abs(q.W - o.QW) > 0.0001f)
                {
                    o.QX = q.X; o.QY = q.Y; o.QZ = q.Z; o.QW = q.W;
                    _dragMoved = true;
                    _tip.SetToolTip(this, Describe(o) + $"\nyaw={newYaw * 180f / MathF.PI:0.#}°  (release to drop, Ctrl+Z to undo)");
                }
            }
            else if (Mode == EditMode.Scale)
            {
                var dp = PosOf(_dragIndex);
                var selPos = WorldToScreen(dp.X, dp.Y);
                float curDist = (float)MathF.Sqrt((e.X - selPos.X) * (e.X - selPos.X) + (e.Y - selPos.Y) * (e.Y - selPos.Y));
                float factor = curDist / MathF.Max(_dragStartDist, 1f);
                float nsx = _dragOldSX * factor;
                float nsy = _dragOldSY * factor;
                float nsz = _dragOldSZ * factor;
                if (MathF.Abs(nsx - o.SX) > 0.001f || MathF.Abs(nsy - o.SY) > 0.001f || MathF.Abs(nsz - o.SZ) > 0.001f)
                {
                    o.SX = nsx; o.SY = nsy; o.SZ = nsz;
                    _dragMoved = true;
                    _tip.SetToolTip(this, Describe(o) + $"\nscale={o.SX:0.##}  (release to drop, Ctrl+Z to undo)");
                }
            }
            Invalidate();
            return;
        }
        if (_bgPanning)
        {
            BgNudgeX = _bgNudgeStartX + (e.X - _panStart.X) / _zoom;
            // screen Y grows downward while world Y grows upward: dragging down must
            // decrease the world offset so the background follows the mouse.
            BgNudgeY = _bgNudgeStartY - (e.Y - _panStart.Y) / _zoom;
            _tip.SetToolTip(this, string.Format(L10n.T("canvas.bgNudgeTip", "Hintergrund-Verschiebung: X={0} Y={1} cm  (loslassen = übernehmen)"), BgNudgeX, BgNudgeY));
            Invalidate();
            return;
        }
        if (_boxSelecting)
        {
            _boxEnd = e.Location;
            _tip.SetToolTip(this, "release to select all objects in the box" + (_boxAdditive ? " (adding to selection)" : ""));
            Invalidate();
            return;
        }
        if (_panning)
        {
            float dx = (_panStart.X - e.X) / _zoom;
            float dy = (e.Y - _panStart.Y) / _zoom;
            _center = new PointF(_panStartCenter.X + dx, _panStartCenter.Y + dy);
            _hover = -1;
            _tip.SetToolTip(this, "");
            Invalidate();
            return;
        }
        int hover = PickObject(e.Location);
        if (EditingEnabled)
            Cursor = hover >= 0 ? Cursors.SizeAll : Cursors.Cross;
        if (hover != _hover)
        {
            _hover = hover;
            _tip.SetToolTip(this, hover >= 0 ? Describe(Objects[hover]) : "");
        }
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_lastCursorWorld != null)
        {
            _lastCursorWorld = null;
            CursorWorldChanged?.Invoke(null);
        }
    }

    private static string Describe(MapObject o) =>
        $"{o.Name}\n{o.ClassName}\n{o.X / 100:0.#}, {o.Y / 100:0.#} m  (Z {o.Z / 100:0.#} m)";

    /// <summary>Extract yaw (Z-rotation) from a quaternion.</summary>
    private static float YawFromQuat(float x, float y, float z, float w)
        => MapTransformService.YawFromQuat(x, y, z, w);

    /// <summary>Create a quaternion from a pure yaw angle (Z-rotation).</summary>
    private static FQuat QuatFromYaw(float yaw)
        => MapTransformService.QuatFromYaw(yaw);
}

