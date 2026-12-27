using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Hajimi;

internal static class MenuTests
{
    private static void Check(bool value, string test)
    {
        if (!value) throw new Exception("Menu: " + test);
    }

    internal static void Run()
    {
        using var avatar = new Bitmap(Path.Combine(AppInfo.Assets, "hajimi.png"));
        CheckPlacement(avatar);
        var previous = Application.Current.RequestedThemeVariant;
        try
        {
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                Application.Current.RequestedThemeVariant = theme;
                CheckSettings(avatar);
                CheckSoundPointer(avatar);
            }
        }
        finally { Application.Current.RequestedThemeVariant = previous; }

        foreach (var (label, expected) in new[] {
            ("和哈基米接星星", "game"), ("刷新额度", "refresh"), ("自定义内容", "custom"),
            ("清除缓存", "clear"), ("复位", "reset"), ("退出挂件", "exit")
        })
        {
            var commands = new List<string>();
            var menu = new PetMenu(new Preferences(), avatar, commands.Add);
            try
            {
                menu.Show();
                Render(menu);
                Click(menu, label);
                Check(!menu.IsVisible && commands.SequenceEqual([expected]), label);
            }
            finally { if (menu.IsVisible) menu.Close(); }
        }
    }

    private static void Render(PetMenu menu)
    {
        Dispatcher.UIThread.RunJobs();
        using var frame = menu.CaptureRenderedFrame();
        Check(frame != null && frame.PixelSize.Height > 0, "empty frame");
    }

    private static T Find<T>(PetMenu menu, string name) where T : Control =>
        menu.GetVisualDescendants().OfType<T>().Single(c => AutomationProperties.GetName(c) == name);

    private static void Click(PetMenu menu, string name)
    {
        var button = Find<Button>(menu, name);
        Check(button.IsEffectivelyVisible && button.IsEnabled, name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void CheckPlacement(Bitmap avatar)
    {
        var menu = new PetMenu(new Preferences(), avatar, _ => { });
        var area = new PixelRect(-1920, -100, 1920, 1200);
        var button = new Point(18, 18);
        try
        {
            menu.AboveButton(area, 1.5, new PixelPoint(-1920, 760), 200, button);
            menu.Show();
            foreach (string section in new[] { "", "形象与大小", "点击音效" })
            {
                if (section != "") Click(menu, section);
                Render(menu);
                int bottom = menu.Position.Y + (int)Math.Round(1.5 * menu.Bounds.Height);
                Check(menu.Position.X == area.X && menu.Position.Y >= area.Y && bottom == 778,
                    "left-docked button at 150%, " + section);
            }
            menu.AboveButton(area, 1.5, new PixelPoint(-1920, 220), 200, button);
            Render(menu);
            Check(menu.Position.Y >= area.Y && menu.Bounds.Height <= 226, "scroll above button");
            menu.AboveButton(area, 1.5, new PixelPoint(-1920, -100), 200, button);
            Render(menu);
            Check(menu.Position.X >= -1620 && menu.Position.Y >= area.Y, "side fallback at top left");
            menu.AboveButton(area, 1.5, new PixelPoint(-300, -100), 200, new Point(182, 18));
            Render(menu);
            Check(menu.Position.X + 1.5 * menu.Width <= -300, "side fallback at top right");
        }
        finally { if (menu.IsVisible) menu.Close(); }
    }

    private static void CheckSoundPointer(Bitmap avatar)
    {
        var prefs = new Preferences { Sound = 0 };
        var commands = new List<string>();
        var menu = new PetMenu(prefs, avatar, commands.Add);
        void Press(Button button)
        {
            var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), menu)
                ?? throw new Exception("Menu: missing sound button position");
            menu.MouseMove(point, RawInputModifiers.None);
            menu.MouseDown(point, MouseButton.Left, RawInputModifiers.LeftMouseButton);
            menu.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
            Render(menu);
        }
        try
        {
            menu.Show();
            Render(menu);
            var section = Find<Button>(menu, "点击音效");
            Press(section);
            var mute = Find<Button>(menu, "静音");
            var tone = Find<Button>(menu, "嘀嘟");
            var active = ((ISolidColorBrush)mute.Background).Color;
            var text = ((ISolidColorBrush)((TextBlock)mute.Content).Foreground).Color;
            Press(tone);
            Check(tone.IsPointerOver && prefs.Sound == 2 && commands.SequenceEqual(["sound"]), "select tone from mute");
            Check(((ISolidColorBrush)mute.Background).Color != active, "mute unselected");
            Check(section.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "嘀嘟"), "sound summary");
            // Fluent can override the template's fill on hover while Button.Background stays purple.
            var presenter = tone.GetVisualDescendants().OfType<ContentPresenter>().First();
            void CheckSelection()
            {
                Check(presenter.Background is ISolidColorBrush bg && bg.Color == active &&
                    ((TextBlock)tone.Content).Foreground is ISolidColorBrush fg && fg.Color == text &&
                    fg.Color != bg.Color, "selected sound keeps readable selection colors");
            }
            CheckSelection();
            menu.MouseMove(new Point(7, 3), RawInputModifiers.None);
            Render(menu);
            Check(!tone.IsPointerOver && menu.IsVisible && prefs.Sound == 2, "sound selection survives pointer exit");
            CheckSelection();
        }
        finally { if (menu.IsVisible) menu.Close(); }
    }

    private static void CheckSettings(Bitmap avatar)
    {
        var p = new Preferences { CustomSkin = "test.png", CustomSound = "test.wav" };
        var commands = new List<string>();
        var menu = new PetMenu(p, avatar, commands.Add);
        try
        {
            menu.Show();
            Render(menu);
            Click(menu, "形象与大小");
            Render(menu);
            Click(menu, "炫彩哈基米");
            Check(p.Skin == 1 && p.CustomSkin == null && p.CustomSound != null, "switch skin");
            var size = Find<Slider>(menu, "角色大小");
            size.Value = 135;
            Check(p.CharacterPercent == 135 && p.BubblePercent == 100, "character size");
            Find<Slider>(menu, "气泡大小").Value = 90;
            Check(p.CharacterPercent == 135 && p.BubblePercent == 90, "bubble size");
            Check(commands.SequenceEqual(["changed", "changed", "changed"]), "appearance callbacks");

            Click(menu, "点击音效");
            Render(menu);
            Check(!size.IsEffectivelyVisible, "collapse appearance when opening sounds");
            foreach (int id in Sounds.Ids)
            {
                commands.Clear();
                Click(menu, Sounds.Name(id));
                Check(p.Sound == id && p.CustomSound == null && commands.SequenceEqual(["sound"]),
                    "select sound " + id);
            }

            commands.Clear();
            foreach (string label in new[] { "仅在反重力前台显示", "仅从桌面端读取额度" })
                Check(ToolTip.GetTip(Find<Button>(menu, label)) == null, "no floating tip: " + label);
            Click(menu, "回复与提问提醒");
            Click(menu, "仅在反重力前台显示");
            Click(menu, "仅从桌面端读取额度");
            Check(!p.Reminders && !p.FollowHost && p.DesktopOnly, "switch preferences");
            Check(menu.IsVisible && commands.SequenceEqual(["changed", "changed", "changed"]), "switch callbacks");

            menu.MaxHeight = 290;
            Click(menu, "形象与大小");
            Render(menu);
            var scroll = menu.GetVisualDescendants().OfType<ScrollViewer>().First();
            Check(menu.Bounds.Height <= 290 && scroll.Extent.Height > scroll.Viewport.Height, "small screen scroll");
        }
        finally { if (menu.IsVisible) menu.Close(); }
    }
}
