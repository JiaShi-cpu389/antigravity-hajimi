using System.Text.Json;

namespace Hajimi;

internal static class AppInfo
{
    internal const string Version = "1.2.6-preview.1";
    internal static readonly string Assets = Path.Combine(AppContext.BaseDirectory, "assets");
    internal static string LocalData => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".gemini", "antigravity", "sidecar_data", "antigravity-hajimi", "hajimi",
        OperatingSystem.IsMacOS() ? "data-macos" : "data-linux");
}

internal sealed class Preferences
{
    public int Skin { get; set; }
    public int Sound { get; set; } = 2;
    public int CharacterPercent { get; set; } = 100;
    public int BubblePercent { get; set; } = 100;
    public int StarBest { get; set; }
    public bool FollowHost { get; set; } = true;
    public bool Reminders { get; set; } = true;
    public bool DesktopOnly { get; set; }
    public bool Mirrored { get; set; }
    public double X { get; set; } = 1;
    public double Y { get; set; } = 1;
    public string CustomSkin { get; set; }
    public string CustomSound { get; set; }

    internal static Preferences Read(string folder)
    {
        try
        {
            var file = new FileInfo(Path.Combine(folder, "settings.json"));
            if (file.Exists && file.Length < 65536)
            {
                var p = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(file.FullName));
                if (p == null) return new();
                p.Skin = p.Skin == 1 ? 1 : 0;
                if (!Sounds.Ids.Contains(p.Sound)) p.Sound = 2;
                if (p.StarBest is < 0 or > StarRound.MaxScore) p.StarBest = 0;
                p.CharacterPercent = Math.Clamp(p.CharacterPercent, 60, 160);
                p.BubblePercent = Math.Clamp(p.BubblePercent, 60, 160);
                p.Place(p.X, p.Y);
                return p;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return new();
    }

    internal void Place(double x, double y)
    {
        X = Math.Clamp(x, 0, 1);
        Y = Math.Clamp(y, 0, 1);
        if (X is 0 or 1) Mirrored = X == 0;
    }

    internal bool Write(string folder)
    {
        string path = Path.Combine(folder, "settings.json");
        string temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(temp, JsonSerializer.Serialize(this));
            File.Move(temp, path, true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        finally { try { File.Delete(temp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }
}

internal enum StarCue { Sparkle = 6, Gold = 7, Finish = 9 }

internal static class Sounds
{
    private static readonly Dictionary<int, (string Label, string Press, string Release)> Effects = new()
    {
        [0] = ("静音", null, null), [2] = ("嘀嘟", "ToneDown", "ToneUp"), [3] = ("鸭鸭", "DuckDown", "DuckUp"),
        [4] = ("软糖猫爪", "JellyPaw", null), [5] = ("布丁木琴", "PuddingMallet", null),
        [6] = ("星砂轻触", "Stardust", null), [7] = ("双星铃", "TwinBell", null),
        [8] = ("魔法滑音", "MagicSlide", null), [9] = ("午后和弦", "AfternoonChord", null),
        [10] = ("歪头喵", "CuriousMeow", null), [11] = ("撒娇喵", "SweetMeow", null)
    };
    internal static readonly int[] Ids = Effects.Keys.ToArray();
    internal static IEnumerable<string> Files => Effects.Values.SelectMany(row => new[] { row.Press, row.Release })
        .Where(file => file != null).Select(file => file + ".wav");
    internal static string Name(int id) => Effects.TryGetValue(id, out var row) ? row.Label : "嘀嘟";
    internal static void Play(int id, bool down)
    {
        if (!Effects.TryGetValue(id, out var row)) return;
        var file = down ? row.Press : row.Release;
        if (file != null) NativePlatform.Play(Path.Combine(AppInfo.Assets, file + ".wav"));
    }
}

internal sealed class QuoteBook
{
    private readonly string[] stock;
    private string[] lines = [];
    private readonly Queue<string> recent = new();
    private readonly List<string> deck = new();
    private static string Key(string text) => text.Replace("\r", "").Replace("\n", "").Trim();
    internal QuoteBook()
    {
        using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppInfo.Assets, "quotes.json")));
        stock = json.RootElement.EnumerateArray().Select(row => row.GetProperty("text").GetString()).ToArray();
        SetCustom([]);
    }
    internal void SetCustom(string[] custom)
    {
        var next = stock.Concat(custom).Where(s => !string.IsNullOrWhiteSpace(s)).DistinctBy(Key).ToArray();
        if (lines.SequenceEqual(next)) return;
        lines = next;
        deck.Clear();
    }
    internal string Next()
    {
        if (deck.Count == 0) deck.AddRange(lines);
        var allowed = deck.Where(s => !recent.Contains(s)).ToArray();
        string item = allowed.Length == 0 ? deck[Random.Shared.Next(deck.Count)] : allowed[Random.Shared.Next(allowed.Length)];
        deck.Remove(item);
        recent.Enqueue(item);
        if (recent.Count > Math.Min(5, lines.Length - 1)) recent.Dequeue();
        return item;
    }
}
