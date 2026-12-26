using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace Hajimi;

internal sealed class StarWindow : Window
{
    private readonly StarBoard board;
    private readonly DispatcherTimer frames = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly Stopwatch clock = new();
    private readonly HashSet<Key> held = new();
    private double target;

    internal StarWindow(Bitmap image, int best, Action<int> saveBest, Action<StarCue> play = null)
    {
        Title = "哈基米接星星";
        CanResize = false;
        SystemDecorations = SystemDecorations.None;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var screen = Screens.Primary;
        double scale = 1;
        if (screen != null && screen.WorkingArea.Width > 0 && screen.WorkingArea.Height > 0)
        {
            var area = screen.WorkingArea.Size.ToSize(screen.Scaling);
            scale = Math.Min(1, Math.Min(area.Width / (StarSky.W + 24), area.Height / (StarSky.H + 24)));
        }
        Width = StarSky.W * scale;
        Height = StarSky.H * scale;
        board = new StarBoard(image, best, saveBest, play);
        Content = new Viewbox { Child = board };
        frames.Tick += Frame;
        PointerMoved += (_, e) => {
            var p = e.GetPosition(board);
            board.Hover(p);
            if (board.Playing && !LeftHeld && !RightHeld && p.Y >= 58) target = p.X;
        };
        PointerExited += (_, _) => board.Hover(new Point(-1, -1));
        PointerPressed += (_, e) => {
            var point = e.GetCurrentPoint(board);
            if (!point.Properties.IsLeftButtonPressed) return;
            var p = point.Position;
            switch (board.Hit(p))
            {
                case StarBoard.HitTarget.Close: Close(); break;
                case StarBoard.HitTarget.Play: Toggle(); break;
                default:
                    if (board.Playing) target = p.X;
                    else if (p.Y <= 52) BeginMoveDrag(e);
                    break;
            }
        };
        Opened += (_, _) => board.Focus();
        KeyDown += OnPress;
        KeyUp += (_, e) => held.Remove(e.Key);
        Deactivated += (_, _) => LostActivation();
        Closed += (_, _) => {
            StopFrames();
            frames.Tick -= Frame;
            board.Dispose();
        };
    }

    private bool LeftHeld => held.Contains(Key.Left) || held.Contains(Key.A);
    private bool RightHeld => held.Contains(Key.Right) || held.Contains(Key.D);

    private void OnPress(object sender, KeyEventArgs e)
    {
        if (!held.Add(e.Key)) return;
        switch (e.Key)
        {
            case Key.Left: case Key.A: case Key.Right: case Key.D: break;
            case Key.Enter: case Key.Space: Toggle(); break;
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
        frames.Start();
    }

    private void Frame(object sender, EventArgs e)
    {
        double dt = clock.Elapsed.TotalSeconds;
        if (dt < 0.012) return;
        if (dt > 0.75) { Pause(); return; }
        clock.Restart();
        if (LeftHeld || RightHeld)
            target = board.Round.PlayerX + ((RightHeld ? 1 : 0) - (LeftHeld ? 1 : 0)) * dt * 620;
        board.Advance(dt, target);
        if (!board.Playing) StopFrames();
    }

    private void StopFrames()
    {
        frames.Stop();
        clock.Reset();
    }

    internal void LostActivation()
    {
        held.Clear();
        Pause();
    }

    private void Pause()
    {
        if (!board.Playing) return;
        StopFrames();
        board.Pause();
    }
}

internal sealed class StarBoard : Control, IDisposable
{
    internal enum HitTarget { None, Play, Close }
    private static readonly Rect Button = new(100, 435, 232, 54);
    private static readonly Rect Quit = new(378, 9, 44, 44);
    private static readonly Rect Break = new(332, 9, 44, 44);
    private static readonly Typeface Face = new(FontFamily.Default, weight: FontWeight.Bold);
    private static readonly Typeface Normal = new(FontFamily.Default);
    private static readonly IBrush White = Brushes.White, Hint = StarArt.Paint("#D5DCFF");
    private static readonly IBrush Ink = StarArt.Paint("#312452"), Gold = StarArt.Gold;
    private static readonly IBrush Shade = StarArt.Paint("#78131840"), Wash = StarArt.Paint("#3810153A");
    private static readonly IBrush Tail = StarArt.Fade("#00DDFCFF", "#C2DFFCFF");
    private static readonly IBrush SunTail = StarArt.Fade("#00FFE6A0", "#FFFFE6A0");
    private static readonly IBrush ButtonFill = StarArt.Fade("#FFF3B0", "#FFB775");
    private static readonly Pen Hairline = new(StarArt.Paint("#65D5D4FF"), 1);
    private static readonly Pen Line = new(White, 2) { LineCap = PenLineCap.Round };
    private static readonly Pen Lane = new(StarArt.Paint("#B1F9ECFF"), 1.6) { DashStyle = DashStyle.Dot };
    private static readonly Geometry PlayIcon = StarArt.Curve("M-5 -7 Q-5 -9 -3 -8 L7 -1 Q9 0 7 1 L-3 8 Q-5 9 -5 7Z");
    private readonly Cursor hand = new(StandardCursorType.Hand);
    private readonly Bitmap cat;
    private RenderTargetBitmap sky;
    private readonly Action<int> saveBest;
    private readonly Action<StarCue> play;
    private int best, gained;
    private double lastX, lastHit = -10;
    private bool record;
    private HitTarget hover;
    internal StarRound Round { get; private set; }
    internal bool Playing { get; private set; }
    private bool Paused => !Playing && Round != null && !Round.Finished;

    internal StarBoard(Bitmap image, int best, Action<int> saveBest, Action<StarCue> play = null)
    {
        Width = StarSky.W;
        Height = StarSky.H;
        Focusable = true;
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
        cat = image;
        this.best = best;
        this.saveBest = saveBest;
        this.play = play;
    }

    public void Dispose()
    {
        // The owner of the overlay still uses the character bitmap.
        sky?.Dispose();
        hand.Dispose();
    }

    internal HitTarget Hit(Point p)
    {
        if (Quit.Contains(p)) return HitTarget.Close;
        if ((Playing ? Break : Button).Contains(p)) return HitTarget.Play;
        return HitTarget.None;
    }

    internal void Hover(Point p)
    {
        var next = Hit(p);
        if (hover == next) return;
        hover = next;
        Cursor = next == HitTarget.None ? null : hand;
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
            play?.Invoke(StarCue.Finish);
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
        play?.Invoke(gold ? StarCue.Gold : StarCue.Sparkle);
        lastHit = Round.Elapsed;
        lastX = x;
        gained = points;
    }

    private static void Label(DrawingContext d, string text, double x, double y, double size, IBrush brush, bool bold = true)
    {
        var type = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            bold ? Face : Normal, size, brush);
        d.DrawText(type, new Point(x - type.Width * 0.5, y - type.Height * 0.5));
    }

    private void Cat(DrawingContext d, double center, double bottom, double width)
    {
        double size = width / Math.Max(cat.Size.Width, cat.Size.Height);
        double w = cat.Size.Width * size, h = cat.Size.Height * size;
        d.DrawImage(cat, new Rect(center - w / 2, bottom - h, w, h));
    }

    public override void Render(DrawingContext d)
    {
        using var clip = d.PushClip(new RoundedRect(new Rect(0, 0, Width, Height), 23));
        sky ??= StarSky.Make();
        d.DrawImage(sky, new Rect(0, 0, Width, Height));
        if (Playing) Playfield(d);
        else Cover(d);
        Circle(d, 400, hover == HitTarget.Close);
        d.DrawLine(Line, new Point(395, 26), new Point(405, 36));
        d.DrawLine(Line, new Point(395, 36), new Point(405, 26));
        d.DrawRectangle(null, Hairline, new Rect(.5, .5, Width - 1, Height - 1), 23, 23);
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
        var glow = StarArt.Glow("#A8FFE7C7");
        d.DrawEllipse(glow, null, new Point(216, 341), 184, 170);
        d.DrawEllipse(Shade, new Pen(StarArt.Paint("#E7D5FF"), 2), new Point(216, 404), 125, 14);
        Cat(d, 216, 405, 200);
        StarArt.Draw(d, 84, 293, 29, false);
        StarArt.Draw(d, 339, 245, 26, true);
        StarArt.Draw(d, 358, 355, 17, true);
        foreach (var p in new[] { new Point(98, 372), new Point(321, 299), new Point(48, 264), new Point(143, 230) })
            StarArt.Glint(d, p.X, p.Y, 8, White);
        d.DrawRectangle(StarArt.Paint("#B85D50"), null, new Rect(100, 440, 232, 54), 27, 27);
        d.DrawRectangle(hover == HitTarget.Play ? Gold : ButtonFill, new Pen(StarArt.Paint("#FFF9D0"), 1.5), Button, 27, 27);
        using (d.PushTransform(Matrix.CreateTranslation(166, 462)))
            d.DrawGeometry(Ink, null, PlayIcon);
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
        d.DrawRectangle(round.Combo > 4 ? Gold : StarArt.Ice, null,
            new Rect(x - StarRound.Radius, y - 2, 2 * StarRound.Radius, 4), 2, 2);
        foreach (var star in round.Drops)
        {
            double trail = Math.Max(0, Math.Min(star.Y - 63, 49));
            d.DrawRectangle(star.Gold ? SunTail : Tail, null,
                new Rect(star.X - 2, star.Y - trail, 4, trail), 2, 2);
            StarArt.Draw(d, star.X, star.Y, star.Gold ? 19 : 16, star.Gold);
        }
        if (age < 0.43)
        {
            double t = age / 0.43;
            using var fade = d.PushOpacity(1 - t * t);
            Label(d, "+" + gained, lastX, y - 22 - t * 35, 23, Gold);
            for (int i = 0; i < 8; i++)
            {
                double r = 14 + 37 * t, a = Math.PI * i / 4;
                StarArt.Glint(d, lastX + r * Math.Cos(a), y + r * Math.Sin(a),
                    7 * (1 - t), i % 2 == 0 ? Gold : White);
            }
        }
        d.DrawRectangle(Shade, null, new Rect(0, 0, Width, 60));
        StarArt.Draw(d, 32, 30, 14, true);
        Label(d, round.Score.ToString(), 69, 29, 26, White);
        if (round.Combo >= 2) Label(d, round.Combo + " 连击", 158, 30, 16, Gold);
        Label(d, left.ToString("0.0") + " 秒", 282, 30, 17, left <= 5 ? Gold : Hint);
        d.DrawRectangle(StarArt.Ice, null, new Rect(0, 58, Width * left / StarRound.Duration, 2));
        Circle(d, 354, hover == HitTarget.Play);
        foreach (int pos in new[] { 351, 357 }) d.DrawLine(Line, new Point(pos, 26), new Point(pos, 36));
        Label(d, "←  →   左右移动        空格   暂停", 216, 517, 14, Hint, false);
    }
}
