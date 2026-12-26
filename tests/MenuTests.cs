using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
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
        var previous = Application.Current.RequestedThemeVariant;
        try
        {
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                Application.Current.RequestedThemeVariant = theme;
                CheckSettings(avatar);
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
