// Characterization tests: record CURRENT behaviour before refactoring MainForm.
// These are golden-master checks, not aspirational tests — do not "improve" them
// during the extraction. Exit code 0 = all recorded behaviour still holds.
using System.Drawing;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using SoD2MapViewer;

internal static class Program
{
    // Updated once when the golden pak is recorded; any later change is a behaviour change.
    private const string GoldenPakSha = "d68fe3461a412d98a5ac9eda4d5978a37010a94a3be40e702d390fce82f31074";

    private static int _passed;
    private static int _failed;

    private static void Check(string name, bool ok, string? detail = null)
    {
        if (ok) { _passed++; Console.WriteLine($"  PASS  {name}"); }
        else { _failed++; Console.WriteLine($"  FAIL  {name}{(detail is null ? "" : " - " + detail)}"); }
    }

    private static bool Throws<T>(Action action) where T : Exception
    {
        try { action(); return false; }
        catch (T) { return true; }
        catch { return false; }
    }

    private static async Task<int> Main()
    {
        Console.WriteLine("SoD2MapV Characterization");
        Console.WriteLine();

        PakGolden();
        GvasGolden();
        MalformedInputs();
        SessionGolden();
        UpdateGolden();
        ExtractedServicesChecks();
        RemainingServiceChecks();
        MainFormExtractionChecks();
        CharacterPositionExtractionChecks();
        ExportExtractionChecks();
        await ExportOrchestratorChecks();
        ExportPakHistoryReaderChecks();
        PakCacheStalenessChecks();

        await MapLoadExtractionChecks();

        Console.WriteLine();
        Console.WriteLine($"Ergebnis: {_passed} bestanden, {_failed} fehlgeschlagen");
        return _failed == 0 ? 0 : 1;
    }

    private static void PakGolden()
    {
        Console.WriteLine("PakWriter (export golden):");
        var dir = Path.Combine(Path.GetTempPath(), "sod2-char-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var pak = Path.Combine(dir, "golden.pak");
        try
        {
            var entries = new[]
            {
                new PakWriter.Entry
                {
                    Path = "maps/faustite/faustite/faustite_x2_y3.umap",
                    Data = Encoding.ASCII.GetBytes("characterization-payload"),
                },
                new PakWriter.Entry { Path = "maps/site.umap", Data = new byte[] { 1, 2, 3, 4 } },
            };
            var result = PakWriter.Write(pak, "../../../StateOfDecay2/Content/", entries);
            var bytes = File.ReadAllBytes(pak);
            var sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            Console.WriteLine($"  pak sha256={sha} size={bytes.Length}");
            Check("pak golden bytes", sha == GoldenPakSha, $"recorded {GoldenPakSha}, got {sha}");
            Check("pak tail magic", BitConverter.ToUInt32(bytes, bytes.Length - 44) == PakWriter.PakMagic);
            Check("pak entry count", result.Entries.Count == 2);
            Check("strip mount",
                PakWriter.StripMount("StateOfDecay2/Content/maps/x.umap", "../../../StateOfDecay2/Content")
                    .EndsWith("maps/x.umap", StringComparison.Ordinal));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static void GvasGolden()
    {
        Console.WriteLine("Savegame (GVAS golden):");
        var payload = new byte[9];
        BitConverter.GetBytes(5).CopyTo(payload, 0);                 // FString length incl. NUL
        Encoding.ASCII.GetBytes("None\0").CopyTo(payload, 4);       // root terminator
        var block = new byte[payload.Length + 1];
        block[0] = (byte)(payload.Length << 4);                     // all literals, no match
        payload.CopyTo(block, 1);
        var sav = new byte[0x265 + block.Length + 40];
        Encoding.ASCII.GetBytes("GVAS").CopyTo(sav, 0);
        BitConverter.GetBytes(block.Length).CopyTo(sav, 0x25d);
        BitConverter.GetBytes(payload.Length).CopyTo(sav, 0x261);
        block.CopyTo(sav, 0x265);

        var data = Savegame.DecompressProps(sav);
        Check("GVAS decompress", data.SequenceEqual(payload));
        var root = Savegame.ParseRootForDebug(data);
        Check("GVAS empty root", root.Name == "<root>" && root.Children.Count == 0);

        var bad = (byte[])sav.Clone();
        BitConverter.GetBytes(int.MaxValue).CopyTo(bad, 0x261);
        Check("GVAS oversized header rejected", Throws<InvalidDataException>(() => Savegame.DecompressProps(bad)));
    }

    private static void MalformedInputs()
    {
        Console.WriteLine("Malformed LZ4:");
        Check("truncated extension rejected",
            Throws<InvalidDataException>(() => Lz4Linked.DecodeSingleBlock(new byte[] { 0xF0 }, 16)));
        Check("oversized length rejected",
            Throws<InvalidDataException>(() => Lz4Linked.DecodeSingleBlock(new byte[] { 0x01, 0x00 }, int.MaxValue)));
    }

    private static void SessionGolden()
    {
        Console.WriteLine("SessionState (null normalisation):");
        var path = Path.Combine(Path.GetTempPath(), "sod2-char-session-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path,
                "{\"ModifiedMaps\":null,\"History\":null,\"SelectedNames\":null," +
                "\"FavoriteMaps\":null,\"FavoriteObjects\":null,\"Language\":\"..\\\\evil\"}");
            var s = SessionState.Load(path);
            Check("null lists normalised",
                s.ModifiedMaps is { Count: 0 } && s.History is { Count: 0 }
                && s.SelectedNames is { Count: 0 } && s.FavoriteMaps is { Count: 0 }
                && s.FavoriteObjects is { Count: 0 });
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    private static void UpdateGolden()
    {
        Console.WriteLine("UpdateChecker:");
        Check("prerelease normalised", UpdateChecker.ParseVersion("v0.7.2-beta") == new Version(0, 7, 2));
        Check("newer detected", UpdateChecker.IsNewer("0.8.0", new Version(0, 7, 4)));
    }

    // Characterization of the services extracted in phase 2. These cannot observe MainForm
    // call sites (WinForms), but they pin the service semantics those call sites rely on.
    private static void ExtractedServicesChecks()
    {
        Console.WriteLine("Extracted services (pure semantics):");
        PlayerMapLocatorChecks();
        ObjectFilterQueryChecks();
        FavoritesServiceChecks();
        MapDisplayHelpersChecks();
        EditHistoryServiceChecks();
        UmapEditPatchChecks();
        SetMapServiceChecks();
        LegendBuilderChecks();
    }

    private static void LegendBuilderChecks()
    {
        Console.WriteLine("LegendBuilder (pure semantics):");
        var objects = new[]
        {
            new MapObject { Name = "Z1", ClassName = "Zombie_Controller_C" },
            new MapObject { Name = "Z2", ClassName = "Zombie_Heavy_C" },
            new MapObject { Name = "V1", ClassName = "Vehicle_SUV_C" },
            new MapObject { Name = "C1", ClassName = "SupplyCrate_C" },
        };
        var groups = LegendBuilder.Build(objects);
        var descending = true;
        for (var i = 1; i < groups.Count; i++)
            if (groups[i - 1].Count < groups[i].Count) { descending = false; break; }
        Check("LegendBuilder.Build groups by category + descending count",
            groups.Count == 3
            && descending
            && groups[0] == new LegendGroup("Zombies / Enemies", 2)
            && groups.Any(g => g == new LegendGroup("Vehicles", 1))
            && groups.Any(g => g == new LegendGroup("Loot / Containers", 1)),
            $"groups={string.Join(" | ", groups.Select(g => $"{g.Category}:{g.Count}"))}");

        var empty = LegendBuilder.Build(Array.Empty<MapObject>());
        Check("LegendBuilder.Build empty input -> no groups", empty.Count == 0, $"count={empty.Count}");
    }

    private sealed class TileOffsets : IWorldTileOffsetSource
    {
        private readonly Dictionary<string, (int X, int Y)> _offsets = new(StringComparer.Ordinal);

        public TileOffsets Add(string path, int x, int y)
        {
            _offsets[path] = (x, y);
            return this;
        }

        public bool TryGetWorldTileOffset(string mapPath, out int offsetXCm, out int offsetYCm)
        {
            if (_offsets.TryGetValue(mapPath, out var v))
            {
                offsetXCm = v.X;
                offsetYCm = v.Y;
                return true;
            }
            offsetXCm = 0;
            offsetYCm = 0;
            return false;
        }
    }

    private static void PlayerMapLocatorChecks()
    {
        var directPaths = new[]
        {
            "StateOfDecay2/Content/maps/faustite/f/faustite_x2_y3.umap",
            "StateOfDecay2/Content/maps/faustite/f/faustite_x9_y9.umap",
        };
        var direct = PlayerMapLocator.FindBestMap(
            new PlayerBreadcrumb(0f, 0f, 0f, "faustite_x2_y3_SomeActor"), directPaths, new TileOffsets());

        var inferPaths = new[]
        {
            "StateOfDecay2/Content/maps/faustite/f/faustite_x1_y1.umap",
            "StateOfDecay2/Content/maps/faustite/f/faustite_x2_y3.umap",
        };
        var offsets = new TileOffsets().Add(inferPaths[0], 0, 0).Add(inferPaths[1], 80000, 180000);
        var inferred = PlayerMapLocator.FindBestMap(
            new PlayerBreadcrumb(100000f, 200000f, 0f, "faustite_region_map"), inferPaths, offsets);
        Check("PlayerMapLocator direct name match + region inference via offsets",
            direct == directPaths[0] && inferred == inferPaths[1],
            $"direct={direct ?? "<null>"} inferred={inferred ?? "<null>"}");
    }

    private static void PlayerMapLocatorContainmentChecks()
    {
        // 1. Repro: local in x2_y1 is out-of-tile on Y (negative), but old tolerance accepted it;
        // x2_y2 actually contains the position. Containment must win.
        var reproPaths = new[]
        {
            "StateOfDecay2/Content/maps/amethyst/a/amethyst_x2_y1.umap",
            "StateOfDecay2/Content/maps/amethyst/a/amethyst_x2_y2.umap",
        };
        var reproOffsets = new TileOffsets()
            .Add(reproPaths[0], -99200, 99200)
            .Add(reproPaths[1], -99200, 49600);
        var repro = PlayerMapLocator.FindBestMap(
            new PlayerBreadcrumb(-84611.56f, 89751.40f, 3016.91f, "amethyst"),
            reproPaths, reproOffsets);
        Check("PlayerMapLocator containment repro -> selects x2_y2 (contained) over x2_y1",
            repro == reproPaths[1],
            $"got={repro ?? "<null>"}");

        // 2. Direct name match still has priority over containment/offset inference.
        var direct = PlayerMapLocator.FindBestMap(
            new PlayerBreadcrumb(-84611.56f, 89751.40f, 3016.91f, "SomePrefix_amethyst_x2_y1_Suffix"),
            reproPaths, reproOffsets);
        Check("PlayerMapLocator direct name match still has priority over containment",
            direct == reproPaths[0],
            $"got={direct ?? "<null>"}");

        // 3. Containment wins even when a tolerance-only candidate is closer to its origin.
        var tolCloserPaths = new[]
        {
            "StateOfDecay2/Content/maps/amethyst/a/amethyst_x0_y0.umap",
            "StateOfDecay2/Content/maps/amethyst/a/amethyst_x1_y1.umap",
        };
        var tolCloserOffsets = new TileOffsets()
            .Add(tolCloserPaths[0], 150, 150)   // local (-50,-50): in tolerance, closer
            .Add(tolCloserPaths[1], 0, 0);       // local (100,100): contained, farther
        var tolCloser = PlayerMapLocator.FindBestMap(
            new PlayerBreadcrumb(100f, 100f, 0f, "amethyst"),
            tolCloserPaths, tolCloserOffsets);
        Check("PlayerMapLocator containment wins over closer in-tolerance candidate",
            tolCloser == tolCloserPaths[1],
            $"got={tolCloser ?? "<null>"}");

        // 4. No contained tile -> fallback to old tolerance heuristic.
        var fallbackPaths = new[]
        {
            "StateOfDecay2/Content/maps/amethyst/a/amethyst_x0_y0.umap",
            "StateOfDecay2/Content/maps/amethyst/a/amethyst_x1_y1.umap",
        };
        var fallbackOffsets = new TileOffsets()
            .Add(fallbackPaths[0], 0, 0)
            .Add(fallbackPaths[1], 1000, 1000);
        var fallback = PlayerMapLocator.FindBestMap(
            new PlayerBreadcrumb(-50f, -50f, 0f, "amethyst"),
            fallbackPaths, fallbackOffsets);
        Check("PlayerMapLocator no contained tile -> fallback to old tolerance heuristic",
            fallback == fallbackPaths[0],
            $"got={fallback ?? "<null>"}");

        // 5. Determinism: multiple contained tiles with same dist -> ordinal path.
        var tiePaths = new[]
        {
            "StateOfDecay2/Content/maps/amethyst/a/amethyst_x9_y9.umap",
            "StateOfDecay2/Content/maps/amethyst/a/amethyst_x0_y0.umap",
        };
        var tieOffsets = new TileOffsets()
            .Add(tiePaths[0], 0, 0)
            .Add(tiePaths[1], 0, 0);
        var tie = PlayerMapLocator.FindBestMap(
            new PlayerBreadcrumb(100f, 100f, 0f, "amethyst"),
            tiePaths, tieOffsets);
        Check("PlayerMapLocator contained tie -> ordinal path wins",
            tie == tiePaths[1],
            $"got={tie ?? "<null>"}");

        // 6. Tile extent constant is the real tile size in cm.
        Check("PlayerMapLocator.TileExtentCm == 49600",
            PlayerMapLocator.TileExtentCm == 49600,
            $"got={PlayerMapLocator.TileExtentCm}");
    }

    private static void ObjectFilterQueryChecks()
    {
        var byName = new MapObject { Name = "Alpha_Zombie", ClassName = "StaticMeshActor" };
        var byClass = new MapObject { Name = "Beta", ClassName = "Zombie_Controller_C" };
        var byComponent = new MapObject { Name = "Gamma", ClassName = "StaticMeshActor", ComponentClass = "ZombieMeshComponent" };
        var byMesh = new MapObject { Name = "Delta", ClassName = "StaticMeshActor", MeshPath = "/Game/Zombie/Mesh" };
        var other = new MapObject { Name = "Other", ClassName = "PrefabActor" };
        var objects = new[] { byName, byClass, byComponent, byMesh, other };

        var text = ObjectFilterQuery.Apply(objects, "zOmBiE", false, null);
        Check("ObjectFilterQuery text filter (name/class/component/mesh, case-insensitive)",
            text.Visible.Count == 4
            && text.Visible.Contains(byName) && text.Visible.Contains(byClass)
            && text.Visible.Contains(byComponent) && text.Visible.Contains(byMesh)
            && !text.Visible.Contains(other), $"visible={text.Visible.Count}");

        var fav = ObjectFilterQuery.Apply(objects, null, true, o => o == byMesh);

        var house = new MapObject { Name = "house_01c_damp_prefab_26", ClassName = "PrefabActor" };
        var garage = new MapObject { Name = "garage_01_prefab", ClassName = "PrefabActor" };
        var zombie = new MapObject { Name = "Zombie", ClassName = "Zombie_C" };
        var withHouse = ObjectFilterQuery.Apply(new[] { house, garage, zombie }, null, false, null);
        var withoutHouse = ObjectFilterQuery.Apply(new[] { garage, zombie }, null, false, null);
        Check("ObjectFilterQuery favoritesOnly + house detection/fallback",
            fav.Visible.Count == 1 && fav.Visible[0] == byMesh
            && !withHouse.HouseFallback && withHouse.HouseObjects.Count == 1 && withHouse.HouseObjects.Contains(house)
            && withoutHouse.HouseFallback && withoutHouse.HouseObjects.Count == 1
            && withoutHouse.HouseObjects.Contains(garage),
            $"fav={fav.Visible.Count} with={withHouse.HouseObjects.Count}/{withHouse.HouseFallback} " +
            $"without={withoutHouse.HouseObjects.Count}/{withoutHouse.HouseFallback}");
    }

    private static void FavoritesServiceChecks()
    {
        var maps = new List<string>();
        FavoritesService.SetMapFavorite(maps, "a.umap", true);
        FavoritesService.SetMapFavorite(maps, "a.umap", true);
        FavoritesService.SetMapFavorite(maps, "b.umap", true);
        FavoritesService.SetMapFavorite(maps, "b.umap", false);

        var key = FavoritesService.ObjectKey("a.umap", "Zombie");
        var favorites = new List<string>();
        FavoritesService.SetObjectFavorite(favorites, key, true);
        FavoritesService.SetObjectFavorite(favorites, key, true);
        FavoritesService.SetObjectFavorite(favorites, FavoritesService.ObjectKey("a.umap", "Other"), true);
        FavoritesService.SetObjectFavorite(favorites, FavoritesService.ObjectKey("a.umap", "Other"), false);
        Check("FavoritesService key format + add/remove semantics (Ordinal contains)",
            key == "a.umap|Zombie" && maps.Count == 1 && maps[0] == "a.umap"
            && FavoritesService.ContainsMap(maps, "a.umap") && !FavoritesService.ContainsMap(maps, "b.umap")
            && favorites.Count == 1 && favorites[0] == key
            && FavoritesService.IsObjectFavorite(favorites, "a.umap", "Zombie")
            && !FavoritesService.IsObjectFavorite(favorites, "a.umap", "Other"),
            $"maps={string.Join(",", maps)} objects={string.Join(",", favorites)}");

        var entries = FavoritesService.BuildEntries(
            new[] { "b.umap", "a.umap", "a.umap", " ", "" },
            new[] { "m.umap|Zed", "m.umap|Alpha", "m.umap|Alpha", "badkey", "|x", "x|" });
        var sorted = true;
        for (var i = 1; i < entries.Count; i++)
        {
            var c = string.Compare(entries[i - 1].Display, entries[i].Display, StringComparison.CurrentCultureIgnoreCase);
            if (c == 0) c = string.Compare(entries[i - 1].Key, entries[i].Key, StringComparison.OrdinalIgnoreCase);
            if (c > 0) { sorted = false; break; }
        }
        Check("FavoritesService BuildEntries distinct/sort/display/key",
            entries.Count == 4 && sorted
            && entries.Any(e => e.Display == "🗺 a.umap" && e.Key == "a.umap" && e.IsMap)
            && entries.Any(e => e.Display == "🗺 b.umap" && e.Key == "b.umap" && e.IsMap)
            && entries.Any(e => e.Display == "📍 Alpha (m.umap)" && e.Key == "m.umap|Alpha" && !e.IsMap)
            && entries.Any(e => e.Display == "📍 Zed (m.umap)" && e.Key == "m.umap|Zed" && !e.IsMap),
            $"count={entries.Count} sorted={sorted}");
    }

    private static void MapDisplayHelpersChecks()
    {
        var compass = MapDisplayHelpers.CompassDirection(new PointF(0f, 0f)) == "–"
            && MapDisplayHelpers.CompassDirection(new PointF(10f, 0f)) == "N"
            && MapDisplayHelpers.CompassDirection(new PointF(0f, 10f)) == "O"
            // 22.5° bucket boundary and its half-bucket (11.25°) midpoint: lround/AwayFromZero
            // tips the tie to the next compass name; just below it stays at the previous one.
            && MapDisplayHelpers.CompassDirection(
                new PointF(1f, (float)Math.Tan(22.5 * Math.PI / 180.0))) == "NNO"
            && MapDisplayHelpers.CompassDirection(
                new PointF(1f, MathF.BitIncrement((float)Math.Tan(11.25 * Math.PI / 180.0)))) == "NNO"
            && MapDisplayHelpers.CompassDirection(new PointF(1f, 0.194f)) == "N";
        var tile = MapDisplayHelpers.TileNameFromPath(
            "StateOfDecay2/Content/maps/faustite/f/faustite_x3_y2_LOD1.umap");
        var site = new TgcPatcher.SiteBox
        {
            Guid = "abcdef1234567890",
            SiteType = "House",
            Tags = new[] { "Outpostable" },
        };
        var plainSite = new TgcPatcher.SiteBox { Guid = "deadbeef" };
        Check("MapDisplayHelpers compass/midpoint + LOD tile name + site label",
            compass
            && tile == "faustite_x3_y2"
            && MapDisplayHelpers.TileNameFromPath("maps/faustite/f/faustite_x2_y3.umap") == "faustite_x2_y3"
            && MapDisplayHelpers.SiteLabelCore(site) == "OUT House (abcdef12)"
            && MapDisplayHelpers.SiteLabelCore(plainSite) == "Site (deadbeef)",
            $"tile={tile} site={MapDisplayHelpers.SiteLabelCore(site)} " +
            $"22.5={MapDisplayHelpers.CompassDirection(new PointF(1f, (float)Math.Tan(22.5 * Math.PI / 180.0)))} " +
            $"11.25+={MapDisplayHelpers.CompassDirection(new PointF(1f, MathF.BitIncrement((float)Math.Tan(11.25 * Math.PI / 180.0))))}");

        Check("MapDisplayHelpers.SiteSelectionStatus outpostable tag + exact format",
            MapDisplayHelpers.SiteSelectionStatus("HomeSite", true, 12)
            == "site HomeSite (outpostable) selected: 12 object(s) in the tile. Drag in Move mode to relocate; 'Export mod .pak' writes map + tgc patch so the claim follows."
            && MapDisplayHelpers.SiteSelectionStatus("CellTower", false, 0)
            == "site CellTower selected: 0 object(s) in the tile. Drag in Move mode to relocate; 'Export mod .pak' writes map + tgc patch so the claim follows.",
            MapDisplayHelpers.SiteSelectionStatus("HomeSite", true, 12));
    }

    private static void EditHistoryServiceChecks()
    {
        var now = new DateTime(2026, 12, 1, 13, 5, 7);
        var history = new List<string>();
        var line = EditHistoryService.Append(history, "move", "x=1", now);
        var full = Enumerable.Range(0, 200).Select(i => "old" + i).ToList();
        var capped = EditHistoryService.Append(full, "delete", "obj", now);
        Check("EditHistoryService.Append format + cap 200 (RemoveAt(0))",
            line == "13:05:07  move: x=1" && history.Count == 1 && history[0] == line
            && capped == "13:05:07  delete: obj" && full.Count == 200
            && full[0] == "old1" && full[^1] == capped,
            $"line={line} capCount={full.Count} first={full[0]}");
    }

    private static void UmapEditPatchChecks()
    {
        var data = new byte[48];
        BitConverter.GetBytes(1f).CopyTo(data, 4);
        BitConverter.GetBytes(2f).CopyTo(data, 8);
        BitConverter.GetBytes(3f).CopyTo(data, 12);
        // deleted object component: location (100,200,300) + sentinel rotation/scale bytes
        BitConverter.GetBytes(100f).CopyTo(data, 24);
        BitConverter.GetBytes(200f).CopyTo(data, 28);
        BitConverter.GetBytes(300f).CopyTo(data, 32);
        for (var i = 36; i < 48; i++) data[i] = (byte)(0x40 + (i - 36)); // non-zero sentinel

        var moved = new MapObject
        {
            Name = "Moved", HasTransform = true,
            OrigX = 1f, OrigY = 2f, OrigZ = 3f,
            ComponentSerialOffset = 4, ComponentSerialSize = 12,
            X = 10f, Y = 20f, Z = 30f, Edited = true,
        };
        var deleted = new MapObject
        {
            Name = "Deleted", HasTransform = true,
            OrigX = 100f, OrigY = 200f, OrigZ = 300f,
            ComponentSerialOffset = 24, ComponentSerialSize = 24,
            X = 999f, Y = 999f, Z = 999f, Edited = true, // must NOT be move-patched
            Deleted = true,
        };
        var applied = UmapEditPatchService.ApplyEdits(data, new[] { moved, deleted }, Array.Empty<MapObject>());
        var sentinelIntact = true;
        for (var i = 36; i < 48; i++) if (data[i] != (byte)(0x40 + (i - 36))) sentinelIntact = false;

        var noTransform = new MapObject { Name = "NoTransform", Edited = true };
        var failed = UmapEditPatchService.ApplyEdits(new byte[16], new[] { noTransform }, Array.Empty<MapObject>());
        Check("UmapEditPatchService.ApplyEdits move + delete/hide (no erase, no move-on-deleted)",
            applied.Carried == 0 && applied.Failures.Count == 0 && applied.Warnings.Count == 0
            && BitConverter.ToSingle(data, 4) == 10f && BitConverter.ToSingle(data, 8) == 20f
            && BitConverter.ToSingle(data, 12) == 30f
            && BitConverter.ToSingle(data, 24) == 100f && BitConverter.ToSingle(data, 28) == 200f
            && BitConverter.ToSingle(data, 32) == UmapPatcher.DeleteFarAwayCm
            && sentinelIntact
            && failed.Failures.Count == 1 && failed.Failures[0].Contains("no transform", StringComparison.Ordinal),
            $"carried={applied.Carried} failures={applied.Failures.Count} warnings={applied.Warnings.Count} " +
            $"del=({BitConverter.ToSingle(data, 24)},{BitConverter.ToSingle(data, 28)},{BitConverter.ToSingle(data, 32)}) sentinel={sentinelIntact} bad={failed.Failures.Count}");
    }

    private static void DeleteHideChecks()
    {
        Console.WriteLine("DeleteHide (pure semantics):");

        // 1. PatchHideFarAway replaces only XYZ, leaves surrounding bytes intact.
        var data = new byte[32];
        for (var i = 0; i < data.Length; i++) data[i] = (byte)(0xA0 + i);
        BitConverter.GetBytes(10f).CopyTo(data, 8);  // X
        BitConverter.GetBytes(20f).CopyTo(data, 12); // Y
        BitConverter.GetBytes(30f).CopyTo(data, 16); // Z
        var before = (byte[])data.Clone();
        var obj = new MapObject
        {
            Name = "HideMe", HasTransform = true,
            OrigX = 10f, OrigY = 20f, OrigZ = 30f,
            ComponentSerialOffset = 4, ComponentSerialSize = 24,
        };
        var r = UmapPatcher.PatchHideFarAway(data, obj, 10f, 20f, -500f);
        var onlyXyzChanged = true;
        for (var i = 0; i < data.Length; i++)
        {
            var inXyz = i >= 8 && i < 20;
            if (inXyz) continue;
            if (data[i] != before[i]) { onlyXyzChanged = false; break; }
        }
        Check("PatchHideFarAway replaces only XYZ, keeps surrounding bytes intact",
            r.Error.Length == 0 && r.Hits == 1 && r.FirstOffset == 8
            && BitConverter.ToSingle(data, 8) == 10f
            && BitConverter.ToSingle(data, 12) == 20f
            && BitConverter.ToSingle(data, 16) == -500f
            && onlyXyzChanged,
            $"err={r.Error} hits={r.Hits} off={r.FirstOffset} xyz=({BitConverter.ToSingle(data, 8)},{BitConverter.ToSingle(data, 12)},{BitConverter.ToSingle(data, 16)}) intact={onlyXyzChanged}");

        // 2. Multi-hit behavior like PatchFloats (all hits) + warning.
        var data2 = new byte[48];
        BitConverter.GetBytes(1f).CopyTo(data2, 4);
        BitConverter.GetBytes(2f).CopyTo(data2, 8);
        BitConverter.GetBytes(3f).CopyTo(data2, 12);
        BitConverter.GetBytes(1f).CopyTo(data2, 24);
        BitConverter.GetBytes(2f).CopyTo(data2, 28);
        BitConverter.GetBytes(3f).CopyTo(data2, 32);
        var obj2 = new MapObject
        {
            Name = "Multi", HasTransform = true,
            OrigX = 1f, OrigY = 2f, OrigZ = 3f,
            ComponentSerialOffset = 0, ComponentSerialSize = 48,
        };
        var r2 = UmapPatcher.PatchHideFarAway(data2, obj2, 1f, 2f, UmapPatcher.DeleteFarAwayCm);
        Check("PatchHideFarAway multi-hit patches all and warns",
            r2.Error.Length == 0 && r2.Hits == 2 && r2.Warning.Contains("2", StringComparison.Ordinal)
            && BitConverter.ToSingle(data2, 12) == UmapPatcher.DeleteFarAwayCm
            && BitConverter.ToSingle(data2, 32) == UmapPatcher.DeleteFarAwayCm
            && BitConverter.ToSingle(data2, 4) == 1f && BitConverter.ToSingle(data2, 24) == 1f,
            $"err={r2.Error} hits={r2.Hits} warn={r2.Warning}");

        // 3. Pattern not found -> Error, data unchanged (no zeroing).
        var data3 = new byte[24];
        for (var i = 0; i < data3.Length; i++) data3[i] = 0x5A;
        var before3 = (byte[])data3.Clone();
        var obj3 = new MapObject
        {
            Name = "Missing", HasTransform = true,
            OrigX = 77f, OrigY = 88f, OrigZ = 99f,
            ComponentSerialOffset = 0, ComponentSerialSize = 24,
        };
        var r3 = UmapPatcher.PatchHideFarAway(data3, obj3, 0f, 0f, -1f);
        var unchanged3 = true;
        for (var i = 0; i < data3.Length; i++) if (data3[i] != before3[i]) { unchanged3 = false; break; }
        Check("PatchHideFarAway pattern not found -> error, data unchanged (no zeroing)",
            r3.Error.Contains("pattern not found", StringComparison.OrdinalIgnoreCase)
            && r3.Hits == 0 && unchanged3,
            $"err={r3.Error} hits={r3.Hits} unchanged={unchanged3}");

        // 4. HasTransform=false -> error.
        var data4 = new byte[16];
        var r4 = UmapPatcher.PatchHideFarAway(data4, new MapObject { Name = "NoT", HasTransform = false }, 0, 0, 0);
        Check("PatchHideFarAway HasTransform=false -> error",
            r4.Error.Contains("no transform", StringComparison.OrdinalIgnoreCase) && r4.Hits == 0,
            $"err={r4.Error}");

        // 5. ComponentSerialSize out-of-bounds -> error.
        var data5 = new byte[16];
        var obj5 = new MapObject
        {
            Name = "Oob", HasTransform = true,
            OrigX = 1f, OrigY = 2f, OrigZ = 3f,
            ComponentSerialOffset = 8, ComponentSerialSize = 100,
        };
        var r5 = UmapPatcher.PatchHideFarAway(data5, obj5, 0, 0, 0);
        Check("PatchHideFarAway out-of-bounds range -> error",
            r5.Error.Contains("out of bounds", StringComparison.OrdinalIgnoreCase) && r5.Hits == 0,
            $"err={r5.Error}");

        // 6. Constant.
        Check("DeleteFarAwayCm constant is -5_000_000f",
            UmapPatcher.DeleteFarAwayCm == -5_000_000f,
            $"value={UmapPatcher.DeleteFarAwayCm}");
    }

    // Services extracted from the SetMap/Pak code paths. PakExportPaths.Resolve needs a real
    // DefaultFileProvider, so only its WinForms-free companions are pinned here (StripMount is
    // already covered by the pak golden above).
    private static void SetMapServiceChecks()
    {
        Console.WriteLine("SetMap/Pak services (pure semantics):");
        var mapPath = "maps/faustite/faustite/faustite_x2_y3.umap";

        var boxes = new[]
        {
            new TgcPatcher.SiteBox { Guid = "11112222", SiteType = "Zombie", Tile = "faustite_x2_y3" },
            new TgcPatcher.SiteBox { Guid = "33334444", SiteType = "House", Tags = new[] { "Outpostable" }, Tile = "faustite_x4_y5" },
            new TgcPatcher.SiteBox { Guid = "55556666", SiteType = "Ghost", Tile = "" },
            new TgcPatcher.SiteBox { Guid = "77778888", SiteType = "Missing", Tile = "trumbull_x9_y9" },
        };
        var mapPaths = new[]
        {
            "/maps/faustite/faustite/faustite_x2_y3.umap",
            "/maps/faustite/faustite/faustite_x4_y5.umap",
            "/maps/trumbull/trumbull/trumbull_x1_y1.umap",
        };
        var region = SiteEntryBuilder.BuildForRegion(boxes, mapPaths);
        var sorted = region.Count == 2 && string.Compare(
            region[0].Label.StartsWith("OUT ", StringComparison.Ordinal) ? region[0].Label[4..] : region[0].Label,
            region[1].Label.StartsWith("OUT ", StringComparison.Ordinal) ? region[1].Label[4..] : region[1].Label,
            StringComparison.OrdinalIgnoreCase) < 0;
        Check("SiteEntryBuilder.BuildForRegion tile path/label prefix/sort/skip",
            sorted
            && region[0].Label == "OUT House (33334444)  @ faustite_x4_y5"
            && region[0].Tile == "/maps/faustite/faustite/faustite_x4_y5.umap" && region[0].Index == 1
            && region[1].Label == "Zombie (11112222)  @ faustite_x2_y3"
            && region[1].Tile == "/maps/faustite/faustite/faustite_x2_y3.umap" && region[1].Index == 0,
            $"count={region.Count} labels={string.Join(" | ", region.Select(e => e.Label))}");

        var siteIn = new TgcPatcher.SiteBox
        {
            Guid = "aabbccdd", SiteType = "House", Tags = new[] { "Outpostable" },
            Tile = "faustite_x2_y3", X = 100000f, Y = 200000f, ExtentX = 5000f, ExtentY = 5000f,
        };
        var siteEmpty = new TgcPatcher.SiteBox
        {
            Guid = "eeff0011", SiteType = "Garage", Tile = "faustite_x2_y3",
            X = 102000f, Y = 200000f, ExtentX = 10f, ExtentY = 10f,
        };
        var siteOtherTile = new TgcPatcher.SiteBox
        {
            Guid = "22334455", SiteType = "Tower", Tile = "faustite_x9_y9",
            X = 100000f, Y = 200000f, ExtentX = 5000f, ExtentY = 5000f,
        };
        var tileObjects = new[]
        {
            new MapObject { Name = "Inside", HasTransform = true, X = 101000f, Y = 200000f },
            new MapObject { Name = "NoTransform", X = 101000f, Y = 200000f },
            new MapObject { Name = "Deleted", HasTransform = true, Deleted = true, X = 101000f, Y = 200000f },
        };
        var tile = SiteEntryBuilder.BuildForTile(
            new[] { siteIn, siteEmpty, siteOtherTile }, tileObjects, "faustite_x2_y3", 0f, 0f);
        Check("SiteEntryBuilder.BuildForTile label/count + empty box/other tile skip",
            tile.Count == 1 && tile[0].Label == "OUT House (aabbccdd)  1 obj"
            && tile[0].Index == 0 && tile[0].Tile == "",
            $"count={tile.Count} labels={string.Join(" | ", tile.Select(e => e.Label))}");

        var withoutBg = MapStatusBuilder.Build(new MapStatusInput(
            mapPath, 12, 345, 2, 1234, "Faustite", "bg_faustite",
            false, 0f, 0f, false, 0f, 0f, 0f, 0f, "boom"));
        var withoutError = MapStatusBuilder.Build(new MapStatusInput(
            mapPath, 12, 345, 2, 1234, "Faustite", "bg_faustite",
            false, 0f, 0f, false, 0f, 0f, 0f, 0f, null));
        Check("MapStatusBuilder.Build without bg map: objects/background/ERROR suffix",
            withoutBg.StartsWith(
                "map: faustite_x2_y3.umap  |  345 Objekte  |  Hintergrund: Faustite (bg_faustite)",
                StringComparison.Ordinal)
            && withoutBg.EndsWith("  |  ERROR: boom", StringComparison.Ordinal)
            && !withoutBg.Contains("WorldRect", StringComparison.Ordinal)
            && !withoutError.Contains("ERROR:", StringComparison.Ordinal),
            $"withError={withoutBg} noError={withoutError}");

        var withBg = MapStatusBuilder.Build(new MapStatusInput(
            mapPath, 12, 42, -3, 42, "Faustite", "bg_faustite",
            true, 12300f, -67800f, true, -100f, 200f, 300f, 400f, null));
        Check("MapStatusBuilder.Build with bg map: WorldRect/offset/negative failure clamp",
            withBg.Contains("exports: 12  objects: 42", StringComparison.Ordinal)
            && withBg.Contains("without position: 0", StringComparison.Ordinal)
            && withBg.Contains("WorldRect X -100..200 Y 300..400", StringComparison.Ordinal)
            && withBg.Contains("Verankerung: automatisch (Tile-Offset 123,-678 m)", StringComparison.Ordinal)
            && !withBg.Contains("ERROR:", StringComparison.Ordinal)
            && !withBg.Contains("kein Kachel-Offset", StringComparison.Ordinal),
            $"status={withBg}");

        var noOffset = MapStatusBuilder.Build(new MapStatusInput(
            mapPath, 12, 42, 0, 42, "Faustite", "bg_faustite",
            false, 0f, 0f, true, -100f, 200f, 300f, 400f, null));
        Check("MapStatusBuilder.Build bg map without tile offset: hint",
            noOffset.Contains("Verankerung: automatisch", StringComparison.Ordinal)
            && !noOffset.Contains("Tile-Offset", StringComparison.Ordinal)
            && noOffset.Contains("kein Kachel-Offset (kein WorldTileInfo)", StringComparison.Ordinal),
            $"status={noOffset}");
    }

    // Services extracted after phase 2. PakExportPaths.Resolve needs a real DefaultFileProvider
    // (PakWriter.StripMount is already pinned by the pak golden), so it is deliberately not
    // characterized here. All checks below are WinForms-free and need no game installation.
    private static void RemainingServiceChecks()
    {
        Console.WriteLine("Remaining extracted services (pure semantics):");
        MapTreeGroupingChecks();
        MapPathCatalogChecks();
        PakSelectionChecks();
        PakEntryPreserverChecks();
        SessionMapperChecks();
        SessionLayoutChecks();
        SelectionNameCollectorChecks();
        ExportIssueReporterChecks();
        ExportSummaryBuilderChecks();
        PatchServiceNoOpChecks();
        SitesUmapPatchServiceChecks();
        SitePakEntryBuilderChecks();
        EditJournalChecks();
    }

    private static void MapTreeGroupingChecks()
    {
        var paths = new[]
        {
            "/maps/faustite/f/faustite_x2_y3.umap",    // Trumbull Valley
            "/maps/unknown/f/unknown_x9_y9.umap",      // Other fallback
            "/maps/basalt/b/basalt_x1_y1.umap",        // Drucker County
            "/maps/copper/c/copper_x1_y1.umap",        // Meagher Valley
        };
        var groups = MapTreeGrouping.Build(paths, null);
        var keys = string.Join(",", groups.Select(g => g.Key));
        Check("MapTreeGrouping.Build region order/Other fallback/no empty groups",
            keys == "trumbull-valley,drucker-county,meagher-valley,__other__"
            && groups.All(g => g.Maps.Count > 0)
            && groups[0].Maps.Single() == paths[0]
            && groups[3].IsOther && groups[3].Label == "Other"
            && groups[3].Maps.Single() == paths[1],
            $"keys={keys}");

        var filtered = MapTreeGrouping.Build(paths, " BASALT ");
        var noMatch = MapTreeGrouping.Build(paths, "does-not-exist");
        Check("MapTreeGrouping.Build trim/case-insensitive filter + no match",
            filtered.Count == 1 && filtered[0].Key == "drucker-county"
            && filtered[0].Maps.Single() == paths[2] && noMatch.Count == 0,
            $"filtered={string.Join(",", filtered.Select(g => g.Key))} noMatch={noMatch.Count}");
    }

    private static void MapPathCatalogChecks()
    {
        var dupes = new[]
        {
            "StateOfDecay2/Content/maps/b/b_x3_y3.umap",
            "StateOfDecay2/Content/maps/b/b_x3_y3.umap",
            "StateOfDecay2/Content/maps/A/a_x1_y1.UMAP",
            "StateOfDecay2/Content/maps/a/a_x1_y1.umap", // same entry, other casing
            "StateOfDecay2/Content/maps/b/b_x3_y3_LOD/b_x3_y3_LOD1.umap", // distinct: kept
        };
        var catalog = MapPathCatalog.Collect(dupes);
        Check("MapPathCatalog: exact/case-insensitive duplicates collapse, distinct LOD kept, sorted",
            catalog.Count == 3
            && catalog[0] == "StateOfDecay2/Content/maps/A/a_x1_y1.UMAP"
            && catalog[1] == "StateOfDecay2/Content/maps/b/b_x3_y3.umap"
            && catalog[2] == "StateOfDecay2/Content/maps/b/b_x3_y3_LOD/b_x3_y3_LOD1.umap",
            $"count={catalog.Count} [{string.Join(" | ", catalog)}]");

        var mixed = new string?[] { null, "", "readme.txt", "maps/x.umap", null };
        var filtered = MapPathCatalog.Collect(mixed!);
        Check("MapPathCatalog: null/empty/non-umap keys ignored",
            filtered.Count == 1 && filtered[0] == "maps/x.umap",
            $"count={filtered.Count}");

        Check("MapPathCatalog: empty input yields empty catalog",
            MapPathCatalog.Collect(Array.Empty<string>()).Count == 0,
            "expected 0");
    }

    private static void PakSelectionChecks()
    {
        Console.WriteLine("PakSelection:");
        var baseOnly = new[] { new PakCandidate("pakchunk004200-WindowsNoEditor.pak", 3) };
        Check("single base candidate selected",
            PakSelection.SelectBest(baseOnly)?.Name == "pakchunk004200-WindowsNoEditor.pak");

        var patchWins = new[]
        {
            new PakCandidate("pakchunk004200-WindowsNoEditor.pak", 3),
            new PakCandidate("pakchunk004200-WindowsNoEditor_P.pak", 103),
        };
        Check("patch _P wins over base by ReadOrder",
            PakSelection.SelectBest(patchWins)?.Name == "pakchunk004200-WindowsNoEditor_P.pak");

        var tie = new[]
        {
            new PakCandidate("pakchunk004200-WindowsNoEditor.pak", 5),
            new PakCandidate("pakchunk004200-WindowsNoEditor_P.pak", 5),
        };
        Check("on ReadOrder tie, _P wins",
            PakSelection.SelectBest(tie)?.Name == "pakchunk004200-WindowsNoEditor_P.pak");

        var empty = Array.Empty<PakCandidate>();
        Check("empty candidate list -> null",
            PakSelection.SelectBest(empty) is null);

        Check("null candidate list -> null",
            PakSelection.SelectBest(null) is null);

        var higherRoBase = new[]
        {
            new PakCandidate("pakchunk004200-WindowsNoEditor_P.pak", 3),
            new PakCandidate("pakchunk004200-WindowsNoEditor.pak", 103),
        };
        Check("higher ReadOrder wins even if base",
            PakSelection.SelectBest(higherRoBase)?.Name == "pakchunk004200-WindowsNoEditor.pak");

        var overrideWins = new[]
        {
            new PakCandidate("pakchunk004200-WindowsNoEditor_P.pak", 103),
            new PakCandidate("mod_override.pak", 3, true),
        };
        Check("override pak wins even with lower ReadOrder",
            PakSelection.SelectBest(overrideWins)?.Name == "mod_override.pak");

        var twoPatches = new[]
        {
            new PakCandidate("pakchunk004200-WindowsNoEditor_P.pak", 103),
            new PakCandidate("pakchunk004200-WindowsNoEditor_P.pak", 203),
        };
        Check("multiple _P paks: higher ReadOrder wins",
            PakSelection.SelectBest(twoPatches)?.Name == "pakchunk004200-WindowsNoEditor_P.pak"
            && PakSelection.SelectBest(twoPatches) is not null);

        var patchOverBaseSameRo = new[]
        {
            new PakCandidate("pakchunk004200-WindowsNoEditor.pak", 7),
            new PakCandidate("pakchunk004200-WindowsNoEditor_P.pak", 7),
            new PakCandidate("pakchunk004200-WindowsNoEditor_P.pak", 7),
        };
        Check("multiple _P paks tie: _P selected (base not)",
            PakSelection.SelectBest(patchOverBaseSameRo)?.Name == "pakchunk004200-WindowsNoEditor_P.pak");
    }

    private static void PakEntryPreserverChecks()
    {
        Console.WriteLine("PakEntryPreserver:");
        static PakWriter.Entry E(string path) => new() { Path = path, Data = new byte[] { 1 } };
        var existing = new[] { E("maps/a.umap"), E("maps/b.umap"), E("maps/c.umap") };
        var incoming = new[] { E("maps/C.UMAP"), E("maps/d.umap") };
        var merged = PakEntryPreserver.Merge(existing, incoming);
        Check("PakEntryPreserver.Merge keeps untouched tiles and replaces edited ones case-insensitively",
            merged.Count == 4
            && merged.Select(e => e.Path).Contains("maps/a.umap")
            && merged.Select(e => e.Path).Contains("maps/b.umap")
            && merged.Select(e => e.Path).Contains("maps/C.UMAP")
            && merged.Select(e => e.Path).Contains("maps/d.umap")
            && !merged.Any(e => e.Path == "maps/c.umap"),
            $"paths={string.Join(",", merged.Select(e => e.Path))}");

        Check("PakEntryPreserver.Merge with empty existing returns incoming",
            PakEntryPreserver.Merge(Array.Empty<PakWriter.Entry>(), incoming).Count == 2,
            "expected 2");
        Check("PakEntryPreserver.Merge with null existing returns incoming",
            PakEntryPreserver.Merge(null, incoming).Count == 2,
            "expected 2");
        Check("PakEntryPreserver.Merge with empty incoming preserves all existing",
            PakEntryPreserver.Merge(existing, Array.Empty<PakWriter.Entry>()).Count == 3,
            "expected 3");
    }

    private static void SessionLayoutChecks()
    {
        // Layout persistence: ratios + visibility flags round-trip through SessionCaptureMapper.
        var session = new SessionStateData();
        var modified = new List<string>();
        var selected = new List<string>();
        SessionCaptureMapper.Apply(session, new SessionCapture(
            "C:\\game", null, null, modified, null, null, null, selected, null, null,
            42, 33, 50, true, false, true, true));
        Check("SessionCapture layout ratios/flags apply",
            session.OuterSplitRatio == 42 && session.LeftColumnSplitRatio == 33
            && session.ViewSplitRatio == 50 && session.ShowMaps == true
            && session.ShowObjectList == false && session.ShowLegend == true && session.View3D == true,
            $"outer={session.OuterSplitRatio} left={session.LeftColumnSplitRatio} view={session.ViewSplitRatio}");

        var defaults = new SessionStateData();
        SessionCaptureMapper.Apply(defaults, new SessionCapture(
            "C:\\game", null, null, new List<string>(), null, null, null, new List<string>(), null, null));
        Check("SessionCapture layout null keeps defaults",
            defaults.OuterSplitRatio == null && defaults.LeftColumnSplitRatio == null
            && defaults.ViewSplitRatio == null && defaults.ShowMaps == true
            && defaults.ShowObjectList == true && defaults.ShowLegend == false && defaults.View3D == false,
            $"outer={defaults.OuterSplitRatio} left={defaults.LeftColumnSplitRatio} view={defaults.ViewSplitRatio}");

        var clamped = new SessionStateData();
        SessionCaptureMapper.Apply(clamped, new SessionCapture(
            "C:\\game", null, null, new List<string>(), null, null, null, new List<string>(), null, null,
            150, -10, 0, null, null, null, null));
        Check("SessionCapture layout ratio clamp 0..100",
            clamped.OuterSplitRatio == 100 && clamped.LeftColumnSplitRatio == 0 && clamped.ViewSplitRatio == 0,
            $"outer={clamped.OuterSplitRatio} left={clamped.LeftColumnSplitRatio} view={clamped.ViewSplitRatio}");

        var path = Path.Combine(Path.GetTempPath(), "sod2-char-layout-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, "{\"OuterSplitRatio\":999,\"ShowMaps\":false}");
            var loaded = SessionState.Load(path);
            Check("SessionState.Load corrupt layout value no crash",
                loaded.OuterSplitRatio == 999 && loaded.ShowMaps == false,
                $"outer={loaded.OuterSplitRatio} maps={loaded.ShowMaps}");
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }

        var restored = SessionRestoreMapper.From(session);
        Check("SessionRestoreMapper layout snapshot",
            restored.OuterSplitRatio == 42 && restored.LeftColumnSplitRatio == 33
            && restored.ViewSplitRatio == 50 && restored.ShowMaps == true
            && restored.ShowObjectList == false && restored.ShowLegend == true && restored.View3D == true,
            $"outer={restored.OuterSplitRatio} left={restored.LeftColumnSplitRatio} view={restored.ViewSplitRatio}");
    }

    private static void SessionMapperChecks()
    {
        var session = new SessionStateData
        {
            BottomSplitHeight = 200, FavSplitDistance = 80, LastMapPath = "old.umap",
            SelectedNames = new List<string> { "old-selection" },
        };
        var modified = new List<string> { "a.umap" };
        var selected = new List<string> { "Zombie", "Crate" };
        SessionCaptureMapper.Apply(session, new SessionCapture(
            "C:\\game", "zombie", "faustite", modified, 345, null, null, selected, "Zombie"));

        var applied = !ReferenceEquals(session.ModifiedMaps, modified)
            && !ReferenceEquals(session.SelectedNames, selected)
            && session.LastGameDir == "C:\\game" && session.LastObjectFilter == "zombie"
            && session.LastMapFilter == "faustite"
            && session.ModifiedMaps.SequenceEqual(new[] { "a.umap" })
            && session.SelectedNames.SequenceEqual(new[] { "Zombie", "Crate" })
            && session.PrimarySelectedName == "Zombie"
            && session.BottomSplitHeight == 345 && session.FavSplitDistance == 80
            && session.LastMapPath == "old.umap";
        modified.Add("late.umap");
        selected.Clear();
        var isolated = session.ModifiedMaps.Count == 1 && session.SelectedNames.Count == 2;
        Check("SessionCaptureMapper.Apply nullable split/map fields + fresh list copies",
            applied && isolated,
            $"bottom={session.BottomSplitHeight} fav={session.FavSplitDistance} map={session.LastMapPath}");

        session.SelectedNames = null!; // JSON null, normalised by SessionState.Load
        var restored = SessionRestoreMapper.From(session);
        var nullListOk = restored.SelectedNames is { Count: 0 }
            && restored.LastGameDir == "C:\\game" && restored.LastMapFilter == "faustite"
            && restored.LastMapPath == "old.umap" && restored.PrimarySelectedName == "Zombie";
        session.SelectedNames = new List<string> { "x" };
        Check("SessionRestoreMapper.From null list -> empty + snapshot copy",
            nullListOk && restored.SelectedNames.Count == 0,
            $"selected={restored.SelectedNames.Count}");

        var session2 = new SessionStateData { LastPlayerSavePath = "old.sav" };
        SessionCaptureMapper.Apply(session2, new SessionCapture(
            "C:\\game", null, null, new List<string>(), null, null, null, new List<string>(), null, "C:\\saves\\Alpha.sav"));
        var restored2 = SessionRestoreMapper.From(session2);
        Check("SessionCaptureMapper.Apply + SessionRestoreMapper.From roundtrip LastPlayerSavePath (set)",
            session2.LastPlayerSavePath == "C:\\saves\\Alpha.sav"
            && restored2.LastPlayerSavePath == "C:\\saves\\Alpha.sav",
            $"session={session2.LastPlayerSavePath} restore={restored2.LastPlayerSavePath}");

        var session3 = new SessionStateData { LastPlayerSavePath = "keep?" };
        SessionCaptureMapper.Apply(session3, new SessionCapture(
            "C:\\game", null, null, new List<string>(), null, null, null, new List<string>(), null, null));
        var restored3 = SessionRestoreMapper.From(session3);
        Check("SessionCaptureMapper.Apply + SessionRestoreMapper.From roundtrip LastPlayerSavePath (null)",
            session3.LastPlayerSavePath == null && restored3.LastPlayerSavePath == null,
            $"session={session3.LastPlayerSavePath} restore={restored3.LastPlayerSavePath}");
    }

    private static void SelectionNameCollectorChecks()
    {
        var names = SelectionNameCollector.Collect(
            new MapObject?[]
            {
                new MapObject { Name = "Zombie" },
                null,
                new MapObject { Name = "Crate" },
                new MapObject { Name = "Zombie" },
            },
            new[]
            {
                "/maps/faustite/f/faustite_x2_y3.umap",
                "",
                "/maps/faustite/f/faustite_x1_y1.umap",
                "/maps/faustite/f/faustite_x2_y3.umap",
            });
        var expected = new[] { "Zombie", "Crate", "faustite_x2_y3.umap", "faustite_x1_y1.umap" };
        var text = SelectionNameCollector.ToClipboardText(names);
        var empty = SelectionNameCollector.Collect(Array.Empty<MapObject?>(), Array.Empty<string>());
        Check("SelectionNameCollector.Collect distinct/order/filename + NewLine clipboard",
            names.SequenceEqual(expected)
            && text == string.Join(Environment.NewLine, expected)
            && empty.Count == 0 && SelectionNameCollector.ToClipboardText(empty) == "",
            $"names={string.Join(" | ", names)}");
    }

    private static void ExportIssueReporterChecks()
    {
        var warnings = Enumerable.Range(1, 10).Select(i => $"w{i}").ToList();
        var failures = Enumerable.Range(1, 14).Select(i => $"f{i}").ToList();
        var report = ExportIssueReporter.Build(warnings, failures);
        var warningOk = report.WarningStatusLines.Count == 9
            && report.WarningStatusLines[0] == "WARN w1"
            && report.WarningStatusLines[7] == "WARN w8"
            && report.WarningStatusLines[8] == "… und 2 weitere Warnungen";
        var dialog = report.FailureDialogMessage ?? "";
        var failureOk = dialog.StartsWith("14 Objekt(e) konnten nicht gepatcht werden:", StringComparison.Ordinal)
            && dialog.Contains("f12", StringComparison.Ordinal)
            && dialog.Contains("… und 2 weitere", StringComparison.Ordinal)
            && !dialog.Contains("f13", StringComparison.Ordinal)
            && dialog.EndsWith("Trotzdem ein unvollständiges Mod-.pak exportieren?", StringComparison.Ordinal)
            && report.FailureStatusMessage == "export: 14 object(s) unpatched — proceeding by user request";
        var empty = ExportIssueReporter.Build(Array.Empty<string>(), Array.Empty<string>());
        Check("ExportIssueReporter.Build warning/failure truncation + status line",
            warningOk && failureOk && empty.WarningStatusLines.Count == 0
            && empty.FailureDialogMessage is null && empty.FailureStatusMessage is null,
            $"warnings={report.WarningStatusLines.Count} status={report.FailureStatusMessage}");
    }

    private static void ExportSummaryBuilderChecks()
    {
        var failures = Enumerable.Range(1, 9).Select(i => $"obj{i}").ToList();
        var chunk = ExportSummaryBuilder.Build(new ExportSummaryInput(
            "out_P.pak", true, "tgc_P.pak", 3, 1,
            new[] { ("site_a.umap", new byte[] { 1 }) }, 12, 9, failures, 2));
        var m = chunk.Message;
        var chunkOk = m.Contains("Content\\Paks folder as a chunk patch", StringComparison.Ordinal)
            && m.Contains("Copy BOTH files: the map patch AND '"
                + MapChunk.GetTgcChunkPakFileName() + "'", StringComparison.Ordinal)
            && m.Contains("cooked asset: 3 position(s) shifted, 1 not found (check status bar)", StringComparison.Ordinal)
            && m.Contains("Auto multi-map: 1 region site map(s) patched", StringComparison.Ordinal)
            && m.Contains("site_a.umap", StringComparison.Ordinal)
            && m.Contains("Objects modified: 3 / 12", StringComparison.Ordinal)
            && m.Contains("Attached child actor(s) left to follow their building (doors/terminals/containers): 2", StringComparison.Ordinal)
            && m.Contains("obj8", StringComparison.Ordinal) && !m.Contains("obj9", StringComparison.Ordinal)
            && m.Contains("... and 1 more", StringComparison.Ordinal)
            && chunk.Title == "Export complete (with warnings)" && chunk.HasWarnings;
        Check("ExportSummaryBuilder.Build chunk hint/cooked/site/carried/failures>8",
            chunkOk, $"title={chunk.Title} hasWarnings={chunk.HasWarnings}");

        var normal = ExportSummaryBuilder.Build(new ExportSummaryInput(
            "out_P.pak", false, null, null, 0,
            Array.Empty<(string, byte[])>(), 5, 0, Array.Empty<string>(), 0));
        var n = normal.Message;
        Check("ExportSummaryBuilder.Build normal install hint + warning-free title",
            n.Contains("copy the file to:\n%LocalAppData%\\StateOfDecay2\\Saved\\Paks", StringComparison.Ordinal)
            && n.Contains("Objects modified: 5 / 5", StringComparison.Ordinal)
            && !n.Contains("chunk patch", StringComparison.Ordinal)
            && !n.Contains("cooked asset:", StringComparison.Ordinal)
            && !n.Contains("Auto multi-map:", StringComparison.Ordinal)
            && !n.Contains("Attached child actor(s)", StringComparison.Ordinal)
            && normal.Title == "Export complete" && !normal.HasWarnings,
            $"title={normal.Title} hasWarnings={normal.HasWarnings}");
    }

    private static void PatchServiceNoOpChecks()
    {
        Func<string, byte[]> read = _ => Array.Empty<byte>();
        var mapPath = "/maps/faustite/f/faustite_x2_y3.umap";
        var objects = new[] { new MapObject { Edited = true } };
        var tgcNoMap = TgcPatchService.Build(false, mapPath, null, read, objects);
        var tgcNullProvider = TgcPatchService.Build(true, mapPath, null, read, objects);
        Check("TgcPatchService.Build no-op without mapReady/provider",
            tgcNoMap.Patch is null && tgcNoMap.Status is null
            && tgcNullProvider.Patch is null && tgcNullProvider.Status is null,
            $"noMap={tgcNoMap.Status ?? "<null>"} nullProvider={tgcNullProvider.Status ?? "<null>"}");

        var shifts = new[] { new TgcPatcher.PositionShift(1f, 2f, 3f, 10f, 20f, 30f) };
        var cookedNoMap = CookedTagsPatchService.Build(false, mapPath, null, read, shifts);
        var cookedNullProvider = CookedTagsPatchService.Build(true, mapPath, null, read, shifts);
        Check("CookedTagsPatchService.Build no-op without mapReady/provider",
            cookedNoMap.Patch is null && cookedNoMap.Status is null
            && cookedNullProvider.Patch is null && cookedNullProvider.Status is null,
            $"noMap={cookedNoMap.Status ?? "<null>"} nullProvider={cookedNullProvider.Status ?? "<null>"}");
    }

    private static void SitesUmapPatchServiceChecks()
    {
        var mapPath = "/maps/faustite/f/faustite_x2_y3.umap";
        var near = "/maps/faustite/f/faustite_site_01.umap";
        var far = "/maps/faustite/f/faustite_site_02.umap";
        var paths = new[]
        {
            near,
            "/maps/faustite/f/faustite_site_03_LOD1.umap", // LOD skipped
            "/maps/basalt/b/basalt_site_04.umap",         // wrong region skipped
            "/maps/faustite/f/faustite_garage_01.umap",   // no "site" skipped
            far,
        };
        var loaded = new List<string>();
        var move = new TgcPatcher.MarkerMove(1500f, 2600f, 3000f, 100f, 200f, 0f);

        var empty = SitesUmapPatchService.Build(true, mapPath,
            Array.Empty<TgcPatcher.MarkerMove>(), paths,
            c => { loaded.Add(c); return Task.FromResult(new MapModel()); },
            _ => Array.Empty<byte>()).GetAwaiter().GetResult();
        Check("SitesUmapPatchService.Build empty markers -> no patches, no loads",
            empty.Patches.Count == 0 && empty.StatusMessages.Count == 0 && loaded.Count == 0,
            $"patches={empty.Patches.Count} loads={loaded.Count}");

        var dataNear = new byte[64];
        BitConverter.GetBytes(1000f).CopyTo(dataNear, 8);
        BitConverter.GetBytes(2000f).CopyTo(dataNear, 12);
        BitConverter.GetBytes(3000f).CopyTo(dataNear, 16);
        var dataFar = (byte[])dataNear.Clone();
        // World position = local + tile offset. Near model matches the move exactly; far model
        // stays at (1000, 2000), i.e. >200 cm away in both axes and must not be patched.
        var nearModel = new MapModel
        {
            HasWorldTileOffset = true, WorldTileOffsetX = 500, WorldTileOffsetY = 600,
            Objects = { new MapObject
            {
                Name = "TaggedSitePrimaryBuildingMarker_C_0", HasTransform = true,
                X = 1000f, Y = 2000f, Z = 3000f,
                OrigX = 1000f, OrigY = 2000f, OrigZ = 3000f,
                ComponentSerialOffset = 4, ComponentSerialSize = 32,
            } },
        };
        var farModel = new MapModel
        {
            Objects = { new MapObject
            {
                Name = "TaggedSitePrimaryBuildingMarker_C_0", HasTransform = true,
                X = 1000f, Y = 2000f, Z = 3000f,
                OrigX = 1000f, OrigY = 2000f, OrigZ = 3000f,
                ComponentSerialOffset = 4, ComponentSerialSize = 32,
            } },
        };
        loaded.Clear();
        var result = SitesUmapPatchService.Build(true, mapPath, new[] { move }, paths,
            c => { loaded.Add(c); return Task.FromResult(c == near ? nearModel : farModel); },
            c => c == near ? dataNear : dataFar).GetAwaiter().GetResult();

        var filtered = loaded.SequenceEqual(new[] { near, far }); // sorted candidates only
        var patched = result.Patches.Count == 1 && result.Patches[0].Path == near
            && BitConverter.ToSingle(result.Patches[0].Data, 8) == 1100f
            && BitConverter.ToSingle(result.Patches[0].Data, 12) == 2200f
            && BitConverter.ToSingle(dataFar, 8) == 1000f;
        Check("SitesUmapPatchService.Build candidate filter + ±200f marker match",
            filtered && patched && result.StatusMessages.Count == 0,
            $"loaded={string.Join(" | ", loaded)} patches={result.Patches.Count} " +
            $"status={string.Join(" | ", result.StatusMessages)}");
    }

    private static void SitePakEntryBuilderChecks()
    {
        var (entries, status) = SitePakEntryBuilder.Build(null,
            new[] { ("/maps/faustite/f/faustite_site_01.umap", new byte[] { 1, 2, 3 }) });
        Check("SitePakEntryBuilder.Build without provider -> no entries + status",
            entries.Count == 0 && status.Count == 1
            && status[0].StartsWith("site map patch skipped (faustite_site_01.umap): ", StringComparison.Ordinal)
            && status[0].Contains("site map is not inside a pak", StringComparison.Ordinal),
            $"entries={entries.Count} status={string.Join(" | ", status)}");
    }

    // Golden checks for the MainForm slices extracted after the baseline. They pin the
    // WinForms-free service semantics that the call sites in MainForm rely on.
    private static void MainFormExtractionChecks()
    {
        Console.WriteLine("MainForm extraction services (pure semantics):");
        EventLogBufferChecks();
        SelectionRestoreResolverChecks();
        HeightEditPlannerChecks();
        SelectionIndexMapperChecks();
        RegionSitesPlannerChecks();
        EditStatusFormatterChecks();
        DeleteHideChecks();
        SetMapSitesPlannerChecks();
        SetMapViewPlannerChecks();
        NudgeMapperChecks();
        CameraMoveMapperChecks();
        ShortcutResolverChecks();
        MeshVisibilityPlannerChecks();
        ScenePickGuardChecks();
        ScenePickResolverChecks();
        PickIdCodecChecks();
        SceneExpansionPlannerChecks();
        LandscapeLayerPlannerChecks();
        RegionMapPlannerChecks();
        TileWorldProjectorChecks();
        CrossTileSelectionMapperChecks();
        RegionCompositePlannerChecks();
        RegionEditRouterChecks();
        RegionDisplayPlannerChecks();
        RegionGridCapChecks();
        GridRowCapPlannerChecks();
        RegionStabilityPlannerChecks();
        PlayerMapLocatorContainmentChecks();
        PlayerStartupPlannerChecks();
        Player3DMarkerPlannerChecks();
        RegionTileLoadCoordinatorChecks().GetAwaiter().GetResult();
        MapLoadSafetyPlannerChecks();
        BackgroundFitPlannerChecks();
        BackgroundFitAnchorsChecks();
        BgMapSourceFlipChecks();
        L10nKeyAuditChecks();
        L10nParityCheck();
        AppDataPathPlannerChecks();
        AesKeyValidatorChecks();
        UmapPatchInputChecks();
        MeshCachePolicyPlannerChecks();
        AccessibilityPolicyPlannerChecks();
        StatusSeverityPlannerChecks();
        TreeViewExpansionPlannerChecks();
        CanvasSpatialIndexChecks();
        MeshTransformGuardChecks();
        MapDisplayTransformChecks();
    }

    private static void CanvasSpatialIndexChecks()
    {
        Console.WriteLine("CanvasSpatialIndex (pure semantics):");

        // 1. Build mit 3 Punkten (0,0),(10000,0),(0,10000), cellSize 5000; Query(-100,100,-100,100) -> enthält Index 0.
        var idx = new CanvasSpatialIndex(5000f);
        idx.Build(new List<(int Index, float X, float Y)>
        {
            (0, 0f, 0f),
            (1, 10000f, 0f),
            (2, 0f, 10000f),
        });
        var q1 = idx.Query(-100f, 100f, -100f, 100f);
        Check("CanvasSpatialIndex: Query nahe (0,0) enthält Index 0",
            idx.Count == 3 && q1.Contains(0),
            $"count={idx.Count} result=[{string.Join(",", q1)}]");

        // 2. Query über alle drei -> enthält 0,1,2.
        var q2 = idx.Query(-100f, 10100f, -100f, 10100f);
        Check("CanvasSpatialIndex: Query über alle drei enthält 0,1,2",
            q2.Contains(0) && q2.Contains(1) && q2.Contains(2) && q2.Count == 3,
            $"result=[{string.Join(",", q2)}]");

        // 3. Query leeres Rect (min>max) -> leere Liste.
        var q3 = idx.Query(100f, -100f, 0f, 10f);
        Check("CanvasSpatialIndex: leeres Rect (min>max) -> leere Liste",
            q3.Count == 0,
            $"result=[{string.Join(",", q3)}]");

        // 4. Dedup: gleicher Punkt zweimal mit unterschiedlichem Index -> beide Indizes zurück.
        var idxDup = new CanvasSpatialIndex(5000f);
        idxDup.Build(new List<(int Index, float X, float Y)>
        {
            (7, 10f, 20f),
            (9, 10f, 20f),
        });
        var q4 = idxDup.Query(0f, 100f, 0f, 100f);
        Check("CanvasSpatialIndex: gleicher Punkt zweimal -> beide Indizes (dedup stabil)",
            q4.Count == 2 && q4.Contains(7) && q4.Contains(9),
            $"result=[{string.Join(",", q4)}]");

        // 5. Clear -> Count=0, Query liefert leer.
        idx.Clear();
        var q5 = idx.Query(-100f, 10100f, -100f, 10100f);
        Check("CanvasSpatialIndex: Clear -> Count=0, Query leer",
            idx.Count == 0 && q5.Count == 0,
            $"count={idx.Count} result=[{string.Join(",", q5)}]");

        // 6. cellSize<=0 -> kein Crash, Count korrekt.
        var idxBad = new CanvasSpatialIndex(0f);
        idxBad.Build(new List<(int Index, float X, float Y)>
        {
            (1, 0f, 0f),
            (2, 500f, 500f),
        });
        var q6 = idxBad.Query(-1f, 1f, -1f, 1f);
        var idxNeg = new CanvasSpatialIndex(-10f);
        idxNeg.Build(new List<(int Index, float X, float Y)> { (3, 1f, 1f) });
        var q6b = idxNeg.Query(0f, 2f, 0f, 2f);
        Check("CanvasSpatialIndex: cellSize<=0 -> kein Crash, Count korrekt",
            idxBad.Count == 2 && q6.Contains(1) && !q6.Contains(2)
            && idxNeg.Count == 1 && q6b.Contains(3),
            $"badCount={idxBad.Count} q6=[{string.Join(",", q6)}] negCount={idxNeg.Count} q6b=[{string.Join(",", q6b)}]");
    }

    private static void MapLoadSafetyPlannerChecks()
    {
        Console.WriteLine("MapLoadSafetyPlanner (pure semantics):");

        Check("MapLoadSafetyPlanner.IsValidComponentIndex: 1 bei count>0 true, 0/count+1/negativ false",
            MapLoadSafetyPlanner.IsValidComponentIndex(1, 10) == true
            && MapLoadSafetyPlanner.IsValidComponentIndex(0, 10) == false
            && MapLoadSafetyPlanner.IsValidComponentIndex(11, 10) == false
            && MapLoadSafetyPlanner.IsValidComponentIndex(-1, 10) == false,
            $"1={MapLoadSafetyPlanner.IsValidComponentIndex(1, 10)} 0={MapLoadSafetyPlanner.IsValidComponentIndex(0, 10)} 11={MapLoadSafetyPlanner.IsValidComponentIndex(11, 10)} -1={MapLoadSafetyPlanner.IsValidComponentIndex(-1, 10)}");

        var noRoot = MapLoadSafetyPlanner.EvaluateRootComponent(false, false, false, 1, 10, "ActorA");
        Check("MapLoadSafetyPlanner: kein Root -> no RootComponent",
            noRoot != null && noRoot.Reason == "no RootComponent",
            $"reason={noRoot?.Reason}");

        var nullRoot = MapLoadSafetyPlanner.EvaluateRootComponent(true, true, false, 1, 10, "ActorB");
        Check("MapLoadSafetyPlanner: null Root -> null RootComponent",
            nullRoot != null && nullRoot.Reason == "null RootComponent",
            $"reason={nullRoot?.Reason}");

        var outOfRange = MapLoadSafetyPlanner.EvaluateRootComponent(true, false, true, 0, 10, "ActorC");
        Check("MapLoadSafetyPlanner: Export rawIndex 0/count 10 -> component index out of range",
            outOfRange != null && outOfRange.Reason == "component index out of range",
            $"reason={outOfRange?.Reason}");

        var validMax = MapLoadSafetyPlanner.EvaluateRootComponent(true, false, true, 10, 10, "ActorD");
        var validMin = MapLoadSafetyPlanner.EvaluateRootComponent(true, false, true, 1, 10, "ActorE");
        Check("MapLoadSafetyPlanner: Export rawIndex 10/count 10 -> null; rawIndex 1 -> null",
            validMax == null && validMin == null,
            $"max={validMax?.Reason} min={validMin?.Reason}");

        var importRoot = MapLoadSafetyPlanner.EvaluateRootComponent(true, false, false, 999, 10, "ActorF");
        Check("MapLoadSafetyPlanner: Import-Root -> null (auch rawIndex ungewöhnlich)",
            importRoot == null,
            $"reason={importRoot?.Reason}");
    }

    private static void BgMapSourceFlipChecks()
    {
        Console.WriteLine("BgMap.SourceFlipFor (bitmap orientation vs world corners):");
        // bitmap col 0 = widget minX, row 0 = widget maxY; world Y is up on screen,
        // so for positive scales row 0 belongs at the top -> no flip at all.
        var identity = BgMaps.SourceFlipFor(-1000, -2000, 3000, 4000);
        Check("BgMap.SourceFlipFor identity (positive scales): kein Flip",
            identity == (false, false), $"got={identity}");
        // negative Y scale: the widget max corner maps below the min corner, row 0 must flip
        var negY = BgMaps.SourceFlipFor(-1000, 4000, 3000, -2000);
        Check("BgMap.SourceFlipFor negative Y-Skala: nur Y-Flip",
            negY == (false, true), $"got={negY}");
        var negX = BgMaps.SourceFlipFor(3000, -2000, -1000, 4000);
        Check("BgMap.SourceFlipFor negative X-Skala: nur X-Flip",
            negX == (true, false), $"got={negX}");
        var negXY = BgMaps.SourceFlipFor(3000, 4000, -1000, -2000);
        Check("BgMap.SourceFlipFor negative X+Y-Skala: beide Flips",
            negXY == (true, true), $"got={negXY}");
    }

    private static void BackgroundFitPlannerChecks()
    {
        Console.WriteLine("BackgroundFitPlanner (pure semantics):");
        Check("BackgroundFitPlanner.DefaultMaskWidth == 1200", BackgroundFitPlanner.DefaultMaskWidth == 1200,
            $"got={BackgroundFitPlanner.DefaultMaskWidth}");

        // Three sparse asymmetric building blocks in widget space 0..14000 x 0..10000.
        // Natural gaps between blocks are > 5000, so segments stay separate.
        // Asymmetry makes flipX/flipY/flipXY distinguishable; sparsity makes the solution unique.
        static System.Collections.Generic.IReadOnlyList<(float X, float Y)> AsymShape() => new System.Collections.Generic.List<(float X, float Y)>
        {
            // block A (bottom-left)
            (500f, 500f), (1500f, 500f), (500f, 1500f), (1500f, 1500f),
            // block B (middle-top) - gap from (1500,1500) to (6000,8000) = 7943 > 5000
            (6000f, 8000f), (7000f, 8000f), (6000f, 9000f), (7000f, 9000f),
            // block C (right, tall) - gap from (7000,9000) to (12000,1000) = 9434 > 5000
            (12000f, 1000f), (13000f, 1000f), (12000f, 3000f), (13000f, 3000f)
        };

        static System.Collections.Generic.IReadOnlyList<(double X, double Y)> SamplePoints()
            => new System.Collections.Generic.List<(double X, double Y)>
            {
                (700, 700), (1300, 1300), (1000, 900),
                (6200, 8200), (6800, 8800), (6500, 8500),
                (12200, 1400), (12800, 2600), (12500, 2000)
            };

        static System.Collections.Generic.IReadOnlyList<(double X, double Y)> WorldSites(double sx, double sy, double ox, double oy, bool flipX, bool flipY)
        {
            var list = new System.Collections.Generic.List<(double X, double Y)>();
            foreach (var p in SamplePoints())
            {
                double wx = flipX ? (14000 - p.X) : p.X;
                double wy = flipY ? (10000 - p.Y) : p.Y;
                list.Add((ox + sx * wx, oy + sy * wy));
            }
            return list;
        }

        static bool Near(double actual, double expected, double tol) => Math.Abs(actual - expected) <= tol;

        static BackgroundFitInput MakeInput(bool flipX, bool flipY, double? esx = null, double? esy = null, double? eox = null, double? eoy = null)
        {
            const double sx = 1.3;
            const double sy = 1.1;
            const double ox = 1000.0;
            const double oy = -2000.0;
            return new BackgroundFitInput(
                "test-region", "test_asset",
                0, 14000, 0, 10000,
                AsymShape(),
                WorldSites(sx, sy, ox, oy, flipX, flipY),
                esx, esy, eox, eoy);
        }

        // 2) identity roundtrip
        {
            var r = BackgroundFitPlanner.Fit(MakeInput(flipX: false, flipY: false), maskWidth: 120);
            Check("BackgroundFitPlanner identity: mode 0 and sx/sy/ox/oy near target",
                r.OrientationMode == 0 && Near(r.Sx, 1.3, 0.15) && Near(r.Sy, 1.1, 0.15) && Near(r.Ox, 1000.0, 500.0) && Near(r.Oy, -2000.0, 500.0),
                $"got mode={r.OrientationMode} sx={r.Sx:F4} sy={r.Sy:F4} ox={r.Ox:F2} oy={r.Oy:F2} mean={r.MeanDistancePx:F3}");
        }

        // 3) flipX
        {
            var r = BackgroundFitPlanner.Fit(MakeInput(flipX: true, flipY: false), maskWidth: 120);
            Check("BackgroundFitPlanner flipX: mode 1 and values near target",
                r.OrientationMode == 1 && Near(r.Sx, 1.3, 0.15) && Near(r.Sy, 1.1, 0.15) && Near(r.Ox, 1000.0, 500.0) && Near(r.Oy, -2000.0, 500.0),
                $"got mode={r.OrientationMode} sx={r.Sx:F4} sy={r.Sy:F4} ox={r.Ox:F2} oy={r.Oy:F2}");
        }

        // 4) flipY
        {
            var r = BackgroundFitPlanner.Fit(MakeInput(flipX: false, flipY: true), maskWidth: 120);
            Check("BackgroundFitPlanner flipY: mode 2 and values near target",
                r.OrientationMode == 2 && Near(r.Sx, 1.3, 0.15) && Near(r.Sy, 1.1, 0.15) && Near(r.Ox, 1000.0, 500.0) && Near(r.Oy, -2000.0, 500.0),
                $"got mode={r.OrientationMode} sx={r.Sx:F4} sy={r.Sy:F4} ox={r.Ox:F2} oy={r.Oy:F2}");
        }

        // 5) flipXY
        {
            var r = BackgroundFitPlanner.Fit(MakeInput(flipX: true, flipY: true), maskWidth: 120);
            Check("BackgroundFitPlanner flipXY: mode 3 and values near target",
                r.OrientationMode == 3 && Near(r.Sx, 1.3, 0.15) && Near(r.Sy, 1.1, 0.15) && Near(r.Ox, 1000.0, 500.0) && Near(r.Oy, -2000.0, 500.0),
                $"got mode={r.OrientationMode} sx={r.Sx:F4} sy={r.Sy:F4} ox={r.Ox:F2} oy={r.Oy:F2}");
        }

        // 6) empty sites -> no throw, sentinel result
        {
            var input = new BackgroundFitInput("r", "a", 0, 14000, 0, 10000, AsymShape(), Array.Empty<(double X, double Y)>());
            BackgroundFitResult? r = null;
            var threw = false;
            try { r = BackgroundFitPlanner.Fit(input, maskWidth: 120); }
            catch { threw = true; }
            Check("BackgroundFitPlanner empty sites: no throw, sentinel result",
                !threw && r != null && r.OrientationMode == -1 && double.IsPositiveInfinity(r.MeanDistancePx) && r.ModeScores.Count == 0,
                $"threw={threw} mode={r?.OrientationMode} mean={r?.MeanDistancePx} scores={r?.ModeScores.Count}");
        }

        // 7) deterministic
        {
            var input = MakeInput(false, false);
            var a = BackgroundFitPlanner.Fit(input, maskWidth: 120);
            var b = BackgroundFitPlanner.Fit(input, maskWidth: 120);
            Check("BackgroundFitPlanner deterministic: same result",
                a.OrientationMode == b.OrientationMode && a.Sx == b.Sx && a.Sy == b.Sy && a.Ox == b.Ox && a.Oy == b.Oy && a.MeanDistancePx == b.MeanDistancePx,
                $"a=({a.OrientationMode},{a.Sx},{a.Sy},{a.Ox},{a.Oy},{a.MeanDistancePx}) b=({b.OrientationMode},{b.Sx},{b.Sy},{b.Ox},{b.Oy},{b.MeanDistancePx})");
        }

        // 8) existing start near target: stays within tolerance
        {
            var r = BackgroundFitPlanner.Fit(MakeInput(false, false, esx: 1.28, esy: 1.12, eox: 950, eoy: -1950), maskWidth: 120);
            Check("BackgroundFitPlanner existing start near target: stays within tolerance",
                r.OrientationMode == 0 && Near(r.Sx, 1.3, 0.15) && Near(r.Sy, 1.1, 0.15) && Near(r.Ox, 1000.0, 500.0) && Near(r.Oy, -2000.0, 500.0),
                $"got mode={r.OrientationMode} sx={r.Sx:F4} sy={r.Sy:F4} ox={r.Ox:F2} oy={r.Oy:F2}");
        }
    }

    private static void L10nKeyAuditChecks()
    {
        Console.WriteLine("L10nKeyAudit (pure semantics):");

        // 1) used key vorhanden in de/en -> keine Missing, kein Unused
        {
            var de = new System.Collections.Generic.Dictionary<string, string>(System.StringComparer.Ordinal) { ["a.key"] = "A" };
            var en = new System.Collections.Generic.Dictionary<string, string>(System.StringComparer.Ordinal) { ["a.key"] = "A" };
            var r = L10nKeyAudit.Evaluate(de, en, new[] { "a.key" });
            Check("L10nKeyAudit used key present in de+en -> no missing, no unused",
                r.MissingInDe.Count == 0 && r.MissingInEn.Count == 0 && r.UnusedKeys.Count == 0,
                $"de={string.Join(",", r.MissingInDe)} en={string.Join(",", r.MissingInEn)} unused={string.Join(",", r.UnusedKeys)}");
        }

        // 2) used key fehlt in de -> MissingInDe enthält ihn
        {
            var de = new System.Collections.Generic.Dictionary<string, string>(System.StringComparer.Ordinal);
            var en = new System.Collections.Generic.Dictionary<string, string>(System.StringComparer.Ordinal) { ["b.key"] = "B" };
            var r = L10nKeyAudit.Evaluate(de, en, new[] { "b.key" });
            Check("L10nKeyAudit used key missing in de -> MissingInDe contains it",
                r.MissingInDe.Count == 1 && r.MissingInDe[0] == "b.key" && r.MissingInEn.Count == 0,
                $"de={string.Join(",", r.MissingInDe)} en={string.Join(",", r.MissingInEn)}");
        }

        // 3) used key fehlt in en -> MissingInEn enthält ihn
        {
            var de = new System.Collections.Generic.Dictionary<string, string>(System.StringComparer.Ordinal) { ["c.key"] = "C" };
            var en = new System.Collections.Generic.Dictionary<string, string>(System.StringComparer.Ordinal);
            var r = L10nKeyAudit.Evaluate(de, en, new[] { "c.key" });
            Check("L10nKeyAudit used key missing in en -> MissingInEn contains it",
                r.MissingInEn.Count == 1 && r.MissingInEn[0] == "c.key" && r.MissingInDe.Count == 0,
                $"de={string.Join(",", r.MissingInDe)} en={string.Join(",", r.MissingInEn)}");
        }

        // 4) UnusedKey in beiden dictionaries -> UnusedKeys enthält ihn genau einmal
        {
            var de = new System.Collections.Generic.Dictionary<string, string>(System.StringComparer.Ordinal) { ["used"] = "U", ["orphan"] = "O" };
            var en = new System.Collections.Generic.Dictionary<string, string>(System.StringComparer.Ordinal) { ["used"] = "U", ["orphan"] = "O" };
            var r = L10nKeyAudit.Evaluate(de, en, new[] { "used" });
            Check("L10nKeyAudit unused key in both dicts -> UnusedKeys contains it once",
                r.UnusedKeys.Count == 1 && r.UnusedKeys[0] == "orphan" && r.MissingInDe.Count == 0 && r.MissingInEn.Count == 0,
                $"unused={string.Join(",", r.UnusedKeys)} de={string.Join(",", r.MissingInDe)} en={string.Join(",", r.MissingInEn)}");
        }

        // 5) Null/leere Inputs -> keine Exceptions, leere Listen
        {
            bool threw = false;
            L10nKeyAuditResult? r = null;
            try
            {
                r = L10nKeyAudit.Evaluate(null, null, null);
            }
            catch { threw = true; }
            Check("L10nKeyAudit null/empty inputs -> no exception, empty lists",
                !threw && r != null && r.MissingInDe.Count == 0 && r.MissingInEn.Count == 0 && r.UnusedKeys.Count == 0,
                $"threw={threw} r={(r is null ? "null" : $"de={r.MissingInDe.Count},en={r.MissingInEn.Count},unused={r.UnusedKeys.Count}")}");
        }

        // 6) Determinismus/Reihenfolge: mehrere Keys -> sortierte Listen
        {
            var de = new System.Collections.Generic.Dictionary<string, string>(System.StringComparer.Ordinal) { ["z.onlyDe"] = "Z" };
            var en = new System.Collections.Generic.Dictionary<string, string>(System.StringComparer.Ordinal) { ["a.onlyEn"] = "A" };
            var used = new[] { "m.miss", "b.miss", "a.miss", "b.miss", null! };
            var r1 = L10nKeyAudit.Evaluate(de, en, used);
            var r2 = L10nKeyAudit.Evaluate(de, en, used);
            var missingDe = string.Join("|", r1.MissingInDe);
            var missingEn = string.Join("|", r1.MissingInEn);
            var unused = string.Join("|", r1.UnusedKeys);
            bool same = missingDe == string.Join("|", r2.MissingInDe)
                && missingEn == string.Join("|", r2.MissingInEn)
                && unused == string.Join("|", r2.UnusedKeys);
            Check("L10nKeyAudit determinism/order: distinct + ordinal sorted lists",
                same
                && missingDe == "a.miss|b.miss|m.miss"
                && missingEn == "a.miss|b.miss|m.miss"
                && unused == "a.onlyEn|z.onlyDe",
                $"same={same} missingDe={missingDe} missingEn={missingEn} unused={unused}");
        }
    }

    private static void L10nParityCheck()
    {
        Console.WriteLine("L10n parity (real files):");

        static string? FindRepoRoot()
        {
            foreach (var start in new[] { System.IO.Directory.GetCurrentDirectory(), System.AppContext.BaseDirectory })
            {
                var dir = new System.IO.DirectoryInfo(start);
                for (int i = 0; i < 12 && dir != null; i++, dir = dir.Parent)
                {
                    var candidate = System.IO.Path.Combine(dir.FullName, "app", "lang_de.json");
                    if (System.IO.File.Exists(candidate))
                        return dir.FullName;
                }
            }
            return null;
        }

        var root = FindRepoRoot();
        if (root is null)
        {
            Check("L10n parity: repo root with app/lang_de.json found", false, "root not found from CWD/BaseDirectory");
            return;
        }

        var appDir = System.IO.Path.Combine(root, "app");
        var dePath = System.IO.Path.Combine(appDir, "lang_de.json");
        var enPath = System.IO.Path.Combine(appDir, "lang_en.json");

        try
        {
            var deJson = System.IO.File.ReadAllText(dePath);
            var enJson = System.IO.File.ReadAllText(enPath);
            var de = System.Text.Json.JsonSerializer.Deserialize<System.Collections.Generic.Dictionary<string, string>>(deJson)
                     ?? new System.Collections.Generic.Dictionary<string, string>(System.StringComparer.Ordinal);
            var en = System.Text.Json.JsonSerializer.Deserialize<System.Collections.Generic.Dictionary<string, string>>(enJson)
                     ?? new System.Collections.Generic.Dictionary<string, string>(System.StringComparer.Ordinal);

            var used = new System.Collections.Generic.List<string>();
            var rx = new System.Text.RegularExpressions.Regex("L10n\\.T\\(\\s*\"(?<key>[^\"]+)\"", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
            foreach (var file in System.IO.Directory.GetFiles(appDir, "*.cs", System.IO.SearchOption.AllDirectories))
            {
                var text = System.IO.File.ReadAllText(file);
                foreach (System.Text.RegularExpressions.Match m in rx.Matches(text))
                {
                    if (m.Success) used.Add(m.Groups["key"].Value);
                }
            }

            var result = L10nKeyAudit.Evaluate(de, en, used);
            var missingDe = string.Join(", ", result.MissingInDe);
            var missingEn = string.Join(", ", result.MissingInEn);

            Check("L10n parity: no used keys missing in lang_de.json/lang_en.json",
                result.MissingInDe.Count == 0 && result.MissingInEn.Count == 0,
                $"used={used.Distinct(System.StringComparer.Ordinal).Count()} missingDe=[{missingDe}] missingEn=[{missingEn}] unusedCount={result.UnusedKeys.Count}");

            if (result.UnusedKeys.Count > 0)
                Console.WriteLine($"  INFO  L10n unused keys (not a failure): {result.UnusedKeys.Count}");
        }
        catch (System.Exception ex)
        {
            Check("L10n parity: no used keys missing in lang_de.json/lang_en.json", false, ex.Message);
        }
    }

    private static void BackgroundFitAnchorsChecks()
    {
        Console.WriteLine("BackgroundFitAnchors (pure semantics):");

        Check("BackgroundFitPlanner Konstanten SiteWeight/DefaultActorAnchorWeight",
            Math.Abs(BackgroundFitPlanner.SiteWeight - 1.0) < 0.0001
            && Math.Abs(BackgroundFitPlanner.DefaultActorAnchorWeight - 0.3) < 0.0001,
            $"site={BackgroundFitPlanner.SiteWeight} actor={BackgroundFitPlanner.DefaultActorAnchorWeight}");

        static System.Collections.Generic.IReadOnlyList<(float X, float Y)> AsymShape() => new System.Collections.Generic.List<(float X, float Y)>
        {
            (500f, 500f), (1500f, 500f), (500f, 1500f), (1500f, 1500f),
            (6000f, 8000f), (7000f, 8000f), (6000f, 9000f), (7000f, 9000f),
            (12000f, 1000f), (13000f, 1000f), (12000f, 3000f), (13000f, 3000f)
        };

        static System.Collections.Generic.IReadOnlyList<(double X, double Y)> SamplePoints()
            => new System.Collections.Generic.List<(double X, double Y)>
            {
                (700, 700), (1300, 1300), (1000, 900),
                (6200, 8200), (6800, 8800), (6500, 8500),
                (12200, 1400), (12800, 2600), (12500, 2000)
            };

        static System.Collections.Generic.IReadOnlyList<(double X, double Y)> WorldSites(double sx, double sy, double ox, double oy, bool flipX, bool flipY)
        {
            var list = new System.Collections.Generic.List<(double X, double Y)>();
            foreach (var p in SamplePoints())
            {
                double wx = flipX ? (14000 - p.X) : p.X;
                double wy = flipY ? (10000 - p.Y) : p.Y;
                list.Add((ox + sx * wx, oy + sy * wy));
            }
            return list;
        }

        static bool Near(double actual, double expected, double tol) => Math.Abs(actual - expected) <= tol;

        static BackgroundFitInput MakeBase(bool flipX, bool flipY, System.Collections.Generic.IReadOnlyList<BackgroundAnchor>? extras = null)
        {
            const double sx = 1.3;
            const double sy = 1.1;
            const double ox = 1000.0;
            const double oy = -2000.0;
            return new BackgroundFitInput(
                "test-region", "test_asset",
                0, 14000, 0, 10000,
                AsymShape(),
                WorldSites(sx, sy, ox, oy, flipX, flipY),
                ExistingSx: null, ExistingSy: null, ExistingOx: null, ExistingOy: null,
                ExtraAnchors: extras);
        }

        // 2) ExtraAnchors konsistent mit bekannter Kalibrierung -> Fit findet Scale/Offset innerhalb Toleranz
        {
            var extras = new System.Collections.Generic.List<BackgroundAnchor>();
            foreach (var p in SamplePoints())
                extras.Add(new BackgroundAnchor(1000.0 + 1.3 * p.X, -2000.0 + 1.1 * p.Y, BackgroundFitPlanner.DefaultActorAnchorWeight));
            var r = BackgroundFitPlanner.Fit(MakeBase(false, false, extras), maskWidth: 64);
            Check("BackgroundFitPlanner ExtraAnchors konsistent: Fit nahe Zielkalibrierung",
                r.OrientationMode == 0 && Near(r.Sx, 1.3, 0.15) && Near(r.Sy, 1.1, 0.15) && Near(r.Ox, 1000.0, 500.0) && Near(r.Oy, -2000.0, 500.0),
                $"got mode={r.OrientationMode} sx={r.Sx:F4} sy={r.Sy:F4} ox={r.Ox:F2} oy={r.Oy:F2} mean={r.MeanDistancePx:F3}");
        }

        // 3) Sites bleiben dominant: wenige abweichende ExtraAnchors (Gewicht 0.3) verschieben Ergebnis nicht stark
        {
            var baseInput = MakeBase(false, false);
            var baseline = BackgroundFitPlanner.Fit(baseInput, maskWidth: 64);
            var badExtras = new System.Collections.Generic.List<BackgroundAnchor>
            {
                new BackgroundAnchor(-50000, -50000, BackgroundFitPlanner.DefaultActorAnchorWeight),
                new BackgroundAnchor(80000, 80000, BackgroundFitPlanner.DefaultActorAnchorWeight),
                new BackgroundAnchor(-30000, 60000, BackgroundFitPlanner.DefaultActorAnchorWeight),
            };
            var withBadExtras = MakeBase(false, false, badExtras);
            var r = BackgroundFitPlanner.Fit(withBadExtras, maskWidth: 64);
            Check("BackgroundFitPlanner Sites dominant trotz abweichender ExtraAnchors",
                r.OrientationMode == 0 && Near(r.Sx, 1.3, 0.15) && Near(r.Sy, 1.1, 0.15) && Near(r.Ox, 1000.0, 700.0) && Near(r.Oy, -2000.0, 700.0)
                && Math.Abs(r.MeanDistancePx - baseline.MeanDistancePx) < 20.0,
                $"got mode={r.OrientationMode} sx={r.Sx:F4} sy={r.Sy:F4} ox={r.Ox:F2} oy={r.Oy:F2} mean={r.MeanDistancePx:F3} baseline={baseline.MeanDistancePx:F3}");
        }

        // 4) ScoreCalibration korrekt < verschoben (deutlich)
        {
            var input = MakeBase(false, false);
            double good = BackgroundFitPlanner.ScoreCalibration(input, 1.3, 1.1, 1000.0, -2000.0, 0, 120);
            double shifted = BackgroundFitPlanner.ScoreCalibration(input, 1.3, 1.1, 5000.0, -2000.0, 0, 120);
            Check("BackgroundFitPlanner ScoreCalibration korrekt < verschoben",
                good < shifted - 5.0 && double.IsFinite(good),
                $"good={good:F3} shifted={shifted:F3}");
        }

        // 5) ScoreCalibration reagiert auf ExtraAnchors: nur-Sites-Treffer schlechter als beide
        {
            var baseInput = MakeBase(false, false);
            var goodExtras = new System.Collections.Generic.List<BackgroundAnchor>();
            foreach (var p in SamplePoints())
                goodExtras.Add(new BackgroundAnchor(1000.0 + 1.3 * p.X, -2000.0 + 1.1 * p.Y, BackgroundFitPlanner.DefaultActorAnchorWeight));
            var withGoodExtras = new BackgroundFitInput(baseInput.RegionKey, baseInput.AssetName,
                baseInput.WidgetMinX, baseInput.WidgetMaxX, baseInput.WidgetMinY, baseInput.WidgetMaxY,
                baseInput.BuildingVertices, baseInput.Sites,
                null, null, null, null,
                goodExtras);
            // Extras an Positionen, die unter der True-Kalibrierung NICHT auf Gebaeude fallen (flipX-Weltpositionen)
            var badExtras = new System.Collections.Generic.List<BackgroundAnchor>();
            foreach (var p in SamplePoints())
                badExtras.Add(new BackgroundAnchor(1000.0 + 1.3 * (14000 - p.X), -2000.0 + 1.1 * p.Y, BackgroundFitPlanner.DefaultActorAnchorWeight));
            var withBadExtras = new BackgroundFitInput(baseInput.RegionKey, baseInput.AssetName,
                baseInput.WidgetMinX, baseInput.WidgetMaxX, baseInput.WidgetMinY, baseInput.WidgetMaxY,
                baseInput.BuildingVertices, baseInput.Sites,
                null, null, null, null,
                badExtras);

            double hitsBoth = BackgroundFitPlanner.ScoreCalibration(withGoodExtras, 1.3, 1.1, 1000.0, -2000.0, 0, 120);
            double hitsOnlySites = BackgroundFitPlanner.ScoreCalibration(withBadExtras, 1.3, 1.1, 1000.0, -2000.0, 0, 120);
            Check("BackgroundFitPlanner ScoreCalibration reagiert auf ExtraAnchors: nur-Sites schlechter als beide",
                hitsOnlySites > hitsBoth + 0.5,
                $"hitsBoth={hitsBoth:F3} hitsOnlySites={hitsOnlySites:F3}");
        }

        // 6) Leere ExtraAnchors -> Ergebnis unveraendert
        {
            var without = MakeBase(false, false, extras: null);
            var withEmpty = MakeBase(false, false, extras: new System.Collections.Generic.List<BackgroundAnchor>());
            var a = BackgroundFitPlanner.Fit(without, maskWidth: 120);
            var b = BackgroundFitPlanner.Fit(withEmpty, maskWidth: 120);
            double scoreWithout = BackgroundFitPlanner.ScoreCalibration(without, 1.3, 1.1, 1000.0, -2000.0, 0, 120);
            double scoreEmpty = BackgroundFitPlanner.ScoreCalibration(withEmpty, 1.3, 1.1, 1000.0, -2000.0, 0, 120);
            Check("BackgroundFitPlanner leere ExtraAnchors: Fit/Score unveraendert",
                a.OrientationMode == b.OrientationMode && a.Sx == b.Sx && a.Sy == b.Sy && a.Ox == b.Ox && a.Oy == b.Oy && a.MeanDistancePx == b.MeanDistancePx
                && Math.Abs(scoreWithout - scoreEmpty) < 0.0001,
                $"a=({a.OrientationMode},{a.Sx:F6},{a.Sy:F6},{a.Ox:F4},{a.Oy:F4},{a.MeanDistancePx:F6}) b=({b.OrientationMode},{b.Sx:F6},{b.Sy:F6},{b.Ox:F4},{b.Oy:F4},{b.MeanDistancePx:F6}) scores={scoreWithout:F6}/{scoreEmpty:F6}");
        }

        // 7) Determinismus mit ExtraAnchors
        {
            var extras = new System.Collections.Generic.List<BackgroundAnchor>();
            foreach (var p in SamplePoints())
                extras.Add(new BackgroundAnchor(1000.0 + 1.3 * p.X, -2000.0 + 1.1 * p.Y, BackgroundFitPlanner.DefaultActorAnchorWeight));
            var input = MakeBase(false, false, extras);
            var a = BackgroundFitPlanner.Fit(input, maskWidth: 120);
            var b = BackgroundFitPlanner.Fit(input, maskWidth: 120);
            Check("BackgroundFitPlanner deterministisch mit ExtraAnchors",
                a.OrientationMode == b.OrientationMode && a.Sx == b.Sx && a.Sy == b.Sy && a.Ox == b.Ox && a.Oy == b.Oy && a.MeanDistancePx == b.MeanDistancePx,
                $"a=({a.OrientationMode},{a.Sx},{a.Sy},{a.Ox},{a.Oy},{a.MeanDistancePx}) b=({b.OrientationMode},{b.Sx},{b.Sy},{b.Ox},{b.Oy},{b.MeanDistancePx})");
        }

        // 8) Null/leere Anker-Listen defensiv (kein Throw, +inf bei ScoreCalibration)
        {
            var inputNoSitesNoExtras = new BackgroundFitInput("r", "a", 0, 14000, 0, 10000, AsymShape(), Array.Empty<(double X, double Y)>(), ExtraAnchors: null);
            var inputNullExtras = new BackgroundFitInput("r", "a", 0, 14000, 0, 10000, AsymShape(), Array.Empty<(double X, double Y)>(), ExtraAnchors: new List<BackgroundAnchor>());
            BackgroundFitResult? r1 = null; BackgroundFitResult? r2 = null;
            bool threw = false;
            double s1 = double.NaN, s2 = double.NaN, s3 = double.NaN;
            try
            {
                r1 = BackgroundFitPlanner.Fit(inputNoSitesNoExtras, maskWidth: 120);
                r2 = BackgroundFitPlanner.Fit(inputNullExtras, maskWidth: 120);
                s1 = BackgroundFitPlanner.ScoreCalibration(inputNoSitesNoExtras, 1.3, 1.1, 1000.0, -2000.0, 0, 120);
                s2 = BackgroundFitPlanner.ScoreCalibration(inputNullExtras, 1.3, 1.1, 1000.0, -2000.0, 0, 120);
                s3 = BackgroundFitPlanner.ScoreCalibration(null!, 1.3, 1.1, 1000.0, -2000.0, 0, 120);
            }
            catch { threw = true; }
            Check("BackgroundFitPlanner null/leere Anker defensiv: kein Throw, +inf",
                !threw && r1 != null && r2 != null
                && r1.OrientationMode == -1 && double.IsPositiveInfinity(r1.MeanDistancePx)
                && r2.OrientationMode == -1 && double.IsPositiveInfinity(r2.MeanDistancePx)
                && double.IsPositiveInfinity(s1) && double.IsPositiveInfinity(s2) && double.IsPositiveInfinity(s3),
                $"threw={threw} r1={r1?.OrientationMode}/{r1?.MeanDistancePx} r2={r2?.OrientationMode}/{r2?.MeanDistancePx} s1={s1} s2={s2} s3={s3}");
        }
    }

    private static void Player3DMarkerPlannerChecks()
    {
        Console.WriteLine("Player3DMarkerPlanner (pure semantics):");

        var noOffset = Player3DMarkerPlanner.Plan(100f, 200f, 300f, 0, 0, false);
        Check("Player3DMarkerPlanner no offset: world (100,200,300) -> render (1,3,-2), default size",
            noOffset is { RenderX: 1f, RenderY: 3f, RenderZ: -2f, Size: 0.9f },
            $"got={noOffset}");

        var withOffset = Player3DMarkerPlanner.Plan(100f, 200f, 300f, 100, 200, true);
        Check("Player3DMarkerPlanner with offset (100,200): world (100,200,300) -> render (0,3,0)",
            withOffset is { RenderX: 0f, RenderY: 3f, RenderZ: 0f, Size: 0.9f },
            $"got={withOffset}");

        var onlyXNull = Player3DMarkerPlanner.Plan(null, 200f, 300f, 0, 0, false);
        var onlyYNull = Player3DMarkerPlanner.Plan(100f, null, 300f, 0, 0, false);
        var onlyZNull = Player3DMarkerPlanner.Plan(100f, 200f, null, 0, 0, false);
        Check("Player3DMarkerPlanner any null coord -> null",
            onlyXNull is null && onlyYNull is null && onlyZNull is null,
            $"xNull={onlyXNull} yNull={onlyYNull} zNull={onlyZNull}");

        var customSize = Player3DMarkerPlanner.Plan(0f, 0f, 0f, 0, 0, false, 1.5f);
        Check("Player3DMarkerPlanner custom size is preserved",
            customSize is { Size: 1.5f },
            $"got={customSize}");

        var a = Player3DMarkerPlanner.Plan(123f, -456f, 789f, 10, 20, true, 1.2f);
        var b = Player3DMarkerPlanner.Plan(123f, -456f, 789f, 10, 20, true, 1.2f);
        Check("Player3DMarkerPlanner deterministic",
            a == b && a is not null,
            $"a={a} b={b}");

        var nan = Player3DMarkerPlanner.Plan(float.NaN, float.PositiveInfinity, float.NegativeInfinity, 0, 0, false);
        Check("Player3DMarkerPlanner NaN/Infinity pass through (no sanitizing)",
            nan is not null
            && float.IsNaN(nan.RenderX)
            && float.IsNegativeInfinity(nan.RenderY)
            && float.IsNegativeInfinity(nan.RenderZ),
            $"got={nan}");

        Check("Player3DMarkerPlanner DefaultSize == 0.9f",
            Math.Abs(Player3DMarkerPlanner.DefaultSize - 0.9f) < 0.0001f,
            $"got={Player3DMarkerPlanner.DefaultSize}");
    }

    private static void ScenePickGuardChecks()
    {
        var a = new MapObject { Name = "A" };
        var twin = new MapObject { Name = "A" };
        var visible = new[] { a };

        Check("ScenePickGuard null -> false",
            !ScenePickGuard.CanSelect(null, SceneBuildMode.VisibleOnly, visible)
            && !ScenePickGuard.CanSelect(null, SceneBuildMode.WholeMap, visible),
            "null should not be selectable");

        Check("ScenePickGuard VisibleOnly -> true even if not in visible (historic source is already visible)",
            ScenePickGuard.CanSelect(twin, SceneBuildMode.VisibleOnly, visible),
            $"got={ScenePickGuard.CanSelect(twin, SceneBuildMode.VisibleOnly, visible)}");

        Check("ScenePickGuard WholeMap -> true only on reference hit (name twin false)",
            ScenePickGuard.CanSelect(a, SceneBuildMode.WholeMap, visible)
            && !ScenePickGuard.CanSelect(twin, SceneBuildMode.WholeMap, visible),
            $"ref={ScenePickGuard.CanSelect(a, SceneBuildMode.WholeMap, visible)} twin={ScenePickGuard.CanSelect(twin, SceneBuildMode.WholeMap, visible)}");
    }

    private static void ScenePickResolverChecks()
    {
        Console.WriteLine("ScenePickResolver (pure semantics):");
        var near = new MapObject { Name = "near" };
        var far = new MapObject { Name = "far" };
        var behind = new MapObject { Name = "behind" };

        var pickNear = ScenePickResolver.PickBest(new[]
        {
            new ScenePickCandidate(far, 101f, 100f, 5f),
            new ScenePickCandidate(near, 103f, 100f, 2f),
        }, 100f, 100f, 14f);
        Check("ScenePickResolver: nearest screen distance wins",
            ReferenceEquals(pickNear, far),
            $"picked={pickNear?.Name}");

        var pickDepthTie = ScenePickResolver.PickBest(new[]
        {
            new ScenePickCandidate(far, 102f, 100f, 10f),
            new ScenePickCandidate(near, 102f, 100f, 2f),
        }, 100f, 100f, 14f);
        Check("ScenePickResolver: tie on distance prefers closer depth (smaller ClipW)",
            ReferenceEquals(pickDepthTie, near),
            $"picked={pickDepthTie?.Name}");

        var pickBehind = ScenePickResolver.PickBest(new[]
        {
            new ScenePickCandidate(behind, 100f, 100f, -1f),
            new ScenePickCandidate(behind, 100f, 100f, 0f),
            new ScenePickCandidate(near, 200f, 200f, 1f),
        }, 100f, 100f, 14f);
        Check("ScenePickResolver: behind-camera/invalid ClipW ignored",
            pickBehind is null,
            $"picked={pickBehind?.Name}");

        var pickRadius = ScenePickResolver.PickBest(new[]
        {
            new ScenePickCandidate(near, 120f, 100f, 1f),
        }, 100f, 100f, 14f);
        Check("ScenePickResolver: outside radius returns null",
            pickRadius is null,
            $"picked={pickRadius?.Name}");

        var pickNull = ScenePickResolver.PickBest(new ScenePickCandidate[]
        {
            new ScenePickCandidate(null!, 100f, 100f, 1f),
            new ScenePickCandidate(near, 101f, 100f, 1f),
        }, 100f, 100f, 14f);
        Check("ScenePickResolver: null object ignored",
            ReferenceEquals(pickNull, near),
            $"picked={pickNull?.Name}");

        var pickEmpty = ScenePickResolver.PickBest(Array.Empty<ScenePickCandidate>(), 100f, 100f, 14f);
        Check("ScenePickResolver: empty returns null",
            pickEmpty is null,
            $"picked={pickEmpty?.Name}");

        // World-distance cap: 10 px at ClipW 4700 (WholeMap fit) is ~77 m -> rejected at 3 m cap.
        const float tanHalfFov = 0.57735027f; // tan(30 deg), FOV 60 deg
        var pickFarWorld = ScenePickResolver.PickBest(new[]
        {
            new ScenePickCandidate(far, 110f, 100f, 4700f),
        }, 100f, 100f, 14f, 700f, tanHalfFov, 3f);
        Check("ScenePickResolver: world cap rejects far-depth candidate within px radius",
            pickFarWorld is null,
            $"picked={pickFarWorld?.Name}");

        // Same screen distance close-up (ClipW 50 -> ~0.8 m) stays pickable.
        var pickNearWorld = ScenePickResolver.PickBest(new[]
        {
            new ScenePickCandidate(near, 110f, 100f, 50f),
        }, 100f, 100f, 14f, 700f, tanHalfFov, 3f);
        Check("ScenePickResolver: world cap allows close-depth candidate",
            ReferenceEquals(pickNearWorld, near),
            $"picked={pickNearWorld?.Name}");

        // Exact hit (0 px) is 0 m at any depth.
        var pickExactWorld = ScenePickResolver.PickBest(new[]
        {
            new ScenePickCandidate(far, 100f, 100f, 4700f),
        }, 100f, 100f, 14f, 700f, tanHalfFov, 3f);
        Check("ScenePickResolver: world cap allows exact-origin hit at any depth",
            ReferenceEquals(pickExactWorld, far),
            $"picked={pickExactWorld?.Name}");
    }

    private static void PickIdCodecChecks()
    {
        Console.WriteLine("PickIdCodec (pure semantics):");

        // Regression: IDs are 1-based; decode must return the encoded ID unchanged (no -1).
        var b1 = PickIdCodec.ToBytes(1);
        Check("PickIdCodec: id 1 round-trips unchanged",
            b1 == ((byte)1, (byte)0, (byte)0) && PickIdCodec.Decode(b1.R, b1.G, b1.B) == 1,
            $"bytes={b1} decoded={PickIdCodec.Decode(b1.R, b1.G, b1.B)}");

        var b255 = PickIdCodec.ToBytes(255);
        var b256 = PickIdCodec.ToBytes(256);
        var bMax = PickIdCodec.ToBytes(PickIdCodec.MaxId);
        Check("PickIdCodec: byte boundaries and 24-bit max round-trip",
            b255 == ((byte)255, (byte)0, (byte)0) && PickIdCodec.Decode(b255.R, b255.G, b255.B) == 255
            && b256 == ((byte)0, (byte)1, (byte)0) && PickIdCodec.Decode(b256.R, b256.G, b256.B) == 256
            && bMax == ((byte)255, (byte)255, (byte)255) && PickIdCodec.Decode(bMax.R, bMax.G, bMax.B) == PickIdCodec.MaxId,
            $"255={b255} 256={b256} max={bMax}");

        var b0 = PickIdCodec.ToBytes(0);
        Check("PickIdCodec: 0 stays background",
            b0 == ((byte)0, (byte)0, (byte)0) && PickIdCodec.Decode(b0.R, b0.G, b0.B) == 0,
            $"bytes={b0} decoded={PickIdCodec.Decode(b0.R, b0.G, b0.B)}");
    }

    private static void SceneExpansionPlannerChecks()
    {
        static MapObject Mk(string name, string cls, bool hasTransform = true, float x = 0, float y = 0, float z = 0, int exportIndex = 0, bool deleted = false, string componentClass = "")
            => new()
            {
                Name = name,
                ClassName = cls,
                ComponentClass = componentClass,
                HasTransform = hasTransform,
                X = x,
                Y = y,
                Z = z,
                QW = 1f,
                SX = 1f,
                SY = 1f,
                SZ = 1f,
                ExportIndex = exportIndex,
                Deleted = deleted,
            };

        var prefab = Mk("Prefab_1", "PrefabActor_C", x: 100, y: 0, z: 0, exportIndex: 10);
        var empty = new SceneExpansionPlan(Array.Empty<SceneExpansionRequest>(), Array.Empty<SceneExpansionInstance>(), 0, 0, 0);

        // 1) VisibleOnly -> alles leer (auch bei expandierbarem Owner)
        var visibleOnly = SceneExpansionPlanner.Build(
            SceneBuildMode.VisibleOnly,
            new[] { prefab },
            Array.Empty<MapObject>(),
            _ => new[] { new SceneNodeInfo("/Game/Mesh.A") },
            _ => true,
            (0, 0, 0));
        Check("SceneExpansion VisibleOnly -> leer (Default unverändert)",
            visibleOnly.OwnersToRequest.Count == 0 && visibleOnly.Instances.Count == 0
            && visibleOnly.PendingNodes == 0 && visibleOnly.TotalOwners == 0 && visibleOnly.TotalNodes == 0,
            $"req={visibleOnly.OwnersToRequest.Count} inst={visibleOnly.Instances.Count} pending={visibleOnly.PendingNodes} owners={visibleOnly.TotalOwners} nodes={visibleOnly.TotalNodes}");

        // 1b) VisibleOnly + selektierter expandierbarer Prefab -> Expansion (budgetiert)
        var visibleOnlySelected = SceneExpansionPlanner.Build(
            SceneBuildMode.VisibleOnly,
            new[] { prefab },
            new[] { prefab },
            _ => new[] { new SceneNodeInfo("/Game/Mesh.A"), new SceneNodeInfo("/Game/Mesh.B") },
            _ => true,
            (0, 0, 0));
        Check("SceneExpansion VisibleOnly + selected prefab -> expanded",
            visibleOnlySelected.OwnersToRequest.Count == 0 && visibleOnlySelected.Instances.Count == 2
            && visibleOnlySelected.Instances.All(i => ReferenceEquals(i.Owner, prefab))
            && visibleOnlySelected.TotalOwners == 1 && visibleOnlySelected.TotalNodes == 2,
            $"req={visibleOnlySelected.OwnersToRequest.Count} inst={visibleOnlySelected.Instances.Count} owners={visibleOnlySelected.TotalOwners} nodes={visibleOnlySelected.TotalNodes}");

        // 1c) VisibleOnly + selected aber nicht expandierbar -> leer
        var visibleOnlySelectedStatic = SceneExpansionPlanner.Build(
            SceneBuildMode.VisibleOnly,
            new[] { Mk("Sx", "StaticMeshActor") },
            new[] { Mk("Sx", "StaticMeshActor") },
            _ => new[] { new SceneNodeInfo("/Game/Mesh.A") },
            _ => true,
            (0, 0, 0));
        Check("SceneExpansion VisibleOnly + selected non-expandable -> leer",
            visibleOnlySelectedStatic.OwnersToRequest.Count == 0 && visibleOnlySelectedStatic.Instances.Count == 0
            && visibleOnlySelectedStatic.TotalOwners == 0 && visibleOnlySelectedStatic.TotalNodes == 0,
            $"req={visibleOnlySelectedStatic.OwnersToRequest.Count} inst={visibleOnlySelectedStatic.Instances.Count} owners={visibleOnlySelectedStatic.TotalOwners}");

        // 2) IsExpandable: PrefabActor/InstancedStaticMesh/Foliage true, StaticMeshActor false
        var instancedByClass = Mk("I1", "BP_InstancedStaticMeshActor_C");
        var instancedByComponent = Mk("I2", "SomeActor", componentClass: "HierarchicalInstancedStaticMeshComponent");
        var foliage = Mk("F1", "FoliageInstancedStaticMeshActor");
        var staticMesh = Mk("S1", "StaticMeshActor");
        Check("SceneExpansion IsExpandable Klassifikation",
            SceneExpansionPlanner.IsExpandable(prefab)
            && SceneExpansionPlanner.IsExpandable(instancedByClass)
            && SceneExpansionPlanner.IsExpandable(instancedByComponent)
            && SceneExpansionPlanner.IsExpandable(foliage)
            && !SceneExpansionPlanner.IsExpandable(staticMesh),
            $"prefab={SceneExpansionPlanner.IsExpandable(prefab)} instClass={SceneExpansionPlanner.IsExpandable(instancedByClass)} instComp={SceneExpansionPlanner.IsExpandable(instancedByComponent)} foliage={SceneExpansionPlanner.IsExpandable(foliage)} static={SceneExpansionPlanner.IsExpandable(staticMesh)}");

        // 2b) Landscape-Actor: expandierbar über die Klasse, ohne eigenen MeshPath
        var landscape = Mk("LandscapeStreamingProxy4_0", "LandscapeStreamingProxy", componentClass: "SceneComponent", exportIndex: 20);
        Check("SceneExpansion Landscape-Actor expandierbar (ClassName, leerer MeshPath)",
            SceneExpansionPlanner.IsExpandable(landscape)
            && SceneExpansionPlanner.IsLandscape(landscape)
            && !SceneExpansionPlanner.IsLandscape(staticMesh),
            $"expandable={SceneExpansionPlanner.IsExpandable(landscape)} landscape={SceneExpansionPlanner.IsLandscape(landscape)} static={SceneExpansionPlanner.IsLandscape(staticMesh)}");
        var landscapePlan = SceneExpansionPlanner.Build(
            SceneBuildMode.WholeMap,
            new[] { landscape },
            Array.Empty<MapObject>(),
            _ => null,
            _ => false,
            (0, 0, 0));
        Check("SceneExpansion WholeMap Landscape -> Owner angefragt",
            landscapePlan.OwnersToRequest.Count == 1 && ReferenceEquals(landscapePlan.OwnersToRequest[0].Owner, landscape)
            && landscapePlan.TotalOwners == 1 && landscapePlan.Instances.Count == 0,
            $"req={landscapePlan.OwnersToRequest.Count} owners={landscapePlan.TotalOwners}");

        // 2c) VisibleOnly ohne Auswahl + Landscape -> Landscape wird trotzdem expandiert
        var landscapeVisibleOnly = SceneExpansionPlanner.Build(
            SceneBuildMode.VisibleOnly,
            new[] { landscape, prefab },
            Array.Empty<MapObject>(),
            o => ReferenceEquals(o, landscape) ? new[] { new SceneNodeInfo("/Game/Landscape.L") } : null,
            _ => true,
            (0, 0, 0));
        Check("SceneExpansion VisibleOnly ohne Auswahl + Landscape -> Landscape expandiert",
            landscapeVisibleOnly.OwnersToRequest.Count == 0 && landscapeVisibleOnly.Instances.Count == 1
            && ReferenceEquals(landscapeVisibleOnly.Instances[0].Owner, landscape)
            && landscapeVisibleOnly.TotalOwners == 1,
            $"req={landscapeVisibleOnly.OwnersToRequest.Count} inst={landscapeVisibleOnly.Instances.Count} owners={landscapeVisibleOnly.TotalOwners}");

        var landscapeVisibleOnlyUncached = SceneExpansionPlanner.Build(
            SceneBuildMode.VisibleOnly,
            new[] { landscape },
            Array.Empty<MapObject>(),
            _ => null,
            _ => false,
            (0, 0, 0));
        Check("SceneExpansion VisibleOnly ohne Auswahl + Landscape uncached -> Owner angefragt",
            landscapeVisibleOnlyUncached.OwnersToRequest.Count == 1
            && ReferenceEquals(landscapeVisibleOnlyUncached.OwnersToRequest[0].Owner, landscape),
            $"req={landscapeVisibleOnlyUncached.OwnersToRequest.Count}");

        // 2d) Landscape reserviert Owner-Budget: 13 nähere Prefabs -> 12 Prefabs + Landscape, Landscape zuerst
        var nearPrefabs = Enumerable.Range(0, 13)
            .Select(i => Mk($"Near{i}", "PrefabActor_C", x: i + 1, exportIndex: i))
            .ToArray();
        var farLandscape = Mk("LandscapeProxyFar", "LandscapeStreamingProxy", x: 100000, exportIndex: 99);
        var landscapeBudget = SceneExpansionPlanner.Build(
            SceneBuildMode.WholeMap,
            nearPrefabs.Append(farLandscape).ToArray(),
            Array.Empty<MapObject>(),
            _ => null,
            _ => false,
            (0, 0, 0));
        Check("SceneExpansion Landscape zuerst + ohne Owner-Budget (13 Prefabs -> 12 + Landscape)",
            landscapeBudget.OwnersToRequest.Count == 13
            && ReferenceEquals(landscapeBudget.OwnersToRequest[0].Owner, farLandscape)
            && landscapeBudget.OwnersToRequest.Skip(1).Count(r => r.Owner.ClassName == "PrefabActor_C") == 12
            && landscapeBudget.TotalOwners == 14,
            $"req={landscapeBudget.OwnersToRequest.Count} first={(landscapeBudget.OwnersToRequest.Count > 0 ? landscapeBudget.OwnersToRequest[0].Owner.Name : "<none>")} totalOwners={landscapeBudget.TotalOwners}");

        // 2e) Landscape-Cap: 8 Landscapes -> nur die 6 nächsten werden angefragt (Region-Modus)
        var manyLandscapes = Enumerable.Range(0, 8)
            .Select(i => Mk($"Landscape{i}", "LandscapeStreamingProxy", x: (i + 1) * 100f, exportIndex: i))
            .ToArray();
        var landscapeCap = SceneExpansionPlanner.Build(
            SceneBuildMode.WholeMap,
            manyLandscapes,
            Array.Empty<MapObject>(),
            _ => null,
            _ => false,
            (0, 0, 0));
        Check("SceneExpansion Landscape-Cap: 8 Landscapes -> 6 nächste Requests",
            SceneExpansionPlanner.MaxLandscapeOwnersPerRebuild == 6
            && landscapeCap.OwnersToRequest.Count == 6
            && landscapeCap.OwnersToRequest.All(r => r.Owner.Name != "Landscape6" && r.Owner.Name != "Landscape7")
            && ReferenceEquals(landscapeCap.OwnersToRequest[0].Owner, manyLandscapes[0])
            && landscapeCap.TotalOwners == 8,
            $"req={landscapeCap.OwnersToRequest.Count} first={(landscapeCap.OwnersToRequest.Count > 0 ? landscapeCap.OwnersToRequest[0].Owner.Name : "<none>")} totalOwners={landscapeCap.TotalOwners}");

        // 2f) Landscape-Cap verbraucht kein Prefab-Budget: 6 Landscapes + 20 Prefabs -> 6 + 12
        var capPrefabs = Enumerable.Range(0, 20)
            .Select(i => Mk($"CapPrefab{i}", "PrefabActor_C", x: 100000 + i, exportIndex: 100 + i))
            .ToArray();
        var landscapeCapWithPrefabs = SceneExpansionPlanner.Build(
            SceneBuildMode.WholeMap,
            manyLandscapes.Concat(capPrefabs).ToArray(),
            Array.Empty<MapObject>(),
            _ => null,
            _ => false,
            (0, 0, 0));
        Check("SceneExpansion Landscape-Cap lässt Prefab-Budget unberührt (6 + 12)",
            landscapeCapWithPrefabs.OwnersToRequest.Count(r => r.Owner.ClassName == "LandscapeStreamingProxy") == 6
            && landscapeCapWithPrefabs.OwnersToRequest.Count(r => r.Owner.ClassName == "PrefabActor_C") == 12
            && landscapeCapWithPrefabs.OwnersToRequest.Count == 18,
            $"landscapes={landscapeCapWithPrefabs.OwnersToRequest.Count(r => r.Owner.ClassName == "LandscapeStreamingProxy")} prefabs={landscapeCapWithPrefabs.OwnersToRequest.Count(r => r.Owner.ClassName == "PrefabActor_C")} req={landscapeCapWithPrefabs.OwnersToRequest.Count}");

        // 2g) Gecachte Landscapes jenseits des Caps liefern keine Instanzen mehr
        var landscapeCapCached = SceneExpansionPlanner.Build(
            SceneBuildMode.WholeMap,
            manyLandscapes,
            Array.Empty<MapObject>(),
            _ => new[] { new SceneNodeInfo("/Game/Landscape.L") },
            _ => true,
            (0, 0, 0));
        Check("SceneExpansion Landscape-Cap: gecachte Landscapes bleiben stabil (alle Instanzen, Cap nur neue Requests)",
            landscapeCapCached.Instances.Count == 8 && landscapeCapCached.OwnersToRequest.Count == 0,
            $"inst={landscapeCapCached.Instances.Count} req={landscapeCapCached.OwnersToRequest.Count}");

        // 2h) Editor-Gizmo (LandscapeGizmoActiveActor) verbraucht keinen Landscape-Slot
        var gizmo = Mk("Gizmo", "LandscapeGizmoActiveActor", x: 1f, exportIndex: 200);
        var gizmoPlan = SceneExpansionPlanner.Build(
            SceneBuildMode.WholeMap,
            new[] { gizmo }.Concat(manyLandscapes).ToArray(),
            Array.Empty<MapObject>(),
            _ => null,
            _ => false,
            (0, 0, 0));
        Check("SceneExpansion Landscape-Gizmo zählt nicht gegen Cap",
            SceneExpansionPlanner.IsEditorLandscapeHelper(gizmo)
            && !SceneExpansionPlanner.IsEditorLandscapeHelper(manyLandscapes[0])
            && gizmoPlan.OwnersToRequest.Count == 6
            && gizmoPlan.OwnersToRequest.All(r => r.Owner.Name != "Gizmo"),
            $"helper={SceneExpansionPlanner.IsEditorLandscapeHelper(gizmo)} req={gizmoPlan.OwnersToRequest.Count} first={(gizmoPlan.OwnersToRequest.Count > 0 ? gizmoPlan.OwnersToRequest[0].Owner.Name : "<none>")}");

        // 3) WholeMap, kein gecachter Scene -> OwnersToRequest enthält Owner
        var noCache = SceneExpansionPlanner.Build(
            SceneBuildMode.WholeMap,
            new[] { prefab },
            Array.Empty<MapObject>(),
            _ => null,
            _ => false,
            (0, 0, 0));
        Check("SceneExpansion WholeMap uncached -> OwnersToRequest",
            noCache.OwnersToRequest.Count == 1 && ReferenceEquals(noCache.OwnersToRequest[0].Owner, prefab)
            && noCache.Instances.Count == 0 && noCache.PendingNodes == 0 && noCache.TotalOwners == 1 && noCache.TotalNodes == 0,
            $"req={noCache.OwnersToRequest.Count} owner={(noCache.OwnersToRequest.Count == 1 ? noCache.OwnersToRequest[0].Owner.Name : "<none>")} inst={noCache.Instances.Count} pending={noCache.PendingNodes}");

        // 4) WholeMap, gecachte Scene + assetReady=true -> Instance mit korrektem NodeIndex/MeshPath
        var nodes = new[] { new SceneNodeInfo("/Game/Mesh.A"), new SceneNodeInfo("/Game/Mesh.B") };
        var cachedReady = SceneExpansionPlanner.Build(
            SceneBuildMode.WholeMap,
            new[] { prefab },
            Array.Empty<MapObject>(),
            o => ReferenceEquals(o, prefab) ? nodes : null,
            _ => true,
            (0, 0, 0));
        Check("SceneExpansion WholeMap cached+ready -> Instances korrekt",
            cachedReady.OwnersToRequest.Count == 0 && cachedReady.Instances.Count == 2 && cachedReady.PendingNodes == 0
            && cachedReady.TotalOwners == 1 && cachedReady.TotalNodes == 2
            && ReferenceEquals(cachedReady.Instances[0].Owner, prefab) && cachedReady.Instances[0].NodeIndex == 0 && cachedReady.Instances[0].MeshPath == "/Game/Mesh.A"
            && ReferenceEquals(cachedReady.Instances[1].Owner, prefab) && cachedReady.Instances[1].NodeIndex == 1 && cachedReady.Instances[1].MeshPath == "/Game/Mesh.B",
            $"req={cachedReady.OwnersToRequest.Count} inst={cachedReady.Instances.Count} pending={cachedReady.PendingNodes} totalNodes={cachedReady.TotalNodes} n0={(cachedReady.Instances.Count > 0 ? cachedReady.Instances[0].MeshPath : "<none>")}");

        // 5) assetReady=false -> PendingNodes=1, keine Instance (kein Marker)
        var notReady = SceneExpansionPlanner.Build(
            SceneBuildMode.WholeMap,
            new[] { prefab },
            Array.Empty<MapObject>(),
            _ => new[] { new SceneNodeInfo("/Game/Mesh.Pending") },
            _ => false,
            (0, 0, 0));
        Check("SceneExpansion assetReady=false -> pending, keine Instance",
            notReady.OwnersToRequest.Count == 0 && notReady.Instances.Count == 0 && notReady.PendingNodes == 1
            && notReady.TotalOwners == 1 && notReady.TotalNodes == 1,
            $"req={notReady.OwnersToRequest.Count} inst={notReady.Instances.Count} pending={notReady.PendingNodes}");

        // 6) Budgets: >12 expandierbare Owner -> OwnersToRequest.Count==12; >256 Nodes -> Instances.Count==256
        var manyOwners = Enumerable.Range(0, 20)
            .Select(i => Mk($"P{i}", "PrefabActor_C", x: i * 10, exportIndex: i))
            .ToArray();
        var manyOwnerPlan = SceneExpansionPlanner.Build(
            SceneBuildMode.WholeMap,
            manyOwners,
            Array.Empty<MapObject>(),
            _ => null,
            _ => false,
            (0, 0, 0));
        Check("SceneExpansion Owner-Budget >12 -> 12 Requests",
            manyOwnerPlan.OwnersToRequest.Count == 12 && manyOwnerPlan.TotalOwners == 20 && manyOwnerPlan.Instances.Count == 0,
            $"req={manyOwnerPlan.OwnersToRequest.Count} totalOwners={manyOwnerPlan.TotalOwners}");

        var manyNodes = Enumerable.Range(0, 300).Select(i => new SceneNodeInfo($"/Game/Mesh.{i}")).ToArray();
        var bigOwner = Mk("BigPrefab", "PrefabActor_C", exportIndex: 1);
        var manyNodePlan = SceneExpansionPlanner.Build(
            SceneBuildMode.WholeMap,
            new[] { bigOwner },
            Array.Empty<MapObject>(),
            _ => manyNodes,
            _ => true,
            (0, 0, 0));
        Check("SceneExpansion Node-Budget >256 -> 256 Instances",
            manyNodePlan.Instances.Count == 256 && manyNodePlan.PendingNodes == 44
            && manyNodePlan.TotalNodes == 300 && manyNodePlan.TotalOwners == 1,
            $"inst={manyNodePlan.Instances.Count} pending={manyNodePlan.PendingNodes} totalNodes={manyNodePlan.TotalNodes}");

        // 7) Priorisierung: selektierter Owner trotz größerer Distanz zuerst
        var farSelected = Mk("FarSel", "PrefabActor_C", x: 10000, exportIndex: 2);
        var nearUnselected = Mk("Near", "PrefabActor_C", x: 10, exportIndex: 1);
        var prio = SceneExpansionPlanner.Build(
            SceneBuildMode.WholeMap,
            new[] { nearUnselected, farSelected },
            new[] { farSelected },
            _ => null,
            _ => false,
            (0, 0, 0));
        Check("SceneExpansion Priorität: selektierter Owner zuerst",
            prio.OwnersToRequest.Count == 2
            && ReferenceEquals(prio.OwnersToRequest[0].Owner, farSelected)
            && ReferenceEquals(prio.OwnersToRequest[1].Owner, nearUnselected),
            $"first={(prio.OwnersToRequest.Count > 0 ? prio.OwnersToRequest[0].Owner.Name : "<none>")} second={(prio.OwnersToRequest.Count > 1 ? prio.OwnersToRequest[1].Owner.Name : "<none>")}");

        // 8) Distanz-/Determinismus: gleicher Input -> gleiche Reihenfolge (ExportIndex/Name Tie-Breaker)
        var dFar = Mk("D", "PrefabActor_C", x: 500, exportIndex: 5);
        var dNear = Mk("A", "PrefabActor_C", x: 10, exportIndex: 5);
        var dTieB = Mk("B", "PrefabActor_C", x: 10, exportIndex: 5);
        var dTieA = Mk("A2", "PrefabActor_C", x: 10, exportIndex: 4);
        var det1 = SceneExpansionPlanner.Build(SceneBuildMode.WholeMap, new[] { dFar, dTieB, dNear, dTieA }, Array.Empty<MapObject>(), _ => null, _ => false, (0, 0, 0));
        var det2 = SceneExpansionPlanner.Build(SceneBuildMode.WholeMap, new[] { dFar, dTieB, dNear, dTieA }, Array.Empty<MapObject>(), _ => null, _ => false, (0, 0, 0));
        var names1 = string.Join(",", det1.OwnersToRequest.Select(r => r.Owner.Name));
        var names2 = string.Join(",", det2.OwnersToRequest.Select(r => r.Owner.Name));
        Check("SceneExpansion deterministisch + Distanz/ExportIndex/Name Tie-Breaker",
            names1 == names2 && names1 == "A2,A,B,D",
            $"run1={names1} run2={names2}");

        // 9) Deleted/!HasTransform/NaN -> kein Kandidat
        var deleted = Mk("Del", "PrefabActor_C", deleted: true);
        var noTransform = Mk("NoT", "PrefabActor_C", hasTransform: false);
        var nan = Mk("NaN", "PrefabActor_C");
        nan.X = float.NaN;
        var filtered = SceneExpansionPlanner.Build(
            SceneBuildMode.WholeMap,
            new[] { deleted, noTransform, nan, staticMesh },
            Array.Empty<MapObject>(),
            _ => null,
            _ => false,
            (0, 0, 0));
        Check("SceneExpansion filtert Deleted/!HasTransform/NaN/nicht-expandierbar",
            filtered.TotalOwners == 0 && filtered.OwnersToRequest.Count == 0 && filtered.Instances.Count == 0,
            $"totalOwners={filtered.TotalOwners} req={filtered.OwnersToRequest.Count}");
    }

    private static void LandscapeLayerPlannerChecks()
    {
        Console.WriteLine("LandscapeLayerPlanner (pure semantics):");

        var allocations = new[]
        {
            new LandscapeLayerAllocation("dirt_blend", 0, 0),
            new LandscapeLayerAllocation("grass_blend", 0, 1),
            new LandscapeLayerAllocation("rock_blend", 0, 2),
            new LandscapeLayerAllocation("exposed", 0, 3),
            new LandscapeLayerAllocation("hill", 1, 0),
            new LandscapeLayerAllocation("watered", 1, 2),
        };

        // 1) Top-4 aus 6 Layern, absteigend, auf Summe 1 normalisiert
        var plan = LandscapeLayerPlanner.Plan(allocations, new[] { 6f, 5f, 4f, 3f, 2f, 1f });
        var sum = plan.Slots.Sum(s => s.Weight);
        Check("LandscapeLayerPlanner Top-4 bei 6 Layern + Normalisierung",
            plan.Slots.Count == 4
            && plan.Slots.Select(s => s.LayerName).SequenceEqual(new[] { "dirt_blend", "grass_blend", "rock_blend", "exposed" })
            && MathF.Abs(sum - 1f) < 1e-5f
            && MathF.Abs(plan.Slots[0].Weight - 6f / 18f) < 1e-5f
            && MathF.Abs(plan.TotalWeight - 18f) < 1e-5f,
            $"slots={string.Join(",", plan.Slots.Select(s => s.LayerName + ":" + s.Weight.ToString("0.###", CultureInfo.InvariantCulture)))} sum={sum}");

        // 2) Deterministisch + Tie-Break nach Allokationsreihenfolge
        var tieA = LandscapeLayerPlanner.Plan(allocations, new[] { 1f, 1f, 1f, 1f, 1f, 1f });
        var tieB = LandscapeLayerPlanner.Plan(allocations, new[] { 1f, 1f, 1f, 1f, 1f, 1f });
        Check("LandscapeLayerPlanner deterministisch + Tie-Break Allokationsreihenfolge",
            tieA.Slots.Select(s => s.AllocationIndex).SequenceEqual(new[] { 0, 1, 2, 3 })
            && tieA.Slots.Select(s => s.LayerName).SequenceEqual(tieB.Slots.Select(s => s.LayerName))
            && tieA.Slots.All(s => MathF.Abs(s.Weight - 0.25f) < 1e-5f),
            $"order={string.Join(",", tieA.Slots.Select(s => s.LayerName))}");

        // 3) Fehlende Weightmap -> erster Layer dominant (Fallback), kein leeres Plan
        var fallback = LandscapeLayerPlanner.Plan(allocations, null);
        var noAllocations = LandscapeLayerPlanner.Plan(Array.Empty<LandscapeLayerAllocation>(), new[] { 1f });
        Check("LandscapeLayerPlanner fehlende Weightmap -> erster Layer dominant",
            fallback.UsedFallback && fallback.Slots.Count == 1 && fallback.Slots[0].LayerName == "dirt_blend"
            && MathF.Abs(fallback.Slots[0].Weight - 1f) < 1e-5f
            && noAllocations.Slots.Count == 0 && !noAllocations.UsedFallback,
            $"fallback={fallback.UsedFallback} slots={fallback.Slots.Count} empty={noAllocations.Slots.Count}");

        // 4) Ungültige Gewichte werden geklemmt
        Check("LandscapeLayerPlanner NaN/Inf/negativ -> 0",
            LandscapeLayerPlanner.Sanitize(float.NaN) == 0f
            && LandscapeLayerPlanner.Sanitize(float.PositiveInfinity) == 0f
            && LandscapeLayerPlanner.Sanitize(-2f) == 0f
            && LandscapeLayerPlanner.Sanitize(0.5f) == 0.5f);

        // 5) Token-Matching Layer -> Texturparameter
        var matches = new[]
        {
            ("grass_blend", "Grass A"), ("dirt_blend", "Soil A"), ("rock_blend", "Rock a"),
            ("exposed", "P1 A"), ("hill", "P3 A"), ("gravel", "Gravel A"), ("scrub", "Scrub A"),
            ("watered", "Soil A"), ("unbekannt", ""),
        };
        Check("LandscapeLayerPlanner Token-Matching (grass/dirt/rock/exposed/hill/gravel/scrub/water)",
            matches.All(m => LandscapeLayerPlanner.MatchTextureParameter(m.Item1) == m.Item2),
            string.Join(",", matches.Select(m => m.Item1 + "->" + LandscapeLayerPlanner.MatchTextureParameter(m.Item1))));

        // 6) Textur-Fallback: Token fehlt -> PM_Diffuse -> Diffuse -> erste Textur -> null
        Check("LandscapeLayerPlanner Textur-Fallback PM_Diffuse/Diffuse/erste",
            LandscapeLayerPlanner.ResolveTextureParameter("grass_blend", new[] { "noise", "Grass A" }) == "Grass A"
            && LandscapeLayerPlanner.ResolveTextureParameter("unbekannt", new[] { "noise", "PM_Diffuse" }) == "PM_Diffuse"
            && LandscapeLayerPlanner.ResolveTextureParameter("unbekannt", new[] { "noise", "Diffuse" }) == "Diffuse"
            && LandscapeLayerPlanner.ResolveTextureParameter("unbekannt", new[] { "noise" }) == "noise"
            && LandscapeLayerPlanner.ResolveTextureParameter("grass_blend", Array.Empty<string>()) is null,
            $"grass={LandscapeLayerPlanner.ResolveTextureParameter("grass_blend", new[] { "noise", "Grass A" })} unknown={LandscapeLayerPlanner.ResolveTextureParameter("unbekannt", new[] { "noise" })}");

        // 7) Vertex-Blend: normalisiert, Guard bei Summe 0
        var blendPlan = LandscapeLayerPlanner.Plan(new[]
        {
            new LandscapeLayerAllocation("a", 0, 0),
            new LandscapeLayerAllocation("b", 0, 1),
        }, new[] { 3f, 1f });
        var blend = LandscapeLayerPlanner.Blend(blendPlan, new[] { 3f, 1f });
        var zeroBlend = LandscapeLayerPlanner.Blend(blendPlan, new[] { 0f, 0f });
        Check("LandscapeLayerPlanner Vertex-Blend normalisiert + Guard",
            MathF.Abs(blend.X - 0.75f) < 1e-5f && MathF.Abs(blend.Y - 0.25f) < 1e-5f
            && MathF.Abs(zeroBlend.X - 1f) < 1e-5f && zeroBlend.Y == 0f,
            $"blend=({blend.X},{blend.Y}) zero=({zeroBlend.X},{zeroBlend.Y})");

        // 8) Weightmap-Kanal -> Byte-Offset (BGRA: R=2, G=1, B=0, A=3)
        Check("LandscapeLayerPlanner Kanal-Mapping BGRA/RGBA",
            LandscapeLayerPlanner.ChannelByteOffset(0, true) == 2
            && LandscapeLayerPlanner.ChannelByteOffset(1, true) == 1
            && LandscapeLayerPlanner.ChannelByteOffset(2, true) == 0
            && LandscapeLayerPlanner.ChannelByteOffset(3, true) == 3
            && LandscapeLayerPlanner.ChannelByteOffset(0, false) == 0
            && LandscapeLayerPlanner.ChannelByteOffset(3, false) == 3);
    }

    private static void SelectionIndexMapperChecks()
    {
        var a = new MapObject { Name = "A" };
        var b = new MapObject { Name = "B" };
        var c = new MapObject { Name = "C" };
        var visible = new[] { a, b, c };

        var mapped = SelectionIndexMapper.FromObjects(new[] { c, a }, visible);
        Check("SelectionIndexMapper.FromObjects keeps selection order",
            mapped.Indices.SequenceEqual(new[] { 2, 0 }),
            $"indices={string.Join(",", mapped.Indices)}");

        var twin = new MapObject { Name = "A" }; // same name, different reference
        var skipped = SelectionIndexMapper.FromObjects(new[] { twin, b }, visible);
        Check("SelectionIndexMapper.FromObjects uses reference identity and skips non-visible objects",
            skipped.Indices.SequenceEqual(new[] { 1 }) && skipped.PrimaryIndex == 1,
            $"indices={string.Join(",", skipped.Indices)} primary={skipped.PrimaryIndex}");

        var empty = SelectionIndexMapper.FromObjects(Array.Empty<MapObject>(), visible);
        Check("SelectionIndexMapper.FromObjects empty selection -> no indices, no primary",
            empty.Indices.Count == 0 && empty.PrimaryIndex is null);

        var primaryFirst = SelectionIndexMapper.FromObjects(new[] { b, c, a }, visible);
        Check("SelectionIndexMapper.FromObjects primary is the first surviving index",
            primaryFirst.Indices.SequenceEqual(new[] { 1, 2, 0 }) && primaryFirst.PrimaryIndex == 1,
            $"primary={primaryFirst.PrimaryIndex}");

        (int Index, MapObject? Obj)[] rows = { (2, c), (0, a) };
        var grid = SelectionIndexMapper.FromGrid(rows, null, visible);
        Check("SelectionIndexMapper.FromGrid rows -> objects in grid row order",
            grid.Selected.SequenceEqual(new[] { c, a }),
            $"count={grid.Selected.Count}");

        var currentPrimary = SelectionIndexMapper.FromGrid(rows, (0, a), visible);
        Check("SelectionIndexMapper.FromGrid current row -> primary even when not first selected",
            ReferenceEquals(currentPrimary.Primary, a),
            $"primary={currentPrimary.Primary?.Name}");

        var fallback = SelectionIndexMapper.FromGrid(rows, (3, c), visible);
        Check("SelectionIndexMapper.FromGrid invalid current row -> FirstOrDefault fallback",
            ReferenceEquals(fallback.Primary, c),
            $"primary={fallback.Primary?.Name}");

        var emptyGrid = SelectionIndexMapper.FromGrid(
            Array.Empty<(int Index, MapObject? Obj)>(), null, visible);
        Check("SelectionIndexMapper.FromGrid empty selection -> no objects, no primary",
            emptyGrid.Selected.Count == 0 && emptyGrid.Primary is null);

        var bounded = SelectionIndexMapper.FromGrid(
            new[]
            {
                (Index: 3, Obj: (MapObject?)c),
                (Index: -1, Obj: (MapObject?)b),
                (Index: 1, Obj: (MapObject?)b),
            },
            null, visible);
        Check("SelectionIndexMapper.FromGrid defensively skips out-of-range rows",
            bounded.Selected.Count == 1 && ReferenceEquals(bounded.Selected[0], b)
            && ReferenceEquals(bounded.Primary, b),
            $"count={bounded.Selected.Count}");
    }

    private static void RegionSitesPlannerChecks()
    {
        Console.WriteLine("RegionSitesPlanner (pure semantics):");
        var mapPaths = new[]
        {
            "/Game/Maps/Faustite/F/Faustite_X2_Y3.umap",
            "/Game/Maps/Faustite/F/Faustite_X2_Y2.umap",
        };
        var regionKey = MapRegions.FromMapPath(mapPaths[0])!.Key; // "trumbull-valley"

        var noTile = RegionSitesPlanner.Plan("missing_region", mapPaths, _ => "tgc", _ => Array.Empty<TgcPatcher.SiteBox>());
        Check("RegionSitesPlanner.Plan no tile map -> Ok=false, exact status, empty entries",
            !noTile.Ok && noTile.Entries.Count == 0
            && noTile.Status == "region 'missing_region': no tile maps found.",
            $"ok={noTile.Ok} entries={noTile.Entries.Count} status={noTile.Status}");

        var noTgc = RegionSitesPlanner.Plan(regionKey, mapPaths, _ => null, _ => Array.Empty<TgcPatcher.SiteBox>());
        Check("RegionSitesPlanner.Plan no tgc -> Ok=false, exact status",
            !noTgc.Ok && noTgc.Entries.Count == 0
            && noTgc.Status == $"region '{regionKey}': no .tgc tag database found.",
            $"ok={noTgc.Ok} status={noTgc.Status}");

        var parseFail = RegionSitesPlanner.Plan(regionKey, mapPaths, _ => "tgc", _ => throw new InvalidOperationException("boom"));
        Check("RegionSitesPlanner.Plan parse exception -> Ok=false, status preserves message",
            !parseFail.Ok && parseFail.Entries.Count == 0
            && parseFail.Status == $"region '{regionKey}': tgc parse failed: boom",
            $"ok={parseFail.Ok} status={parseFail.Status}");

        var boxes = new[]
        {
            new TgcPatcher.SiteBox { SiteType = "Base", Tile = "Faustite_X2_Y3", Path = "Faustite_X2_Y3:PersistentLevel.Site" },
        };
        string? seenTgc = null;
        var ok = RegionSitesPlanner.Plan(regionKey, mapPaths, _ => "faustite.tgc", p => { seenTgc = p; return boxes; });
        var regionDisplay = MapRegions.FromMapPath(mapPaths[0])?.Display ?? regionKey;
        var expectedStatus = $"region '{regionDisplay}': {ok.Entries.Count} site(s) across all tiles. " +
                             "Selecting a site loads its tile automatically and jumps to it.";
        Check("RegionSitesPlanner.Plan success -> Ok=true, exact status, entries built, tgc path passed through",
            ok.Ok && seenTgc == "faustite.tgc" && ok.Status == expectedStatus,
            $"ok={ok.Ok} seenTgc={seenTgc} entries={ok.Entries.Count} status={ok.Status}");

        // ensure entries come from SiteEntryBuilder.BuildForRegion (same result)
        var expectedEntries = SiteEntryBuilder.BuildForRegion(boxes, mapPaths);
        Check("RegionSitesPlanner.Plan success entries match SiteEntryBuilder.BuildForRegion",
            ok.Entries.Count == expectedEntries.Count
            && ok.Entries.Zip(expectedEntries, (a, b) => a.Label == b.Label && a.Index == b.Index && a.Tile == b.Tile).All(x => x),
            $"entries={ok.Entries.Count} expected={expectedEntries.Count}");
    }

    private static void EditStatusFormatterChecks()
    {
        Check("EditStatusFormatter.NothingToUndo/Redo exact strings",
            EditStatusFormatter.NothingToUndo() == "nothing to undo"
            && EditStatusFormatter.NothingToRedo() == "nothing to redo");

        Check("EditStatusFormatter.Moved/MovedTogether exact strings",
            EditStatusFormatter.Moved("crate (1.0, 2.0)", 3) == "moved crate (1.0, 2.0)   |   undo: 3  (Ctrl+Z)"
            && EditStatusFormatter.MovedTogether(5, 7) == "moved 5 objects together   |   undo: 7  (Ctrl+Z)");

        Check("EditStatusFormatter.Rotated/Scaled exact strings",
            EditStatusFormatter.Rotated("door (yaw 90)", 2) == "rotated door (yaw 90)   |   undo: 2  (Ctrl+Z)"
            && EditStatusFormatter.Scaled("wall (1.5x)", 4) == "scaled wall (1.5x)   |   undo: 4  (Ctrl+Z)");

        Check("EditStatusFormatter.Deleted/DeletedSelection exact strings",
            EditStatusFormatter.Deleted("crate", 1) == "deleted crate (hidden far away on export)   |   undo: 1  (Ctrl+Z)"
            && EditStatusFormatter.DeletedSelection(9, 6) == "deleted 9 objects (selection)   |   undo: 6  (Ctrl+Z)");

        Check("EditStatusFormatter.HeightAdjusted sign/format exact",
            EditStatusFormatter.HeightAdjusted(2, 150f, 1.5f, 3) == $"height adjusted: 2 object(s) by +{1.5f:0.###} m   |   undo: 3  (Ctrl+Z)"
            && EditStatusFormatter.HeightAdjusted(1, -25f, -0.25f, 1) == $"height adjusted: 1 object(s) by -{0.25f:0.###} m   |   undo: 1  (Ctrl+Z)",
            EditStatusFormatter.HeightAdjusted(2, 150f, 1.5f, 3));

        Check("EditStatusFormatter.Undo/Redo exact strings",
            EditStatusFormatter.Undo(2, 5, 1) == "undo: 2 object(s) restored   |   undo: 5, redo: 1  (Ctrl+Y)"
            && EditStatusFormatter.Redo(2, 6, 0) == "redo: 2 object(s) reapplied   |   undo: 6, redo: 0");
    }

    private static void SetMapSitesPlannerChecks()
    {
        Console.WriteLine("SetMapSitesPlanner (pure semantics):");
        var mapPath = "/Game/Maps/Faustite/F/Faustite_X2_Y3.umap";
        var objects = new[] { new MapObject { Name = "Obj", X = 10, Y = 20, Z = 0 } };

        var noTgc = SetMapSitesPlanner.Compute(mapPath, _ => null, _ => throw new InvalidOperationException("should not read"), objects, 0, 0);
        Check("SetMapSitesPlanner.Compute no tgc -> empty sites, empty tile entries",
            noTgc.Sites.Count == 0 && noTgc.Entries.Count == 0);

        var boxes = new[]
        {
            new TgcPatcher.SiteBox { SiteType = "HomeSite", Tile = "Faustite_X2_Y3", Path = "Faustite_X2_Y3:Site", X = 10, Y = 20, ExtentX = 500, ExtentY = 500 },
        };
        string? seenFind = null, seenRead = null;
        var ok = SetMapSitesPlanner.Compute(mapPath,
            p => { seenFind = p; return "faustite.tgc"; },
            p => { seenRead = p; return boxes; },
            objects, 100, 200);
        var expectedEntries = SiteEntryBuilder.BuildForTile(boxes, objects, MapDisplayHelpers.TileNameFromPath(mapPath), 100, 200);
        Check("SetMapSitesPlanner.Compute success -> passes paths/offsets, entries match BuildForTile",
            seenFind == mapPath && seenRead == "faustite.tgc"
            && ok.Sites.Count == 1
            && ok.Entries.Count == expectedEntries.Count
            && ok.Entries.Zip(expectedEntries, (a, b) => a.Label == b.Label && a.Index == b.Index && a.Tile == b.Tile).All(x => x),
            $"find={seenFind} read={seenRead} entries={ok.Entries.Count}");

        var readThrows = SetMapSitesPlanner.Compute(mapPath, _ => "tgc", _ => throw new InvalidOperationException("boom"), objects, 0, 0);
        Check("SetMapSitesPlanner.Compute readBoxes throws -> empty sites fallback",
            readThrows.Sites.Count == 0 && readThrows.Entries.Count == 0);

        var findThrows = SetMapSitesPlanner.Compute(mapPath, _ => throw new InvalidOperationException("boom"), _ => boxes, objects, 0, 0);
        Check("SetMapSitesPlanner.Compute findTgcPath throws -> empty sites fallback",
            findThrows.Sites.Count == 0 && findThrows.Entries.Count == 0);
    }

    private static void SetMapViewPlannerChecks()
    {
        Console.WriteLine("SetMapViewPlanner (pure semantics):");
        var model = new MapModel
        {
            Path = "/Game/Maps/Faustite/F/Faustite_X2_Y3.umap",
            TotalExports = 10, FailedExports = 1, LoadMs = 42,
            HasWorldTileOffset = true, WorldTileOffsetX = 100, WorldTileOffsetY = 200,
            Objects = new List<MapObject> { new() { Name = "A" } },
        };
        var bgRegion = MapRegions.FromMapPath(model.Path)!;
        var bgAsset = BgMaps.AssetFor(bgRegion, model.Path) ?? "-";
        var bgMap = new BgMapInfo(true, 1, 2, 3, 4);
        var plan = SetMapViewPlanner.Plan(model, bgRegion, bgAsset, pendingSiteIndex: 2, siteCount: 5, bgMap);

        var expectedBgInfo = $"Hintergrund: {bgRegion.Display} | Asset: {bgAsset} | Verankerung: automatisch (Tile-Offset)";
        var expectedStatus = MapStatusBuilder.Build(new MapStatusInput(
            model.Path, 10, 1, 1, 42, bgRegion.Display, bgAsset,
            true, 100, 200, true, 1, 2, 3, 4, null));

        Check("SetMapViewPlanner.Plan bg info + status exact, valid pending selected",
            plan.BackgroundInfo == expectedBgInfo
            && plan.PendingSiteSelectIndex == 2
            && plan.Status == expectedStatus,
            $"pending={plan.PendingSiteSelectIndex} bg={plan.BackgroundInfo}");

        var noPending = SetMapViewPlanner.Plan(model, bgRegion, bgAsset, pendingSiteIndex: -1, siteCount: 5, bgMap);
        Check("SetMapViewPlanner.Plan no pending -> PendingSiteSelectIndex null",
            noPending.PendingSiteSelectIndex is null);

        var outOfRange = SetMapViewPlanner.Plan(model, bgRegion, bgAsset, pendingSiteIndex: 5, siteCount: 5, bgMap);
        Check("SetMapViewPlanner.Plan out-of-range pending -> null (MainForm keeps pending unchanged)",
            outOfRange.PendingSiteSelectIndex is null);

        var fallbackRegion = MapRegions.TrumbullValley;
        var fallbackAsset = "-";
        var fallback = SetMapViewPlanner.Plan(
            new MapModel { Path = "/Game/Maps/Unknown/X.umap", Objects = new List<MapObject>() },
            fallbackRegion, fallbackAsset, -1, 0, new BgMapInfo(false, 0, 0, 0, 0));
        Check("SetMapViewPlanner.Plan formats given region/asset background info + status",
            fallback.BackgroundInfo == $"Hintergrund: {fallbackRegion.Display} | Asset: {fallbackAsset} | Verankerung: automatisch (Tile-Offset)"
            && fallback.Status.Contains(fallbackRegion.Display, StringComparison.Ordinal),
            $"info={fallback.BackgroundInfo}");
    }

    private static void NudgeMapperChecks()
    {
        Console.WriteLine("NudgeMapper (pure semantics):");
        Check("NudgeMapper.Map W normal -> +X 100cm",
            NudgeMapper.Map('W', false) == new NudgeDelta(100f, 0f, 0f),
            $"got={NudgeMapper.Map('W', false)}");
        Check("NudgeMapper.Map S normal -> -X 100cm",
            NudgeMapper.Map('S', false) == new NudgeDelta(-100f, 0f, 0f),
            $"got={NudgeMapper.Map('S', false)}");
        Check("NudgeMapper.Map A normal -> -Y 100cm",
            NudgeMapper.Map('A', false) == new NudgeDelta(0f, -100f, 0f),
            $"got={NudgeMapper.Map('A', false)}");
        Check("NudgeMapper.Map D normal -> +Y 100cm",
            NudgeMapper.Map('D', false) == new NudgeDelta(0f, 100f, 0f),
            $"got={NudgeMapper.Map('D', false)}");
        Check("NudgeMapper.Map Z normal -> +Z 100cm",
            NudgeMapper.Map('Z', false) == new NudgeDelta(0f, 0f, 100f),
            $"got={NudgeMapper.Map('Z', false)}");
        Check("NudgeMapper.Map Shift fine step (W/A/Z sample)",
            NudgeMapper.Map('W', true) == new NudgeDelta(10f, 0f, 0f)
            && NudgeMapper.Map('A', true) == new NudgeDelta(0f, -10f, 0f)
            && NudgeMapper.Map('D', true) == new NudgeDelta(0f, 10f, 0f)
            && NudgeMapper.Map('S', true) == new NudgeDelta(-10f, 0f, 0f),
            $"W={NudgeMapper.Map('W', true)} A={NudgeMapper.Map('A', true)}");
        Check("NudgeMapper.Map Shift+Z -> down -10cm (fine)",
            NudgeMapper.Map('Z', true) == new NudgeDelta(0f, 0f, -10f),
            $"got={NudgeMapper.Map('Z', true)}");
        Check("NudgeMapper.Map unknown key -> null, case-insensitive",
            NudgeMapper.Map('X', false) is null
            && NudgeMapper.Map('w', false) == new NudgeDelta(100f, 0f, 0f)
            && NudgeMapper.Map('z', true) == new NudgeDelta(0f, 0f, -10f),
            $"X={NudgeMapper.Map('X', false)} w={NudgeMapper.Map('w', false)}");
    }

    private static void CameraMoveMapperChecks()
    {
        Console.WriteLine("CameraMoveMapper (pure semantics):");
        Check("CameraMoveMapper.Map W normal -> forward +2m",
            CameraMoveMapper.Map('W', false) == new CameraMoveDelta(0f, 0f, 2f),
            $"got={CameraMoveMapper.Map('W', false)}");
        Check("CameraMoveMapper.Map S normal -> back -2m",
            CameraMoveMapper.Map('S', false) == new CameraMoveDelta(0f, 0f, -2f),
            $"got={CameraMoveMapper.Map('S', false)}");
        Check("CameraMoveMapper.Map A normal -> left -2m",
            CameraMoveMapper.Map('A', false) == new CameraMoveDelta(-2f, 0f, 0f),
            $"got={CameraMoveMapper.Map('A', false)}");
        Check("CameraMoveMapper.Map D normal -> right +2m",
            CameraMoveMapper.Map('D', false) == new CameraMoveDelta(2f, 0f, 0f),
            $"got={CameraMoveMapper.Map('D', false)}");
        Check("CameraMoveMapper.Map Z normal -> up +2m",
            CameraMoveMapper.Map('Z', false) == new CameraMoveDelta(0f, 2f, 0f),
            $"got={CameraMoveMapper.Map('Z', false)}");
        Check("CameraMoveMapper.Map Y normal -> down -2m",
            CameraMoveMapper.Map('Y', false) == new CameraMoveDelta(0f, -2f, 0f),
            $"got={CameraMoveMapper.Map('Y', false)}");
        Check("CameraMoveMapper.Map Shift fine step (sample)",
            CameraMoveMapper.Map('W', true) == new CameraMoveDelta(0f, 0f, 0.5f)
            && CameraMoveMapper.Map('A', true) == new CameraMoveDelta(-0.5f, 0f, 0f)
            && CameraMoveMapper.Map('Z', true) == new CameraMoveDelta(0f, 0.5f, 0f)
            && CameraMoveMapper.Map('Y', true) == new CameraMoveDelta(0f, -0.5f, 0f),
            $"W={CameraMoveMapper.Map('W', true)} A={CameraMoveMapper.Map('A', true)} Z={CameraMoveMapper.Map('Z', true)} Y={CameraMoveMapper.Map('Y', true)}");
        Check("CameraMoveMapper.Map unknown/null/case-insensitive",
            CameraMoveMapper.Map('X', false) is null
            && CameraMoveMapper.Map('w', false) == new CameraMoveDelta(0f, 0f, 2f)
            && CameraMoveMapper.Map('y', true) == new CameraMoveDelta(0f, -0.5f, 0f),
            $"X={CameraMoveMapper.Map('X', false)} w={CameraMoveMapper.Map('w', false)} y={CameraMoveMapper.Map('y', true)}");
    }

    private static void ShortcutResolverChecks()
    {
        Console.WriteLine("ShortcutResolver (scope matrix):");
        static ShortcutAction Resolve(
            ShortcutKey key, bool ctrl = false, bool alt = false, bool shift = false,
            bool textInput = false, bool view3D = false, bool viewportFocused = false,
            bool transform = false) =>
            ShortcutResolver.Resolve(new ShortcutInput(
                key, Ctrl: ctrl, Alt: alt, Shift: shift, IsTextInput: textInput,
                View3DActive: view3D, ViewportFocused: viewportFocused, HasActiveTransform: transform));

        Check("ShortcutResolver text input blocks M/F/Ctrl+Z/Delete",
            Resolve(ShortcutKey.M, textInput: true).Kind == ShortcutActionKind.None
            && Resolve(ShortcutKey.F, textInput: true).Kind == ShortcutActionKind.None
            && Resolve(ShortcutKey.Z, ctrl: true, textInput: true).Kind == ShortcutActionKind.None
            && Resolve(ShortcutKey.Delete, textInput: true).Kind == ShortcutActionKind.None);

        Check("ShortcutResolver text input wins over active/focused 3D viewport",
            Resolve(ShortcutKey.W, textInput: true, view3D: true, viewportFocused: true).Kind == ShortcutActionKind.None
            && Resolve(ShortcutKey.W, alt: true, textInput: true, view3D: true, viewportFocused: true).Kind == ShortcutActionKind.None
            && Resolve(ShortcutKey.Plus, textInput: true, view3D: true, viewportFocused: true).Kind == ShortcutActionKind.None
            && Resolve(ShortcutKey.W, view3D: true, viewportFocused: true).Kind == ShortcutActionKind.Nudge);

        Check("ShortcutResolver 3D navigation requires View3D + focused viewport",
            Resolve(ShortcutKey.W, view3D: true).Kind == ShortcutActionKind.None
            && Resolve(ShortcutKey.W, alt: true, viewportFocused: true).Kind == ShortcutActionKind.None
            && Resolve(ShortcutKey.W, view3D: true, viewportFocused: true).Kind == ShortcutActionKind.Nudge);

        Check("ShortcutResolver View3D+focused+Alt+W -> CameraMove",
            Resolve(ShortcutKey.W, alt: true, view3D: true, viewportFocused: true)
                is { Kind: ShortcutActionKind.CameraMove, Camera: { } camera }
            && camera == CameraMoveMapper.Map('W', false));

        Check("ShortcutResolver View3D+focused+W -> Nudge",
            Resolve(ShortcutKey.W, view3D: true, viewportFocused: true)
                is { Kind: ShortcutActionKind.Nudge, Nudge: { } nudge }
            && nudge == NudgeMapper.Map('W', false));

        Check("ShortcutResolver Shift fine steps (nudge 10cm / camera 0.5m)",
            Resolve(ShortcutKey.W, shift: true, view3D: true, viewportFocused: true).Nudge == NudgeMapper.Map('W', true)
            && Resolve(ShortcutKey.W, alt: true, shift: true, view3D: true, viewportFocused: true).Camera
                == CameraMoveMapper.Map('W', true));

        Check("ShortcutResolver Ctrl+Z/Y -> Undo/Redo, Ctrl blocks 3D navigation",
            Resolve(ShortcutKey.Z, ctrl: true).Kind == ShortcutActionKind.Undo
            && Resolve(ShortcutKey.Y, ctrl: true).Kind == ShortcutActionKind.Redo
            && Resolve(ShortcutKey.W, ctrl: true, view3D: true, viewportFocused: true).Kind == ShortcutActionKind.None);

        Check("ShortcutResolver Escape -> CancelTransform vs ClearSelection",
            Resolve(ShortcutKey.Escape, transform: true).Kind == ShortcutActionKind.CancelTransform
            && Resolve(ShortcutKey.Escape).Kind == ShortcutActionKind.ClearSelection);

        Check("ShortcutResolver +/- only with View3D active",
            Resolve(ShortcutKey.Plus).Kind == ShortcutActionKind.None
            && Resolve(ShortcutKey.Minus).Kind == ShortcutActionKind.None
            && Resolve(ShortcutKey.Plus, view3D: true).Kind == ShortcutActionKind.ZoomIn
            && Resolve(ShortcutKey.Minus, view3D: true).Kind == ShortcutActionKind.ZoomOut);

        Check("ShortcutResolver F/M/R/S/P/V/Delete -> Fit/Mode/Character/Mesh/Delete",
            Resolve(ShortcutKey.F).Kind == ShortcutActionKind.Fit
            && Resolve(ShortcutKey.M).Kind == ShortcutActionKind.ModeMove
            && Resolve(ShortcutKey.R).Kind == ShortcutActionKind.ModeRotate
            && Resolve(ShortcutKey.S).Kind == ShortcutActionKind.ModeScale
            && Resolve(ShortcutKey.P).Kind == ShortcutActionKind.ShowCharacter
            && Resolve(ShortcutKey.V).Kind == ShortcutActionKind.MeshViewer
            && Resolve(ShortcutKey.Delete).Kind == ShortcutActionKind.DeleteSelection);

        Check("ShortcutResolver unmapped keys -> None (Y nudge missing, Alt+Y camera)",
            Resolve(ShortcutKey.None).Kind == ShortcutActionKind.None
            && Resolve(ShortcutKey.Y, view3D: true, viewportFocused: true).Kind == ShortcutActionKind.None
            && Resolve(ShortcutKey.Y, alt: true, view3D: true, viewportFocused: true)
                is { Kind: ShortcutActionKind.CameraMove, Camera: { } down }
            && down == CameraMoveMapper.Map('Y', false));
    }

    private static void MeshVisibilityPlannerChecks()
    {
        Console.WriteLine("MeshVisibilityPlanner (pure semantics):");
        static MeshAssetState Solid(string _) => MeshAssetState.Solid;
        static MeshAssetState Unknown(string _) => MeshAssetState.Unknown;
        static MeshAssetState Rejected(string _) => MeshAssetState.Rejected;

        var selected = new HashSet<MapObject>(ReferenceEqualityComparer.Instance);

        // 1. kein MeshPath -> skip
        var noMesh = new MapObject { Name = "NoMesh", ClassName = "StaticMeshActor", HasTransform = true, MeshPath = "" };
        var p1 = MeshVisibilityPlanner.Build(SceneBuildMode.VisibleOnly, new[] { noMesh }, null, selected, Unknown);
        Check("MeshVisibilityPlanner no mesh path -> skipped, no candidates",
            p1.Candidates.Count == 0 && p1.Stats.Total == 1 && p1.Stats.SkippedNoMesh == 1
            && p1.Stats.SkippedNoTransform == 0 && p1.Stats.SkippedNonVisual == 0 && p1.Stats.SkippedRejected == 0,
            $"cands={p1.Candidates.Count} total={p1.Stats.Total} noMesh={p1.Stats.SkippedNoMesh}");

        // 2. NonVisualActor (PointLight, MeshPath gesetzt) -> skip
        var light = new MapObject { Name = "L", ClassName = "PointLight", HasTransform = true, MeshPath = "/Game/Mesh.uasset" };
        var p2 = MeshVisibilityPlanner.Build(SceneBuildMode.VisibleOnly, new[] { light }, null, selected, Solid);
        Check("MeshVisibilityPlanner non-visual actor (PointLight) -> skipped",
            p2.Candidates.Count == 0 && p2.Stats.SkippedNonVisual == 1 && p2.Stats.Total == 1,
            $"cands={p2.Candidates.Count} nonVisual={p2.Stats.SkippedNonVisual}");

        // 3. Deleted / HasTransform=false / NaN (X=float.NaN) -> skip, SkippedNoTransform==3
        var deleted = new MapObject { Name = "D", HasTransform = true, Deleted = true, MeshPath = "/Game/M.uasset" };
        var noTransform = new MapObject { Name = "NT", HasTransform = false, MeshPath = "/Game/M.uasset" };
        var nan = new MapObject { Name = "NaN", HasTransform = true, X = float.NaN, MeshPath = "/Game/M.uasset" };
        var p3 = MeshVisibilityPlanner.Build(SceneBuildMode.VisibleOnly, new[] { deleted, noTransform, nan }, null, selected, Solid);
        Check("MeshVisibilityPlanner deleted/no-transform/NaN -> SkippedNoTransform==3",
            p3.Candidates.Count == 0 && p3.Stats.SkippedNoTransform == 3 && p3.Stats.Total == 3,
            $"cands={p3.Candidates.Count} noTransform={p3.Stats.SkippedNoTransform} total={p3.Stats.Total}");

        // 4. MeshPath + Unknown -> candidate Unknown, FallbackMarkers=1
        var unknownObj = new MapObject { Name = "U", ClassName = "StaticMeshActor", HasTransform = true, MeshPath = "/Game/Unknown.uasset" };
        var p4 = MeshVisibilityPlanner.Build(SceneBuildMode.VisibleOnly, new[] { unknownObj }, null, selected, Unknown);
        Check("MeshVisibilityPlanner unknown asset -> candidate Unknown, FallbackMarkers==1",
            p4.Candidates.Count == 1 && p4.Candidates[0].AssetState == MeshAssetState.Unknown
            && p4.Candidates[0].MeshPath == "/Game/Unknown.uasset"
            && p4.Stats.MeshInstances == 0 && p4.Stats.FallbackMarkers == 1,
            $"state={p4.Candidates.FirstOrDefault()?.AssetState} mesh={p4.Stats.MeshInstances} fallback={p4.Stats.FallbackMarkers}");

        // 5. MeshPath + Solid -> candidate Solid, MeshInstances=1
        var solidObj = new MapObject { Name = "S", ClassName = "StaticMeshActor", HasTransform = true, MeshPath = "/Game/Solid.uasset" };
        var p5 = MeshVisibilityPlanner.Build(SceneBuildMode.VisibleOnly, new[] { solidObj }, null, selected, Solid);
        Check("MeshVisibilityPlanner solid asset -> candidate Solid, MeshInstances==1",
            p5.Candidates.Count == 1 && p5.Candidates[0].AssetState == MeshAssetState.Solid
            && p5.Stats.MeshInstances == 1 && p5.Stats.FallbackMarkers == 0,
            $"state={p5.Candidates.FirstOrDefault()?.AssetState} mesh={p5.Stats.MeshInstances} fallback={p5.Stats.FallbackMarkers}");

        // 6. MeshPath + Rejected -> skip, SkippedRejected==1
        var rejObj = new MapObject { Name = "R", ClassName = "StaticMeshActor", HasTransform = true, MeshPath = "/Game/Rejected.uasset" };
        var p6 = MeshVisibilityPlanner.Build(SceneBuildMode.VisibleOnly, new[] { rejObj }, null, selected, Rejected);
        Check("MeshVisibilityPlanner rejected asset -> skipped, SkippedRejected==1",
            p6.Candidates.Count == 0 && p6.Stats.SkippedRejected == 1 && p6.Stats.Total == 1,
            $"cands={p6.Candidates.Count} rejected={p6.Stats.SkippedRejected}");

        // 7. Selected per Referenzidentität (Zwilling gleichen Namens nicht selektiert)
        var real = new MapObject { Name = "Twin", ClassName = "StaticMeshActor", HasTransform = true, MeshPath = "/Game/Twin.uasset" };
        var twin = new MapObject { Name = "Twin", ClassName = "StaticMeshActor", HasTransform = true, MeshPath = "/Game/Twin.uasset" };
        var sel = new HashSet<MapObject>(ReferenceEqualityComparer.Instance) { real };
        var p7 = MeshVisibilityPlanner.Build(SceneBuildMode.VisibleOnly, new[] { real, twin }, null, sel, Solid);
        Check("MeshVisibilityPlanner selection by reference identity (name twin not selected)",
            p7.Candidates.Count == 2
            && p7.Candidates[0].Selected == true && ReferenceEquals(p7.Candidates[0].Object, real)
            && p7.Candidates[1].Selected == false && ReferenceEquals(p7.Candidates[1].Object, twin),
            $"sel0={p7.Candidates.ElementAtOrDefault(0)?.Selected} sel1={p7.Candidates.ElementAtOrDefault(1)?.Selected}");

        // 8. VisibleOnly nutzt visible, WholeMap nutzt model.Objects; WholeMap null model -> leer
        var visibleObj = new MapObject { Name = "V", ClassName = "StaticMeshActor", HasTransform = true, MeshPath = "/Game/V.uasset" };
        var modelObjA = new MapObject { Name = "MA", ClassName = "StaticMeshActor", HasTransform = true, MeshPath = "/Game/MA.uasset" };
        var modelObjB = new MapObject { Name = "MB", ClassName = "StaticMeshActor", HasTransform = true, MeshPath = "/Game/MB.uasset" };
        var model = new MapModel { Objects = new List<MapObject> { modelObjA, modelObjB } };
        var p8v = MeshVisibilityPlanner.Build(SceneBuildMode.VisibleOnly, new[] { visibleObj }, model, selected, Solid);
        var p8w = MeshVisibilityPlanner.Build(SceneBuildMode.WholeMap, new[] { visibleObj }, model, selected, Solid);
        var p8n = MeshVisibilityPlanner.Build(SceneBuildMode.WholeMap, new[] { visibleObj }, null, selected, Solid);
        Check("MeshVisibilityPlanner VisibleOnly uses visible, WholeMap uses model.Objects, null model -> empty",
            p8v.Stats.Total == 1 && p8v.Candidates.Count == 1 && ReferenceEquals(p8v.Candidates[0].Object, visibleObj)
            && p8w.Stats.Total == 2 && p8w.Candidates.Count == 2
            && ReferenceEquals(p8w.Candidates[0].Object, modelObjA) && ReferenceEquals(p8w.Candidates[1].Object, modelObjB)
            && p8n.Stats.Total == 0 && p8n.Candidates.Count == 0,
            $"vTotal={p8v.Stats.Total} wTotal={p8w.Stats.Total} nTotal={p8n.Stats.Total}");

        // 9. Reihenfolge/Stats deterministisch
        var a = new MapObject { Name = "A", ClassName = "StaticMeshActor", HasTransform = true, MeshPath = "/Game/A.uasset" };
        var skip = new MapObject { Name = "Skip", ClassName = "StaticMeshActor", HasTransform = true, MeshPath = "" };
        var b = new MapObject { Name = "B", ClassName = "StaticMeshActor", HasTransform = true, MeshPath = "/Game/B.uasset" };
        var p9 = MeshVisibilityPlanner.Build(SceneBuildMode.VisibleOnly, new[] { a, skip, b }, null, selected, Solid);
        Check("MeshVisibilityPlanner deterministic order/stats (skip in middle)",
            p9.Stats.Total == 3 && p9.Stats.SkippedNoMesh == 1 && p9.Candidates.Count == 2
            && ReferenceEquals(p9.Candidates[0].Object, a) && ReferenceEquals(p9.Candidates[1].Object, b)
            && p9.Stats.MeshInstances == 2 && p9.Stats.FallbackMarkers == 0,
            $"total={p9.Stats.Total} order={(p9.Candidates.Count == 2 ? p9.Candidates[0].Object.Name + "," + p9.Candidates[1].Object.Name : "?")}");

        // 10. Leere Eingabe
        var p10 = MeshVisibilityPlanner.Build(SceneBuildMode.VisibleOnly, Array.Empty<MapObject>(), null, selected, Solid);
        Check("MeshVisibilityPlanner empty input -> empty plan, Stats.Total==0",
            p10.Candidates.Count == 0 && p10.Stats.Total == 0 && p10.Stats.MeshInstances == 0 && p10.Stats.FallbackMarkers == 0
            && p10.Stats.SkippedNoTransform == 0 && p10.Stats.SkippedNonVisual == 0 && p10.Stats.SkippedNoMesh == 0 && p10.Stats.SkippedRejected == 0,
            $"total={p10.Stats.Total} cands={p10.Candidates.Count}");

        // 11. Policy: Unknown + IncludeFallbackMarkers=false -> candidate present, FallbackMarkers==0
        var p11Model = new MapModel { Objects = new List<MapObject> { unknownObj } };
        var p11 = MeshVisibilityPlanner.Build(SceneBuildMode.WholeMap, Array.Empty<MapObject>(), p11Model, selected, Unknown, new SceneBuildPolicy(false));
        Check("MeshVisibilityPlanner WholeMap+Unknown+IncludeFallbackMarkers=false -> candidate present, FallbackMarkers==0",
            p11.Candidates.Count == 1 && p11.Candidates[0].AssetState == MeshAssetState.Unknown
            && p11.Stats.FallbackMarkers == 0 && p11.Stats.MeshInstances == 0
            && p11.Policy.IncludeFallbackMarkers == false,
            $"cands={p11.Candidates.Count} fallback={p11.Stats.FallbackMarkers} policy={p11.Policy.IncludeFallbackMarkers}");

        // 12. Default policy includes fallback markers (backward compat)
        var p12 = MeshVisibilityPlanner.Build(SceneBuildMode.VisibleOnly, new[] { unknownObj }, null, selected, Unknown);
        Check("MeshVisibilityPlanner default policy -> IncludeFallbackMarkers==true, FallbackMarkers==1",
            p12.Policy.IncludeFallbackMarkers == true && p12.Stats.FallbackMarkers == 1 && p12.Candidates.Count == 1,
            $"policy={p12.Policy.IncludeFallbackMarkers} fallback={p12.Stats.FallbackMarkers}");
    }

    private static void EventLogBufferChecks()
    {
        var now = new DateTime(2026, 12, 1, 13, 5, 7);
        var first = EventLogBuffer.Append("", "hello", now);
        var second = EventLogBuffer.Append(first, "world", now.AddSeconds(1));
        Check("EventLogBuffer.Append HH:mm:ss prefix + first line without leading newline",
            first == "[13:05:07] hello"
            && second == "[13:05:07] hello" + Environment.NewLine + "[13:05:08] world",
            $"first={first} second={second.Replace(Environment.NewLine, " / ")}");

        var seeded = string.Join(Environment.NewLine,
            Enumerable.Range(0, 200).Select(i => $"[12:00:00] old{i}"));
        var capped = EventLogBuffer.Append(seeded, "new", now);
        var cappedLines = capped.Split(new[] { Environment.NewLine }, StringSplitOptions.None);
        Check("EventLogBuffer.Append cap 200 with stable order (newest entry last)",
            cappedLines.Length == 200
            && cappedLines[0] == "[12:00:00] old1"
            && cappedLines[198] == "[12:00:00] old199"
            && cappedLines[199] == "[13:05:07] new",
            $"count={cappedLines.Length} first={cappedLines[0]} last={cappedLines[^1]}");
    }

    private static void SelectionRestoreResolverChecks()
    {
        var zombie = new MapObject { Name = "Zombie" };
        var crate = new MapObject { Name = "Crate" };
        var other = new MapObject { Name = "Other" };
        var visible = new[] { zombie, crate, other };

        var insensitive = SelectionRestoreResolver.Resolve(
            new[] { "zombie", "ZOMBIE" }, null, visible);
        Check("SelectionRestoreResolver case-insensitive names, no duplicate objects",
            insensitive.Found && insensitive.Objects.Count == 1
            && ReferenceEquals(insensitive.Objects[0], zombie)
            && ReferenceEquals(insensitive.Primary, zombie),
            $"count={insensitive.Objects.Count}");

        var withPrimary = SelectionRestoreResolver.Resolve(
            new[] { "Zombie", "Crate" }, "CRATE", visible);
        Check("SelectionRestoreResolver primary wins, visible order preserved",
            withPrimary.Found
            && withPrimary.Objects.SequenceEqual(new[] { zombie, crate })
            && ReferenceEquals(withPrimary.Primary, crate),
            $"count={withPrimary.Objects.Count} primary={withPrimary.Primary?.Name}");

        // The inline MainForm code used idxs.FirstOrDefault(...) over int: a missing primary
        // yields 0, i.e. visible[0] becomes primary even when it was not matched.
        var reordered = new[] { other, zombie, crate };
        var missingPrimary = SelectionRestoreResolver.Resolve(
            new[] { "Zombie" }, "Ghost", reordered);
        Check("SelectionRestoreResolver missing primary keeps old visible[0] fallback",
            missingPrimary.Found
            && missingPrimary.Objects.Count == 1
            && ReferenceEquals(missingPrimary.Objects[0], zombie)
            && ReferenceEquals(missingPrimary.Primary, other),
            $"primary={missingPrimary.Primary?.Name}");

        var empty = SelectionRestoreResolver.Resolve(Array.Empty<string>(), null, visible);
        var noMatch = SelectionRestoreResolver.Resolve(new[] { "Ghost" }, "", visible);
        Check("SelectionRestoreResolver empty names/no match -> not found",
            !empty.Found && empty.Objects.Count == 0 && empty.Primary is null
            && !noMatch.Found && noMatch.Objects.Count == 0 && noMatch.Primary is null,
            $"empty={empty.Found} noMatch={noMatch.Found}");
    }

    private static void HeightEditPlannerChecks()
    {
        var unchangedOwner = new MapObject { Name = "Owner", Z = 100f };
        var zero = HeightEditPlanner.Build(new[] { 0 }, _ => Array.Empty<int>(),
            new[] { unchangedOwner }, 0f);
        Check("HeightEditPlanner delta 0 -> no changes, no mutation, unchanged status",
            zero.Changes.Count == 0
            && zero.Status == "height unchanged (delta 0)"
            && unchangedOwner.Z == 100f,
            $"changes={zero.Changes.Count} status={zero.Status}");

        var owner = new MapObject { Name = "Owner", Z = 100f };
        var follower = new MapObject { Name = "Follower", Z = 200f };
        var deleted = new MapObject { Name = "Deleted", Z = 300f, Deleted = true };
        var untouched = new MapObject { Name = "Untouched", Z = 400f };
        var objects = new[] { owner, follower, deleted, untouched };
        var linkedCalls = new List<int>();
        IReadOnlyList<int> Linked(int idx)
        {
            linkedCalls.Add(idx);
            return idx == 0 ? new[] { 1, 2, 99, 0 } : Array.Empty<int>();
        }
        var plan = HeightEditPlanner.Build(new[] { 0, 2, 99 }, Linked, objects, 50f);
        Check("HeightEditPlanner deleted/invalid filter, owner-linked once, dedupe, stable order + Z mutation",
            plan.DeltaCm == 50f && plan.Status == ""
            && plan.Changes.Count == 2
            && ReferenceEquals(plan.Changes[0].Obj, owner) && plan.Changes[0].OldZ == 100f
            && ReferenceEquals(plan.Changes[1].Obj, follower) && plan.Changes[1].OldZ == 200f
            && owner.Z == 150f && follower.Z == 250f
            && deleted.Z == 300f && untouched.Z == 400f
            && linkedCalls.SequenceEqual(new[] { 0 }),
            $"changes={plan.Changes.Count} linkedCalls={string.Join(",", linkedCalls)} " +
            $"z={owner.Z}/{follower.Z}/{deleted.Z}");

        var onlyDeleted = new MapObject { Name = "Deleted", Z = 10f, Deleted = true };
        var skipped = HeightEditPlanner.Build(new[] { 0 }, _ => Array.Empty<int>(),
            new[] { onlyDeleted }, 25f);
        Check("HeightEditPlanner no editable objects -> empty plan + status",
            skipped.Changes.Count == 0
            && skipped.Status == "no editable objects in selection"
            && onlyDeleted.Z == 10f,
            $"changes={skipped.Changes.Count} status={skipped.Status}");
    }

    // Golden checks for P4: the save picker choice and the pure player-position
    // calculation/status text, recorded against MainForm.ShowCharacterPosition.
    private static void CharacterPositionExtractionChecks()
    {
        Console.WriteLine("Character position services (pure semantics):");
        SaveCandidateSelectorChecks();
        CharacterPositionResolverChecks();
    }

    private static void PlayerStartupPlannerChecks()
    {
        var pos = (X: 100f, Y: 200f, Z: 300f, MapArchetype: "amethyst_x2_y2");

        var noSave = PlayerStartupPlanner.Decide(null, "last.umap", pos, "best.umap");
        Check("PlayerStartupPlanner no last save -> keep session map, no load",
            noSave.SavePath == null && noSave.TilePath == "last.umap" && !noSave.ShouldLoadTile
            && noSave.Reason == "no last player save; keep session map",
            $"save={noSave.SavePath} tile={noSave.TilePath} load={noSave.ShouldLoadTile} reason={noSave.Reason}");

        var normal = PlayerStartupPlanner.Decide("C:\\saves\\A.sav", "last.umap", pos, "best.umap");
        Check("PlayerStartupPlanner save+pos+bestMap -> load player tile",
            normal.SavePath == "C:\\saves\\A.sav" && normal.TilePath == "best.umap" && normal.ShouldLoadTile
            && normal.Reason == "player tile from last save",
            $"save={normal.SavePath} tile={normal.TilePath} load={normal.ShouldLoadTile} reason={normal.Reason}");

        var same = PlayerStartupPlanner.Decide("C:\\saves\\A.sav", "best.umap", pos, "BEST.UMAP");
        Check("PlayerStartupPlanner bestMap == lastMapPath -> no load but tile selected",
            same.TilePath == "BEST.UMAP" && !same.ShouldLoadTile
            && same.Reason == "player tile already session map",
            $"tile={same.TilePath} load={same.ShouldLoadTile} reason={same.Reason}");

        var noBreadcrumb = PlayerStartupPlanner.Decide("C:\\saves\\A.sav", "last.umap", null, "best.umap");
        Check("PlayerStartupPlanner no breadcrumb -> keep session map",
            noBreadcrumb.TilePath == "last.umap" && !noBreadcrumb.ShouldLoadTile
            && noBreadcrumb.Reason == "no breadcrumb; keep session map",
            $"tile={noBreadcrumb.TilePath} load={noBreadcrumb.ShouldLoadTile} reason={noBreadcrumb.Reason}");

        var noMatch = PlayerStartupPlanner.Decide("C:\\saves\\A.sav", "last.umap", pos, null);
        Check("PlayerStartupPlanner no matching tile -> keep session map",
            noMatch.TilePath == "last.umap" && !noMatch.ShouldLoadTile
            && noMatch.Reason == "no matching tile; keep session map",
            $"tile={noMatch.TilePath} load={noMatch.ShouldLoadTile} reason={noMatch.Reason}");

        var passThrough = PlayerStartupPlanner.Decide("  C:\\saves\\A.sav  ", "last.umap", pos, "best.umap");
        Check("PlayerStartupPlanner SavePath always passed through",
            passThrough.SavePath == "  C:\\saves\\A.sav  ",
            $"save={passThrough.SavePath}");

        var a = PlayerStartupPlanner.Decide("C:\\saves\\A.sav", "last.umap", pos, "best.umap");
        var b = PlayerStartupPlanner.Decide("C:\\saves\\A.sav", "last.umap", pos, "best.umap");
        Check("PlayerStartupPlanner deterministic",
            a == b,
            $"a={a} b={b}");

        bool threw = false;
        try
        {
            PlayerStartupPlanner.Decide(null, null, null, null);
            PlayerStartupPlanner.Decide("", "", null, "");
            PlayerStartupPlanner.Decide("   ", null, pos, "   ");
        }
        catch { threw = true; }
        Check("PlayerStartupPlanner defensive null/empty -> no exception",
            !threw,
            $"threw={threw}");
    }

    private static void SaveCandidateSelectorChecks()
    {
        var first = (Path: Path.Combine(Path.GetTempPath(), "one.sav"), Directory: Path.GetTempPath());
        var second = (Path: Path.Combine(Path.GetTempPath(), "two.sav"), Directory: Path.GetTempPath());

        var dialogCalls = 0;
        var none = SaveCandidateSelector.Choose(Array.Empty<(string, string?)>(), () => { dialogCalls++; return null; });
        Check("SaveCandidateSelector 0 saves -> picker still called, no path/status",
            none.Path is null && none.Status is null && dialogCalls == 1,
            $"path={none.Path} status={none.Status} calls={dialogCalls}");

        dialogCalls = 0;
        var one = SaveCandidateSelector.Choose(new[] { first }, () => { dialogCalls++; return second.Path; });
        Check("SaveCandidateSelector 1 save -> direct path, picker not called",
            one.Path == first.Path && one.Status is null && dialogCalls == 0,
            $"path={one.Path} status={one.Status} calls={dialogCalls}");

        dialogCalls = 0;
        var many = SaveCandidateSelector.Choose(new[] { first, second }, () => { dialogCalls++; return second.Path; });
        Check("SaveCandidateSelector n saves -> picked path from dialog delegate",
            many.Path == second.Path && many.Status is null && dialogCalls == 1,
            $"path={many.Path} calls={dialogCalls}");

        var cancelled = SaveCandidateSelector.Choose(new[] { first, second }, () => null);
        Check("SaveCandidateSelector cancel -> no path, no status (caller just returns)",
            cancelled.Path is null && cancelled.Status is null,
            $"path={cancelled.Path} status={cancelled.Status}");
    }

    private static void CharacterPositionResolverChecks()
    {
        // The original interpolates with the current culture's 0.# format.
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            var alpha = Path.Combine(Path.GetTempPath(), "Alpha.sav");
            var noCal = CharacterPositionResolver.Resolve(
                (1234f, -500f, 2500f, "Foot"), alpha, null,
                "/maps/a.umap", "/MAPS/A.UMAP");
            Check("CharacterPositionResolver calibration null -> zero shift, calibration note, case-insensitive map match",
                noCal.WorldX == 1234f && noCal.WorldY == -500f && noCal.WorldZ == 2500f
                && !noCal.HasCalibration
                && noCal.Status == "Character: save(12.3, -5, 25) m, world(12.3, -5, 25) m, map=Foot, save=Alpha.sav (keine Kalibrierung — evtl. versetzt; wie bei Fahrzeug-Injektion kalibrieren)",
                noCal.Status);

            var positive = CharacterPositionResolver.Resolve(
                (1000f, 2000f, 3000f, "Zombie"), Path.Combine(Path.GetTempPath(), "Bravo.sav"),
                (100d, 200d, -300d), "/maps/b.umap", "/maps/b.umap");
            Check("CharacterPositionResolver positive shift -> world = save - shift",
                positive.WorldX == 900f && positive.WorldY == 1800f && positive.WorldZ == 3300f
                && positive.HasCalibration
                && positive.Status == "Character: save(10, 20, 30) m, world(9, 18, 33) m, map=Zombie, save=Bravo.sav",
                positive.Status);

            var negative = CharacterPositionResolver.Resolve(
                (1000f, 2000f, 3000f, "Zombie"), Path.Combine(Path.GetTempPath(), "Charlie.sav"),
                (-100d, -250d, 150d), "/maps/b.umap", "/maps/b.umap");
            Check("CharacterPositionResolver negative shift -> world = save - (-shift)",
                negative.WorldX == 1100f && negative.WorldY == 2250f && negative.WorldZ == 2850f
                && negative.Status == "Character: save(10, 20, 30) m, world(11, 22.5, 28.5) m, map=Zombie, save=Charlie.sav",
                negative.Status);

            var ambiguous = CharacterPositionResolver.Resolve(
                (0f, 0f, 0f, "Unknown"), Path.Combine(Path.GetTempPath(), "Delta.sav"),
                (0d, 0d, 0d), null, null);
            Check("CharacterPositionResolver bestMap null -> ambiguous-map hint, no calibration note",
                ambiguous.BestMap is null
                && ambiguous.Status == "Character: save(0, 0, 0) m, world(0, 0, 0) m, map=Unknown, save=Delta.sav (passende Karte nicht eindeutig gefunden)",
                ambiguous.Status);

            var otherMap = CharacterPositionResolver.Resolve(
                (500f, 500f, 500f, "Survivor"), Path.Combine(Path.GetTempPath(), "Echo.sav"),
                (50d, 50d, 50d), "/maps/old.umap", "/maps/new.umap");
            Check("CharacterPositionResolver bestMap != current map -> no hint (caller auto-loads it)",
                otherMap.BestMap == "/maps/new.umap"
                && otherMap.Status == "Character: save(5, 5, 5) m, world(4.5, 4.5, 4.5) m, map=Survivor, save=Echo.sav",
                otherMap.Status);

            var formats = CharacterPositionResolver.Resolve(
                (1234f, -1234f, 999f, "Vehicle_C"), Path.Combine(Path.GetTempPath(), "Foxtrot.sav"),
                (34d, 0d, 0d), "/maps/x.umap", "/maps/x.umap");
            Check("CharacterPositionResolver 0.# formats + filename + archetype",
                formats.WorldX == 1200f
                && formats.Status == "Character: save(12.3, -12.3, 10) m, world(12, -12.3, 10) m, map=Vehicle_C, save=Foxtrot.sav",
                formats.Status);
        }
        finally { CultureInfo.CurrentCulture = culture; }
    }

    // Golden checks for P5a: the two pure slices of MainForm.ExportModPakAsync. The dialog
    // itself is WinForms, so its spec and the status string are pinned at the service seam.
    private static void ExportExtractionChecks()
    {
        Console.WriteLine("Export extraction services (pure semantics):");
        ExportSaveSpecChecks();
        ExportStatusBuilderChecks();
    }

    private static void ExportSaveSpecChecks()
    {
        var chunkPath = "/maps/faustite/faustite/faustite_x2_y3.umap";
        var chunk = ExportSaveSpecBuilder.Build(chunkPath);
        Check("ExportSaveSpecBuilder.Build chunk path -> exact pakchunk filename + dialog strings",
            chunk.FileName == "pakchunk004600-WindowsNoEditor_P.pak"
            && chunk.FileName == MapChunk.GetChunkPakFileName(chunkPath)
            && chunk.Title == "Save mod pak"
            && chunk.Filter == "PAK archive (*.pak)|*.pak"
            && chunk.IsChunkPatch,
            $"file={chunk.FileName} title={chunk.Title} filter={chunk.Filter} chunk={chunk.IsChunkPatch}");

        var normal = ExportSaveSpecBuilder.Build(@"D:\mods\my_map.umap");
        Check("ExportSaveSpecBuilder.Build non-chunk path -> mod_<name>_P.pak, IsChunkPatch false",
            normal.FileName == "mod_my_map_P.pak"
            && !normal.IsChunkPatch
            && normal.Title == "Save mod pak"
            && normal.Filter == "PAK archive (*.pak)|*.pak",
            $"file={normal.FileName} chunk={normal.IsChunkPatch}");
    }

    private static void ExportStatusBuilderChecks()
    {
        var plain = ExportStatusBuilder.Build(new ExportStatusInput("out_P.pak", 3, 1, null, null, null, 0));
        Check("ExportStatusBuilder.Build without tgc/sites -> exported n/m + filename",
            plain == "exported 2/3 object(s) -> out_P.pak", plain);

        var tgcOnly = ExportStatusBuilder.Build(new ExportStatusInput("out_P.pak", 5, 0, "tgc_P.pak", null, 4, 0));
        Check("ExportStatusBuilder.Build tgc without cooked -> JSON+cooked, CookedMissing unused",
            tgcOnly == "exported 5/5 object(s) -> out_P.pak + tag database (JSON+cooked) -> tgc_P.pak",
            tgcOnly);

        var cooked = ExportStatusBuilder.Build(new ExportStatusInput("out_P.pak", 5, 0, "tgc_P.pak", 3, 2, 0));
        Check("ExportStatusBuilder.Build tgc + cooked -> position(s), CookedMissing unused",
            cooked == "exported 5/5 object(s) -> out_P.pak + tag database (JSON+cooked, 3 position(s)) -> tgc_P.pak",
            cooked);

        var sites = ExportStatusBuilder.Build(new ExportStatusInput("out_P.pak", 5, 0, null, null, null, 2));
        Check("ExportStatusBuilder.Build sites only -> auto multi-map suffix",
            sites == "exported 5/5 object(s) -> out_P.pak + 2 site map(s) (auto multi-map)", sites);

        var all = ExportStatusBuilder.Build(new ExportStatusInput("out_P.pak", 1234, 5, "tgc_P.pak", 3, 2, 2));
        Check("ExportStatusBuilder.Build combination + N0 format on edited count",
            all == $"exported 1229/{1234:N0} object(s) -> out_P.pak" +
                   " + tag database (JSON+cooked, 3 position(s)) -> tgc_P.pak" +
                   " + 2 site map(s) (auto multi-map)", all);
    }

    private static async Task ExportOrchestratorChecks()
    {
        Console.WriteLine("ExportOrchestrator (P7 export flow golden):");

        static (byte[] Data, MapObject Obj) Patchable(string name = "A")
        {
            var data = new byte[40];
            BitConverter.GetBytes(1f).CopyTo(data, 4);
            BitConverter.GetBytes(2f).CopyTo(data, 8);
            BitConverter.GetBytes(3f).CopyTo(data, 12);
            var obj = new MapObject
            {
                Name = name, HasTransform = true,
                OrigX = 1f, OrigY = 2f, OrigZ = 3f,
                ComponentSerialOffset = 4, ComponentSerialSize = 12,
                X = 10f, Y = 20f, Z = 30f, Edited = true,
            };
            return (data, obj);
        }

        static ExportUiPorts Ports(List<string> trace, bool confirmFailures = false, string? savePath = "out_P.pak")
            => new ExportUiPorts(
                ShowInfo: (msg, title) => trace.Add($"info:{title}:{msg}"),
                ShowError: (msg, title) => trace.Add($"error:{title}:{msg}"),
                ConfirmPatchFailures: (msg, title) => { trace.Add($"confirm:{title}:{msg}"); return confirmFailures; },
                PickSavePath: spec => { trace.Add($"pick:{spec.FileName}:{spec.IsChunkPatch}"); return savePath; },
                SetStatus: msg => trace.Add($"status:{msg}"),
                SetExportBaseline: () => trace.Add("baseline"),
                ShowSummary: (msg, title, warn) => trace.Add($"summary:{title}:{warn}:{msg}"));

        // 1. No map
        {
            var trace = new List<string>();
            var req = new ExportRequest(null, null, Array.Empty<MapObject>(), null,
                _ => Array.Empty<byte>(), _ => new PakExportPath("", ""),
                () => null, _ => Task.FromResult<IReadOnlyList<(string, byte[])>>(Array.Empty<(string, byte[])>()),
                _ => null, (_, _, _) => { }, (_, _, _) => { });
            var outcome = await ExportOrchestrator.RunAsync(req, Ports(trace));
            Check("ExportOrchestrator no map -> NoMap + exact info, no I/O",
                outcome.Kind == ExportOutcomeKind.NoMap
                && trace.Count == 1 && trace[0] == "info:Export:Load a map first.",
                string.Join(" | ", trace));
        }

        // 2. No edits
        {
            var trace = new List<string>();
            var obj = new MapObject { Name = "A" }; // not edited
            var req = new ExportRequest("m.umap", null, new[] { obj }, null,
                _ => { trace.Add("read"); return Array.Empty<byte>(); }, _ => new PakExportPath("", ""),
                () => null, _ => Task.FromResult<IReadOnlyList<(string, byte[])>>(Array.Empty<(string, byte[])>()),
                _ => null, (_, _, _) => { }, (_, _, _) => { });
            var outcome = await ExportOrchestrator.RunAsync(req, Ports(trace));
            Check("ExportOrchestrator no edits -> NoEdits + exact info, no read",
                outcome.Kind == ExportOutcomeKind.NoEdits
                && trace.Count == 1
                && trace[0] == "info:Export:No objects were moved, rotated, scaled, or deleted. Enable editing, modify an object, then export.",
                string.Join(" | ", trace));
        }

        // 3. Read fails
        {
            var trace = new List<string>();
            var (_, obj) = Patchable();
            var req = new ExportRequest("m.umap", null, new[] { obj }, null,
                _ => throw new IOException("disk"), _ => new PakExportPath("", ""),
                () => null, _ => Task.FromResult<IReadOnlyList<(string, byte[])>>(Array.Empty<(string, byte[])>()),
                _ => null, (_, _, _) => { }, (_, _, _) => { });
            var outcome = await ExportOrchestrator.RunAsync(req, Ports(trace));
            Check("ExportOrchestrator read throws -> ReadFailed + exact error",
                outcome.Kind == ExportOutcomeKind.ReadFailed
                && trace.Count == 1 && trace[0] == "error:Export:Failed to read map bytes:\ndisk",
                string.Join(" | ", trace));
        }

        // 4. P02 failures rejected
        {
            var trace = new List<string>();
            var bad = new MapObject { Name = "Bad", Edited = true }; // no transform -> ApplyEdits failure
            var req = new ExportRequest("m.umap", null, new[] { bad }, null,
                _ => new byte[16], _ => new PakExportPath("", ""),
                () => null, _ => Task.FromResult<IReadOnlyList<(string, byte[])>>(Array.Empty<(string, byte[])>()),
                _ => null, (_, _, _) => trace.Add("write"), (_, _, _) => trace.Add("writeTgc"));
            var outcome = await ExportOrchestrator.RunAsync(req, Ports(trace, confirmFailures: false));
            var hasConfirm = trace.Any(t => t.StartsWith("confirm:Export – Patch-Fehler:", StringComparison.Ordinal));
            Check("ExportOrchestrator P02 No -> FailuresRejected, no save/write/baseline",
                outcome.Kind == ExportOutcomeKind.FailuresRejected
                && hasConfirm
                && !trace.Any(t => t.StartsWith("pick:", StringComparison.Ordinal))
                && !trace.Contains("write") && !trace.Contains("writeTgc") && !trace.Contains("baseline"),
                string.Join(" | ", trace));
        }

        // 5. P02 failures accepted continues
        {
            var trace = new List<string>();
            var bad = new MapObject { Name = "Bad", Edited = true };
            var req = new ExportRequest("/maps/faustite/f/faustite_x2_y3.umap", null, new[] { bad }, null,
                _ => new byte[16], _ => new PakExportPath("../../../StateOfDecay2/Content/", "Maps/Faustite/F/Faustite_X2_Y3.umap"),
                () => null, _ => Task.FromResult<IReadOnlyList<(string, byte[])>>(Array.Empty<(string, byte[])>()),
                _ => null, (path, _, _) => trace.Add($"write:{Path.GetFileName(path)}"), (_, _, _) => trace.Add("writeTgc"));
            var outcome = await ExportOrchestrator.RunAsync(req, Ports(trace, confirmFailures: true, savePath: "C:\\mods\\out_P.pak"));
            Check("ExportOrchestrator P02 Yes -> failure status set, export continues to success",
                outcome.Kind == ExportOutcomeKind.Success
                && trace.Any(t => t.Contains("export: 1 object(s) unpatched — proceeding by user request", StringComparison.Ordinal))
                && trace.Contains("baseline")
                && trace.Any(t => t.StartsWith("summary:Export complete (with warnings):True:", StringComparison.Ordinal)),
                string.Join(" | ", trace));
        }

        // 6. Path resolve fails
        {
            var trace = new List<string>();
            var (data, obj) = Patchable();
            var req = new ExportRequest("m.umap", null, new[] { obj }, null,
                _ => data, _ => throw new InvalidOperationException("no pak"),
                () => null, _ => Task.FromResult<IReadOnlyList<(string, byte[])>>(Array.Empty<(string, byte[])>()),
                _ => null, (_, _, _) => { }, (_, _, _) => { });
            var outcome = await ExportOrchestrator.RunAsync(req, Ports(trace));
            Check("ExportOrchestrator resolve throws -> PathFailed + exact error, no pick",
                outcome.Kind == ExportOutcomeKind.PathFailed
                && trace.Count == 1
                && trace[0] == "error:Export:Failed to resolve pak mount point:\nno pak",
                string.Join(" | ", trace));
        }

        // 7. Save cancelled
        {
            var trace = new List<string>();
            var (data, obj) = Patchable();
            var req = new ExportRequest("m.umap", null, new[] { obj }, null,
                _ => data, _ => new PakExportPath("../../../x/", "m.umap"),
                () => null, _ => Task.FromResult<IReadOnlyList<(string, byte[])>>(Array.Empty<(string, byte[])>()),
                _ => null, (_, _, _) => trace.Add("write"), (_, _, _) => trace.Add("writeTgc"));
            var outcome = await ExportOrchestrator.RunAsync(req, Ports(trace, savePath: null));
            Check("ExportOrchestrator save cancelled -> SaveCancelled, no write/baseline/summary",
                outcome.Kind == ExportOutcomeKind.SaveCancelled
                && trace.Any(t => t.StartsWith("pick:", StringComparison.Ordinal))
                && !trace.Contains("write") && !trace.Contains("writeTgc") && !trace.Contains("baseline")
                && !trace.Any(t => t.StartsWith("summary:", StringComparison.Ordinal)),
                string.Join(" | ", trace));
        }

        // 8. Success without TGC
        {
            var trace = new List<string>();
            var (data, obj) = Patchable();
            IReadOnlyList<PakWriter.Entry>? written = null;
            var req = new ExportRequest("/maps/faustite/f/faustite_x2_y3.umap", null, new[] { obj }, null,
                _ => data, _ => new PakExportPath("../../../StateOfDecay2/Content/", "Maps/Faustite/F/Faustite_X2_Y3.umap"),
                () => null, _ => Task.FromResult<IReadOnlyList<(string, byte[])>>(Array.Empty<(string, byte[])>()),
                _ => null,
                (path, mount, entries) => { trace.Add($"write:{Path.GetFileName(path)}:{mount}"); written = entries.ToList(); },
                (_, _, _) => trace.Add("writeTgc"));
            var outcome = await ExportOrchestrator.RunAsync(req, Ports(trace, savePath: "C:\\mods\\out_P.pak"));
            Check("ExportOrchestrator success no TGC -> write, baseline, status, summary in order",
                outcome.Kind == ExportOutcomeKind.Success
                && written != null && written.Count == 1 && written[0].Path == "Maps/Faustite/F/Faustite_X2_Y3.umap"
                && trace.IndexOf("write:out_P.pak:../../../StateOfDecay2/Content/") >= 0
                && trace.IndexOf("baseline") > trace.IndexOf("write:out_P.pak:../../../StateOfDecay2/Content/")
                && trace.Any(t => t.StartsWith("status:exported 1/1 object(s) -> C:\\mods\\out_P.pak", StringComparison.Ordinal))
                && trace.Any(t => t.StartsWith("summary:Export complete:False:", StringComparison.Ordinal))
                && !trace.Contains("writeTgc"),
                string.Join(" | ", trace));
        }

        // 9. Success with TGC + cooked
        {
            var trace = new List<string>();
            var (data, obj) = Patchable();
            var markers = new List<TgcPatcher.MarkerMove> { new(1, 2, 3, 4, 5, 6) };
            var shifts = new List<TgcPatcher.PositionShift> { new(1, 2, 3, 4, 5, 6) };
            var req = new ExportRequest("m.umap", null, new[] { obj }, null,
                _ => data, _ => new PakExportPath("../../../x/", "m.umap"),
                () => ("tgc.json", new byte[] { 1 }, markers, shifts),
                ms => { trace.Add($"sites:{ms.Count}"); return Task.FromResult<IReadOnlyList<(string, byte[])>>(Array.Empty<(string, byte[])>()); },
                sh => { trace.Add($"cooked:{sh.Count}"); return ("cooked.uasset", new byte[] { 2 }, 3, 1); },
                (_, _, _) => trace.Add("write"),
                (dir, entries, mount) => trace.Add($"writeTgc:{entries.Count}:{mount}:{Path.GetFileName(dir)}"));
            var outcome = await ExportOrchestrator.RunAsync(req, Ports(trace, savePath: "C:\\mods\\out_P.pak"));
            Check("ExportOrchestrator success with TGC+cooked -> sites get markers, cooked gets shifts, tgc pak written",
                outcome.Kind == ExportOutcomeKind.Success
                && trace.Contains("sites:1") && trace.Contains("cooked:1")
                && trace.Contains("writeTgc:2:../../../x/:mods")
                && trace.Any(t => t.Contains("tag database (JSON+cooked, 3 position(s))", StringComparison.Ordinal))
                && trace.Contains("baseline"),
                string.Join(" | ", trace));
        }

        // 10. Write throws
        {
            var trace = new List<string>();
            var (data, obj) = Patchable();
            var req = new ExportRequest("m.umap", null, new[] { obj }, null,
                _ => data, _ => new PakExportPath("../../../x/", "m.umap"),
                () => null, _ => Task.FromResult<IReadOnlyList<(string, byte[])>>(Array.Empty<(string, byte[])>()),
                _ => null,
                (_, _, _) => throw new IOException("disk full"),
                (_, _, _) => trace.Add("writeTgc"));
            var outcome = await ExportOrchestrator.RunAsync(req, Ports(trace, savePath: "C:\\mods\\out_P.pak"));
            Check("ExportOrchestrator write throws -> WriteFailed + exact error, no baseline/summary",
                outcome.Kind == ExportOutcomeKind.WriteFailed
                && trace.Any(t => t == "error:Export:Failed to write pak:\ndisk full")
                && !trace.Contains("baseline")
                && !trace.Any(t => t.StartsWith("summary:", StringComparison.Ordinal)),
                string.Join(" | ", trace));
        }
    }

    private static void ExportPakHistoryReaderChecks()
    {
        Console.WriteLine("ExportPakHistoryReader (pure semantics):");

        // null / missing / invalid
        {
            var h = ExportPakHistoryReader.Read(null);
            Check("ExportPakHistoryReader null path -> empty history",
                h.DeletedNames.Count == 0 && h.MovedNames.Count == 0, $"del={h.DeletedNames.Count} moved={h.MovedNames.Count}");
        }
        {
            var dir = Path.Combine(Path.GetTempPath(), "sod2-hist-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var missing = Path.Combine(dir, "nope.pak");
                var h = ExportPakHistoryReader.Read(missing);
                Check("ExportPakHistoryReader missing pak -> empty history",
                    h.DeletedNames.Count == 0 && h.MovedNames.Count == 0, $"del={h.DeletedNames.Count} moved={h.MovedNames.Count}");

                var garbage = Path.Combine(dir, "garbage.pak");
                File.WriteAllText(garbage, "not a pak");
                var hg = ExportPakHistoryReader.Read(garbage);
                Check("ExportPakHistoryReader invalid pak -> empty history",
                    hg.DeletedNames.Count == 0 && hg.MovedNames.Count == 0, $"del={hg.DeletedNames.Count} moved={hg.MovedNames.Count}");
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }

        // recognition via synthetic umap + pak
        {
            var dir = Path.Combine(Path.GetTempPath(), "sod2-hist-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var umapPath = Path.Combine(dir, "test.umap");
                UmapGen.GenMap(umapPath);
                var original = File.ReadAllBytes(umapPath);

                // deleted variant: Marker_00 Z -> -5000000
                var deletedBytes = (byte[])original.Clone();
                PatchHistoryFloats(deletedBytes,
                    new[] { -9000f, -9000f, 0f }, new[] { -9000f, -9000f, UmapPatcher.DeleteFarAwayCm });
                var deletedPak = Path.Combine(dir, "deleted_P.pak");
                PakWriter.Write(deletedPak, "../../../StateOfDecay2/Content/",
                    new[] { new PakWriter.Entry { Path = "maps/test/test.umap", Data = deletedBytes } });
                var hd = ExportPakHistoryReader.Read(deletedPak);
                Check("ExportPakHistoryReader detects deleted object",
                    hd.DeletedNames.Contains("Marker_00"), $"deleted=[{string.Join(",", hd.DeletedNames)}]");

                // ParseMap must mark deleted objects (Z=-5000000) with Deleted=true so they
                // stay hidden in the app after a restart instead of reappearing.
                {
                    var td2 = Path.Combine(Path.GetTempPath(), "sod2-char-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(td2);
                    try
                    {
                        var versions = new CUE4Parse.UE4.Versions.VersionContainer(CUE4Parse.UE4.Versions.EGame.GAME_StateOfDecay2);
                        var prov = new CUE4Parse.FileProvider.DefaultFileProvider(td2, SearchOption.AllDirectories, versions, StringComparer.OrdinalIgnoreCase);
                        prov.Initialize();
                        prov.RegisterVfs(deletedPak);
                        prov.Mount();
                        var key = prov.Files.Keys.FirstOrDefault(k => k.EndsWith("test.umap", StringComparison.OrdinalIgnoreCase)) ?? "maps/test/test.umap";
var mdl = MapLoader.ParseMap(prov, key);
                        var marker = mdl.Objects.FirstOrDefault(o => string.Equals(o.Name, "Marker_00", StringComparison.Ordinal));
                        Check("ParseMap sets Deleted=true for Z=-5000000 objects",
                            marker != null && marker.Deleted && marker.HasTransform
                                && MathF.Abs(marker.Z - UmapPatcher.DeleteFarAwayCm) < 1f,
                            $"marker={(marker == null ? "<null>" : marker.Name + " deleted=" + marker.Deleted + " Z=" + marker.Z)}");
                    }
                    finally { try { Directory.Delete(td2, true); } catch { } }
                }

                // base pak with original positions (same dir) for moved detection
                var basePak = Path.Combine(dir, "base.pak");
                PakWriter.Write(basePak, "../../../StateOfDecay2/Content/",
                    new[] { new PakWriter.Entry { Path = "maps/test/test.umap", Data = original } });

                // moved variant: Marker_00 X -> -8000
                var movedBytes = (byte[])original.Clone();
                PatchHistoryFloats(movedBytes,
                    new[] { -9000f, -9000f, 0f }, new[] { -8000f, -9000f, 0f });
                var movedPak = Path.Combine(dir, "moved_P.pak");
                PakWriter.Write(movedPak, "../../../StateOfDecay2/Content/",
                    new[] { new PakWriter.Entry { Path = "maps/test/test.umap", Data = movedBytes } });
                var hm = ExportPakHistoryReader.Read(movedPak);
                Check("ExportPakHistoryReader detects moved object",
                    hm.MovedNames.Contains("Marker_00"), $"moved=[{string.Join(",", hm.MovedNames)}]");

                // unchanged variant: no history
                var cleanPak = Path.Combine(dir, "clean_P.pak");
                PakWriter.Write(cleanPak, "../../../StateOfDecay2/Content/",
                    new[] { new PakWriter.Entry { Path = "maps/test/test.umap", Data = original } });
                var hc = ExportPakHistoryReader.Read(cleanPak);
                Check("ExportPakHistoryReader unchanged pak -> empty history",
                    hc.DeletedNames.Count == 0 && hc.MovedNames.Count == 0,
                    $"del={hc.DeletedNames.Count} moved={hc.MovedNames.Count}");
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }
    }

    private static void PatchHistoryFloats(byte[] data, float[] from, float[] to)
    {
        var pat = new byte[from.Length * 4];
        var rep = new byte[to.Length * 4];
        for (int i = 0; i < from.Length; i++)
            System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(pat.AsSpan(i * 4, 4), from[i]);
        for (int i = 0; i < to.Length; i++)
            System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(rep.AsSpan(i * 4, 4), to[i]);
        for (int p = 0; p + pat.Length <= data.Length; p++)
        {
            bool match = true;
            for (int k = 0; k < pat.Length; k++)
                if (data[p + k] != pat[k]) { match = false; break; }
            if (match)
            {
                Array.Copy(rep, 0, data, p, rep.Length);
                return;
            }
        }
    }

    private static void PakCacheStalenessChecks()
    {
        Console.WriteLine("Pak cache staleness (pure semantics):");

        // NeedsPakProviderReinit: no re-init when a pak is remembered (even if stale mtime)
        Check("NeedsPakProviderReinit loadedPak exists -> false (no re-init)",
            !MapLoader.NeedsPakProviderReinit(DateTime.UtcNow, DateTime.MinValue, true),
            "expected false");

        // NeedsPakProviderReinit: re-init only when no pak remembered AND disk newer
        var now = new DateTime(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);
        var older = now.AddMinutes(-5);
        Check("NeedsPakProviderReinit no loadedPak + newer disk -> true",
            MapLoader.NeedsPakProviderReinit(now, older, false),
            "expected true");
        Check("NeedsPakProviderReinit no loadedPak + equal mtime -> false",
            !MapLoader.NeedsPakProviderReinit(now, now, false),
            "expected false");
        Check("NeedsPakProviderReinit no loadedPak + older disk -> false",
            !MapLoader.NeedsPakProviderReinit(older, now, false),
            "expected false");

        // InvalidatePakCache must not reset to MinValue: after invalidation, stored == current
        // so NeedsPakProviderReinit stays false (no spurious full re-init of 892 paks).
        Check("InvalidatePakCache semantics: stored==current => not stale",
            !MapLoader.NeedsPakProviderReinit(now, now, false),
            "stored==current must not look stale");
    }

    private static void MapLoadCacheChecks()
    {
        Console.WriteLine("MapLoadCache (LRU session cache):");
        {
            var c = new MapLoadCache(2);
            Check("MapLoadCache capacity stored", c.Capacity == 2, $"cap={c.Capacity}");
            Check("MapLoadCache empty count", c.Count == 0, $"count={c.Count}");
        }
        {
            var c = new MapLoadCache(3);
            var m1 = new MapModel { Path = "a" };
            var m2 = new MapModel { Path = "b" };
            c.Put("a", m1);
            c.Put("b", m2);
            Check("MapLoadCache put/get hit", c.TryGet("a", out var got) && got == m1, "hit");
            Check("MapLoadCache miss", !c.TryGet("zzz", out _), "miss");
            Check("MapLoadCache count", c.Count == 2, $"count={c.Count}");
        }
        // LRU eviction
        {
            var c = new MapLoadCache(2);
            c.Put("a", new MapModel { Path = "a" });
            c.Put("b", new MapModel { Path = "b" });
            c.Put("c", new MapModel { Path = "c" });
            Check("MapLoadCache evicts oldest (a)", !c.Contains("a"), "a still present");
            Check("MapLoadCache keeps b", c.Contains("b"), "b missing");
            Check("MapLoadCache keeps c", c.Contains("c"), "c missing");
            Check("MapLoadCache count after eviction", c.Count == 2, $"count={c.Count}");
        }
        // Touch on get updates recency
        {
            var c = new MapLoadCache(2);
            c.Put("a", new MapModel { Path = "a" });
            c.Put("b", new MapModel { Path = "b" });
            c.TryGet("a", out _); // touch a
            c.Put("c", new MapModel { Path = "c" });
            Check("MapLoadCache touched entry survives", c.Contains("a"), "a evicted");
            Check("MapLoadCache untouched entry evicted", !c.Contains("b"), "b still present");
        }
        // case-insensitive keys
        {
            var c = new MapLoadCache(4);
            var m = new MapModel { Path = "X" };
            c.Put("Foo", m);
            Check("MapLoadCache case-insensitive get", c.TryGet("foo", out var g) && g == m, "miss");
        }
        // Clear / Remove
        {
            var c = new MapLoadCache(4);
            c.Put("a", new MapModel { Path = "a" });
            c.Remove("a");
            Check("MapLoadCache remove", !c.Contains("a"), "still present");
            c.Put("b", new MapModel { Path = "b" });
            c.Clear();
            Check("MapLoadCache clear", c.Count == 0, $"count={c.Count}");
        }
        // capacity floor
        {
            var c = new MapLoadCache(8);
            for (int i = 0; i < 12; i++) c.Put($"k{i}", new MapModel { Path = $"k{i}" });
            Check("MapLoadCache max 8 enforced", c.Count == 8, $"count={c.Count}");
        }
    }

    // P6 golden: the MainForm.LoadMapPathAsync state machine is pinned at the service seam.
    // TaskCompletionSource keeps overlapping loads deterministic — no timers, no real I/O.
    private sealed class MapLoadProbe
    {
        public MapLoadCoordinator Coordinator { get; } = new();
        public List<string> Statuses { get; } = new();
        public List<MapModel> Published { get; } = new();
        public List<bool> Controls { get; } = new();
        public List<(string Path, CancellationToken Token)> Loads { get; } = new();
        public Func<bool> IsDisposed { get; set; } = () => false;
        public Func<string, CancellationToken, Task<MapModel>> Load { get; set; }
            = (_, _) => throw new InvalidOperationException("load not configured");

        public Task<MapLoadOutcome> Run(string path)
            => Coordinator.RunAsync(path, Load, () => IsDisposed(), Statuses.Add, Published.Add, Controls.Add);
    }

    private static TaskCompletionSource<MapModel> NewMapTcs()
        => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static async Task MapLoadExtractionChecks()
    {
        Console.WriteLine("MapLoadCoordinator (P6 concurrency golden):");

        // 1. Erfolg: Model publiziert, Status exakt, Controls false -> true.
        var ok = new MapLoadProbe();
        var okTcs = NewMapTcs();
        ok.Load = (p, ct) => { ok.Loads.Add((p, ct)); return okTcs.Task; };
        var okModel = new MapModel { Path = "a.umap" };
        var okRun = ok.Run("/maps/a.umap");
        await Task.Yield();
        okTcs.SetResult(okModel);
        var okOutcome = await okRun;
        Check("MapLoadCoordinator success -> Published, no Cancelled/Failed/Error",
            okOutcome is { Published: true, Cancelled: false, Failed: false, Error: null }, okOutcome.ToString());
        Check("MapLoadCoordinator success -> exact parsing status",
            ok.Statuses.SequenceEqual(new[] { "parsing a.umap ..." }), string.Join(" | ", ok.Statuses));
        Check("MapLoadCoordinator success -> controls false then true",
            ok.Controls.SequenceEqual(new[] { false, true }), string.Join(",", ok.Controls));
        Check("MapLoadCoordinator success -> load receives path + cancellable token",
            ok.Loads.Count == 1 && ok.Loads[0].Path == "/maps/a.umap" && ok.Loads[0].Token.CanBeCanceled,
            ok.Loads.Count == 1 ? ok.Loads[0].Path : $"calls={ok.Loads.Count}");
        Check("MapLoadCoordinator success -> load CTS disposed in finally",
            Throws<ObjectDisposedException>(() => { _ = ok.Loads[0].Token.WaitHandle; }));
        var okAgain = await ok.Run("/maps/next.umap");
        Check("MapLoadCoordinator reusable after completed run (no disposed-CTS Cancel)",
            okAgain.Published && ReferenceEquals(ok.Published[^1], okModel), okAgain.ToString());

        // 2. Stale: älteres Result kommt nach neuerem -> nur das neueste zählt.
        var stale = new MapLoadProbe();
        var oldTcs = NewMapTcs();
        var newTcs = NewMapTcs();
        CancellationToken staleFirstToken = default;
        stale.Load = (p, ct) =>
        {
            if (p.EndsWith("old.umap", StringComparison.Ordinal)) staleFirstToken = ct;
            return p.EndsWith("old.umap", StringComparison.Ordinal) ? oldTcs.Task : newTcs.Task;
        };
        var oldRun = stale.Run("/maps/old.umap");
        await Task.Yield();
        var newRun = stale.Run("/maps/new.umap");
        await Task.Yield();
        var newModel = new MapModel { Path = "new.umap" };
        newTcs.SetResult(newModel);
        var newOutcome = await newRun;
        oldTcs.SetResult(new MapModel { Path = "old.umap" });
        var oldOutcome = await oldRun;
        Check("MapLoadCoordinator stale -> older discarded, newest published",
            newOutcome.Published && !oldOutcome.Published
            && stale.Published.Count == 1 && ReferenceEquals(stale.Published[0], newModel),
            $"old={oldOutcome} new={newOutcome} published={stale.Published.Count}");
        Check("MapLoadCoordinator stale -> successor cancelled the older token",
            oldOutcome.Cancelled && staleFirstToken.IsCancellationRequested
            && stale.Statuses.SequenceEqual(new[] { "parsing old.umap ...", "parsing new.umap ..." }),
            $"old={oldOutcome} statuses={string.Join(" | ", stale.Statuses)}");
        Check("MapLoadCoordinator stale -> older run emits no error status and no late enable",
            stale.Controls.SequenceEqual(new[] { false, false, true }), string.Join(",", stale.Controls));

        // 3. Cancel: zweiter Run bricht den ersten ab; OCE wird geschluckt.
        var cancel = new MapLoadProbe();
        var cancelTcs = NewMapTcs();
        CancellationToken firstToken = default;
        cancel.Load = (_, ct) => { firstToken = ct; return cancelTcs.Task; };
        var firstRun = cancel.Run("/maps/a.umap");
        await Task.Yield();
        var cancelModel = new MapModel { Path = "b.umap" };
        cancel.Load = (_, _) => Task.FromResult(cancelModel);
        var cancelSecondOutcome = await cancel.Run("/maps/b.umap");
        cancelTcs.SetCanceled();
        var cancelFirstOutcome = await firstRun;
        Check("MapLoadCoordinator cancel -> first swallowed OCE, no publish, no error status",
            cancelFirstOutcome.Cancelled && !cancelFirstOutcome.Published && !cancelFirstOutcome.Failed
            && cancelFirstOutcome.Error is null
            && cancel.Published.Count == 1 && ReferenceEquals(cancel.Published[0], cancelModel)
            && cancelSecondOutcome.Published
            && cancel.Statuses.SequenceEqual(new[] { "parsing a.umap ...", "parsing b.umap ..." }),
            $"first={cancelFirstOutcome} second={cancelSecondOutcome} statuses={string.Join(" | ", cancel.Statuses)}");
        Check("MapLoadCoordinator cancel -> token cancelled, no late control enable",
            firstToken.IsCancellationRequested && cancel.Controls.SequenceEqual(new[] { false, false, true }),
            string.Join(",", cancel.Controls));

        // 4. Exception: Fehler-Status exakt, aber nur für den aktuellen Lauf.
        var fail = new MapLoadProbe();
        fail.Load = (_, _) => Task.FromException<MapModel>(new InvalidOperationException("boom"));
        var failOutcome = await fail.Run("/maps/bad.umap");
        Check("MapLoadCoordinator exception -> Failed + exact error string",
            failOutcome is { Published: false, Cancelled: false, Failed: true, Error: "Karte konnte nicht geladen werden: boom" },
            failOutcome.ToString());
        Check("MapLoadCoordinator exception -> parsing + error status, controls restored",
            fail.Statuses.SequenceEqual(new[]
                { "parsing bad.umap ...", "Karte konnte nicht geladen werden: boom" })
            && fail.Controls.SequenceEqual(new[] { false, true }),
            string.Join(" | ", fail.Statuses) + " / " + string.Join(",", fail.Controls));

        var staleFail = new MapLoadProbe();
        var lateTcs = NewMapTcs();
        staleFail.Load = (p, _) => p.EndsWith("old.umap", StringComparison.Ordinal)
            ? lateTcs.Task
            : Task.FromResult(new MapModel { Path = "new.umap" });
        var lateRun = staleFail.Run("/maps/old.umap");
        await Task.Yield();
        var staleFailSecond = await staleFail.Run("/maps/new.umap");
        lateTcs.SetException(new InvalidOperationException("late boom"));
        var staleFailFirst = await lateRun;
        Check("MapLoadCoordinator stale exception -> no error status, no late enable",
            staleFailSecond.Published && !staleFailFirst.Published
            && staleFail.Statuses.SequenceEqual(new[] { "parsing old.umap ...", "parsing new.umap ..." })
            && staleFail.Controls.SequenceEqual(new[] { false, false, true }),
            string.Join(" | ", staleFail.Statuses) + " / " + string.Join(",", staleFail.Controls));

        // 5. Disposed: kein Publish und kein Fehler-Status, Controls werden trotzdem freigegeben.
        var disposed = new MapLoadProbe();
        var disposedTcs = NewMapTcs();
        disposed.Load = (_, _) => disposedTcs.Task;
        var disposedRun = disposed.Run("/maps/a.umap");
        await Task.Yield();
        disposed.IsDisposed = () => true;
        disposedTcs.SetResult(new MapModel { Path = "a.umap" });
        var disposedOutcome = await disposedRun;
        Check("MapLoadCoordinator disposed -> no publish, no error status",
            !disposedOutcome.Published && disposed.Published.Count == 0
            && disposed.Statuses.SequenceEqual(new[] { "parsing a.umap ..." }),
            $"{disposedOutcome} statuses={string.Join(" | ", disposed.Statuses)}");
        Check("MapLoadCoordinator disposed -> finally still re-enables controls",
            disposed.Controls.SequenceEqual(new[] { false, true }), string.Join(",", disposed.Controls));

        var disposedFail = new MapLoadProbe { IsDisposed = () => true };
        disposedFail.Load = (_, _) => Task.FromException<MapModel>(new InvalidOperationException("boom"));
        var disposedFailOutcome = await disposedFail.Run("/maps/bad.umap");
        Check("MapLoadCoordinator disposed on failure -> no error status",
            disposedFail.Statuses.SequenceEqual(new[] { "parsing bad.umap ..." })
            && disposedFail.Controls.SequenceEqual(new[] { false, true }),
            $"{disposedFailOutcome} statuses={string.Join(" | ", disposedFail.Statuses)}");
    }

    private static async Task RegionTileLoadCoordinatorChecks()
    {
        Console.WriteLine("RegionTileLoadCoordinator (multi-tile load golden):");

        // 1. Erfolg: 2 Pfade -> Published=true, Cancelled=false, 2 Results in Reihenfolge, Modelle korrekt.
        var ok = new RegionTileLoadCoordinator();
        var okTcs1 = NewMapTcs();
        var okTcs2 = NewMapTcs();
        var okLoads = new List<(string Path, CancellationToken Token)>();
        var okModel1 = new MapModel { Path = "a.umap" };
        var okModel2 = new MapModel { Path = "b.umap" };
        var okRun = ok.RunAsync(new[] { "/maps/a.umap", "/maps/b.umap" }, (p, ct) =>
        {
            okLoads.Add((p, ct));
            return p.EndsWith("a.umap", StringComparison.Ordinal) ? okTcs1.Task : okTcs2.Task;
        }, () => false);
        await Task.Yield();
        okTcs1.SetResult(okModel1);
        await Task.Yield();
        okTcs2.SetResult(okModel2);
        var okOutcome = await okRun;
        Check("RegionTileLoadCoordinator success -> Published, 2 results in order, models correct",
            okOutcome.Published && !okOutcome.Cancelled
            && okOutcome.Tiles.Count == 2
            && okOutcome.Tiles[0].TilePath == "/maps/a.umap" && ReferenceEquals(okOutcome.Tiles[0].Model, okModel1) && okOutcome.Tiles[0].Error == null
            && okOutcome.Tiles[1].TilePath == "/maps/b.umap" && ReferenceEquals(okOutcome.Tiles[1].Model, okModel2) && okOutcome.Tiles[1].Error == null,
            $"published={okOutcome.Published} cancelled={okOutcome.Cancelled} count={okOutcome.Tiles.Count}");

        // 2. Teilfehler: Pfad 2 wirft -> Result (path2, null, Message), Pfad 3 trotzdem geladen, Published=true.
        var partial = new RegionTileLoadCoordinator();
        var pTcs1 = NewMapTcs();
        var pTcs3 = NewMapTcs();
        var pModel1 = new MapModel { Path = "p1.umap" };
        var pModel3 = new MapModel { Path = "p3.umap" };
        var partialRun = partial.RunAsync(new[] { "/maps/p1.umap", "/maps/p2.umap", "/maps/p3.umap" }, (p, ct) =>
        {
            if (p.EndsWith("p1.umap", StringComparison.Ordinal)) return pTcs1.Task;
            if (p.EndsWith("p2.umap", StringComparison.Ordinal)) throw new InvalidOperationException("boom2");
            return pTcs3.Task;
        }, () => false);
        await Task.Yield();
        pTcs1.SetResult(pModel1);
        await Task.Yield();
        pTcs3.SetResult(pModel3);
        var partialOutcome = await partialRun;
        Check("RegionTileLoadCoordinator partial error -> path2 error, path3 still loaded, Published=true",
            partialOutcome.Published && !partialOutcome.Cancelled
            && partialOutcome.Tiles.Count == 3
            && ReferenceEquals(partialOutcome.Tiles[0].Model, pModel1) && partialOutcome.Tiles[0].Error == null
            && partialOutcome.Tiles[1].Model == null && partialOutcome.Tiles[1].Error == "boom2" && partialOutcome.Tiles[1].TilePath == "/maps/p2.umap"
            && ReferenceEquals(partialOutcome.Tiles[2].Model, pModel3) && partialOutcome.Tiles[2].Error == null,
            $"published={partialOutcome.Published} count={partialOutcome.Tiles.Count} err={partialOutcome.Tiles.ElementAtOrDefault(1)?.Error}");

        // 3. Cancel: zweiter Run cancellet ersten -> erster Cancelled=true, Published=false, leere Tiles; zweiter published.
        var cancel = new RegionTileLoadCoordinator();
        var cancelTcs = NewMapTcs();
        CancellationToken cancelFirstToken = default;
        var cancelRun1 = cancel.RunAsync(new[] { "/maps/old.umap" }, (p, ct) => { cancelFirstToken = ct; return cancelTcs.Task; }, () => false);
        await Task.Yield();
        var cancelModel2 = new MapModel { Path = "new.umap" };
        var cancelOutcome2 = await cancel.RunAsync(new[] { "/maps/new.umap" }, (_, _) => Task.FromResult(cancelModel2), () => false);
        cancelTcs.SetCanceled();
        var cancelOutcome1 = await cancelRun1;
        Check("RegionTileLoadCoordinator cancel -> first cancelled+empty, second published",
            cancelOutcome1.Cancelled && !cancelOutcome1.Published && cancelOutcome1.Tiles.Count == 0
            && cancelOutcome2.Published && !cancelOutcome2.Cancelled
            && cancelOutcome2.Tiles.Count == 1 && ReferenceEquals(cancelOutcome2.Tiles[0].Model, cancelModel2)
            && cancelFirstToken.IsCancellationRequested,
            $"first={cancelOutcome1.Published}/{cancelOutcome1.Cancelled}/{cancelOutcome1.Tiles.Count} second={cancelOutcome2.Published}/{cancelOutcome2.Cancelled}");

        // 4. Stale: zwei ueberlappende Runs, aelterer endet spaeter -> verworfen, nur neuestes published.
        var stale = new RegionTileLoadCoordinator();
        var staleOldTcs = NewMapTcs();
        var staleNewTcs = NewMapTcs();
        var staleOldRun = stale.RunAsync(new[] { "/maps/old.umap" }, (_, _) => staleOldTcs.Task, () => false);
        await Task.Yield();
        var staleNewRun = stale.RunAsync(new[] { "/maps/new.umap" }, (_, _) => staleNewTcs.Task, () => false);
        await Task.Yield();
        var staleNewModel = new MapModel { Path = "new.umap" };
        staleNewTcs.SetResult(staleNewModel);
        var staleNewOutcome = await staleNewRun;
        staleOldTcs.SetResult(new MapModel { Path = "old.umap" });
        var staleOldOutcome = await staleOldRun;
        Check("RegionTileLoadCoordinator stale -> older discarded, newest published",
            staleOldOutcome.Cancelled && !staleOldOutcome.Published && staleOldOutcome.Tiles.Count == 0
            && staleNewOutcome.Published && !staleNewOutcome.Cancelled
            && staleNewOutcome.Tiles.Count == 1 && ReferenceEquals(staleNewOutcome.Tiles[0].Model, staleNewModel),
            $"old={staleOldOutcome.Published}/{staleOldOutcome.Cancelled} new={staleNewOutcome.Published}/{staleNewOutcome.Cancelled}");

        // 5. Disposed: isDisposed=true -> Published=false, kein Load-Aufruf (oder sofortiger Abbruch).
        var disposed = new RegionTileLoadCoordinator();
        var disposedLoadCalls = 0;
        var disposedOutcome = await disposed.RunAsync(new[] { "/maps/a.umap" }, (_, _) => { disposedLoadCalls++; return Task.FromResult(new MapModel()); }, () => true);
        Check("RegionTileLoadCoordinator disposed -> not published, no load call",
            !disposedOutcome.Published && disposedOutcome.Cancelled && disposedOutcome.Tiles.Count == 0 && disposedLoadCalls == 0,
            $"published={disposedOutcome.Published} cancelled={disposedOutcome.Cancelled} loads={disposedLoadCalls}");

        // 6. Dispose waehrend Load: isDisposed wird nach erstem await true -> Published=false, leere Tiles.
        var midDisposed = new RegionTileLoadCoordinator();
        var midTcs = NewMapTcs();
        var midIsDisposed = false;
        var midRun = midDisposed.RunAsync(new[] { "/maps/a.umap", "/maps/b.umap" }, (p, ct) =>
        {
            midIsDisposed = true; // becomes disposed while load is in flight / at await boundary
            return midTcs.Task;
        }, () => midIsDisposed);
        await Task.Yield();
        midTcs.SetResult(new MapModel { Path = "a.umap" });
        var midOutcome = await midRun;
        Check("RegionTileLoadCoordinator disposed during load -> not published, empty tiles",
            !midOutcome.Published && midOutcome.Cancelled && midOutcome.Tiles.Count == 0,
            $"published={midOutcome.Published} cancelled={midOutcome.Cancelled} count={midOutcome.Tiles.Count}");

        // 7. OperationCanceledException in load -> Cancelled=true, Published=false.
        var oce = new RegionTileLoadCoordinator();
        var oceOutcome = await oce.RunAsync(new[] { "/maps/a.umap" }, (_, _) => Task.FromException<MapModel>(new OperationCanceledException()), () => false);
        Check("RegionTileLoadCoordinator OperationCanceledException -> Cancelled, not published",
            !oceOutcome.Published && oceOutcome.Cancelled && oceOutcome.Tiles.Count == 0,
            $"published={oceOutcome.Published} cancelled={oceOutcome.Cancelled} count={oceOutcome.Tiles.Count}");

        // 8. Leere/null-Pfade -> Published=true, leere Tiles.
        var emptyCoord = new RegionTileLoadCoordinator();
        var emptyOutcome = await emptyCoord.RunAsync(Array.Empty<string>(), (_, _) => Task.FromResult(new MapModel()), () => false);
        var nullOutcome = await emptyCoord.RunAsync(null!, (_, _) => Task.FromResult(new MapModel()), () => false);
        Check("RegionTileLoadCoordinator empty/null paths -> Published=true, empty tiles",
            emptyOutcome.Published && !emptyOutcome.Cancelled && emptyOutcome.Tiles.Count == 0
            && nullOutcome.Published && !nullOutcome.Cancelled && nullOutcome.Tiles.Count == 0,
            $"empty={emptyOutcome.Published}/{emptyOutcome.Cancelled}/{emptyOutcome.Tiles.Count} null={nullOutcome.Published}/{nullOutcome.Cancelled}/{nullOutcome.Tiles.Count}");

        // 9. Reihenfolge stabil trotz unterschiedlicher Task-Abschlusszeiten (sequenzielle Loads, TCS-gesteuert) -> Results in Input-Reihenfolge.
        var order = new RegionTileLoadCoordinator();
        var oTcs1 = NewMapTcs();
        var oTcs2 = NewMapTcs();
        var oSeen = new List<string>();
        var oRun = order.RunAsync(new[] { "/maps/first.umap", "/maps/second.umap" }, (p, ct) =>
        {
            oSeen.Add(p);
            return p.EndsWith("first.umap", StringComparison.Ordinal) ? oTcs1.Task : oTcs2.Task;
        }, () => false);
        await Task.Yield();
        oTcs1.SetResult(new MapModel { Path = "first.umap" });
        await Task.Yield();
        oTcs2.SetResult(new MapModel { Path = "second.umap" });
        var oOutcome = await oRun;
        Check("RegionTileLoadCoordinator order stable (sequential TCS-controlled loads) -> input order preserved",
            oOutcome.Published && oOutcome.Tiles.Count == 2
            && oOutcome.Tiles[0].TilePath == "/maps/first.umap"
            && oOutcome.Tiles[1].TilePath == "/maps/second.umap"
            && oSeen.SequenceEqual(new[] { "/maps/first.umap", "/maps/second.umap" }),
            $"order={string.Join(",", oOutcome.Tiles.Select(t => t.TilePath))} seen={string.Join(",", oSeen)}");

        // 10. cts.Dispose() passiert (indirekt ueber Token-WaitHandle-Probe, wie MapLoadCoordinator).
        var disp = new RegionTileLoadCoordinator();
        var dispTcs = NewMapTcs();
        CancellationToken dispToken = default;
        var dispRun = disp.RunAsync(new[] { "/maps/a.umap" }, (p, ct) => { dispToken = ct; return dispTcs.Task; }, () => false);
        await Task.Yield();
        dispTcs.SetResult(new MapModel { Path = "a.umap" });
        await dispRun;
        Check("RegionTileLoadCoordinator success -> load CTS disposed in finally",
            Throws<ObjectDisposedException>(() => { _ = dispToken.WaitHandle; }));
    }

    private static void RegionMapPlannerChecks()
    {
        Console.WriteLine("RegionMapPlanner (pure semantics):");
        var regionKey = "trumbull-valley";

        var mixedCase = RegionMapPlanner.Build("TRUMBULL-VALLEY", new[]
        {
            "/Game/Maps/Faustite/F/Faustite_X2_Y3.umap",
        });
        Check("RegionMapPlanner region match ignore case",
            mixedCase.RegionKey == "TRUMBULL-VALLEY"
            && mixedCase.Tiles.Count == 1
            && mixedCase.Tiles[0].TileName == "Faustite_X2_Y3",
            $"key={mixedCase.RegionKey} tiles={mixedCase.Tiles.Count} name={mixedCase.Tiles.FirstOrDefault()?.TileName}");

        var umapFilter = RegionMapPlanner.Build(regionKey, new[]
        {
            "/Game/Maps/Faustite/F/Faustite_X1_Y1.uasset",
            "/Game/Maps/Faustite/F/Faustite_X1_Y2.umap",
            "/Game/Maps/Faustite/F/readme.txt",
        });
        Check("RegionMapPlanner .umap filter ignores non-umap paths",
            umapFilter.Tiles.Count == 1
            && umapFilter.Tiles[0].MapPath.EndsWith("Faustite_X1_Y2.umap", StringComparison.Ordinal)
            && umapFilter.Warnings.Count == 0,
            $"tiles={umapFilter.Tiles.Count} warnings={string.Join(" | ", umapFilter.Warnings)}");

        var lodPaths = new[]
        {
            "/Game/Maps/Faustite/F/Faustite_X0_Y0.umap",
            "/Game/Maps/Faustite/F/Faustite_X0_Y0_LOD1.umap",
        };
        var lodDefault = RegionMapPlanner.Build(regionKey, lodPaths);
        var lodIncluded = RegionMapPlanner.Build(regionKey, lodPaths, includeLods: true);
        Check("RegionMapPlanner LOD default excluded + includeLods=true includes",
            lodDefault.Tiles.Count == 1 && !lodDefault.Tiles[0].IsLod
            && lodDefault.Warnings.Any(w => w == "ignored (LOD): /Game/Maps/Faustite/F/Faustite_X0_Y0_LOD1.umap")
            && lodIncluded.Tiles.Count == 2
            && lodIncluded.Tiles.Any(t => t.IsLod && t.TileName == "Faustite_X0_Y0"),
            $"default={lodDefault.Tiles.Count} warnings={string.Join("|", lodDefault.Warnings)} included={lodIncluded.Tiles.Count} lodFlags={string.Join(",", lodIncluded.Tiles.Select(t => t.IsLod))}");

        var xy = RegionMapPlanner.Build(regionKey, new[]
        {
            "/Game/Maps/Faustite/F/Faustite_X12_Y34.umap",
        });
        Check("RegionMapPlanner x/y parsed from tile name",
            xy.Tiles.Count == 1 && xy.Tiles[0].TileX == 12 && xy.Tiles[0].TileY == 34 && xy.Warnings.Count == 0,
            $"x={xy.Tiles.FirstOrDefault()?.TileX} y={xy.Tiles.FirstOrDefault()?.TileY} warnings={string.Join("|", xy.Warnings)}");

        var noXy = RegionMapPlanner.Build(regionKey, new[]
        {
            "/Game/Maps/Faustite/F/Faustite_Hub.umap",
        });
        Check("RegionMapPlanner missing x/y -> nulls + warning, no exception",
            noXy.Tiles.Count == 1 && noXy.Tiles[0].TileX == null && noXy.Tiles[0].TileY == null
            && noXy.Warnings.Contains("no x/y tile index: /Game/Maps/Faustite/F/Faustite_Hub.umap"),
            $"x={noXy.Tiles.FirstOrDefault()?.TileX} y={noXy.Tiles.FirstOrDefault()?.TileY} warnings={string.Join("|", noXy.Warnings)}");

        var sorted = RegionMapPlanner.Build(regionKey, new[]
        {
            "/Game/Maps/Faustite/F/Faustite_X2_Y1.umap",
            "/Game/Maps/Faustite/F/Faustite_X1_Y9.umap",
            "/Game/Maps/Faustite/F/Faustite_X1_Y2.umap",
            "/Game/Maps/Faustite/F/Faustite_Hub.umap",
        });
        Check("RegionMapPlanner deterministic sort by x,y,path with missing last",
            sorted.Tiles.Select(t => t.TileName).SequenceEqual(new[]
            {
                "Faustite_X1_Y2",
                "Faustite_X1_Y9",
                "Faustite_X2_Y1",
                "Faustite_Hub",
            }),
            $"order={string.Join(",", sorted.Tiles.Select(t => t.TileName))}");

        var unknown = RegionMapPlanner.Build("unknown-region", Array.Empty<string>());
        Check("RegionMapPlanner unknown region key uses key as display fallback",
            unknown.RegionKey == "unknown-region" && unknown.RegionDisplay == "unknown-region",
            $"key={unknown.RegionKey} display={unknown.RegionDisplay}");

        var empty = RegionMapPlanner.Build(regionKey, Array.Empty<string>());
        var nullList = RegionMapPlanner.Build(regionKey, null!);
        Check("RegionMapPlanner empty/null map list -> empty tiles, no exception",
            empty.Tiles.Count == 0 && empty.Warnings.Count == 0
            && nullList.Tiles.Count == 0 && nullList.Warnings.Count == 0,
            $"empty={empty.Tiles.Count} null={nullList.Tiles.Count}");

        var other = RegionMapPlanner.Build(regionKey, new[]
        {
            "/Game/Maps/Amethyst/A/Amethyst_X1_Y1.umap",
            "/Game/Maps/Faustite/F/Faustite_X1_Y1.umap",
        });
        Check("RegionMapPlanner other-region path -> warning, no abort",
            other.Tiles.Count == 1
            && other.Tiles[0].TileName == "Faustite_X1_Y1"
            && other.Warnings.Contains("ignored (other region): /Game/Maps/Amethyst/A/Amethyst_X1_Y1.umap"),
            $"tiles={other.Tiles.Count} warnings={string.Join("|", other.Warnings)}");

        var a = RegionMapPlanner.Build(regionKey, new[]
        {
            "/Game/Maps/Faustite/F/Faustite_X2_Y1.umap",
            "/Game/Maps/Faustite/F/Faustite_X1_Y1.umap",
            "/Game/Maps/Amethyst/A/Amethyst_X1_Y1.umap",
        });
        var b = RegionMapPlanner.Build(regionKey, new[]
        {
            "/Game/Maps/Faustite/F/Faustite_X2_Y1.umap",
            "/Game/Maps/Faustite/F/Faustite_X1_Y1.umap",
            "/Game/Maps/Amethyst/A/Amethyst_X1_Y1.umap",
        });
        Check("RegionMapPlanner deterministic for same input",
            a.RegionKey == b.RegionKey && a.RegionDisplay == b.RegionDisplay
            && a.Tiles.Select(t => (t.MapPath, t.TileName, t.TileX, t.TileY, t.IsLod)).SequenceEqual(
                b.Tiles.Select(t => (t.MapPath, t.TileName, t.TileX, t.TileY, t.IsLod)))
            && a.Warnings.SequenceEqual(b.Warnings),
            $"a={string.Join(",", a.Tiles.Select(t => t.TileName))} b={string.Join(",", b.Tiles.Select(t => t.TileName))}");
    }

    private static void MeshTransformGuardChecks()
    {
        Console.WriteLine("MeshTransformGuard (pure semantics):");

        var (sx1, sy1, sz1) = MeshTransformGuard.GuardScale(0.0001f, 5000f, float.NaN);
        Check("MeshTransformGuard: GuardScale clamps + NaN->1",
            sx1 == MeshTransformGuard.MinScale && sy1 == MeshTransformGuard.MaxScale && sz1 == 1f,
            $"got=({sx1},{sy1},{sz1})");

        var (sx2, sy2, sz2) = MeshTransformGuard.GuardScale(2f, 3f, 4f);
        Check("MeshTransformGuard: GuardScale passes finite in-range",
            sx2 == 2f && sy2 == 3f && sz2 == 4f,
            $"got=({sx2},{sy2},{sz2})");

        var (sx3, sy3, sz3) = MeshTransformGuard.GuardScale(float.PositiveInfinity, float.NegativeInfinity, 0f);
        Check("MeshTransformGuard: GuardScale infinities -> 1",
            sx3 == 1f && sy3 == 1f && sz3 == MeshTransformGuard.MinScale,
            $"got=({sx3},{sy3},{sz3})");

        var (qx, qy, qz, qw) = MeshTransformGuard.GuardQuaternion(0f, 0f, 0f, 2f);
        Check("MeshTransformGuard: GuardQuaternion normalizes",
            MathF.Abs(qw - 1f) < 1e-6f && MathF.Abs(qx) < 1e-6f,
            $"got=({qx},{qy},{qz},{qw})");

        var (dx, dy, dz, dw) = MeshTransformGuard.GuardQuaternion(0f, 0f, 0f, 0f);
        Check("MeshTransformGuard: GuardQuaternion degenerate -> identity",
            dx == 0f && dy == 0f && dz == 0f && dw == 1f,
            $"got=({dx},{dy},{dz},{dw})");

        var (nx, ny, nz, nw) = MeshTransformGuard.GuardQuaternion(float.NaN, 1f, 2f, 3f);
        Check("MeshTransformGuard: GuardQuaternion non-finite -> identity",
            nx == 0f && ny == 0f && nz == 0f && nw == 1f,
            $"got=({nx},{ny},{nz},{nw})");
    }

    private static MapObject TransformObject(string name, float x, float y, float z,
        float qx = 0f, float qy = 0f, float qz = 0f, float qw = 1f,
        float sx = 1f, float sy = 1f, float sz = 1f, string owner = "")
        => new()
        {
            Name = name, Owner = owner, HasTransform = true,
            X = x, Y = y, Z = z, QX = qx, QY = qy, QZ = qz, QW = qw, SX = sx, SY = sy, SZ = sz,
        };

    private static bool Near(float a, float b, float eps = 1e-3f) => MathF.Abs(a - b) <= eps;

    private static void MapDisplayTransformChecks()
    {
        Console.WriteLine("MapDisplayTransform (owner-relative display composition):");

        // 1) reine Owner-Translation
        var owner = TransformObject("prefab", 1000f, 2000f, 300f);
        var child = TransformObject("crate", 100f, 50f, 10f, owner: "prefab");
        var lookup = MapDisplayTransform.BuildLookup(new[] { owner, child });
        var moved = MapDisplayTransform.Resolve(child, lookup);
        Check("MapDisplayTransform owner translation composes",
            Near(moved.X, 1100f) && Near(moved.Y, 2050f) && Near(moved.Z, 310f)
            && Near(moved.SX, 1f) && Near(moved.QW, 1f),
            $"got=({moved.X},{moved.Y},{moved.Z})");

        // 2) Owner-Rotation 90 Grad um Z (Yaw)
        var h = MathF.PI / 4f;
        var rotOwner = TransformObject("rot", 1000f, 2000f, 0f, qz: MathF.Sin(h), qw: MathF.Cos(h));
        var rotChild = TransformObject("crate", 100f, 0f, 0f, owner: "rot");
        var rotLookup = MapDisplayTransform.BuildLookup(new[] { rotOwner, rotChild });
        var rotated = MapDisplayTransform.Resolve(rotChild, rotLookup);
        Check("MapDisplayTransform owner rotation 90deg composes",
            Near(rotated.X, 1000f) && Near(rotated.Y, 2100f) && Near(rotated.Z, 0f),
            $"got=({rotated.X},{rotated.Y},{rotated.Z})");

        // 3) Owner-Rotation 90° um Z + Skalierung: UE wendet Scale VOR Rotation an.
        //    childPos * ps = (200,300,400); R90z -> (-300,200,400); + (10,20,30) = (-290,220,430).
        var scaleOwner = TransformObject("scaled", 10f, 20f, 30f,
            qz: MathF.Sin(h), qw: MathF.Cos(h), sx: 2f, sy: 3f, sz: 4f);
        var scaleChild = TransformObject("crate", 100f, 100f, 100f, owner: "scaled");
        var scaleLookup = MapDisplayTransform.BuildLookup(new[] { scaleOwner, scaleChild });
        var scaled = MapDisplayTransform.Resolve(scaleChild, scaleLookup);
        Check("MapDisplayTransform owner rotation+scale composes (scale before rotation)",
            Near(scaled.X, -290f) && Near(scaled.Y, 220f) && Near(scaled.Z, 430f)
            && Near(scaled.SX, 2f) && Near(scaled.SY, 3f) && Near(scaled.SZ, 4f),
            $"got=({scaled.X},{scaled.Y},{scaled.Z}) s=({scaled.SX},{scaled.SY},{scaled.SZ})");

        // 4) fehlender Owner -> unveraenderte Anzeige
        var orphan = TransformObject("orphan", 100f, 50f, 10f, owner: "does_not_exist");
        var orphanLookup = MapDisplayTransform.BuildLookup(new[] { orphan });
        var orphanResolved = MapDisplayTransform.Resolve(orphan, orphanLookup);
        Check("MapDisplayTransform missing owner leaves display unchanged",
            orphanResolved == MapDisplayTransform.From(orphan),
            $"got=({orphanResolved.X},{orphanResolved.Y},{orphanResolved.Z})");

        // 5) Self-Owner-Guard
        var self = TransformObject("self", 42f, 43f, 44f);
        self.Owner = "self";
        var selfLookup = MapDisplayTransform.BuildLookup(new[] { self });
        var selfResolved = MapDisplayTransform.Resolve(self, selfLookup);
        Check("MapDisplayTransform self-owner guard keeps own transform",
            selfResolved == MapDisplayTransform.From(self),
            $"got=({selfResolved.X},{selfResolved.Y},{selfResolved.Z})");

        // 6) Zyklus-Guard A -> B -> A
        var a = TransformObject("a", 100f, 0f, 0f, owner: "b");
        var b = TransformObject("b", 0f, 200f, 0f, owner: "a");
        var cycleLookup = MapDisplayTransform.BuildLookup(new[] { a, b });
        var cycleResolved = MapDisplayTransform.Resolve(a, cycleLookup);
        Check("MapDisplayTransform owner cycle guard keeps own transform",
            cycleResolved == MapDisplayTransform.From(a)
            && float.IsFinite(cycleResolved.X) && float.IsFinite(cycleResolved.Y),
            $"got=({cycleResolved.X},{cycleResolved.Y})");

        // 7) Kette Grosseltern -> Eltern -> Kind
        var grand = TransformObject("grand", 100f, 200f, 0f);
        var mid = TransformObject("mid", 10f, 0f, 0f, owner: "grand");
        var leaf = TransformObject("leaf", 5f, 0f, 0f, owner: "mid");
        var chainLookup = MapDisplayTransform.BuildLookup(new[] { grand, mid, leaf });
        var chainResolved = MapDisplayTransform.Resolve(leaf, chainLookup);
        Check("MapDisplayTransform owner chain composes all ancestors",
            Near(chainResolved.X, 115f) && Near(chainResolved.Y, 200f),
            $"got=({chainResolved.X},{chainResolved.Y})");

        // 8) ungueltiger Owner (NaN) -> unveraenderte Anzeige, kein NaN
        var badOwner = TransformObject("bad", float.NaN, 0f, 0f);
        var badChild = TransformObject("crate", 7f, 8f, 9f, owner: "bad");
        var badLookup = MapDisplayTransform.BuildLookup(new[] { badOwner, badChild });
        var badResolved = MapDisplayTransform.Resolve(badChild, badLookup);
        Check("MapDisplayTransform non-finite owner falls back to own transform",
            badResolved == MapDisplayTransform.From(badChild) && float.IsFinite(badResolved.X),
            $"got=({badResolved.X},{badResolved.Y},{badResolved.Z})");
    }

    private static void TileWorldProjectorChecks()
    {
        Console.WriteLine("TileWorldProjector (pure semantics):");
        var withOffset = new MapModel { HasWorldTileOffset = true, WorldTileOffsetX = 1200, WorldTileOffsetY = -3400 };
        var noOffset = new MapModel { HasWorldTileOffset = false, WorldTileOffsetX = 999, WorldTileOffsetY = 999 };

        var frame = TileWorldProjector.FromModel(withOffset);
        var frameNo = TileWorldProjector.FromModel(noOffset);
        Check("TileWorldProjector.FromModel with/without offset",
            frame == new TileWorldFrame(true, 1200, -3400)
            && frameNo == new TileWorldFrame(false, 999, 999),
            $"with={frame} without={frameNo}");

        var world = TileWorldProjector.ToWorld(10f, 20f, frame);
        var local = TileWorldProjector.ToLocal(world.X, world.Y, frame);
        Check("TileWorldProjector ToWorld/ToLocal roundtrip with offset",
            world == (1210f, -3380f) && local == (10f, 20f),
            $"world={world} local={local}");

        var worldNo = TileWorldProjector.ToWorld(10f, 20f, frameNo);
        var localNo = TileWorldProjector.ToLocal(10f, 20f, frameNo);
        Check("TileWorldProjector identity without offset",
            worldNo == (10f, 20f) && localNo == (10f, 20f),
            $"world={worldNo} local={localNo}");

        var nanWorld = TileWorldProjector.ToWorld(float.NaN, float.PositiveInfinity, frame);
        var nanLocal = TileWorldProjector.ToLocal(float.NaN, float.NegativeInfinity, frame);
        Check("TileWorldProjector NaN/Infinity pass through unchanged",
            float.IsNaN(nanWorld.X) && float.IsPositiveInfinity(nanWorld.Y)
            && float.IsNaN(nanLocal.X) && float.IsNegativeInfinity(nanLocal.Y),
            $"world={nanWorld} local={nanLocal}");

        // Golden spec (6): null/default, offset frame, no-offset frame, ToWorld+offset, ToWorld no-offset, ToLocal round-trip.
        var nullFrame = TileWorldProjector.FromModel(null!);
        Check("TileWorldProjector.FromModel(null) -> default (no offset, 0,0)",
            !nullFrame.HasOffset && nullFrame.OffsetXCm == 0 && nullFrame.OffsetYCm == 0,
            $"frame={nullFrame}");

        var model100200 = new MapModel { HasWorldTileOffset = true, WorldTileOffsetX = 100, WorldTileOffsetY = 200 };
        var frame100200 = TileWorldProjector.FromModel(model100200);
        Check("TileWorldProjector.FromModel offset 100,200 -> frame has offset",
            frame100200.HasOffset && frame100200.OffsetXCm == 100 && frame100200.OffsetYCm == 200,
            $"frame={frame100200}");

        var modelNoOff = new MapModel { HasWorldTileOffset = false, WorldTileOffsetX = 0, WorldTileOffsetY = 0 };
        var frameNoOff = TileWorldProjector.FromModel(modelNoOff);
        Check("TileWorldProjector.FromModel no offset -> HasOffset=false",
            !frameNoOff.HasOffset,
            $"frame={frameNoOff}");

        var world100200 = TileWorldProjector.ToWorld(10f, 20f, frame100200);
        Check("TileWorldProjector.ToWorld(10,20, offset 100,200) -> (110,220)",
            world100200 == (110f, 220f),
            $"world={world100200}");

        var worldNoOff = TileWorldProjector.ToWorld(10f, 20f, frameNoOff);
        Check("TileWorldProjector.ToWorld(10,20, no offset) -> (10,20)",
            worldNoOff == (10f, 20f),
            $"world={worldNoOff}");

        var local100200 = TileWorldProjector.ToLocal(110f, 220f, frame100200);
        Check("TileWorldProjector.ToLocal(110,220, offset 100,200) -> (10,20) round-trip",
            local100200 == (10f, 20f),
            $"local={local100200}");
    }

    private static void CrossTileSelectionMapperChecks()
    {
        Console.WriteLine("CrossTileSelectionMapper (pure semantics):");
        var a1 = new MapObject { Name = "Crate", ExportIndex = 10, ComponentExportIndex = 20 };
        var a2 = new MapObject { Name = "Barrel", ExportIndex = 11, ComponentExportIndex = 21 };
        var bSameName = new MapObject { Name = "Crate", ExportIndex = 99, ComponentExportIndex = 100 };

        var refs = CrossTileSelectionMapper.ToRefs(new[] { a1, a2, a1 }, o => ReferenceEquals(o, a1) ? "/maps/a.umap" : "/maps/a.umap");
        Check("CrossTileSelectionMapper.ToRefs keeps order and fields",
            refs.Count == 3
            && refs[0] == new CrossTileObjectRef("/maps/a.umap", "Crate", 10, 20)
            && refs[1] == new CrossTileObjectRef("/maps/a.umap", "Barrel", 11, 21)
            && refs[2] == new CrossTileObjectRef("/maps/a.umap", "Crate", 10, 20),
            $"refs={string.Join(";", refs.Select(r => r.TilePath + ":" + r.ObjectName + ":" + r.ExportIndex))}");

        var crossRefs = new List<CrossTileObjectRef>
        {
            new("/maps/a.umap", "Crate", 10, 20),
            new("/maps/b.umap", "Crate", 99, 100),
        };
        var cross = CrossTileSelectionMapper.ToSelection(crossRefs, new Dictionary<string, IReadOnlyList<MapObject>>
        {
            ["/maps/a.umap"] = new[] { a1 },
            ["/maps/b.umap"] = new[] { bSameName },
        });
        Check("CrossTileSelectionMapper same name in two tiles stays distinguishable by tile path",
            cross.Objects.Count == 2
            && ReferenceEquals(cross.Objects[0], a1)
            && ReferenceEquals(cross.Objects[1], bSameName)
            && ReferenceEquals(cross.Primary, a1),
            $"count={cross.Objects.Count} primary={cross.Primary?.Name}");

        var byIndex = new MapObject { Name = "Renamed", ExportIndex = 10, ComponentExportIndex = 20 };
        var byNameOnly = new MapObject { Name = "Crate", ExportIndex = 77, ComponentExportIndex = 88 };
        var exactMatch = CrossTileSelectionMapper.ToSelection(
            new[] { new CrossTileObjectRef("/maps/a.umap", "Crate", 10, 20) },
            new Dictionary<string, IReadOnlyList<MapObject>> { ["/maps/a.umap"] = new[] { byNameOnly, byIndex } });
        Check("CrossTileSelectionMapper exact export/component index wins before name fallback",
            exactMatch.Objects.Count == 1 && ReferenceEquals(exactMatch.Objects[0], byIndex),
            $"match={exactMatch.Objects.FirstOrDefault()?.Name} export={exactMatch.Objects.FirstOrDefault()?.ExportIndex}");

        var fallback = CrossTileSelectionMapper.ToSelection(
            new[] { new CrossTileObjectRef("/maps/a.umap", "Crate", -1, -1) },
            new Dictionary<string, IReadOnlyList<MapObject>> { ["/maps/a.umap"] = new[] { byNameOnly, byIndex } });
        Check("CrossTileSelectionMapper name fallback OrdinalIgnoreCase when no exact index match",
            fallback.Objects.Count == 1 && ReferenceEquals(fallback.Objects[0], byNameOnly),
            $"match={fallback.Objects.FirstOrDefault()?.Name} export={fallback.Objects.FirstOrDefault()?.ExportIndex}");

        var missing = CrossTileSelectionMapper.ToSelection(
            new[]
            {
                new CrossTileObjectRef("/maps/missing.umap", "Ghost", 1, 2),
                new CrossTileObjectRef("/maps/a.umap", "Missing", 1, 2),
                new CrossTileObjectRef("/maps/a.umap", "Crate", 10, 20),
            },
            new Dictionary<string, IReadOnlyList<MapObject>> { ["/maps/a.umap"] = new[] { a1 } });
        Check("CrossTileSelectionMapper missing tile/object skipped, primary is first found",
            missing.Objects.Count == 1 && ReferenceEquals(missing.Objects[0], a1) && ReferenceEquals(missing.Primary, a1),
            $"count={missing.Objects.Count} primary={missing.Primary?.Name}");

        var emptyTilePath = CrossTileSelectionMapper.ToRefs(new[] { a1 }, _ => "");
        var nullTilePath = CrossTileSelectionMapper.ToRefs(new[] { a1 }, _ => null!);
        Check("CrossTileSelectionMapper.ToRefs keeps empty tile path as empty string (defensive)",
            emptyTilePath.Count == 1 && emptyTilePath[0].TilePath == string.Empty
            && nullTilePath.Count == 1 && nullTilePath[0].TilePath == string.Empty,
            $"empty='{emptyTilePath.FirstOrDefault()?.TilePath}' null='{nullTilePath.FirstOrDefault()?.TilePath}'");
    }

    private static void RegionCompositePlannerChecks()
    {
        Console.WriteLine("RegionCompositePlanner (pure semantics):");

        static MapModel Model(string path, bool hasOffset, int ox, int oy, params MapObject[] objs)
        {
            return new MapModel
            {
                Path = path,
                HasWorldTileOffset = hasOffset,
                WorldTileOffsetX = ox,
                WorldTileOffsetY = oy,
                Objects = new List<MapObject>(objs),
            };
        }

        var a1 = new MapObject { Name = "Crate", X = 1, Y = 2, Z = 3, ExportIndex = 10, ComponentExportIndex = 20, HasTransform = true };
        var a2 = new MapObject { Name = "Barrel", X = 3, Y = 4, Z = 0, ExportIndex = 11, ComponentExportIndex = 21, HasTransform = true };
        var b1 = new MapObject { Name = "Lamp", X = 5, Y = 6, Z = 0, ExportIndex = 30, ComponentExportIndex = 31, HasTransform = true };
        var a1OrigX = a1.X; var a1OrigY = a1.Y; var a2OrigX = a2.X; var a2OrigY = a2.Y; var b1OrigX = b1.X; var b1OrigY = b1.Y;

        var region = new RegionMapPlan("r", "R", new List<RegionTileRef>
        {
            new("/maps/A.umap", "A_X0_Y0", 0, 0, false),
            new("/maps/B.umap", "B_X1_Y0", 1, 0, false),
        }, new List<string>());

        var loaded = new List<(string TilePath, MapModel Model)>
        {
            ("/maps/A.umap", Model("/maps/A.umap", true, 100, 200, a1, a2)),
            ("/maps/B.umap", Model("/maps/B.umap", true, -50, 10, b1)),
        };

        var plan = RegionCompositePlanner.Build(region, loaded, null);

        Check("RegionCompositePlanner two tiles with offsets -> region order, world projected, local unchanged",
            plan.Objects.Count == 3
            && ReferenceEquals(plan.Objects[0].Object, a1)
            && ReferenceEquals(plan.Objects[1].Object, a2)
            && ReferenceEquals(plan.Objects[2].Object, b1)
            && plan.Objects[0].WorldX == 101 && plan.Objects[0].WorldY == 202
            && plan.Objects[1].WorldX == 103 && plan.Objects[1].WorldY == 204
            && plan.Objects[2].WorldX == -45 && plan.Objects[2].WorldY == 16
            && a1.X == a1OrigX && a1.Y == a1OrigY
            && a2.X == a2OrigX && a2.Y == a2OrigY
            && b1.X == b1OrigX && b1.Y == b1OrigY
            && plan.Objects[0].TilePath == "/maps/A.umap" && plan.Objects[0].TileName == "A_X0_Y0"
            && plan.Objects[2].TilePath == "/maps/B.umap" && plan.Objects[2].TileName == "B_X1_Y0",
            $"count={plan.Objects.Count} w0={plan.Objects.FirstOrDefault()?.WorldX},{plan.Objects.FirstOrDefault()?.WorldY} w2={plan.Objects.LastOrDefault()?.WorldX},{plan.Objects.LastOrDefault()?.WorldY} a1=({a1.X},{a1.Y})");

        var noOffsetObj = new MapObject { Name = "Rock", X = 7, Y = 8, HasTransform = false };
        var noOffsetRegion = new RegionMapPlan("r", "R", new List<RegionTileRef> { new("/maps/N.umap", "N", null, null, false) }, new List<string>());
        var noOffsetPlan = RegionCompositePlanner.Build(noOffsetRegion,
            new List<(string TilePath, MapModel Model)> { ("/maps/N.umap", Model("/maps/N.umap", false, 0, 0, noOffsetObj)) },
            null);
        Check("RegionCompositePlanner tile without offset -> identity (and HasTransform not required)",
            noOffsetPlan.Objects.Count == 1
            && noOffsetPlan.Objects[0].WorldX == 7 && noOffsetPlan.Objects[0].WorldY == 8
            && ReferenceEquals(noOffsetPlan.Objects[0].Object, noOffsetObj),
            $"world={noOffsetPlan.Objects.FirstOrDefault()?.WorldX},{noOffsetPlan.Objects.FirstOrDefault()?.WorldY}");

        var missingRegion = new RegionMapPlan("r", "R", new List<RegionTileRef> { new("/maps/Missing.umap", "Missing", 0, 0, false) }, new List<string>());
        var missingPlan = RegionCompositePlanner.Build(missingRegion, new List<(string TilePath, MapModel Model)>(), null);
        Check("RegionCompositePlanner missing loaded tile -> status not loaded, warning, no objects",
            missingPlan.Objects.Count == 0
            && missingPlan.Tiles.Count == 1
            && missingPlan.Tiles[0].Loaded == false
            && missingPlan.Tiles[0].ObjectCount == 0
            && missingPlan.Tiles[0].Error == "not loaded"
            && missingPlan.Warnings.Contains("tile not loaded: /maps/Missing.umap"),
            $"objs={missingPlan.Objects.Count} loaded={missingPlan.Tiles.FirstOrDefault()?.Loaded} err={missingPlan.Tiles.FirstOrDefault()?.Error} warnings={string.Join("|", missingPlan.Warnings)}");

        var errModel = new MapModel { Path = "/maps/Bad.umap", Error = "boom", Objects = new List<MapObject> { new MapObject { Name = "ShouldNotAppear" } } };
        var errRegion = new RegionMapPlan("r", "R", new List<RegionTileRef> { new("/maps/Bad.umap", "Bad", 0, 0, false) }, new List<string>());
        var errPlan = RegionCompositePlanner.Build(errRegion, new List<(string TilePath, MapModel Model)> { ("/maps/Bad.umap", errModel) }, null);
        Check("RegionCompositePlanner Model.Error != null -> status error, warning, no objects",
            errPlan.Objects.Count == 0
            && errPlan.Tiles.Count == 1
            && errPlan.Tiles[0].Loaded == false
            && errPlan.Tiles[0].ObjectCount == 0
            && errPlan.Tiles[0].Error == "boom"
            && errPlan.Warnings.Contains("tile load error: /maps/Bad.umap: boom"),
            $"objs={errPlan.Objects.Count} loaded={errPlan.Tiles.FirstOrDefault()?.Loaded} err={errPlan.Tiles.FirstOrDefault()?.Error} warnings={string.Join("|", errPlan.Warnings)}");

        var sameA = new MapObject { Name = "Crate", ExportIndex = 1, ComponentExportIndex = 2, X = 0, Y = 0 };
        var sameB = new MapObject { Name = "Crate", ExportIndex = 1, ComponentExportIndex = 2, X = 9, Y = 9 };
        var sameNameRegion = new RegionMapPlan("r", "R", new List<RegionTileRef>
        {
            new("/maps/A.umap", "A", 0, 0, false),
            new("/maps/B.umap", "B", 1, 0, false),
        }, new List<string>());
        var sameNamePlan = RegionCompositePlanner.Build(sameNameRegion,
            new List<(string TilePath, MapModel Model)>
            {
                ("/maps/A.umap", Model("/maps/A.umap", false, 0, 0, sameA)),
                ("/maps/B.umap", Model("/maps/B.umap", false, 0, 0, sameB)),
            },
            new List<CrossTileObjectRef> { new("/maps/A.umap", "Crate", 1, 2) });
        Check("RegionCompositePlanner same name in two tiles, ref points to A -> only A selected",
            sameNamePlan.Objects.Count == 2
            && sameNamePlan.Objects[0].Selected == true
            && sameNamePlan.Objects[1].Selected == false
            && ReferenceEquals(sameNamePlan.Objects[0].Object, sameA)
            && ReferenceEquals(sameNamePlan.Objects[1].Object, sameB),
            $"selA={sameNamePlan.Objects.ElementAtOrDefault(0)?.Selected} selB={sameNamePlan.Objects.ElementAtOrDefault(1)?.Selected}");

        var byIndexObj = new MapObject { Name = "Renamed", ExportIndex = 10, ComponentExportIndex = 20, X = 1, Y = 1 };
        var byNameObj = new MapObject { Name = "Crate", ExportIndex = 77, ComponentExportIndex = 88, X = 2, Y = 2 };
        var exactRegion = new RegionMapPlan("r", "R", new List<RegionTileRef> { new("/maps/A.umap", "A", 0, 0, false) }, new List<string>());
        var exactPlan = RegionCompositePlanner.Build(exactRegion,
            new List<(string TilePath, MapModel Model)> { ("/maps/A.umap", Model("/maps/A.umap", false, 0, 0, byNameObj, byIndexObj)) },
            new List<CrossTileObjectRef> { new("/maps/A.umap", "Crate", 10, 20) });
        Check("RegionCompositePlanner exact ExportIndex/ComponentExportIndex wins before name fallback",
            exactPlan.Objects.Count == 2
            && exactPlan.Objects[0].Selected == false
            && exactPlan.Objects[1].Selected == true
            && ReferenceEquals(exactPlan.Objects[1].Object, byIndexObj),
            $"sel0={exactPlan.Objects.ElementAtOrDefault(0)?.Selected} sel1={exactPlan.Objects.ElementAtOrDefault(1)?.Selected} name1={exactPlan.Objects.ElementAtOrDefault(1)?.Object.Name}");

        var dupObjFirst = new MapObject { Name = "First", X = 1, Y = 1 };
        var dupObjSecond = new MapObject { Name = "Second", X = 2, Y = 2 };
        var dupRegion = new RegionMapPlan("r", "R", new List<RegionTileRef> { new("/maps/D.umap", "D", 0, 0, false) }, new List<string>());
        var dupPlan = RegionCompositePlanner.Build(dupRegion,
            new List<(string TilePath, MapModel Model)>
            {
                ("/maps/D.umap", Model("/maps/D.umap", false, 0, 0, dupObjFirst)),
                ("/maps/d.umap", Model("/maps/d.umap", false, 0, 0, dupObjSecond)),
            },
            null);
        Check("RegionCompositePlanner duplicate loaded tile -> warning, first hit used",
            dupPlan.Objects.Count == 1
            && ReferenceEquals(dupPlan.Objects[0].Object, dupObjFirst)
            && dupPlan.Tiles.Count == 1
            && dupPlan.Tiles[0].Loaded == true
            && dupPlan.Warnings.Contains("duplicate loaded tile: /maps/D.umap"),
            $"objs={dupPlan.Objects.Count} name={dupPlan.Objects.FirstOrDefault()?.Object.Name} warnings={string.Join("|", dupPlan.Warnings)}");

        var nullPlan = RegionCompositePlanner.Build(null, null, null);
        var emptyPlan = RegionCompositePlanner.Build(
            new RegionMapPlan("r", "R", new List<RegionTileRef>(), new List<string>()),
            new List<(string TilePath, MapModel Model)>(),
            new List<CrossTileObjectRef>());
        Check("RegionCompositePlanner null/empty inputs -> empty plan, no exception",
            nullPlan.Objects.Count == 0 && nullPlan.Tiles.Count == 0 && nullPlan.Warnings.Count == 0
            && emptyPlan.Objects.Count == 0 && emptyPlan.Tiles.Count == 0 && emptyPlan.Warnings.Count == 0,
            $"null=({nullPlan.Objects.Count},{nullPlan.Tiles.Count},{nullPlan.Warnings.Count}) empty=({emptyPlan.Objects.Count},{emptyPlan.Tiles.Count},{emptyPlan.Warnings.Count})");

        var detA = new MapObject { Name = "Det", ExportIndex = 5, ComponentExportIndex = 6, X = 10, Y = 20 };
        var detRegion = new RegionMapPlan("r", "R", new List<RegionTileRef>
        {
            new("/maps/A.umap", "A", 0, 0, false),
            new("/maps/Missing.umap", "Missing", 1, 0, false),
        }, new List<string>());
        var detLoaded = new List<(string TilePath, MapModel Model)> { ("/maps/A.umap", Model("/maps/A.umap", true, 100, 200, detA)) };
        var detSel = new List<CrossTileObjectRef> { new("/maps/A.umap", "Det", 5, 6) };
        var det1 = RegionCompositePlanner.Build(detRegion, detLoaded, detSel);
        var det2 = RegionCompositePlanner.Build(detRegion, detLoaded, detSel);
        static string Describe(RegionCompositePlan p) =>
            string.Join(";", p.Objects.Select(o => $"{o.TilePath}|{o.Object.Name}|{o.WorldX}|{o.WorldY}|{o.Selected}"))
            + "||" + string.Join(";", p.Tiles.Select(t => $"{t.TilePath}|{t.TileName}|{t.Loaded}|{t.ObjectCount}|{t.Error}"))
            + "||" + string.Join(";", p.Warnings);
        Check("RegionCompositePlanner deterministic: same input twice -> same Objects/Tiles/Warnings",
            Describe(det1) == Describe(det2)
            && det1.Objects.Count == 1 && det1.Tiles.Count == 2 && det1.Warnings.Count == 1,
            $"eq={Describe(det1) == Describe(det2)} d1={Describe(det1)}");

        var nanObj = new MapObject { Name = "Nan", X = float.NaN, Y = float.PositiveInfinity, HasTransform = true };
        var nanRegion = new RegionMapPlan("r", "R", new List<RegionTileRef> { new("/maps/Nan.umap", "Nan", 0, 0, false) }, new List<string>());
        var nanPlan = RegionCompositePlanner.Build(nanRegion,
            new List<(string TilePath, MapModel Model)> { ("/maps/Nan.umap", Model("/maps/Nan.umap", true, 100, 200, nanObj)) },
            null);
        Check("RegionCompositePlanner NaN/Infinity coordinates -> unchanged in WorldX/Y",
            nanPlan.Objects.Count == 1
            && float.IsNaN(nanPlan.Objects[0].WorldX)
            && float.IsPositiveInfinity(nanPlan.Objects[0].WorldY),
            $"world=({nanPlan.Objects.FirstOrDefault()?.WorldX},{nanPlan.Objects.FirstOrDefault()?.WorldY}) local=({nanObj.X},{nanObj.Y})");

        // Owner-relative actors: the composite projects the COMPOSED tile-local position, then
        // adds the tile offset - the stored local values stay untouched.
        var ownerObj = new MapObject { Name = "Prefab", X = 1000, Y = 500, HasTransform = true, QW = 1, SX = 1, SY = 1, SZ = 1 };
        var childObj = new MapObject { Name = "Crate", Owner = "Prefab", X = 10, Y = 20, HasTransform = true, QW = 1, SX = 1, SY = 1, SZ = 1 };
        var ownerRegion = new RegionMapPlan("r", "R", new List<RegionTileRef> { new("/maps/O.umap", "O", 0, 0, false) }, new List<string>());
        var ownerPlan = RegionCompositePlanner.Build(ownerRegion,
            new List<(string TilePath, MapModel Model)> { ("/maps/O.umap", Model("/maps/O.umap", true, 100, 200, ownerObj, childObj)) },
            null);
        Check("RegionCompositePlanner owner-relative child -> composed tile-local + tile offset, local unchanged",
            ownerPlan.Objects.Count == 2
            && ownerPlan.Objects[1].WorldX == 1110f && ownerPlan.Objects[1].WorldY == 720f
            && childObj.X == 10f && childObj.Y == 20f,
            $"world=({ownerPlan.Objects.ElementAtOrDefault(1)?.WorldX},{ownerPlan.Objects.ElementAtOrDefault(1)?.WorldY}) local=({childObj.X},{childObj.Y})");
    }
    private static void RegionEditRouterChecks()
    {
        Console.WriteLine("RegionEditRouter (pure semantics):");

        static MapObject Obj(string name, int export, int comp, bool deleted = false)
            => new MapObject { Name = name, ExportIndex = export, ComponentExportIndex = comp, Deleted = deleted };

        static CompositeObjectView View(MapObject obj, string tilePath, string tileName, bool selected)
            => new CompositeObjectView(obj, tilePath, tileName, 0f, 0f, selected);

        static RegionCompositePlan Plan(params CompositeObjectView[] views)
            => new RegionCompositePlan(new List<CompositeObjectView>(views), new List<TileCompositeStatus>(), new List<string>());

        var objA = Obj("Crate", 10, 20);
        var tileA = "/maps/A.umap";
        var nameA = "A_X0_Y0";
        var byTileA = new Dictionary<string, IReadOnlyList<MapObject>>(StringComparer.OrdinalIgnoreCase)
        {
            [tileA] = new List<MapObject> { objA },
        };

        // 1. Ein selektiertes Objekt, sourceTileLoaded=true -> Editable, Message/Ref korrekt.
        var r1 = RegionEditRouter.Build(Plan(View(objA, tileA, nameA, true)), byTileA, sourceTileLoaded: true);
        Check("RegionEditRouter selected + source loaded -> Editable with correct message/ref",
            r1.Routes.Count == 1
            && r1.Warnings.Count == 0
            && r1.Routes[0].Kind == EditRouteKind.Editable
            && r1.Routes[0].TilePath == tileA
            && r1.Routes[0].TileName == nameA
            && ReferenceEquals(r1.Routes[0].Object, objA)
            && r1.Routes[0].Ref.TilePath == tileA
            && r1.Routes[0].Ref.ObjectName == "Crate"
            && r1.Routes[0].Ref.ExportIndex == 10
            && r1.Routes[0].Ref.ComponentExportIndex == 20
            && r1.Routes[0].Message == "edit: Crate @ A_X0_Y0",
            $"count={r1.Routes.Count} kind={r1.Routes.FirstOrDefault()?.Kind} msg={r1.Routes.FirstOrDefault()?.Message} warnings={string.Join("|", r1.Warnings)}");

        // 2. sourceTileLoaded=false -> NeedsSourceTileLoad.
        var r2 = RegionEditRouter.Build(Plan(View(objA, tileA, nameA, true)), byTileA, sourceTileLoaded: false);
        Check("RegionEditRouter source not loaded -> NeedsSourceTileLoad",
            r2.Routes.Count == 1
            && r2.Routes[0].Kind == EditRouteKind.NeedsSourceTileLoad
            && r2.Routes[0].Message == "load source tile A_X0_Y0 to edit Crate"
            && r2.Warnings.Count == 0,
            $"kind={r2.Routes.FirstOrDefault()?.Kind} msg={r2.Routes.FirstOrDefault()?.Message} warnings={string.Join("|", r2.Warnings)}");

        // 3. Deleted -> Blocked (auch bei loaded=true), Vorrang vor Editable.
        var deleted = Obj("Crate", 10, 20, deleted: true);
        var r3 = RegionEditRouter.Build(Plan(View(deleted, tileA, nameA, true)), byTileA, sourceTileLoaded: true);
        Check("RegionEditRouter deleted -> Blocked even when loaded (priority over Editable)",
            r3.Routes.Count == 1
            && r3.Routes[0].Kind == EditRouteKind.Blocked
            && r3.Routes[0].Message == "deleted object cannot be edited"
            && r3.Routes[0].Ref.ObjectName == "Crate"
            && r3.Routes[0].Ref.ExportIndex == 10
            && r3.Routes[0].Ref.ComponentExportIndex == 20,
            $"kind={r3.Routes.FirstOrDefault()?.Kind} msg={r3.Routes.FirstOrDefault()?.Message}");

        // 4. Zwei selektierte Objekte in verschiedenen Tiles -> 2 Routes in Composite-Reihenfolge, TilePath korrekt.
        var objB = Obj("Lamp", 30, 31);
        var tileB = "/maps/B.umap";
        var nameB = "B_X1_Y0";
        var byTileAB = new Dictionary<string, IReadOnlyList<MapObject>>(StringComparer.OrdinalIgnoreCase)
        {
            [tileA] = new List<MapObject> { objA },
            [tileB] = new List<MapObject> { objB },
        };
        var r4 = RegionEditRouter.Build(
            Plan(View(objA, tileA, nameA, true), View(objB, tileB, nameB, true)),
            byTileAB,
            sourceTileLoaded: true);
        Check("RegionEditRouter two selected objects in different tiles -> 2 routes in composite order",
            r4.Routes.Count == 2
            && ReferenceEquals(r4.Routes[0].Object, objA)
            && ReferenceEquals(r4.Routes[1].Object, objB)
            && r4.Routes[0].TilePath == tileA
            && r4.Routes[1].TilePath == tileB
            && r4.Routes[0].Kind == EditRouteKind.Editable
            && r4.Routes[1].Kind == EditRouteKind.Editable,
            $"count={r4.Routes.Count} paths={string.Join(",", r4.Routes.Select(x => x.TilePath))}");

        // 5. Nicht-selektierte Objekte -> keine Route.
        var r5 = RegionEditRouter.Build(
            Plan(View(objA, tileA, nameA, false), View(objB, tileB, nameB, false)),
            byTileAB,
            sourceTileLoaded: true);
        Check("RegionEditRouter non-selected objects -> no routes",
            r5.Routes.Count == 0 && r5.Warnings.Count == 0,
            $"routes={r5.Routes.Count} warnings={r5.Warnings.Count}");

        // 6. Kein Treffer in objectsByTile -> Warning "source tile missing: ...".
        var missingTile = "/maps/Missing.umap";
        var r6 = RegionEditRouter.Build(
            Plan(View(objA, missingTile, "Missing", true)),
            new Dictionary<string, IReadOnlyList<MapObject>>(StringComparer.OrdinalIgnoreCase),
            sourceTileLoaded: true);
        Check("RegionEditRouter missing source tile -> warning and NeedsSourceTileLoad route",
            r6.Routes.Count == 1
            && r6.Routes[0].Kind == EditRouteKind.NeedsSourceTileLoad
            && r6.Routes[0].TilePath == missingTile
            && r6.Warnings.Count == 1
            && r6.Warnings[0] == "source tile missing: /maps/Missing.umap",
            $"kind={r6.Routes.FirstOrDefault()?.Kind} warnings={string.Join("|", r6.Warnings)}");

        // 7. Leere/null composite -> leerer Plan.
        var r7Null = RegionEditRouter.Build(null, byTileA, sourceTileLoaded: true);
        var r7Empty = RegionEditRouter.Build(
            new RegionCompositePlan(new List<CompositeObjectView>(), new List<TileCompositeStatus>(), new List<string>()),
            byTileA,
            sourceTileLoaded: true);
        var r7NullDict = RegionEditRouter.Build(Plan(View(objA, tileA, nameA, true)), null, sourceTileLoaded: true);
        Check("RegionEditRouter null/empty composite or null objectsByTile -> empty plan",
            r7Null.Routes.Count == 0 && r7Null.Warnings.Count == 0
            && r7Empty.Routes.Count == 0 && r7Empty.Warnings.Count == 0
            && r7NullDict.Routes.Count == 0 && r7NullDict.Warnings.Count == 0,
            $"null=({r7Null.Routes.Count},{r7Null.Warnings.Count}) empty=({r7Empty.Routes.Count},{r7Empty.Warnings.Count}) nullDict=({r7NullDict.Routes.Count},{r7NullDict.Warnings.Count})");

        // 8. Ref-Felder (Name/ExportIndex/ComponentExportIndex/TilePath) exakt aus dem View.
        var objRef = Obj("Renamed Thing", 77, 88);
        var r8 = RegionEditRouter.Build(Plan(View(objRef, "/maps/Ref.umap", "RefTile", true)),
            new Dictionary<string, IReadOnlyList<MapObject>>(StringComparer.OrdinalIgnoreCase)
            {
                ["/maps/Ref.umap"] = new List<MapObject> { objRef },
            },
            sourceTileLoaded: true);
        Check("RegionEditRouter ref fields exact from view/object",
            r8.Routes.Count == 1
            && r8.Routes[0].Ref.TilePath == "/maps/Ref.umap"
            && r8.Routes[0].Ref.ObjectName == "Renamed Thing"
            && r8.Routes[0].Ref.ExportIndex == 77
            && r8.Routes[0].Ref.ComponentExportIndex == 88,
            $"ref={r8.Routes.FirstOrDefault()?.Ref}");

        // 9. Determinismus: gleicher Input zweimal -> gleiche Routes.
        var detPlan = Plan(View(objA, tileA, nameA, true), View(objB, tileB, nameB, true));
        var det1 = RegionEditRouter.Build(detPlan, byTileAB, sourceTileLoaded: true);
        var det2 = RegionEditRouter.Build(detPlan, byTileAB, sourceTileLoaded: true);
        static string DescribeRoutes(EditRoutePlan p) =>
            string.Join(";", p.Routes.Select(r => $"{r.Kind}|{r.TilePath}|{r.TileName}|{r.Object.Name}|{r.Ref.TilePath}|{r.Ref.ObjectName}|{r.Ref.ExportIndex}|{r.Ref.ComponentExportIndex}|{r.Message}"))
            + "||" + string.Join(";", p.Warnings);
        Check("RegionEditRouter deterministic: same input twice -> same routes/warnings",
            DescribeRoutes(det1) == DescribeRoutes(det2)
            && det1.Routes.Count == 2,
            $"eq={DescribeRoutes(det1) == DescribeRoutes(det2)} d1={DescribeRoutes(det1)}");

        // 10. Blocked bei gelöschtem Objekt in Tile B lässt Route für Tile A unberührt (gemischter Fall).
        var deletedB = Obj("Broken", 40, 41, deleted: true);
        var byTileABDel = new Dictionary<string, IReadOnlyList<MapObject>>(StringComparer.OrdinalIgnoreCase)
        {
            [tileA] = new List<MapObject> { objA },
            [tileB] = new List<MapObject> { deletedB },
        };
        var r10 = RegionEditRouter.Build(
            Plan(View(objA, tileA, nameA, true), View(deletedB, tileB, nameB, true)),
            byTileABDel,
            sourceTileLoaded: true);
        Check("RegionEditRouter mixed case: deleted in tile B does not affect tile A route",
            r10.Routes.Count == 2
            && r10.Routes[0].Kind == EditRouteKind.Editable
            && ReferenceEquals(r10.Routes[0].Object, objA)
            && r10.Routes[0].TilePath == tileA
            && r10.Routes[1].Kind == EditRouteKind.Blocked
            && ReferenceEquals(r10.Routes[1].Object, deletedB)
            && r10.Routes[1].TilePath == tileB
            && r10.Routes[1].Message == "deleted object cannot be edited",
            $"r0={r10.Routes.ElementAtOrDefault(0)?.Kind}/{r10.Routes.ElementAtOrDefault(0)?.TilePath} r1={r10.Routes.ElementAtOrDefault(1)?.Kind}/{r10.Routes.ElementAtOrDefault(1)?.TilePath}");
    }

    private static void RegionDisplayPlannerChecks()
    {
        Console.WriteLine("RegionDisplayPlanner (pure semantics):");

        static MapObject Obj(string name, int export = 0, int comp = 0)
            => new MapObject { Name = name, ExportIndex = export, ComponentExportIndex = comp };

        static CompositeObjectView View(MapObject obj, string tilePath, string tileName, float worldX = 0f, float worldY = 0f, bool selected = false)
            => new CompositeObjectView(obj, tilePath, tileName, worldX, worldY, selected);

        static RegionCompositePlan Composite(IReadOnlyList<CompositeObjectView> views, IReadOnlyList<string>? warnings = null)
            => new RegionCompositePlan(views, new List<TileCompositeStatus>(), warnings ?? new List<string>());

        // 1. Zwei Tiles/Objekte -> ObjectsByTile korrekt gruppiert, Reihenfolge stabil.
        var a1 = Obj("A1", 1, 1);
        var b1 = Obj("B1", 2, 2);
        var a2 = Obj("A2", 3, 3);
        var views = new List<CompositeObjectView>
        {
            View(a1, "/maps/A.umap", "A_X0_Y0", 10f, 20f),
            View(b1, "/maps/B.umap", "B_X1_Y0", 30f, 40f),
            View(a2, "/maps/A.umap", "A_X0_Y0", 50f, 60f),
        };
        var plan = RegionDisplayPlanner.Build(Composite(views));
        var keys = plan.ObjectsByTile.Keys.ToList();
        var aList = plan.ObjectsByTile.TryGetValue("/maps/A.umap", out var aObjs) ? aObjs : null;
        var bList = plan.ObjectsByTile.TryGetValue("/maps/B.umap", out var bObjs) ? bObjs : null;
        Check("RegionDisplayPlanner two tiles/objects grouped by tile, order stable",
            plan.Objects.Count == 3
            && ReferenceEquals(plan.Objects[0], views[0])
            && ReferenceEquals(plan.Objects[1], views[1])
            && ReferenceEquals(plan.Objects[2], views[2])
            && keys.Count == 2
            && string.Equals(keys[0], "/maps/A.umap", StringComparison.OrdinalIgnoreCase)
            && string.Equals(keys[1], "/maps/B.umap", StringComparison.OrdinalIgnoreCase)
            && aList != null && bList != null
            && aList.Count == 2 && bList.Count == 1
            && ReferenceEquals(aList[0], a1)
            && ReferenceEquals(aList[1], a2)
            && ReferenceEquals(bList[0], b1),
            $"keys={string.Join("|", keys)} a={aList?.Count} b={bList?.Count} orderA0={aList?.FirstOrDefault()?.Name} orderA1={aList?.ElementAtOrDefault(1)?.Name}");

        // 2. Gleiche Tile-Pfade case-insensitiv -> ein Key.
        var c1 = Obj("C1", 10, 10);
        var c2 = Obj("C2", 11, 11);
        var caseViews = new List<CompositeObjectView>
        {
            View(c1, "/Maps/Case.umap", "Case", 1f, 2f),
            View(c2, "/maps/case.umap", "Case", 3f, 4f),
        };
        var casePlan = RegionDisplayPlanner.Build(Composite(caseViews));
        var caseKeys = casePlan.ObjectsByTile.Keys.ToList();
        var caseList = casePlan.ObjectsByTile.TryGetValue("/MAPS/CASE.UMAP", out var caseObjs) ? caseObjs : null;
        Check("RegionDisplayPlanner same tile path case-insensitively -> one key, both objects in order",
            caseKeys.Count == 1
            && caseList != null
            && caseList.Count == 2
            && ReferenceEquals(caseList[0], c1)
            && ReferenceEquals(caseList[1], c2)
            && casePlan.ObjectsByTile.ContainsKey("/Maps/Case.umap")
            && casePlan.ObjectsByTile.ContainsKey("/maps/case.umap"),
            $"keys={string.Join("|", caseKeys)} count={caseList?.Count}");

        // 3. Warnings kopiert, nicht aliasiert (Input-Liste ändern ändert Plan nicht).
        var warnSource = new List<string> { "w1", "w2" };
        var warnPlan = RegionDisplayPlanner.Build(Composite(new List<CompositeObjectView>(), warnSource));
        warnSource.Add("mutated");
        warnSource[0] = "changed";
        Check("RegionDisplayPlanner warnings copied, not aliased",
            warnPlan.Warnings.Count == 2
            && warnPlan.Warnings[0] == "w1"
            && warnPlan.Warnings[1] == "w2",
            $"warnings={string.Join("|", warnPlan.Warnings)}");

        // 4. Null -> leerer Plan.
        var nullPlan = RegionDisplayPlanner.Build(null);
        Check("RegionDisplayPlanner null composite -> empty plan",
            nullPlan.Objects.Count == 0
            && nullPlan.ObjectsByTile.Count == 0
            && nullPlan.Warnings.Count == 0,
            $"objs={nullPlan.Objects.Count} tiles={nullPlan.ObjectsByTile.Count} warnings={nullPlan.Warnings.Count}");

        // 5. Leere Composite -> leerer Plan.
        var emptyPlan = RegionDisplayPlanner.Build(Composite(new List<CompositeObjectView>(), new List<string>()));
        Check("RegionDisplayPlanner empty composite -> empty plan",
            emptyPlan.Objects.Count == 0
            && emptyPlan.ObjectsByTile.Count == 0
            && emptyPlan.Warnings.Count == 0,
            $"objs={emptyPlan.Objects.Count} tiles={emptyPlan.ObjectsByTile.Count} warnings={emptyPlan.Warnings.Count}");

        // 6. CompositeObjectView.WorldX/Y unverändert durchgereicht (kein Runden/Mutation) + DisplayPosition.
        var objW = Obj("W", 5, 6);
        var viewW = View(objW, "/maps/W.umap", "W", 123456.789f, -98765.4321f, selected: true);
        var planW = RegionDisplayPlanner.Build(Composite(new List<CompositeObjectView> { viewW }));
        var outW = planW.Objects[0];
        var pos = RegionDisplayPlanner.DisplayPosition(outW);
        var posNull = RegionDisplayPlanner.DisplayPosition(null);
        Check("RegionDisplayPlanner WorldX/Y passed through unchanged (no rounding/mutation) + DisplayPosition",
            planW.Objects.Count == 1
            && ReferenceEquals(outW, viewW)
            && outW.WorldX == 123456.789f
            && outW.WorldY == -98765.4321f
            && pos.X == 123456.789f
            && pos.Y == -98765.4321f
            && ReferenceEquals(outW.Object, objW)
            && outW.Selected
            && posNull.X == 0f && posNull.Y == 0f,
            $"wx={outW.WorldX} wy={outW.WorldY} pos={pos.X},{pos.Y} posNull={posNull.X},{posNull.Y} sameRef={ReferenceEquals(outW, viewW)}");
    }

    private static void RegionGridCapChecks()
    {
        Console.WriteLine("RegionGridCapPlanner (pure semantics):");

        // 1. DefaultLimit == 5000.
        Check("RegionGridCapPlanner DefaultLimit == 5000",
            RegionGridCapPlanner.DefaultLimit == 5000,
            $"default={RegionGridCapPlanner.DefaultLimit}");

        // 2. total 100000 -> Displayed 5000, Status "Grid zeigt 5.000 von 100.000" (culture-formatted).
        var cap100k = RegionGridCapPlanner.Plan(100000);
        var expected100k = $"Grid zeigt {5000.ToString("N0")} von {100000.ToString("N0")}";
        Check("RegionGridCapPlanner total 100000 -> Displayed 5000 with status",
            cap100k.Limit == 5000 && cap100k.TotalCount == 100000 && cap100k.DisplayedCount == 5000
            && cap100k.Status == expected100k,
            $"limit={cap100k.Limit} total={cap100k.TotalCount} displayed={cap100k.DisplayedCount} status='{cap100k.Status}' expected='{expected100k}'");

        // 3. total 5000 -> Displayed 5000, Status leer.
        var capEq = RegionGridCapPlanner.Plan(5000);
        Check("RegionGridCapPlanner total 5000 -> Displayed 5000, empty status",
            capEq.Limit == 5000 && capEq.TotalCount == 5000 && capEq.DisplayedCount == 5000
            && capEq.Status == string.Empty,
            $"limit={capEq.Limit} total={capEq.TotalCount} displayed={capEq.DisplayedCount} status='{capEq.Status}'");

        // 4. total 4999 -> Displayed 4999, Status leer.
        var cap4999 = RegionGridCapPlanner.Plan(4999);
        Check("RegionGridCapPlanner total 4999 -> Displayed 4999, empty status",
            cap4999.Limit == 5000 && cap4999.TotalCount == 4999 && cap4999.DisplayedCount == 4999
            && cap4999.Status == string.Empty,
            $"limit={cap4999.Limit} total={cap4999.TotalCount} displayed={cap4999.DisplayedCount} status='{cap4999.Status}'");

        // 5. total 0/negativ -> Displayed 0, Status leer (rule 2: safeTotal <= limit, default behavior; no cap hint).
        var cap0 = RegionGridCapPlanner.Plan(0);
        var capNeg = RegionGridCapPlanner.Plan(-5);
        Check("RegionGridCapPlanner total 0/negative -> Displayed 0, empty status",
            cap0.Limit == 5000 && cap0.TotalCount == 0 && cap0.DisplayedCount == 0 && cap0.Status == string.Empty
            && capNeg.Limit == 5000 && capNeg.TotalCount == 0 && capNeg.DisplayedCount == 0 && capNeg.Status == string.Empty,
            $"zero=({cap0.TotalCount},{cap0.DisplayedCount},'{cap0.Status}') neg=({capNeg.TotalCount},{capNeg.DisplayedCount},'{capNeg.Status}')");

        // 6. custom limit 10/total 25 -> Displayed 10, Status "Grid zeigt 10 von 25".
        var capCustom = RegionGridCapPlanner.Plan(25, 10);
        var expectedCustom = $"Grid zeigt {10.ToString("N0")} von {25.ToString("N0")}";
        Check("RegionGridCapPlanner custom limit 10/total 25 -> Displayed 10 with status",
            capCustom.Limit == 10 && capCustom.TotalCount == 25 && capCustom.DisplayedCount == 10
            && capCustom.Status == expectedCustom,
            $"limit={capCustom.Limit} total={capCustom.TotalCount} displayed={capCustom.DisplayedCount} status='{capCustom.Status}' expected='{expectedCustom}'");
    }

    private static void GridRowCapPlannerChecks()
    {
        Console.WriteLine("GridRowCapPlanner (pure semantics):");

        // 1. DefaultLimit == 5000.
        Check("GridRowCapPlanner DefaultLimit == 5000",
            GridRowCapPlanner.DefaultLimit == 5000,
            $"default={GridRowCapPlanner.DefaultLimit}");

        // 2. total 100000 -> Displayed 5000, Status "Grid zeigt 5.000 von 100.000" (culture-formatted).
        var cap100k = GridRowCapPlanner.Plan(100000);
        var expected100k = $"Grid zeigt {5000.ToString("N0")} von {100000.ToString("N0")}";
        Check("GridRowCapPlanner total 100000 -> Displayed 5000 with status",
            cap100k.Limit == 5000 && cap100k.TotalCount == 100000 && cap100k.DisplayedCount == 5000
            && cap100k.Status == expected100k,
            $"limit={cap100k.Limit} total={cap100k.TotalCount} displayed={cap100k.DisplayedCount} status='{cap100k.Status}' expected='{expected100k}'");

        // 3. total 5000 -> Displayed 5000, Status leer.
        var capEq = GridRowCapPlanner.Plan(5000);
        Check("GridRowCapPlanner total 5000 -> Displayed 5000, empty status",
            capEq.Limit == 5000 && capEq.TotalCount == 5000 && capEq.DisplayedCount == 5000
            && capEq.Status == string.Empty,
            $"limit={capEq.Limit} total={capEq.TotalCount} displayed={capEq.DisplayedCount} status='{capEq.Status}'");

        // 4. total 4999 -> Displayed 4999, Status leer.
        var cap4999 = GridRowCapPlanner.Plan(4999);
        Check("GridRowCapPlanner total 4999 -> Displayed 4999, empty status",
            cap4999.Limit == 5000 && cap4999.TotalCount == 4999 && cap4999.DisplayedCount == 4999
            && cap4999.Status == string.Empty,
            $"limit={cap4999.Limit} total={cap4999.TotalCount} displayed={cap4999.DisplayedCount} status='{cap4999.Status}'");

        // 5. total 0/negativ -> Displayed 0, Status leer.
        var cap0 = GridRowCapPlanner.Plan(0);
        var capNeg = GridRowCapPlanner.Plan(-5);
        Check("GridRowCapPlanner total 0/negative -> Displayed 0, empty status",
            cap0.Limit == 5000 && cap0.TotalCount == 0 && cap0.DisplayedCount == 0 && cap0.Status == string.Empty
            && capNeg.Limit == 5000 && capNeg.TotalCount == 0 && capNeg.DisplayedCount == 0 && capNeg.Status == string.Empty,
            $"zero=({cap0.TotalCount},{cap0.DisplayedCount},'{cap0.Status}') neg=({capNeg.TotalCount},{capNeg.DisplayedCount},'{capNeg.Status}')");

        // 6. custom limit 10/total 25 -> Displayed 10, Status "Grid zeigt 10 von 25".
        var capCustom = GridRowCapPlanner.Plan(25, 10);
        var expectedCustom = $"Grid zeigt {10.ToString("N0")} von {25.ToString("N0")}";
        Check("GridRowCapPlanner custom limit 10/total 25 -> Displayed 10 with status",
            capCustom.Limit == 10 && capCustom.TotalCount == 25 && capCustom.DisplayedCount == 10
            && capCustom.Status == expectedCustom,
            $"limit={capCustom.Limit} total={capCustom.TotalCount} displayed={capCustom.DisplayedCount} status='{capCustom.Status}' expected='{expectedCustom}'");
    }

    private static void RegionStabilityPlannerChecks()
    {
        Console.WriteLine("RegionStabilityPlanner (pure semantics):");

        static MapObject Obj(string name) => new MapObject { Name = name };
        static CompositeObjectView View(MapObject obj, float worldX, float worldY)
            => new CompositeObjectView(obj, "/maps/T.umap", "T", worldX, worldY, false);

        // 1. regionMode=true, cancelled=false, disposed=false, loadInProgress=false, 2 gültige Views
        var ok = RegionStabilityPlanner.Evaluate(
            regionMode: true, cancelled: false, disposed: false, loadInProgress: false,
            new List<CompositeObjectView> { View(Obj("A"), 1f, 2f), View(Obj("B"), 3f, 4f) });
        Check("RegionStabilityPlanner active region, 2 finite views -> publish allowed, skipped 0, empty status",
            ok.PublishAllowed && ok.SkippedNonFinite == 0 && ok.Status == string.Empty,
            $"publish={ok.PublishAllowed} skipped={ok.SkippedNonFinite} status='{ok.Status}'");

        // 2. regionMode=false -> PublishAllowed=false.
        var notRegion = RegionStabilityPlanner.Evaluate(
            regionMode: false, cancelled: false, disposed: false, loadInProgress: false,
            new List<CompositeObjectView> { View(Obj("A"), 1f, 2f) });
        Check("RegionStabilityPlanner regionMode=false -> publish blocked",
            !notRegion.PublishAllowed,
            $"publish={notRegion.PublishAllowed} skipped={notRegion.SkippedNonFinite} status='{notRegion.Status}'");

        // 3. cancelled=true -> false.
        var cancelled = RegionStabilityPlanner.Evaluate(
            regionMode: true, cancelled: true, disposed: false, loadInProgress: false,
            new List<CompositeObjectView> { View(Obj("A"), 1f, 2f) });
        Check("RegionStabilityPlanner cancelled=true -> publish blocked",
            !cancelled.PublishAllowed,
            $"publish={cancelled.PublishAllowed}");

        // 4. disposed=true -> false.
        var disposed = RegionStabilityPlanner.Evaluate(
            regionMode: true, cancelled: false, disposed: true, loadInProgress: false,
            new List<CompositeObjectView> { View(Obj("A"), 1f, 2f) });
        Check("RegionStabilityPlanner disposed=true -> publish blocked",
            !disposed.PublishAllowed,
            $"publish={disposed.PublishAllowed}");

        // 5. loadInProgress=true -> false.
        var inProgress = RegionStabilityPlanner.Evaluate(
            regionMode: true, cancelled: false, disposed: false, loadInProgress: true,
            new List<CompositeObjectView> { View(Obj("A"), 1f, 2f) });
        Check("RegionStabilityPlanner loadInProgress=true -> publish blocked",
            !inProgress.PublishAllowed,
            $"publish={inProgress.PublishAllowed}");

        // 6. 3 Views, 1 mit NaN -> Skipped=1, Status enthält „1“.
        var withNaN = RegionStabilityPlanner.Evaluate(
            regionMode: true, cancelled: false, disposed: false, loadInProgress: false,
            new List<CompositeObjectView>
            {
                View(Obj("A"), 1f, 2f),
                View(Obj("B"), float.NaN, 4f),
                View(Obj("C"), 5f, 6f),
            });
        Check("RegionStabilityPlanner 3 views with 1 NaN -> skipped 1, status contains '1'",
            withNaN.PublishAllowed && withNaN.SkippedNonFinite == 1 && withNaN.Status.Contains("1"),
            $"publish={withNaN.PublishAllowed} skipped={withNaN.SkippedNonFinite} status='{withNaN.Status}'");

        // 7. null Views -> Skipped=0, Status leer, PublishAllowed korrekt.
        var nullViews = RegionStabilityPlanner.Evaluate(
            regionMode: true, cancelled: false, disposed: false, loadInProgress: false,
            null);
        Check("RegionStabilityPlanner null views -> skipped 0, empty status, publish allowed by flags",
            nullViews.PublishAllowed && nullViews.SkippedNonFinite == 0 && nullViews.Status == string.Empty,
            $"publish={nullViews.PublishAllowed} skipped={nullViews.SkippedNonFinite} status='{nullViews.Status}'");
    }

    private static void AppDataPathPlannerChecks()
    {
        Console.WriteLine("AppDataPathPlanner (pure semantics):");

        string localDir = @"C:\Users\Test\AppData\Local";
        string baseDir = @"C:\Program Files\Game";
        string file = "bgcalib_override.json";
        string expectedLocal = Path.Combine(localDir, AppDataPathPlanner.AppFolder, file);
        string basePath = Path.Combine(baseDir, file);

        // 1. vorhandene Local-Datei -> Path=local, Migrate=false, Reason "existing-local".
        var existingLocal = AppDataPathPlanner.Resolve(localDir, baseDir, file, p => string.Equals(p, expectedLocal, StringComparison.OrdinalIgnoreCase));
        Check("AppDataPathPlanner existing local -> local path, no migrate, existing-local",
            existingLocal.Path == expectedLocal && existingLocal.MigrateFromBaseDirectory == false && existingLocal.Reason == "existing-local",
            $"path={existingLocal.Path} migrate={existingLocal.MigrateFromBaseDirectory} reason={existingLocal.Reason}");

        // 2. nur Base-Datei -> Path=local, Migrate=true, Reason "migrate-from-base".
        var onlyBase = AppDataPathPlanner.Resolve(localDir, baseDir, file, p => string.Equals(p, basePath, StringComparison.OrdinalIgnoreCase));
        Check("AppDataPathPlanner only base exists -> local path, migrate=true, migrate-from-base",
            onlyBase.Path == expectedLocal && onlyBase.MigrateFromBaseDirectory == true && onlyBase.Reason == "migrate-from-base",
            $"path={onlyBase.Path} migrate={onlyBase.MigrateFromBaseDirectory} reason={onlyBase.Reason}");

        // 3. keine Datei -> Path=local, Migrate=false, Reason "new-local".
        var none = AppDataPathPlanner.Resolve(localDir, baseDir, file, _ => false);
        Check("AppDataPathPlanner no file exists -> local path, no migrate, new-local",
            none.Path == expectedLocal && none.MigrateFromBaseDirectory == false && none.Reason == "new-local",
            $"path={none.Path} migrate={none.MigrateFromBaseDirectory} reason={none.Reason}");

        // 4. beide vorhanden -> local gewinnt, kein Migrate.
        var both = AppDataPathPlanner.Resolve(localDir, baseDir, file, p =>
            string.Equals(p, expectedLocal, StringComparison.OrdinalIgnoreCase) || string.Equals(p, basePath, StringComparison.OrdinalIgnoreCase));
        Check("AppDataPathPlanner both exist -> local wins, no migrate",
            both.Path == expectedLocal && both.MigrateFromBaseDirectory == false && both.Reason == "existing-local",
            $"path={both.Path} migrate={both.MigrateFromBaseDirectory} reason={both.Reason}");

        // 5. null/leer Inputs -> kein Throw, lokaler Pfad, Reason "new-local".
        string? nullDir = null;
        string? empty = "";
        var nullInputs = AppDataPathPlanner.Resolve(nullDir!, empty!, null!, null!);
        var emptyInputs = AppDataPathPlanner.Resolve("", "", "", _ => false);
        Check("AppDataPathPlanner null/empty inputs -> no throw, local-style path, new-local",
            nullInputs.MigrateFromBaseDirectory == false && nullInputs.Reason == "new-local"
            && emptyInputs.MigrateFromBaseDirectory == false && emptyInputs.Reason == "new-local"
            && emptyInputs.Path != null,
            $"null=({nullInputs.Path},{nullInputs.MigrateFromBaseDirectory},{nullInputs.Reason}) empty=({emptyInputs.Path},{emptyInputs.MigrateFromBaseDirectory},{emptyInputs.Reason})");
    }

    private static void AesKeyValidatorChecks()
    {
        Console.WriteLine("AesKeyValidator (pure semantics):");

        // 6. 64 gültige Hex-Zeichen -> true.
        var valid = "0123456789abcdefABCDEF0123456789abcdefABCDEF0123456789abcdefABCD";
        Check("AesKeyValidator 64 valid hex chars -> true",
            AesKeyValidator.IsValidHex64(valid) == true && valid.Length == 64,
            $"len={valid.Length} result={AesKeyValidator.IsValidHex64(valid)}");

        // 7. 63/65/ungültiges Zeichen/null -> false.
        var len63 = new string('a', 63);
        var len65 = new string('a', 65);
        var badChar = new string('a', 63) + "Z";
        Check("AesKeyValidator 63/65/invalid/null/empty -> false",
            AesKeyValidator.IsValidHex64(len63) == false
            && AesKeyValidator.IsValidHex64(len65) == false
            && AesKeyValidator.IsValidHex64(badChar) == false
            && AesKeyValidator.IsValidHex64(null) == false
            && AesKeyValidator.IsValidHex64(string.Empty) == false,
            $"63={AesKeyValidator.IsValidHex64(len63)} 65={AesKeyValidator.IsValidHex64(len65)} bad={AesKeyValidator.IsValidHex64(badChar)} null={AesKeyValidator.IsValidHex64(null)} empty={AesKeyValidator.IsValidHex64(string.Empty)}");
    }

    private static void UmapPatchInputChecks()
    {
        Console.WriteLine("UmapPatcher non-finite input guard (pure semantics):");

        // 8. PatchLocation mit NaN replacement -> Error gesetzt, Daten unverändert; finite Replacement weiterhin OK.
        static (byte[] Data, MapObject Obj) BuildObj(float x, float y, float z)
        {
            var data = new byte[64];
            BitConverter.GetBytes(x).CopyTo(data, 16);
            BitConverter.GetBytes(y).CopyTo(data, 20);
            BitConverter.GetBytes(z).CopyTo(data, 24);
            var obj = new MapObject
            {
                Name = "TestActor",
                HasTransform = true,
                X = x, Y = y, Z = z,
                OrigX = x, OrigY = y, OrigZ = z,
                ComponentSerialOffset = 16,
                ComponentSerialSize = 12,
            };
            return (data, obj);
        }

        var (nanData, nanObj) = BuildObj(100f, 200f, 300f);
        var nanBefore = (byte[])nanData.Clone();
        var nanRes = UmapPatcher.PatchLocation(nanData, nanObj, float.NaN, 0f);

        var (infData, infObj) = BuildObj(100f, 200f, 300f);
        var infBefore = (byte[])infData.Clone();
        var infRes = UmapPatcher.PatchLocation(infData, infObj, 1f, float.PositiveInfinity);

        var (okData, okObj) = BuildObj(100f, 200f, 300f);
        var okRes = UmapPatcher.PatchLocation(okData, okObj, 111f, 222f, 333f);

        Check("UmapPatcher.PatchLocation NaN/Inf -> error + data unchanged; finite replacement still applies",
            !string.IsNullOrEmpty(nanRes.Error) && nanRes.Hits == 0 && nanData.SequenceEqual(nanBefore)
            && !string.IsNullOrEmpty(infRes.Error) && infRes.Hits == 0 && infData.SequenceEqual(infBefore)
            && string.IsNullOrEmpty(okRes.Error) && okRes.Hits == 1
            && Math.Abs(BitConverter.ToSingle(okData, 16) - 111f) < 0.001f
            && Math.Abs(BitConverter.ToSingle(okData, 20) - 222f) < 0.001f
            && Math.Abs(BitConverter.ToSingle(okData, 24) - 333f) < 0.001f,
            $"nanErr='{nanRes.Error}' nanUnchanged={nanData.SequenceEqual(nanBefore)} infErr='{infRes.Error}' infUnchanged={infData.SequenceEqual(infBefore)} okErr='{okRes.Error}' okHits={okRes.Hits} okXYZ=({BitConverter.ToSingle(okData, 16)},{BitConverter.ToSingle(okData, 20)},{BitConverter.ToSingle(okData, 24)})");
    }

    private static void MeshCachePolicyPlannerChecks()
    {
        Console.WriteLine("MeshCachePolicyPlanner (pure semantics):");

        // 1. max=100, existing 30+20, incoming 40 -> Accept, keine Eviction, Resulting=90.
        var r1 = MeshCachePolicyPlanner.Plan(
            new List<MeshCacheEntry>
            {
                new("a", 30, 1),
                new("b", 20, 2),
            },
            incomingBytes: 40,
            maxBytes: 100,
            nowTicks: 10);
        Check("MeshCachePolicyPlanner fits -> accept, no eviction, resulting=90",
            r1.Accept && r1.EvictKeys.Count == 0 && r1.ResultingBytes == 90,
            $"accept={r1.Accept} evict=[{string.Join(",", r1.EvictKeys)}] resulting={r1.ResultingBytes}");

        // 2. max=100, existing A=30 (ticks 1), B=40 (ticks 2), incoming 50 -> Evict A, Resulting=90.
        var r2 = MeshCachePolicyPlanner.Plan(
            new List<MeshCacheEntry>
            {
                new("A", 30, 1),
                new("B", 40, 2),
            },
            incomingBytes: 50,
            maxBytes: 100,
            nowTicks: 10);
        Check("MeshCachePolicyPlanner over budget -> evict oldest A, resulting=90",
            r2.Accept && r2.EvictKeys.Count == 1 && r2.EvictKeys[0] == "A" && r2.ResultingBytes == 90,
            $"accept={r2.Accept} evict=[{string.Join(",", r2.EvictKeys)}] resulting={r2.ResultingBytes}");

        // 3. max=100, incoming 120 -> Accept=false, keine Evict.
        var r3 = MeshCachePolicyPlanner.Plan(
            new List<MeshCacheEntry> { new("A", 10, 1) },
            incomingBytes: 120,
            maxBytes: 100,
            nowTicks: 10);
        Check("MeshCachePolicyPlanner incoming too big -> reject, no eviction",
            !r3.Accept && r3.EvictKeys.Count == 0 && r3.ResultingBytes == 0,
            $"accept={r3.Accept} evict=[{string.Join(",", r3.EvictKeys)}] resulting={r3.ResultingBytes}");

        // 4. Tie-Breaker: gleiche ticks, Keys "b"/"a" -> "a" zuerst evictet.
        var r4 = MeshCachePolicyPlanner.Plan(
            new List<MeshCacheEntry>
            {
                new("b", 30, 5),
                new("a", 30, 5),
            },
            incomingBytes: 60,
            maxBytes: 100,
            nowTicks: 10);
        Check("MeshCachePolicyPlanner tie-breaker -> evict 'a' before 'b' (Ordinal)",
            r4.Accept && r4.EvictKeys.Count == 1 && r4.EvictKeys[0] == "a" && r4.ResultingBytes == 90,
            $"accept={r4.Accept} evict=[{string.Join(",", r4.EvictKeys)}] resulting={r4.ResultingBytes}");

        // 5. max<=0/negative incoming -> Accept=false, leere Evict.
        var r5a = MeshCachePolicyPlanner.Plan(new List<MeshCacheEntry> { new("A", 1, 1) }, 1, 0, 10);
        var r5b = MeshCachePolicyPlanner.Plan(new List<MeshCacheEntry> { new("A", 1, 1) }, 1, -5, 10);
        var r5c = MeshCachePolicyPlanner.Plan(new List<MeshCacheEntry> { new("A", 1, 1) }, -1, 100, 10);
        Check("MeshCachePolicyPlanner invalid max/incoming -> reject, empty evict",
            !r5a.Accept && r5a.EvictKeys.Count == 0 && r5a.ResultingBytes == 0
            && !r5b.Accept && r5b.EvictKeys.Count == 0 && r5b.ResultingBytes == 0
            && !r5c.Accept && r5c.EvictKeys.Count == 0 && r5c.ResultingBytes == 0,
            $"max0=({r5a.Accept},{r5a.EvictKeys.Count},{r5a.ResultingBytes}) maxNeg=({r5b.Accept},{r5b.EvictKeys.Count},{r5b.ResultingBytes}) inNeg=({r5c.Accept},{r5c.EvictKeys.Count},{r5c.ResultingBytes})");

        // 6. leere entries, incoming<=max -> Accept=true, keine Evict, Resulting=incoming.
        var r6 = MeshCachePolicyPlanner.Plan(new List<MeshCacheEntry>(), incomingBytes: 50, maxBytes: 100, nowTicks: 10);
        Check("MeshCachePolicyPlanner empty entries, fits -> accept, no eviction, resulting=incoming",
            r6.Accept && r6.EvictKeys.Count == 0 && r6.ResultingBytes == 50,
            $"accept={r6.Accept} evict=[{string.Join(",", r6.EvictKeys)}] resulting={r6.ResultingBytes}");
    }

    private static void AccessibilityPolicyPlannerChecks()
    {
        Console.WriteLine("AccessibilityPolicyPlanner (pure semantics):");

        // 1. Mnemonic + Ellipsis entfernen.
        Check("AccessibilityPolicyPlanner.Normalize: '&Auto-Fit…' -> 'Auto-Fit'",
            AccessibilityPolicyPlanner.Normalize("&Auto-Fit\u2026") == "Auto-Fit",
            $"got='{AccessibilityPolicyPlanner.Normalize("&Auto-Fit\u2026")}'");

        // 2. ForControl null/leer -> leer/null; normaler Text + Tooltip.
        var cNull = AccessibilityPolicyPlanner.ForControl(null, null);
        var cTip = AccessibilityPolicyPlanner.ForControl("&Speichern", "Tipp");
        var cEmptyTip = AccessibilityPolicyPlanner.ForControl("X", "  ");
        Check("AccessibilityPolicyPlanner.ForControl: null/leer und Tooltip-Mapping",
            cNull.Name == string.Empty && cNull.Description == null
            && cTip.Name == "Speichern" && cTip.Description == "Tipp"
            && cEmptyTip.Description == null,
            $"null=({cNull.Name},{cNull.Description}) tip=({cTip.Name},{cTip.Description}) emptyTip=({cEmptyTip.Name},{cEmptyTip.Description})");

        // 3. ForToggle aktiv/inaktiv.
        var tOn = AccessibilityPolicyPlanner.ForToggle("Raster", true);
        var tOff = AccessibilityPolicyPlanner.ForToggle("Raster", false);
        Check("AccessibilityPolicyPlanner.ForToggle: aktiv markiert, inaktiv nicht",
            tOn.Name == "Raster (aktiv)" && tOff.Name == "Raster",
            $"on='{tOn.Name}' off='{tOff.Name}'");

        // 4. ForToggle mit activeHint -> Description gesetzt.
        var tHint = AccessibilityPolicyPlanner.ForToggle("&3D", true, "3D-Ansicht umschalten");
        var tHintOff = AccessibilityPolicyPlanner.ForToggle("&3D", false, "3D-Ansicht umschalten");
        Check("AccessibilityPolicyPlanner.ForToggle: activeHint wird als Description gesetzt",
            tHint.Description == "3D-Ansicht umschalten" && tHintOff.Description == "3D-Ansicht umschalten" && tHint.Name == "3D (aktiv)",
            $"on=({tHint.Name},{tHint.Description}) off=({tHintOff.Name},{tHintOff.Description})");

        // 5. ForFavorite.
        var fav = AccessibilityPolicyPlanner.ForFavorite("Karte A", true);
        var notFav = AccessibilityPolicyPlanner.ForFavorite("Karte A", false);
        Check("AccessibilityPolicyPlanner.ForFavorite: Stern/Description nur bei Favorit",
            fav.Name == "\u2605 Karte A" && fav.Description == "Favorit"
            && notFav.Name == "Karte A" && notFav.Description == null,
            $"fav=({fav.Name},{fav.Description}) notFav=({notFav.Name},{notFav.Description})");

        // 6. Determinismus/Leer.
        var nEmpty = AccessibilityPolicyPlanner.Normalize("");
        var nDots = AccessibilityPolicyPlanner.Normalize("...");
        var nTrim = AccessibilityPolicyPlanner.Normalize("  &A  ");
        var nTrim2 = AccessibilityPolicyPlanner.Normalize("  &A  ");
        Check("AccessibilityPolicyPlanner.Normalize: leer/...'/'  &A  ' deterministisch",
            nEmpty == string.Empty && nDots == string.Empty && nTrim == "A" && nTrim2 == nTrim,
            $"empty='{nEmpty}' dots='{nDots}' trim='{nTrim}' trim2='{nTrim2}'");
    }

    private static void StatusSeverityPlannerChecks()
    {
        Console.WriteLine("StatusSeverityPlanner (pure semantics):");

        var info = StatusSeverityPlanner.ForeColor(StatusSeverity.Info);
        var warn = StatusSeverityPlanner.ForeColor(StatusSeverity.Warn);
        var error = StatusSeverityPlanner.ForeColor(StatusSeverity.Error);

        Check("StatusSeverityPlanner.ForeColor: Info/Warn/Error sind unterschiedlich",
            info != warn && warn != error && info != error,
            $"info={info} warn={warn} error={error}");

        Check("StatusSeverityPlanner.ForeColor(Error) == IndianRed",
            error == System.Drawing.Color.IndianRed,
            $"error={error}");

        Check("StatusSeverityPlanner.ForeColor(Warn) == Goldenrod",
            warn == System.Drawing.Color.Goldenrod,
            $"warn={warn}");

        var info2 = StatusSeverityPlanner.ForeColor(StatusSeverity.Info);
        var warn2 = StatusSeverityPlanner.ForeColor(StatusSeverity.Warn);
        var error2 = StatusSeverityPlanner.ForeColor(StatusSeverity.Error);
        Check("StatusSeverityPlanner.ForeColor: deterministisch",
            info == info2 && warn == warn2 && error == error2,
            $"info2={info2} warn2={warn2} error2={error2}");
    }

    private static void TreeViewExpansionPlannerChecks()
    {
        Console.WriteLine("TreeViewExpansionPlanner (pure semantics):");

        Check("BuildPath(null, Region A, 0) -> Region A",
            TreeViewExpansionPlanner.BuildPath(null, "Region A", 0) == "Region A",
            TreeViewExpansionPlanner.BuildPath(null, "Region A", 0));

        Check("BuildPath(Region A, Tile 1, 2) -> Region A/Tile 1",
            TreeViewExpansionPlanner.BuildPath("Region A", "Tile 1", 2) == "Region A/Tile 1",
            TreeViewExpansionPlanner.BuildPath("Region A", "Tile 1", 2));

        Check("BuildPath mit leerem Name -> Fallback #2",
            TreeViewExpansionPlanner.BuildPath(null, "  ", 2) == "#2",
            TreeViewExpansionPlanner.BuildPath(null, "  ", 2));

        var set = TreeViewExpansionPlanner.ToSet(new[] { "a", "b", "a" });
        Check("ToSet([a,b,a]) -> {a,b}",
            set.Count == 2 && set.Contains("a") && set.Contains("b"),
            $"count={set.Count} a={set.Contains("a")} b={set.Contains("b")}");
    }
    private static void EditJournalChecks()
    {
        Console.WriteLine("EditJournal (pure semantics):");
        var dir = Path.Combine(Path.GetTempPath(), "sod2-char-journal-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "edits.json");
        try
        {
            // missing -> empty
            var missing = EditJournal.Load(Path.Combine(dir, "nope.json"));
            Check("EditJournal.Load missing -> empty", missing.Entries.Count == 0, $"count={missing.Entries.Count}");

            // corrupt -> empty
            File.WriteAllText(path, "{ not json");
            var corrupt = EditJournal.Load(path);
            Check("EditJournal.Load corrupt -> empty", corrupt.Entries.Count == 0, $"count={corrupt.Entries.Count}");

            // roundtrip
            File.Delete(path);
            var now = new DateTime(2026, 12, 1, 13, 5, 7, DateTimeKind.Utc);
            var e = new EditJournalEntry
            {
                MapPath = "m.umap", ObjectName = "Obj", Kind = "move",
                Original = new EditJournalTransform { X = 1, Y = 2, Z = 3, QX = 0, QY = 0, QZ = 0, QW = 1, SX = 1, SY = 1, SZ = 1 },
                Target = new EditJournalTransform { X = 10, Y = 20, Z = 30, QX = 0, QY = 0, QZ = 0, QW = 1, SX = 2, SY = 2, SZ = 2 },
                TimestampUtc = now,
            };
            EditJournal.Save(path, new EditJournal { Entries = new List<EditJournalEntry> { e } });
            var loaded = EditJournal.Load(path);
            Check("EditJournal Save/Load roundtrip",
                loaded.Entries.Count == 1
                && loaded.Entries[0].ObjectName == "Obj"
                && loaded.Entries[0].Target.X == 10f && loaded.Entries[0].Original.Z == 3f,
                $"count={loaded.Entries.Count}");

            // EntriesFor filters by MapPath
            var e2 = new EditJournalEntry { MapPath = "other.umap", ObjectName = "X", Kind = "delete", TimestampUtc = now };
            EditJournal.Append(path, new[] { e2 });
            var forMap = EditJournal.EntriesFor(loaded.Entries.Concat(new[] { e2 }).ToList(), "m.umap");
            Check("EditJournal.EntriesFor filters by MapPath",
                forMap.Count == 1 && forMap[0].MapPath == "m.umap",
                $"count={forMap.Count}");

            // MergeEntries dedupe: newer wins
            var oldEntry = new EditJournalEntry { MapPath = "m.umap", ObjectName = "Obj", Kind = "move", Target = new EditJournalTransform { X = 5 }, TimestampUtc = now };
            var newEntry = new EditJournalEntry { MapPath = "m.umap", ObjectName = "Obj", Kind = "move", Target = new EditJournalTransform { X = 9 }, TimestampUtc = now.AddMinutes(1) };
            var merged = EditJournal.MergeEntries(new[] { oldEntry }, new[] { newEntry });
            Check("EditJournal.MergeEntries dedup newer wins",
                merged.Count == 1 && merged[0].Target.X == 9f,
                $"count={merged.Count} x={merged[0].Target.X}");

            // corrupt on disk -> empty after Append? Append loads empty and saves merged
            File.WriteAllText(path, "{ bad");
            EditJournal.Append(path, new[] { e });
            var after = EditJournal.Load(path);
            Check("EditJournal.Append recovers from corrupt file",
                after.Entries.Count == 1,
                $"count={after.Entries.Count}");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}

