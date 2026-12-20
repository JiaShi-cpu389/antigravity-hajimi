using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace Hajimi
{
    internal static class UpdatePackage
    {
        private sealed class Manifest
        {
            public string name { get; set; }
            public string version { get; set; }
        }

        internal static bool Matches(string root, Version version)
        {
            try
            {
                string path = Path.Combine(root, "plugin.json");
                if (!File.Exists(path) || new FileInfo(path).Length > 65536) return false;
                var info = new JavaScriptSerializer().Deserialize<Manifest>(File.ReadAllText(path));
                return info != null && info.name == ReleaseInfo.Project && info.version == version.ToString();
            }
            catch (Exception) { return false; }
        }

        internal static string ConfigDirectory(string root)
        {
            var folder = new DirectoryInfo(root);
            if (!folder.Name.Equals(ReleaseInfo.Project, StringComparison.OrdinalIgnoreCase) ||
                folder.Parent == null || !folder.Parent.Name.Equals("plugins", StringComparison.OrdinalIgnoreCase) ||
                folder.Parent.Parent == null || !File.Exists(Path.Combine(root, "local.json")) ||
                (folder.Attributes & FileAttributes.ReparsePoint) != 0 ||
                !Matches(root, ReleaseInfo.Current)) return null;
            return folder.Parent.Parent.FullName;
        }

        private static readonly Regex Part = new Regex(@"\A[A-Za-z0-9_.\-\u4e00-\u9fff]+\z");
        private static readonly Regex Device = new Regex(@"\A(?:CON|NUL|PRN|AUX|COM[0-9]|LPT[0-9])(?:\.|\z)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static void Verify(Stream input, ReleaseInfo release, byte[] signature)
        {
            if (input.Length != release.Bytes) throw new InvalidDataException();
            input.Position = 0;
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(input);
                string hex = BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
                if ("sha256:" + hex != release.Digest || !Publisher.Verify(hash, signature)) throw new InvalidDataException();
            }
        }

        internal static void Extract(Stream input, ReleaseInfo release, string staging, CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            input.Position = 0;
            string prefix = ReleaseInfo.Project + "/";
            string root = Path.GetFullPath(staging).TrimEnd('\\') + "\\";
            using (var zip = new ZipArchive(input, ZipArchiveMode.Read, true))
            {
                if (zip.Entries.Count > 256) throw new InvalidDataException();
                long budget = 64 * 1024 * 1024;
                var buffer = new byte[32768];
                foreach (var item in zip.Entries)
                {
                    stop.ThrowIfCancellationRequested();
                    if (!item.FullName.StartsWith(prefix, StringComparison.Ordinal) || item.FullName.Length > 180 ||
                        item.Length > budget || item.Length > 32 * 1024 * 1024 ||
                        (item.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0 ||
                        ((item.ExternalAttributes >> 16) & 0xf000) == 0xa000) throw new InvalidDataException();
                    if (item.FullName == prefix) continue;
                    string name = item.FullName.Substring(prefix.Length).TrimEnd('/');
                    foreach (string part in name.Split('/'))
                        if (!Part.IsMatch(part) || part.EndsWith(".", StringComparison.Ordinal) || Device.IsMatch(part))
                            throw new InvalidDataException();
                    if (item.FullName.EndsWith("/", StringComparison.Ordinal)) continue;
                    string path = Path.GetFullPath(Path.Combine(root, name));
                    if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    using (var source = item.Open())
                    using (var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        int read;
                        while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            stop.ThrowIfCancellationRequested();
                            if (read > item.Length - target.Length) throw new InvalidDataException();
                            target.Write(buffer, 0, read);
                        }
                        if (target.Length != item.Length) throw new InvalidDataException();
                        budget -= target.Length;
                    }
                }
            }
            if (!Matches(root, release.Number) || !File.Exists(Path.Combine(root, "scripts", "Install.ps1")) ||
                !File.Exists(Path.Combine(root, "scripts", "Runtime.ps1")) ||
                !File.Exists(Path.Combine(root, "src", "Desktop.cs"))) throw new InvalidDataException();
        }

        // Only update the current user's installed copy. A checkout is never
        // an installation target, even if it has the same project name.
        internal static void Install(string root, ReleaseInfo release, CancellationToken stop, Action applying)
        {
            if (release.Number <= ReleaseInfo.Current || ConfigDirectory(root) == null)
                throw new InvalidOperationException();
            byte[] signature = release.Signature(stop);
            using (var input = release.Download(stop))
                Apply(root, release, input, signature, stop, applying);
        }

        internal static void Apply(string root, ReleaseInfo release, Stream input, byte[] signature,
            CancellationToken stop, Action applying)
        {
            string config = ConfigDirectory(root);
            if (config == null || release.Number <= ReleaseInfo.Current) throw new InvalidOperationException();
            Verify(input, release, signature);
            string temp = Path.GetFullPath(Path.GetTempPath());
            string staging = Path.Combine(temp, "Hajimi-" + Guid.NewGuid().ToString("N"));
            if (Directory.Exists(staging)) throw new IOException();
            Directory.CreateDirectory(staging);
            try
            {
                Extract(input, release, staging, stop);
                stop.ThrowIfCancellationRequested();
                applying();
                RunInstaller(staging, config);
                if (!Matches(root, release.Number)) throw new InvalidDataException();
            }
            finally
            {
                try
                {
                    if (Directory.Exists(staging) && Path.GetDirectoryName(staging) == temp.TrimEnd('\\') &&
                        (File.GetAttributes(staging) & FileAttributes.ReparsePoint) == 0)
                        Directory.Delete(staging, true);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        internal static ProcessStartInfo Installer(string staging, string config)
        {
            string script = Path.Combine(staging, "scripts", "Install.ps1");
            var start = new ProcessStartInfo {
                FileName = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                Arguments = "-NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy RemoteSigned" +
                    " -File \"" + script + "\" -ConfigDir \"" + config + "\" -NoStart -UpgradeFrom " + ReleaseInfo.Current,
                WorkingDirectory = staging, UseShellExecute = false, CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            // The compiler needs Windows and profile paths, not the desktop
            // session, developer environment or network credentials.
            start.EnvironmentVariables.Clear();
            foreach (string key in new[] { "SystemRoot", "WINDIR", "SystemDrive", "ComSpec", "ProgramData",
                "ProgramFiles", "ProgramFiles(x86)", "ProgramW6432", "TEMP", "TMP", "USERPROFILE",
                "HOMEDRIVE", "HOMEPATH", "APPDATA", "LOCALAPPDATA", "PATHEXT" })
            {
                string value = Environment.GetEnvironmentVariable(key);
                if (!string.IsNullOrEmpty(value)) start.EnvironmentVariables[key] = value;
            }
            start.EnvironmentVariables["PATH"] = Environment.SystemDirectory + ";" + Path.GetDirectoryName(start.FileName);
            return start;
        }

        private static void RunInstaller(string staging, string config)
        {
            using (var process = Process.Start(Installer(staging, config)))
            {
                if (process == null) throw new InvalidOperationException();
                process.WaitForExit();
                if (process.ExitCode != 0) throw new IOException();
            }
        }
    }
}
