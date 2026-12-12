using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace SoD2MapViewer;

public sealed record CompositeObjectView(
    MapObject Object, string TilePath, string TileName, float WorldX, float WorldY, bool Selected);

public sealed record TileCompositeStatus(
    string TilePath, string TileName, bool Loaded, int ObjectCount, string? Error);

public sealed record RegionCompositePlan(
    IReadOnlyList<CompositeObjectView> Objects,
    IReadOnlyList<TileCompositeStatus> Tiles,
    IReadOnlyList<string> Warnings);

public static class RegionCompositePlanner
{
    public static RegionCompositePlan Build(
        RegionMapPlan? region,
        IReadOnlyList<(string TilePath, MapModel Model)>? loadedTiles,
        IReadOnlyList<CrossTileObjectRef>? selected)
    {
        var objects = new List<CompositeObjectView>();
        var statuses = new List<TileCompositeStatus>();
        var warnings = new List<string>();

        var tiles = region?.Tiles;
        if (tiles == null)
            return new RegionCompositePlan(objects, statuses, warnings);

        var selectedRefs = selected ?? (IReadOnlyList<CrossTileObjectRef>)Array.Empty<CrossTileObjectRef>();

        // Build objectsByTile for loaded, error-free tiles in region order (first match per tile).
        var objectsByTile = new Dictionary<string, IReadOnlyList<MapObject>>(StringComparer.OrdinalIgnoreCase);
        var resolved = new List<(RegionTileRef Tile, MapModel Model)?>(tiles.Count);

        for (var i = 0; i < tiles.Count; i++)
        {
            var tile = tiles[i];
            if (tile == null)
            {
                statuses.Add(new TileCompositeStatus(string.Empty, string.Empty, false, 0, "not loaded"));
                warnings.Add("tile not loaded: ");
                resolved.Add(null);
                continue;
            }

            var tilePath = tile.MapPath ?? string.Empty;
            (string TilePath, MapModel Model)? match = null;
            var matchCount = 0;
            if (loadedTiles != null)
            {
                for (var j = 0; j < loadedTiles.Count; j++)
                {
                    var entry = loadedTiles[j];
                    if (string.Equals(entry.TilePath, tilePath, StringComparison.OrdinalIgnoreCase))
                    {
                        matchCount++;
                        if (match == null)
                            match = entry;
                    }
                }
            }

            if (matchCount > 1)
                warnings.Add("duplicate loaded tile: " + tilePath);

            if (match == null || match.Value.Model == null)
            {
                statuses.Add(new TileCompositeStatus(tilePath, tile.TileName ?? string.Empty, false, 0, "not loaded"));
                warnings.Add("tile not loaded: " + tilePath);
                resolved.Add(null);
                continue;
            }

            var model = match.Value.Model;
            if (model.Error != null)
            {
                statuses.Add(new TileCompositeStatus(tilePath, tile.TileName ?? string.Empty, false, 0, model.Error));
                warnings.Add("tile load error: " + tilePath + ": " + model.Error);
                resolved.Add(null);
                continue;
            }

            var modelObjects = model.Objects ?? new List<MapObject>();
            statuses.Add(new TileCompositeStatus(tilePath, tile.TileName ?? string.Empty, true, modelObjects.Count, null));
            // Key uses the tile path (region ref path) to align with CrossTileObjectRef.TilePath.
            if (!objectsByTile.ContainsKey(tilePath))
                objectsByTile[tilePath] = modelObjects;
            resolved.Add((tile, model));
        }

        var selection = CrossTileSelectionMapper.ToSelection(selectedRefs, objectsByTile);
        var selectedSet = new HashSet<MapObject>(ReferenceEqualityComparer.Instance);
        var selectedObjects = selection.Objects;
        if (selectedObjects != null)
        {
            for (var i = 0; i < selectedObjects.Count; i++)
            {
                var so = selectedObjects[i];
                if (so != null)
                    selectedSet.Add(so);
            }
        }

        for (var i = 0; i < resolved.Count; i++)
        {
            var entry = resolved[i];
            if (entry == null)
                continue;

            var tile = entry.Value.Tile;
            var model = entry.Value.Model;
            var tilePath = tile.MapPath ?? string.Empty;
            var tileName = tile.TileName ?? string.Empty;
            var frame = TileWorldProjector.FromModel(model);
            var modelObjects = model.Objects ?? new List<MapObject>();
            var ownerLookup = MapDisplayTransform.BuildLookup(modelObjects);
            for (var j = 0; j < modelObjects.Count; j++)
            {
                var obj = modelObjects[j];
                if (obj == null)
                    continue;
                // Owner-relative actors first compose into tile-local space, then the tile offset.
                var display = MapDisplayTransform.Position(obj, ownerLookup);
                var world = TileWorldProjector.ToWorld(display.X, display.Y, frame);
                objects.Add(new CompositeObjectView(obj, tilePath, tileName, world.X, world.Y, selectedSet.Contains(obj)));
            }
        }

        return new RegionCompositePlan(objects, statuses, warnings);
    }
}
