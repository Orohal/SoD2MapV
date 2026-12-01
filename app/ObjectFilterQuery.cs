using System;
using System.Collections.Generic;
using System.Linq;

namespace SoD2MapViewer;

public sealed record ObjectFilterResult(
    IReadOnlyList<MapObject> Visible,
    IReadOnlyList<MapObject> HouseObjects,
    bool HouseFallback);

public static class ObjectFilterQuery
{
    public static ObjectFilterResult Apply(
        IReadOnlyList<MapObject> allObjects,
        string? filterText,
        bool favoritesOnly,
        Func<MapObject, bool>? isFavorite = null)
    {
        IEnumerable<MapObject> q = allObjects;
        if (favoritesOnly && isFavorite != null)
            q = q.Where(isFavorite);
        var filter = filterText?.Trim() ?? "";
        if (filter.Length > 0)
        {
            q = q.Where(o =>
                o.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                o.ClassName.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                o.ComponentClass.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                o.MeshPath.Contains(filter, StringComparison.OrdinalIgnoreCase));
        }
        var visible = q.ToList();

        var houses = visible.Where(ClassCategory.IsHousePrefab).ToList();
        var fallback = false;
        if (houses.Count == 0)
        {
            houses = visible.Where(ClassCategory.IsPrefabBuilding).ToList();
            fallback = houses.Count > 0;
        }
        return new ObjectFilterResult(visible, houses, fallback);
    }
}
