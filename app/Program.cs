using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

namespace Hajimi;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        try { return Run(args); }
        catch (Exception) when (args is ["--hook"]) { return 0; }
        catch (Exception e)
        {
            Console.Error.WriteLine("哈基米启动失败 (" + e.GetType().Name + ")。请检查图形会话、系统依赖和数据目录。");
            return 1;
        }
        finally
        {
            // A missing widget must never interrupt the turn being reported.
            if (args is ["--hook"])
            {
                try { Console.Out.WriteLine("{}"); }
                catch (IOException) { }
            }
        }
    }

    private static int Run(string[] args)
    {
        string mode = args.Length == 0 ? "" : args[0];
        if (args.Length > 1 || mode is not ("" or "--hook" or "--demo" or "--show" or "--status" or
                "--refresh" or "--usage" or "--exit" or "--version" or "--check"))
        {
            Console.Error.WriteLine("Hajimi [--show|--refresh|--usage|--status|--exit|--demo|--version|--check]");
            return 2;
        }
        if (mode == "--version") { Console.WriteLine($"{NativePlatform.DisplayName} {AppInfo.Version}"); return 0; }
        if (mode == "--check")
        {
            foreach (var file in new[] { "hajimi.png", "gemini.png", "quotes.json" }.Concat(Sounds.Files))
                if (!File.Exists(Path.Combine(AppInfo.Assets, file))) { Console.Error.WriteLine("缺少资源 " + file); return 1; }
            _ = new QuoteBook().Next();
            Console.WriteLine($"哈基米 {AppInfo.Version} · {NativePlatform.DisplayName} · 资源就绪");
            return 0;
        }

        bool demo = mode == "--demo";
        string data = demo ? Directory.CreateTempSubdirectory("hajimi-demo-").FullName : AppInfo.LocalData;
        try
        {
            using var signals = new Signals(data);
            if (mode == "--hook")
            {
                var input = new char[65537];
                int length = Console.In.ReadBlock(input, 0, input.Length);
                if (length < input.Length)
                {
                    string notice = Reminder.Parse(new string(input, 0, length));
                    if (notice != null) signals.SendAsync(notice).GetAwaiter().GetResult();
                }
                return 0;
            }
            if (mode is "--exit" or "--status" or "--show" or "--refresh")
                return SendCommand(signals, mode, Console.Out);
            var prefs = demo ? new Preferences { FollowHost = false, Sound = 0 } : Preferences.Read(data);
            if (mode == "--usage")
            {
                var result = new QuotaService(prefs.DesktopOnly, null)
                    .QueryAsync(false, CancellationToken.None).GetAwaiter().GetResult();
                Console.WriteLine(result.Summary());
                return result.Error == null ? 0 : 1;
            }
            if (OperatingSystem.IsLinux() && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY")))
            {
                Console.Error.WriteLine("请在带 X11 或 XWayland 的图形桌面启动哈基米。");
                // A sidecar with on-failure restarts cannot fix a missing display.
                return demo ? 2 : 0;
            }
            var inbox = new Inbox();
            if (!signals.Start(inbox.Enqueue)) return 0;
            return AppBuilder.Configure(() => new PetApplication(data, prefs, demo, inbox)).UsePlatformDetect()
                .With(new MacOSPlatformOptions { ShowInDock = false })
                .StartWithClassicDesktopLifetime([], ShutdownMode.OnMainWindowClose);
        }
        finally { if (demo) Directory.Delete(data, true); }
    }

    internal static int SendCommand(Signals signals, string mode, TextWriter output)
    {
        bool online = signals.SendAsync(mode[2..]).GetAwaiter().GetResult();
        if (mode == "--status")
            output.WriteLine(online ? "哈基米正在运行。" :
                "未连接到常规挂件。--status 不检查独立运行的试玩窗口（--demo）。");
        else
            output.WriteLine(online ? "已发送指令。" : "哈基米未运行，请先在 Antigravity 启用插件。");
        return online ? 0 : 1;
    }
}

// Buffer sidecar commands before the platform initializes. Do not touch
// Avalonia or its dispatcher on the pipe thread until a window has opened.
internal sealed class Inbox
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> waiting = new();
    private volatile PetWindow pet;

    internal void Attach(PetWindow window)
    {
        pet = window;
        Dispatcher.UIThread.Post(Drain);
    }

    internal void Enqueue(string message)
    {
        if (message == "status") return;
        waiting.Enqueue(message);
        if (pet != null) Dispatcher.UIThread.Post(Drain);
    }

    private void Drain()
    {
        while (waiting.TryDequeue(out var message)) pet.Receive(message);
    }
}

internal sealed class PetApplication(string data, Preferences prefs, bool demo, Inbox inbox) : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime lifetime)
        {
            var pet = new PetWindow(data, prefs, demo);
            lifetime.MainWindow = pet;
            pet.Opened += delegate { inbox.Attach(pet); };
        }
        base.OnFrameworkInitializationCompleted();
    }
}
