using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Hajimi;

internal static class NativePlatform
{
    internal const string DisplayName = "Linux";
    private static readonly SemaphoreSlim players = new(8, 8);
    private static readonly string[] playerPaths = ["/usr/bin/pw-play", "/usr/bin/paplay", "/usr/bin/aplay"];
    private static readonly string[] audioEnvironment = [
        "HOME", "LANG", "XDG_RUNTIME_DIR", "XDG_CONFIG_HOME", "PIPEWIRE_RUNTIME_DIR",
        "PIPEWIRE_REMOTE", "PULSE_RUNTIME_PATH", "PULSE_SERVER", "PULSE_SINK", "ALSA_CARD"
    ];

    private static string Player => Array.Find(playerPaths, File.Exists);
    internal static string SoundHint => Player == null
        ? "可选择音效，但未找到播放器。请安装 pw-play、paplay 或 aplay。"
        : null;

    // One independent player per short clip, with a hard cap on overlapping clicks.
    internal static void Play(string wavPath)
    {
        if (!OperatingSystem.IsLinux() || string.IsNullOrEmpty(wavPath) || !players.Wait(0)) return;
        _ = Task.Run(async () =>
        {
            try
            {
                var player = Player;
                if (player == null || !File.Exists(wavPath)) return;
                var start = new ProcessStartInfo(player)
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
                };
                // In particular, the sidecar's Antigravity session stays in this process.
                start.Environment.Clear();
                foreach (string key in audioEnvironment)
                    if (Environment.GetEnvironmentVariable(key) is string value)
                        start.Environment[key] = value;
                start.ArgumentList.Add(Path.GetFullPath(wavPath));
                using var child = Process.Start(start);
                if (child == null) return;
                try
                {
                    child.StandardInput.Close();
                    await Task.WhenAll(
                        child.StandardOutput.BaseStream.CopyToAsync(Stream.Null),
                        child.StandardError.BaseStream.CopyToAsync(Stream.Null),
                        child.WaitForExitAsync()).WaitAsync(TimeSpan.FromSeconds(8));
                }
                finally
                {
                    if (!child.HasExited)
                    {
                        child.Kill();
                        await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2));
                    }
                }
            }
            catch (Exception e) when (e is IOException or Win32Exception or InvalidOperationException
                or TimeoutException or UnauthorizedAccessException or ArgumentException)
            {
                // Audio is optional, including in remote desktop sessions.
            }
            finally { players.Release(); }
        });
    }

    private static readonly object gate = new();
    private static nint connection;
    private static uint root, activeWindow, windowPid;
    private static long retryAt;

    // Called off the UI thread. XWayland cannot report the active native Wayland
    // window, so let the widget stay visible rather than making it disappear.
    internal static bool? IsHostForeground()
    {
        if (!OperatingSystem.IsLinux() || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) ||
            string.Equals(Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"), "wayland",
                StringComparison.OrdinalIgnoreCase)) return null;
        if (!Monitor.TryEnter(gate)) return null;
        try
        {
            if (Environment.TickCount64 < retryAt) return null;
            if ((connection == 0 && !Connect()) || xcb_connection_has_error(connection) != 0)
            {
                Disconnect();
                retryAt = Environment.TickCount64 + 10_000;
                return null;
            }
            uint window = Number(root, activeWindow, Window);
            if (window == 0) return null;
            if (windowPid != 0 && Number(window, windowPid, Cardinal) == Environment.ProcessId) return true;

            // WM_CLASS consists of the NUL-separated instance and class names.
            // Never ask for a window title, document, or conversation text.
            var reply = ReadProperty(window, WmClass, StringAtom, 8, 128);
            if (reply == 0) return null;
            try
            {
                int size = xcb_get_property_value_length(reply);
                if (size <= 0 || size > 512) return null;
                string pair = Marshal.PtrToStringAnsi(xcb_get_property_value(reply), size);
                return MatchesHost(pair);
            }
            finally { free(reply); }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            retryAt = long.MaxValue;
            return null;
        }
        finally { Monitor.Exit(gate); }
    }

    private static bool? MatchesHost(string pair)
    {
        var names = pair.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        if (names.Length == 0) return null;
        return Array.Exists(names, name => name.ToLowerInvariant() is
            "antigravity" or "antigravity-app" or "google-antigravity" or "com.google.antigravity");
    }

    // Keep a single private XCB connection for the sidecar lifetime. Checked
    // requests turn a window disappearing mid-read into a missing property.
    private static bool Connect()
    {
        connection = xcb_connect(0, out int index);
        if (connection == 0 || xcb_connection_has_error(connection) != 0) return false;
        nint setup = xcb_get_setup(connection);
        if (setup == 0 || index < 0) return false;
        var screens = xcb_setup_roots_iterator(setup);
        while (index-- > 0 && screens.Remaining > 0) xcb_screen_next(ref screens);
        if (screens.Remaining <= 0 || screens.Data == 0) return false;
        root = (uint)Marshal.ReadInt32(screens.Data);
        activeWindow = Atom("_NET_ACTIVE_WINDOW");
        windowPid = Atom("_NET_WM_PID");
        AppDomain.CurrentDomain.ProcessExit += OnExit;
        return activeWindow != 0;
    }

    private static void OnExit(object sender, EventArgs e)
    {
        if (!Monitor.TryEnter(gate)) return;
        try { Disconnect(); }
        finally { Monitor.Exit(gate); }
    }

    private static void Disconnect()
    {
        AppDomain.CurrentDomain.ProcessExit -= OnExit;
        if (connection != 0) xcb_disconnect(connection);
        connection = 0;
    }

    private static uint Atom(string name)
    {
        var cookie = xcb_intern_atom(connection, 1, (ushort)name.Length, name);
        nint reply = xcb_intern_atom_reply(connection, cookie, out nint error);
        free(error);
        if (reply == 0) return 0;
        try { return (uint)Marshal.ReadInt32(reply, 8); }
        finally { free(reply); }
    }

    private static uint Number(uint window, uint property, uint type)
    {
        nint reply = ReadProperty(window, property, type, 32, 1);
        if (reply == 0) return 0;
        try
        {
            return xcb_get_property_value_length(reply) == 4
                ? (uint)Marshal.ReadInt32(xcb_get_property_value(reply)) : 0;
        }
        finally { free(reply); }
    }

    private static nint ReadProperty(uint window, uint property, uint type, byte format, uint words)
    {
        var cookie = xcb_get_property(connection, 0, window, property, type, 0, words);
        nint reply = xcb_get_property_reply(connection, cookie, out nint error);
        free(error);
        if (reply == 0) return 0;
        // X11 GetProperty reply: format at byte 1, type at 8, bytes_after at 12.
        if (Marshal.ReadByte(reply, 1) == format && (uint)Marshal.ReadInt32(reply, 8) == type &&
            Marshal.ReadInt32(reply, 12) == 0) return reply;
        free(reply);
        return 0;
    }

    private const uint Cardinal = 6, StringAtom = 31, Window = 33, WmClass = 67;
    private const string Xcb = "libxcb.so.1";
    [StructLayout(LayoutKind.Sequential)]
    private struct Screens { public nint Data; public int Remaining, Index; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Cookie { public uint Sequence; }
    [DllImport(Xcb)] private static extern nint xcb_connect(nint display, out int screen);
    [DllImport(Xcb)] private static extern void xcb_disconnect(nint client);
    [DllImport(Xcb)] private static extern int xcb_connection_has_error(nint client);
    [DllImport(Xcb)] private static extern nint xcb_get_setup(nint client);
    [DllImport(Xcb)] private static extern Screens xcb_setup_roots_iterator(nint setup);
    [DllImport(Xcb)] private static extern void xcb_screen_next(ref Screens iterator);
    [DllImport(Xcb)] private static extern Cookie xcb_intern_atom(nint client, byte existing, ushort length, string name);
    [DllImport(Xcb)] private static extern nint xcb_intern_atom_reply(nint client, Cookie cookie, out nint error);
    [DllImport(Xcb)] private static extern Cookie xcb_get_property(nint client, byte delete, uint window,
        uint property, uint type, uint offset, uint length);
    [DllImport(Xcb)] private static extern nint xcb_get_property_reply(nint client, Cookie cookie, out nint error);
    [DllImport(Xcb)] private static extern int xcb_get_property_value_length(nint reply);
    [DllImport(Xcb)] private static extern nint xcb_get_property_value(nint reply);
    [DllImport("libc")] private static extern void free(nint pointer);
}
