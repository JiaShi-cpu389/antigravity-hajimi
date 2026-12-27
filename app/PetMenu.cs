using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Path = Avalonia.Controls.Shapes.Path;

namespace Hajimi;

internal sealed class PetMenu : Window
{
    private static readonly Cursor Hand = new(StandardCursorType.Hand);
    private readonly StackPanel rows = new() { Spacing = 2 };
    private readonly Ellipse avatar = new();
    private readonly IBrush ink, muted, accent, selected, inset, surface, rail, purple, onPurple;
    private readonly Action<string> command;
    private Action collapse;
    private (PixelRect Area, double Scale, PixelPoint Origin, double PetWidth, Point Pin)? anchor;
    internal bool FromButton => anchor.HasValue;

    internal PetMenu(Preferences p, Bitmap image, Action<string> command, string soundHint = null)
    {
        this.command = command;
        Title = "哈基米设置";
        Width = 310;
        SizeToContent = SizeToContent.Height;
        SystemDecorations = SystemDecorations.None;
        CanResize = false;
        ShowInTaskbar = false;
        Topmost = true;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = Brushes.Transparent;
        bool dark = Application.Current?.ActualThemeVariant == ThemeVariant.Dark;
        IBrush ColorFor(string light, string night) => Brush.Parse(dark ? night : light);
        ink = ColorFor("#302c48", "#f1efff");
        muted = ColorFor("#696780", "#b9b6d2");
        accent = ColorFor("#6045b8", "#d3c5ff");
        selected = ColorFor("#eeeaff", "#423b60");
        inset = ColorFor("#f3f1fc", "#1c1c2d");
        surface = ColorFor("#ffffff", "#27273b");
        rail = ColorFor("#d0cce4", "#57536d");
        purple = ColorFor("#7054c9", "#c4b2ff");
        onPurple = dark ? Brush.Parse("#241d43") : Brushes.White;
        foreach (string state in new[] { "", "PointerOver", "Pressed" })
        {
            Resources["SliderThumbBackground" + state] = purple;
            Resources["SliderTrackValueFill" + state] = purple;
            Resources["SliderTrackFill" + state] = rail;
        }

        RenderOptions.SetBitmapInterpolationMode(avatar, BitmapInterpolationMode.HighQuality);
        SetAvatar(image);
        Header();
        Divider();
        Appearance(p);
        SoundPicker(p, soundHint);
        AddAction("自定义内容", "M3 13 L13 3 Q14 2 15 3 L17 5 Q18 6 17 7 L7 17 L2 18 Z M12 5 L15 8 M11 17 H18", "custom");
        Divider();
        AddSwitch("回复与提问提醒", p.Reminders, v => p.Reminders = v);
        AddSwitch("仅在反重力前台显示", p.FollowHost, v => p.FollowHost = v,
            "无法识别前台应用时保持显示");
        AddSwitch("仅从桌面端读取额度", p.DesktopOnly, v => p.DesktopOnly = v,
            "读取失败时不调用备用 CLI");
        Divider();
        var tools = new UniformGrid { Columns = 3 };
        tools.Children.Add(Button("清除缓存", () => Run("clear"), ink: muted));
        tools.Children.Add(Button("复位", () => Run("reset"), ink: muted));
        tools.Children.Add(Button("退出挂件", () => Run("exit"), ink: muted));
        rows.Children.Add(tools);
        Content = new Border {
            Background = surface, BorderBrush = rail, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16), Padding = new Thickness(10, 9),
            Child = new ScrollViewer {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = rows
            }
        };
        Opened += (_, _) => FitOnScreen();
        SizeChanged += (_, _) => { if (IsVisible) FitOnScreen(); };
        Deactivated += (_, _) => { if (IsVisible) Close(); };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
    }

    internal void AboveButton(PixelRect area, double scale, PixelPoint origin, double petWidth, Point pin)
    {
        anchor = (area, scale, origin, petWidth, pin);
        FitOnScreen();
    }

    private void FitOnScreen()
    {
        if (anchor is { } a)
        {
            // Work in screen pixels. Keep the lower edge attached to the
            // shortcut as sections expand, without relying on the WM's last move.
            int Px(double dip) => (int)Math.Round(dip * a.Scale);
            int width = Px(Width), gap = Px(6);
            int center = a.Origin.X + Px(a.Pin.X);
            int top = a.Origin.Y + Px(a.Pin.Y);
            int room = top - gap - a.Area.Y;
            bool above = room >= Px(220);
            int height = Math.Min(Px(Bounds.Height), above ? room : a.Area.Height);
            int right = a.Origin.X + Px(a.PetWidth) + gap;
            int left = a.Origin.X - width - gap;
            int targetX = above ? center - width / 2 :
                a.Area.Right - right >= left + width - a.Area.X ? right : left;
            int targetY = above ? top - gap - height : top;
            MaxHeight = (above ? room : a.Area.Height) / a.Scale;
            var target = new PixelPoint(
                Math.Max(a.Area.X, Math.Min(targetX, a.Area.Right - width)),
                Math.Max(a.Area.Y, Math.Min(targetY, a.Area.Bottom - height)));
            if (Position != target) Position = target;
            return;
        }
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen == null || screen.WorkingArea.Height <= 0) return;
        var area = screen.WorkingArea;
        MaxHeight = Math.Min(MaxHeight, area.Height / screen.Scaling);
        int x = Math.Max(area.X, Math.Min(Position.X, area.Right - (int)Math.Ceiling(Width * screen.Scaling)));
        int y = Math.Max(area.Y, Math.Min(Position.Y, area.Bottom - (int)Math.Ceiling(Bounds.Height * screen.Scaling)));
        if (Position.X != x || Position.Y != y) Position = new PixelPoint(x, y);
    }

    internal void SetAvatar(Bitmap image) => avatar.Fill = new ImageBrush(image) { Stretch = Stretch.UniformToFill };

    private void Run(string action)
    {
        Close();
        command(action);
    }

    private static TextBlock Text(string label, IBrush color, double size = 13) => new() {
        Text = label, FontSize = size, Foreground = color, TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center
    };

    private static Path Glyph(string path, IBrush stroke) => new() {
        Data = Geometry.Parse(path), Stroke = stroke, StrokeThickness = 1.65,
        StrokeLineCap = PenLineCap.Round, Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center
    };

    private Button Button(string title, Action clicked, Control content = null, IBrush ink = null)
    {
        var button = new Button {
            Content = content ?? Text(title, ink ?? this.ink), Background = Brushes.Transparent,
            Padding = new Thickness(6, 0), Height = 32, BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(8),
            HorizontalContentAlignment = content == null ? HorizontalAlignment.Center : HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center, Cursor = Hand
        };
        AutomationProperties.SetName(button, title);
        button.Click += (_, _) => clicked();
        return button;
    }

    private void Header()
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("40,*,104"), Margin = new Thickness(6, 3, 3, 4) };
        var badge = new Grid { Width = 40, Height = 40 };
        badge.Children.Add(new Ellipse { Fill = selected });
        badge.Children.Add(avatar);
        badge.Children.Add(new Path {
            Data = Geometry.Parse("M7 0 Q8 6 14 7 Q8 8 7 14 Q6 8 0 7 Q6 6 7 0Z"),
            Stroke = accent, StrokeThickness = 1.35, Fill = Brush.Parse("#ffda83"),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom
        });
        var game = Button("和哈基米接星星", () => Run("game"), badge);
        game.Name = "StarGame";
        game.Height = 40;
        game.Padding = new Thickness(0);
        ToolTip.SetTip(game, "和哈基米接星星 · 20 秒");
        row.Children.Add(game);
        var title = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        var heading = Text("哈基米", ink, 16);
        heading.FontWeight = FontWeight.SemiBold;
        title.Children.Add(heading);
        title.Children.Add(Text("v" + AppInfo.Version, muted, 11));
        Grid.SetColumn(title, 1);
        row.Children.Add(title);
        var refresh = Button("刷新额度", () => Run("refresh"), Label("刷新额度", "M17 8 A7 7 0 1 0 16 14 M17 3 V8 H12", accent));
        refresh.Background = selected;
        refresh.HorizontalContentAlignment = HorizontalAlignment.Center;
        Grid.SetColumn(refresh, 2);
        row.Children.Add(refresh);
        rows.Children.Add(row);
    }

    private void Divider() => rows.Children.Add(new Border {
        Background = rail, Opacity = .55, Height = 1, Margin = new Thickness(5, 4)
    });

    private StackPanel Label(string title, string symbol, IBrush foreground)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
        row.Children.Add(Glyph(symbol, purple));
        row.Children.Add(Text(title, foreground));
        return row;
    }

    private static DockPanel WithEnd(Control start, Control end)
    {
        var row = new DockPanel();
        DockPanel.SetDock(end, Dock.Right);
        row.Children.Add(end);
        row.Children.Add(start);
        return row;
    }

    private void AddAction(string title, string symbol, string action)
    {
        var row = WithEnd(Label(title, symbol, ink), Glyph("M8 5 L13 10 8 15", muted));
        rows.Children.Add(Button(title, () => Run(action), row));
    }

    private void AddSwitch(string label, bool enabled, Action<bool> set, string tip = null)
    {
        var knob = new Ellipse { Width = 12, Height = 12 };
        var track = new Border { Width = 32, Height = 18, CornerRadius = new CornerRadius(9),
            Padding = new Thickness(3), Child = knob, VerticalAlignment = VerticalAlignment.Center };
        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        labels.Children.Add(Text(label, ink));
        if (tip != null) labels.Children.Add(Text(tip, muted, 11));
        var row = WithEnd(labels, track);
        void Draw()
        {
            track.Background = enabled ? purple : rail;
            knob.Fill = enabled ? onPurple : Brushes.White;
            knob.HorizontalAlignment = enabled ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        }
        var toggle = Button(label, () => { enabled = !enabled; Draw(); set(enabled); command("changed"); }, row);
        if (tip != null) { toggle.Height = double.NaN; toggle.MinHeight = 44; }
        Draw();
        rows.Children.Add(toggle);
    }

    private StackPanel Section(string title, string symbol, TextBlock current)
    {
        const string down = "M5 8 L10 13 15 8";
        var arrow = Glyph(down, muted);
        var body = new StackPanel { Spacing = 4 };
        var panel = new Border { Background = inset, CornerRadius = new CornerRadius(11),
            Padding = new Thickness(6), Child = body, IsVisible = false };
        void Fold()
        {
            panel.IsVisible = false;
            arrow.Data = Geometry.Parse(down);
            current.Foreground = muted;
            collapse = null;
        }
        var line = WithEnd(WithEnd(Label(title, symbol, ink), current), arrow);
        rows.Children.Add(Button(title, () => {
            bool open = !panel.IsVisible;
            collapse?.Invoke();
            if (!open) return;
            panel.IsVisible = true;
            arrow.Data = Geometry.Parse("M5 12 L10 7 15 12");
            current.Foreground = accent;
            collapse = Fold;
            Dispatcher.UIThread.Post(() => { if (panel.IsVisible) panel.BringIntoView(); }, DispatcherPriority.Loaded);
        }, line));
        rows.Children.Add(panel);
        return body;
    }

    private Button Choice(string title, Action choose)
    {
        var button = Button(title, choose);
        button.Margin = new Thickness(2);
        button.Padding = new Thickness(2, 0);
        button.Height = 30;
        return button;
    }

    private void Mark(Button button, bool active)
    {
        button.Background = active ? purple : surface;
        button.Resources["ButtonBackgroundPointerOver"] = active ? purple : selected;
        button.Resources["ButtonBackgroundPressed"] = active ? purple : rail;
        ((TextBlock)button.Content).Foreground = active ? onPurple : ink;
    }

    private void Appearance(Preferences p)
    {
        string[] names = ["哈基米", "炫彩哈基米"];
        var value = Text(p.CustomSkin == null ? names[p.Skin] : "自定义", muted, 12);
        var body = Section("形象与大小", "M3 9 L3 3 Q4 2 7 5 Q10 4 13 5 Q16 2 17 3 L17 9 C20 17 13 18 10 18 C7 18 0 17 3 9 M7 10 v1 M13 10 v1 M9 13 q1 2 2 0", value);
        var tiles = new UniformGrid { Columns = 2 };
        void MarkSkin()
        {
            for (int i = 0; i < tiles.Children.Count; i++) Mark((Button)tiles.Children[i], p.CustomSkin == null && p.Skin == i);
        }
        foreach (int id in new[] { 0, 1 })
            tiles.Children.Add(Choice(names[id], () => {
                p.CustomSkin = null;
                p.Skin = id;
                value.Text = names[id];
                MarkSkin();
                command("changed");
            }));
        MarkSkin();
        body.Children.Add(tiles);
        body.Children.Add(Scale("角色大小", p.CharacterPercent, n => p.CharacterPercent = n));
        body.Children.Add(Scale("气泡大小", p.BubblePercent, n => p.BubblePercent = n));
    }

    private Control Scale(string title, int percent, Action<int> adjust)
    {
        var row = new DockPanel { Margin = new Thickness(6, 0) };
        row.Children.Add(Text(title, ink));
        var value = Text(percent + "%", accent);
        value.Width = 42;
        value.TextAlignment = TextAlignment.Right;
        DockPanel.SetDock(value, Dock.Right);
        row.Children.Add(value);
        var slider = new Slider {
            Minimum = 60, Maximum = 160, Value = percent, SmallChange = 5, LargeChange = 10,
            TickFrequency = 5, IsSnapToTickEnabled = true, Margin = new Thickness(10, 0, 6, 0)
        };
        AutomationProperties.SetName(slider, title);
        slider.ValueChanged += (_, e) => {
            int next = (int)Math.Round(e.NewValue / 5) * 5;
            if (percent == next) return;
            percent = next;
            value.Text = next + "%";
            adjust(next);
            command("changed");
        };
        row.Children.Add(slider);
        return row;
    }

    private void SoundPicker(Preferences p, string soundHint)
    {
        var value = Text(p.CustomSound == null ? Sounds.Name(p.Sound) : "自定义", muted, 12);
        var body = Section("点击音效", "M2 9 v2 M6 5 v10 M10 2 v16 M14 6 v8 M18 8 v4", value);
        var tiles = new UniformGrid { Columns = 3 };
        void MarkSound()
        {
            for (int i = 0; i < Sounds.Ids.Length; i++)
                Mark((Button)tiles.Children[i], p.CustomSound == null && p.Sound == Sounds.Ids[i]);
            Mark((Button)tiles.Children[^1], p.CustomSound != null);
        }
        foreach (int id in Sounds.Ids)
            tiles.Children.Add(Choice(Sounds.Name(id), () => {
                p.CustomSound = null;
                p.Sound = id;
                value.Text = Sounds.Name(id);
                MarkSound();
                command("sound");
            }));
        tiles.Children.Add(Choice("＋ 自定义", () => Run("custom")));
        MarkSound();
        body.Children.Add(tiles);
        if (soundHint != null)
        {
            var hint = Text(soundHint, muted, 11);
            hint.TextWrapping = TextWrapping.Wrap;
            hint.Margin = new Thickness(4, 0);
            body.Children.Add(hint);
        }
    }
}
