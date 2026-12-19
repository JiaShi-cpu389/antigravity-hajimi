using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Hajimi
{
    // Only the private data directory changes. Settings contain leaf names,
    // never the path of a file picked in the import dialog.
    internal sealed class Personal
    {
        private readonly string data;
        private const string Images = "skins", Audio = "sounds";
        private const int MB = 1024 * 1024;
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        private string[] quotes = new string[0];
        private DateTime modified;
        private long quoteBytes = -1;

        internal Personal(string dataDir) { data = Path.GetFullPath(dataDir); }

        private string Folder(string kind, bool create)
        {
            string folder = data;
            string[] parts = kind == "" ? new[] { "", "custom" } : new[] { "", "custom", kind };
            foreach (string part in parts)
            {
                if (part.Length > 0) folder = Path.Combine(folder, part);
                if (!Directory.Exists(folder))
                {
                    if (!create) return null;
                    Directory.CreateDirectory(folder);
                }
                if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("自定义目录不能使用链接。");
            }
            return folder;
        }

        private static bool ValidName(string kind, string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return false;
            string ext = Path.GetExtension(name).ToLowerInvariant();
            return kind == Images ? ext == ".png" || ext == ".jpg" || ext == ".jpeg" :
                ext == ".wav" || ext == ".mp3";
        }

        private static bool RegularFile(string path)
        {
            return File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;
        }

        private string[] Names(string kind)
        {
            try
            {
                string dir = Folder(kind, false);
                if (dir != null)
                    return Directory.EnumerateFiles(dir).Where(f => ValidName(kind, Path.GetFileName(f)) && RegularFile(f))
                        .Select(Path.GetFileName).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToArray();
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (InvalidDataException) { }
            return new string[0];
        }

        private string Resolve(string kind, string name)
        {
            if (!ValidName(kind, name)) return null;
            try
            {
                string dir = Folder(kind, false);
                if (dir == null) return null;
                string path = Path.Combine(dir, name);
                return RegularFile(path) ? path : null;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (InvalidDataException) { return null; }
            catch (ArgumentException) { return null; }
        }

        internal string[] Skins { get { return Names(Images); } }
        internal string[] Sounds { get { return Names(Audio); } }
        internal string SkinPath(string name) { return Resolve(Images, name); }
        internal string SoundPath(string name) { return Resolve(Audio, name); }
        internal string ImportSkin(string source) { return Import(Images, source); }
        internal string ImportSound(string source) { return Import(Audio, source); }
        internal void RemoveSkin(string name) { Remove(SkinPath(name)); }
        internal void RemoveSound(string name) { Remove(SoundPath(name)); }

        private static void Remove(string path)
        {
            if (path == null) throw new InvalidDataException("找不到这份素材，请重新选择。");
            try { File.Delete(path); }
            catch (IOException) { throw new InvalidDataException("文件正在使用中，请稍后再试。"); }
            catch (UnauthorizedAccessException) { throw new InvalidDataException("无法删除，请检查文件权限。"); }
        }

        internal BitmapSource ReadSkin(string name, int maxEdge)
        {
            string path = SkinPath(name);
            if (path == null) throw new InvalidDataException("找不到这份形象，请重新导入。");
            try
            {
                using (var input = File.OpenRead(path))
                    return CheckImage(input, Path.GetExtension(path), maxEdge);
            }
            catch (InvalidDataException) { throw; }
            catch (Exception ex) { throw new InvalidDataException("无法读取形象，请检查图片或重新导入。", ex); }
        }

        private static BitmapSource CheckImage(Stream stream, string ext, int maxEdge)
        {
            if (stream.Length > 12 * MB) throw new InvalidDataException("图片不能超过 12 MB。");
            bool png = ext.Equals(".png", StringComparison.OrdinalIgnoreCase);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
            if (png ? !(decoder is PngBitmapDecoder) : !(decoder is JpegBitmapDecoder))
                throw new InvalidDataException("请使用与后缀一致的 PNG 或 JPG 图片。");
            var frame = decoder.Frames[0];
            int width = frame.PixelWidth, height = frame.PixelHeight;
            if ((long)width * height > 16000000)
                throw new InvalidDataException("图片超过 1600 万像素，请先缩小。");
            // Force decoding after checking the dimensions so a truncated file
            // does not replace the selected picture on the next startup.
            stream.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.StreamSource = stream;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            maxEdge = Math.Min(2048, Math.Max(1, maxEdge));
            if (width >= height) image.DecodePixelWidth = Math.Min(width, maxEdge);
            else image.DecodePixelHeight = Math.Min(height, maxEdge);
            image.EndInit();
            image.Freeze();
            if (!png) return image;
            // A fully transparent portrait would hide the right-click target.
            var bgra = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
            int stride = bgra.PixelWidth * 4;
            byte[] pixels = new byte[stride * bgra.PixelHeight];
            bgra.CopyPixels(pixels, stride, 0);
            for (int i = 3; i < pixels.Length; i += 4)
                if (pixels[i] != 0) return image;
            throw new InvalidDataException("这张图片完全透明，请换一张形象。");
        }

        private static bool AudioHeader(Stream input, bool wav)
        {
            // MediaPlayer does the final codec check. Reject mislabeled files
            // before saving, allowing an ID3v2 tag before the first MP3 frame.
            using (var reader = new BinaryReader(input, Encoding.ASCII, true))
            {
                if (wav)
                {
                    if (reader.ReadUInt32() != 0x46464952 || reader.ReadUInt32() + 8L > input.Length ||
                        reader.ReadUInt32() != 0x45564157) return false;
                    bool format = false;
                    while (input.Position + 8 <= input.Length)
                    {
                        uint id = reader.ReadUInt32(), length = reader.ReadUInt32();
                        if (length > input.Length - input.Position) return false;
                        if (id == 0x20746d66 && length >= 16) format = true;
                        if (id == 0x61746164) return format && length > 0;
                        input.Position += length + (length % 2);
                    }
                    return false;
                }
                if (reader.ReadByte() == 'I' && reader.ReadByte() == 'D' && reader.ReadByte() == '3')
                {
                    input.Position = 6;
                    int size = 0;
                    for (int i = 0; i < 4; i++)
                    {
                        int b = reader.ReadByte();
                        if (b >= 128) return false;
                        size = size * 128 + b;
                    }
                    if (10L + size + 4 > input.Length) return false;
                    input.Position = 10 + size;
                }
                else input.Position = 0;
                int first = reader.ReadByte(), second = reader.ReadByte(), third = reader.ReadByte();
                return first == 255 && (second & 0xe6) == 0xe2 && (second & 0x18) != 8 &&
                    (third & 0xf0) != 0xf0 && (third & 0x0c) != 0x0c;
            }
        }

        private string Import(string kind, string source)
        {
            bool image = kind == Images;
            try
            {
                string name = Path.GetFileName(source);
                if (!ValidName(kind, name)) throw new InvalidDataException(
                    image ? "请选择 PNG 或 JPG 图片。" : "请选择 WAV 或 MP3 音效。");
                if (!RegularFile(source)) throw new InvalidDataException("请选择可读取的本地文件。");
                using (var input = File.OpenRead(source))
                {
                    string ext = Path.GetExtension(name);
                    if (image) CheckImage(input, ext, 512);
                    else if (input.Length > 5 * MB) throw new InvalidDataException("音效不能超过 5 MB。");
                    else if (input.Length < 16 || !AudioHeader(input, ext.Equals(".wav", StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidDataException("无法识别音效，请检查 WAV 或 MP3 文件。");

                    string folder = Folder(kind, true);
                    string temp = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
                    try
                    {
                        input.Position = 0;
                        using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                            input.CopyTo(output);
                        string stem = Path.GetFileNameWithoutExtension(name);
                        for (int n = 2; File.Exists(Path.Combine(folder, name)) || Directory.Exists(Path.Combine(folder, name)); n++)
                            name = stem + " (" + n + ")" + ext;
                        File.Move(temp, Path.Combine(folder, name));
                        return name;
                    }
                    finally { if (File.Exists(temp)) File.Delete(temp); }
                }
            }
            catch (InvalidDataException) { throw; }
            catch (Exception ex)
            {
                throw new InvalidDataException(image ? "导入失败，请检查图片和目录权限。" :
                    "导入失败，请检查音效和目录权限。", ex);
            }
        }

        private static string Normalize(string text)
        {
            string value = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();
            if (value.Length == 0) throw new InvalidDataException("请输入台词。");
            if (value.Length > 60 || value.Split('\n').Length > 4)
                throw new InvalidDataException("每句最多 60 个字符、4 行。");
            return value;
        }

        private void ReadQuotes(bool force)
        {
            string folder = Folder("", false);
            string file = folder == null ? null : Path.Combine(folder, "quotes.json");
            if (file == null || !File.Exists(file))
            {
                if (quotes.Length > 0) quotes = new string[0];
                quoteBytes = -1;
                return;
            }
            var info = new FileInfo(file);
            if (!RegularFile(file) || info.Length > MB) throw new InvalidDataException();
            if (!force && quoteBytes == info.Length && modified == info.LastWriteTimeUtc) return;
            var items = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(file, Utf8)) as object[];
            if (items == null) throw new InvalidDataException();
            string[] result = items.Select(q => Normalize(q as string)).ToArray();
            if (result.Distinct().Count() != result.Length) throw new InvalidDataException();
            quotes = result;
            modified = info.LastWriteTimeUtc;
            quoteBytes = info.Length;
        }

        internal string[] Quotes
        {
            get
            {
                try { ReadQuotes(false); }
                catch (Exception) { /* Retain the last good list if the file is incomplete. */ }
                return (string[])quotes.Clone();
            }
        }

        internal void AddQuote(string text) { Change(null, Normalize(text)); }
        internal void RemoveQuote(string text) { Change(Normalize(text), null); }
        internal void EditQuote(string oldText, string newText) { Change(Normalize(oldText), Normalize(newText)); }

        private void Change(string oldText, string newText)
        {
            // Re-read before editing. Never replace a broken file with a stale list.
            try { ReadQuotes(true); }
            catch (Exception) { throw new InvalidDataException("无法读取自定义台词，请检查 custom/quotes.json。"); }
            var list = new List<string>(quotes);
            int index = oldText == null ? list.Count : list.IndexOf(oldText);
            if (index < 0) throw new InvalidDataException("台词已被移除，请重新选择。");
            if (oldText != null) list.RemoveAt(index);
            if (newText != null)
            {
                if (list.Contains(newText)) throw new InvalidDataException("已经添加过这句台词。");
                list.Insert(index, newText);
            }
            string json = new JavaScriptSerializer().Serialize(list);
            if (Utf8.GetByteCount(json) > MB) throw new InvalidDataException("自定义台词文件不能超过 1 MB。");
            try
            {
                string folder = Folder("", true);
                string file = Path.Combine(folder, "quotes.json");
                string temp = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    File.WriteAllText(temp, json, Utf8);
                    if (quoteBytes < 0) File.Move(temp, file);
                    else File.Replace(temp, file, null);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
                quotes = list.ToArray();
                quoteBytes = -1;
            }
            catch (Exception ex) { throw new InvalidDataException("无法保存台词，请检查目录权限。", ex); }
        }
    }
}
