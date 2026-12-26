using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Hajimi
{
    // Render the sky once per game window, never once per frame.
    internal static class StarSky
    {
        internal const double W = StarRound.Width, H = 552;
        internal static readonly Geometry Frame = new RectangleGeometry(new Rect(0, 0, W, H), 23, 23);

        internal static BitmapSource Make()
        {
            var scene = new DrawingVisual();
            using (var dc = scene.RenderOpen())
            {
                var sky = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
                sky.GradientStops.Add(new GradientStop(StarArt.Paint("#101637").Color, 0));
                sky.GradientStops.Add(new GradientStop(StarArt.Paint("#384184").Color, 0.37));
                sky.GradientStops.Add(new GradientStop(StarArt.Paint("#9F86CE").Color, 0.65));
                sky.GradientStops.Add(new GradientStop(StarArt.Paint("#FFC2AF").Color, 0.805));
                dc.DrawGeometry(sky, null, Frame);
                var rng = new Random(701);
                var dust = StarArt.Paint("#B5E5EEFF");
                dc.PushTransform(new RotateTransform(-32, 215, 232));
                dc.DrawEllipse(new RadialGradientBrush(StarArt.Paint("#405CA9FF").Color, Colors.Transparent),
                    null, new Point(215, 232), 370, 100);
                for (int i = 0; i < 240; i++)
                {
                    var p = new Point(215 + rng.Next(-305, 305), 232 + (rng.NextDouble() - rng.NextDouble()) * 66);
                    double size = rng.NextDouble() * 0.76;
                    dc.DrawEllipse(dust, null, p, size, size);
                }
                dc.Pop();
                for (int i = 0; i < 146; i++)
                {
                    var p = new Point(rng.Next(6, 426), rng.Next(3, 381));
                    double r = rng.NextDouble() * 1.2 + 0.32;
                    if (i % 12 == 0) StarArt.Glint(dc, p.X, p.Y, 2.7 + r, i % 24 == 0 ? StarArt.Ice : Brushes.White);
                    else dc.DrawEllipse(dust, null, p, r, r);
                }
                // Small constellations and two slender meteor trails.
                var line = new Pen(StarArt.Paint("#70B9CFFF"), 0.85);
                foreach (var set in new[] {
                    new[] { new Point(5,144), new Point(36,105), new Point(66,129), new Point(51,164), new Point(5,144) },
                    new[] { new Point(342,276), new Point(390,240), new Point(414,268), new Point(387,306), new Point(361,296) } })
                {
                    for (int i = 1; i < set.Length; i++) dc.DrawLine(line, set[i - 1], set[i]);
                    foreach (var p in set) dc.DrawEllipse(Brushes.White, null, p, 1.85, 1.85);
                }
                foreach (var p in new[] { new Point(75, 218), new Point(284, 49), new Point(369, 195) })
                {
                    dc.DrawLine(new Pen(StarArt.Fade("#00EBEEFF", "#FFEFFEFF", 152), 1.4), p, p + new Vector(70, -37));
                    StarArt.Glint(dc, p.X, p.Y, 4, Brushes.White);
                }
                dc.PushTransform(new RotateTransform(-22, 382, 114));
                dc.DrawEllipse(null, new Pen(dust, 1.5), new Point(382, 114), 38, 8);
                dc.DrawEllipse(StarArt.Fade("#FFD3C1", "#AE7CE8", 65), null, new Point(382, 114), 20, 20);
                dc.DrawGeometry(null, new Pen(StarArt.Paint("#FFF0E3"), 2),
                    StarArt.Curve("M344 114 C344 125 420 125 420 114"));
                dc.Pop();
                // Silhouettes along a lake, lit windows in the foothills.
                dc.DrawGeometry(StarArt.Paint("#8271B0"), null, StarArt.Curve(
                    "M0 338 L32 362 48 358 83 388 125 374 187 407 210 396 247 403 321 354 356 374 407 336 432 354 V472 H0Z"));
                dc.DrawGeometry(StarArt.Paint("#464984"), null, StarArt.Curve(
                    "M0 373 Q28 374 67 401 T157 410 Q204 424 228 417 Q267 405 314 394 T432 375 V468 H0Z"));
                var amber = StarArt.Paint("#FFE3B9");
                for (int i = 0; i < 65; i++)
                {
                    double x = rng.Next(432);
                    double y = 436 - Math.Abs(x - 216) * .15 + rng.Next(-11, 8);
                    dc.DrawEllipse(amber, null, new Point(x, y), 1.25, .78);
                }
                dc.DrawRectangle(StarArt.Fade("#A18AC6", "#28274C"), null, new Rect(0, 442, W, 110));
                for (int i = 0; i < 75; i++)
                    dc.DrawRectangle(dust, null, new Rect(216 + rng.Next(-105, 105), rng.Next(442, 487), rng.Next(1, 18), 0.7));
                var land = StarArt.Paint("#232549");
                dc.DrawGeometry(land, null, StarArt.Curve(
                    "M0 398 Q135 457 162 473 Q214 485 305 446 Q370 435 432 399 V552 H0Z"));
                var fir = StarArt.Curve("M0 -1 L-0.17 -0.42 -0.08 -0.47 -0.26 -0.08 -0.03 -0.12 -0.03 0 0.03 0 0.03 -0.12 0.26 -0.08 0.08 -0.47 0.17 -0.42Z");
                for (int i = 0; i < 58; i++)
                {
                    double x = rng.Next(0, 136), h = rng.Next(17, 74) * (1 - x / 200);
                    dc.PushTransform(new MatrixTransform(h, 0, 0, h, i % 2 == 0 ? x : W - x, 413 + x * .43));
                    dc.DrawGeometry(land, null, fir);
                    dc.Pop();
                }
                dc.DrawRectangle(StarArt.Fade("#00212448", "#151731"), null, new Rect(0, 405, W, 147));
            }
            var image = new RenderTargetBitmap(864, 1104, 192, 192, PixelFormats.Pbgra32);
            image.Render(scene);
            image.Freeze();
            return image;
        }
    }
}
