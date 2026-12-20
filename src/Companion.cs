using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Media;

namespace Hajimi
{
    internal sealed class Preferences
    {
        public int Size = 1;
        // Older settings used three shared sizes. Keep that scale for both
        // components until a separate percentage has been saved.
        private int character, bubble;
        private int LegacyPercent { get { return Size == 0 ? 80 : Size == 2 ? 122 : 100; } }
        public int CharacterPercent
        {
            get { return character == 0 ? LegacyPercent : character; }
            set { character = Math.Max(60, Math.Min(160, value)); }
        }
        public int BubblePercent
        {
            get { return bubble == 0 ? LegacyPercent : bubble; }
            set { bubble = Math.Max(60, Math.Min(160, value)); }
        }
        public bool Reminders = true;
        public bool AutoCheckUpdates = true;
        public bool SilentUpdates = true;
        // Persisted IDs: 0 muted, 2 tone, 3 duck. ID 1 was retired.
        public int Sound = 2;
        public int Skin = 0;
        public string CustomSkin;
        public string CustomSound;
        // Position in the available client area. 0 and 1 stay attached to edges.
        public double X = 1;
        public double Y = 1;

        internal static Preferences Read(string path)
        {
            try
            {
                var p = new JavaScriptSerializer().Deserialize<Preferences>(File.ReadAllText(path));
                if (p != null && p.Size >= 0 && p.Size <= 2 && p.Sound >= 0 && p.Sound <= 3 &&
                    p.X >= 0 && p.X <= 1 && p.Y >= 0 && p.Y <= 1)
                {
                    if (p.Skin != 1) p.Skin = 0;
                    if (p.Sound == 1) p.Sound = 2;
                    return p;
                }
            }
            catch (Exception) { }
            return new Preferences();
        }

        internal void Write(string path)
        {
            string temp = path + ".tmp";
            try
            {
                File.WriteAllText(temp, new JavaScriptSerializer().Serialize(this), new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    internal sealed class QuoteBook
    {
        private sealed class Entry
        {
            public string text { get; set; }
            // In old files a non-positive weight disabled the line.
            public int? weight { get; set; }
        }

        private readonly Random rng = new Random();
        private readonly Queue<string> recent = new Queue<string>();
        private readonly string file;
        private readonly Personal personal;
        private string[] lines = { "喵～" };
        private string[] custom = new string[0];
        private string[] deck;
        private int remaining;
        private DateTime modified;

        internal QuoteBook(string file, Personal personal = null)
        {
            this.file = file;
            this.personal = personal;
        }

        private void Reload()
        {
            // A data-only reinstall can leave the running window in place.
            // Read on a bubble click, keeping the last valid lines on bad edits.
            try
            {
                DateTime stamp = File.GetLastWriteTimeUtc(file);
                if (stamp == modified) return;
                var list = new JavaScriptSerializer().Deserialize<Entry[]>(File.ReadAllText(file));
                if (list == null) return;
                var next = list.Where(q => q != null && q.weight.GetValueOrDefault(1) > 0
                    && !string.IsNullOrWhiteSpace(q.text)).Select(q => q.text.Trim()).ToArray();
                if (next.Length == 0) return;
                if (!next.SequenceEqual(lines)) { lines = next; deck = null; }
                modified = stamp;
            }
            catch (Exception) { }
        }

        private static string Key(string line)
        {
            return line.Replace("\r", "").Replace("\n", "");
        }

        internal string Next()
        {
            Reload();
            if (personal != null)
            {
                string[] next = personal.Quotes;
                if (!custom.SequenceEqual(next)) { custom = next; deck = null; }
            }
            if (deck == null)
            {
                // Layout-only line breaks should not give a quote extra chances.
                deck = lines.Concat(custom).GroupBy(Key).Select(group => group.First()).ToArray();
                remaining = deck.Length;
                while (recent.Count >= deck.Length) recent.Dequeue();
            }

            // Draw from the unplayed prefix, swapping each pick to the end.
            // Carry the last five across rounds, always leaving a legal first pick.
            if (remaining == 0) remaining = deck.Length;
            int index;
            do { index = rng.Next(remaining); } while (recent.Contains(Key(deck[index])));
            string choice = deck[index];
            deck[index] = deck[--remaining];
            deck[remaining] = choice;
            recent.Enqueue(Key(choice));
            if (recent.Count > Math.Min(5, deck.Length - 1)) recent.Dequeue();
            return choice;
        }
    }

    // Reuse decoded media. Each overlapping click has its own playback position.
    internal sealed class VoiceBank : IDisposable
    {
        private sealed class Voice
        {
            internal readonly MediaPlayer Player = new MediaPlayer();
            internal bool Busy;
            internal Voice(Uri uri, Action failed)
            {
                Player.Volume = 0.38;
                Player.MediaEnded += delegate { Player.Stop(); Busy = false; };
                Player.MediaFailed += delegate { Busy = false; if (failed != null) failed(); };
                Player.Open(uri);
            }
        }

        private sealed class Clip
        {
            private readonly List<Voice> voices = new List<Voice>();
            private readonly Uri uri;
            private readonly Action failed;

            internal Clip(string path, Action failed = null)
            {
                uri = new Uri(path, UriKind.Absolute);
                this.failed = failed;
                voices.Add(new Voice(uri, failed));
                voices.Add(new Voice(uri, failed));
            }

            internal void Play()
            {
                Voice v = voices.Find(item => !item.Busy);
                if (v == null)
                {
                    if (voices.Count >= 12) return;
                    voices.Add(v = new Voice(uri, failed));
                }
                v.Busy = true;
                v.Player.Position = TimeSpan.Zero;
                v.Player.Play();
            }

            internal void Close()
            {
                foreach (Voice v in voices) v.Player.Close();
                voices.Clear();
            }
        }

        private readonly string assets;
        private readonly Action<string> onCustomError;
        private int generation;
        private Clip down, up;

        internal VoiceBank(string assets, Action<string> onCustomError = null)
        {
            this.assets = assets;
            this.onCustomError = onCustomError;
        }

        internal void Select(int sound, string customPath = null)
        {
            Dispose();
            if (!string.IsNullOrEmpty(customPath))
            {
                int selected = generation;
                Action failure = delegate {
                    // A previous selection or another overlapping voice may fail late.
                    if (generation != selected) return;
                    Dispose();
                    if (onCustomError != null) onCustomError("无法播放自定义音效，请检查文件或更换格式。");
                };
                try { down = new Clip(customPath, failure); }
                catch (Exception) { failure(); }
                return;
            }
            if (sound == 0) return;
            string name = sound == 3 ? "Duck" : "Tone";
            down = new Clip(Path.Combine(assets, name + "Down.wav"));
            up = new Clip(Path.Combine(assets, name + "Up.wav"));
        }

        internal void Play(bool press)
        {
            Clip clip = press ? down : up;
            if (clip != null) clip.Play();
        }

        public void Dispose()
        {
            generation++;
            if (down != null) down.Close();
            if (up != null) up.Close();
            down = up = null;
        }
    }
}
