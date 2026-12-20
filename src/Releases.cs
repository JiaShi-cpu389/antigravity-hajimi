using System;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace Hajimi
{
    // Public release metadata only. No App session, login files or CLI are involved.
    internal sealed class ReleaseInfo
    {
        internal const string Project = "antigravity-hajimi";
        private const string Repo = "JiaShi-cpu389/" + Project;
        private const string Site = "https://github.com/" + Repo;
        private const string Latest = "https://api.github.com/repos/" + Repo + "/releases/latest";
        internal static readonly Version Current = new Version(typeof(Desktop).Assembly.GetName().Version.ToString(3));
        internal readonly Version Number;
        internal readonly int Bytes;
        internal readonly string Digest;
        internal string Tag { get { return "v" + Number; } }
        internal string FileName { get { return Project + "-" + Number + ".zip"; } }
        internal string DownloadUrl { get { return Site + "/releases/download/" + Tag + "/" + FileName; } }

        private ReleaseInfo(Version number, int bytes, string digest)
        {
            Number = number;
            Bytes = bytes;
            Digest = digest;
        }

        // Accept only canonical, three-part stable releases. Never load a URL,
        // executable name or command from the persisted update state.
        internal static ReleaseInfo Create(string tag, int bytes, string digest)
        {
            Version number;
            if (string.IsNullOrEmpty(tag) || tag.Length > 18 || tag[0] != 'v' ||
                !Version.TryParse(tag.Substring(1), out number) || number.Build < 0 || number.Revision >= 0 ||
                tag != "v" + number || number.Major > 65534 || number.Minor > 65534 || number.Build > 65534 ||
                bytes <= 0 || bytes > 32 * 1024 * 1024 || digest == null ||
                !Regex.IsMatch(digest, @"\Asha256:[a-f0-9]{64}\z")) return null;
            return new ReleaseInfo(number, bytes, digest);
        }

        private sealed class Release
        {
            public string tag_name { get; set; }
            public string html_url { get; set; }
            public bool? draft { get; set; }
            public bool? prerelease { get; set; }
            public Asset[] assets { get; set; }
        }

        private sealed class Asset
        {
            public string name { get; set; }
            public string browser_download_url { get; set; }
            public string digest { get; set; }
            public string state { get; set; }
            public int size { get; set; }
        }

        internal static ReleaseInfo Parse(string json, Version current)
        {
            var release = new JavaScriptSerializer { MaxJsonLength = 256 * 1024, RecursionLimit = 20 }
                .Deserialize<Release>(json);
            if (release == null || release.draft != false || release.prerelease != false || release.assets == null ||
                release.html_url != Site + "/releases/tag/" + release.tag_name) return null;
            ReleaseInfo found = null;
            foreach (var asset in release.assets)
            {
                if (asset == null || asset.state != "uploaded") continue;
                var item = Create(release.tag_name, asset.size, asset.digest);
                if (item == null || item.Number <= current || asset.name != item.FileName) continue;
                if (found != null || asset.browser_download_url != item.DownloadUrl) return null;
                found = item;
            }
            if (found != null)
            {
                int signatures = 0;
                foreach (var asset in release.assets)
                    if (asset != null && asset.state == "uploaded" && asset.name == found.FileName + ".sig" &&
                        asset.size == Publisher.SignatureBytes && asset.browser_download_url == found.DownloadUrl + ".sig")
                        signatures++;
                if (signatures != 1) throw new InvalidDataException();
            }
            return found;
        }

        internal static ReleaseInfo LatestRelease(CancellationToken stop)
        {
            using (var body = Fetch(new Uri(Latest), 256 * 1024, false, stop))
                return Parse(Encoding.UTF8.GetString(body.GetBuffer(), 0, (int)body.Length), Current);
        }

        internal MemoryStream Download(CancellationToken stop)
        {
            return Fetch(new Uri(DownloadUrl), Bytes, true, stop);
        }

        internal byte[] Signature(CancellationToken stop)
        {
            using (var stream = Fetch(new Uri(DownloadUrl + ".sig"), Publisher.SignatureBytes, true, stop))
                return stream.ToArray();
        }

        internal static bool IsAssetHost(Uri url)
        {
            return url != null && url.IsAbsoluteUri && url.Scheme == Uri.UriSchemeHttps && url.IsDefaultPort &&
                url.UserInfo.Length == 0 && url.Fragment.Length == 0 &&
                (url.Host == "release-assets.githubusercontent.com" || url.Host == "objects.githubusercontent.com");
        }

        private static MemoryStream Fetch(Uri url, int limit, bool download, CancellationToken stop)
        {
            int timeout = download ? 120000 : 15000;
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop))
            {
                deadline.CancelAfter(timeout);
                for (int hop = 0; hop <= 2; hop++)
                {
                    deadline.Token.ThrowIfCancellationRequested();
                    var request = WebRequest.CreateHttp(url);
                    request.UserAgent = "Antigravity-Hajimi";
                    request.Accept = download ? "application/octet-stream" : "application/vnd.github+json";
                    if (!download) request.AutomaticDecompression = DecompressionMethods.GZip;
                    request.AllowAutoRedirect = false;
                    request.KeepAlive = false;
                    request.Timeout = request.ReadWriteTimeout = timeout;
                    using (deadline.Token.Register(request.Abort))
                    using (var response = (HttpWebResponse)request.GetResponse())
                    {
                        int code = (int)response.StatusCode;
                        if (download && (code == 301 || code == 302 || code == 303 || code == 307 || code == 308))
                        {
                            Uri next;
                            if (!Uri.TryCreate(response.Headers["Location"], UriKind.Absolute, out next) ||
                                !IsAssetHost(next)) throw new InvalidDataException();
                            url = next;
                            continue;
                        }
                        if (code != 200 || response.ContentLength > limit) throw new InvalidDataException();
                        var body = new MemoryStream(download ? limit : 16384);
                        using (var source = response.GetResponseStream())
                        {
                            int count;
                            byte[] buffer = new byte[32768];
                            while ((count = source.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                deadline.Token.ThrowIfCancellationRequested();
                                if (count > limit - body.Length) throw new InvalidDataException();
                                body.Write(buffer, 0, count);
                            }
                        }
                        body.Position = 0;
                        return body;
                    }
                }
            }
            throw new InvalidDataException();
        }
    }

    // The live overlay is unique per data directory. Record an attempt before
    // the request so even an offline launch, crash or restart consumes the slot.
    internal sealed class UpdateSchedule
    {
        private sealed class State
        {
            public long CheckedUtc;
            public string Announced, Tag, Digest;
            public int Bytes;
            public bool Attempted;
        }

        private readonly string path;
        private State state = new State();
        internal ReleaseInfo Offer { get; private set; }
        internal bool NeedsBubble { get { return Offer != null && state.Announced != Offer.Tag; } }
        internal bool CanInstallSilently { get { return Offer != null && !state.Attempted; } }

        internal UpdateSchedule(string directory)
        {
            path = Path.Combine(directory, "update-state.json");
            Load();
        }

        private void Load()
        {
            Offer = null;
            try
            {
                if (File.Exists(path))
                {
                    if (new FileInfo(path).Length > 2048) throw new InvalidDataException();
                    state = new JavaScriptSerializer().Deserialize<State>(File.ReadAllText(path));
                    if (state == null || state.CheckedUtc <= 0 || state.CheckedUtc > DateTime.MaxValue.Ticks)
                        throw new InvalidDataException();
                    var saved = ReleaseInfo.Create(state.Tag, state.Bytes, state.Digest);
                    if (saved != null && saved.Number > ReleaseInfo.Current) Offer = saved;
                }
            }
            catch (Exception)
            {
                // Be conservative if a previous write was interrupted.
                state = new State { CheckedUtc = DateTime.UtcNow.Ticks };
                try { state.CheckedUtc = File.GetLastWriteTimeUtc(path).Ticks; }
                catch (Exception) { }
            }
        }

        internal bool Due(DateTime utc)
        {
            return utc.Ticks - state.CheckedUtc >= TimeSpan.TicksPerDay;
        }

        internal bool Begin(bool enabled, DateTime utc, bool manual = false)
        {
            if (!manual && (!enabled || !Due(utc))) return false;
            try
            {
                // Two Windows sessions can share one data directory. Re-read
                // the last attempt under an exclusive, short-lived file lock.
                using (new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite,
                    FileShare.None, 1, FileOptions.DeleteOnClose))
                {
                    Load();
                    if (!manual && !Due(utc)) return false;
                    state = new State { CheckedUtc = utc.Ticks, Announced = state.Announced };
                    Offer = null;
                    return Save();
                }
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        internal void Remember(ReleaseInfo value)
        {
            if (value == null || value.Number <= ReleaseInfo.Current) return;
            Offer = value;
            state.Tag = value.Tag;
            state.Digest = value.Digest;
            state.Bytes = value.Bytes;
            Save();
        }

        internal void Announce()
        {
            if (!NeedsBubble) return;
            state.Announced = Offer.Tag;
            Save();
        }

        // A declined manual update and an unsuccessful background install must
        // not start a second download on the next UI tick or App restart.
        internal bool MarkAttempted()
        {
            if (Offer == null) return false;
            state.Attempted = true;
            state.Announced = Offer.Tag;
            return Save();
        }

        private bool Save()
        {
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, new JavaScriptSerializer().Serialize(state), new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
                return true;
            }
            catch (Exception) { return false; }
            finally { try { File.Delete(temp); } catch (Exception) { } }
        }
    }
}
