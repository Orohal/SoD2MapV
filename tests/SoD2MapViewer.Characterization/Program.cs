// Characterization tests: record CURRENT behaviour before refactoring MainForm.
// These are golden-master checks, not aspirational tests — do not "improve" them
// during the extraction. Exit code 0 = all recorded behaviour still holds.
using System.Drawing;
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

    private static int Main()
    {
        Console.WriteLine("SoD2MapV Characterization");
        Console.WriteLine();

        PakGolden();
        GvasGolden();
        MalformedInputs();
        SessionGolden();
        UpdateGolden();
        ExtractedServicesChecks();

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
        var data = new byte[40];
        BitConverter.GetBytes(1f).CopyTo(data, 4);
        BitConverter.GetBytes(2f).CopyTo(data, 8);
        BitConverter.GetBytes(3f).CopyTo(data, 12);
        for (var i = 24; i < 36; i++) data[i] = 0x7f;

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
            ComponentSerialOffset = 24, ComponentSerialSize = 12, Deleted = true,
        };
        var applied = UmapEditPatchService.ApplyEdits(data, new[] { moved, deleted }, Array.Empty<MapObject>());
        var erased = data.AsSpan(24, 12).ToArray().All(b => b == 0);

        var noTransform = new MapObject { Name = "NoTransform", Edited = true };
        var failed = UmapEditPatchService.ApplyEdits(new byte[16], new[] { noTransform }, Array.Empty<MapObject>());
        Check("UmapEditPatchService.ApplyEdits edited/deleted patch + failure",
            applied.Carried == 0 && applied.Failures.Count == 0 && applied.Warnings.Count == 0
            && BitConverter.ToSingle(data, 4) == 10f && BitConverter.ToSingle(data, 8) == 20f
            && BitConverter.ToSingle(data, 12) == 30f && erased
            && failed.Failures.Count == 1 && failed.Failures[0].Contains("no transform", StringComparison.Ordinal),
            $"carried={applied.Carried} failures={applied.Failures.Count} warnings={applied.Warnings.Count} " +
            $"erased={erased} bad={failed.Failures.Count}");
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
}
