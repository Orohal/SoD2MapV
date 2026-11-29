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
    private readonly List<MeshRenderInstance> _instances = new();
    private readonly List<(MapObject Object, Vector3 Position)> _pickPoints = new();
    private readonly HashSet<string> _requestedAssets = new(StringComparer.OrdinalIgnoreCase);
    private int _loadedAssetCount;

    public event Action<string>? StatusChanged;

    private bool _glReady;
    private bool _leftDown;
    private bool _rightDown;
    private bool _moved;
    private Point _last;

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
        _assetService.AssetFailed += OnAssetFailed;
        _assetService.CacheReset += OnAssetCacheReset;
        _renderer.AssetEvicted += OnAssetEvicted;
    }

    public void ResetForMap(DefaultFileProvider provider)
    {
        _assetService.SetProvider(provider);
        _assetService.Reset();
        _requestedAssets.Clear();
        _loadedAssetCount = 0;
        RebuildScene();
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
        var aspect = Math.Max(1, Width) / (float)Math.Max(1, Height);
        _camera.Fit(_pickPoints.Select(p => p.Position).ToList(), aspect);
        Invalidate();
    }

    public void FitSelection()
    {
        var selected = new HashSet<MapObject>(_controller.Selection, ReferenceEqualityComparer.Instance);
        var points = _pickPoints.Where(p => selected.Contains(p.Object)).Select(p => p.Position).ToList();
        if (points.Count == 0) points = _pickPoints.Select(p => p.Position).ToList();
        var aspect = Math.Max(1, Width) / (float)Math.Max(1, Height);
        _camera.Fit(points, aspect);
        Invalidate();
    }

    /// <summary>Diagnostics/read-only capture of the current GL back buffer.</summary>
    public void SaveFramebuffer(string path)
    {
        if (!_glReady) return;
        MakeCurrent();
        _renderer.Render(_camera, _fallbackMarkers, _selectedMarkers, _instances, ClientSize.Width, ClientSize.Height);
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
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (!_glReady) return;
        try
        {
            MakeCurrent();
            _renderer.Render(_camera, _fallbackMarkers, _selectedMarkers, _instances, ClientSize.Width, ClientSize.Height);
        }
        catch
        {
            _glReady = false;
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        _last = e.Location;
        _moved = false;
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
        if (e.Button == MouseButtons.Left && _leftDown && !_moved)
        {
            var hit = Pick(e.Location);
            if (hit is not null) _controller.SetSelection(new[] { hit }, hit);
            else _controller.ClearSelection();
        }
        _leftDown = false;
        _rightDown = false;
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        _camera.Zoom(e.Delta);
        Invalidate();
    }

    protected override void OnDoubleClick(EventArgs e)
    {
        base.OnDoubleClick(e);
        FitAll();
    }

    private void OnControllerState(IReadOnlyList<MapObject> _) => RebuildScene();
    private void OnControllerState() => RebuildScene();

    private void OnAssetReady(RenderMeshAsset asset)
    {
        if (IsDisposed || !IsHandleCreated || asset.Generation != _assetService.Generation) return;
        try
        {
            BeginInvoke((Action)(() =>
            {
                if (IsDisposed || !_glReady || asset.Generation != _assetService.Generation) return;
                try
                {
                    MakeCurrent();
                    _renderer.UploadAsset(asset);
                    _loadedAssetCount++;
                    RebuildScene();
                    StatusChanged?.Invoke($"3D assets loaded: {_loadedAssetCount}; mesh instances={_instances.Count}; fallback={_fallbackMarkers.Count}");
                    Invalidate();
                }
                catch
                {
                    _renderer.RemoveAsset(asset.Key);
                    RebuildScene();
                }
            }));
        }
        catch (InvalidOperationException) { }
    }

    private void OnAssetEvicted(string key) => RebuildScene();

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

    private MapObject? Pick(Point screen)
    {
        if (_pickPoints.Count == 0) return null;
        var aspect = Math.Max(1, ClientSize.Width) / (float)Math.Max(1, ClientSize.Height);
        var vp = _camera.ViewProjection(aspect);
        MapObject? best = null;
        var bestDistance = 14f * 14f;
        foreach (var point in _pickPoints)
        {
            var clip = SceneCamera.Project(point.Position, vp);
            if (MathF.Abs(clip.W) < 1e-6f) continue;
            var sx = (clip.X / clip.W + 1f) * 0.5f * ClientSize.Width;
            var sy = (1f - clip.Y / clip.W) * 0.5f * ClientSize.Height;
            var dx = sx - screen.X;
            var dy = sy - screen.Y;
            var d = dx * dx + dy * dy;
            if (d < bestDistance)
            {
                bestDistance = d;
                best = point.Object;
            }
        }
        return best;
    }

    private void RebuildScene()
    {
        _fallbackMarkers.Clear();
        _selectedMarkers.Clear();
        _instances.Clear();
        _pickPoints.Clear();
        var selected = new HashSet<MapObject>(_controller.Selection, ReferenceEqualityComparer.Instance);
        foreach (var o in _controller.Visible)
        {
            if (!o.HasTransform || !o.HasFiniteTransform || o.Deleted) continue;
            var position = ToRender(o);
            var marker = new RenderMarker(position,
                ToVector(selected.Contains(o) ? UiTheme.Accent : MapCanvas.GetPaletteColor(ClassCategory.From(o.ClassName))), 0.45f);
            _pickPoints.Add((o, position));
            if (selected.Contains(o)) _selectedMarkers.Add(marker);

            if (!string.IsNullOrWhiteSpace(o.MeshPath))
            {
                if (_renderer.HasAsset(o.MeshPath))
                {
                    _instances.Add(new MeshRenderInstance(o.MeshPath, BuildModel(o, position), selected.Contains(o)));
                    continue;
                }
                RequestAsset(o.MeshPath);
            }
            _fallbackMarkers.Add(marker);
        }
        Invalidate();
    }

    private void RequestAsset(string path)
    {
        if (!_requestedAssets.Add(path)) return;
        _assetService.RequestAsset(path);
    }

    private static Matrix4 BuildModel(MapObject o, Vector3 position)
    {
        var q = new Quaternion(o.QX, o.QZ, -o.QY, o.QW);
        if (q.LengthSquared < 1e-8f) q = Quaternion.Identity;
        else q = Quaternion.Normalize(q);
        var scale = new Vector3(o.SX, o.SZ, o.SY);
        return Matrix4.CreateScale(scale) * Matrix4.CreateFromQuaternion(q) * Matrix4.CreateTranslation(position);
    }

    private static Vector3 ToRender(MapObject o) =>
        new(o.X * 0.01f, o.Z * 0.01f, -o.Y * 0.01f);

    private static Vector3 ToVector(Color c) =>
        new(c.R / 255f, c.G / 255f, c.B / 255f);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _controller.SelectionChanged -= OnControllerState;
            _controller.StateChanged -= OnControllerState;
            _assetService.AssetReady -= OnAssetReady;
            _assetService.AssetFailed -= OnAssetFailed;
            _assetService.CacheReset -= OnAssetCacheReset;
            _renderer.AssetEvicted -= OnAssetEvicted;
            _assetService.Dispose();
            if (_glReady)
            {
                try { MakeCurrent(); _renderer.Dispose(); }
                catch { }
            }
        }
        base.Dispose(disposing);
    }

    private void OnAssetFailed(string key, string error)
    {
        Debug.WriteLine($"3D asset failed: {key}: {error}");
        StatusChanged?.Invoke($"3D asset failed: {Path.GetFileName(key)}: {error}");
    }
}
