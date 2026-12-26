using SkiaSharp;

namespace Hajimi;

internal static class PersonalTests
{
    private static void Check(bool value, string test)
    {
        if (!value) throw new Exception("Personal: " + test);
    }

    private static void Reject(Action work)
    {
        try { work(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Expected invalid personal data to be rejected");
    }

    internal static void Run()
    {
        var temp = Directory.CreateTempSubdirectory("hajimi-personal-");
        try
        {
            var library = new Personal(temp.FullName);
            Check(library.Lines().Length == 0 && library.Files(false).Length == 0, "empty library");
            library.Edit(null, "  流星\r\n闪闪  ");
            Check(library.Lines().Single() == "流星\n闪闪", "quote normalization");
            Reject(() => library.Edit(null, "流星\n闪闪"));
            Reject(() => library.Edit(null, new string('a', 61)));
            Reject(() => library.Edit(null, "1\n2\n3\n4\n5"));
            library.Edit("流星\n闪闪", "晚安");
            var copy = new Personal(temp.FullName);
            Check(copy.Lines().Single() == "晚安", "quote persistence");
            library.Edit("晚安", null);
            Check(copy.Lines().Length == 0, "removed quote");
            var json = Path.Combine(temp.FullName, "custom", "quotes.json");
            File.WriteAllText(json, "{");
            Check(copy.Lines().Length == 0, "invalid quotes do not propagate");
            try { library.Edit(null, "保留"); }
            catch (System.Text.Json.JsonException) { }
            Check(File.ReadAllText(json) == "{", "avoid writing over corrupted quotes");

            using var art = new SKBitmap(8, 10);
            art.Erase(SKColors.Transparent);
            using var blank = art.Encode(SKEncodedImageFormat.Png, 100);
            Reject(() => library.Import(true, "blank.png", blank.AsStream()));
            art.Erase(SKColors.Orchid);
            using var png = art.Encode(SKEncodedImageFormat.Png, 100);
            using var jpg = art.Encode(SKEncodedImageFormat.Jpeg, 95);
            Reject(() => library.Import(true, "fake.png", jpg.AsStream()));
            string first = library.Import(true, "小猫.PNG", png.AsStream());
            string second = library.Import(true, "小猫.PNG", png.AsStream());
            string photo = library.Import(true, "photo.jpeg", jpg.AsStream());
            Check(first == "小猫.PNG" && second == "小猫 (2).PNG" && library.Files(true).Length == 3, "import and disambiguate");
            Check(library.SkinPath(photo) != null && library.SoundPath(photo) == null, "isolate media types");
            string path = library.SkinPath(first);
            Check(File.Exists(path) && library.SkinPath(path) == null && library.SkinPath("../" + first) == null, "leaf names only");
            Reject(() => library.Import(true, "..\\img.png", png.AsStream()));
            Reject(() => library.Remove(true, "../img.png"));
            library.Remove(true, second);
            Check(!File.Exists(library.SkinPath(second)) && File.Exists(path), "remove one private copy");
            if (!OperatingSystem.IsWindows())
            {
                var link = Path.Combine(Path.GetDirectoryName(path), "link.png");
                File.CreateSymbolicLink(link, path);
                Check(library.SkinPath("link.png") == null, "no symlink playback");
                Reject(() => library.Remove(true, "link.png"));
                File.Delete(link);
            }
            using var wav = new MemoryStream(Convert.FromHexString(
                "524946462600000057415645666D74201000000001000100401F0000803E00000200100064617461020000000000"));
            string tone = library.Import(false, "tone.wav", wav);
            Check(File.Exists(library.SoundPath(tone)), "WAV import");
            Reject(() => library.Import(false, "short.wav", new MemoryStream(new byte[3])));
            Reject(() => library.Import(false, "huge.wav", new MemoryStream(new byte[5 * 1024 * 1024 + 1])));
            Reject(() => library.Import(false, "skip.mp3", wav));
            library.Remove(false, tone);
            Check(library.Files(false).Length == 0, "audio cleanup");
        }
        finally { temp.Delete(recursive: true); }
    }
}
