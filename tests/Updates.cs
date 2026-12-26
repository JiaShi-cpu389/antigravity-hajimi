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
            var retry = new UpdateSchedule(path);
            Check(!retry.Begin(true, time.AddDays(3).AddTicks(-1)) && retry.Begin(true, time.AddDays(3)),
                "A failed attempt does not change the 24-hour check boundary");
            retry.Remember(next);
            Check(retry.CanInstallSilently, "A fresh lookup can offer the failed version again");
            File.WriteAllText(Path.Combine(path, "update-state.json"), "{");
            Check(!new UpdateSchedule(path).Due(DateTime.UtcNow), "Damaged state does not loop");
        }

        private static void RepackedRelease(string output, ReleaseInfo next)
        {
            // The first lookup saw the original ZIP. Same tag, new bytes at confirmation.
            var fresh = ReleaseInfo.Create(next.Tag, next.Bytes + 1, "sha256:" + new string('c', 64));
            var prefs = new Preferences { SilentUpdates = false };
            foreach (var replacement in new[] { fresh, null })
            {
                string data = UpdateDirectory(output);
                var previous = new UpdateSchedule(data);
                Check(previous.Begin(true, DateTime.UtcNow), "Seed initial release");
                previous.Remember(next);
                int checks = 0, prompts = 0, installs = 0;
                using (var app = new Updates(data, prefs, true, token => { checks++; return replacement; },
                    (item, token, start) => {
                        if (item.Digest != fresh.Digest || item.Bytes != fresh.Bytes) throw new InvalidDataException();
                        start();
                        installs++;
                    }))
                {
                    Check(app.TakeBubble() == next.Tag, "Show the initial offer from disk");
                    app.Run(true, item => { prompts++; return item == fresh; }).Wait();
                    int expected = replacement == null ? 0 : 1;
                    Check(checks == 1 && prompts == expected && installs == expected,
                        "Use new metadata before confirming, never download a withdrawn release");
                }
                var saved = new UpdateSchedule(data);
                Check(!saved.CanInstallSilently && (replacement == null ? saved.Offer == null :
                    saved.Offer != null && saved.Offer.Digest == fresh.Digest), "Discard stale metadata across restarts");
            }
        }

        private static void UpdateModes(string output, ReleaseInfo next)
        {
            RepackedRelease(output, next);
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
                Check(checks == 3 && installs == 1 && confirmations == 1, "Decline triggers no download");
            }
            p.SilentUpdates = true;
            using (var app = new Updates(folder, p, true, find, install))
            {
                app.Run(false, decline).Wait();
                Check(installs == 1 && checks == 3, "No immediate automatic retry after cancel");
                app.Run(true, item => true).Wait();
                Check(installs == 2 && checks == 4, "Refresh the offer from the menu");
            }
            p.AutoCheckUpdates = false;
            using (var app = new Updates(UpdateDirectory(output), p, true, find, install))
            {
                app.Run(false, decline).Wait();
                Check(checks == 4 && installs == 2 && app.TakeBubble() == null, "No background traffic when disabled");
                app.Run(true, item => { confirmations++; return true; }).Wait();
                Check(checks == 5 && installs == 3 && confirmations == 2, "Manual check and update while disabled");
            }
            p.AutoCheckUpdates = true;
            folder = UpdateDirectory(output);
            using (var app = new Updates(folder, p, true, token => { checks++; throw new IOException(); }, install))
            {
                app.Run(false, decline).Wait();
                app.Run(false, decline).Wait();
                Check(checks == 6 && installs == 3 && app.Message == null, "Offline attempts also consume the daily slot");
            }
            using (var app = new Updates(folder, p, true, find, install))
            {
                app.Run(false, decline).Wait();
                Check(checks == 6, "No auto retry after restarting offline");
            }
            using (var app = new Updates(UpdateDirectory(output), p, false, find, install))
            {
                app.Run(false, decline).Wait();
                Check(checks == 6, "No update of source checkout");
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

        private static void RejectedUpdate(Action action, string message)
        {
            try { action(); }
            catch (InvalidOperationException) { Check(true, message); return; }
            throw new InvalidOperationException(message);
        }

        private static void UpdateRootGuards(string output, ReleaseInfo next)
        {
            string config = UpdateDirectory(output);
            string root = Directory.CreateDirectory(Path.Combine(config, "plugins", ReleaseInfo.Project)).FullName;
            string manifest = Path.Combine(root, "plugin.json");
            var json = new JavaScriptSerializer();
            Action<Version> write = v => File.WriteAllText(manifest,
                json.Serialize(new { name = ReleaseInfo.Project, version = v.ToString() }));
            write(ReleaseInfo.Current);
            Check(UpdatePackage.ConfigDirectory(root) == null, "Require local.json");
            File.WriteAllText(Path.Combine(root, "local.json"), "{}");
            File.WriteAllText(manifest, "{");
            Check(UpdatePackage.ConfigDirectory(root) == null, "Reject malformed installed manifest");
            File.WriteAllText(manifest, json.Serialize(new { name = "other", version = ReleaseInfo.Current.ToString() }));
            Check(UpdatePackage.ConfigDirectory(root) == null, "Reject another plugin in the same folder");
            write(ReleaseInfo.Current);
            Check(UpdatePackage.ConfigDirectory(root) == config, "Recognize installed A");
            var same = ReleaseInfo.Create("v" + ReleaseInfo.Current, next.Bytes, next.Digest);
            RejectedUpdate(() => UpdatePackage.Install(root, same, new CancellationToken(true), () => { }),
                "Reject reinstallation before fetching a signature");

            string data = UpdateDirectory(output);
            var schedule = new UpdateSchedule(data);
            Check(schedule.Begin(true, DateTime.UtcNow), "Seed cached offer");
            schedule.Remember(next);
            var saved = new UpdateSchedule(data);
            Check(saved.Offer != null && saved.Offer.Tag == next.Tag && !saved.Due(DateTime.UtcNow),
                "Require a persistent fresh offer before invoking the offline menu");
            var prefs = new Preferences { AutoCheckUpdates = true, SilentUpdates = false };
            int prompts = 0;
            Func<ReleaseInfo, bool> decline = offer => { prompts++; return false; };
            // An existing updater remembers its eligibility. The installer must still
            // reject A if the manifest has changed since the updater was created.
            using (var hot = new Updates(root, data, prefs, token => next))
            {
                write(next.Number);
                Check(UpdatePackage.Matches(root, next.Number) && UpdatePackage.ConfigDirectory(root) == null,
                    "A cannot take over B just because the manifest matches B");
                hot.Run(true, decline).Wait();
                Check(prompts == 1 && hot.CanStart, "Existing A can still show an offer");
                RejectedUpdate(() => UpdatePackage.Install(root, next, new CancellationToken(true), () => { }),
                    "Reject stale A before fetching a signature");
                using (var empty = new MemoryStream())
                    RejectedUpdate(() => UpdatePackage.Apply(root, next, empty, new byte[0],
                        CancellationToken.None, () => { }), "Recheck stale A before package verification");
            }

            using (var cold = new Updates(root, data, prefs, token => next))
            {
                Check(cold.Button == "手动更新", "Ineligible installation must not advertise a cached offer");
                cold.Run(false, decline).Wait();
                cold.Run(true, decline).Wait();
                Check(prompts == 1 && cold.CanStart && cold.Message != null && cold.Message.Contains("install.cmd"),
                    "Restarted A refuses the mismatched installation");
                write(ReleaseInfo.Current);
                Check(UpdatePackage.ConfigDirectory(root) == config, "Restored A is eligible again");
                cold.Run(true, decline).Wait();
                Check(prompts == 1, "A rejected at startup needs a restart after external repair");
            }
            using (var repaired = new Updates(root, data, prefs, token => next))
            {
                repaired.Run(true, decline).Wait();
                Check(prompts == 2 && repaired.CanStart, "Restarted, repaired A can retry the update");
            }
        }

        private static void UpdateRetryPolicy(string output, ReleaseInfo next)
        {
            string data = UpdateDirectory(output);
            var prefs = new Preferences { AutoCheckUpdates = true, SilentUpdates = true };
            int lookups = 0, attempts = 0, confirms = 0;
            Func<CancellationToken, ReleaseInfo> lookup = token => { lookups++; return next; };
            Action<ReleaseInfo, CancellationToken, Action> install = (offer, token, start) => {
                start();
                if (++attempts <= 2) throw new IOException();
            };
            Func<ReleaseInfo, bool> confirm = offer => { confirms++; return true; };
            using (var app = new Updates(data, prefs, true, lookup, install))
            {
                app.Run(false, confirm).Wait();
                Check(attempts == 1 && app.CanStart && !app.Busy && app.Message == null,
                    "Silent installation failure clears busy state without reporting success");
                app.Run(false, confirm).Wait();
                Check(attempts == 1, "No silent retry on the next tick");
            }
            var state = new UpdateSchedule(data);
            Check(state.Offer != null && state.Offer.Tag == next.Tag && !state.CanInstallSilently,
                "Retain attempted offer after failure");
            using (var app = new Updates(data, prefs, true, lookup, install))
            {
                app.Run(false, confirm).Wait();
                Check(lookups == 1 && attempts == 1 && confirms == 0, "Restart cannot immediately retry silently");
                app.Run(true, confirm).Wait();
                Check(attempts == 2 && confirms == 1 && app.CanStart && !app.Busy &&
                    app.Message != null && app.Message.Contains("安装未完成"), "Manual failure reports installation stage");
                app.Run(true, confirm).Wait();
                Check(lookups == 3 && attempts == 3 && confirms == 2 && !app.CanStart && !app.Busy,
                    "Each manual retry checks for changes before confirmation");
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

        // Open pools without playing audio. A reinstall can keep the sound ID
        // while changing the pressed and released files behind it.
        private static void ReinstallSounds(string assets)
        {
            using (var bank = new VoiceBank(assets))
            {
                bank.Select(2);
                int first = bank.Generation;
                bank.Select(2);
                Check(bank.Generation == first, "Repeated previews reuse the current voice pool");
                bank.ReloadBuiltIn();
                Check(bank.Generation != first, "Reopen press and release sounds after reinstall");
                bank.Select(4);
                int single = bank.Generation;
                bank.ReloadBuiltIn();
                Check(bank.Generation != single, "Reopen one-shot sounds after reinstall");
                bank.Select(0);
                int muted = bank.Generation;
                bank.ReloadBuiltIn();
                Check(bank.Generation == muted, "Reinstall leaves muted playback alone");
                bank.Select(2, Path.Combine(assets, "JellyPaw.wav"));
                int personal = bank.Generation;
                bank.ReloadBuiltIn();
                Check(bank.Generation == personal, "Reinstall preserves the active custom clip");
            }
        }

        private static void UpdatePreview(string assets, string output, ReleaseInfo next)
        {
            var scene = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (bool dark in new[] { true, false })
            {
                var art = new Portrait(assets, dark);
                art.ShowUpdate(next.Tag, false);
                scene.Children.Add(new Border { Width = 308, Height = 468, Child = new Viewbox { Child = art },
                    Background = Portrait.ColorBrush(dark ? "#151927" : "#f4f5fd") });
                var menu = new Options(art, dark);
                var prefs = new Preferences { SilentUpdates = dark };
                int writes = 0, actions = 0, previews = 0, page = -1, games = 0;
                Action<double> build = height => menu.Build(prefs, () => {}, i => prefs.Skin = i,
                    i => prefs.CharacterPercent = i, i => prefs.BubblePercent = i,
                    i => { prefs.CustomSound = null; prefs.Sound = i; previews++; },
                    flag => prefs.Reminders = flag, i => page = i, () => {}, () => {}, () => {},
                    () => writes++, dark ? "手动更新" : "更新至 " + next.Tag, () => actions++, height, () => games++);
                prefs.CustomSound = "test.wav";
                build(360);
                var panel = (Border)menu.Child;
                Func<string, DependencyObject> find = name => LogicalTreeHelper.FindLogicalNode(panel, name);
                var avatar = (Button)find("StarGame");
                Check(avatar.IsEnabled && (string)avatar.ToolTip == "和哈基米接星星 · 20 秒",
                    "The portrait offers the star game in either theme");
                avatar.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Check(games == 1 && actions == 0 && writes == 0 && previews == 0 && page == -1,
                    "Opening the star game leaves the other menu actions alone");
                ((ToggleButton)find("Sounds")).IsChecked = true;
                panel.Measure(new Size(320, 360));
                panel.Arrange(new Rect(panel.DesiredSize));
                panel.UpdateLayout();
                Check(panel.DesiredSize.Height <= 341 && ((ScrollViewer)panel.Child).ScrollableHeight > 0,
                    "Short displays scroll within the available height");
                Check(!Sounds.Ids.Any(n => ((RadioButton)find("Sound" + n)).IsChecked == true),
                    "Custom sound takes precedence over the previous built-in");
                prefs.CustomSound = null;
                build(820);
                menu.Child = null;
                panel.UpdateLayout();
                var appearance = (ToggleButton)find("Appearance");
                var sounds = (ToggleButton)find("Sounds");
                var maintenance = (ToggleButton)find("Maintenance");
                panel.Measure(new Size(320, double.PositiveInfinity));
                double closedHeight = panel.DesiredSize.Height;
                Check(closedHeight <= 310, "Compact menu by default");
                appearance.IsChecked = true;
                var skin = (RadioButton)find("Skin0");
                sounds.IsChecked = true;
                panel.UpdateLayout();
                panel.Measure(new Size(320, double.PositiveInfinity));
                Check(appearance.IsChecked == false && panel.DesiredSize.Height > closedHeight &&
                    panel.DesiredSize.Height <= 452, "Sound menu height " + closedHeight + " -> " + panel.DesiredSize.Height +
                    ", appearance expanded: " + appearance.IsChecked);
                Check(((RadioButton)find("Sound2")).IsChecked == true, "Show active sound");
                foreach (int id in Sounds.Ids)
                {
                    var choice = (RadioButton)find("Sound" + id);
                    choice.IsChecked = true;
                    choice.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Check(prefs.Sound == id && sounds.IsChecked == true &&
                        Sounds.Ids.Count(n => ((RadioButton)find("Sound" + n)).IsChecked == true) == 1,
                        "Sound selection and preview keep the section open");
                }
                Check(skin.IsChecked == true, "Picking sounds does not deselect the active skin");
                var current = (RadioButton)find("Sound11");
                current.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Check(previews == Sounds.Ids.Length + 1, "Replay selected sound");
                var custom = ((UniformGrid)current.Parent).Children.OfType<Button>().Single();
                custom.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Check(page == 2, "Sound shortcut opens personal audio");
                sounds.IsChecked = false;
                panel.UpdateLayout();
                panel.Measure(new Size(320, double.PositiveInfinity));
                Check(Math.Abs(panel.DesiredSize.Height - closedHeight) < 1, "Collapse menu back to its original height");
                sounds.IsChecked = true;
                maintenance.IsChecked = true;
                Check(sounds.IsChecked == false, "Collapse sound panel on section change");
                var check = (CheckBox)find("AutoCheck");
                var silent = (CheckBox)find("Silent");
                check.IsChecked = false;
                check.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Check(!prefs.AutoCheckUpdates && !silent.IsEnabled && silent.IsChecked == false, "Turn off all automation");
                check.IsChecked = true;
                check.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                silent.IsChecked = !dark;
                silent.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Check(prefs.AutoCheckUpdates && prefs.SilentUpdates == !dark && writes == 3, "Independent menu toggles");
                ((Button)find("ManualUpdate")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Check(actions == 1, "Manual menu action");
                silent.IsChecked = dark;
                if (dark) sounds.IsChecked = true;
                panel.Measure(new Size(320, double.PositiveInfinity));
                Check(panel.DesiredSize.Height <= 452, "Menu fits short screens");
                panel.VerticalAlignment = VerticalAlignment.Center;
                scene.Children.Add(new Border { Width = 340, Height = 468, Child = panel,
                    Background = Portrait.ColorBrush(dark ? "#151927" : "#f4f5fd") });
            }
            Save(scene, 1296, 468, Path.Combine(output, "updates.png"));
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
                UpdateRootGuards(path, next);
                UpdateRetryPolicy(path, next);
                UpdateFiles(path, next);
                ReinstallSounds(assets);
                UpdatePreview(assets, output, next);
            }
            finally { Directory.Delete(path, true); }
        }
    }
}
