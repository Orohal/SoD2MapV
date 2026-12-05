namespace SoD2MapViewer;

internal static class Program
{
    private const string DefaultGameDir = @"D:\Games\State of Decay 2\StateOfDecay2";

    [STAThread]
    static int Main(string[] args)
    {
        // headless smoke test: SoD2MapViewer.exe --smoke "D:\Games\State of Decay 2\StateOfDecay2"
        if (args.Length >= 1 && args[0] == "--diag")
        {
            try
            {
                return Diag.Run(args.Length > 1 ? args[1] : DefaultGameDir,
                    args.Length > 2 ? args[2] : "StateOfDecay2/Content/maps/trumbull_valley/trumbull_valley/trumbull_valley_x0_y0.umap");
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--smoke-all")
        {
            try
            {
                return Smoke.RunAll(args.Length > 1 ? args[1] : DefaultGameDir);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--savescan")
        {
            try
            {
                return Savegame.ScanTransforms(
                    args.Length > 1 ? args[1] : "");
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--maptex")
        {
            try { return MapTex.Run(args.Length > 1 ? args[1..] : Array.Empty<string>()); }
            catch (Exception e) { Console.Error.WriteLine(e); return 2; }
        }
        if (args.Length >= 1 && args[0] == "--bgset")
        {
            // Usage: --bgset <regionKey> <sx> <sy> <ox> <oy>  or  --bgset <regionKey> <assetName> <sx> <sy> <ox> <oy>
            // (writes bgcalib_override.json next to the exe)
            const string usage = "usage: --bgset <region> <sx> <sy> <ox> <oy>  OR  --bgset <region> <assetName> <sx> <sy> <ox> <oy>";
            if (args.Length < 6) { Console.Error.WriteLine(usage); return 2; }
            try
            {
                var inv = System.Globalization.CultureInfo.InvariantCulture;
                static bool Num(string s, System.Globalization.NumberStyles st,
                                IFormatProvider p, out double v)
                    => double.TryParse(s, st, p, out v);

                int start = args.Length >= 7 ? 3 : 2;
                string reg = args[1], asset = args.Length >= 7 ? args[2] : "";
                double[] v = new double[4];
                for (int i = 0; i < 4; i++)
                {
                    if (!Num(args[start + i], System.Globalization.NumberStyles.Float, inv, out v[i]))
                    {
                        Console.Error.WriteLine($"[bgset] ungültige Zahl: '{args[start + i]}'");
                        Console.Error.WriteLine(usage);
                        return 2;
                    }
                }
                if (asset.Length > 0) BgCalib.SetOverride(reg, v[0], v[1], v[2], v[3], asset);
                else BgCalib.SetOverride(reg, v[0], v[1], v[2], v[3]);
                Console.WriteLine($"[bgset] {reg}{(asset.Length > 0 ? "|" + asset : "")}: " +
                                  $"sx={v[0]} sy={v[1]} ox={v[2]} oy={v[3]}  -> {BgCalib.OverridePath()}");
                return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("[bgset] " + e.Message);
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--bgrender")
        {
            try { return BgMaps.Cli(args.Length > 1 ? args[1..] : Array.Empty<string>()); }
            catch (Exception e) { Console.Error.WriteLine(e); return 2; }
        }
        if (args.Length >= 1 && args[0] == "--bgrenderasset")

        {
            try { return BgMaps.RenderAssetCli(args.Length > 1 ? args[1..] : Array.Empty<string>()); }
            catch (Exception e) { Console.Error.WriteLine(e); return 2; }
        }
        if (args.Length >= 1 && args[0] == "--meshview")
        {
            try { return MeshViewer.MeshViewCli(args.Length > 1 ? args[1..] : Array.Empty<string>()); }
            catch (Exception e) { Console.Error.WriteLine(e); return 2; }
        }
        if (args.Length >= 1 && args[0] == "--meshsearch")
        {
            try { return MeshViewer.MeshSearchCli(args.Length > 1 ? args[1..] : Array.Empty<string>()); }
            catch (Exception e) { Console.Error.WriteLine(e); return 2; }
        }
        if (args.Length >= 1 && args[0] == "--bgprops")
        {
            try { return BgMaps.PropsCli(args.Length > 1 ? args[1..] : Array.Empty<string>()); }
            catch (Exception e) { Console.Error.WriteLine(e); return 2; }
        }
        if (args.Length >= 1 && args[0] == "--bgfit")
        {
            try { return BgMaps.FitCli(args.Length > 1 ? args[1..] : Array.Empty<string>()); }
            catch (Exception e) { Console.Error.WriteLine(e); return 2; }
        }
        if (args.Length >= 1 && args[0] == "--save")
        {
            try
            {
                return Savegame.Dump(
                    args.Length > 1 ? args[1] : "",
                    args.Length > 2 ? args[2] : "");
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--saves")
        {
            var saves = Savegame.FindSavegames();
            if (saves.Length == 0) { Console.WriteLine("no savegames found"); return 1; }
            foreach (var f in saves)
            {
                var info = Savegame.ReadInfo(f.FullName);
                Console.WriteLine($"{f.FullName}");
                Console.WriteLine($"   vehicles={info?.VehicleCount ?? -1}, classes={info?.VehicleClasses.Length ?? -1}, saved={f.LastWriteTime:yyyy-MM-dd HH:mm:ss}");
            }
            return 0;
        }
        if (args.Length >= 1 && args[0] == "--fandomrender")
        {
            // fully offline render: embedded fandom basemap + parsed objects — verifies the
            // calibrated world rect of each region's basemap without touching the network
            if (args.Length < 4)
            {
                Console.Error.WriteLine("usage: --fandomrender <gameDir> <mapFilter> <outPng> [scale]");
                return 2;
            }
            try
            {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var gameDir = args[1];
            var mapFilter = args[2];
            var outPng = args[3];
            var scaleOverride = args.Length > 4 && double.TryParse(args[4], System.Globalization.NumberStyles.Float, inv, out var so) ? so : 0.0;

            var loader3 = new MapLoader();
            loader3.InitializeAsync(gameDir, new Progress<string>(_ => { })).GetAwaiter().GetResult();
            var mapPath3 = loader3.MapPaths.FirstOrDefault(p => p.Contains(mapFilter) && !p.Contains("LOD"));
            if (mapPath3 == null) { Console.Error.WriteLine($"[fandomrender] no map matching '{mapFilter}'"); return 1; }
            var model3 = MapLoader.ParseMap(loader3.Provider, mapPath3);
            var withPos3 = model3.Objects.Where(o => o.HasTransform).ToList();
            Console.WriteLine($"[fandomrender] objects={model3.Objects.Count} withPos={withPos3.Count}");
            if (withPos3.Count == 0) return 1;
            var region3 = MapRegions.FromMapPath(mapPath3) ?? MapRegions.TrumbullValley;
            var fMap3 = FandomMaps.For(region3);
            if (fMap3 == null) { Console.Error.WriteLine($"[fandomrender] no fandom map for {region3.Key}"); return 1; }
            var fan3 = FandomMaps.GetBitmap(fMap3);
            if (fan3 == null) { Console.Error.WriteLine("[fandomrender] embedded basemap decode failed"); return 1; }

            // world frame: objects (local + tile offset) ∪ fandom rect, padded
            var tileFrame3 = TileWorldProjector.FromModel(model3);
            var offX3 = tileFrame3.HasOffset ? tileFrame3.OffsetXCm : 0;
            var offY3 = tileFrame3.HasOffset ? tileFrame3.OffsetYCm : 0;
            float minX3 = withPos3.Min(o => o.X) + offX3, maxX3 = withPos3.Max(o => o.X) + offX3;
            float minY3 = withPos3.Min(o => o.Y) + offY3, maxY3 = withPos3.Max(o => o.Y) + offY3;
            Console.WriteLine($"[fandomrender] world span of objects = ({minX3 / 100:F0}..{maxX3 / 100:F0}, {minY3 / 100:F0}..{maxY3 / 100:F0}) m");
            minX3 = Math.Min(minX3, fMap3.WorldX0); maxX3 = Math.Max(maxX3, fMap3.WorldX1);
            minY3 = Math.Min(minY3, fMap3.WorldY0); maxY3 = Math.Max(maxY3, fMap3.WorldY1);
            var fanOverlap3 = !(maxX3 - fMap3.WorldX0 < 0 || fMap3.WorldX1 - minX3 < 0 || maxY3 - fMap3.WorldY0 < 0 || fMap3.WorldY1 - minY3 < 0);
            if (!fanOverlap3) Console.WriteLine("[fandomrender] WARNING: fandom rect does not overlap the object frame — calibration likely wrong");
            var pad3 = (maxX3 - minX3 + maxY3 - minY3) * 0.03f;
            var frameX3 = minX3 - pad3; var frameY3n = minY3 - pad3;
            var spanXY3 = Math.Max(maxX3 - minX3, maxY3 - minY3) + 2 * pad3;
            var scale3 = scaleOverride != 0 ? (float)scaleOverride : 3600f / spanXY3;
            var pxW3 = (int)(spanXY3 * scale3);
            if (pxW3 <= 0 || pxW3 > 16384)
            {
                Console.Error.WriteLine($"[fandomrender] ungültige Bildgröße: {pxW3}px (max 16384)");
                return 2;
            }
            using var bmp3 = new Bitmap(pxW3, pxW3);
            using var g3 = Graphics.FromImage(bmp3);
            g3.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g3.Clear(Color.FromArgb(24, 26, 34));
            // fandom image (north edge = smaller world Y → screen top)
            var fx3 = (fMap3.WorldX0 - frameX3) * scale3;
            var fy3 = (fMap3.WorldY0 - frameY3n) * scale3;
            var fw3 = (fMap3.WorldX1 - fMap3.WorldX0) * scale3;
            var fh3 = (fMap3.WorldY1 - fMap3.WorldY0) * scale3;
            Console.WriteLine($"[fandomrender] fandom rect px = ({fx3:F0},{fy3:F0}) {fw3:F0}x{fh3:F0}");
            g3.DrawImage(fan3, fx3, fy3, fw3, fh3);
            // objects
            foreach (var o in withPos3)
            {
                var X = (o.X + offX3 - frameX3) * scale3;
                var Y = (o.Y + offY3 - frameY3n) * scale3;
                g3.DrawRectangle(Pens.Lime, X - 2, Y - 2, 4, 4);
            }
            foreach (var o in withPos3.Where(o => o.Name.Contains("Base_Tiny", StringComparison.OrdinalIgnoreCase) || o.Name.Contains("parking", StringComparison.OrdinalIgnoreCase)))
            {
                var X = (o.X + offX3 - frameX3) * scale3;
                var Y = (o.Y + offY3 - frameY3n) * scale3;
                g3.FillEllipse(Brushes.Red, X - 5, Y - 5, 10, 10);
                using var f3 = new Font("Arial", 10);
                g3.DrawString(o.Name, f3, Brushes.Red, X + 6, Y);
            }
            bmp3.Save(outPng, System.Drawing.Imaging.ImageFormat.Png);
            Console.WriteLine($"[fandomrender] {outPng} ({pxW3}x{pxW3}) region={region3.Key} fandom={fMap3.Resource}");
            return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("[fandomrender] " + e.Message);
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--saveprops")
        {
            try
            {
                return Savegame.SaveProps(
                    args.Length > 1 ? args[1] : "",
                    args.Length > 2 && int.TryParse(args[2], out var di) ? di : -1,
                    args.Length > 3 ? args[3] : null,
                    args.Length > 4 ? args[4] : null);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--saveinject")
        {
            try
            {
                var ci = System.Globalization.CultureInfo.InvariantCulture;
                return Savegame.SaveInject(
                    args.Length > 1 ? args[1] : "",
                    args.Length > 2 ? args[2] : "",
                    args.Length > 3 ? int.Parse(args[3], ci) : 0,
                    args.Length > 4 ? float.Parse(args[4], ci) : 0f,
                    args.Length > 5 ? float.Parse(args[5], ci) : 0f,
                    args.Length > 6 ? float.Parse(args[6], ci) : 0f,
                    args.Length > 7 ? float.Parse(args[7], ci) : 0f,
                    args.Length > 8 ? int.Parse(args[8], ci) : 0,
                    args.Length > 9 && args[9] == "1");
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 2;
            }
        }

        if (args.Length >= 1 && args[0] == "--savedelete")
        {
            try
            {
                var list = new List<int>();
                foreach (var part in (args.Length > 3 ? args[3] : "").Split(','))
                {
                    if (part.Contains('-'))
                    {
                        var r = part.Split('-');
                        for (var i = int.Parse(r[0]); i <= int.Parse(r[1]); i++) list.Add(i);
                    }
                    else if (part.Length > 0) list.Add(int.Parse(part));
                }
                return Savegame.SaveDelete(args.Length > 1 ? args[1] : "", args.Length > 2 ? args[2] : "", list.ToArray());
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--saveclone")
        {
            try
            {
                var src = args.Length > 1 ? args[1] : "";
                if (src.Length == 0) { Console.Error.WriteLine("[saveclone] usage: --saveclone <src.sav> [dst.sav]"); return 2; }
                Savegame.CloneNewIdentity(src, args.Length > 2 ? args[2] : "");
                return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"[saveclone] FAILED: {e.Message}");
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--saveitemlist")
        {
            try
            {
                var sav = args.Length > 1 ? args[1] : "";
                if (sav.Length == 0) { Console.Error.WriteLine("[saveitemlist] usage: --saveitemlist <sav> [filter]"); return 2; }
                var filter = args.Length > 2 ? args[2] : "";
                var items = Savegame.ReadItemClasses(sav);
                var n = 0;
                foreach (var (t, c) in items)
                {
                    if (filter.Length > 0 && !t.Contains(filter, StringComparison.OrdinalIgnoreCase) && !c.Contains(filter, StringComparison.OrdinalIgnoreCase))
                        continue;
                    Console.WriteLine($"{t}\t{c}");
                    n++;
                }
                Console.Error.WriteLine($"[saveitemlist] {n} entries (of {items.Count} total)");
                return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--saveitems")
        {
            try
            {
                var ci = System.Globalization.CultureInfo.InvariantCulture;
                // --saveitems <savIn> <savOut> <survivorId|-1> <itemType> <classPath1> <stack1> [<classPath2> <stack2> ...]
                var sIn = args.Length > 1 ? args[1] : "";
                var sOut = args.Length > 2 ? args[2] : "";
                var sid = args.Length > 3 && int.TryParse(args[3], ci, out var p0) ? p0 : -1;
                var itype = args.Length > 4 ? args[4] : "";
                var rest = args.Length > 5 ? args[5..] : Array.Empty<string>();
                if (rest.Length == 0)
                {
                    Console.Error.WriteLine("[saveitems] usage: --saveitems <savIn> <savOut> <survivorId|-1> <itemType> <classPath1> <stack1> [<classPath2> <stack2> ...]");
                    return 2;
                }
                if (rest.Length % 2 != 0)
                {
                    Console.Error.WriteLine("[saveitems] error: odd number of remaining arguments (need pairs of classPath and stack)");
                    return 2;
                }
                var paths = new string[rest.Length / 2];
                var stacks = new int[rest.Length / 2];
                for (var i = 0; i < paths.Length; i++)
                {
                    paths[i] = rest[i * 2];
                    stacks[i] = int.Parse(rest[i * 2 + 1], ci);
                }
                return Savegame.SaveItems(sIn, sOut, sid, itype, paths, stacks);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--playerpos")
        {
            var pos = Savegame.GetPlayerPosition(args.Length > 1 ? args[1] : @"C:\Users\johoho\AppData\Local\StateOfDecay2\Saved");
            if (pos == null) { Console.Error.WriteLine("[playerpos] no PlayerBreadcrumbs"); return 3; }
            var (sx, sy, sz, arch) = pos.Value;
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            Console.WriteLine("[playerpos] save=" + sx.ToString("0.##", ci) + "," + sy.ToString("0.##", ci) + "," + sz.ToString("0.##", ci) + " cm  archetype=" + arch);
            return 0;
        }
        if (args.Length >= 1 && args[0] == "--levels")
        {
            try
            {
                return Smoke.Levels(
                    args.Length > 1 ? args[1] : DefaultGameDir,
                    args.Length > 2 ? args[2] : "");
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--umapinfo")
        {
            try
            {
                return UmapGen.UmapInfo(
                    args.Length > 1 ? args[1] : DefaultGameDir,
                    args.Length > 2 ? args[2] : "",
                    args.Length > 3 ? args[3] : "",
                    args.Length > 4 ? long.Parse(args[4], System.Globalization.CultureInfo.InvariantCulture) : 0,
                    args.Length > 5 ? int.Parse(args[5], System.Globalization.CultureInfo.InvariantCulture) : 0);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--umapdecode")
        {
            try
            {
                return UmapGen.UmapDecode(
                    args.Length > 1 ? args[1] : DefaultGameDir,
                    args.Length > 2 ? args[2] : "",
                    args.Length > 3 ? int.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture) : 0);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--umapsum")
        {
            try
            {
                return UmapGen.DumpSummary(
                    args.Length > 1 ? args[1] : DefaultGameDir,
                    args.Length > 2 ? args[2] : "");
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--genmap")
        {
            try
            {
                return UmapGen.GenMap(args.Length > 1 ? args[1]
                    : Path.Combine(Path.GetTempPath(), "sod2_testmap.umap"));
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--genplatform")
        {
            try
            {
                var ci = System.Globalization.CultureInfo.InvariantCulture;
                // --genplatform <out.umap> <x> <y> <z> <sizeM> [yawDeg]  (x/y/z in cm)
                if (args.Length < 6) { Console.Error.WriteLine("usage: --genplatform <out.umap> <x> <y> <z> <sizeM> [yawDeg]"); return 2; }
                float x = float.Parse(args[2], ci), y = float.Parse(args[3], ci), z = float.Parse(args[4], ci), sizeM = float.Parse(args[5], ci);
                float yaw = args.Length > 6 ? float.Parse(args[6], ci) : 0f;
                return UmapGen.GenPlatform(args[1], x, y, z, sizeM, yaw);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--insertplatform")
        {
            try
            {
                var ci = System.Globalization.CultureInfo.InvariantCulture;
                // --insertplatform <in.umap> <out.umap> <x> <y> <z> <sizeM> [yawDeg] [keepMesh] [meshOverride]
                //   keepMesh=1: keep template's original StaticMesh reference (spawn diagnostic)
                //   meshOverride: use an EXISTING import as mesh by object name (e.g. WaterPlane03)
                if (args.Length < 7) { Console.Error.WriteLine("usage: --insertplatform <in.umap> <out.umap> <x> <y> <z> <sizeM> [yawDeg] [keepMesh] [meshOverride]"); return 2; }
                float x = float.Parse(args[3], ci), y = float.Parse(args[4], ci), z = float.Parse(args[5], ci), sizeM = float.Parse(args[6], ci);
                float yaw = args.Length > 7 ? float.Parse(args[7], ci) : 0f;
                bool keepMesh = args.Length > 8 && args[8] == "1";
                string? meshOverride = args.Length > 9 ? args[9] : null;
                bool patchArray = !(args.Length > 10 && args[10] == "noArray");
                return UmapGen.InsertPlatformIntoMap(args[1], args[2], x, y, z, sizeM, yaw, keepMesh, meshOverride, patchArray);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--insertplatformpak")
        {
            try
            {
                var ci = System.Globalization.CultureInfo.InvariantCulture;
                // --insertplatformpak <in.umap> <out.pak> <x> <y> <z> <sizeM> [yawDeg] [gamePath]  (writes mod pak)
                //   gamePath: pak-entry path relative to mount point (e.g. maps/faustite/faustite/faustite_x3_y2.umap)
                //   defaults to maps/{tileName}/{tileName}.umap
                if (args.Length < 8) { Console.Error.WriteLine("usage: --insertplatformpak <in.umap> <out.pak> <x> <y> <z> <sizeM> [yawDeg] [gamePath]"); return 2; }
                float x = float.Parse(args[3], ci), y = float.Parse(args[4], ci), z = float.Parse(args[5], ci), sizeM = float.Parse(args[6], ci);
                float yaw = args.Length > 7 ? float.Parse(args[7], ci) : 0f;
                string? gamePath = args.Length > 8 ? args[8] : null;
                // temp umap
                var tmpUmap = Path.Combine(Path.GetTempPath(), "sod2mapv_inserted_" + Guid.NewGuid().ToString("N") + ".umap");
                int rc = UmapGen.InsertPlatformIntoMap(args[1], tmpUmap, x, y, z, sizeM, yaw);
                if (rc != 0) return rc;
                var data = File.ReadAllBytes(tmpUmap);
                var tileName = Path.GetFileNameWithoutExtension(args[1]);
                var pakPath = args[2];
                // derive region from tile name: everything before "_x" (e.g. faustite from faustite_x3_y2)
                string region = tileName;
                int xi = tileName.IndexOf("_x", StringComparison.Ordinal);
                if (xi > 0) region = tileName.Substring(0, xi);
                string entryPath = gamePath ?? $"maps/{region}/{region}/{tileName}.umap";
                var wr = PakWriter.Write(pakPath, "../../../StateOfDecay2/Content/",
                    new[] { new PakWriter.Entry { Path = entryPath, Data = data } });
                try { File.Delete(tmpUmap); } catch { }
                Console.WriteLine($"[insertplatformpak] pak={pakPath} size={wr.FileSize} indexOff={wr.IndexOffset} entry={entryPath}");
                return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--packumap")
        {
            try
            {
                // --packumap <in.umap> <out.pak> [gamePath]
                if (args.Length < 3) { Console.Error.WriteLine("usage: --packumap <in.umap> <out.pak> [gamePath]"); return 2; }
                var data = File.ReadAllBytes(args[1]);
                var tileName = Path.GetFileNameWithoutExtension(args[1]);
                string region = tileName;
                int xi = tileName.IndexOf("_x", StringComparison.Ordinal);
                if (xi > 0) region = tileName.Substring(0, xi);
                string entryPath = args.Length > 3 ? args[3] : $"maps/{region}/{region}/{tileName}.umap";
                var wr = PakWriter.Write(args[2], "../../../StateOfDecay2/Content/",
                    new[] { new PakWriter.Entry { Path = entryPath, Data = data } });
                Console.WriteLine($"[packumap] pak={args[2]} size={wr.FileSize} indexOff={wr.IndexOffset} entry={entryPath}");
                return 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); return 2; }
        }
        if (args.Length >= 1 && args[0] == "--patchsmc")
        {
            try
            {
                var ci = System.Globalization.CultureInfo.InvariantCulture;
                // --patchsmc <in.umap> <out.umap> <exportIndex1> <x> <y> <z> [pitch] [yaw] [roll] [sx sy sz]
                if (args.Length < 7) { Console.Error.WriteLine("usage: --patchsmc <in.umap> <out.umap> <exportIndex1> <x> <y> <z> [pitch] [yaw] [roll] [sx sy sz]"); return 2; }
                int idx = int.Parse(args[3], ci);
                float x = float.Parse(args[4], ci), y = float.Parse(args[5], ci), z = float.Parse(args[6], ci);
                float pitch = args.Length > 7 ? float.Parse(args[7], ci) : 0f;
                float yaw = args.Length > 8 ? float.Parse(args[8], ci) : 0f;
                float roll = args.Length > 9 ? float.Parse(args[9], ci) : 0f;
                float? sx = args.Length > 10 ? float.Parse(args[10], ci) : null;
                float? sy = args.Length > 11 ? float.Parse(args[11], ci) : null;
                float? sz = args.Length > 12 ? float.Parse(args[12], ci) : null;
                return UmapGen.PatchSmcTransform(args[1], args[2], idx, x, y, z, pitch, yaw, roll, sx, sy, sz);
            }
            catch (Exception e) { Console.Error.WriteLine(e); return 2; }
        }
        if (args.Length >= 1 && args[0] == "--umaproundtrip")
        {
            try
            {
                // --umaproundtrip <in.umap> <out.umap>
                if (args.Length < 3) { Console.Error.WriteLine("usage: --umaproundtrip <in.umap> <out.umap>"); return 2; }
                return UmapGen.RoundtripMap(args[1], args[2]);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--testmap")
        {
            try
            {
                return UmapGen.TestMap(args.Length > 1 ? args[1]
                    : Path.Combine(Path.GetTempPath(), "sod2_testmap.umap"),
                    args.Length > 2 ? args[2] : null);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--files")
        {
            try
            {
                return Smoke.ListFiles(
                    args.Length > 1 ? args[1] : DefaultGameDir,
                    args.Length > 2 ? args[2] : "");
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--tileinfo")
        {
            try
            {
                return Smoke.TileInfo(
                    args.Length > 1 ? args[1] : DefaultGameDir,
                    args.Length > 2 ? args[2] : "");
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--where")
        {
            try
            {
                return Smoke.Where(
                    args.Length > 1 ? args[1] : DefaultGameDir,
                    args.Length > 2 ? args[2] : "");
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--dupscan")
        {
            try
            {
                return Smoke.DupScan(
                    args.Length > 1 ? args[1] : DefaultGameDir,
                    args.Length > 2 ? args[2] : "");
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--maps")
        {
            try
            {
                return Smoke.ListMaps(
                    args.Length > 1 ? args[1] : DefaultGameDir,
                    args.Length > 2 ? args[2] : "");
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--find")
        {
            try
            {
                return Smoke.FindObjects(
                    args.Length > 1 ? args[1] : DefaultGameDir,
                    args.Length > 2 ? args[2] : "",
                    args.Length > 3 ? args[3] : "");
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--props")
        {
            try
            {
                return Smoke.DumpProps(
                    args.Length > 1 ? args[1] : DefaultGameDir,
                    args.Length > 2 ? args[2] : "",
                    args.Length > 3 ? args[3] : "");
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--strings")
        {
            try
            {
                return Smoke.Strings(
                    args.Length > 1 ? args[1] : DefaultGameDir,
                    args.Length > 2 ? args[2] : "",
                    args.Length > 3 ? args[3] : "");
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--pkg")
        {
            try
            {
                return Smoke.DumpPackage(
                    args.Length > 1 ? args[1] : DefaultGameDir,
                    args.Length > 2 ? args[2] : "",
                    args.Length > 3 ? args[3] : "");
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--list")
        {
            try
            {
                return Smoke.ListObjects(
                    args.Length > 1 ? args[1] : DefaultGameDir,
                    args.Length > 2 ? args[2] : "StateOfDecay2/Content/maps/amethyst_tiled_region_map/amethyst_region_map.umap",
                    args.Length > 3 ? args[3] : "");
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--patchtest")
        {
            try
            {
                return Smoke.PatchTest(
                    args.Length > 1 ? args[1] : DefaultGameDir,
                    args.Length > 2 ? args[2] : "StateOfDecay2/Content/maps/trumbull_valley/trumbull_valley/trumbull_valley_x0_y0.umap",
                    args.Length > 3 ? args[3] : "",
                    args.Length > 4 ? float.Parse(args[4]) : 1000f,
                    args.Length > 5 ? float.Parse(args[5]) : 0f,
                    movedFirst: args.Length > 6 && args[6] == "--moved");
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--extract")
        {
            try
            {
                return Smoke.ExtractMap(
                    args.Length > 1 ? args[1] : DefaultGameDir,
                    args.Length > 2 ? args[2] : "",
                    args.Length > 3 ? args[3] : Path.Combine(Path.GetTempPath(), "sod2mapv_baseline.umap.bin"));
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--paktest")
        {
            try
            {
                // args: <gameDir> <mapPath> [--baseline <file>] (<namePart> <dx> <dy> [<dz>])+  — offsets in cm, invariant culture
                var ci = System.Globalization.CultureInfo.InvariantCulture;
                string? baseline = null;
                var rest = new List<string>();
                for (var i = 3; i < args.Length; i++)
                {
                    if (args[i] == "--baseline" && i + 1 < args.Length) { baseline = args[++i]; continue; }
                    rest.Add(args[i]);
                }
                var moves = new List<Smoke.MoveSpec>();
                var i2 = 0;
                while (i2 < rest.Count)
                {
                    var name = rest[i2++];
                    var dx = float.Parse(rest[i2++], ci);
                    var dy = float.Parse(rest[i2++], ci);
                    float? dz = null;
                    if (i2 < rest.Count && float.TryParse(rest[i2], System.Globalization.NumberStyles.Float, ci, out var z)) { dz = z; i2++; }
                    moves.Add(new Smoke.MoveSpec(name, dx, dy, dz));
                }
                if (moves.Count == 0) { Console.Error.WriteLine("usage: --paktest <gameDir> <mapPath> [--baseline <file>] (<name> <dx> <dy> [<dz>])+"); return 2; }
                return Smoke.PakTest(
                    args.Length > 1 ? args[1] : DefaultGameDir,
                    args.Length > 2 ? args[2] : "StateOfDecay2/Content/maps/amethyst_tiled_region_map/amethyst_region_map.umap",
                    moves.ToArray(),
                    baseline);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--sites")
        {
            try
            {
                var gameDir = args.Length > 1 ? args[1] : DefaultGameDir;
                var mapPath = args.Length > 2 ? args[2] : "StateOfDecay2/Content/maps/faustite/faustite/faustite_x2_y3.umap";
                return Smoke.Sites(gameDir, mapPath);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--tgcpatch")
        {
            try
            {
                var ci = System.Globalization.CultureInfo.InvariantCulture;
                if (args.Length < 8) { Console.Error.WriteLine("usage: --tgcpatch <gameDir> <mapPath> <prefabName> <dx> <dy> <dz> <outPak>"); return 2; }
                var gameDir = args[1];
                var mapPath = args[2];
                var prefabName = args[3];
                var dx = float.Parse(args[4], ci);
                var dy = float.Parse(args[5], ci);
                var dz = float.Parse(args[6], ci);
                var outPak = args[7];
                return Smoke.TgcPatch(gameDir, mapPath, prefabName, dx, dy, dz, outPak);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--smoke")
        {
            try
            {
                return Smoke.Run(args.Length > 1 ? args[1] : DefaultGameDir);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--addplatform")
        {
            try
            {
                var ci = System.Globalization.CultureInfo.InvariantCulture;
                // --addplatform <gameDir> <mapPath> <x> <y> <z> <sizeM> [yawDeg] [outPak]  (x/y/z in cm)
                if (args.Length < 8) { Console.Error.WriteLine("usage: --addplatform <gameDir> <mapPath> <x> <y> <z> <sizeM> [yawDeg] [outPak]"); return 2; }
                var gameDir = args[1];
                var mapPath = args[2];
                float x = float.Parse(args[3], ci), y = float.Parse(args[4], ci), z = float.Parse(args[5], ci), sizeM = float.Parse(args[6], ci);
                float yaw = args.Length > 7 ? float.Parse(args[7], ci) : 0f;
                string? outPak = args.Length > 8 ? args[8] : null;
                return Smoke.AddPlatform(gameDir, mapPath, x, y, z, sizeM, yaw, outPak);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--injectplatformat")
        {
            try
            {
                var ci = System.Globalization.CultureInfo.InvariantCulture;
                // --injectplatformat <gameDir> <mapPakPath> <pakEntryPath> <x> <y> [sizeM] [yawDeg] [heightCm] [outPak] [--mesh <nameSubstring>]
                string? meshFilter = null;
                var posArgs = new List<string>();
                for (int i = 1; i < args.Length; i++)
                {
                    if (args[i] == "--mesh" && i + 1 < args.Length) { meshFilter = args[++i]; continue; }
                    posArgs.Add(args[i]);
                }
                if (posArgs.Count < 5)
                {
                    Console.Error.WriteLine("usage: --injectplatformat <gameDir> <mapPakPath> <pakEntryPath> <x> <y> [sizeM] [yawDeg] [heightCm] [outPak] [--mesh <nameSubstring>]");
                    return 2;
                }
                var gameDir = posArgs[0];
                var mapPakPath = posArgs[1];
                var pakEntryPath = posArgs[2];
                float x = float.Parse(posArgs[3], ci);
                float y = float.Parse(posArgs[4], ci);
                float sizeM = posArgs.Count > 5 ? float.Parse(posArgs[5], ci) : 30f;
                float yaw = posArgs.Count > 6 ? float.Parse(posArgs[6], ci) : 0f;
                float height = posArgs.Count > 7 ? float.Parse(posArgs[7], ci) : 50f;
                string? outPak = posArgs.Count > 8 ? posArgs[8] : null;

                var loader = new MapLoader();
                var init = loader.InitializeAsync(gameDir, new Progress<string>(s => Console.WriteLine("[init] " + s))).GetAwaiter().GetResult();
                if (init.Error != null) { Console.Error.WriteLine(init.Error); return 2; }
                Console.WriteLine($"[init] mounted={init.MountedPaks} files={init.TotalFiles} maps={init.MapCount}");

                var res = PlatformInjector.RunAtTarget(loader.Provider, mapPakPath, pakEntryPath, x, y, null,
                    sizeM * 100f, sizeM * 100f, yaw, height, outPak, 4000f, meshFilter, autoCenterIfNegative: true);
                if (!res.Ok)
                {
                    Console.Error.WriteLine("[injectplatformat] FEHLER: " + res.Error);
                    if (!string.IsNullOrEmpty(res.Warning)) Console.Error.WriteLine("[injectplatformat] Warnung: " + res.Warning);
                    return 3;
                }
                Console.WriteLine($"[injectplatformat] OK target=({res.LocalX:0.##},{res.LocalY:0.##}) candidate={res.Chosen?.ActorName} export#={res.Chosen?.ComponentExport1Based} mesh={res.Chosen?.MeshLabel} scale=({res.Chosen?.Sx:0.####},{res.Chosen?.Sy:0.####},{res.Chosen?.Sz:0.####}) groundZ={(res.Chosen != null ? (res.Chosen.FinalZ + (res.Chosen.Bounds != null ? (res.Chosen.Bounds.OriginZ + res.Chosen.Bounds.ExtentZ) * res.Chosen.Sz : 0f) - res.HeightOffsetCm).ToString("0.##", ci) : "?")} topZ={(res.Chosen != null ? (res.Chosen.FinalZ + (res.Chosen.Bounds != null ? (res.Chosen.Bounds.OriginZ + res.Chosen.Bounds.ExtentZ) * res.Chosen.Sz : 0f)).ToString("0.##", ci) : "?")} finalLoc=({res.Chosen?.FinalX:0.##},{res.Chosen?.FinalY:0.##},{res.Chosen?.FinalZ:0.##}) roundtrip=OK pak={res.PakPath} entry={res.PakEntryPath}");
                if (!string.IsNullOrEmpty(res.Warning)) Console.WriteLine("[injectplatformat] Warnung: " + res.Warning);
                return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 2;
            }
        }
        if (args.Length >= 1 && args[0] == "--injectplatformauto")
        {
            try
            {
                var ci = System.Globalization.CultureInfo.InvariantCulture;
                // --injectplatformauto <gameDir> [savePath] [sizeM] [yawDeg] [heightCm] [outPak]
                if (args.Length < 2) { Console.Error.WriteLine("usage: --injectplatformauto <gameDir> [savePath] [sizeM] [yawDeg] [heightCm] [outPak]"); return 2; }
                var gameDir = args[1];
                string? save = args.Length > 2 && !string.IsNullOrWhiteSpace(args[2]) && args[2] != "-" ? args[2] : null;
                float sizeM = args.Length > 3 ? float.Parse(args[3], ci) : 30f;
                float yaw = args.Length > 4 ? float.Parse(args[4], ci) : 0f;
                float height = args.Length > 5 ? float.Parse(args[5], ci) : 50f;
                string? outPak = args.Length > 6 ? args[6] : null;

                var loader = new MapLoader();
                var init = loader.InitializeAsync(gameDir, new Progress<string>(s => Console.WriteLine("[init] " + s))).GetAwaiter().GetResult();
                if (init.Error != null) { Console.Error.WriteLine(init.Error); return 2; }
                Console.WriteLine($"[init] mounted={init.MountedPaks} files={init.TotalFiles} maps={init.MapCount}");

                var res = PlatformInjector.Run(loader.Provider, save, sizeM * 100f, sizeM * 100f, yaw, height, outPak);
                if (!res.Ok)
                {
                    Console.Error.WriteLine("[injectplatformauto] FEHLER: " + res.Error);
                    if (!string.IsNullOrEmpty(res.Warning)) Console.Error.WriteLine("[injectplatformauto] Warnung: " + res.Warning);
                    return 3;
                }
                Console.WriteLine($"[injectplatformauto] OK tile={res.TileName} candidate={res.Chosen?.ActorName} comp#={res.Chosen?.ComponentExport1Based} mesh={res.Chosen?.MeshLabel} size={res.SizeM:0.##}m pak={res.PakPath} entry={res.PakEntryPath}");
                if (!string.IsNullOrEmpty(res.Warning)) Console.WriteLine("[injectplatformauto] Warnung: " + res.Warning);
                return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 2;
            }
        }
        // P11: PerMonitorV2 must be set before ApplicationConfiguration.Initialize()
        // — otherwise Windows bitmap-scales a blurry UI on 125%/150% displays.
        System.Windows.Forms.Application.SetHighDpiMode(
            System.Windows.Forms.HighDpiMode.PerMonitorV2);
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
        return 0;
    }
}
