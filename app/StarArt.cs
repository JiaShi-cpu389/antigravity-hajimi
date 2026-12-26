using Avalonia;
using Avalonia.Media;

namespace Hajimi;

// Shared four-pointed stars. Reuse the brushes and geometry between frames.
internal static class StarArt
{
    internal static readonly IBrush Gold = Paint("#FFE592"), Ice = Paint("#A6F5FF");
    private static readonly Geometry Star = Curve("M-2,-14 Q0,-19 2,-14 Q5,-4 13,-2 Q18,0 13,2 Q5,4 2,14 Q0,19 -2,14 Q-5,4 -13,2 Q-18,0 -13,-2 Q-5,-4 -2,-14 Z");
    private static readonly IBrush Sun = Fade("#FFFDD0", "#FFAC46"), Snow = Fade("#FFFFFF", "#64C7FF");
    private static readonly IBrush Warm = Glow("#BFFFF39D"), Cool = Glow("#BFA8FBFF");
    private static readonly IBrush Brown = Paint("#944D36"), Navy = Paint("#35548C"), Pink = Paint("#DDFF92AD");
    private static readonly Pen SunRim = new(Gold, 1.5), IceRim = new(Ice, 1.5);

    internal static SolidColorBrush Paint(string value) => new(Color.Parse(value));
    internal static Geometry Curve(string data) => StreamGeometry.Parse(data);

    internal static IBrush Glow(string value)
    {
        var color = Color.Parse(value);
        return new RadialGradientBrush {
            GradientStops = {
                new GradientStop(color, 0),
                new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 1)
            }
        };
    }

    internal static IBrush Fade(string top, string bottom, double direction = 90)
    {
        double radians = Math.PI * direction / 180;
        double x = Math.Cos(radians) / 2;
        double y = Math.Sin(radians) / 2;
        return new LinearGradientBrush {
            StartPoint = new RelativePoint(0.5 - x, 0.5 - y, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5 + x, 0.5 + y, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Color.Parse(top), 0), new GradientStop(Color.Parse(bottom), 1) }
        };
    }

    internal static void Draw(DrawingContext dc, double x, double y, double radius, bool gold)
    {
        if (radius <= 0) return;
        using var transform = dc.PushTransform(new Matrix(radius / 17, 0, 0, radius / 17, x, y));
        dc.DrawEllipse(gold ? Warm : Cool, null, default, 34, 34);
        dc.DrawGeometry(gold ? Sun : Snow, gold ? SunRim : IceRim, Star);
        for (int side = -1; side <= 1; side += 2)
        {
            dc.DrawEllipse(gold ? Brown : Navy, null, new Point(3 * side, -0.3), 1.05, 1.85);
            dc.DrawEllipse(Pink, null, new Point(5.6 * side, 1.6), 1.45, 0.85);
        }
        dc.DrawEllipse(Brushes.White, null, new Point(0, -8), 1.2, 2.1);
    }

    internal static void Glint(DrawingContext dc, double x, double y, double radius, IBrush brush)
    {
        if (radius <= 0) return;
        using var transform = dc.PushTransform(new Matrix(radius / 16, 0, 0, radius / 16, x, y));
        dc.DrawGeometry(brush, null, Star);
    }
}
