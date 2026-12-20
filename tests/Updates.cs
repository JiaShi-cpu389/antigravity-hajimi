using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Hajimi
{
    internal static partial class Smoke
    {
        private static string UpdateDirectory(string parent)
        {
            return Directory.CreateDirectory(Path.Combine(parent, "check-" + Guid.NewGuid().ToString("N"))).FullName;
        }

        private static void InvalidPackage(Action test, string message)
        {
            try { test(); }
            catch (InvalidDataException) { Check(true, message); return; }
            throw new InvalidOperationException(message);
        }

        private static void ReleaseParser(ReleaseInfo next)
        {
            const string site = "https://github.com/JiaShi-cpu389/antigravity-hajimi";
            var now = ReleaseInfo.Current;
            string json = new JavaScriptSerializer().Serialize(new {
                tag_name = next.Tag, html_url = site + "/releases/tag/" + next.Tag,
                draft = false, prerelease = false,
                assets = new object[] {
                    new { name = next.FileName, state = "uploaded", size = next.Bytes, digest = next.Digest,
                        browser_download_url = next.DownloadUrl },
                    new { name = next.FileName + ".sig", state = "uploaded", size = Publisher.SignatureBytes,
                        browser_download_url = next.DownloadUrl + ".sig" }
                }
            });
            Check(ReleaseInfo.Parse(json, now).Tag == next.Tag, "Stable update with ZIP and detached signature");
            Check(ReleaseInfo.Parse(json, next.Number) == null, "No same-version reinstall");
            Check(ReleaseInfo.Parse(json, new Version(99, 0, 0)) == null, "No downgrade");
            Check(ReleaseInfo.Parse(json.Replace("\"draft\":false", "\"draft\":true"), now) == null, "No drafts");
            Check(ReleaseInfo.Parse(json.Replace("\"prerelease\":false", "\"prerelease\":true"), now) == null,
                "No prereleases");
            Check(ReleaseInfo.Parse(json.Replace("github.com", "example.invalid"), now) == null, "Only official site");
            Check(ReleaseInfo.Parse(json.Replace("/download/", "/other/"), now) == null, "Exact URL required");
            InvalidPackage(() => ReleaseInfo.Parse(json.Replace(".sig", ".txt"), now), "No unsigned updates");
            foreach (string tag in new[] { "", "v1.2", "v1.2.3.4", "v1.2.3-alpha", "v1.02.3", "V1.2.3", "v1.2.3/.." })
                Check(ReleaseInfo.Create(tag, 20, next.Digest) == null, "Canonical tag only");
            Check(ReleaseInfo.Create(next.Tag, 0, next.Digest) == null &&
                ReleaseInfo.Create(next.Tag, 33554433, next.Digest) == null, "Bound download size");
            Check(ReleaseInfo.Create(next.Tag, 10, "sha256:abcd") == null, "Full digest required");
            Check(ReleaseInfo.IsAssetHost(new Uri("https://release-assets.githubusercontent.com/a")), "GitHub CDN");
            foreach (string bad in new[] { "http://release-assets.githubusercontent.com/a",
                "https://release-assets.githubusercontent.com.example.invalid/a", "https://example.invalid/a",
                "https://example.invalid@objects.githubusercontent.com/a", "file:///test.zip" })
                Check(!ReleaseInfo.IsAssetHost(new Uri(bad)), "No insecure or unrelated redirects");
        }

        private static void UpdateTiming(string output, ReleaseInfo next)
        {
            string path = UpdateDirectory(output);
            var a = new UpdateSchedule(path);
            var b = new UpdateSchedule(path);
            DateTime time = new DateTime(2026, 1, 2, 23, 59, 30, DateTimeKind.Utc);
            Check(!a.Begin(false, time) && Directory.GetFiles(path).Length == 0, "Disabled means no reservation");
            Check(a.Begin(true, time), "Reserve before network I/O");
            Check(!b.Begin(true, time.AddSeconds(2)), "Second session shares reservation");
            var restarted = new UpdateSchedule(path);
            Check(!restarted.Begin(true, time.AddMinutes(1)), "Restart at midnight does not reset the limit");
            Check(!restarted.Begin(true, time.AddDays(-1)), "Clock moved back");
            Check(!restarted.Begin(true, time.AddDays(1).AddTicks(-1)), "At least 24 hours");
            Check(restarted.Begin(true, time.AddDays(1)), "New attempt after 24 hours");
            restarted.Remember(next);
            Check(new UpdateSchedule(path).NeedsBubble, "Persist waiting notification");
            restarted.Announce();
            Check(!new UpdateSchedule(path).NeedsBubble, "One alert per version");
            Check(restarted.Begin(true, time.AddDays(2)), "Check after another day");
            restarted.Remember(next);
            Check(!restarted.NeedsBubble, "Same release stays quiet");
            Check(restarted.MarkAttempted() && !new UpdateSchedule(path).CanInstallSilently,
                "Remember failed attempts and manual deferrals");
            File.WriteAllText(Path.Combine(path, "update-state.json"), "{");
            Check(!new UpdateSchedule(path).Due(DateTime.UtcNow), "Damaged state does not loop");
        }

        private static void UpdateModes(string output, ReleaseInfo next)
        {
            int checks = 0, installs = 0, confirmations = 0;
            Func<CancellationToken, ReleaseInfo> find = token => { checks++; return next; };
            Action<ReleaseInfo, CancellationToken, Action> install = (item, token, start) => { start(); installs++; };
            Func<ReleaseInfo, bool> decline = item => { confirmations++; return false; };
            var p = new Preferences();
            using (var app = new Updates(UpdateDirectory(output), p, true, find, install))
            {
                app.Run(false, decline).Wait();
                app.Run(false, decline).Wait();
                Check(checks == 1 && installs == 1 && confirmations == 0 && app.Message == null &&
                    app.TakeBubble() == null, "Default automatically installs once with no prompt");
            }
            string folder = UpdateDirectory(output);
            p.SilentUpdates = false;
            using (var app = new Updates(folder, p, true, find, install))
            {
                app.Run(false, decline).Wait();
                Check(checks == 2 && installs == 1 && app.TakeBubble() == next.Tag &&
                    app.TakeBubble() == null, "Notify mode waits for user");
                app.Run(true, decline).Wait();
                Check(checks == 2 && installs == 1 && confirmations == 1, "Decline triggers no download");
            }
            p.SilentUpdates = true;
            using (var app = new Updates(folder, p, true, find, install))
            {
                app.Run(false, decline).Wait();
                Check(installs == 1 && checks == 2, "No immediate automatic retry after cancel");
                app.Run(true, item => true).Wait();
                Check(installs == 2 && checks == 2, "Reopen cached offer from menu");
            }
            p.AutoCheckUpdates = false;
            using (var app = new Updates(UpdateDirectory(output), p, true, find, install))
            {
                app.Run(false, decline).Wait();
                Check(checks == 2 && installs == 2 && app.TakeBubble() == null, "No background traffic when disabled");
                app.Run(true, item => { confirmations++; return true; }).Wait();
                Check(checks == 3 && installs == 3 && confirmations == 2, "Manual check and update while disabled");
            }
            p.AutoCheckUpdates = true;
            folder = UpdateDirectory(output);
            using (var app = new Updates(folder, p, true, token => { checks++; throw new IOException(); }, install))
            {
                app.Run(false, decline).Wait();
                app.Run(false, decline).Wait();
                Check(checks == 4 && installs == 3 && app.Message == null, "Offline attempts also consume the daily slot");
            }
            using (var app = new Updates(folder, p, true, find, install))
            {
                app.Run(false, decline).Wait();
                Check(checks == 4, "No auto retry after restarting offline");
            }
            using (var app = new Updates(UpdateDirectory(output), p, false, find, install))
            {
                app.Run(false, decline).Wait();
                Check(checks == 4, "No update of source checkout");
            }
            foreach (bool downloading in new[] { false, true })
            using (var started = new ManualResetEventSlim())
            {
                var prefs = new Preferences();
                Action<CancellationToken> block = stop => {
                    started.Set();
                    stop.WaitHandle.WaitOne(3000);
                    stop.ThrowIfCancellationRequested();
                };
                using (var app = new Updates(UpdateDirectory(output), prefs, true,
                    token => { if (!downloading) block(token); return next; },
                    (offer, token, start) => { block(token); installs++; }))
                {
                    Task pending = app.Run(false, decline);
                    Check(started.Wait(3000) && app.Busy, "Background operation started");
                    app.Run(true, decline).Wait();
                    if (downloading) prefs.SilentUpdates = false;
                    else prefs.AutoCheckUpdates = false;
                    app.SettingsChanged();
                    Check(pending.Wait(3000) && installs == 3 && confirmations == 2 && !app.Busy,
                        "Disable cancels pending operation without a second job");
                }
            }
        }

        private static void UpdateFiles(string output, ReleaseInfo next)
        {
            var start = UpdatePackage.Installer(output, output);
            Check(!start.UseShellExecute && start.CreateNoWindow &&
                start.WindowStyle == System.Diagnostics.ProcessWindowStyle.Hidden, "Installer has no terminal window");
            Check(!start.EnvironmentVariables.ContainsKey(AppAddress) &&
                !start.EnvironmentVariables.ContainsKey(AppSession) && !start.EnvironmentVariables.ContainsKey("GITHUB_TOKEN"),
                "No session credentials passed to installer");
            Check(UpdatePackage.ConfigDirectory(output) == null, "Checkout is not a target");

            byte[] fake = { 1, 2, 3 };
            string digest;
            using (var sha = SHA256.Create())
                digest = "sha256:" + BitConverter.ToString(sha.ComputeHash(fake)).Replace("-", "").ToLowerInvariant();
            using (var data = new MemoryStream(fake))
            {
                var item = ReleaseInfo.Create(next.Tag, fake.Length, digest);
                InvalidPackage(() => UpdatePackage.Verify(data, item, new byte[Publisher.SignatureBytes]),
                    "Matching SHA-256 cannot replace a publisher signature");
                InvalidPackage(() => UpdatePackage.Verify(data, next, new byte[0]), "Size mismatch");
            }
            foreach (string unsafeName in new[] { "../file", "x/../../nested", "sub\\other", "AUX.txt", "other:stream" })
            using (var data = new MemoryStream())
            {
                using (var archive = new ZipArchive(data, ZipArchiveMode.Create, true))
                    archive.CreateEntry(ReleaseInfo.Project + "/" + unsafeName);
                string empty = UpdateDirectory(output);
                InvalidPackage(() => UpdatePackage.Extract(data, next, empty, CancellationToken.None), "Unsafe ZIP path");
                Check(!Directory.EnumerateFileSystemEntries(empty).Any(), "Reject unsafe entries before writing");
            }
        }

        private static void UpdatePreview(string assets, string output, ReleaseInfo next)
        {
            var scene = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (bool dark in new[] { true, false })
            {
                var art = new Portrait(assets, dark);
                art.ShowUpdate(next.Tag, false);
                scene.Children.Add(new Border { Width = 308, Height = 452, Child = new Viewbox { Child = art },
                    Background = Portrait.ColorBrush(dark ? "#151927" : "#f4f5fd") });
                var menu = new Options(art, dark);
                var prefs = new Preferences { SilentUpdates = dark };
                int writes = 0, actions = 0;
                menu.Build(prefs, null, null, null, null, null, null, null, null, null, null,
                    () => writes++, dark ? "手动更新" : "更新至 " + next.Tag, () => actions++);
                var panel = (Border)menu.Child;
                menu.Child = null;
                var grids = ((StackPanel)panel.Child).Children.OfType<UniformGrid>().ToList();
                var toggles = grids.Single(g => g.Children[0] is CheckBox);
                var check = (CheckBox)toggles.Children[0];
                var silent = (CheckBox)toggles.Children[1];
                check.IsChecked = false;
                check.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Check(!prefs.AutoCheckUpdates && !silent.IsEnabled && silent.IsChecked == false, "Turn off all automation");
                check.IsChecked = true;
                check.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                silent.IsChecked = !dark;
                silent.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Check(prefs.AutoCheckUpdates && prefs.SilentUpdates == !dark && writes == 3, "Independent menu toggles");
                var row = grids.Single(g => g.Children[0] is TextBlock);
                row.Children[1].RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Check(actions == 1, "Manual menu action");
                silent.IsChecked = dark;
                panel.Measure(new Size(284, double.PositiveInfinity));
                Check(panel.DesiredSize.Height <= 452, "Menu fits short screens");
                scene.Children.Add(new Border { Width = 304, Height = 452, Child = panel,
                    Background = Portrait.ColorBrush(dark ? "#151927" : "#f4f5fd") });
            }
            Save(scene, 1224, 452, Path.Combine(output, "updates.png"));
        }

        private static void UpdateTests(string assets, string output)
        {
            var next = ReleaseInfo.Create("v9.8.7", 123456, "sha256:" + new string('b', 64));
            string path = UpdateDirectory(output);
            try
            {
                ReleaseParser(next);
                UpdateTiming(path, next);
                UpdateModes(path, next);
                UpdateFiles(path, next);
                UpdatePreview(assets, output, next);
            }
            finally { Directory.Delete(path, true); }
        }
    }
}
