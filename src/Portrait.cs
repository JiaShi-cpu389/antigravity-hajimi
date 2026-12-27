using System;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Path = System.IO.Path;

namespace Hajimi
{
    // Work in portrait coordinates. Mirror the artwork, never the text.
    internal sealed class Portrait : Canvas
    {
        internal const int Edge = 1026;
        internal const int Art = 610;
        private const double TextX = 384, TextY = 250;
        private const double PearlX = 356, PearlY = 602;
        // The rim flows from the forehead around both ears into rounded cheeks.
        // Taper the lower right edge to clear the curl on the taller portrait.
        private const string CatRim =
            "M 384 56 C 452 56 488 61 540 69 " +
            "C 573 59 639 5 668 25 C 691 41 696 104 698 151 " +
            "C 726 183 741 215 741 258 C 741 370 593 446 384 446 " +
            "C 175 446 27 370 27 258 C 27 215 42 183 70 151 " +
            "C 72 104 77 41 100 25 C 129 5 195 59 228 69 " +
            "C 280 61 316 56 384 56 Z";
        private const string InnerEars =
            "M 110 114 Q 109 66 123 60 Q 135 56 177 85 Q 137 95 110 114 Z " +
            "M 658 114 Q 659 66 645 60 Q 633 56 591 85 Q 631 95 658 114 Z";
        private const string Star =
            "M 259 486 Q 263 476 268 486 C 276 507 281 513 304 520 " +
            "Q 314 524 304 529 C 281 537 276 542 268 564 " +
            "Q 264 575 259 564 C 251 542 246 537 223 529 " +
            "Q 213 524 223 520 C 246 513 251 507 259 486 Z";
        private readonly string assets;
        private readonly BitmapSource[] skins = new BitmapSource[2];
        internal int Skin { get; private set; }
        internal readonly Image Cat;
        internal readonly Button MenuButton = new Button {
            Visibility = Visibility.Hidden, Focusable = false, Cursor = Cursors.Hand
        };
        internal readonly Canvas Bubble = new Canvas { Width = Edge, Height = 700, Visibility = Visibility.Hidden };
        private readonly Canvas outline = new Canvas { Width = Edge, Height = 700 };
        private readonly StackPanel copy = new StackPanel { Width = 552 };
        private readonly ScaleTransform press = new ScaleTransform();
        private readonly ScaleTransform pop = new ScaleTransform();
        private readonly ScaleTransform bubbleSize = new ScaleTransform();
        private double character = 1;
        private double skinSize = Art;
        private readonly Brush ink, body, sub, surface, track, lavender;
        private readonly Canvas card = new Canvas { Width = Edge, Height = 465 };
        private readonly System.Windows.Shapes.Path sparkle;
        private readonly UIElement pearl;
        private bool golden;
        private StarFlight flight;
        private int wishes;
        private readonly FontFamily font = new FontFamily("Microsoft YaHei UI, Microsoft YaHei, Segoe UI");
        private bool mirrored;
        internal bool Dark { get; private set; }

        internal static bool DarkTheme()
        {
            try
            {
                return (int)Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                    "AppsUseLightTheme", 1) == 0;
            }
            catch (Exception) { return false; }
        }

        internal static SolidColorBrush ColorBrush(string hex)
        {
            var value = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            value.Freeze();
            return value;
        }

        internal Portrait(string assets, bool dark, int skin = 0)
        {
            this.assets = assets;
            Width = Height = Edge;
            Dark = dark;
            // Hair midtone and highlight from the default portrait, shared by both skins.
            lavender = ColorBrush(dark ? "#c5b5fc" : "#a096f9");
            ink = dark ? lavender : ColorBrush("#6762d1");
            body = ColorBrush(dark ? "#edf4ff" : "#354366");
            sub = ColorBrush(dark ? "#ced6ef" : "#536082");
            surface = ColorBrush(dark ? "#242839" : "#ffffff");
            track = ColorBrush(dark ? "#494660" : "#edeafb");

            Cat = new Image { Width = Art, Height = Art, Cursor = Cursors.Hand,
                RenderTransformOrigin = new Point(0.5, 1), Stretch = Stretch.Uniform };
            SetSkin(skin);
            RenderOptions.SetBitmapScalingMode(Cat, BitmapScalingMode.HighQuality);
            Children.Add(Cat);

            card.Children.Add(Draw(Geometry.Parse(CatRim), surface, lavender, 16));
            card.Children.Add(Draw(Geometry.Parse(InnerEars),
                ColorBrush(dark ? "#b395c8" : "#ffc0d6"), null, 0));
            sparkle = Draw(Geometry.Parse(Star), surface, lavender, 14);
            sparkle.MouseEnter += delegate { sparkle.Fill = golden ? Brushes.White : StarArt.Gold; };
            sparkle.MouseLeave += delegate { sparkle.Fill = golden ? StarArt.Gold : surface; };
            pearl = Draw(new EllipseGeometry(new Point(PearlX, PearlY), 19, 19), surface, lavender, 13);
            outline.Children.Add(card);
            outline.Children.Add(sparkle);
            outline.Children.Add(pearl);
            Bubble.Children.Add(outline);
            Bubble.Children.Add(copy);
            Bubble.Cursor = Cursors.Hand;
            Bubble.RenderTransform = new TransformGroup { Children = { pop, bubbleSize } };
            copy.IsHitTestVisible = false;
            Children.Add(Bubble);
            AutomationProperties.SetName(MenuButton, "打开设置菜单");
            MenuButton.Background = ColorBrush(dark ? "#302c48" : "#f5f1ff");
            MenuButton.Foreground = ColorBrush(dark ? "#e1d8ff" : "#6957b1");
            MenuButton.BorderBrush = ColorBrush("#c5b5fc");
            MenuButton.Resources["MenuHover"] = ColorBrush(dark ? "#504572" : "#e4dbff");
            MenuButton.Template = (ControlTemplate)XamlReader.Parse(
                @"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                    xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Button'>
                  <Viewbox>
                    <Border x:Name='Tile' Width='24' Height='24' CornerRadius='7'
                        Background='{TemplateBinding Background}' BorderThickness='1'
                        BorderBrush='{TemplateBinding BorderBrush}'>
                      <Path Data='M5.5 6 H16.5 M5.5 11 H16.5 M5.5 16 H16.5' Stroke='{TemplateBinding Foreground}'
                            StrokeThickness='2' StrokeStartLineCap='Round' StrokeEndLineCap='Round'/>
                    </Border>
                  </Viewbox>
                  <ControlTemplate.Triggers>
                    <Trigger Property='IsMouseOver' Value='True'>
                      <Setter TargetName='Tile' Property='Background' Value='{DynamicResource MenuHover}'/>
                    </Trigger>
                    <Trigger Property='IsPressed' Value='True'>
                      <Setter TargetName='Tile' Property='Opacity' Value='0.75'/>
                    </Trigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate>");
            Children.Add(MenuButton);
            Mirror(false);
        }

        internal void SetSkin(int skin)
        {
            int index = skin == 1 ? 1 : 0;
            if (!LoadSkin(index))
            {
                index = 1 - index;
                if (!LoadSkin(index)) throw new InvalidDataException("无法读取哈基米立绘。");
            }
            // Retain the same Image for hit testing, mirroring and press animation.
            PlaceSkin(skins[index], Art);
            Skin = index;
        }

        internal void SetCustomSkin(BitmapSource image)
        {
            // Opaque photos need a clear gap below the bubble. Fit the longest
            // side, keeping the bottom edge anchored when the photo is wide.
            PlaceSkin(image, 552);
        }

        private void PlaceSkin(BitmapSource image, double size)
        {
            Cat.Source = image;
            skinSize = size;
            LayoutSkin();
        }

        private void LayoutSkin()
        {
            var image = (BitmapSource)Cat.Source;
            Cat.Width = skinSize * character;
            Cat.Height = Cat.Width * Math.Min(1, (double)image.PixelHeight / image.PixelWidth);
            SetTop(Cat, Height - Cat.Height);
            SetLeft(Cat, mirrored ? 0 : Width - Cat.Width);
            // Size the shortcut in the same coordinates as the character.
            // The viewbox normally maps 1026 portrait units to 308 DIPs.
            double side = Math.Max(20.0 * Edge / 308, Math.Min(34.0 * Edge / 308, Cat.Width * .125));
            MenuButton.Width = MenuButton.Height = side;
            double inset = Cat.Width * .03;
            SetLeft(MenuButton, mirrored ? inset : Width - inset - side);
            SetTop(MenuButton, Math.Min(Height - side, GetTop(Cat) + Cat.Height * .09));
        }

        internal void Resize(int characterPercent, int bubblePercent)
        {
            CancelFlight();
            character = characterPercent / 100.0;
            double bubble = bubblePercent / 100.0;
            // Keep the tail just outside the portrait and reserve the entire
            // rim even with the largest bubble and the smallest character.
            Width = Math.Max((Edge - PearlX) * character + PearlX * bubble, 768 * bubble);
            Height = 570 * character + (Edge - 570) * bubble;
            bubbleSize.ScaleX = bubbleSize.ScaleY = bubble;
            LayoutSkin();
            SetLeft(Bubble, mirrored ? Width - Edge * bubble : 0);
        }

        private bool LoadSkin(int index)
        {
            if (skins[index] != null) return true;
            try
            {
                var bitmap = new BitmapImage();
                using (var stream = File.OpenRead(Path.Combine(assets, index == 0 ? "hajimi.png" : "gemini.png")))
                {
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.StreamSource = stream;
                    bitmap.EndInit();
                }
                bitmap.Freeze();
                skins[index] = bitmap;
                return true;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (NotSupportedException) { }
            catch (FormatException) { }
            return false;
        }

        private static System.Windows.Shapes.Path Draw(Geometry shape, Brush fill, Brush border, double thickness)
        {
            shape.Freeze();
            return new System.Windows.Shapes.Path {
                Data = shape, Fill = fill, Stroke = border, StrokeThickness = thickness,
                StrokeLineJoin = PenLineJoin.Round, Stretch = Stretch.None
            };
        }

        internal void Mirror(bool left)
        {
            CancelFlight();
            mirrored = left;
            LayoutSkin();
            SetLeft(Bubble, left ? Width - Edge * bubbleSize.ScaleX : 0);
            Cat.RenderTransform = new TransformGroup { Children = {
                new ScaleTransform(left ? -1 : 1, 1), press
            }};
            outline.RenderTransform = left ? new MatrixTransform(-1, 0, 0, 1, Edge, 0) : null;
            SetLeft(copy, (left ? Edge - TextX : TextX) - copy.Width / 2);
            pop.CenterX = left ? Edge - PearlX : PearlX;
            pop.CenterY = PearlY;
        }

        internal bool IsLeft { get { return mirrored; } }

        internal void AwardStar(int best)
        {
            if (best != StarRound.MaxScore || golden) return;
            golden = true;
            sparkle.Fill = StarArt.Gold;
            sparkle.Stroke = ColorBrush(Dark ? "#fff1ba" : "#e59643");
            wishes = 0;
        }

        // Only the little star in the tail is a shortcut. Clicking the rest
        // of the bubble still draws a normal quote from the user's deck.
        internal bool TryCatchStar(object source)
        {
            if (source != sparkle || Bubble.Visibility != Visibility.Visible) return false;
            string line = wishes == 0 ? (golden ? "一颗都没漏！\n金星归你喵！" : "咦？你找到\n我的小星星啦！") :
                wishes == 1 ? "送你一颗，\n不扣额度喵！" : "右键打开菜单，\n再戳戳我的头像！";
            wishes = (wishes + 1) % 3;
            ShowText(line, false);
            if (!SystemParameters.ClientAreaAnimation) return true;
            var origin = outline.TranslatePoint(new Point(264, 524), this);
            var pin = Cat.TranslatePoint(new Point(Cat.Width * 0.734, Cat.Height * 0.33), this);
            var next = new StarFlight(origin, pin, Math.Min(Cat.Width, Cat.Height) * 0.104) {
                Width = Width, Height = Height
            };
            flight = next;
            Children.Add(next);
            next.Play(delegate { if (flight == next) CancelFlight(); });
            return true;
        }

        private void CancelFlight()
        {
            if (flight != null) Children.Remove(flight);
            flight = null;
        }

        internal void Press(bool down)
        {
            int duration = down ? 85 : 240;
            IEasingFunction ease = down ? (IEasingFunction)new QuadraticEase { EasingMode = EasingMode.EaseOut }
                : new BackEase { Amplitude = 0.8, EasingMode = EasingMode.EaseOut };
            press.BeginAnimation(ScaleTransform.ScaleXProperty,
                new DoubleAnimation(down ? 1.045 : 1, TimeSpan.FromMilliseconds(duration)) { EasingFunction = ease });
            press.BeginAnimation(ScaleTransform.ScaleYProperty,
                new DoubleAnimation(down ? 0.87 : 1, TimeSpan.FromMilliseconds(duration)) { EasingFunction = ease });
        }

        private TextBlock Label(string value, double size, Brush color, bool bold)
        {
            return new TextBlock { Text = value, FontSize = size, Foreground = color, FontFamily = font,
                TextAlignment = TextAlignment.Center, FontWeight = bold ? FontWeights.Bold : FontWeights.Medium,
                Language = System.Windows.Markup.XmlLanguage.GetLanguage("zh-CN") };
        }

        private void Line(string label, double size, Brush color, bool bold, int width)
        {
            copy.Children.Add(new Viewbox { Width = width, Stretch = Stretch.Uniform,
                StretchDirection = StretchDirection.DownOnly, Child = Label(label, size, color, bold) });
        }

        private void Bar(double fraction)
        {
            var line = new Grid { Width = 422, Height = 19, Margin = new Thickness(0, 9, 0, 16) };
            line.Children.Add(new Border { Background = track, CornerRadius = new CornerRadius(10) });
            line.Children.Add(new Border { Background = lavender, CornerRadius = new CornerRadius(10),
                HorizontalAlignment = HorizontalAlignment.Left, Width = 422 * fraction });
            copy.Children.Add(line);
        }

        internal void ShowQuota(Quota quota, bool animate, bool updating = false)
        {
            if (quota == null || quota.Error != null)
            {
                string message = quota == null ? "正在查额度…" : quota.Error;
                ShowText(message.Replace("运行 agy", "运行\nagy").Replace("安装 Antigravity", "安装\nAntigravity"), animate);
                return;
            }
            copy.Children.Clear();
            string progress = updating ? quota.Observed.LocalDateTime.ToString("HH:mm:ss") + " · 更新中" : null;
            if (quota.Limits.Count == 1)
            {
                var row = quota.Limits[0];
                Line(updating ? row.Name + " · 更新中" : "Gemini · " + row.Name + "剩余", 45, body, true, 500);
                Line(row.Remaining, 98, ink, true, 536);
                if (row.Fraction.HasValue) Bar(row.Fraction.Value);
                if (updating) Line("查询于 " + quota.Observed.LocalDateTime.ToString("HH:mm:ss"), 40, sub, false, 490);
                else if (row.Reset.HasValue) Line(row.ResetLabel, 40, sub, false, 490);
            }
            else
            {
                int n = quota.Limits.Count;
                Line(progress ?? "Gemini 剩余额度", 44, sub, true, 470);
                foreach (Limit row in quota.Limits)
                {
                    Line(row.Name + "  " + row.Remaining, n > 2 ? 48 : 56, ink, true, 520);
                    if (row.Reset.HasValue && n <= 2) Line(row.ResetLabel, 39, body, false, 470);
                }
            }
            Reveal(animate);
        }

        internal void ShowReminder(string message, bool animate)
        {
            copy.Children.Clear();
            const string question = Reminder.QuestionText;
            if (message.EndsWith(question, StringComparison.Ordinal))
            {
                string title = message.Substring(0, message.Length - question.Length);
                var chars = new System.Globalization.StringInfo(title);
                if (chars.LengthInTextElements > 12)
                {
                    int cut = (chars.LengthInTextElements + 1) / 2;
                    Line(chars.SubstringByTextElements(0, cut), 49, ink, true, 505);
                    Line(chars.SubstringByTextElements(cut), 49, ink, true, 545);
                }
                else Line(title, 62, ink, true, 535);
                Line(question, 56, body, true, 515);
            }
            else
            {
                string[] lines = message.Split(new[] { ' ' }, 2);
                Line(lines[0], 64, ink, true, 510);
                if (lines.Length == 2) Line(lines[1], 65, body, true, 510);
            }
            Reveal(animate);
        }

        internal void ShowUpdate(string tag, bool animate)
        {
            copy.Children.Clear();
            Line("哈基米有新版本", 53, body, true, 490);
            Line(tag, 76, ink, true, 520);
            Line("点击查看更新", 45, sub, false, 460);
            Reveal(animate);
        }

        internal void ShowText(string value, bool animate)
        {
            copy.Children.Clear();
            var label = Label(value, 64, body, true);
            // Preserve the author's phrasing. Fit a slightly wide line before
            // wrapping so a single character doesn't end up on its own line.
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double fit = Math.Floor(64 * 550 / Math.Max(1, label.DesiredSize.Width));
            if (fit >= 48) label.FontSize = Math.Min(64, fit);
            label.TextWrapping = TextWrapping.Wrap;
            label.Width = 552;
            do
            {
                label.Measure(new Size(552, double.PositiveInfinity));
                if (label.DesiredSize.Height < 286 || label.FontSize <= 24) break;
                label.FontSize -= 2;
            } while (true);
            copy.Children.Add(new Viewbox { Width = 552, MaxHeight = 286, Stretch = Stretch.Uniform,
                StretchDirection = StretchDirection.DownOnly, Child = label });
            Reveal(animate);
        }

        private void Reveal(bool animate)
        {
            CancelFlight();
            copy.Measure(new Size(copy.Width, double.PositiveInfinity));
            SetTop(copy, TextY - copy.DesiredSize.Height / 2);
            Bubble.Visibility = Visibility.Visible;
            if (!animate) return;
            var rise = new DoubleAnimation(0.87, 1, TimeSpan.FromMilliseconds(190)) {
                EasingFunction = new BackEase { Amplitude = 0.55, EasingMode = EasingMode.EaseOut }
            };
            pop.BeginAnimation(ScaleTransform.ScaleXProperty, rise);
            pop.BeginAnimation(ScaleTransform.ScaleYProperty, rise);
            FadeIn(pearl, 0);
            FadeIn(sparkle, 35);
            FadeIn(card, 70);
            FadeIn(copy, 90);
        }

        private static void FadeIn(UIElement element, int delay)
        {
            var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(95)) {
                BeginTime = TimeSpan.FromMilliseconds(delay), FillBehavior = FillBehavior.Stop
            };
            element.Opacity = 0;
            fade.Completed += delegate { element.Opacity = 1; };
            element.BeginAnimation(OpacityProperty, fade);
        }

        internal void Dismiss()
        {
            CancelFlight();
            Bubble.Visibility = Visibility.Hidden;
            copy.Children.Clear();
        }
    }
}
