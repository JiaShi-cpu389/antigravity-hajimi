using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;

namespace Hajimi
{
    // Keep the main CLI and its ordinary helpers on a noninteractive desktop.
    // Windows Terminal can still be activated separately by the CLI updater.
    internal sealed class QuietCli : IDisposable
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct Startup
        {
            public int Size;
            public string Reserved, Desktop, Title;
            public int X, Y, Width, Height, Columns, Rows, Fill, Flags;
            public short Show, ReservedSize;
            public IntPtr Extra, Input, Output, Error;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessInfo
        {
            public IntPtr Process, Thread;
            public uint Id, ThreadId;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, int flags,
            int access, IntPtr security);
        [DllImport("user32.dll")]
        private static extern bool CloseDesktop(IntPtr desktop);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcess(string application, StringBuilder command,
            IntPtr processAttributes, IntPtr threadAttributes, bool inherit, uint flags,
            string environment, string directory, ref Startup startup, out ProcessInfo info);
        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll")]
        private static extern bool GetExitCodeProcess(IntPtr process, out int code);
        [DllImport("kernel32.dll")]
        private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
        [DllImport("kernel32.dll")]
        private static extern bool TerminateProcess(IntPtr process, int code);

        private IntPtr desktop, process;
        private StreamReader output, error;
        private const int UseShowWindow = 1, UseStdHandles = 0x100;
        private const uint CreateNoWindow = 0x08000000;
        private const uint CreateUnicodeEnvironment = 0x00000400;

        // Pass only the system, user-profile and networking settings needed by
        // the official CLI. Do not copy unrelated keys from a development shell.
        private static readonly string[] UsageVariables = {
            "SystemRoot", "WINDIR", "SystemDrive", "ComSpec", "PATH", "PATHEXT",
            "ProgramData", "ProgramFiles", "ProgramFiles(x86)", "ProgramW6432",
            "TEMP", "TMP", "USERPROFILE", "HOME", "HOMEDRIVE", "HOMEPATH",
            "APPDATA", "LOCALAPPDATA", "XDG_CONFIG_HOME", "XDG_DATA_HOME", "XDG_CACHE_HOME",
            "LANG", "LC_ALL", "TZ",
            "SSL_CERT_FILE", "SSL_CERT_DIR", "AGY_HOME", "ANTIGRAVITY_HOME", "GEMINI_CLI_HOME"
        };

        private static readonly string[] ProxyVariables = {
            "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "NO_PROXY"
        };

        [StructLayout(LayoutKind.Sequential)]
        private struct UserProxyConfig
        {
            public int AutoDetect;
            public IntPtr AutoConfigUrl, Proxy, Bypass;
        }

        [DllImport("winhttp.dll")]
        private static extern bool WinHttpGetIEProxyConfigForCurrentUser(out UserProxyConfig config);
        [DllImport("kernel32.dll")]
        private static extern IntPtr GlobalFree(IntPtr memory);

        // The App and agy can both use Windows settings. Do not translate a
        // PAC, a bypass list or a protocol-specific proxy into one fixed URL.
        // Check only for their presence, never copy an address into the widget.
        private static bool HasWindowsProxy()
        {
            UserProxyConfig config;
            if (!WinHttpGetIEProxyConfigForCurrentUser(out config)) return false;
            try
            {
                return config.Proxy != IntPtr.Zero || config.AutoConfigUrl != IntPtr.Zero || config.AutoDetect != 0;
            }
            finally
            {
                if (config.Proxy != IntPtr.Zero) GlobalFree(config.Proxy);
                if (config.AutoConfigUrl != IntPtr.Zero) GlobalFree(config.AutoConfigUrl);
                if (config.Bypass != IntPtr.Zero) GlobalFree(config.Bypass);
            }
        }

        private static string QueryEnvironment()
        {
            // Only an App sidecar should inherit the App's environment-only
            // proxy. An installer or diagnostic shell can have unrelated values.
            bool sidecar = !string.IsNullOrWhiteSpace(
                Environment.GetEnvironmentVariable("ANTIGRAVITY_EXECUTABLE_DATA_DIR"));
            return QueryEnvironment(sidecar, sidecar && HasWindowsProxy());
        }

        internal static string QueryEnvironment(bool sidecar, bool windowsProxy)
        {
            var variables = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            CopySettings(variables, UsageVariables);
            if (sidecar && !windowsProxy) CopySettings(variables, ProxyVariables);
            variables["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true";
            var block = new StringBuilder();
            foreach (var pair in variables)
                block.Append(pair.Key).Append('=').Append(pair.Value).Append('\0');
            return block.Append('\0').ToString();
        }

        private static void CopySettings(IDictionary<string, string> variables, string[] names)
        {
            foreach (string name in names)
            {
                string value = Environment.GetEnvironmentVariable(name);
                if (!string.IsNullOrEmpty(value)) variables[name] = value;
            }
        }

        internal static QuietCli Start(string executable, string directory)
        {
            var cli = new QuietCli();
            try
            {
                cli.Launch(executable, directory);
                return cli;
            }
            catch { cli.Dispose(); throw; }
        }

        private void Launch(string executable, string directory)
        {
            using (var input = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable))
            {
                output = Reader();
                error = Reader();
                string name = "Hajimi-Usage-" + Guid.NewGuid().ToString("N");
                const int createWindow = 2;
                desktop = CreateDesktop(name, IntPtr.Zero, IntPtr.Zero, 0, createWindow, IntPtr.Zero);
                var start = new Startup {
                    Size = Marshal.SizeOf(typeof(Startup)),
                    // Restricted accounts can still use the hidden, pipe-only launch.
                    Desktop = desktop == IntPtr.Zero ? null : name,
                    Flags = UseShowWindow | UseStdHandles, Show = 0,
                    Input = input.ClientSafePipeHandle.DangerousGetHandle(),
                    Output = Writer(output), Error = Writer(error)
                };
                var command = new StringBuilder("\"" + executable + "\" usage --json");
                ProcessInfo info;
                try
                {
                    if (!CreateProcess(executable, command, IntPtr.Zero, IntPtr.Zero, true,
                        CreateNoWindow | CreateUnicodeEnvironment, QueryEnvironment(), directory, ref start, out info))
                        throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                    process = info.Process;
                    CloseHandle(info.Thread);
                }
                finally
                {
                    input.DisposeLocalCopyOfClientHandle();
                    ((AnonymousPipeServerStream)output.BaseStream).DisposeLocalCopyOfClientHandle();
                    ((AnonymousPipeServerStream)error.BaseStream).DisposeLocalCopyOfClientHandle();
                }
            }
        }

        private static StreamReader Reader()
        {
            return new StreamReader(new AnonymousPipeServerStream(PipeDirection.In,
                HandleInheritability.Inheritable), Encoding.UTF8);
        }

        private static IntPtr Writer(StreamReader reader)
        {
            return ((AnonymousPipeServerStream)reader.BaseStream).ClientSafePipeHandle.DangerousGetHandle();
        }

        internal StreamReader StandardOutput { get { return output; } }
        internal StreamReader StandardError { get { return error; } }
        internal bool WaitForExit(uint milliseconds) { return WaitForSingleObject(process, milliseconds) == 0; }
        internal int ExitCode
        {
            get { int code; return GetExitCodeProcess(process, out code) ? code : -1; }
        }

        internal void Stop()
        {
            if (process != IntPtr.Zero && !WaitForExit(0)) TerminateProcess(process, 1);
        }

        public void Dispose()
        {
            if (process != IntPtr.Zero) { Stop(); CloseHandle(process); process = IntPtr.Zero; }
            if (output != null) output.Dispose();
            if (error != null) error.Dispose();
            if (desktop != IntPtr.Zero) { CloseDesktop(desktop); desktop = IntPtr.Zero; }
        }
    }
}
