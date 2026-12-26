using System.Text;
using System.Text.Json;
using SkiaSharp;

namespace Hajimi;

// Imports live below the private data directory. Settings only store leaf names.
internal sealed class Personal(string dataPath)
{
    private const int MiB = 1024 * 1024;
    private readonly string root = Path.GetFullPath(dataPath);
    private string[] quotes = [];
    private const string Images = "skins", Audio = "sounds";

    private static bool SafeLeaf(string name, string kind)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl) ||
            name.IndexOfAny(['/', '\\', ':']) >= 0 || Encoding.UTF8.GetByteCount(name) > 240)
            return false;
        return kind == Images
            ? Path.GetExtension(name).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg"
            : Path.GetExtension(name).Equals(".wav", StringComparison.OrdinalIgnoreCase);
    }

    private string Folder(string kind, bool create)
    {
        var path = root;
        foreach (var item in new[] { "", "custom", kind })
        {
            if (item == null) break;
            if (item.Length != 0) path = Path.Combine(path, item);
            if (!Directory.Exists(path))
            {
                if (!create) return null;
                Directory.CreateDirectory(path);
            }
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("个人素材目录不能是链接。");
        }
        return path;
    }

    private static bool Regular(string path) =>
        File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;

    private string Resolve(string kind, string name)
    {
        if (!SafeLeaf(name, kind)) return null;
        try
        {
            var folder = Folder(kind, false);
            if (folder == null) return null;
            var path = Path.Combine(folder, name);
            return Regular(path) ? path : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    internal string SkinPath(string name) => Resolve(Images, name);
    internal string SoundPath(string name) => Resolve(Audio, name);

    internal string[] Files(bool skin)
    {
        var kind = skin ? Images : Audio;
        var dir = Folder(kind, false);
        if (dir == null) return [];
        return Directory.EnumerateFiles(dir).Where(Regular).Select(Path.GetFileName)
            .Where(n => SafeLeaf(n, kind)).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    internal void Remove(bool skin, string name)
    {
        var path = Resolve(skin ? Images : Audio, name)
            ?? throw new InvalidDataException("找不到这份素材，请重新选择。");
        File.Delete(path);
    }

    internal string Import(bool skin, string name, Stream source)
    {
        var kind = skin ? Images : Audio;
        if (!SafeLeaf(name, kind))
            throw new InvalidDataException(skin ? "请选择 PNG 或 JPEG 图片。" : "请选择 WAV 音效。");
        var limit = (skin ? 12 : 5) * MiB;
        var dir = Folder(kind, true);
        var tmp = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            // Validate exactly the bytes being installed, including non-seekable picker streams.
            using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.ReadWrite))
            {
                var chunk = new byte[65536];
                int count;
                while ((count = source.Read(chunk, 0, chunk.Length)) != 0)
                {
                    if (output.Length + count > limit)
                        throw new InvalidDataException(skin ? "图片不能超过 12 MB。" : "音效不能超过 5 MB。");
                    output.Write(chunk, 0, count);
                }
                output.Position = 0;
                if (skin) CheckImage(output, Path.GetExtension(name));
                else if (!IsWave(output)) throw new InvalidDataException("无法识别此 WAV 音效。");
            }
            string dest = name;
            for (int n = 2; Path.Exists(Path.Combine(dir, dest)); ++n)
                dest = $"{Path.GetFileNameWithoutExtension(name)} ({n}){Path.GetExtension(name)}";
            if (!SafeLeaf(dest, kind)) throw new InvalidDataException("请先缩短文件名。");
            File.Move(tmp, Path.Combine(dir, dest));
            return dest;
        }
        finally { File.Delete(tmp); }
    }

    private static void CheckImage(Stream input, string extension)
    {
        using var codec = SKCodec.Create(input);
        bool png = extension.Equals(".png", StringComparison.OrdinalIgnoreCase);
        if (codec == null || codec.EncodedFormat != (png ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg))
            throw new InvalidDataException("图片格式与文件名不符。");
        var info = codec.Info;
        if (info.Width < 1 || info.Height < 1 || (long)info.Width * info.Height > 16_000_000)
            throw new InvalidDataException("图片尺寸无效或超过 1600 万像素。");
        using var pixels = new SKBitmap(info.Width, info.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        if (codec.GetPixels(pixels.Info, pixels.GetPixels()) != SKCodecResult.Success)
            throw new InvalidDataException("无法解码图片，请换一张试试。");
        if (!png) return;
        var bytes = pixels.GetPixelSpan();
        for (int i = 3; i < bytes.Length; i += 4)
            if (bytes[i] != 0) return;
        throw new InvalidDataException("这张图片完全透明，请换一张形象。");
    }

    private static bool IsWave(Stream stream)
    {
        using var reader = new BinaryReader(stream, Encoding.ASCII, true);
        if (stream.Length < 44 || reader.ReadUInt32() != 0x46464952) return false;
        long end = reader.ReadUInt32() + 8L;
        if (end > stream.Length || reader.ReadUInt32() != 0x45564157) return false;
        bool format = false;
        while (stream.Position + 8 <= end)
        {
            uint id = reader.ReadUInt32(), length = reader.ReadUInt32();
            if (length > end - stream.Position) return false;
            if (id == 0x20746d66 && length >= 16) format = true;
            if (id == 0x61746164) return format && length > 0;
            stream.Position += length + (length % 2);
        }
        return false;
    }

    internal static string Normalize(string text)
    {
        var line = text?.ReplaceLineEndings("\n").Trim();
        if (string.IsNullOrEmpty(line)) throw new InvalidDataException("请输入台词。");
        if (line.Length > 60 || line.Count(c => c == '\n') >= 4)
            throw new InvalidDataException("每句最多 60 个字符、4 行。");
        return line;
    }

    private string[] ReadLines()
    {
        var folder = Folder(null, false);
        if (folder == null) return [];
        var path = Path.Combine(folder, "quotes.json");
        if (!File.Exists(path)) return [];
        if (!Regular(path) || new FileInfo(path).Length > MiB)
            throw new InvalidDataException("无法读取自定义台词。");
        var lines = JsonSerializer.Deserialize<string[]>(File.ReadAllBytes(path))
            ?? throw new InvalidDataException("自定义台词格式有误。");
        return lines.Select(Normalize).ToArray();
    }

    internal string[] Lines()
    {
        try { quotes = ReadLines(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            // Keep the last usable list. A later edit still has to re-read the original.
        }
        return [.. quotes];
    }

    internal void Edit(string previous, string next)
    {
        var list = ReadLines().ToList();
        int index = previous == null ? list.Count : list.IndexOf(previous);
        if (index < 0) throw new InvalidDataException("台词已不存在，请重新选择。");
        if (previous != null) list.RemoveAt(index);
        if (next != null)
        {
            var line = Normalize(next);
            if (list.Contains(line)) throw new InvalidDataException("已经添加过这句台词。");
            list.Insert(index, line);
        }
        var json = JsonSerializer.SerializeToUtf8Bytes(list);
        if (json.Length > MiB) throw new InvalidDataException("自定义台词文件不能超过 1 MB。");
        var dir = Folder(null, true);
        var tmp = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllBytes(tmp, json);
            File.Move(tmp, Path.Combine(dir, "quotes.json"), true);
            quotes = list.ToArray();
        }
        finally { File.Delete(tmp); }
    }
}
