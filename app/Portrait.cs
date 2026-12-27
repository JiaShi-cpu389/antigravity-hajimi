using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;

namespace Hajimi;

// Keep the same drawing coordinates as the original artwork. Only the outline
// and the cat are reflected. Text and quota bars always read left to right.
internal sealed class Portrait(Preferences prefs) : Control
{
    private static readonly Geometry Rim = StarArt.Curve(
        "M384 56 C452 56 488 61 540 69 C573 59 639 5 668 25 C691 41 696 104 698 151 " +
        "C726 183 741 215 741 258 C741 370 593 446 384 446 C175 446 27 370 27 258 " +
        "C27 215 42 183 70 151 C72 104 77 41 100 25 C129 5 195 59 228 69 C280 61 316 56 384 56Z");
    private static readonly Geometry Ears = StarArt.Curve(
        "M110 114 Q109 66 123 60 Q135 56 177 85 Q137 95 110 114Z M658 114 Q659 66 645 60 Q633 56 591 85 Q631 95 658 114Z");
    private static readonly Geometry Spark = StarArt.Curve(
        "M259 486 Q263 476 268 486 C276 507 281 513 304 520 Q314 524 304 529 C281 537 276 542 268 564 " +
        "Q264 575 259 564 C251 542 246 537 223 529 Q213 524 223 520 C246 513 251 507 259 486Z");
    private static readonly Typeface Type = new(FontFamily.Default, FontStyle.Normal, FontWeight.Bold);
    private static readonly IBrush Dark = StarArt.Paint("#242839"), Purple = StarArt.Paint("#6762D1"),
        Ink = StarArt.Paint("#354366"), Lavender = StarArt.Paint("#C5B5FC"), Lilac = StarArt.Paint("#A096F9"),
        Pink = StarArt.Paint("#FFC0D6"), Plum = StarArt.Paint("#B395C8");
    private static readonly IBrush MenuDay = StarArt.Paint("#F5F1FF"), MenuNight = StarArt.Paint("#302C48"),
        MenuDayHot = StarArt.Paint("#E4DBFF"), MenuNightHot = StarArt.Paint("#504572");
    private static readonly Pen MenuEdge = new(Lavender, 1.4),
        DayLines = new(StarArt.Paint("#6957B1"), 2, lineCap: PenLineCap.Round),
        NightLines = new(StarArt.Paint("#E1D8FF"), 2, lineCap: PenLineCap.Round);
    internal Bitmap Avatar { get; set; }
    internal string Message { get; set; }
    internal Quota Value { get; set; }
    internal bool Pressed { get; set; }
    internal bool HotStar { get; set; }
    internal bool MenuVisible { get; set; }
    internal bool HotMenu { get; set; }
    internal double Flight { get; set; } = 1;
    internal bool Expanded => Message != null || Value != null;
    private bool Left => prefs.Mirrored;
    private double C => prefs.CharacterPercent * 0.003;
    private double B => prefs.BubblePercent * 0.003;
    private double CatSize => (prefs.CustomSkin == null ? 610 : 552) * C;
    internal double FullWidth => Math.Max(670 * C + 356 * B, 768 * B);
    internal double FullHeight => 570 * C + 456 * B;
    internal double Side => CatSize;
    private Rect CatBounds => new(Left ? 0 : Width - CatSize, Height - CatSize, CatSize, CatSize);
    // Align horizontally with the shortcut and leave the tips of the ears clear.
    internal Point MenuAnchor => new(MenuBounds.Center.X, CatBounds.Top);
    internal Rect MenuBounds
    {
        get
        {
            double size = Math.Clamp(CatSize * .125, 20, 34);
            double inset = CatSize * .03;
            return new Rect(Left ? inset : Width - inset - size, Height - CatSize * .91, size, size);
        }
    }
    internal void Resize()
    {
        Width = Expanded ? FullWidth : CatSize;
        Height = Expanded ? FullHeight : CatSize;
        InvalidateVisual();
    }

    private Point Map(double x, double y) => new(Left ? Width - x * B : x * B, y * B);
    internal bool OnStar(Point p) => Expanded && ((Vector)(p - Map(264, 524))).Length <= 59 * B;
    internal bool OnBubble(Point p)
    {
        if (!Expanded) return false;
        var b = new Point((Left ? Width - p.X : p.X) / B, p.Y / B);
        return OnStar(p) || ((Vector)(b - new Point(356, 602))).Length <= 26 || Rim.FillContains(b);
    }
    internal bool OnCat(Point p) => CatBounds.Contains(p);
    internal bool OnMenu(Point p) => MenuVisible && MenuBounds.Contains(p);

    private void DrawMenuButton(DrawingContext dc, bool dark)
    {
        var box = MenuBounds;
        double scale = box.Width / 24;
        using var transform = dc.PushTransform(new Matrix(scale, 0, 0, scale, box.X, box.Y));
        var fill = dark ? (HotMenu ? MenuNightHot : MenuNight) : (HotMenu ? MenuDayHot : MenuDay);
        dc.DrawRectangle(fill, MenuEdge, new Rect(.7, .7, 22.6, 22.6), 6.72, 6.72);
        for (int y = 7; y <= 17; y += 5)
            dc.DrawLine(dark ? NightLines : DayLines, new Point(6.5, y), new Point(17.5, y));
    }

    public override void Render(DrawingContext dc)
    {
        if (Avatar == null) return;
        var px = Avatar.PixelSize;
        double ratio = CatSize / Math.Max(px.Width, px.Height);
        double w = px.Width * ratio, h = px.Height * ratio;
        if (Pressed) { h *= 0.9; w *= 1.025; }
        double x = Width - (CatSize + w) / 2;
        // Keep the route to the button hoverable even beside a narrow custom skin.
        if (px.Width != px.Height) dc.DrawRectangle(Brushes.Transparent, null, CatBounds);
        using (dc.PushTransform(Left ? new Matrix(-1, 0, 0, 1, Width, 0) : Matrix.Identity))
            dc.DrawImage(Avatar, new Rect(x, Height - h, w, h));
        bool dark = ActualThemeVariant == ThemeVariant.Dark;
        if (MenuVisible) DrawMenuButton(dc, dark);
        if (!Expanded) return;

        IBrush bg = dark ? Dark : Brushes.White, accent = dark ? Lavender : Purple, body = dark ? Brushes.White : Ink;
        var edge = new Pen(dark ? Lavender : Lilac, 16, lineJoin: PenLineJoin.Round);
        using (dc.PushTransform(new Matrix(Left ? -B : B, 0, 0, B, Left ? Width : 0, 0)))
        {
            dc.DrawGeometry(bg, edge, Rim);
            dc.DrawGeometry(dark ? Plum : Pink, null, Ears);
            dc.DrawGeometry(HotStar || prefs.StarBest == StarRound.MaxScore ? StarArt.Gold : bg, edge, Spark);
            dc.DrawEllipse(bg, new Pen(edge.Brush, 13), new Point(356, 602), 19, 19);
        }
        var center = Map(384, 0);
        using (dc.PushTransform(new Matrix(B, 0, 0, B, center.X, 0)))
        {
            if (Value?.Limits.Count > 0)
            {
                var rows = Value.Limits;
                if (rows.Count == 1)
                {
                    var row = rows[0];
                    Text(dc, "Gemini · " + row.Name + "剩余", 146, 44, body);
                    Text(dc, row.Remaining, 231, 93, accent);
                    if (row.Fraction.HasValue)
                    {
                        dc.DrawRectangle(dark ? Ink : Lavender, null, new Rect(-211, 301, 422, 17), 8, 8);
                        dc.DrawRectangle(accent, null, new Rect(-211, 301, 422 * row.Fraction.Value, 17), 8, 8);
                    }
                    if (row.Reset.HasValue) Text(dc, row.ResetLabel, 358, 40, body);
                }
                else
                {
                    Text(dc, "Gemini 剩余额度", 130, 41, body);
                    if (rows.Count == 2)
                    {
                        for (int i = 0; i < rows.Count; i++)
                        {
                            Text(dc, rows[i].Name + "   " + rows[i].Remaining, 202 + i * 103, 54, accent);
                            if (rows[i].Reset.HasValue) Text(dc, rows[i].ResetLabel, 252 + i * 103, 36, body);
                        }
                    }
                    else for (int i = 0; i < rows.Count; i++)
                        Text(dc, rows[i].Name + "   " + rows[i].Remaining, 192 + i * 58, 45, accent);
                }
            }
            else
            {
                string[] lines = (Message ?? "").Replace("\r", "").Split('\n');
                double step = Math.Min(79, 264d / lines.Length);
                for (int i = 0; i < lines.Length; i++)
                    Text(dc, lines[i], 250 + step * (i - (lines.Length - 1) * .5),
                        step * .79, i == 0 && lines.Length > 1 ? accent : body);
            }
        }
        if (Flight < 1)
        {
            Point from = Map(264, 524);
            Point to = new(Left ? Width - x - w * .734 : x + w * .734, Height - h * .67);
            double t = Flight / .68;
            Point At(double k) => from + (to - from) * k - new Vector(0, 90 * C * Math.Sin(Math.PI * k));
            for (int i = 1; i <= 7; i++)
            {
                double k = t - i * .044;
                if (k is < 0 or > 1) continue;
                var q = At(k);
                StarArt.Glint(dc, q.X, q.Y, C * (8 - i) * 4, i % 2 == 0 ? StarArt.Ice : StarArt.Gold);
            }
            Point star = At(Math.Min(1, t));
            StarArt.Draw(dc, star.X, star.Y, C * 60 * Math.Min(1, (1 - Flight) * 4), true);
        }
    }

    private static void Text(DrawingContext dc, string text, double y, double size, IBrush brush)
    {
        if (string.IsNullOrEmpty(text)) return;
        FormattedText Create(double font) => new(text, CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight, Type, font, brush);
        var line = Create(size);
        if (line.Width > 534) line = Create(size * 534 / line.Width);
        dc.DrawText(line, new Point(-line.Width / 2, y - line.Height / 2));
    }
}
