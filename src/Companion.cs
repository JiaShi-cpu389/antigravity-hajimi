using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Media;

namespace Hajimi
{
    // IDs are saved in settings.json. Keep retired ID 1 unused.
    internal static class Sounds
    {
        internal const int Default = 2;

        internal sealed class Effect
        {
            internal readonly int Id;
            internal readonly string Label, Down, Up;

            internal Effect(int id, string label, string down = null, string up = null)
            {
                Id = id;
                Label = label;
                Down = down;
                Up = up;
            }
        }

        private static readonly Effect[] effects = {
            new Effect(0, "静音"),
            new Effect(Default, "嘀嘟", "ToneDown.wav", "ToneUp.wav"),
            new Effect(3, "鸭鸭", "DuckDown.wav", "DuckUp.wav"),
            new Effect(4, "软糖猫爪", "JellyPaw.wav"),
            new Effect(5, "布丁木琴", "PuddingMallet.wav"),
            new Effect(6, "星砂轻触", "Stardust.wav"),
            new Effect(7, "双星铃", "TwinBell.wav"),
            new Effect(8, "魔法滑音", "MagicSlide.wav"),
            new Effect(9, "午后和弦", "AfternoonChord.wav"),
            new Effect(10, "歪头喵", "CuriousMeow.wav"),
            new Effect(11, "撒娇喵", "SweetMeow.wav")
        };
        internal static readonly int[] Ids = effects.Select(effect => effect.Id).ToArray();

        internal static Effect Get(int id)
        {
            return Array.Find(effects, effect => effect.Id == id) ??
                Array.Find(effects, effect => effect.Id == Default);
        }

        internal static string Name(int id) { return Get(id).Label; }
    }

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
        public int Sound = Sounds.Default;
        public int Skin = 0;
        public int StarBest;
        public string CustomSkin;
        public string CustomSound;
        // Position in the available client area. 0 and 1 stay attached to edges.
        public double X = 1;
        public double Y = 1;
        public bool Mirrored;

        // The transparent space for the bubble switches sides with the cat.
        // Keep the current orientation on free drops, flip only at an edge.
        internal void SetPosition(double x, double y)
        {
            X = Bounds.Clamp(x);
            Y = Bounds.Clamp(y);
            if (X == 0 || X == 1) Mirrored = X == 0;
        }

        internal static Preferences Read(string path)
        {
            try
            {
                var p = new JavaScriptSerializer().Deserialize<Preferences>(File.ReadAllText(path));
                if (p != null && p.Size >= 0 && p.Size <= 2 &&
                    p.X >= 0 && p.X <= 1 && p.Y >= 0 && p.Y <= 1)
                {
                    if (p.Skin != 1) p.Skin = 0;
                    p.Sound = Sounds.Get(p.Sound).Id;
                    if (p.StarBest < 0 || p.StarBest > StarRound.MaxScore) p.StarBest = 0;
                    p.SetPosition(p.X, p.Y); // Older settings have no mirror flag.
                    return p;
                }
            }
            catch (Exception) { }
            return new Preferences();
        }

        internal void RecordStars(int score, string path)
        {
            if (score <= StarBest || score > StarRound.MaxScore) return;
            StarBest = score;
            Write(path);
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

    // Reuse the IDs of the three built-in, single-shot clips.
    internal enum StarCue { Sparkle = 6, Gold = 7, Finish = 9 }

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
        internal int Generation { get; private set; }
        private Clip down, up;
        private Sounds.Effect active;
        private readonly Dictionary<StarCue, Clip> starClips = new Dictionary<StarCue, Clip>();

        internal VoiceBank(string assets, Action<string> onCustomError = null)
        {
            this.assets = assets;
            this.onCustomError = onCustomError;
        }

        internal void Select(int sound, string customPath = null)
        {
            var effect = string.IsNullOrEmpty(customPath) ? Sounds.Get(sound) : null;
            // Repeated previews of the same built-in sound can overlap too.
            if (effect != null && active == effect) return;
            Dispose();
            if (effect == null)
            {
                int selected = Generation;
                Action failure = delegate {
                    // A previous selection or another overlapping voice may fail late.
                    if (Generation != selected) return;
                    Dispose();
                    if (onCustomError != null) onCustomError("无法播放自定义音效，请检查文件或更换格式。");
                };
                try { down = new Clip(customPath, failure); }
                catch (Exception) { failure(); }
                return;
            }
            OpenBuiltIn(effect);
        }

        private void OpenBuiltIn(Sounds.Effect effect)
        {
            if (effect.Down != null) down = new Clip(Path.Combine(assets, effect.Down));
            if (effect.Up != null) up = new Clip(Path.Combine(assets, effect.Up));
            active = effect;
        }

        // A same-version reinstall can replace a WAV while MediaPlayer still
        // holds the previous file. Reload on Show, never on individual clicks.
        internal void ReloadBuiltIn()
        {
            ReleaseStars();
            if (active == null || active.Down == null) return;
            var effect = active;
            Dispose();
            OpenBuiltIn(effect);
        }

        internal void Play(bool press)
        {
            Clip clip = press ? down : up;
            if (clip != null) clip.Play();
        }

        internal void PlayStar(StarCue cue)
        {
            if (down == null) return; // Muted or closed. Never replace the selected click sound.
            var effect = Sounds.Get((int)cue);
            if (active == effect) { down.Play(); return; }
            Clip clip;
            if (!starClips.TryGetValue(cue, out clip))
            {
                clip = new Clip(Path.Combine(assets, effect.Down));
                starClips.Add(cue, clip);
            }
            clip.Play();
        }

        internal void ReleaseStars()
        {
            foreach (var clip in starClips.Values) clip.Close();
            starClips.Clear();
        }

        public void Dispose()
        {
            Generation++;
            ReleaseStars();
            active = null;
            if (down != null) down.Close();
            if (up != null) up.Close();
            down = up = null;
        }
    }
}
