using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using Microsoft.Win32.SafeHandles;

[assembly: AssemblyTitle("哈基米额度挂件")]
[assembly: AssemblyProduct("Antigravity Hajimi")]
[assembly: AssemblyDescription("Gemini 剩余额度与重置时间")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
[assembly: AssemblyVersion("1.2.6.0")]
[assembly: AssemblyFileVersion("1.2.6.0")]

namespace Hajimi
{
    public static class Desktop
    {
        private sealed class LocalPaths
        {
            public string dataDir { get; set; }
            public string cliPath { get; set; }
            public bool desktopOnly { get; set; }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle CreateFile(string path, uint access, FileShare share,
            IntPtr security, FileMode mode, uint flags, IntPtr template);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path,
            uint capacity, uint flags);

        // A local cross-volume junction and its target must use the same event
        // names. Resolve only the configured root, not arbitrary files under it.
        internal static string DataRoot(string directory)
        {
            string path = Path.GetFullPath(directory);
            if (!Directory.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
                return path;
            const uint backupSemantics = 0x02000000;
            using (var handle = CreateFile(path, 0, FileShare.ReadWrite | FileShare.Delete,
                IntPtr.Zero, FileMode.Open, backupSemantics, IntPtr.Zero))
            {
                var buffer = new StringBuilder(32768);
                uint size = handle.IsInvalid ? 0 : GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, 0);
                if (size == 0 || size >= buffer.Capacity) throw new IOException("无法读取挂件数据目录。");
                string target = buffer.ToString();
                if (target.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
                    return @"\\" + target.Substring(8);
                return target.StartsWith(@"\\?\", StringComparison.Ordinal) ? target.Substring(4) : target;
            }
        }

        internal static void ReadInstall(string root, out string data, out string cli)
        {
            var local = new JavaScriptSerializer().Deserialize<LocalPaths>(
                File.ReadAllText(Path.Combine(root, "local.json")));
            if (local == null || string.IsNullOrWhiteSpace(local.dataDir))
                throw new InvalidDataException("挂件路径配置不完整。");
            data = DataRoot(Path.Combine(root, local.dataDir));
            cli = local.desktopOnly || string.IsNullOrWhiteSpace(local.cliPath)
                ? "" : Path.GetFullPath(Path.Combine(root, local.cliPath));
        }

        // Independent installations (including tests) never signal each other.
        internal static string Channel(string data, string action)
        {
            string path = DataRoot(data).TrimEnd('\\').ToUpperInvariant();
            using (var hash = SHA256.Create())
            {
                string id = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(path)), 0, 10);
                return "Local\\Antigravity.Hajimi." + id + "." + action;
            }
        }

        // During a plugin upgrade the App can launch the new build before the
        // old one exits. Only a ready instance of this build is a duplicate.
        private static string ReadyChannel(string data)
        {
            return Channel(data, "Live." + typeof(Desktop).Module.ModuleVersionId.ToString("N"));
        }

        public static bool Signal(string data, string action)
        {
            EventWaitHandle signal;
            string target = action == "Status" ? "Exit" : action;
            if (!EventWaitHandle.TryOpenExisting(Channel(data, target), out signal)) return false;
            using (signal)
            {
                if (action == "Exit")
                {
                    // A replacement can start before the UI timer sees Exit.
                    EventWaitHandle live;
                    if (EventWaitHandle.TryOpenExisting(ReadyChannel(data), out live))
                        using (live) live.Reset();
                }
                return action == "Status" || signal.Set();
            }
        }

        private static EventWaitHandle Acquire(string data, out bool duplicate)
        {
            duplicate = false;
            // A plugin reload can start the replacement a little before the
            // old executable has released its handles. Do not hold a reference
            // to the old event while waiting for that handoff.
            string channel = Channel(data, "Exit");
            string live = ReadyChannel(data);
            for (int attempt = 0; attempt <= 25; attempt++)
            {
                bool created;
                var handle = new EventWaitHandle(false, EventResetMode.AutoReset, channel, out created);
                if (created) return handle;
                handle.Dispose();
                // A running UI needs no second WPF process. Reserve the longer
                // handoff window for an instance that is starting or closing.
                EventWaitHandle ready;
                if (EventWaitHandle.TryOpenExisting(live, out ready))
                {
                    using (ready)
                    {
                        if (ready.WaitOne(0))
                        {
                            duplicate = true;
                            return null;
                        }
                    }
                }
                if (attempt != 25) Thread.Sleep(100);
            }
            return null;
        }

        [STAThread]
        public static int Main(string[] args)
        {
            string root, data, cli;
            try
            {
                if (args.Length == 1 && args[0] == "--hook")
                    return Reminder.Hook(Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..")));
                if (args.Length == 0)
                {
                    root = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ".."));
                    ReadInstall(root, out data, out cli);
                }
                else if (args.Length == 2 || args.Length == 3)
                {
                    // The source-only launcher and older sidecars pass explicit paths.
                    root = Path.GetFullPath(args[0]);
                    data = DataRoot(args[1]);
                    cli = args.Length == 3 ? args[2] : "";
                }
                else return 2;
            }
            catch (Exception) { return 2; }
            if (!File.Exists(Path.Combine(root, "assets", "hajimi.png")) &&
                !File.Exists(Path.Combine(root, "assets", "gemini.png"))) return 2;

            bool duplicate;
            using (var exit = Acquire(data, out duplicate))
            {
                // The sidecar uses on-failure. If the old build still holds the
                // channel, don't report a successful handoff and suppress retry.
                if (exit == null) return duplicate ? 0 : 1;
                using (var show = new EventWaitHandle(false, EventResetMode.AutoReset, Channel(data, "Show")))
                using (var refresh = new EventWaitHandle(false, EventResetMode.AutoReset, Channel(data, "Refresh")))
                    return RunOverlay(root, data, cli, exit, show, refresh);
            }
        }

        // Keep WPF out of the entry point used by short-lived notification hooks
        // and duplicate launch attempts.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static int RunOverlay(string root, string data, string cli, EventWaitHandle exit,
            EventWaitHandle show, EventWaitHandle refresh)
        {
            try
            {
                Directory.CreateDirectory(data);
                using (var live = new EventWaitHandle(false, EventResetMode.ManualReset, ReadyChannel(data)))
                {
                    var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
                    app.MainWindow = new Overlay(root, data, cli, exit, show, refresh);
                    app.MainWindow.Closing += delegate { live.Reset(); };
                    live.Set();
                    return app.Run();
                }
            }
            catch (Exception e)
            {
                // Do not persist the command response or personal information.
                try { File.WriteAllText(Path.Combine(data, "startup.log"), e.GetType().Name); }
                catch (Exception) { }
                return 1;
            }
        }
    }
}
