using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;

namespace Hajimi;

internal static class TestRunner
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length != 0 && (args.Length != 2 || args[0] != "--preview" || string.IsNullOrWhiteSpace(args[1])))
        {
            Console.Error.WriteLine("Hajimi.Tests [--preview <directory>]");
            return 2;
        }

        QuotaTests.Run().GetAwaiter().GetResult();
        SignalTests.Run().GetAwaiter().GetResult();
        PersonalTests.Run();

        // Cover a signal arriving before the main window is created. Use a
        // disposable demo profile even on machines with a running sidecar.
        var data = Directory.CreateTempSubdirectory("hajimi-startup-");
        try
        {
            var inbox = new Inbox();
            var prefs = new Preferences { Sound = 0, FollowHost = false };
            var lifetime = new ClassicDesktopStyleApplicationLifetime { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            inbox.Enqueue("refresh");
            AppBuilder.Configure(() => new PetApplication(data.FullName, prefs, true, inbox))
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .UseSkia()
                .SetupWithLifetime(lifetime);
            var pet = lifetime.MainWindow;
            pet.Show();
            Dispatcher.UIThread.RunJobs();
            if (((Portrait)pet.Content).Value?.Limits.Count != 2)
                throw new InvalidOperationException("Startup command lost.");
            inbox.Enqueue("exit");
            Dispatcher.UIThread.RunJobs();
            if (pet.IsVisible) throw new InvalidOperationException("Exit command lost.");
        }
        finally { data.Delete(true); }

        MenuTests.Run();
        StarTests.Run();
        PetTests.Run();
        WindowTests.Run();
        Console.WriteLine("Passed: quota, signals, personal library, menu, stars, pet, window.");

        if (args.Length == 2) Preview(Path.GetFullPath(args[1]));
        return 0;
    }

    private static void Preview(string directory)
    {
        Directory.CreateDirectory(directory);
        using var normal = new Bitmap(Path.Combine(AppInfo.Assets, "hajimi.png"));
        using var rainbow = new Bitmap(Path.Combine(AppInfo.Assets, "gemini.png"));

        // Use synthetic data only. Preview generation never starts a host or reads user preferences.
        var weekly = new Limit { Name = "本周", Fraction = .62, Reset = DateTime.Today.AddDays(2).AddHours(10) };
        var shortTerm = new Limit { Name = "5 小时", Fraction = .88, Reset = DateTime.Today.AddHours(18).AddMinutes(30) };
        var dual = new Quota { Limits = { shortTerm, weekly } };

        Draw("quota-weekly", left: false, dark: false, quota: new Quota { Limits = { weekly } });
        Draw("quota-dual", left: true, dark: true, quota: dual);
        Draw("quota-dual", left: false, dark: false, quota: dual);
        Draw("reminder-question", left: false, dark: true, message: "「aced42f1」会话\n向你提问了一个问题");
        Draw("reminder-done", left: true, dark: false, message: "Antigravity\n有新的回答");
        Draw("star-flight", left: false, dark: true, message: "咦？你找到\n我的小星星啦！", star: true);
        Draw("menu-shortcut", left: false, dark: true, menu: true);
        Draw("menu-shortcut", left: true, dark: false, menu: true);
        Console.WriteLine($"Previews: {directory}");

        void Draw(string name, bool left, bool dark, Quota quota = null, string message = null, bool star = false, bool menu = false)
        {
            var prefs = new Preferences { Mirrored = left, Skin = star ? 1 : 0 };
            var portrait = new Portrait(prefs)
            {
                Avatar = star ? rainbow : normal, Value = quota, Message = message,
                HotStar = star, Flight = star ? .33 : 1, MenuVisible = menu
            };
            portrait.Resize();
            var window = new Window
            {
                Content = portrait, Width = Math.Ceiling(portrait.Width), Height = Math.Ceiling(portrait.Height),
                RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light
            };
            window.Show();
            try
            {
                window.UpdateLayout();
                if (portrait.ActualThemeVariant != window.RequestedThemeVariant || portrait.Bounds.Width <= 0 || portrait.Bounds.Height <= 0)
                    throw new InvalidOperationException($"Preview layout failed for {name}.");
                var pixels = new PixelSize((int)window.Width * 2, (int)window.Height * 2);
                using var image = new RenderTargetBitmap(pixels, new Vector(192, 192));
                image.Render(portrait);
                var file = $"{name}-{(dark ? "dark" : "light")}-{(left ? "left" : "right")}.png";
                image.Save(Path.Combine(directory, file));
            }
            finally { window.Close(); }
        }
    }
}
