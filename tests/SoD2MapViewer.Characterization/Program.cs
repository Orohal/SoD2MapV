// Characterization tests: record CURRENT behaviour before refactoring MainForm.
// These are golden-master checks, not aspirational tests — do not "improve" them
// during the extraction. Exit code 0 = all recorded behaviour still holds.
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
}
