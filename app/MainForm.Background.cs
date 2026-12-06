using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SoD2MapViewer;

public sealed partial class MainForm
{
    private Button _btnAutoFitBg = null!;
    private CancellationTokenSource? _bgFitCts;

    private void InitBackgroundAutoFitToolbar()
    {
        _btnAutoFitBg = UiTheme.Button(L10n.T("toolbar.autoFitBg", "Auto-Fit Hintergrund"));
        _btnAutoFitBg.Click += AutoFitBackgroundClicked;
        _tips.SetToolTip(_btnAutoFitBg, L10n.T("toolbar.autoFitBg.tip", "Hintergrund automatisch an die TGC-Sites der Region anpassen (Vorschau vor Uebernahme)"));
    }

    private async void AutoFitBackgroundClicked(object? sender, EventArgs e)
    {
        _bgFitCts?.Cancel();
        _bgFitCts?.Dispose();
        var cts = new CancellationTokenSource();
        _bgFitCts = cts;
        var ct = cts.Token;
        _btnAutoFitBg.Enabled = false;
        SetStatus("Auto-Fit: gestartet...");
        try
        {
            if (_map == null)
            {
                SetStatus("Auto-Fit: keine Karte geladen.");
                return;
            }

            var provider = _loader.Provider;
            if (provider == null)
            {
                SetStatus("Auto-Fit: kein Provider geladen.");
                return;
            }

            var region = _canvas.MapRegion ?? MapRegions.FromMapPath(_map.Path) ?? MapRegions.TrumbullValley;
            var asset = BgMaps.AssetFor(region, _map.Path);
            if (asset == null)
            {
                SetStatus($"Auto-Fit: kein Hintergrund-Asset fuer Region '{region.Key}'.");
                return;
            }

            var bg = BgMaps.Get(provider, region, 1800, _map.Path);
            if (bg == null)
            {
                SetStatus($"Auto-Fit: Hintergrund '{asset}' konnte nicht geladen werden.");
                return;
            }

            var building = bg.Buffers.TryGetValue("BuildingBuffer", out var bb)
                ? bb.ToList()
                : new List<(float X, float Y)>();
            if (building.Count == 0)
            {
                SetStatus($"Auto-Fit: kein BuildingBuffer in '{asset}'.");
                return;
            }

            var tgcPath = TgcPatcher.FindTgcPath(provider, _map.Path);
            if (tgcPath == null)
            {
                SetStatus("Auto-Fit: keine TGC-Datei fuer die Karte gefunden.");
                return;
            }

            // Read bytes on UI thread (MapLoader/provider access), parse in background.
            byte[] tgcBytes = _loader.ReadMapBytes(tgcPath);
            List<(double X, double Y)> sites = await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                var root = TgcPatcher.Parse(tgcBytes);
                var boxes = TgcPatcher.GetSiteBoxes(root);
                return boxes.Select(s => ((double)s.X, (double)s.Y)).ToList();
            }, ct).ConfigureAwait(true);

            if (sites.Count == 0)
            {
                SetStatus("Auto-Fit: keine TGC-Sites gefunden.");
                return;
            }

            var cur = BgCalib.Get(region.Key, asset);

            var frame = TileWorldProjector.FromModel(_map);
            var anchors = new List<BackgroundAnchor>();
            var objects = _map.Objects;
            for (int i = 0; i < objects.Count; i++)
            {
                var o = objects[i];
                if (!o.HasTransform || o.Deleted) continue;
                if (!float.IsFinite(o.X) || !float.IsFinite(o.Y)) continue;
                bool isBuilding = ClassCategory.IsPrefabBuilding(o) || string.Equals(ClassCategory.From(o.ClassName), "Buildings", StringComparison.Ordinal);
                if (!isBuilding) continue;
                if (o.X == 0f && o.Y == 0f && string.IsNullOrEmpty(o.MeshPath)) continue;
                var w = TileWorldProjector.ToWorld(o.X, o.Y, frame);
                if (Math.Abs(w.X) < 1e-3 && Math.Abs(w.Y) < 1e-3) continue;
                anchors.Add(new BackgroundAnchor(w.X, w.Y, BackgroundFitPlanner.DefaultActorAnchorWeight));
            }

            var input = new BackgroundFitInput(
                region.Key, asset,
                bg.WidgetMinX, bg.WidgetMaxX, bg.WidgetMinY, bg.WidgetMaxY,
                building, sites,
                cur.SX, cur.SY, cur.OX, cur.OY,
                ExtraAnchors: anchors);

            SetStatus($"Auto-Fit: berechne fuer '{region.Key}' / '{asset}' ({sites.Count} Sites, {anchors.Count} Actor-Anker)...");
            BackgroundFitResult result;
            double beforeScore;
            var fit = await Task.Run(() =>
            {
                var r = BackgroundFitPlanner.Fit(input, ct: ct);
                var b = BackgroundFitPlanner.ScoreCalibration(input, cur.SX, cur.SY, cur.OX, cur.OY, 0, ct: ct);
                return (Result: r, Before: b);
            }, ct).ConfigureAwait(true);
            result = fit.Result;
            beforeScore = fit.Before;

            if (result.OrientationMode < 0 || double.IsPositiveInfinity(result.MeanDistancePx))
            {
                SetStatus("Auto-Fit: kein gueltiges Ergebnis (keine Sites/Building-Daten?).");
                return;
            }

            bool hasOverride = BgCalib.HasPersistedOverride(region.Key, asset);
            if (!ShowBackgroundFitPreview(region.Key, asset, cur, result, beforeScore, hasOverride))
            {
                SetStatus("Auto-Fit: abgebrochen (keine Aenderung).");
                return;
            }

            BgCalib.SetOverride(region.Key, result.Sx, result.Sy, result.Ox, result.Oy, asset);
            BgMaps.ClearCache();
            _canvas.Invalidate();
            _viewport?.Invalidate();
            SetStatus($"Auto-Fit uebernommen: {region.Key}|{asset} mode={result.OrientationLabel} sx={result.Sx:F4} sy={result.Sy:F4} ox={result.Ox:F2} oy={result.Oy:F2} mean-dist={result.MeanDistancePx:F2}px");
        }
        catch (OperationCanceledException)
        {
            SetStatus("Auto-Fit: abgebrochen.");
        }
        catch (Exception ex)
        {
            AppLog.Warn("BackgroundAutoFit", ex);
            SetStatus($"Auto-Fit-Fehler: {ex.Message}");
        }
        finally
        {
            // Only the run that still owns the CTS may re-enable the button: a newer run
            // (started after a cancel) keeps it disabled until it finishes itself.
            if (ReferenceEquals(_bgFitCts, cts))
                _btnAutoFitBg.Enabled = true;
        }
    }

    private bool ShowBackgroundFitPreview(string regionKey, string asset, (double SX, double SY, double OX, double OY) current, BackgroundFitResult result, double beforeScore, bool hasOverride)
    {
        using var dlg = new Form
        {
            Text = L10n.T("bgfit.title", "Auto-Fit Hintergrund"),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            ClientSize = new Size(560, 340),
            AutoScaleMode = AutoScaleMode.Font
        };

        string beforeText = double.IsPositiveInfinity(beforeScore) ? "nicht bewertbar" : $"{beforeScore:F2} px";
        string afterText = double.IsPositiveInfinity(result.MeanDistancePx) ? "nicht bewertbar" : $"{result.MeanDistancePx:F2} px";
        var lines = new List<string>
        {
            $"Region: {regionKey}",
            $"Asset: {asset}",
            $"Mode: {result.OrientationLabel} ({result.OrientationMode})",
            $"Vorschlag: sx={result.Sx:F4}, sy={result.Sy:F4}, ox={result.Ox:F2}, oy={result.Oy:F2}",
            $"Vorher: {beforeText}  →  Nachher: {afterText}",
            $"Aktuell:   sx={current.SX:F4}, sy={current.SY:F4}, ox={current.OX:F2}, oy={current.OY:F2}",
        };
        if (hasOverride)
            lines.Add("WARNUNG: Fuer diese Region/Asset existiert bereits ein persistierter Override. Uebernahme ueberschreibt ihn.");

        var lbl = new Label
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(12),
            Text = string.Join(Environment.NewLine, lines)
        };

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 48,
            FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(8)
        };
        var btnCancel = UiTheme.Button(L10n.T("dialog.cancel", "Abbrechen"));
        btnCancel.DialogResult = DialogResult.Cancel;
        btnCancel.Width = 110;
        var btnApply = UiTheme.Button(L10n.T("bgfit.apply", "Uebernehmen"));
        btnApply.DialogResult = DialogResult.OK;
        btnApply.Width = 110;
        buttons.Controls.Add(btnCancel);
        buttons.Controls.Add(btnApply);

        dlg.Controls.Add(lbl);
        dlg.Controls.Add(buttons);
        dlg.AcceptButton = btnApply;
        dlg.CancelButton = btnCancel;
        UiTheme.Apply(dlg);
        UiTheme.ApplyTree(dlg);

        return dlg.ShowDialog(this) == DialogResult.OK;
    }
}
