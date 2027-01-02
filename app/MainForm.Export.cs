namespace SoD2MapViewer;

public partial class MainForm
{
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
                _viewport.SetPlayerMarker(null);
                _canvas.Invalidate();
                if (_btnChar != null) _btnChar.Text = "📍 " + L10n.T("toolbar.showCharacter", "Figur anzeigen (P)");
                SetStatus("Character marker hidden.");
                return;
            }
            var saves = Savegame.FindSavegames();
            var candidates = saves
                .Select(s => (Path: s.FullName, Directory: Path.GetDirectoryName(s.FullName)))
                .ToArray();
            var choice = SaveCandidateSelector.Choose(candidates, () =>
            {
                using var dlg = new OpenFileDialog
                {
                    Title = "Select savegame (.sav) — shows last player breadcrumb",
                    Filter = "Savegame (*.sav)|*.sav|All files (*.*)|*.*",
                    CheckFileExists = true,
                };
                if (saves.Length > 0)
                    dlg.InitialDirectory = candidates[0].Directory;
                return dlg.ShowDialog(this) == DialogResult.OK ? dlg.FileName : null;
            });
            if (choice.Path == null) return; // cancelled picker: original returned without a status
            var savPath = choice.Path;
            _session.LastPlayerSavePath = savPath;
            ScheduleSessionSave();

            var pos = Savegame.GetPlayerPosition(savPath);
            if (pos == null)
            {
                _canvas.PlayerWorldPos = null;
                _viewport.SetPlayerMarker(null);
                _canvas.Invalidate();
                SetStatus("Character position: no PlayerBreadcrumbs found in this save.");
                return;
            }

            // auto-load the most likely map (tile) for the player's position before showing marker
            var bestMap = FindBestMapForPlayer(pos.Value);
            if (bestMap != null && !string.Equals(_map?.Path, bestMap, StringComparison.OrdinalIgnoreCase))
            {
                await LoadMapPathAsync(bestMap);
            }
            if (bestMap != null)
                SelectTreeNodeForMapPath(bestMap);

            var cal = Calibration.Get(savPath);
            var resolved = CharacterPositionResolver.Resolve(
                pos.Value, savPath,
                cal == null ? null : (cal.ShiftX, cal.ShiftY, cal.ShiftZ),
                _map?.Path, bestMap);
            var wx = resolved.WorldX;
            var wy = resolved.WorldY;
            var wz = resolved.WorldZ;
            _viewport.SetPlayerMarker(Player3DMarkerPlanner.Plan(
                wx, wy, wz,
                _map?.WorldTileOffsetX ?? 0, _map?.WorldTileOffsetY ?? 0,
                _map?.HasWorldTileOffset ?? false));
            _canvas.PlayerWorldPos = new System.Drawing.PointF(wx, wy);
            _canvas.PlayerWorldZCm = wz;
            _canvas.PlayerLabel = "Player";
            if (_btnChar != null) _btnChar.Text = "📍 " + L10n.T("toolbar.hideCharacter", "Figur ausblenden (P)");
            // canvas centers/edits in tile-local coords for tiled maps (world = local + offset)
            _canvas.CenterOn(wx - _canvas.MapWorldOffsetX, wy - _canvas.MapWorldOffsetY);
            _canvas.Invalidate();
            SetStatus(resolved.Status);
        }
        catch (Exception ex)
        {
            SetStatus("Character position error: " + ex.Message, StatusSeverity.Error);
        }
    }

    /// <summary>Best-effort: find the tile .umap that matches the player's breadcrumb (by archetype name, else by region+tile offset).</summary>
    private string? FindBestMapForPlayer((float X, float Y, float Z, string MapArchetype) pos)
        => PlayerMapLocator.FindBestMap(new PlayerBreadcrumb(pos.X, pos.Y, pos.Z, pos.MapArchetype), _loader.MapPaths, new LoaderOffsetSource(_loader));

    private sealed class LoaderOffsetSource : IWorldTileOffsetSource
    {
        private readonly MapLoader _loader;
        public LoaderOffsetSource(MapLoader loader) => _loader = loader;
        public bool TryGetWorldTileOffset(string mapPath, out int offsetXCm, out int offsetYCm)
        {
            var data = _loader.ReadMapBytes(mapPath);
            return MapLoader.TryReadWorldTileOffset(mapPath, data, _loader.Provider.Versions, out offsetXCm, out offsetYCm);
        }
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
        var plan = HeightEditPlanner.Build(
            sel, idx => _canvas.FindOwnerLinked(idx), _visible, dzCm);
        if (plan.Changes.Count == 0)
        {
            SetStatus(plan.Status);
            return;
        }
        var changes = plan.Changes.Select(c => (Obj: c.Obj, OldZ: c.OldZ)).ToList();
        var result = _controller.CommitHeight(changes, dzCm);
        MarkCurrentMapModified();
        SetStatus(EditStatusFormatter.HeightAdjusted(result.Count, dzCm, dzM, _controller.UndoDepth));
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
        var result = TgcPatchService.Build(
            _map != null && _map.Error == null,
            _map?.Path,
            _loader.Provider,
            _loader.ReadMapBytes,
            _map?.Objects ?? (IReadOnlyList<MapObject>)Array.Empty<MapObject>());
        if (result.Status != null) SetStatus(result.Status);
        return result.Patch == null ? null : (result.Patch.Path, result.Patch.Data, result.Patch.Markers, result.Patch.Shifts);
    }

    /// <summary>
    /// Builds the patch for the cooked tag database (Tagged/Cooked/&lt;region&gt;_Tags.uasset).
    /// The runtime loads this asset - not the Compiled JSON - so it must carry the same shifts
    /// or claim terminals/doors/containers stay at the original position in game.
    /// Returns null when there is nothing to shift or the asset is absent.
    /// </summary>
    private (string Path, byte[] Data, int Patched, int Missing)? BuildCookedTagsPatch(List<TgcPatcher.PositionShift> shifts)
    {
        var mapReady = !(_map == null || _map.Error != null);
        var result = CookedTagsPatchService.Build(
            mapReady,
            _map?.Path,
            mapReady ? _loader.Provider : null,
            _loader.ReadMapBytes,
            shifts);
        if (result.Status != null) SetStatus(result.Status);
        return result.Patch == null ? null : (result.Patch.Path, result.Patch.Data, result.Patch.Patched, result.Patch.Missing);
    }

    /// <summary>
    /// Auto multi-map: when site primary-building markers moved with their sites, patch the
    /// matching TaggedSitePrimaryBuildingMarker actors in the region's site umap(s) so the
    /// in-game map display follows, without the user having to load and edit that map manually.
    /// Returns the patched (path, data) pairs; empty when no markers moved or nothing matched.
    /// </summary>
    private async Task<List<(string Path, byte[] Data)>> BuildSitesUmapPatches(List<TgcPatcher.MarkerMove> markers)
    {
        var patchResult = await SitesUmapPatchService.Build(
            mapReady: _map != null && _map.Error == null,
            mapPath: _map?.Path,
            markers: markers,
            providerFilePaths: _loader.Provider.Files.Values.Select(f => f.Path),
            loadMapAsync: p => _loader.LoadMapAsync(p),
            readMapBytes: _loader.ReadMapBytes);
        foreach (var msg in patchResult.StatusMessages)
            SetStatus(msg);
        return patchResult.Patches.ToList();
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
        var request = new ExportRequest(
            MapPath: _map?.Path,
            MapError: _map?.Error,
            Objects: (IReadOnlyList<MapObject>?)_map?.Objects ?? Array.Empty<MapObject>(),
            Provider: _loader.Provider,
            ReadMapBytes: _loader.ReadMapBytes,
            ResolveExportPath: p => PakExportPaths.Resolve(_loader.Provider, p, overridePakPath: _loader.OverridePakPath, loadedPakPath: _loader.LoadedPakPath, preferredPakPath: _loader.LoadedPakPath),
            BuildTgcPatch: BuildTgcPatch,
            BuildSitesUmapPatches: async markers => (IReadOnlyList<(string Path, byte[] Data)>)await BuildSitesUmapPatches(markers.ToList()),
            BuildCookedTagsPatch: shifts => BuildCookedTagsPatch(shifts.ToList()),
            WritePak: (path, mount, entries) => { PakWriter.Write(path, mount, entries); },
            WriteTgcPak: WriteTgcPakFor,
            RecordEdits: entries => EditJournal.Append(EditJournal.DefaultPath(), entries));

        var ui = new ExportUiPorts(
            ShowInfo: (msg, title) => MessageBox.Show(this, msg, title, MessageBoxButtons.OK, MessageBoxIcon.Information),
            ShowError: (msg, title) => MessageBox.Show(this, msg, title, MessageBoxButtons.OK, MessageBoxIcon.Error),
            ConfirmPatchFailures: (msg, title) => MessageBox.Show(this, msg, title, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes,
            PickSavePath: spec =>
            {
                var initial = _loader.OverridePakPath ?? spec.FileName;
                using var dlg = new SaveFileDialog { Title = spec.Title, Filter = spec.Filter, FileName = initial };
                return dlg.ShowDialog(this) == DialogResult.OK ? dlg.FileName : null;
            },
            SetStatus: s => SetStatus(s),
            SetExportBaseline: () => _controller.SetExportBaseline(),
            ShowSummary: (msg, title, warn) => MessageBox.Show(this, msg, title, MessageBoxButtons.OK, warn ? MessageBoxIcon.Warning : MessageBoxIcon.Information));

        await ExportOrchestrator.RunAsync(request, ui);
        // An export may have overwritten a mounted _P pak; invalidate the cached provider
        // offsets so the next read/load re-initializes instead of silently reusing stale data.
        _loader.InvalidatePakCache();
    }
}
