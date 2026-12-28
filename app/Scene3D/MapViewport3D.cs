using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using CUE4Parse.FileProvider;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using GLControl = OpenTK.GLControl.GLControl;
using GlSettings = OpenTK.GLControl.GLControlSettings;

namespace SoD2MapViewer;

/// <summary>
/// Read-only 3D preview of the shared MapModel. It shares selection and state with the
/// 2D editor through MapEditController and loads static meshes asynchronously.
/// </summary>
public sealed class MapViewport3D : GLControl
{
    private readonly MapEditController _controller;
    private readonly SceneCamera _camera = new();
    private readonly OpenTkSceneRenderer _renderer = new();
    private readonly MeshAssetService _assetService = new();
    private readonly List<RenderMarker> _fallbackMarkers = new();
    private readonly List<RenderMarker> _selectedMarkers = new();
    private RenderMarker? _playerMarker;
    private readonly List<MeshRenderInstance> _instances = new();
    private readonly List<(MapObject Object, Vector3 Position)> _pickPoints = new();
    private readonly Dictionary<int, MapObject> _pickIdOwners = new();
    private float _gridY;
    private int _nextPickId;
    private readonly HashSet<string> _requestedAssets = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<MapObject> _sceneRequested = new(ReferenceEqualityComparer.Instance);
    // A region composite has tens of thousands of objects; a rebuild scans all of them.
    // Event-driven rebuilds are therefore coalesced: the low-priority timer only fires
    // when the message queue is empty, i.e. after the ready-callback backlog drained.
    private readonly System.Windows.Forms.Timer _rebuildTimer = new() { Interval = 250 };
    private bool _assetStatusPending;
    // Assets requested but not yet uploaded. A region can own thousands of unique mesh
    // paths; requesting all of them at once floods the UI message queue with ready
    // callbacks and starves input (the app stops responding). Requests are issued in
    // waves: the next rebuild tops the window up as ready callbacks drain it.
    private readonly HashSet<string> _pendingAssets = new(StringComparer.OrdinalIgnoreCase);
    private const int MaxInFlightAssets = 64;
    // Paths from expanded scene nodes are queued here and drained with the same window.
    private readonly Queue<string> _deferredAssetRequests = new();
    // Region mode would otherwise draw a fallback cube for every not-yet-loaded mesh.
    private const int MaxFallbackMarkers = 2000;
    private readonly Dictionary<MapObject, RenderSceneAsset> _sceneAssets = new(ReferenceEqualityComparer.Instance);
    private IReadOnlyDictionary<string, MapObject> _ownerLookup = new Dictionary<string, MapObject>(StringComparer.Ordinal);
    private MapModel? _ownerLookupModel;
    private IReadOnlyList<MapObject>? _ownerLookupVisible;
    private int _loadedAssetCount;
    private SceneBuildMode _sceneMode = SceneBuildMode.VisibleOnly;
    private SceneBuildPlan? _lastPlan;
    private SceneExpansionPlan? _lastExpansion;

    public SceneBuildMode SceneMode => _sceneMode;

    public event Action<string>? StatusChanged;

    private bool _glReady;
    private bool _glFailureReported;
    private bool _leftDown;
    private bool _rightDown;
    private bool _middleDown;
    private bool _panWithLeft;
    private bool _moved;
    private Point _last;
    private MapEditController.TransformSession? _transformSession;
    private GizmoAxis _gizmoAxis;
    private Point _transformStart;
    private readonly List<MapObject> _transformObjects = new();
    private readonly Dictionary<MapObject, (float X, float Y, float Z)> _transformStartPositions = new(ReferenceEqualityComparer.Instance);
    private float _transformStartYaw;
    private (float X, float Y, float Z) _transformStartScale;

    public MapViewport3D(MapEditController controller)
        : base(new GlSettings
        {
            API = ContextAPI.OpenGL,
            APIVersion = new Version(3, 3, 0, 0),
            Profile = ContextProfile.Core,
            Flags = ContextFlags.Default,
            IsEventDriven = true,
        })
    {
        _controller = controller;
        Dock = DockStyle.Fill;
        BackColor = Color.FromArgb(16, 16, 24);
        Cursor = Cursors.SizeAll;

        _controller.SelectionChanged += OnControllerState;
        _controller.StateChanged += OnControllerState;
        _assetService.AssetReady += OnAssetReady;
        _assetService.SceneReady += OnSceneReady;
        _assetService.AssetFailed += OnAssetFailed;
        _assetService.CacheReset += OnAssetCacheReset;
        _renderer.AssetEvicted += OnAssetEvicted;
        _rebuildTimer.Tick += (_, _) =>
        {
            _rebuildTimer.Stop();
            if (IsDisposed) return;
            RebuildScene();
            if (!_assetStatusPending) return;
            _assetStatusPending = false;
            StatusChanged?.Invoke($"3D assets loaded: {_loadedAssetCount}; mesh instances={_instances.Count}; fallback={_fallbackMarkers.Count}");
        };
    }

    public void ResetForMap(DefaultFileProvider provider)
    {
        _assetService.SetProvider(provider);
        _assetService.Reset();
        _requestedAssets.Clear();
        _pendingAssets.Clear();
        _deferredAssetRequests.Clear();
        _sceneRequested.Clear();
        _sceneAssets.Clear();
        _loadedAssetCount = 0;
        RebuildScene();
    }

    public void SetSceneMode(SceneBuildMode mode)
    {
        if (_sceneMode == mode) return;
        _sceneMode = mode;
        RebuildScene();
        if (mode == SceneBuildMode.WholeMap)
            FitAll();
        if (_lastPlan is not null)
        {
            var s = _lastPlan.Stats;
            var pending = s.Total - s.SkippedNoTransform - s.SkippedNonVisual - s.SkippedNoMesh - s.SkippedRejected - s.MeshInstances;
            if (mode == SceneBuildMode.WholeMap)
            {
                var sceneNodes = _lastExpansion?.Instances.Count ?? 0;
                StatusChanged?.Invoke($"3D whole map: {s.MeshInstances} mesh object(s), {pending} pending, {sceneNodes} scene node(s); bodyless actors stay in 2D.");
            }
            else
                StatusChanged?.Invoke($"3D visible only: {s.MeshInstances} mesh object(s), {pending} pending.");
        }
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        try
        {
            MakeCurrent();
            _renderer.Initialize();
            _glReady = true;
            foreach (var key in _requestedAssets)
                if (_assetService.TryGetCached(key, out var asset))
                    _renderer.UploadAsset(asset);
            foreach (var owner in _sceneRequested)
                if (_assetService.TryGetCachedScene(owner, out var scene))
                    ApplySceneAsset(scene);
            RebuildScene();
        }
        catch (Exception ex)
        {
            _glReady = false;
            StatusChanged?.Invoke($"3D initialization failed: {ex.Message}");
        }
        Invalidate();
    }

    public void FitAll()
    {
        var points = new List<Vector3>();
        void AddBounds(Vector3 min, Vector3 max)
        {
            for (var i = 0; i < 8; i++)
                points.Add(new Vector3(
                    (i & 1) == 0 ? min.X : max.X,
                    (i & 2) == 0 ? min.Y : max.Y,
                    (i & 4) == 0 ? min.Z : max.Z));
        }
        foreach (var instance in _instances)
            if (_renderer.TryGetWorldBounds(instance.AssetKey, instance.Model, out var min, out var max))
                AddBounds(min, max);
        if (points.Count == 0) points.AddRange(_pickPoints.Select(p => p.Position));
        if (points.Count > 0) _camera.Fit(points);
        Invalidate();
    }

    public void FitSelection()
    {
        var points = new List<Vector3>();
        void AddBounds(Vector3 min, Vector3 max)
        {
            for (var i = 0; i < 8; i++)
                points.Add(new Vector3(
                    (i & 1) == 0 ? min.X : max.X,
                    (i & 2) == 0 ? min.Y : max.Y,
                    (i & 4) == 0 ? min.Z : max.Z));
        }
        foreach (var o in _controller.Selection)
        {
            if (!o.HasTransform || !o.HasFiniteTransform || o.Deleted) continue;
            if (string.IsNullOrWhiteSpace(o.MeshPath)) continue;
            var actorModel = BuildModel(DisplayOf(o));
            if (_renderer.TryGetWorldBounds(o.MeshPath, actorModel, out var meshMin, out var meshMax))
                AddBounds(meshMin, meshMax);
        }
        // A non-empty selection without fit points (e.g. right after deleting the
        // selected objects) must not zoom out to the whole map.
        if (points.Count == 0) return;
        _camera.Fit(points);
        Invalidate();
    }

    public void FocusNearestMesh()
    {
        if (_instances.Count == 0)
        {
            FitAll();
            return;
        }
        var best = _instances
            .OrderBy(i => Vector3.DistanceSquared(
                new Vector3(i.Model.M41, i.Model.M42, i.Model.M43), _camera.Target))
            .First();
        if (!_renderer.TryGetWorldBounds(best.AssetKey, best.Model, out var min, out var max))
        {
            FitAll();
            return;
        }
        var center = (min + max) * 0.5f;
        var extent = (max - min).Length;
        _camera.SetView(center, Math.Clamp(extent * 2.5f, 5f, 150f));
        StatusChanged?.Invoke($"3D focus: {best.AssetKey} ({_camera.Distance:0.#} m)");
        Invalidate();
    }

    public void RefreshScene() => RebuildScene();

    public void SetPlayerMarker(Player3DMarker? marker)
    {
        _playerMarker = marker is null
            ? null
            : new RenderMarker(new Vector3(marker.RenderX, marker.RenderY, marker.RenderZ),
                ToVector(Color.FromArgb(0, 255, 180)), marker.Size);
        Invalidate();
    }

    public void ZoomBy(float delta)
    {
        _camera.Zoom(delta);
        StatusChanged?.Invoke($"3D zoom: {_camera.Distance:0.#} m");
        Invalidate();
    }

    public void CancelTransform()
    {
        _transformSession?.Cancel();
        ResetTransformGesture();
        Invalidate();
    }

    public void MoveCamera(CameraMoveDelta delta)
    {
        _camera.MoveTarget(delta.Right, delta.Up, delta.Forward);
        Invalidate();
    }

    public void NudgeSelection(NudgeDelta delta)
    {
        if (!_controller.EditingEnabled || _controller.Selection.Count == 0) return;
        var primary = _controller.Selection[0];
        var targets = new List<MapObject> { primary };
        var ownerNames = new HashSet<string>(_controller.Selection.Select(o => o.Name), StringComparer.Ordinal);
        foreach (var o in _controller.Visible)
            if (!o.Deleted && !targets.Contains(o) && ownerNames.Contains(o.Owner))
                targets.Add(o);

        var session = _controller.BeginTransform(targets);
        if (session is null) return;
        session.Preview(o => { o.X += delta.X; o.Y += delta.Y; o.Z += delta.Z; });
        var detail = $"{primary.Name}  nudge {delta.X / 100f:0.##},{delta.Y / 100f:0.##},{delta.Z / 100f:0.##} m";
        var result = session.Commit("move", detail);
        if (result != null) StatusChanged?.Invoke($"{result.Kind}: {result.Detail}");
        Invalidate();
    }

    /// <summary>Diagnostics/read-only capture of the current GL back buffer.</summary>
    public void SaveFramebuffer(string path)
    {
        if (!_glReady) return;
        MakeCurrent();
        _renderer.Render(_camera, _fallbackMarkers, _selectedMarkers,
            _playerMarker is { } pm ? new[] { pm } : Array.Empty<RenderMarker>(),
            _instances,
            _camera.Target, _gridY, GetGizmoOrigin(), GetGizmoMode(), ClientSize.Width, ClientSize.Height);
        var width = Math.Max(1, ClientSize.Width);
        var height = Math.Max(1, ClientSize.Height);
        var pixels = new byte[width * height * 4];
        GL.ReadPixels(0, 0, width, height, OpenTK.Graphics.OpenGL4.PixelFormat.Rgba,
            OpenTK.Graphics.OpenGL4.PixelType.UnsignedByte, pixels);
        using var bitmap = new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var rect = new Rectangle(0, 0, width, height);
        var data = bitmap.LockBits(rect, ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            var row = new byte[width * 4];
            for (var y = 0; y < height; y++)
            {
                var src = (height - 1 - y) * width * 4;
                for (var x = 0; x < width; x++)
                {
                    var s = src + x * 4;
                    var d = x * 4;
                    row[d + 0] = pixels[s + 2];
                    row[d + 1] = pixels[s + 1];
                    row[d + 2] = pixels[s + 0];
                    row[d + 3] = pixels[s + 3];
                }
                Marshal.Copy(row, 0, data.Scan0 + y * data.Stride, row.Length);
            }
        }
        finally { bitmap.UnlockBits(data); }
        bitmap.Save(path, ImageFormat.Png);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        BringNativeWindowToFront();
        if (!_glReady) TryRecover();
        Invalidate();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible) BringNativeWindowToFront();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        BringNativeWindowToFront();
        if (!_glReady) return;
        try
        {
            MakeCurrent();
            _renderer.Render(_camera, _fallbackMarkers, _selectedMarkers,
                _playerMarker is { } pm ? new[] { pm } : Array.Empty<RenderMarker>(),
                _instances,
                _camera.Target, _gridY, GetGizmoOrigin(), GetGizmoMode(), ClientSize.Width, ClientSize.Height);
            SwapBuffers();
        }
        catch (Exception ex)
        {
            ReportGlFailure(ex);
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (!_glReady) TryRecover();
        _last = e.Location;
        _moved = false;
        if (e.Button == MouseButtons.Middle || (e.Button == MouseButtons.Left && (ModifierKeys & Keys.Shift) != 0))
        {
            _middleDown = e.Button == MouseButtons.Middle;
            _panWithLeft = e.Button == MouseButtons.Left;
            Cursor = Cursors.SizeAll;
            Capture = true;
            return;
        }
        if (e.Button == MouseButtons.Left && TryBeginTransform(e.Location))
        {
            Capture = true;
            return;
        }
        if (e.Button == MouseButtons.Left) _leftDown = true;
        else if (e.Button == MouseButtons.Right) _rightDown = true;
        Capture = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var dx = e.X - _last.X;
        var dy = e.Y - _last.Y;
        _last = e.Location;
        if (_transformSession is not null)
        {
            var totalX = e.X - _transformStart.X;
            var totalY = e.Y - _transformStart.Y;
            if (MathF.Abs(totalX) > 2f || MathF.Abs(totalY) > 2f) _moved = true;
            if (_moved) ApplyTransformPreview(totalX, totalY);
            Invalidate();
            return;
        }
        if (_middleDown || _panWithLeft)
        {
            _camera.Pan(dx, dy, Height);
            Invalidate();
            return;
        }
        if (_leftDown || _rightDown)
        {
            if (MathF.Abs(dx) > 1f || MathF.Abs(dy) > 1f) _moved = true;
            if (_leftDown && _moved) _camera.Orbit(dx, dy);
            else if (_rightDown) _camera.Pan(dx, dy, Height);
            Invalidate();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        Capture = false;
        if (_transformSession is not null && e.Button == MouseButtons.Left)
        {
            var session = _transformSession;
            if (_moved)
            {
                var result = session.Commit(TransformKind(), TransformDetail());
                if (result is not null) StatusChanged?.Invoke($"{result.Kind}: {result.Detail}");
            }
            else session.Cancel();
            ResetTransformGesture();
            return;
        }
        if (e.Button == MouseButtons.Left && _leftDown && !_moved)
        {
            var hit = Pick(e.Location);
            if (hit is not null)
            {
                if (ScenePickGuard.CanSelect(hit, _sceneMode, _controller.Visible))
                    _controller.SetSelection(new[] { hit }, hit);
                else
                    StatusChanged?.Invoke("3D pick: object is outside the 2D filter; selection unchanged.");
            }
            else _controller.ClearSelection();
        }
        if (e.Button == MouseButtons.Right && _rightDown && !_moved)
        {
            var hit = Pick(e.Location);
            if (hit is not null && ScenePickGuard.CanSelect(hit, _sceneMode, _controller.Visible))
            {
                _controller.SetSelection(new[] { hit }, hit);
                ShowObjectContextMenu(hit, e.Location);
            }
        }
        _leftDown = false;
        _rightDown = false;
        _middleDown = false;
        _panWithLeft = false;
        Cursor = Cursors.SizeAll;
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        ZoomBy(e.Delta);
    }

    protected override void OnDoubleClick(EventArgs e)
    {
        base.OnDoubleClick(e);
        FitAll();
    }

    public void TryRecover()
    {
        if (IsDisposed || !HasValidContext) return;
        try
        {
            MakeCurrent();
            _renderer.Dispose();
            _renderer.Initialize();
            _glReady = true;
            _glFailureReported = false;
            foreach (var key in _requestedAssets)
                if (_assetService.TryGetCached(key, out var asset))
                    _renderer.UploadAsset(asset);
            foreach (var owner in _sceneRequested)
            {
                if (!_assetService.TryGetCachedScene(owner, out var scene)) continue;
                foreach (var generated in scene.GeneratedMeshes) _renderer.UploadAsset(generated);
            }
            RebuildScene();
            StatusChanged?.Invoke("3D context recovered.");
        }
        catch (Exception ex)
        {
            ReportGlFailure(ex);
        }
    }

    private void ReportGlFailure(Exception ex)
    {
        _glReady = false;
        if (_glFailureReported) return;
        _glFailureReported = true;
        StatusChanged?.Invoke($"3D rendering paused: {ex.Message}. Resize or click the viewport to retry.");
    }

    private GizmoMode GetGizmoMode() => !_controller.EditingEnabled ? GizmoMode.None : _controller.Mode switch
    {
        MapEditMode.Move => GizmoMode.Move,
        MapEditMode.Rotate => GizmoMode.Rotate,
        MapEditMode.Scale => GizmoMode.Scale,
        _ => GizmoMode.None,
    };

    private Vector3 GetGizmoOrigin() =>
        _controller.Selection.FirstOrDefault() is { } o ? ToRender(o) : Vector3.Zero;

    private bool TryBeginTransform(Point screen)
    {
        var mode = GetGizmoMode();
        var primary = _controller.Selection.FirstOrDefault();
        if (mode == GizmoMode.None || primary is null) return false;
        var aspect = Math.Max(1, ClientSize.Width) / (float)Math.Max(1, ClientSize.Height);
        var vp = _camera.ViewProjection(aspect);
        var axis = TransformGizmo.Pick(screen, ToRender(primary), vp, ClientSize.Width, ClientSize.Height, mode);
        if (axis == GizmoAxis.None) return false;

        _gizmoAxis = axis;
        _transformStart = screen;
        _moved = false;
        _transformObjects.Clear();
        _transformObjects.Add(primary);
        if (mode == GizmoMode.Move)
        {
            var ownerNames = new HashSet<string>(_controller.Selection.Select(o => o.Name), StringComparer.Ordinal);
            foreach (var o in _controller.Visible)
                if (!o.Deleted && !_transformObjects.Contains(o) && ownerNames.Contains(o.Owner))
                    _transformObjects.Add(o);
        }
        _transformStartPositions.Clear();
        foreach (var o in _transformObjects)
            _transformStartPositions[o] = (o.X, o.Y, o.Z);
        _transformStartYaw = MapTransformService.YawFromQuat(primary.QX, primary.QY, primary.QZ, primary.QW);
        _transformStartScale = (primary.SX, primary.SY, primary.SZ);
        _transformSession = _controller.BeginTransform(_transformObjects);
        return _transformSession is not null;
    }

    private void ApplyTransformPreview(int totalX, int totalY)
    {
        if (_transformSession is null || _transformObjects.Count == 0) return;
        var primary = _transformObjects[0];
        var mode = GetGizmoMode();
        if (mode == GizmoMode.Move && _gizmoAxis is GizmoAxis.X or GizmoAxis.Y or GizmoAxis.Z)
        {
            var origin = ToRender(primary);
            var end = origin + TransformGizmo.AxisVector(_gizmoAxis) * 4f;
            var aspect = Math.Max(1, ClientSize.Width) / (float)Math.Max(1, ClientSize.Height);
            var vp = _camera.ViewProjection(aspect);
            var a = SceneCamera.Project(origin, vp);
            var b = SceneCamera.Project(end, vp);
            if (MathF.Abs(a.W) < 1e-6f || MathF.Abs(b.W) < 1e-6f) return;
            var ax = (a.X / a.W + 1f) * 0.5f * ClientSize.Width;
            var ay = (1f - a.Y / a.W) * 0.5f * ClientSize.Height;
            var bx = (b.X / b.W + 1f) * 0.5f * ClientSize.Width;
            var by = (1f - b.Y / b.W) * 0.5f * ClientSize.Height;
            var sx = bx - ax;
            var sy = by - ay;
            var length = MathF.Sqrt(sx * sx + sy * sy);
            if (length < 1f) return;
            var amount = ((totalX * sx + totalY * sy) / length) * _camera.WorldPerPixel(Height) * 100f;
            var start = _transformStartPositions[primary];
            float dx = 0f, dy = 0f, dz = 0f;
            if (_gizmoAxis == GizmoAxis.X)
                dx = MapTransformService.Snap(start.X + amount, _controller.SnapCm) - start.X;
            else if (_gizmoAxis == GizmoAxis.Y)
                dz = MapTransformService.Snap(start.Z + amount, _controller.SnapCm) - start.Z;
            else
                dy = MapTransformService.Snap(start.Y - amount, _controller.SnapCm) - start.Y;
            _transformSession.Preview(o =>
            {
                var p = _transformStartPositions[o];
                o.X = p.X + dx;
                o.Y = p.Y + dy;
                o.Z = p.Z + dz;
            });
        }
        else if (mode == GizmoMode.Rotate)
        {
            var yaw = _transformStartYaw + (totalX - totalY) * 0.01f;
            var q = MapTransformService.QuatFromYaw(yaw);
            _transformSession.Preview(o => { o.QX = q.X; o.QY = q.Y; o.QZ = q.Z; o.QW = q.W; });
        }
        else if (mode == GizmoMode.Scale)
        {
            var factor = Math.Clamp(1f + (totalX - totalY) * 0.01f, 0.05f, 100f);
            _transformSession.Preview(o =>
            {
                o.SX = _transformStartScale.X * factor;
                o.SY = _transformStartScale.Y * factor;
                o.SZ = _transformStartScale.Z * factor;
            });
        }
    }

    private string TransformKind() => GetGizmoMode() switch
    {
        GizmoMode.Move => "move",
        GizmoMode.Rotate => "rotate",
        GizmoMode.Scale => "scale",
        _ => "transform",
    };

    private string TransformDetail()
    {
        if (_transformObjects.Count == 0) return "";
        var o = _transformObjects[0];
        if (GetGizmoMode() == GizmoMode.Move)
        {
            var p = _transformStartPositions[o];
            return $"{o.Name}  ({p.X / 100:0.##}, {p.Y / 100:0.##}, {p.Z / 100:0.##}) -> ({o.X / 100:0.##}, {o.Y / 100:0.##}, {o.Z / 100:0.##}) m";
        }
        if (GetGizmoMode() == GizmoMode.Rotate)
            return $"{o.Name}  yaw={MapTransformService.YawDegrees(o.QX, o.QY, o.QZ, o.QW):0.#}°";
        return $"{o.Name}  scale={o.SX:0.##}";
    }

    private void ResetTransformGesture()
    {
        _transformSession = null;
        _gizmoAxis = GizmoAxis.None;
        _transformObjects.Clear();
        _transformStartPositions.Clear();
        _moved = false;
    }

    private void OnControllerState(IReadOnlyList<MapObject> selection)
    {
        RebuildScene();
        if (Visible && selection.Count > 0)
            FitSelection();
    }

    private void OnControllerState() => RebuildScene();

    private void OnAssetReady(RenderMeshAsset asset)
    {
        if (IsDisposed || !IsHandleCreated || asset.Generation != _assetService.Generation) return;
        try
        {
            BeginInvoke((Action)(() =>
            {
                // The ready callback is the backlog itself: free the in-flight slot when it
                // runs so the next rebuild can top the request window up.
                _pendingAssets.Remove(asset.Key);
                if (IsDisposed || !_glReady || asset.Generation != _assetService.Generation) return;
                if (!asset.IsSolid)
                {
                    ScheduleRebuild();
                    return;
                }
                try
                {
                    MakeCurrent();
                    _renderer.UploadAsset(asset);
                    _loadedAssetCount++;
                    _assetStatusPending = true;
                    ScheduleRebuild();
                    Invalidate();
                }
                catch (Exception ex)
                {
                    AppLog.Warn($"MapViewport3D.OnAssetReady {asset.Key}", ex);
                    _renderer.RemoveAsset(asset.Key);
                    ScheduleRebuild();
                }
            }));
        }
        catch (InvalidOperationException) { }
    }

    private void OnSceneReady(RenderSceneAsset scene)
    {
        if (IsDisposed || !IsHandleCreated || scene.Generation != _assetService.Generation) return;
        try
        {
            BeginInvoke((Action)(() =>
            {
                if (IsDisposed || !_glReady || scene.Generation != _assetService.Generation) return;
                ApplySceneAsset(scene);
            }));
        }
        catch (InvalidOperationException) { }
    }

    private void ApplySceneAsset(RenderSceneAsset scene)
    {
        _sceneAssets[scene.Owner] = scene;
        // Generated meshes (landscape terrain) are uploaded directly and never go through
        // the static-mesh solid gate or the asset request path.
        var generatedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var generated in scene.GeneratedMeshes)
        {
            generatedKeys.Add(generated.Key);
            try { _renderer.UploadAsset(generated); }
            catch (Exception ex)
            {
                AppLog.Warn($"MapViewport3D.ApplySceneAsset {generated.Key}", ex);
                _renderer.RemoveAsset(generated.Key);
                StatusChanged?.Invoke($"3D generated mesh upload failed: {generated.Key}: {ex.Message}");
            }
        }
        foreach (var node in scene.Nodes)
        {
            // Requesting a generated mesh as a static mesh asset would only produce a
            // "not found" failure.
            if (generatedKeys.Contains(node.MeshPath)) continue;
            if (_requestedAssets.Contains(node.MeshPath)) continue;
            // Drained by the next rebuild within the in-flight window, so one expanded
            // scene cannot flood the message queue on its own.
            _deferredAssetRequests.Enqueue(node.MeshPath);
        }
        ScheduleRebuild();
        StatusChanged?.Invoke($"3D scene nodes loaded: {scene.Nodes.Length} ({scene.Owner.Name})");
    }

    // Evictions happen in bursts inside UploadAsset; a synchronous rebuild per evicted key
    // would nest O(scene) work inside the upload. Coalescing keeps that bounded.
    private void OnAssetEvicted(string key) => ScheduleRebuild();

    private void OnAssetCacheReset()
    {
        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            BeginInvoke((Action)(() =>
            {
                if (IsDisposed || !_glReady) return;
                try { MakeCurrent(); _renderer.ClearAssets(); }
                catch { }
            }));
        }
        catch (InvalidOperationException) { }
    }

    private void ShowObjectContextMenu(MapObject obj, Point screenLocation)
    {
        var menu = new ContextMenuStrip { Renderer = UiTheme.MenuRenderer };
        var edit = new ToolStripMenuItem(L10n.T("viewport3d.editPosition", "Position bearbeiten..."));
        edit.Click += (_, _) => BeginInvoke(new Action(() => EditObjectPosition(obj)));
        menu.Items.Add(edit);

        menu.Items.Add(new ToolStripSeparator());
        var selection = _controller.Selection;
        var deleteCount = selection.Contains(obj) ? selection.Count : 1;
        var deleteLabel = deleteCount > 1
            ? string.Format(L10n.T("viewport3d.deleteSelection", "Auswahl löschen ({0})"), deleteCount)
            : L10n.T("viewport3d.delete", "Objekt löschen");
        var delete = new ToolStripMenuItem(deleteLabel)
        {
            Enabled = _controller.EditingEnabled && !obj.Deleted,
        };
        delete.Click += (_, _) => BeginInvoke(new Action(() => DeletePickedObjects(obj)));
        menu.Items.Add(delete);

        menu.Closed += (_, _) => BeginInvoke(new Action(() => { if (!menu.IsDisposed) menu.Dispose(); }));
        menu.Show(this, screenLocation);
    }

    /// <summary>
    /// Marks the picked object (or the whole selection when it contains it) as deleted.
    /// The selection is cleared afterwards so the viewport does not auto-fit to the
    /// now-deleted objects (which used to zoom the camera out to the whole map).
    /// </summary>
    private void DeletePickedObjects(MapObject obj)
    {
        if (!_controller.EditingEnabled)
        {
            StatusChanged?.Invoke(L10n.T("viewport3d.editDisabled", "Bearbeitung ist deaktiviert (Bearbeiten-Checkbox)."));
            return;
        }
        if (obj.Deleted) return;
        var targets = _controller.Selection.Contains(obj)
            ? _controller.Selection.ToList()
            : new List<MapObject> { obj };
        var result = _controller.CommitDelete(targets);
        if (result.Count == 0) return;
        _controller.ClearSelection();
        StatusChanged?.Invoke(L10n.T("viewport3d.deleted", "Gelöscht: ") + result.Detail);
        Invalidate();
    }

    private void EditObjectPosition(MapObject obj)
    {
        if (!_controller.EditingEnabled)
        {
            StatusChanged?.Invoke(L10n.T("viewport3d.editDisabled", "Bearbeitung ist deaktiviert (Bearbeiten-Checkbox)."));
            return;
        }
        if (obj.Deleted) return;

        float oldX = obj.X, oldY = obj.Y, oldZ = obj.Z;
        using var form = new Form
        {
            Text = L10n.T("viewport3d.editPositionTitle", "3D-Position bearbeiten"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false,
            MaximizeBox = false,
            ShowInTaskbar = false,
            ClientSize = new Size(320, 190),
        };

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 5, Padding = new Padding(10) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        static TextBox AddRow(TableLayoutPanel tlp, string label, float value, int row)
        {
            tlp.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Padding = new Padding(0, 6, 0, 0) }, 0, row);
            var tb = new TextBox { Dock = DockStyle.Fill, Text = value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) };
            tlp.Controls.Add(tb, 1, row);
            return tb;
        }

        var tbX = AddRow(layout, "X (cm)", oldX, 0);
        var tbY = AddRow(layout, "Y (cm)", oldY, 1);
        var tbZ = AddRow(layout, "Z (cm)", oldZ, 2);

        var info = new Label
        {
            Text = obj.Name ?? obj.ClassName ?? "(object)",
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Dock = DockStyle.Fill,
            Padding = new Padding(0, 6, 0, 0),
        };
        layout.Controls.Add(info, 0, 3);
        layout.SetColumnSpan(info, 2);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, AutoSize = true };
        var btnCancel = new Button { Text = L10n.T("dialog.cancel", "Abbrechen"), DialogResult = DialogResult.Cancel, AutoSize = true };
        var btnOk = new Button { Text = L10n.T("dialog.ok", "OK"), DialogResult = DialogResult.OK, AutoSize = true };
        buttons.Controls.Add(btnCancel);
        buttons.Controls.Add(btnOk);
        layout.Controls.Add(buttons, 0, 4);
        layout.SetColumnSpan(buttons, 2);

        form.Controls.Add(layout);
        form.AcceptButton = btnOk;
        form.CancelButton = btnCancel;

        if (form.ShowDialog(this) != DialogResult.OK) return;

        if (!float.TryParse(tbX.Text.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var newX)
            || !float.TryParse(tbY.Text.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var newY)
            || !float.TryParse(tbZ.Text.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var newZ))
        {
            StatusChanged?.Invoke(L10n.T("viewport3d.invalidPosition", "Ungültige Position (Zahl erwartet)."));
            return;
        }
        if (!float.IsFinite(newX) || !float.IsFinite(newY) || !float.IsFinite(newZ))
        {
            StatusChanged?.Invoke(L10n.T("viewport3d.invalidPosition", "Ungültige Position (Zahl erwartet)."));
            return;
        }
        if (newX == oldX && newY == oldY && newZ == oldZ) return;

        var session = _controller.BeginTransform(new[] { obj });
        if (session is null) return;
        session.Preview(o => { o.X = newX; o.Y = newY; o.Z = newZ; });
        var detail = $"{obj.Name}  pos ({oldX:0.##},{oldY:0.##},{oldZ:0.##}) -> ({newX:0.##},{newY:0.##},{newZ:0.##}) cm";
        var result = session.Commit("move", detail);
        if (result != null)
        {
            _controller.SetSelection(new[] { obj }, obj);
            StatusChanged?.Invoke($"{result.Kind}: {result.Detail}");
            Invalidate();
        }
    }

    private MapObject? Pick(Point screen)
    {
        if (_glReady && _instances.Count > 0)
        {
            try
            {
                MakeCurrent();
                var id = _renderer.Pick(_camera, _instances, screen.X, screen.Y, ClientSize.Width, ClientSize.Height);
                if (id > 0 && _pickIdOwners.TryGetValue(id, out var owner)) return owner;
            }
            catch { }
        }
        if (_pickPoints.Count == 0) return null;
        var aspect = Math.Max(1, ClientSize.Width) / (float)Math.Max(1, ClientSize.Height);
        var vp = _camera.ViewProjection(aspect);
        var candidates = new List<ScenePickCandidate>(_pickPoints.Count);
        foreach (var point in _pickPoints)
        {
            var clip = SceneCamera.Project(point.Position, vp);
            if (clip.W <= 1e-6f) continue;
            var sx = (clip.X / clip.W + 1f) * 0.5f * ClientSize.Width;
            var sy = (1f - clip.Y / clip.W) * 0.5f * ClientSize.Height;
            candidates.Add(new ScenePickCandidate(point.Object, sx, sy, clip.W));
        }
        // Fallback candidates are object origins, not mesh surfaces: additionally cap the
        // world distance of the click ray at 3 m so distant origins (WholeMap fit) are not picked.
        return ScenePickResolver.PickBest(candidates, screen.X, screen.Y, 14f,
            Math.Max(1, ClientSize.Height), SceneCamera.TanHalfFov, 3f);
    }

    /// <summary>
    /// Coalesces event-driven rebuilds (asset/scene ready, GPU eviction) onto a
    /// low-priority timer. It fires only when the posted-message backlog drained, so a
    /// rebuild can never starve input; in region mode a rebuild per event would.
    /// </summary>
    private void ScheduleRebuild()
    {
        if (IsDisposed) return;
        if (!IsHandleCreated)
        {
            RebuildScene();
            return;
        }
        if (!_rebuildTimer.Enabled) _rebuildTimer.Start();
    }

    private void RebuildScene()
    {
        // A synchronous rebuild supersedes any pending timer rebuild.
        _rebuildTimer.Stop();
        _fallbackMarkers.Clear();
        _selectedMarkers.Clear();
        _instances.Clear();
        _pickPoints.Clear();
        _pickIdOwners.Clear();
        _nextPickId = 0;
        EnsureOwnerLookup();
        UpdateGrid();
        var policy = _sceneMode == SceneBuildMode.WholeMap
            ? new SceneBuildPolicy(false)
            : SceneBuildPolicy.Default;
        var plan = MeshVisibilityPlanner.Build(
            _sceneMode, _controller.Visible, _controller.Model, _controller.Selection,
            p => _assetService.TryGetCached(p, out var a) && !a.IsSolid ? MeshAssetState.Rejected
                : _renderer.HasAsset(p) ? MeshAssetState.Solid : MeshAssetState.Unknown,
            policy);
        _lastPlan = plan;
        // Retry node meshes of expanded scenes first; both paths share the in-flight window.
        while (_pendingAssets.Count < MaxInFlightAssets && _deferredAssetRequests.Count > 0)
            RequestAsset(_deferredAssetRequests.Dequeue());
        foreach (var c in plan.Candidates)
        {
            var o = c.Object;
            var display = DisplayOf(o);
            var position = ToRender(display);
            var marker = new RenderMarker(position,
                ToVector(c.Selected ? UiTheme.Accent : MapCanvas.GetPaletteColor(ClassCategory.From(o.ClassName))), 0.45f);
            _pickPoints.Add((o, position));
            if (c.Selected) _selectedMarkers.Add(marker);
            if (c.AssetState == MeshAssetState.Solid)
            {
                AddInstance(c.MeshPath, BuildModel(display), c.Selected, o);
                continue;
            }
            if (_pendingAssets.Count < MaxInFlightAssets)
                RequestAsset(c.MeshPath);
            if (plan.Policy.IncludeFallbackMarkers && _fallbackMarkers.Count < MaxFallbackMarkers)
                _fallbackMarkers.Add(marker);
        }

        // WholeMap expands from the full tile model. VisibleOnly normally expands from the
        // filtered visible list, but the object-list filter may hide a LandscapeProxy; landscape
        // must always be found, so the model's landscape owners are merged in (deduped).
        IReadOnlyList<MapObject> planSource;
        if (_sceneMode == SceneBuildMode.WholeMap)
        {
            planSource = (IReadOnlyList<MapObject>?)_controller.Model?.Objects ?? Array.Empty<MapObject>();
        }
        else
        {
            var visible = _controller.Visible;
            var objects = _controller.Model?.Objects;
            if (objects is null || objects.Count == 0)
            {
                planSource = visible;
            }
            else
            {
                var seen = new HashSet<MapObject>(visible, ReferenceEqualityComparer.Instance);
                var merged = new List<MapObject>(visible);
                foreach (var o in objects)
                    if (o is not null && SceneExpansionPlanner.IsLandscape(o) && seen.Add(o))
                        merged.Add(o);
                planSource = merged;
            }
        }
        var focus = (_camera.Target.X * 100f, -_camera.Target.Z * 100f, _camera.Target.Y * 100f);
        var modelObjects = _controller.Model?.Objects;
        bool singleTile = modelObjects is not null && _controller.Visible.All(o => modelObjects.Contains(o));
        var aspect = Math.Max(1, ClientSize.Width) / (float)Math.Max(1, ClientSize.Height);
        var vp = _camera.ViewProjection(aspect);
        Func<MapObject, bool> inFrustum = o =>
        {
            if (!o.HasTransform || !o.HasFiniteTransform || o.Deleted) return false;
            var pos = ToRender(o);
            var clip = SceneCamera.Project(pos, vp);
            if (clip.W <= 1e-6f) return false;
            var ndcX = clip.X / clip.W;
            var ndcY = clip.Y / clip.W;
            var ndcZ = clip.Z / clip.W;
            return ndcX >= -1.25f && ndcX <= 1.25f && ndcY >= -1.25f && ndcY <= 1.25f && ndcZ >= -1.25f && ndcZ <= 1.25f;
        };
        var expansion = SceneExpansionPlanner.Build(
            _sceneMode,
            planSource,
            _controller.Selection,
            owner => _sceneAssets.TryGetValue(owner, out var scene)
                ? scene.Nodes.Select(n => new SceneNodeInfo(n.MeshPath)).ToArray()
                : null,
            p => _renderer.HasAsset(p),
            focus,
            singleTile,
            inFrustum);
        foreach (var req in expansion.OwnersToRequest) RequestScene(req.Owner);
        var pickedOwners = new HashSet<MapObject>(ReferenceEqualityComparer.Instance);
        foreach (var p in _pickPoints) pickedOwners.Add(p.Object);
        foreach (var inst in expansion.Instances)
        {
            if (!_sceneAssets.TryGetValue(inst.Owner, out var scene)) continue;
            if (inst.NodeIndex < 0 || inst.NodeIndex >= scene.Nodes.Length) continue;
            var owner = inst.Owner;
            var node = scene.Nodes[inst.NodeIndex];
            var root = BuildModel(DisplayOf(owner));
            // Row-vector convention: p * (local * root) applies the component-local
            // transform first and the owner (actor) transform second. The other order
            // (root * local) would apply the owner first, which drops the component
            // translation scaling: landscape spline meshes carry their segment placement
            // in the component-local transform (scale 1/200, position in cm) and ended up
            // unscaled at the tile origin, buried under the terrain.
            var model = node.LocalModel * root;
            AddInstance(inst.MeshPath, model, _controller.Selection.Contains(owner), owner);
            if (pickedOwners.Add(owner))
                _pickPoints.Add((owner, ToRender(owner)));
        }
        _lastExpansion = expansion;
        Invalidate();
    }

    /// <summary>
    /// Owner-relative actors resolve against the full model (a filter may hide the owner);
    /// the visible list is merged in for region composites whose owners live in other tiles.
    /// Cached by model/visible identity: RebuildScene also runs on every drag preview, where
    /// the lookup contents (object references) stay valid.
    /// </summary>
    private void EnsureOwnerLookup()
    {
        var model = _controller.Model;
        var visible = _controller.Visible;
        if (ReferenceEquals(_ownerLookupModel, model) && ReferenceEquals(_ownerLookupVisible, visible))
            return;
        _ownerLookupModel = model;
        _ownerLookupVisible = visible;
        _ownerLookup = MapDisplayTransform.BuildLookup(model is { } tileModel
            ? tileModel.Objects.Concat(visible)
            : visible);
    }

    private void UpdateGrid()
    {
        var anchors = _controller.Visible
            .Where(o => o.HasTransform && o.HasFiniteTransform && !o.Deleted)
            .Select(ToRender)
            .ToList();
        if (anchors.Count == 0) return;
        var ys = anchors.Select(p => p.Y).OrderBy(v => v).ToList();
        _gridY = ys[Math.Clamp((int)(ys.Count * 0.05f), 0, ys.Count - 1)];
    }

    private static bool IsLocalTransformSane(Matrix4 m)
    {
        var scale = MathHelper.Max(MathF.Abs(m.M11), MathHelper.Max(MathF.Abs(m.M12), MathHelper.Max(MathF.Abs(m.M13),
            MathHelper.Max(MathF.Abs(m.M21), MathHelper.Max(MathF.Abs(m.M22), MathF.Abs(m.M23))))));
        return float.IsFinite(m.M41) && float.IsFinite(m.M42) && float.IsFinite(m.M43)
               && MathF.Abs(m.M41) < 200f && MathF.Abs(m.M42) < 200f && MathF.Abs(m.M43) < 200f
               && scale < 10_000f;
    }

    private void AddInstance(string assetKey, Matrix4 model, bool selected, MapObject owner)
    {
        var id = ++_nextPickId;
        _instances.Add(new MeshRenderInstance(assetKey, model, selected, id));
        _pickIdOwners[id] = owner;
    }

    private void RequestScene(MapObject owner)
    {
        if (_controller.Model is not { } model || !_sceneRequested.Add(owner)) return;
        _assetService.RequestScene(owner, model.Path);
    }

    /// <summary>
    /// Requests a mesh once. Returns true when the request was newly queued (it then counts
    /// against the in-flight window until its ready callback runs). Paths the service
    /// already holds (cache/queue) are not requested again.
    /// </summary>
    private bool RequestAsset(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || _requestedAssets.Contains(path)) return false;
        if (_pendingAssets.Count >= MaxInFlightAssets) return false;
        if (!_assetService.RequestAsset(path)) return false;
        _requestedAssets.Add(path);
        _pendingAssets.Add(path);
        return true;
    }

    private static Matrix4 BuildModel(in DisplayTransform t)
    {
        var (qx, qy, qz, qw) = MeshTransformGuard.GuardQuaternion(t.QX, t.QZ, -t.QY, t.QW);
        var q = new Quaternion(qx, qy, qz, qw);
        var (sx, sy, sz) = MeshTransformGuard.GuardScale(t.SX, t.SZ, t.SY);
        var scale = new Vector3(sx, sy, sz);
        return Matrix4.CreateScale(scale) * Matrix4.CreateFromQuaternion(q) * Matrix4.CreateTranslation(ToRender(t));
    }

    /// <summary>Display transform: owner-relative actors are composed into tile-local space.</summary>
    private DisplayTransform DisplayOf(MapObject o) => MapDisplayTransform.Resolve(o, _ownerLookup);

    private Vector3 ToRender(MapObject o) => ToRender(DisplayOf(o));

    private static Vector3 ToRender(in DisplayTransform t) =>
        new(t.X * 0.01f, t.Z * 0.01f, -t.Y * 0.01f);

    private static Vector3 ToVector(Color c) =>
        new(c.R / 255f, c.G / 255f, c.B / 255f);

    private void BringNativeWindowToFront()
    {
        if (!IsHandleCreated) return;
        var child = GetWindow(Handle, GwChild);
        while (child != IntPtr.Zero)
        {
            SetWindowPos(child, IntPtr.Zero, 0, 0, 0, 0,
                SwpNoMove | SwpNoSize | SwpNoActivate | SwpShowWindow);
            child = GetWindow(child, GwHwndNext);
        }
    }

    private const uint GwChild = 5;
    private const uint GwHwndNext = 2;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
        int x, int y, int cx, int cy, uint uFlags);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _controller.SelectionChanged -= OnControllerState;
            _controller.StateChanged -= OnControllerState;
            _assetService.AssetReady -= OnAssetReady;
            _assetService.SceneReady -= OnSceneReady;
            _assetService.AssetFailed -= OnAssetFailed;
            _assetService.CacheReset -= OnAssetCacheReset;
            _renderer.AssetEvicted -= OnAssetEvicted;
            _rebuildTimer.Dispose();
            _assetService.Dispose();
            try
            {
                // Even on failed GL init the renderer may hold partially created objects.
                if (_glReady && IsHandleCreated) MakeCurrent();
                _renderer.Dispose();
            }
            catch { }
        }
        base.Dispose(disposing);
    }

    private void OnAssetFailed(string key, string error)
    {
        Debug.WriteLine($"3D asset failed: {key}: {error}");
        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            BeginInvoke((Action)(() =>
            {
                // A failed asset never sends a ready callback; free its in-flight slot.
                _pendingAssets.Remove(key);
                if (!IsDisposed)
                    StatusChanged?.Invoke($"3D asset failed: {Path.GetFileName(key)}: {error}");
            }));
        }
        catch (InvalidOperationException) { }
    }
}
