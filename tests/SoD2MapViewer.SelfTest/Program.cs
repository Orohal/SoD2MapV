// Dependency-free regression test harness for SoD2MapViewer.
// No NuGet packages required: plain assertions, exit code 0 = all passed.
using System;
using SoD2MapViewer;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    private static void Check(string name, bool ok, string? detail = null)
    {
        if (ok) { _passed++; Console.WriteLine($"  PASS  {name}"); }
        else { _failed++; Console.WriteLine($"  FAIL  {name}{(detail is null ? "" : " - " + detail)}"); }
    }

    private static int Main()
    {
        Console.WriteLine("SoD2MapViewer SelfTest");
        Console.WriteLine();

        Console.WriteLine("ClassCategory:");
        Check("Zombie -> Zombies / Enemies",
            ClassCategory.From("Zombie_Controller_C") == "Zombies / Enemies");
        Check("empty -> Other", ClassCategory.From("") == "Other");
        Check("Vehicle -> Vehicles", ClassCategory.From("Vehicle_SUV_C") == "Vehicles");

        Console.WriteLine("MapChunk:");
        Check("trumbull -> chunk 4400",
            MapChunk.GetChunkPakFileName("StateOfDecay2/Content/maps/trumbull_valley/t/t_x0_y0.umap")
                == "pakchunk004400-WindowsNoEditor_P.pak");
        Check("unknown path -> null",
            MapChunk.GetChunkPakFileName("StateOfDecay2/Content/foo.umap") is null);

        Console.WriteLine("PakWriter.StripMount:");
        Check("mount prefix removed",
            PakWriter.StripMount("StateOfDecay2/Content/maps/x.umap", "../../../StateOfDecay2/Content")
                .EndsWith("maps/x.umap", StringComparison.Ordinal));
        Check("Content/ fallback",
            PakWriter.StripMount("foo/Content/bar/baz.txt", "other") == "bar/baz.txt");

        Console.WriteLine("MapRegions:");
        Check("faustite -> region found",
            MapRegions.FromMapPath("StateOfDecay2/Content/maps/faustite/f/f_x0_y0.umap") is not null);

        Console.WriteLine("TextureMipSource:");
        var mipCandidates = TextureMipSource.SelectMipCandidates(new[]
        {
            new TextureMipInfo(2048, 2048),
            new TextureMipInfo(1024, 1024),
            new TextureMipInfo(512, 512),
            new TextureMipInfo(256, 256),
            new TextureMipInfo(64, 64),
        }, 512);
        Check("cap 512 -> 512/256/64 in order",
            mipCandidates.SequenceEqual(new[] { 2, 3, 4 }), string.Join(",", mipCandidates));
        Check("non-positive dimensions skipped",
            TextureMipSource.SelectMipCandidates(new[]
            {
                new TextureMipInfo(0, 512),
                new TextureMipInfo(512, 0),
                new TextureMipInfo(256, 128),
            }, 512).SequenceEqual(new[] { 2 }));
        Check("empty list / zero cap defensive",
            TextureMipSource.SelectMipCandidates(Array.Empty<TextureMipInfo>(), 512).Length == 0
            && TextureMipSource.SelectMipCandidates(new[] { new TextureMipInfo(64, 64) }, 0).Length == 0);
        Check("range valid: full archive and slice",
            TextureMipSource.IsRangeValid(0, 100, 100)
            && TextureMipSource.IsRangeValid(50, 50, 100));
        Check("range invalid: overflow/negative/empty",
            !TextureMipSource.IsRangeValid(51, 50, 100)
            && !TextureMipSource.IsRangeValid(-1, 10, 100)
            && !TextureMipSource.IsRangeValid(0, 0, 100)
            && !TextureMipSource.IsRangeValid(0, 101, 100));

        Console.WriteLine("WebpDecode (embedded fandom basemap):");
        var fandomBitmap = FandomMaps.GetBitmap(FandomMaps.Trumbull);
        Check("trumbull webp -> 1196x1366 ARGB",
            fandomBitmap is { Width: 1196, Height: 1366 }
            && fandomBitmap.PixelFormat == System.Drawing.Imaging.PixelFormat.Format32bppArgb,
            fandomBitmap is null ? "null" : $"{fandomBitmap.Width}x{fandomBitmap.Height} {fandomBitmap.PixelFormat}");

        Console.WriteLine("UmapPatcher.PatchLocation:");
        var obj = new MapObject
        {
            Name = "TestActor",
            ClassName = "StaticMeshActor",
            HasTransform = true,
            OrigX = 1f, OrigY = 2f, OrigZ = 3f,
            ComponentSerialOffset = 4,
            ComponentSerialSize = 12,
        };
        var data = new byte[20];
        BitConverter.GetBytes(1f).CopyTo(data, 4);
        BitConverter.GetBytes(2f).CopyTo(data, 8);
        BitConverter.GetBytes(3f).CopyTo(data, 12);
        var r = UmapPatcher.PatchLocation(data, obj, 10f, 20f, 30f);
        Check("one hit, no error", r.Hits == 1 && r.Error.Length == 0,
            $"hits={r.Hits} error={r.Error}");
        Check("values rewritten",
            BitConverter.ToSingle(data, 4) == 10f &&
            BitConverter.ToSingle(data, 8) == 20f &&
            BitConverter.ToSingle(data, 12) == 30f);

        var bad = new MapObject
        {
            Name = "BadActor", HasTransform = true,
            ComponentSerialOffset = 100, ComponentSerialSize = 12,
        };
        var r2 = UmapPatcher.PatchLocation(new byte[20], bad, 1f, 2f, 3f);
        Check("out-of-bounds rejected", r2.Error.Length > 0 && r2.Hits == 0,
            $"hits={r2.Hits} error={r2.Error}");

        Console.WriteLine("UmapPatcher.PatchLocation multi-hit (P13):");
        var multi = new byte[32];
        foreach (int off in new[] { 4, 20 })
        {
            BitConverter.GetBytes(7f).CopyTo(multi, off);
            BitConverter.GetBytes(8f).CopyTo(multi, off + 4);
            BitConverter.GetBytes(9f).CopyTo(multi, off + 8);
        }
        var multiObj = new MapObject
        {
            Name = "MultiActor", HasTransform = true,
            OrigX = 7f, OrigY = 8f, OrigZ = 9f,
            ComponentSerialOffset = 4, ComponentSerialSize = 28,
        };
        var rm = UmapPatcher.PatchLocation(multi, multiObj, 1f, 2f, 3f);
        Check("two hits + warning", rm.Hits == 2 && rm.Warning.Length > 0,
            $"hits={rm.Hits} warning={rm.Warning}");
        Check("both occurrences rewritten",
            BitConverter.ToSingle(multi, 4) == 1f && BitConverter.ToSingle(multi, 20) == 1f);

        Console.WriteLine("UpdateChecker (Variant A):");
        Check("v0.7.1 -> 0.7.1", UpdateChecker.ParseVersion("v0.7.1") == new Version(0, 7, 1));
        Check("0.8.0 -> 0.8.0", UpdateChecker.ParseVersion("0.8.0") == new Version(0, 8, 0));
        Check("v0.7.2-beta -> 0.7.2", UpdateChecker.ParseVersion("v0.7.2-beta") == new Version(0, 7, 2));
        Check("unbekannt -> null", UpdateChecker.ParseVersion("foo") is null);
        Check("0.7.2 ist neuer", UpdateChecker.IsNewer(new Version(0, 7, 2), new Version(0, 7, 1)));
        Check("0.7.1 ist nicht neuer", !UpdateChecker.IsNewer(new Version(0, 7, 1), new Version(0, 7, 1)));

        Console.WriteLine("InputValidation:");
        Check("NaN abgelehnt", !InputValidation.Finite(double.NaN, 100));
        Check("Infinity abgelehnt", !InputValidation.Finite(double.PositiveInfinity, 100));
        Check("Plausible Koordinaten akzeptiert",
            InputValidation.WorldPosition(-15.5, 42, 210.25) && InputValidation.Angle(365));
        Check("Savegame-Transform validiert",
            InputValidation.SaveTransform(1000f, -2000f, 300f, 90f)
            && !InputValidation.SaveTransform(float.NaN, 0f, 0f, 0f));
        Check("Plattformgröße validiert",
            InputValidation.PlatformSize(30f) && !InputValidation.PlatformSize(float.NaN)
            && !InputValidation.PlatformSize(0f));

        Console.WriteLine("MapTransformService:");
        var yaw = 1.234f;
        var q = MapTransformService.QuatFromYaw(yaw);
        Check("yaw -> quat -> yaw round trip",
            MathF.Abs(MapTransformService.YawFromQuat(q.X, q.Y, q.Z, q.W) - yaw) < 0.0001f);
        Check("snap in cm",
            MapTransformService.Snap(127f, 50) == 150f && MapTransformService.Snap(127f, 0) == 127f);

        var camera = new SceneCamera();
        var cameraTarget = camera.Target;
        camera.Pan(120f, 40f, 720);
        Check("3D camera pan moves target",
            OpenTK.Mathematics.Vector3.Distance(camera.Target, cameraTarget) > 0.01f);
        var cameraDistance = camera.Distance;
        camera.Zoom(120f);
        Check("3D camera zoom changes distance", camera.Distance < cameraDistance);

        Console.WriteLine("MapEditController:");
        var a = new MapObject { Name = "A", X = 100f, Y = 200f, Z = 300f, QW = 1f, SX = 1f, SY = 1f, SZ = 1f };
        var b = new MapObject { Name = "B", X = 400f, Y = 500f, Z = 600f, QW = 1f, SX = 1f, SY = 1f, SZ = 1f };
        var model = new MapModel { Path = "test.umap", Objects = new List<MapObject> { a, b } };
        var controller = new MapEditController();
        controller.SetModel(model);
        controller.SetVisible(model.Objects);
        controller.SetSelection(new[] { a }, a);

        a.X = 175f;
        var move = controller.CommitMove(new[] { (a, 100f, 200f) });
        Check("move committed once", move.Count == 1 && controller.UndoDepth == 1 && controller.RedoDepth == 0);
        Check("move derived dirty flag", a.Edited && !b.Edited);

        controller.SetVisible(new[] { b }); // simulate a filter hiding the edited object
        var undo = controller.Undo();
        Check("undo restores by object reference, not visible index",
            undo is not null && MathF.Abs(a.X - 100f) < 0.0001f && !a.Edited);
        Check("redo is available", controller.CanRedo);
        controller.SetVisible(model.Objects);
        controller.Redo();
        Check("redo reapplies transform and dirty flag",
            MathF.Abs(a.X - 175f) < 0.0001f && a.Edited);

        var del = controller.CommitDelete(new[] { b });
        Check("delete tracked", del.Count == 1 && b.Deleted && controller.UndoDepth == 2);
        controller.Undo();
        Check("undo restores deleted flag", !b.Deleted);

        controller.Redo();
        controller.SetExportBaseline();
        Check("export baseline clears transform flags",
            !a.Edited && !a.EditedRotation && !a.EditedScale && controller.DirtyCount == 0);
        Check("exported delete stays applied in memory",
            b.Deleted && b.Deleted == controller.Model!.Objects[1].Deleted);
        Check("exported delete remains export candidate",
            controller.Model!.Objects.Any(o => o.Deleted));

        var lifecycleModel = new MapModel { Path = "lifecycle.umap", Objects = new List<MapObject> { a } };
        var lifecycleController = new MapEditController();
        lifecycleController.SetModel(lifecycleModel);
        lifecycleController.SetVisible(lifecycleModel.Objects);

        var newObj = new MapObject { Name = "NewObj", X = 1f, Y = 2f, Z = 3f, QW = 1f, SX = 1f, SY = 1f, SZ = 1f };
        var addRes = lifecycleController.CommitAdd(new[] { newObj });
        Check("add committed", addRes.Count == 1 && lifecycleModel.Objects.Contains(newObj) && lifecycleController.UndoDepth == 1);
        lifecycleController.Undo();
        Check("undo removes added object", !lifecycleModel.Objects.Contains(newObj) && lifecycleController.CanRedo);
        lifecycleController.Redo();
        Check("redo re-adds object", lifecycleModel.Objects.Contains(newObj));

        var remRes = lifecycleController.CommitRemove(new[] { newObj });
        Check("remove committed", remRes.Count == 1 && !lifecycleModel.Objects.Contains(newObj) && lifecycleController.UndoDepth == 2);
        lifecycleController.Undo();
        Check("undo restores removed object", lifecycleModel.Objects.Contains(newObj));
        lifecycleController.Redo();
        Check("redo removes object again", !lifecycleModel.Objects.Contains(newObj));

        var c = new MapObject { Name = "C", X = 1f, Y = 2f, Z = 3f, QW = 1f, SX = 1f, SY = 1f, SZ = 1f };
        var cModel = new MapModel { Path = "rotate-scale.umap", Objects = new List<MapObject> { c } };
        var cController = new MapEditController();
        cController.SetModel(cModel);
        cController.SetVisible(cModel.Objects);

        var yawQuat = MapTransformService.QuatFromYaw(0.5f);
        c.QX = yawQuat.X; c.QY = yawQuat.Y; c.QZ = yawQuat.Z; c.QW = yawQuat.W;
        cController.CommitRotate(c, 0f, 0f, 0f, 1f);
        Check("rotate tracked", c.EditedRotation && cController.CanUndo);
        cController.Undo();
        Check("undo restores rotation", c.QW == 1f && !c.EditedRotation);

        c.SX = c.SY = c.SZ = 2f;
        cController.CommitScale(c, 1f, 1f, 1f);
        Check("scale tracked", c.EditedScale);
        cController.Undo();
        Check("undo restores scale", c.SX == 1f && !c.EditedScale);

        c.Z = 450f;
        cController.CommitHeight(new[] { (c, 3f) }, 447f);
        Check("height tracked", c.Edited && MathF.Abs(c.Z - 450f) < 0.0001f);
        cController.Undo();
        Check("undo restores height", c.Z == 3f && !c.Edited);

        var assetService = new MeshAssetService();
        var generation = assetService.Generation;
        assetService.Reset();
        Check("mesh asset reset increments generation", assetService.Generation == generation + 1);
        assetService.Dispose();

        var gestureObject = new MapObject { Name = "Gesture", HasTransform = true, X = 10f, Y = 20f, Z = 30f, QW = 1f, SX = 1f, SY = 1f, SZ = 1f };
        var gestureModel = new MapModel { Path = "gesture.umap", Objects = new List<MapObject> { gestureObject } };
        var gestureController = new MapEditController();
        gestureController.SetModel(gestureModel);
        gestureController.SetVisible(gestureModel.Objects);
        var gesture = gestureController.BeginTransform(new[] { gestureObject });
        gestureObject.X = 99f;
        gesture!.Preview(o => o.X = 99f);
        Check("live preview mutates shared object", gestureController.HasActiveTransform && gestureObject.X == 99f && gestureObject.Edited);
        gesture.Cancel();
        Check("cancel restores snapshot without undo", !gestureController.HasActiveTransform && gestureObject.X == 10f && !gestureObject.Edited && gestureController.UndoDepth == 0);
        gesture = gestureController.BeginTransform(new[] { gestureObject });
        gestureObject.X = 123f;
        gesture!.Preview(o => o.X = 123f);
        gesture.Commit("move", "test gesture");
        Check("commit creates one undo entry", gestureController.UndoDepth == 1 && gestureObject.X == 123f);
        gestureController.Undo();
        Check("undo after gesture commit restores start", gestureObject.X == 10f && !gestureObject.Edited);

        Console.WriteLine();
        Console.WriteLine($"Ergebnis: {_passed} bestanden, {_failed} fehlgeschlagen");
        return _failed == 0 ? 0 : 1;
    }
}
