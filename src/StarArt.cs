using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Hajimi
{
    // The bubble and the game share a little four-pointed star.
    internal static class StarArt
    {
        internal static readonly Brush Gold = Paint("#FFE592"), Ice = Paint("#A6F5FF");
        private static readonly Geometry Shape = Curve("M-2,-14 Q0,-19 2,-14 Q5,-4 13,-2 Q18,0 13,2 Q5,4 2,14 Q0,19 -2,14 Q-5,4 -13,2 Q-18,0 -13,-2 Q-5,-4 -2,-14 Z");
        private static readonly DrawingImage Yellow = Icon(true), Blue = Icon(false);

        internal static SolidColorBrush Paint(string value)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
            brush.Freeze();
            return brush;
        }

        internal static Geometry Curve(string data)
        {
            var shape = Geometry.Parse(data);
            shape.Freeze();
            return shape;
        }

        internal static Brush Fade(string top, string bottom, double direction = 90)
        {
            var brush = new LinearGradientBrush(Paint(top).Color, Paint(bottom).Color, direction);
            brush.Freeze();
            return brush;
        }

        private static DrawingImage Icon(bool gold)
        {
            var drawing = new DrawingGroup();
            using (var dc = drawing.Open())
            {
                var glow = new RadialGradientBrush(Paint(gold ? "#BFFFF39D" : "#BFA8FBFF").Color, Colors.Transparent);
                dc.DrawEllipse(glow, null, new Point(), 34, 34);
                var rim = new Pen(gold ? Gold : Ice, 1.5);
                dc.DrawGeometry(Fade(gold ? "#FFFDD0" : "#FFFFFF", gold ? "#FFAC46" : "#64C7FF"), rim, Shape);
                var face = Paint(gold ? "#944D36" : "#35548C");
                foreach (int side in new[] { -1, 1 })
                {
                    dc.DrawEllipse(face, null, new Point(3 * side, -0.3), 1.05, 1.85);
                    dc.DrawEllipse(Paint("#DDFF92AD"), null, new Point(5.6 * side, 1.6), 1.45, 0.85);
                }
                dc.DrawEllipse(Brushes.White, null, new Point(0, -8), 1.2, 2.1);
            }
            var image = new DrawingImage(drawing);
            image.Freeze();
            return image;
        }

        internal static void Draw(DrawingContext dc, double x, double y, double radius, bool gold)
        {
            double r = radius * 2;
            dc.DrawImage(gold ? Yellow : Blue, new Rect(x - r, y - r, 2 * r, 2 * r));
        }

        internal static void Glint(DrawingContext dc, double x, double y, double r, Brush brush)
        {
            dc.PushTransform(new MatrixTransform(r / 16, 0, 0, r / 16, x, y));
            dc.DrawGeometry(brush, null, Shape);
            dc.Pop();
        }
    }

    // One short WPF animation. Never subscribe to a global rendering event here.
    internal sealed class StarFlight : FrameworkElement
    {
        private static readonly DependencyProperty PhaseProperty = DependencyProperty.Register(
            "Phase", typeof(double), typeof(StarFlight),
            new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));
        private readonly Point source, pin;
        private readonly double radius;

        internal StarFlight(Point source, Point pin, double radius)
        {
            IsHitTestVisible = false;
            this.source = source;
            this.pin = pin;
            this.radius = radius;
        }

        internal void Play(Action done)
        {
            var animation = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(1100));
            animation.Completed += delegate { done(); };
            BeginAnimation(PhaseProperty, animation);
        }

        private Point At(double t)
        {
            var p = source + (pin - source) * t;
            p.Y -= Math.Sin(Math.PI * t) * radius * 1.6;
            return p;
        }

        protected override void OnRender(DrawingContext dc)
        {
            double phase = (double)GetValue(PhaseProperty);
            if (phase >= 1) return;
            double t = phase / 0.64;
            for (int i = 8; i > 0; i--)
            {
                double u = t - 0.042 * i;
                if (u < 0 || u > 1) continue;
                var p = At(u);
                StarArt.Glint(dc, p.X, p.Y, radius * (9 - i) * 0.064, i % 2 == 0 ? StarArt.Ice : StarArt.Gold);
            }
            if (t > 1)
            {
                double k = (phase - 0.64) / 0.36;
                for (int i = 0; i < 10; i++)
                {
                    double a = i * Math.PI / 5, r = radius * (1 + k * (i % 2 == 0 ? 2.3 : 1.4));
                    StarArt.Glint(dc, pin.X + Math.Cos(a) * r, pin.Y + Math.Sin(a) * r,
                        radius * 0.52 * (1 - k), i % 2 == 0 ? StarArt.Gold : Brushes.White);
                }
            }
            var pos = At(Math.Min(t, 1));
            StarArt.Draw(dc, pos.X, pos.Y, radius * Math.Min(1, (1 - phase) * 4), true);
        }
    }
}
