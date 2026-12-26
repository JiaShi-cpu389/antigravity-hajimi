using System;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Hajimi
{
    internal sealed class StarWindow : Window
    {
        private readonly StarBoard board;
        private readonly Stopwatch clock = new Stopwatch();
        private bool left, right;
        private double target;

        internal StarWindow(ImageSource image, int best, Action<int> saveBest, Action<StarCue> play = null)
        {
            Title = "哈基米接星星";
            ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            var area = SystemParameters.WorkArea;
            double scale = Math.Min(1, Math.Min(area.Width / (StarSky.W + 24), area.Height / (StarSky.H + 24)));
            Width = StarSky.W * scale;
            Height = StarSky.H * scale;
            board = new StarBoard(image, best, saveBest, play);
            Content = new Viewbox { Child = board };
            MouseMove += delegate(object sender, MouseEventArgs e) {
                var p = e.GetPosition(board);
                board.Hover(p);
                if (board.Playing && !left && !right && p.Y >= 58) target = p.X;
            };
            MouseLeave += delegate { board.Hover(new Point(-1, -1)); };
            MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e) {
                var p = e.GetPosition(board);
                switch (board.Hit(p))
                {
                    case StarBoard.Control.Close: Close(); break;
                    case StarBoard.Control.Play: Toggle(); break;
                    default:
                        if (board.Playing) target = p.X;
                        else if (p.Y <= 52 && e.LeftButton == MouseButtonState.Pressed) DragMove();
                        break;
                }
            };
            KeyDown += OnPress;
            KeyUp += delegate(object sender, KeyEventArgs e) {
                if (e.Key == Key.Left || e.Key == Key.A) left = false;
                if (e.Key == Key.Right || e.Key == Key.D) right = false;
            };
            Deactivated += delegate { Pause(); };
            Closed += delegate { StopFrames(); };
        }

        private void OnPress(object sender, KeyEventArgs e)
        {
            if (e.IsRepeat) return;
            switch (e.Key)
            {
                case Key.Left: case Key.A: left = board.Playing; break;
                case Key.Right: case Key.D: right = board.Playing; break;
                case Key.Return: case Key.Space: Toggle(); break;
                case Key.Escape: if (board.Playing) Pause(); else Close(); break;
                default: return;
            }
            e.Handled = true;
        }

        private void Toggle()
        {
            if (board.Playing) { Pause(); return; }
            board.Start();
            target = board.Round.PlayerX;
            clock.Restart();
            CompositionTarget.Rendering += Frame;
        }

        private void Frame(object sender, EventArgs e)
        {
            double dt = clock.Elapsed.TotalSeconds;
            if (dt < 0.012) return;
            if (dt > 0.75) { Pause(); return; }
            clock.Restart();
            if (left || right) target = board.Round.PlayerX + ((right ? 1 : 0) - (left ? 1 : 0)) * dt * 620;
            board.Advance(dt, target);
            if (!board.Playing) StopFrames();
        }

        private void StopFrames()
        {
            CompositionTarget.Rendering -= Frame;
            clock.Reset();
            left = right = false;
        }

        private void Pause()
        {
            if (!board.Playing) return;
            StopFrames();
            board.Pause();
        }
    }

    internal sealed class StarBoard : FrameworkElement
    {
        internal enum Control { None, Play, Close }
        private static readonly Rect Button = new Rect(100, 435, 232, 54);
        private static readonly Rect Quit = new Rect(378, 9, 44, 44);
        private static readonly Rect Break = new Rect(332, 9, 44, 44);
        private static readonly Typeface Face = new Typeface(new FontFamily("Segoe UI, Microsoft YaHei UI"),
            FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        private static readonly Typeface Normal = new Typeface("Microsoft YaHei UI");
        private static readonly Brush White = Brushes.White, Hint = StarArt.Paint("#D5DCFF");
        private static readonly Brush Ink = StarArt.Paint("#312452"), Gold = StarArt.Gold;
        private static readonly Brush Shade = StarArt.Paint("#78131840"), Wash = StarArt.Paint("#3810153A");
        private static readonly Brush Tail = StarArt.Fade("#00DDFCFF", "#C2DFFCFF");
        private static readonly Brush SunTail = StarArt.Fade("#00FFE6A0", "#FFFFE6A0");
        private static readonly Brush ButtonFill = StarArt.Fade("#FFF3B0", "#FFB775");
        private static readonly Pen Hairline = new Pen(StarArt.Paint("#65D5D4FF"), 1);
        private static readonly Pen Line = new Pen(White, 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        private static readonly Pen Lane = new Pen(StarArt.Paint("#B1F9ECFF"), 1.6) { DashStyle = DashStyles.Dot };
        private static readonly Geometry PlayIcon = StarArt.Curve("M-5 -7 Q-5 -9 -3 -8 L7 -1 Q9 0 7 1 L-3 8 Q-5 9 -5 7Z");
        private readonly ImageSource cat, sky;
        private readonly Action<int> saveBest;
        private readonly Action<StarCue> play;
        private int best, gained;
        private double lastX, lastHit = -10;
        private bool record;
        private Control hover;
        internal StarRound Round { get; private set; }
        internal bool Playing { get; private set; }
        private bool Paused { get { return !Playing && Round != null && !Round.Finished; } }

        internal StarBoard(ImageSource image, int best, Action<int> saveBest, Action<StarCue> play = null)
        {
            Width = StarSky.W;
            Height = StarSky.H;
            cat = image;
            sky = StarSky.Make();
            this.best = best;
            this.saveBest = saveBest;
            this.play = play;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        }

        internal Control Hit(Point p)
        {
            if (Quit.Contains(p)) return Control.Close;
            if ((Playing ? Break : Button).Contains(p)) return Control.Play;
            return Control.None;
        }

        internal void Hover(Point p)
        {
            var next = Hit(p);
            if (hover == next) return;
            hover = next;
            Cursor = next == Control.None ? Cursors.Arrow : Cursors.Hand;
            InvalidateVisual();
        }

        internal void Start()
        {
            if (Playing) return;
            if (!Paused)
            {
                Round = new StarRound(Environment.TickCount);
                record = false;
                lastHit = -10;
            }
            Playing = true;
            Hover(new Point(-1, -1));
            InvalidateVisual();
        }

        internal void Pause()
        {
            Playing = false;
            Hover(new Point(-1, -1));
            InvalidateVisual();
        }

        internal void Advance(double elapsed, double x)
        {
            if (!Playing) return;
            Round.Step(elapsed, x, Catch);
            if (Round.Finished)
            {
                Pause();
                if (play != null) play(StarCue.Finish);
                if (Round.Score > best)
                {
                    record = true;
                    best = Round.Score;
                    saveBest(best);
                }
            }
            InvalidateVisual();
        }

        private void Catch(double x, bool gold, int points)
        {
            if (play != null) play(gold ? StarCue.Gold : StarCue.Sparkle);
            lastHit = Round.Elapsed;
            lastX = x;
            gained = points;
        }

        private void Label(DrawingContext d, string text, double x, double y, double size, Brush brush, bool bold = true)
        {
            var type = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                bold ? Face : Normal, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            d.DrawText(type, new Point(x - type.Width * 0.5, y - type.Height * 0.5));
        }

        private void Cat(DrawingContext d, double center, double bottom, double width)
        {
            double size = width / Math.Max(cat.Width, cat.Height);
            double w = cat.Width * size, h = cat.Height * size;
            d.DrawImage(cat, new Rect(center - w / 2, bottom - h, w, h));
        }

        protected override void OnRender(DrawingContext d)
        {
            d.PushClip(StarSky.Frame);
            d.DrawImage(sky, new Rect(0, 0, Width, Height));
            if (Playing) Playfield(d);
            else Cover(d);
            Circle(d, 400, hover == Control.Close);
            d.DrawLine(Line, new Point(395, 26), new Point(405, 36));
            d.DrawLine(Line, new Point(395, 36), new Point(405, 26));
            d.DrawRoundedRectangle(null, Hairline, new Rect(.5, .5, Width - 1, Height - 1), 23, 23);
            d.Pop();
        }

        private static void Circle(DrawingContext d, double x, bool over)
        {
            d.DrawEllipse(over ? Ink : Wash, Hairline, new Point(x, 31), 16, 16);
        }

        private void Cover(DrawingContext d)
        {
            bool result = Round != null && Round.Finished;
            StarArt.Glint(d, 26, 30, 10, Gold);
            Label(d, "最高分  " + best, 77, 30, 14, Hint);
            if (result)
            {
                string comment = Round.Score == StarRound.MaxScore ? "满分！气泡上的星星变金色啦！" :
                    record ? "新纪录！这次有点厉害喵！" : "今晚的星星，分你一半！";
                Label(d, comment, 216, 83, 19, Gold);
                Label(d, Round.Score + " 分", 216, 139, 52, White);
                Label(d, "接住 " + Round.Caught + " 颗     ·     最长连击 " + Round.BestCombo, 216, 187, 16, White);
            }
            else
            {
                string title = Paused ? "星空暂停中" : "哈基米接星星";
                Label(d, Paused ? "我在这儿等你喵" : "✦   2 0   秒   挑   战   ✦", 216, 75, 15, Gold);
                Label(d, title, 216, 128, 39, Ink);
                Label(d, title, 216, 125, 39, White);
                if (Paused) Label(d, "已得 " + Round.Score + " 分   ·   还剩 " +
                    (StarRound.Duration - Round.Elapsed).ToString("0.0") + " 秒", 216, 178, 17, White);
                else
                {
                    StarArt.Draw(d, 91, 178, 12, false);
                    Label(d, "+1", 118, 178, 16, White);
                    StarArt.Draw(d, 154, 178, 12, true);
                    Label(d, "+3", 182, 178, 16, White);
                    Label(d, "每连中 5 颗再 +2", 274, 178, 15, White);
                }
            }
            var glow = new RadialGradientBrush(StarArt.Paint("#A8FFE7C7").Color, Colors.Transparent);
            d.DrawEllipse(glow, null, new Point(216, 341), 184, 170);
            d.DrawEllipse(Shade, new Pen(StarArt.Paint("#E7D5FF"), 2), new Point(216, 404), 125, 14);
            Cat(d, 216, 405, 200);
            StarArt.Draw(d, 84, 293, 29, false);
            StarArt.Draw(d, 339, 245, 26, true);
            StarArt.Draw(d, 358, 355, 17, true);
            foreach (var p in new[] { new Point(98, 372), new Point(321, 299), new Point(48, 264), new Point(143, 230) })
                StarArt.Glint(d, p.X, p.Y, 8, White);
            d.DrawRoundedRectangle(StarArt.Paint("#B85D50"), null, new Rect(100, 440, 232, 54), 27, 27);
            d.DrawRoundedRectangle(hover == Control.Play ? Gold : ButtonFill, new Pen(StarArt.Paint("#FFF9D0"), 1.5), Button, 27, 27);
            d.PushTransform(new TranslateTransform(166, 462));
            d.DrawGeometry(Ink, null, PlayIcon);
            d.Pop();
            Label(d, result ? "再来一局" : Paused ? "继续游戏" : "开始游戏", 232, 461, 20, Ink);
            Label(d, "移动鼠标或按 ← → 键接星星", 216, 519, 14, Hint, false);
        }

        private void Playfield(DrawingContext d)
        {
            var round = Round;
            double left = StarRound.Duration - round.Elapsed;
            double age = round.Elapsed - lastHit;
            double x = round.PlayerX;
            const double y = StarRound.CatchY;
            d.DrawRectangle(Wash, null, new Rect(0, 0, Width, Height));
            d.DrawLine(Lane, new Point(12, y), new Point(420, y));
            d.DrawEllipse(Shade, null, new Point(x, 473), 42, 7);
            Cat(d, x, 473, 83);
            d.DrawRoundedRectangle(round.Combo > 4 ? Gold : StarArt.Ice, null,
                new Rect(x - StarRound.Radius, y - 2, 2 * StarRound.Radius, 4), 2, 2);
            foreach (var star in round.Drops)
            {
                double trail = Math.Max(0, Math.Min(star.Y - 63, 49));
                d.DrawRoundedRectangle(star.Gold ? SunTail : Tail, null,
                    new Rect(star.X - 2, star.Y - trail, 4, trail), 2, 2);
                StarArt.Draw(d, star.X, star.Y, star.Gold ? 19 : 16, star.Gold);
            }
            if (age < 0.43)
            {
                double t = age / 0.43;
                d.PushOpacity(1 - t * t);
                Label(d, "+" + gained, lastX, y - 22 - t * 35, 23, Gold);
                for (int i = 0; i < 8; i++)
                {
                    double r = 14 + 37 * t, a = Math.PI * i / 4;
                    StarArt.Glint(d, lastX + r * Math.Cos(a), y + r * Math.Sin(a),
                        7 * (1 - t), i % 2 == 0 ? Gold : White);
                }
                d.Pop();
            }
            d.DrawRectangle(Shade, null, new Rect(0, 0, Width, 60));
            StarArt.Draw(d, 32, 30, 14, true);
            Label(d, round.Score.ToString(), 69, 29, 26, White);
            if (round.Combo >= 2) Label(d, round.Combo + " 连击", 158, 30, 16, Gold);
            Label(d, left.ToString("0.0") + " 秒", 282, 30, 17, left <= 5 ? Gold : Hint);
            d.DrawRectangle(StarArt.Ice, null, new Rect(0, 58, Width * left / StarRound.Duration, 2));
            Circle(d, 354, hover == Control.Play);
            foreach (int pos in new[] { 351, 357 }) d.DrawLine(Line, new Point(pos, 26), new Point(pos, 36));
            Label(d, "←  →   左右移动        空格   暂停", 216, 517, 14, Hint, false);
        }
    }
}
