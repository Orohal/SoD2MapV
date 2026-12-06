using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace SoD2MapViewer;

public partial class MainForm
{
    private void AddHistory(string action, string detail)
    {
        EditHistoryService.Append(_session.History, action, detail, DateTime.Now);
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

    private string ObjectFavKey(MapObject o) => FavoritesService.ObjectKey(_map?.Path, o.Name);

    private bool IsFavoriteObject(MapObject o) => FavoritesService.IsObjectFavorite(_session.FavoriteObjects, _map?.Path, o.Name);

    private void SetFavoriteMap(string path, bool fav)
        => FavoritesService.SetMapFavorite(_session.FavoriteMaps, path, fav);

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
            FavoritesService.SetObjectFavorite(_session.FavoriteObjects, key, fav);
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
        var selectedObjects = _grid.SelectedRows
            .Cast<DataGridViewRow>()
            .Select(r => r.DataBoundItem as MapObject);
        var checkedPaths = _mapTree.Nodes.Cast<TreeNode>()
            .SelectMany(parent => parent.Nodes.Cast<TreeNode>())
            .Where(n => n.Checked && n.Tag is string p && p.Length > 0)
            .Select(n => (string)n.Tag!);
        var names = SelectionNameCollector.Collect(selectedObjects, checkedPaths);
        if (names.Count == 0) { SetStatus("Nichts ausgewählt — bitte Zeilen oder Karten markieren."); return; }
        Clipboard.SetText(SelectionNameCollector.ToClipboardText(names));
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
            var entries = FavoritesService.BuildEntries(_session.FavoriteMaps, _session.FavoriteObjects);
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
}
