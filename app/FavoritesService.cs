using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SoD2MapViewer;

public readonly record struct FavoriteEntry(string Display, string Key, bool IsMap);

public static class FavoritesService
{
    public static string ObjectKey(string? mapPath, string objectName) => $"{mapPath}|{objectName}";

    public static bool ContainsMap(ICollection<string> favoriteMaps, string path) => favoriteMaps.Contains(path);

    public static bool IsObjectFavorite(ICollection<string> favoriteObjects, string? mapPath, string objectName)
        => favoriteObjects.Contains(ObjectKey(mapPath, objectName));

    public static void SetMapFavorite(List<string> favoriteMaps, string path, bool fav)
    {
        if (fav) { if (!favoriteMaps.Contains(path)) favoriteMaps.Add(path); }
        else favoriteMaps.Remove(path);
    }

    public static void SetObjectFavorite(List<string> favoriteObjects, string key, bool fav)
    {
        if (fav) { if (!favoriteObjects.Contains(key)) favoriteObjects.Add(key); }
        else favoriteObjects.Remove(key);
    }

    public static IReadOnlyList<FavoriteEntry> BuildEntries(IEnumerable<string> favoriteMaps, IEnumerable<string> favoriteObjects)
    {
        var entries = new List<FavoriteEntry>();
        foreach (var path in favoriteMaps.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            entries.Add(new FavoriteEntry("🗺 " + Path.GetFileName(path), path, true));
        }
        foreach (var key in favoriteObjects.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(key)) continue;
            var sep = key.IndexOf('|');
            if (sep <= 0 || sep >= key.Length - 1) continue;
            var mapPath = key[..sep];
            var objName = key[(sep + 1)..];
            entries.Add(new FavoriteEntry("📍 " + objName + " (" + Path.GetFileName(mapPath) + ")", key, false));
        }
        entries.Sort((a, b) =>
        {
            var c = string.Compare(a.Display, b.Display, StringComparison.CurrentCultureIgnoreCase);
            return c != 0 ? c : string.Compare(a.Key, b.Key, StringComparison.OrdinalIgnoreCase);
        });
        return entries;
    }
}
