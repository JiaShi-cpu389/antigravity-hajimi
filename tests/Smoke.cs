using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Hajimi
{
    internal static partial class Smoke
    {
        private static int passed;
        private static void Check(bool ok, string description)
        {
            if (!ok) throw new InvalidOperationException(description);
            passed++;
        }

        private static string Response(string bucket, string group = "Gemini Models")
        {
            return "{\"status\":\"SUCCESS\",\"command\":{\"name\":\"usage\",\"data\":{\"groups\":[{\"name\":\""
                + group + "\",\"buckets\":[" + bucket + "]}]}}}";
        }

        private const string LoginFailure =
            "{\"status\":\"FAILURE\",\"command\":{\"name\":\"usage\"},\"error\":{\"message\":\"not authenticated\"}}";

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")]
        private static extern IntPtr GetThreadDesktop(uint threadId);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetUserObjectInformation(IntPtr handle, int index, StringBuilder value, int size, out int used);

        private static readonly string[] ProxyNames = { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "NO_PROXY" };
        private const string AppAddress = "ANTIGRAVITY_LS_ADDRESS";
        private const string AppSession = "ANTIGRAVITY_CSRF_TOKEN";

        private static void ProxyPolicy()
        {
            var saved = ProxyNames.Select(name => Environment.GetEnvironmentVariable(name)).ToArray();
            try
            {
                foreach (string name in ProxyNames) Environment.SetEnvironmentVariable(name, "test-" + name);
                foreach (bool sidecar in new[] { false, true })
                foreach (bool configured in new[] { false, true })
                {
                    string[] block = QuietCli.QueryEnvironment(sidecar, configured).Split('\0');
                    foreach (string name in ProxyNames)
                    {
                        bool present = block.Contains(name + "=test-" + name);
                        Check(present == (sidecar && !configured), "Only inherit App overrides without a Windows proxy");
                    }
                }
                Check(ProxyNames.All(name => Environment.GetEnvironmentVariable(name) == "test-" + name),
                    "Building a CLI environment must not change the parent proxy");
            }
            finally
            {
                for (int i = 0; i < ProxyNames.Length; i++)
                    Environment.SetEnvironmentVariable(ProxyNames[i], saved[i]);
            }
        }

        // Run this test executable as the offline CLI. Never open a test window, even
        // when desktop creation is unavailable on a restricted Windows installation.
        private static int ProbeCli()
        {
            var name = new StringBuilder(256);
            int used;
            bool isolated = GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), 2, name, 512, out used)
                && name.ToString().StartsWith("Hajimi-Usage-", StringComparison.Ordinal);
            if (!Console.IsOutputRedirected || !Console.IsErrorRedirected || !Console.IsInputRedirected) return 2;
            if (Environment.GetEnvironmentVariable("AGY_CLI_DISABLE_AUTO_UPDATE") != "true") return 3;
            if (Environment.GetEnvironmentVariable("XDG_CACHE_HOME") != "测试 = 中文 路径") return 4;
            if (Environment.GetEnvironmentVariable("HAJIMI_PRIVATE_TEST") != null) return 5;
            if (ProxyNames.Any(key => Environment.GetEnvironmentVariable(key) != null)) return 6;
            if (Environment.GetEnvironmentVariable(AppAddress) != null ||
                Environment.GetEnvironmentVariable(AppSession) != null) return 7;
            string scenario = new DirectoryInfo(Environment.CurrentDirectory).Name;
            if (scenario == "probe-large")
            {
                // More than either pipe's capacity, even after hitting the parser caps.
                string block = new string('x', 8192);
                for (int i = 0; i < 192; i++)
                {
                    Console.Out.Write(block);
                    Console.Error.Write(block);
                }
                return 0;
            }
            if (scenario == "probe-login-0" || scenario == "probe-login-1")
            {
                Console.Write(LoginFailure);
                return scenario == "probe-login-0" ? 0 : 1;
            }
            if (scenario == "probe-expired")
            {
                Console.Write(Response("{\"window\":\"weekly\",\"remaining_count\":1,\"reset_time\":\"2001-01-01T00:00:00Z\"}"));
                return 0;
            }
            Console.Error.WriteLine("probe diagnostics: sign in");
            Console.Write(Response("{\"window\":\"weekly\",\"remaining_count\":" + (isolated ? 1 : 0) + "}"));
            return scenario == "probe-nonzero" ? 1 : 0;
        }

        private static void Parser(string data)
        {
            const string weekly = "{\"id\":\"gemini-weekly\",\"remaining_fraction\":0.631,\"reset_time\":\"2099-01-02T04:15:00Z\"}";
            const string shortTerm = "{\"id\":\"gemini-5h\",\"remaining_count\":5}";
            var both = Quota.Parse(Response(weekly + "," + shortTerm + "," + weekly));
            Check(both.Error == null && both.Limits.Count == 2, "Deduplicate limits");
            Check(both.Limits[0].Remaining == "5 次" && both.Limits[0].Name == "5 小时", "Short count before weekly");
            Check(both.Limits[1].Remaining == "63.1%" && both.Limits[1].Reset.HasValue, "Weekly percent and time");
            Check(both.Limits[1].Reset.Value.UtcDateTime.Hour == 4, "ISO UTC");
            Check(!both.Expired(both.Observed.AddSeconds(59)), "Cache hit before a minute");
            Check(both.Expired(both.Observed.AddSeconds(60)), "Cache expires at a minute");
            both.Limits[0].Reset = both.Observed.AddSeconds(3);
            Check(both.Expired(both.Observed.AddSeconds(4)), "Reset overrides cache");
            Check(Quota.Parse(Response(weekly)).Limits.Count == 1, "Do not add an absent five-hour quota");
            Check(Quota.Parse(Response(weekly, "Other")).Limits.Count == 1, "Group renamed with stable ID");
            Check(Quota.Parse(Response("{\"id\":\"claude-5h\",\"window\":\"5h\",\"remaining_fraction\":1}", "Claude")).Error != null, "Exclude other model groups");
            Check(Quota.Parse(Response("{\"window\":\"weekly\",\"remaining_fraction\":0}")).Limits[0].Remaining == "0%", "Actual zero");
            Check(Quota.Parse(Response("{\"window\":\"weekly\",\"remaining_fraction\":0.00001}")).Limits[0].Remaining == "<0.1%", "Nonzero near zero");
            Check(Quota.Parse(Response("{\"window\":\"weekly\",\"remaining_fraction\":0.99999}")).Limits[0].Remaining == ">99.9%", "Nonfull near one");
            Check(Quota.Parse(Response("{\"window\":\"weekly\",\"remaining_fraction\":1}")).Limits[0].Remaining == "100%", "Full");
            foreach (string invalid in new[] { "null", "{}", "not json", "", Response(""),
                Response("{\"window\":\"weekly\",\"remaining_fraction\":true}"),
                Response("{\"window\":\"weekly\",\"remaining_fraction\":1.1}"),
                Response("{\"window\":\"weekly\",\"remaining_fraction\":-1}"),
                Response("{\"window\":\"weekly\",\"remaining_count\":0.25}"),
                Response("{\"window\":\"weekly\",\"remaining_fraction\":0.7,\"disabled\":true}"),
                Response(weekly).Replace("SUCCESS", "FAILURE") })
                Check(Quota.Parse(invalid).Error != null, "Invalid or unavailable data");
            Check(Quota.Query("", data, CancellationToken.None).Error != null, "Missing CLI");
            Check(Quota.Query(typeof(Smoke).Assembly.Location, data, new CancellationToken(true)).Error != null, "Cancelled call");
            const string optOut = "AGY_CLI_DISABLE_AUTO_UPDATE";
            const string probeKey = "XDG_CACHE_HOME";
            const string unrelated = "HAJIMI_PRIVATE_TEST";
            string previous = Environment.GetEnvironmentVariable(optOut);
            string oldProbe = Environment.GetEnvironmentVariable(probeKey);
            string oldPrivate = Environment.GetEnvironmentVariable(unrelated);
            const string sidecar = "ANTIGRAVITY_EXECUTABLE_DATA_DIR";
            string oldSidecar = Environment.GetEnvironmentVariable(sidecar);
            string oldProxy = Environment.GetEnvironmentVariable("HTTPS_PROXY");
            Quota probe;
            try
            {
                Environment.SetEnvironmentVariable(optOut, "false");
                Environment.SetEnvironmentVariable(probeKey, "测试 = 中文 路径");
                Environment.SetEnvironmentVariable(unrelated, "test-only");
                Environment.SetEnvironmentVariable(sidecar, null);
                Environment.SetEnvironmentVariable("HTTPS_PROXY", "unrelated-shell");
                probe = Quota.Query(typeof(Smoke).Assembly.Location, data, CancellationToken.None);
                Check(probe.Error == null, "Child inherits Unicode settings but not private values or shell proxy");
                string large = Directory.CreateDirectory(Path.Combine(data, "probe-large")).FullName;
                using (var deadline = new CancellationTokenSource(6000))
                {
                    var oversized = Quota.Query(typeof(Smoke).Assembly.Location, large, deadline.Token);
                    Check(oversized.Error == "额度数据过大" && !deadline.IsCancellationRequested,
                        "Oversized stdout and stderr drain until the CLI exits");
                }
                Check(Environment.GetEnvironmentVariable(optOut) == "false", "Parent update preference is unchanged");
                Check(Environment.GetEnvironmentVariable(unrelated) == "test-only", "No change to the parent environment");
                using (var gate = new Mutex(true, Desktop.Channel(data, "Usage")))
                {
                    try
                    {
                        var busy = Task.Run(() => Quota.Query(typeof(Smoke).Assembly.Location, data, CancellationToken.None));
                        Check(busy.Wait(2000) && busy.Result.Error == "正在查额度，请稍后再试",
                            "Overlapping external query does not start another CLI");
                    }
                    finally { gate.ReleaseMutex(); }
                }
            }
            finally
            {
                Environment.SetEnvironmentVariable(optOut, previous);
                Environment.SetEnvironmentVariable(probeKey, oldProbe);
                Environment.SetEnvironmentVariable(unrelated, oldPrivate);
                Environment.SetEnvironmentVariable(sidecar, oldSidecar);
                Environment.SetEnvironmentVariable("HTTPS_PROXY", oldProxy);
            }
            Check(probe.Error == null && probe.Limits.Count == 1, "Offline CLI redirects all three standard handles");
            Check(probe.Limits[0].Count == 1, "Quota process uses an inactive Windows desktop");
        }

        private static string AppResult(string buckets, string name = "Gemini Models")
        {
            return "{\"response\":{\"groups\":[{\"displayName\":\"" + name +
                "\",\"buckets\":[" + buckets + "]}]}}";
        }

        private static void DesktopParser()
        {
            const string week = "{\"bucketId\":\"gemini-weekly\",\"window\":\"weekly\",\"remainingFraction\":0.675,\"resetTime\":\"2099-07-03T12:15:35.123456Z\"}";
            const string five = "{\"bucketId\":\"gemini-5h\",\"remainingCount\":\"7\"}";
            Quota app = Quota.ParseDesktop(AppResult(week + "," + five + "," + week));
            Check(app.FromDesktop && app.Error == null && app.Limits.Count == 2, "Read native groups, remove repeated windows");
            Check(app.Limits[0].Name == "5 小时" && app.Limits[0].Remaining == "7 次", "App five-hour numeric string");
            Check(app.Limits[1].Name == "本周" && app.Limits[1].Remaining == "67.5%", "App weekly fraction");
            Check(app.Limits[1].Reset.Value.UtcDateTime.Minute == 15, "Full desktop reset timestamp");
            Check(Quota.ParseDesktop(AppResult(week)).Limits.Count == 1, "Desktop can return only a weekly limit");
            Check(Quota.ParseDesktop(AppResult(week, "Renamed")).Error == null, "Use stable bucket ids for translated groups");
            Check(Quota.ParseDesktop(AppResult(week.Replace("0.675", "0"))).Limits[0].Remaining == "0%", "App empty quota");
            Check(Quota.ParseDesktop(AppResult("{\"window\":\"weekly\",\"remainingAmount\":4}")).Limits[0].Count == 4, "App amount");
            Check(Quota.ParseDesktop(AppResult(week.Replace("gemini-", "claude-"), "Claude")).Error != null, "Skip other model quotas");
            Check(Quota.ParseDesktop(AppResult("{\"window\":\"weekly\",\"disabled\":true,\"remainingFraction\":1}")).Error != null,
                "Skip disabled desktop bucket");
            Check(Quota.ParseDesktop(AppResult("{\"window\":\"weekly\"}")).Error != null, "Missing remaining quota is not zero");
            Check(Quota.ParseDesktop(AppResult(week.Replace("0.675", "1.2"))).Error != null, "Reject malformed desktop percentage");
            Check(Quota.ParseDesktop(Response(week)).Error != null && Quota.Parse(AppResult(week)).Error != null,
                "Response types cannot be interchanged");
            Check(DesktopQuota.ReadBody(new MemoryStream(new byte[256 * 1024 + 1]), CancellationToken.None) == null,
                "Bound the response even without Content-Length");
        }

        // Accept a single local request using a synthetic session and no App.
        // Do not log the request or contact any real quota service in tests.
        private static Quota LocalReply(string data, string cli, string reply, bool refresh,
            bool redirect = false, Quota previous = null, Action<Quota> preview = null)
        {
            var server = new TcpListener(IPAddress.Loopback, 0);
            server.Start();
            string address = server.LocalEndpoint.ToString();
            string session = Guid.NewGuid().ToString("N");
            Environment.SetEnvironmentVariable(AppAddress, address);
            Environment.SetEnvironmentVariable(AppSession, session);
            try
            {
                var responder = Task.Run(() => {
                    using (var socket = server.AcceptTcpClient())
                    using (var stream = socket.GetStream())
                    using (var reader = new StreamReader(stream, Encoding.ASCII))
                    {
                        stream.ReadTimeout = 3000;
                        string first = reader.ReadLine();
                        string line;
                        int length = 0;
                        bool signed = false;
                        while (!string.IsNullOrEmpty(line = reader.ReadLine()))
                        {
                            if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                                length = int.Parse(line.Split(':')[1]);
                            if (line.Equals("x-codeium-csrf-token: " + session, StringComparison.OrdinalIgnoreCase))
                                signed = true;
                            if (line.IndexOf("100-continue", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                var start = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                                stream.Write(start, 0, start.Length);
                            }
                        }
                        var body = new char[length];
                        int read = reader.ReadBlock(body, 0, length);
                        string status = redirect ? "302 Found\r\nLocation: http://" + address + "/other" : "200 OK";
                        var result = Encoding.UTF8.GetBytes("HTTP/1.1 " + status + "\r\nConnection: close\r\nContent-Type: application/json\r\nContent-Length: "
                            + Encoding.UTF8.GetByteCount(reply) + "\r\n\r\n" + reply);
                        stream.Write(result, 0, result.Length);
                        return signed && first.StartsWith("POST ") && first.Contains("/RetrieveUserQuotaSummary ") &&
                            read == length && new string(body) == (refresh ? "{\"forceRefresh\":true}" : "{\"forceRefresh\":false}");
                    }
                });
                var quota = Quota.Query(cli, data, CancellationToken.None, preview, refresh, previous);
                Check(responder.Wait(3500) && responder.Result, "One correctly scoped request with the expected refresh flag");
                Check(!server.Pending(), "No redirects or automatic network retries");
                return quota;
            }
            finally
            {
                server.Stop();
                Environment.SetEnvironmentVariable(AppAddress, null);
                Environment.SetEnvironmentVariable(AppSession, null);
            }
        }

        private static void DesktopRequests(string data)
        {
            string loop = IPAddress.Loopback.ToString();
            string v6 = "[" + IPAddress.IPv6Loopback + "]";
            Check(DesktopQuota.Endpoint(loop + ":23456").IsLoopback, "App address");
            Check(DesktopQuota.Endpoint("http://" + loop + ":23456").IsLoopback, "App HTTP address");
            Check(DesktopQuota.Endpoint(v6 + ":23456").IsLoopback, "App IPv6 loopback address");
            foreach (string bad in new[] { null, "", loop, loop + ":0", loop + ":65536", "example.invalid:23456",
                "https://" + loop + ":23456", loop + ":1234/other", loop + ":23456?x", "test@" + loop + ":23456",
                loop + ":1234#x", loop + ":23456\r\nHeader: x", loop + ".example.invalid:23456" })
                Check(DesktopQuota.Endpoint(bad) == null, "Reject malformed / non-local authority");

            const string week = "{\"bucketId\":\"gemini-weekly\",\"remainingFraction\":0.625,\"resetTime\":\"2099-08-20T16:45:00Z\"}";
            var direct = LocalReply(data, "", AppResult(week), false);
            Check(direct.Error == null && direct.FromDesktop && direct.Limits[0].Remaining == "62.5%", "Read without a CLI");
            var cache = new QuotaCache();
            using (var request = cache.Start()) cache.Finish(request, direct, 100);
            Check(cache.Reuse(false, 101, direct.Observed), "Merge rapid clicks");
            Check(!cache.Reuse(true, 101, direct.Observed), "Manual refresh after a normal click goes through");
            using (var request = cache.Start()) cache.Finish(request, direct, 102, true);
            Check(cache.Reuse(true, 103, direct.Observed), "Merge rapid refreshes");
            Check(!cache.Reuse(false, 1700, direct.Observed), "Allow the next App read after the debounce");
            Check(!cache.Reuse(true, 103, direct.Limits[0].Reset.Value), "Never suppress a crossed quota reset");
            var forced = LocalReply(data, typeof(Smoke).Assembly.Location, AppResult(week), true);
            Check(forced.Error == null && forced.FromDesktop, "Refresh stays in the App with a CLI installed");
            Check(LocalReply(data, "", AppResult(week), false, true).Error != null, "Reject redirected result");
            Check(LocalReply(data, "", AppResult(week.Replace("2099-", "2001-")), false).Error != null, "Reject expired quota");
            Check(LocalReply(data, "", "not JSON", false).Error != null, "Desktop-only error on bad response");
            string previous = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
            try
            {
                Environment.SetEnvironmentVariable("XDG_CACHE_HOME", "测试 = 中文 路径");
                var fallback = LocalReply(data, typeof(Smoke).Assembly.Location, "{}", false);
                Check(fallback.Error == null && !fallback.FromDesktop && fallback.Limits[0].Count == 1,
                    "An invalid App response uses the configured CLI without forwarding App session values");
                Check(LocalReply(data, "", "{}", false, previous: fallback) == fallback, "Avoid duplicate CLI lookups");
                Check(LocalReply(data, "", AppResult(week), false, previous: fallback).FromDesktop,
                    "Recovered desktop outranks a recent fallback");
                Check(LocalReply(data, "", "{}", true, previous: fallback).Error != null, "Force ignores old fallback");
                fallback.Observed = DateTimeOffset.UtcNow.AddMinutes(-2);
                Check(LocalReply(data, "", "{}", false, previous: fallback).Error != null, "Expired fallback is not a fresh reply");

                string cli = typeof(Smoke).Assembly.Location;
                string stale = AppResult(week.Replace("2099-", "2001-"));
                var valid = LocalReply(data, cli, stale, false);
                Check(!valid.FromDesktop && valid.Error == null, "Expired desktop falls back to fresh CLI quota");
                int previews = 0;
                foreach (string scenario in new[] { "probe-expired", "probe-login-0", "probe-login-1" })
                {
                    string dir = Directory.CreateDirectory(Path.Combine(data, scenario)).FullName;
                    var result = LocalReply(dir, cli, stale, true, previous: valid, preview: q => previews++);
                    Check(result.Limits.Count == 0 && previews == 0 &&
                        result.Error == (scenario == "probe-expired" ? "额度已重置，请稍后重试" : "请先运行 agy login"),
                        "Force ignores old fallback and rejects unusable CLI output: " + scenario);
                }
                string failed = Directory.CreateDirectory(Path.Combine(data, "probe-nonzero")).FullName;
                var nonzero = LocalReply(failed, cli, stale, false);
                Check(nonzero.Error == "请先运行 agy login" && nonzero.Limits.Count == 0,
                    "Successful JSON cannot override a nonzero exit with stderr");
                Check(LocalReply(failed, cli, AppResult(week), false, previous: valid).FromDesktop,
                    "Desktop recovery outranks stale CLI and recent fallback");
            }
            finally { Environment.SetEnvironmentVariable("XDG_CACHE_HOME", previous); }
        }

        private static void CancelDesktopRead(string data)
        {
            var server = new TcpListener(IPAddress.Loopback, 0);
            server.Start();
            Environment.SetEnvironmentVariable(AppAddress, server.LocalEndpoint.ToString());
            Environment.SetEnvironmentVariable(AppSession, Guid.NewGuid().ToString("N"));
            try
            {
                using (var cancel = new CancellationTokenSource())
                {
                    Task<TcpClient> incoming = server.AcceptTcpClientAsync();
                    var pending = Task.Run(() => Quota.Query(typeof(Smoke).Assembly.Location, data, cancel.Token));
                    Check(incoming.Wait(3000), "Desktop query connected to the test server");
                    using (var connection = incoming.Result)
                    {
                        cancel.Cancel();
                        Check(pending.Wait(2000) && pending.Result.Error == "已取消查询",
                            "Clearing a pending App request cancels it without starting a fallback");
                    }
                }
            }
            finally
            {
                server.Stop();
                Environment.SetEnvironmentVariable(AppAddress, null);
                Environment.SetEnvironmentVariable(AppSession, null);
            }
        }

        private sealed class ChunkReader : TextReader
        {
            private readonly Queue<string> chunks;
            internal ChunkReader(params string[] parts) { chunks = new Queue<string>(parts); }
            public override int Read(char[] buffer, int index, int count)
            {
                if (chunks.Count == 0) return 0;
                string part = chunks.Dequeue();
                part.CopyTo(0, buffer, index, part.Length);
                return part.Length;
            }
        }

        private static void QuotaPreview()
        {
            string json = Response("{\"window\":\"weekly\",\"remaining_fraction\":0.75}");
            int early = 0;
            var valid = Quota.ReadUsage(new ChunkReader(json.Substring(0, 12), json.Substring(12), "\r\n"),
                q => { early++; Check(q.Limits[0].Remaining == "75%", "Complete preview"); });
            Check(early == 1 && valid.Error == null, "Chunked output is previewed once");
            var invalid = Quota.ReadUsage(new ChunkReader("{", "bad}"), q => early++);
            Check(early == 1 && invalid.Error != null, "No invalid preview");
            var tail = Quota.ReadUsage(new ChunkReader(json, "invalid"), q => early++);
            Check(tail.Error != null, "Extra output cannot poison the cache");
            var cache = new QuotaCache();
            var now = DateTimeOffset.UtcNow;
            valid.Observed = now.AddSeconds(-90);
            using (var first = cache.Start()) cache.Finish(first, valid, 0);
            using (var pending = cache.Start())
            {
                Check(valid.Expired(now) && cache.WhileReading(now) == valid, "Recent prior value while refreshing");
                Check(cache.WhileReading(valid.Observed.AddMinutes(5)) == null, "Too old to preview");
                Check(cache.WhileReading(valid.Observed.AddSeconds(-1)) == null, "Reject future observations");
                valid.Limits[0].Reset = now;
                Check(cache.WhileReading(now) == null, "Reset invalidates a previous value immediately");
                var next = Quota.Parse(json);
                Check(cache.Preview(pending, next) && cache.WhileReading(next.Observed) == next &&
                    cache.Value == valid, "Early result is not committed until the CLI succeeds");
                cache.Clear();
                Check(!cache.Preview(pending, next) && cache.WhileReading(now) == null && cache.Value == null,
                    "Late output cannot undo clear");
            }
        }

        private static void QuotaErrors()
        {
            using (var diagnostic = new StringReader("login" + new string('x', 100000)))
            {
                string retained = Quota.ReadDiagnostics(diagnostic);
                Check(retained.Length == 64 * 1024 && retained.StartsWith("login", StringComparison.Ordinal)
                    && diagnostic.Peek() == -1, "Retain only a bounded diagnostic prefix and drain the rest");
            }
            const string login = "请先运行 agy login";
            const string upgrade = "请升级 Antigravity CLI";
            string unknown = LoginFailure.Replace("not authenticated", "private-detail");
            var now = DateTimeOffset.UtcNow;
            int previews = 0;
            var auth = Quota.ReadUsage(new ChunkReader(LoginFailure, "\r\n"), q => previews++);
            var unsupported = Quota.ReadUsage(new ChunkReader(LoginFailure.Replace("not authenticated", "unknown command")),
                q => previews++);
            Check(previews == 0, "Structured failures cannot be previewed");
            foreach (int code in new[] { 0, 1 })
            {
                Check(Quota.ResolveCli(code, auth, "", now).Error == login, "Login failure only in stdout");
                Check(Quota.ResolveCli(code, unsupported, "", now).Error == upgrade, "Unknown command only in stdout");
                foreach (string bad in new[] { unknown, "login {", LoginFailure + " login",
                    unknown.Replace("usage", "login"), unknown.Replace("private-detail", "private-detail\",\"note\":\"login"),
                    LoginFailure.Replace("message", "note"), LoginFailure.Replace("usage", "other"),
                    LoginFailure.Replace("FAILURE", "UNKNOWN"), LoginFailure.Replace("FAILURE", "SUCCESS") })
                {
                    var failure = Quota.ResolveCli(code, Quota.Parse(bad), "private-detail", now);
                    Check(failure.Limits.Count == 0 && failure.Error ==
                        (code == 0 ? "暂时无法读取额度" : "查询失败，请稍后重试"),
                        "Malformed or unrelated diagnostics stay generic and private");
                }
            }
            var valid = Quota.Parse(Response("{\"window\":\"weekly\",\"remaining_count\":2}"));
            Check(Quota.ResolveCli(0, valid, "login", now) == valid, "Ignore stderr on valid success");
            Check(Quota.ResolveCli(1, valid, "", now).Limits.Count == 0, "Reject success with nonzero exit");
            foreach (string diagnostic in new[] { "sign in", "LOGIN", "not authenticated" })
                Check(Quota.ResolveCli(1, valid, diagnostic, now).Error == login, "Only stderr identifies login");
            Check(Quota.ResolveCli(1, valid, "unknown command", now).Error == upgrade, "Only stderr identifies old CLI");
            Check(Quota.ResolveCli(1, auth, "unknown command", now).Error == upgrade, "Recognized stderr takes priority");
            Check(Quota.ResolveCli(1, auth, "private-detail", now).Error == login, "Structured error after unknown stderr");
            Check(Quota.ResolveCli(0, auth, "unknown command", now).Error == login, "Explicit stdout failure on zero exit");
        }

        private static void QueuedRefresh()
        {
            var cache = new QuotaCache();
            var now = DateTimeOffset.UtcNow;
            Check(!cache.Merge(true), "An idle refresh starts immediately");
            using (var ordinary = cache.Start())
            {
                Check(cache.Merge(false) && !cache.RefreshQueued, "Ordinary clicks share the pending read");
                Check(cache.Merge(true) && cache.Merge(true) && cache.Merge(false), "Coalesce refresh clicks");
                cache.Finish(ordinary, new Quota { Error = "transient" }, 100);
                Check(cache.RefreshQueued && !cache.Reuse(true, 101, now),
                    "A queued manual refresh bypasses even a failed ordinary read");
            }
            using (var forced = cache.Start())
            {
                Check(!cache.RefreshQueued && cache.Merge(true), "A follow-up consumes the queue");
                cache.Finish(forced, new Quota { Observed = now }, 102, true);
                Check(!cache.RefreshQueued && cache.Reuse(true, 103, now),
                    "Clicks during a forced read cannot trigger another follow-up");
            }
            using (var ordinary = cache.Start())
            {
                cache.Merge(true);
                cache.CancelQueuedRefresh();
                cache.Finish(ordinary, new Quota(), 104);
                Check(!cache.RefreshQueued, "Leaving a quota card discards the queued refresh");
            }
            using (var stale = cache.Start())
            {
                cache.Merge(true);
                cache.Clear();
                Check(!cache.RefreshQueued && !cache.Finish(stale, new Quota(), 105),
                    "Clearing or closing cannot run a delayed refresh");
            }
        }

        private static void QuotaResetBoundary()
        {
            var now = new DateTimeOffset(2032, 1, 1, 0, 0, 0, TimeSpan.Zero);
            const string week = "{\"window\":\"weekly\",\"remaining_fraction\":0.5";
            const string five = "{\"window\":\"5h\",\"remaining_fraction\":1}";
            foreach (string reset in new[] { "2031-12-31T23:59:59Z", "2032-01-01T00:00:00Z", "2032-01-01T00:00:01Z", null })
            {
                bool expired = reset == "2031-12-31T23:59:59Z" || reset == "2032-01-01T00:00:00Z";
                string single = week + (reset == null ? "" : ",\"reset_time\":\"" + reset + "\"") + "}";
                foreach (string buckets in new[] { single, five + "," + single })
                {
                    var app = Quota.ParseDesktop(AppResult(buckets.Replace("reset_time", "resetTime")
                        .Replace("remaining_fraction", "remainingFraction")));
                    Check(app.Error == null && app.ResetPassed(now) == expired, "Desktop reset boundary");
                    int previews = 0;
                    var read = Quota.ReadUsage(new ChunkReader(Response(buckets)), q => previews++, () => now);
                    var result = Quota.ResolveCli(0, read, "", now);
                    Check(read.ResetPassed(now) == expired && previews == (expired ? 0 : 1), "Preview reset boundary");
                    Check(expired ? result.Error != null && result.Limits.Count == 0 : result.Error == null && result == read,
                        "A single expired window invalidates the whole CLI response");
                }
            }
            string json = Response(week + ",\"reset_time\":\"2032-01-01T00:00:01Z\"}");
            int early = 0;
            var pending = Quota.ReadUsage(new ChunkReader(json.Substring(0, 9), json.Substring(9), "\n"),
                q => early++, () => now);
            var final = Quota.ResolveCli(0, pending, "", now.AddSeconds(1));
            var cache = new QuotaCache();
            using (var request = cache.Start()) cache.Finish(request, final, 100);
            Check(early == 1 && cache.Value.Error != null && cache.Value.Limits.Count == 0 &&
                !cache.Reuse(false, 5100, now.AddSeconds(6)), "A reset after preview commits only a retryable error");
            pending.Limits[0].Reset = DateTimeOffset.UtcNow.AddSeconds(-1);
            using (var request = cache.Start()) cache.Finish(request, pending, 200);
            Check(cache.Value.Error == "额度已重置，请稍后重试" && cache.Value.Limits.Count == 0 &&
                cache.RetryAt == 5200, "Drop a result which expired while waiting for the UI thread");
            var card = Quota.Parse(json);
            DateTimeOffset resetAt = DateTimeOffset.UtcNow.AddMinutes(1);
            card.Limits[0].Reset = resetAt;
            using (var request = cache.Start()) cache.Finish(request, card, 300);
            Check(!cache.FinalCardReset(resetAt.AddTicks(-1)) && cache.FinalCardReset(resetAt) &&
                cache.FinalCardReset(resetAt.AddMinutes(2)), "A displayed card cannot survive its reset even on hover");
            using (var read = cache.Start())
            {
                Check(!cache.FinalCardReset(resetAt) && cache.WhileReading(resetAt) == null,
                    "A reset during a new read drops only the preview, not the pending request");
                cache.Clear();
            }
        }

        private static void HostIdentity()
        {
            Check(Host.IsAntigravity(0) == null, "Reject missing foreground process");
            using (var self = System.Diagnostics.Process.GetCurrentProcess())
                Check(Host.IsAntigravity(self.Id) == false, "Unrelated process is not a desktop host");
            var identity = new Host.ForegroundIdentity();
            int probes = 0;
            Func<int, bool?> lookup = pid => { probes++; return probes == 1 ? (bool?)null : pid == 2; };
            Check(!identity.Matches(new IntPtr(1), 2, 0, lookup), "Temporary error stays hidden");
            Check(!identity.Matches(new IntPtr(1), 2, 500, lookup) && probes == 1, "Bounded retry rate");
            Check(identity.Matches(new IntPtr(1), 2, 800, lookup), "Recover on the same foreground window");
            Check(identity.Matches(new IntPtr(1), 2, 3000, lookup) && probes == 2, "Avoid repeated lookups");
            Check(!identity.Matches(new IntPtr(1), 3, 3001, lookup), "Reused handle must match its new process");
            Check(identity.Matches(new IntPtr(4), 2, 3002, lookup), "Switch to a new host immediately");
        }

        private static void Notifications(string data)
        {
            const string id = "a12b3456-78a9-4ede-8adc-1020ddeaf123";
            const string done = "{\"hookEventName\":\"Stop\",\"conversationId\":\"" + id +
                "\",\"terminationReason\":\"NO_TOOL_CALL\",\"error\":\"\",\"fullyIdle\":true}";
            const string ask = "{\"hookEventName\":\"PreToolUse\",\"conversationId\":\"" + id +
                "\",\"toolCall\":{\"name\":\"ask_question\",\"args\":{\"questions\":[]}}}";
            var answer = Reminder.Parse(done);
            var question = Reminder.Parse(ask);
            Check(answer != null && !answer.Question && answer.Message(null) == "Antigravity 有新的回答", "Normal stop");
            Check(question.Question && question.Message("测试任务") == "「测试任务」会话向你提问了一个问题", "Named question");
            Check(question.Message(null).Contains("a12b3456") && question.Message(new string('字', 36)).Contains("…"),
                "Short ID fallback and long titles");
            Check(ConversationTitle.Find(id, Path.Combine(data, "absent.db")) == null &&
                !File.Exists(Path.Combine(data, "absent.db")), "Do not create missing title database");
            foreach (var reason in new[] { "USER_CANCELED", "ERROR", "MAX_INVOCATIONS", "MAX_TOKEN_BUDGET_EXCEEDED", "UNKNOWN" })
                Check(Reminder.Parse(done.Replace("NO_TOOL_CALL", reason)) == null, "Skip " + reason);
            Check(Reminder.Parse(done.Replace("true", "false")) == null, "Still busy");
            Check(Reminder.Parse(done.Replace("\"error\":\"\"", "\"error\":\"failed\"")) == null, "Failed turn");
            Check(Reminder.Parse(done.Replace("{", "{\"rootConversationId\":\"" + Guid.NewGuid() + "\",")) == null,
                "Ignore subagent completions");
            Check(Reminder.Parse(ask.Replace("ask_question", "run_command")) == null &&
                  Reminder.Parse(ask.Replace("PreToolUse", "PostToolUse")) == null, "Only before an actual question");
            Check(Reminder.Parse(ask.Replace(id, "invalid")) == null, "Reject malformed identifiers");
            Check(Reminder.Parse(done.Replace("{", "{\"artifactDirectoryPath\":\"~/.gemini/antigravity-cli/brain/x\",")) == null,
                "Skip CLI conversations");
            Reminder received = null;
            using (var ready = new AutoResetEvent(false))
            using (var listener = new ReminderReceiver(data, value => { received = value; ready.Set(); }))
            {
                foreach (var original in new[] { question, answer })
                {
                    original.Send(data);
                    Check(ready.WaitOne(2000) && received.Conversation == original.Conversation &&
                        received.Question == original.Question, "Local event forwarding");
                }
            }
        }

        private static void ClearCache()
        {
            var cache = new QuotaCache();
            using (var read = cache.Start()) cache.Finish(read, new Quota(), 100);
            Check(cache.Value != null && cache.RetryAt > 100, "Store successful query");
            using (var stale = cache.Start())
            {
                cache.Clear();
                Check(stale.IsCancellationRequested && !cache.InFlight && cache.Value == null && cache.RetryAt == 0,
                    "Clear cache cancels query and resets cooldown");
                using (var next = cache.Start())
                {
                    Check(!cache.Finish(stale, new Quota(), 101) && cache.InFlight && cache.Value == null, "Reject stale data");
                    var result = new Quota();
                    Check(cache.Finish(next, result, 102) && !cache.InFlight && cache.Value == result, "Fresh query after clear");
                }
            }
            cache.Clear();
            Check(cache.Value == null && cache.RetryAt == 0, "Clear an idle cache");
        }

        private static void CheckRounds(QuoteBook book, string[] expected, int rounds)
        {
            var recent = new Queue<string>();
            var seen = new HashSet<string>();
            var totals = expected.ToDictionary(line => line, line => 0);
            for (int round = 0; round < rounds; round++)
            {
                seen.Clear();
                for (int i = 0; i < expected.Length; i++)
                {
                    string line = book.Next();
                    if (recent.Contains(line) || !seen.Add(line))
                        throw new InvalidDataException("Repeated quote in round or cooldown");
                    totals[line]++;
                    recent.Enqueue(line);
                    if (recent.Count > Math.Min(5, expected.Length - 1)) recent.Dequeue();
                }
            }
            Check(totals.Values.All(count => count == rounds), "Equal frequencies and no repeats across the boundary");
        }

        private static void BuiltInSounds(string assets, string settings)
        {
            Check(Sounds.Ids.SequenceEqual(new[] { 0, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11 }),
                "Built-in sound IDs, excluding the retired slot");
            Check(Sounds.Ids.Select(Sounds.Name).Distinct().Count() == Sounds.Ids.Length,
                "Each sound has its own menu label");
            var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (int id in Sounds.Ids)
            {
                var effect = Sounds.Get(id);
                Check(effect.Id == id && (effect.Down != null) == (id != 0) &&
                    (effect.Up != null) == (id == 2 || id == 3), "Press and release mapping for " + effect.Label);
                new Preferences { Sound = id, CharacterPercent = 115, Skin = 1 }.Write(settings);
                var saved = Preferences.Read(settings);
                Check(saved.Sound == id && saved.Skin == 1 && saved.CharacterPercent == 115,
                    "Persistent sound " + effect.Label);
                foreach (string name in new[] { effect.Down, effect.Up })
                {
                    if (name == null) continue;
                    Check(Path.GetFileName(name) == name && files.Add(name), "Distinct built-in asset " + name);
                    byte[] wav = File.ReadAllBytes(Path.Combine(assets, name));
                    Check(wav.Length > 100 && Encoding.ASCII.GetString(wav, 0, 4) == "RIFF"
                        && Encoding.ASCII.GetString(wav, 8, 4) == "WAVE"
                        && BitConverter.ToInt32(wav, 4) == wav.Length - 8 && BitConverter.ToInt32(wav, 24) == 44100,
                        "Valid RIFF sample at 44100 Hz: " + name);
                    Check(BitConverter.ToInt16(wav, 20) == 1 && BitConverter.ToInt16(wav, 22) == 1
                        && BitConverter.ToInt16(wav, 34) == 16, "16-bit mono PCM: " + name);
                }
            }
            new Preferences { Sound = 999, CustomSound = "tap.wav", BubblePercent = 85 }.Write(settings);
            var fallback = Preferences.Read(settings);
            Check(fallback.Sound == 2 && fallback.CustomSound == "tap.wav" && fallback.BubblePercent == 85,
                "Unknown sound ID preserves the custom selection and unrelated settings");
        }

        private static void DragPosition(string assets, string file)
        {
            File.WriteAllText(file, "{\"X\":0,\"Y\":0.5}");
            var p = Preferences.Read(file);
            Check(p.Mirrored, "Legacy left dock still faces inward");
            var art = new Portrait(assets, false);
            foreach (int dpi in new[] { 96, 144 })
            foreach (var sizes in new[] { new[] { 100, 100 }, new[] { 60, 160 } })
            foreach (bool left in new[] { true, false })
            {
                var frame = new Bounds { W = 1600 * dpi / 96, H = 900 * dpi / 96, Dpi = dpi };
                art.Resize(sizes[0], sizes[1]);
                double scale = frame.Fit(art.Width, art.Height);
                int width = (int)Math.Round(art.Width * scale);
                p.SetPosition(left ? 0 : 1, 0.5);
                art.Mirror(p.Mirrored);
                double travel = 400 * frame.Scale / (frame.W - width);
                double x = left ? travel : 1 - travel;
                double before = Math.Round(x * (frame.W - width)) + Canvas.GetLeft(art.Cat) * scale;
                p.SetPosition(Bounds.Snap(x, frame.W, width), 0.5);
                art.Mirror(p.Mirrored);
                double after = Math.Round(p.X * (frame.W - width)) + Canvas.GetLeft(art.Cat) * scale;
                Check(p.Mirrored == left && Math.Abs(after - before) < 0.01, "Free drop keeps cat under cursor");
                p.Write(file);
                p = Preferences.Read(file);
                Check(p.Mirrored == left && Math.Abs(p.X - x) < 0.000001, "Free drop survives restart");
                p.SetPosition(Bounds.Snap(left ? 0.99 : 0.01, frame.W, width), 0.5);
                Check(p.Mirrored != left && p.X == (left ? 1 : 0), "Snap to opposite edge faces inward");
            }
            p.SetPosition(-0.1, 1.1);
            Check(p.X == 0 && p.Y == 1 && p.Mirrored, "Clamp overshoot to bottom left");
            p.SetPosition(1, 1);
            Check(p.X == 1 && p.Y == 1 && !p.Mirrored, "Reset to bottom right clears mirroring");
        }

        private static void StarChallenge(string file)
        {
            // One slow frame and many small frames must resolve the same crossings.
            const double tick = 1.0 / 64;
            double center = StarRound.Width / 2;
            var slow = new StarRound(17);
            var fast = new StarRound(17);
            foreach (double invalid in new[] { 0.0, -1, double.NaN, double.PositiveInfinity })
                slow.Step(invalid, 0, null);
            Check(slow.Elapsed == 0 && slow.PlayerX == center && slow.Drops[0].X == center,
                "Invalid or paused frames leave the opening star and player centered");
            slow.Step(25, center, null);
            for (int i = 0; i < 20 * 64; i++) fast.Step(tick, center, null);
            Check(slow.Finished && fast.Finished && slow.Elapsed == 20 && fast.Elapsed == 20 &&
                slow.Caught + slow.Missed == 30 && slow.Caught > 0 && slow.Missed > 0,
                "Resolve every star exactly once over twenty seconds");
            Check(slow.Caught == fast.Caught && slow.Score == fast.Score &&
                slow.BestCombo == fast.BestCombo && slow.Missed == fast.Missed,
                "Frame rate does not change scoring for the same input");
            slow.Step(1, 0, (x, gold, points) => { throw new InvalidOperationException("Late catch"); });
            Check(slow.Elapsed == 20 && slow.Score == fast.Score && slow.PlayerX == center,
                "Finished rounds ignore input");

            var edge = new StarRound(5);
            edge.Step(1, -100, null);
            Check(edge.PlayerX == StarRound.Radius, "Clamp player at left edge");
            edge.Step(1, StarRound.Width + 100, null);
            Check(edge.PlayerX == StarRound.Width - StarRound.Radius, "Clamp player at right edge");
            var hit = new StarRound(5);
            var missEdge = new StarRound(5);
            hit.Step(hit.Drops[0].Arrival, center + StarRound.Radius, null);
            missEdge.Step(missEdge.Drops[0].Arrival, center + StarRound.Radius + 1, null);
            Check(hit.Caught == 1 && missEdge.Missed == 1, "Catch on the rim but not a pixel beyond");

            // Track each approaching star, then try the same run with a deliberate miss.
            foreach (bool miss in new[] { false, true })
            {
                var round = new StarRound(42);
                int catches = 0, golden = 0, score = 0;
                bool correct = true;
                Action<double, bool, int> record = (x, gold, points) => {
                    catches++;
                    if (gold) golden++;
                    int expected = (gold ? 3 : 1) + (catches % 5 == 0 ? 2 : 0);
                    score += expected;
                    correct &= points == expected && round.Score == score && round.Combo == catches &&
                        Math.Abs(x - round.PlayerX) <= StarRound.Radius;
                };
                for (int i = 0; i < 20 * 64 && round.Missed == 0; i++)
                {
                    double target = round.Drops.Count == 0 ? center : round.Drops[0].X;
                    if (miss && catches == 5) target = target < center ? StarRound.Width : 0;
                    round.Step(tick, target, record);
                }
                Check(correct && catches == round.Caught && score == round.Score,
                    "Catch events include base, gold and five-in-a-row points exactly once");
                if (miss)
                    Check(round.Caught == 5 && round.Missed == 1 && round.Combo == 0 && round.BestCombo == 5,
                        "Missing a star breaks the streak but preserves the best combo and points");
                else
                    Check(round.Finished && round.Caught == 30 && golden == 4 &&
                        round.Score == 50 && round.Score == StarRound.MaxScore,
                        "Following the closest star can achieve a perfect score");
            }

            foreach (int invalid in new[] { -1, StarRound.MaxScore + 1 })
            {
                File.WriteAllText(file, "{\"Sound\":0,\"StarBest\":" + invalid + "}");
                var legacy = Preferences.Read(file);
                Check(legacy.StarBest == 0 && legacy.Sound == 0, "Invalid scores do not reset other preferences");
            }
            var prefs = Preferences.Read(file);
            prefs.RecordStars(27, file);
            prefs.RecordStars(12, file);
            prefs.RecordStars(StarRound.MaxScore + 1, file);
            var saved = Preferences.Read(file);
            Check(prefs.StarBest == 27 && saved.StarBest == 27 && saved.Sound == 0,
                "Only the highest score survives restart, with mute preserved");
        }

        private static void StarBoardControls(string assets)
        {
            int saved = 0;
            var cues = new List<StarCue>();
            var board = new StarBoard(new Portrait(assets, false).Cat.Source, 0, score => saved += score, cues.Add);
            Check(Sounds.Get((int)StarCue.Sparkle).Down == "Stardust.wav" &&
                Sounds.Get((int)StarCue.Gold).Down == "TwinBell.wav" &&
                Sounds.Get((int)StarCue.Finish).Down == "AfternoonChord.wav", "Star effects reuse the expected WAVs");
            Check(board.Hit(new Point(216, 462)) == StarBoard.Control.Play &&
                board.Hit(new Point(400, 31)) == StarBoard.Control.Close, "Start and close controls on the cover");
            board.Start();
            var first = board.Round;
            board.Advance(1, 216);
            Check(board.Hit(new Point(354, 31)) == StarBoard.Control.Play &&
                board.Hit(new Point(216, 462)) == StarBoard.Control.None, "Pause control replaces start");
            board.Pause();
            board.Advance(22, 216);
            Check(first.Elapsed == 1 && !board.Playing && saved == 0, "Paused game ignores elapsed time");
            Check(cues.Count == 0, "Opening and pausing before the first catch are quiet");
            board.Start();
            Check(board.Round == first && board.Playing, "Resume preserves the round");
            for (int i = 0; i < 200 && board.Playing; ++i)
                board.Advance(0.1, first.Drops.Count == 0 ? first.PlayerX : first.Drops[0].X);
            Check(first.Finished && !board.Playing && saved == StarRound.MaxScore, "Save a perfect score");
            Check(cues.Count == 31 && cues.Count(c => c == StarCue.Sparkle) == 26 &&
                cues.Count(c => c == StarCue.Gold) == 4 && cues.Last() == StarCue.Finish,
                "One cue per catch, followed by a single finish chord");
            cues.Clear();
            board.Start();
            board.Advance(20, 216);
            board.Advance(1, 216);
            Check(cues.Count == board.Round.Caught + 1 && cues.Count(c => c == StarCue.Finish) == 1 &&
                cues.Last() == StarCue.Finish, "Misses are silent and replay finishes once even without a new record");
            Check(board.Round != first && !board.Playing && saved == StarRound.MaxScore, "Replay preserves the record");
        }

        private static void State(string assets, string data)
        {
            string file = Path.Combine(data, "test-settings.json");
            BuiltInSounds(assets, file);
            Check(new Preferences().Sound == 2, "New installations default to the tone");
            File.WriteAllText(file, "{\"Sound\":1,\"CustomSound\":\"tap.wav\",\"Skin\":1}");
            var migrated = Preferences.Read(file);
            Check(migrated.StarBest == 0, "Existing users start without a star record");
            Check(migrated.AutoCheckUpdates && migrated.SilentUpdates, "Existing installations default to silent updates");
            Check(migrated.Sound == 2 && migrated.CustomSound == "tap.wav" && migrated.Skin == 1,
                "Retired sound falls back to the tone without changing other preferences");
            File.WriteAllText(file, "{\"Sound\":0}");
            Check(Preferences.Read(file).Sound == 0, "Muted installations stay muted");
            File.WriteAllText(file, "{\"Size\":2,\"Sound\":3,\"X\":0.4,\"Y\":0}");
            var p = Preferences.Read(file);
            Check(p.Skin == 0 && p.Size == 2 && p.Sound == 3 && p.X == 0.4 && p.Y == 0 && !p.Mirrored,
                "Upgrades default to the new portrait and preserve the old settings");
            p.Skin = 1;
            Check(p.CharacterPercent == 122 && p.BubblePercent == 122 && p.Reminders, "Legacy sizes preserved");
            p.CharacterPercent = 85;
            p.BubblePercent = 130;
            p.Reminders = false;
            p.AutoCheckUpdates = p.SilentUpdates = false;
            p.Write(file);
            p = Preferences.Read(file);
            Check(!p.AutoCheckUpdates && !p.SilentUpdates, "Persist both update settings");
            Check(p.CharacterPercent == 85 && p.BubblePercent == 130 && !p.Reminders, "Independent scales and notification toggle");
            p.CharacterPercent = 800;
            p.BubblePercent = -1;
            Check(p.CharacterPercent == 160 && p.BubblePercent == 60, "Bound percentages");
            Check(p.Skin == 1 && p.Size == 2 && p.Sound == 3 && p.X == 0.4 && p.Y == 0, "Settings round trip");
            p.Skin = 8;
            p.Write(file);
            p = Preferences.Read(file);
            Check(p.Skin == 0 && p.Size == 2 && p.Sound == 3, "Unknown skin falls back without resetting the preferences");
            File.WriteAllText(file, "{\"Size\":99,\"X\":-1}");
            Check(Preferences.Read(file).Size == 1, "Invalid preferences");
            DragPosition(assets, file);
            StarChallenge(file);
            File.Delete(file);
            Check(Bounds.Snap(0.07, 1600, 300) == 0 && Bounds.Snap(0.93, 1600, 300) == 1, "Edge anchors");
            Check(Bounds.Snap(0.42, 1600, 300) == 0.42, "Free movement");
            Check(Math.Round(new Bounds { W = 900, H = 670, Dpi = 144 }.Fit(1026, 1026) * 1026) == 462, "150% DPI");
            Check(Math.Round(new Bounds { W = 260, H = 220, Dpi = 144 }.Fit(1050, 1380) * 1380) == 220, "Small window");
            string quotes = Path.Combine(assets, "quotes.json");
            var json = new JavaScriptSerializer();
            var lines = json.Deserialize<Dictionary<string, object>[]>(File.ReadAllText(quotes))
                .Select(item => (string)item["text"]).ToArray();
            Check(lines.Length == 39 && lines.Distinct().Count() == 39, "39 unique built-in quotes");
            Check(lines.Contains("好基米...") && lines.Contains("氢王朝被\n新氦革命推翻了喵！"), "Revised and retained quotes");
            CheckRounds(new QuoteBook(quotes), lines, 100);
            string single = Path.Combine(data, "single.json");
            foreach (int size in new[] { 1, 2, 6, 7 })
            {
                string[] subset = lines.Take(size).ToArray();
                File.WriteAllText(single, json.Serialize(subset.Select(line => new { text = line }).ToArray()));
                CheckRounds(new QuoteBook(single), subset, 12);
            }
            File.WriteAllText(single, "[{\"text\":\"甲\",\"weight\":80},{\"text\":\"乙\"}," +
                "{\"text\":\"丙\",\"weight\":1},{\"text\":\"停用\",\"weight\":0}]");
            CheckRounds(new QuoteBook(single), new[] { "甲", "乙", "丙" }, 10);
            File.WriteAllText(single, "[{\"text\":\"喵\",\"weight\":1}]");
            var small = new QuoteBook(single);
            Check(small.Next() == small.Next() && small.Next() == "喵", "Single-line custom quote file");
            File.WriteAllText(single, "broken");
            File.SetLastWriteTimeUtc(single, DateTime.UtcNow.AddSeconds(-2));
            Check(small.Next() == "喵", "Keep last valid dialogue during editing");
            File.WriteAllText(single, "[{\"text\":\"你好\",\"weight\":1}]");
            File.SetLastWriteTimeUtc(single, DateTime.UtcNow.AddSeconds(-1));
            Check(small.Next() == "你好", "Reload valid edited dialogue without restart");
            File.Delete(single);
            Check(!Desktop.Signal(data, "Status"), "Isolated session");
            using (var signal = new EventWaitHandle(false, EventResetMode.AutoReset, Desktop.Channel(data, "Show")))
                Check(Desktop.Signal(data, "Show") && signal.WaitOne(0), "Single-instance signaling");
        }

        private static void RejectPersonal(Action change, string description)
        {
            bool rejected = false;
            try { change(); }
            catch (InvalidDataException) { rejected = true; }
            Check(rejected, description);
        }

        private static void PersonalData(string assets, string data)
        {
            string folder = Path.Combine(Path.GetFullPath(data), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                var personal = new Personal(folder);
                string photo = Path.Combine(folder, "小猫 #1.png"), clip = Path.Combine(folder, "提示音.wav");
                File.Copy(Path.Combine(assets, "gemini.png"), photo);
                File.Copy(Path.Combine(assets, "ToneDown.wav"), clip);
                string skin = personal.ImportSkin(photo), sound = personal.ImportSound(clip);
                string otherSkin = personal.ImportSkin(photo), otherSound = personal.ImportSound(clip);
                Check(skin != otherSkin && sound != otherSound && personal.Skins.Length == 2 &&
                    personal.Sounds.Length == 2, "Duplicate imports keep both copies");
                Check(personal.SkinPath(photo) == null && personal.SoundPath(@"..\..\提示音.wav") == null,
                    "Reject absolute and relative paths outside the library");
                var thumb = personal.ReadSkin(skin, 128);
                Check(thumb.IsFrozen && thumb.PixelWidth == 128 && thumb.PixelHeight == 128, "Thumbnail size");
                string prefs = Path.Combine(folder, "settings.json");
                new Preferences { CustomSkin = skin, CustomSound = sound, Skin = 1, Sound = 2 }.Write(prefs);
                var saved = Preferences.Read(prefs);
                Check(saved.CustomSkin == skin && saved.CustomSound == sound && saved.Skin == 1 && saved.Sound == 2,
                    "Custom selections and their built-in fallbacks survive restart");
                personal.RemoveSkin(skin);
                personal.RemoveSound(sound);
                Check(personal.SkinPath(skin) == null && personal.SoundPath(sound) == null &&
                    File.ReadAllBytes(photo).SequenceEqual(File.ReadAllBytes(personal.SkinPath(otherSkin))) &&
                    File.ReadAllBytes(clip).SequenceEqual(File.ReadAllBytes(personal.SoundPath(otherSound))),
                    "Deleting a copy leaves the originals and the other copies intact");
                File.WriteAllText(photo, "bad image");
                File.WriteAllText(clip, "bad audio");
                RejectPersonal(() => personal.ImportSkin(photo), "Reject corrupt PNG");
                RejectPersonal(() => personal.ImportSound(clip), "Reject corrupt WAV");

                // A two-line pool cannot repeat, so this test never depends on the random seed.
                string defaults = Path.Combine(folder, "defaults.json");
                File.WriteAllText(defaults, "[{\"text\":\"默认\",\"weight\":1}]");
                var book = new QuoteBook(defaults, personal);
                personal.AddQuote(" 你好\r\n喵 ");
                Check(new HashSet<string> { book.Next(), book.Next() }.SetEquals(new[] { "默认", "你好\n喵" }),
                    "Personal and default quotes share a pool");
                personal.EditQuote("你好\n喵", "新台词");
                Check(new Personal(folder).Quotes.Single() == "新台词" &&
                    new[] { book.Next(), book.Next() }.Contains("新台词"), "Edited quote persists and reloads");
                RejectPersonal(() => personal.AddQuote("新台词"), "Reject duplicate text");
                personal.RemoveQuote("新台词");
                Check(personal.Quotes.Length == 0 && book.Next() == "默认" && book.Next() == "默认",
                    "Deleting a quote restores the default pool immediately");
                personal.AddQuote("默\n认");
                personal.AddQuote("另一句");
                CheckRounds(book, new[] { "默认", "另一句" }, 10);
                book.Next();
                personal.RemoveQuote("另一句");
                Check(book.Next() == "默认", "Changing the pool discards pending picks");
                personal.RemoveQuote("默\n认");
                string file = Path.Combine(folder, "custom", "quotes.json");
                File.WriteAllText(file, "incomplete");
                RejectPersonal(() => personal.AddQuote("喵"), "Do not save over invalid personal data");
                Check(File.ReadAllText(file) == "incomplete", "Original damaged file preserved");
            }
            finally { Directory.Delete(folder, true); }
        }

        private static void Relocation(string assets, string data)
        {
            string temp = Path.Combine(Path.GetFullPath(data), Guid.NewGuid().ToString("N"));
            string first = Path.Combine(temp, "原位置"), second = Path.Combine(temp, "新位置 #2");
            Directory.CreateDirectory(first);
            try
            {
                string plugin = Path.Combine(first, "plugin");
                Directory.CreateDirectory(plugin);
                File.WriteAllText(Path.Combine(plugin, "local.json"),
                    "{\"dataDir\":\"../个人 数据\",\"cliPath\":\"../Tools/agy.exe\"}");
                string original, tool;
                Desktop.ReadInstall(plugin, out original, out tool);
                var store = new Personal(original);
                string skin = store.ImportSkin(Path.Combine(assets, "hajimi.png"));
                string sound = store.ImportSound(Path.Combine(assets, "ToneDown.wav"));
                store.AddQuote("换了位置也可以用");
                var prefs = new Preferences { CustomSkin = skin, CustomSound = sound };
                prefs.Write(Path.Combine(original, "settings.json"));
                Directory.Move(first, second);
                string moved;
                Desktop.ReadInstall(Path.Combine(second, "plugin"), out moved, out tool);
                Check(moved == Path.Combine(second, "个人 数据") && tool == Path.Combine(second, "Tools", "agy.exe"),
                    "Resolve the moved installation independently of the process working directory");
                File.WriteAllText(Path.Combine(second, "plugin", "local.json"), "{\"dataDir\":\"../个人 数据\",\"desktopOnly\":true,\"cliPath\":\"../Tools/agy.exe\"}");
                Desktop.ReadInstall(Path.Combine(second, "plugin"), out moved, out tool);
                Check(tool == "" && moved == Path.Combine(second, "个人 数据"), "Desktop-only settings keep CLI disabled");
                var restored = Preferences.Read(Path.Combine(moved, "settings.json"));
                var next = new Personal(moved);
                Check(next.SkinPath(restored.CustomSkin) != null && next.SoundPath(restored.CustomSound) != null &&
                    next.Quotes.Single() == "换了位置也可以用", "Relocated quotes, skin and sound");
            }
            finally { Directory.Delete(temp, true); }
        }

        private static void Skins(string assets, string data)
        {
            var view = new Portrait(assets, false);
            var cat = view.Cat;
            var original = cat.Source;
            Check(view.Skin == 0 && original != null, "New default portrait");
            view.ShowText("喵～", false);
            view.Mirror(true);
            for (int step = 0; step < 2; step++)
            {
                view.SetSkin(step);
                var image = (BitmapSource)view.Cat.Source;
                var converted = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
                var pixel = new byte[4];
                converted.CopyPixels(new Int32Rect(0, 0, 1, 1), pixel, 4, 0);
                Check(pixel[3] == 0, "Transparent corner");
                converted.CopyPixels(new Int32Rect(image.PixelWidth / 2, image.PixelHeight / 2, 1, 1), pixel, 4, 0);
                Check(pixel[3] > 240 && image.PixelWidth == image.PixelHeight && image.PixelWidth >= 600,
                    "Full square sprite with an opaque center");
            }
            var colorful = cat.Source;
            Check(view.Skin == 1 && colorful != original && cat == view.Cat, "Switch without replacing event target");
            Check(view.IsLeft && view.Bubble.Visibility == Visibility.Visible, "Switch preserves active bubble and left anchor");
            for (int i = 0; i < 100; i++) view.SetSkin(i % 2);
            Check(view.Cat.Source == colorful, "Reuse cached colorful portrait");
            view.SetSkin(0);
            Check(view.Cat.Source == original, "Restore original default portrait");

            string isolated = Path.Combine(data, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(isolated);
            string a = Path.Combine(isolated, "hajimi.png"), b = Path.Combine(isolated, "gemini.png");
            try
            {
                File.Copy(Path.Combine(assets, "gemini.png"), b);
                Check(new Portrait(isolated, false).Skin == 1, "Fallback when new file is missing");
                File.WriteAllText(a, "damaged");
                Check(new Portrait(isolated, false).Skin == 1, "Fallback when new file is damaged");
                File.Delete(b);
                File.Copy(Path.Combine(assets, "hajimi.png"), a, true);
                Check(new Portrait(isolated, true, 1).Skin == 0, "Fallback when old file is missing");
            }
            finally { File.Delete(a); File.Delete(b); Directory.Delete(isolated); }
        }

        private static void MenuShortcut(string assets, string output)
        {
            var scene = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (bool left in new[] { false, true })
            {
                var art = new Portrait(assets, !left, left ? 1 : 0);
                var button = art.MenuButton;
                Check(button.Visibility == Visibility.Hidden && !button.Focusable, "Hidden menu shortcut");
                button.Visibility = Visibility.Visible;
                art.Mirror(left);
                foreach (int size in new[] { 60, 100, 160 })
                foreach (int bubble in new[] { 60, 160 })
                {
                    art.Resize(size, bubble);
                    art.ShowText("哈基米", false);
                    art.Measure(new Size(art.Width, art.Height));
                    art.Arrange(new Rect(0, 0, art.Width, art.Height));
                    art.UpdateLayout();
                    double x = Canvas.GetLeft(button), y = Canvas.GetTop(button);
                    double inset = left ? x : art.Width - x - button.Width;
                    Check(Math.Abs(inset - .03 * art.Cat.Width) < .01 &&
                        Math.Abs(y - Canvas.GetTop(art.Cat) - .09 * art.Cat.Height) < .01,
                        "Menu follows character corner, independent of bubble scale");
                    var center = new Point(x + button.Width / 2, y + button.Height / 2);
                    var target = VisualTreeHelper.HitTest(art, center).VisualHit;
                    Check(button.IsAncestorOf(target) || target == button, "Menu receives its own clicks");
                    Check(!art.Cat.IsAncestorOf(target) && !art.Bubble.IsAncestorOf(target), "Separate input region");
                }
                art.Resize(100, 100);
                art.Dismiss();
                scene.Children.Add(new Border {
                    Width = 220, Height = 216, ClipToBounds = true,
                    Background = Portrait.ColorBrush(left ? "#f7f6fe" : "#19191c"),
                    Child = new Viewbox { Child = art, Width = 308, Height = 308,
                        HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Bottom,
                        Margin = left ? new Thickness(14, -106, -102, 14) : new Thickness(-102, -106, 14, 14) }
                });
            }
            Save(scene, 440, 216, Path.Combine(output, "menu-shortcut.png"));
        }

        private static void BubbleHits(string assets)
        {
            foreach (bool left in new[] { false, true })
            {
                var portrait = new Portrait(assets, left, left ? 1 : 0);
                portrait.Mirror(left);
                portrait.ShowText("哈基米", false);
                var view = new Viewbox { Child = portrait };
                var copy = portrait.Bubble.Children.OfType<StackPanel>().Single();
                Func<string> text = () => ((TextBlock)copy.Children.OfType<Viewbox>().Single().Child).Text;
                foreach (int size in new[] { 246, 308, 376 })
                {
                    view.Measure(new Size(size, size));
                    view.Arrange(new Rect(0, 0, size, size));
                    view.UpdateLayout();
                    Func<int, int, DependencyObject> sourceAt = (x, y) => {
                        double scale = (double)size / Portrait.Edge;
                        var p = new Point((left ? Portrait.Edge - x : x) * scale, y * scale);
                        // The offline view has no presentation source. Test the visible
                        // geometry directly, skipping the pass-through text layer.
                        DependencyObject element = null;
                        VisualTreeHelper.HitTest(view, visual => {
                            var ui = visual as UIElement;
                            return ui != null && (!ui.IsHitTestVisible || ui.Visibility != Visibility.Visible)
                                ? HitTestFilterBehavior.ContinueSkipSelfAndChildren : HitTestFilterBehavior.Continue;
                        }, result => {
                            element = result.VisualHit;
                            return HitTestResultBehavior.Stop;
                        }, new PointHitTestParameters(p));
                        return element;
                    };
                    Func<int, int, bool> hit = (x, y) => {
                        var element = sourceAt(x, y);
                        return element != null && (element == portrait.Bubble || portrait.Bubble.IsAncestorOf(element));
                    };
                    Check(hit(384, 250) && hit(126, 81), "Bubble body and ear are clickable");
                    Check(hit(264, 525) && hit(356, 602), "Star and pearl are clickable");
                    Check(!hit(384, 15) && !hit(310, 566) && !hit(620, 480), "Empty space stays clear");
                    Check(!portrait.TryCatchStar(sourceAt(384, 250)) && !portrait.TryCatchStar(sourceAt(126, 81))
                        && !portrait.TryCatchStar(sourceAt(356, 602)) && text() == "哈基米",
                        "Body, ear and pearl keep the ordinary quote action");
                    var star = sourceAt(264, 525);
                    Check(portrait.TryCatchStar(star) && text().Contains("找到") &&
                        portrait.TryCatchStar(sourceAt(244, 524)) && text().Contains("不扣额度") &&
                        portrait.TryCatchStar(sourceAt(264, 503)) && text().Contains("头像"),
                        "Star center and arms cycle the three hints, even with animations disabled");
                    var flights = portrait.Children.OfType<StarFlight>().ToList();
                    Check(flights.Count == (SystemParameters.ClientAreaAnimation ? 1 : 0) &&
                        flights.All(f => !f.IsHitTestVisible), "Rapid catches keep at most one click-through flight");
                    portrait.Dismiss();
                    Check(!portrait.TryCatchStar(star) && !portrait.Children.OfType<StarFlight>().Any(),
                        "Closing the bubble cancels the flight and rejects stale hits");
                    portrait.ShowText("哈基米", false);
                }
                var mark = ((Canvas)portrait.Bubble.Children[0]).Children[1] as System.Windows.Shapes.Path;
                portrait.AwardStar(StarRound.MaxScore - 1);
                Check(mark != null && mark.Fill != StarArt.Gold, "Only a perfect score unlocks the gold star");
                portrait.AwardStar(StarRound.MaxScore);
                Check(mark.Fill == StarArt.Gold && portrait.TryCatchStar(mark) && text().Contains("金星"),
                    "The perfect score changes the actual bubble and unlocks its line");
                portrait.Dismiss();
            }
        }

        private static void Scales(string assets, string output)
        {
            var scene = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var pair in new[] { new[] { 60, 160 }, new[] { 100, 100 }, new[] { 160, 60 } })
            {
                var art = new Portrait(assets, pair[0] == 100);
                art.Resize(pair[0], pair[1]);
                art.ShowReminder(pair[0] == 60 ? "「需求整理」会话向你提问了一个问题" : "Antigravity 有新的回答", false);
                Check(Math.Abs(art.Cat.Width - 610 * pair[0] / 100.0) < .01, "Portrait scale");
                foreach (bool left in new[] { true, false })
                {
                    art.Mirror(left);
                    art.Measure(new Size(art.Width, art.Height));
                    art.Arrange(new Rect(0, 0, art.Width, art.Height));
                    var body = art.Bubble.TransformToAncestor(art).TransformBounds(
                        new Rect(left ? Portrait.Edge - 749 : 19, 15, 730, 439));
                    Check(Math.Abs(body.Width - 730 * pair[1] / 100.0) < .01 && body.Left >= 0 &&
                        body.Right <= art.Width && body.Bottom <= art.Height, "Bubble scale and bounds");
                    Check(Canvas.GetLeft(art.Cat) >= 0 && Canvas.GetLeft(art.Cat) + art.Cat.Width <= art.Width + .01 &&
                        Math.Abs(Canvas.GetTop(art.Cat) + art.Cat.Height - art.Height) < .01, "Portrait anchor");
                }
                art.Mirror(pair[0] == 60);
                scene.Children.Add(new Border { Background = Portrait.ColorBrush(art.Dark ? "#161824" : "#edf3ff"),
                    Width = 410, Height = 430, Child = new Viewbox { Width = art.Width * 308 / Portrait.Edge,
                        Height = art.Height * 308 / Portrait.Edge, VerticalAlignment = VerticalAlignment.Bottom, Child = art } });
            }
            Save(scene, 1230, 430, Path.Combine(output, "scale.png"));
        }

        private static void Save(FrameworkElement panel, int w, int h, string path)
        {
            panel.Measure(new Size(w, h));
            panel.Arrange(new Rect(0, 0, w, h));
            panel.UpdateLayout();
            var bitmap = new RenderTargetBitmap(w * 2, h * 2, 192, 192, PixelFormats.Pbgra32);
            bitmap.Render(panel);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var file = File.Create(path)) encoder.Save(file);
        }

        private static void Render(string assets, string data)
        {
            var example = new Quota();
            example.Limits.Add(new Limit { Name = "本周", Fraction = 0.786,
                Reset = new DateTimeOffset(new DateTime(2099, 5, 18, 20, 0, 0, DateTimeKind.Local)) });
            var dual = new Quota();
            dual.Limits.Add(new Limit { Name = "5 小时", Fraction = 0.92,
                Reset = new DateTimeOffset(new DateTime(2099, 5, 16, 14, 30, 0, DateTimeKind.Local)) });
            dual.Limits.Add(example.Limits[0]);
            var scene = new StackPanel { Orientation = Orientation.Horizontal };
            for (int i = 0; i < 2; i++)
            {
                var portrait = new Portrait(assets, i == 1, i);
                portrait.Mirror(i == 1);
                if (i == 0) portrait.ShowQuota(example, false);
                else portrait.ShowText("Token可以省，\n夸夸不能省！", false);
                scene.Children.Add(new Border { Background = Portrait.ColorBrush(i == 0 ? "#edf3ff" : "#171d2c"),
                    Width = 340, Height = 325, Child = new Viewbox { Width = 308, Height = 308,
                        VerticalAlignment = VerticalAlignment.Bottom, Child = portrait } });
            }
            Save(scene, 680, 325, Path.Combine(data, "preview.png"));

            var test = new StackPanel { Orientation = Orientation.Horizontal };
            for (int i = 0; i < 3; i++)
            {
                var portrait = new Portrait(assets, i == 0);
                if (i == 0) portrait.ShowQuota(dual, false);
                if (i == 1) portrait.ShowText("我是不可能同时\n成为你的猫娘,女儿,\n妈妈,恋人的...", false);
                if (i == 2) portrait.ShowQuota(new Quota { Error = "请先运行 agy login" }, false);
                test.Children.Add(new Border { Width = 308, Height = 308,
                    Child = new Viewbox { Child = portrait }, Background = Portrait.ColorBrush(i == 0 ? "#151927" : "#fafafa") });
            }
            Save(test, 924, 308, Path.Combine(data, "layouts.png"));
            var pending = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (Quota quota in new[] { example, dual })
            {
                bool dark = quota == dual;
                var portrait = new Portrait(assets, dark);
                portrait.ShowQuota(quota, false, true);
                pending.Children.Add(new Border { Width = 308, Height = 308,
                    Child = new Viewbox { Child = portrait }, Background = Portrait.ColorBrush(dark ? "#151927" : "#fafafa") });
            }
            Save(pending, 616, 308, Path.Combine(data, "updating.png"));
            Check(File.Exists(Path.Combine(data, "updating.png")), "Pending quota cards");
            Check(File.Exists(Path.Combine(data, "preview.png")), "WPF rendered preview");
        }

        [STAThread]
        public static int Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "usage" && args[1] == "--json") return ProbeCli();
            try
            {
                string assets = Path.Combine(args[0], "assets"), output = args[1];
                Directory.CreateDirectory(output);
                // A developer can launch the suite inside an App task.
                Environment.SetEnvironmentVariable(AppAddress, null);
                Environment.SetEnvironmentVariable(AppSession, null);
                Environment.SetEnvironmentVariable("ANTIGRAVITY_EXECUTABLE_DATA_DIR", null);
                foreach (var name in ProxyNames) Environment.SetEnvironmentVariable(name, null);
                ProxyPolicy();
                Parser(output);
                DesktopParser();
                DesktopRequests(output);
                CancelDesktopRead(output);
                QuotaPreview();
                QuotaErrors();
                QueuedRefresh();
                QuotaResetBoundary();
                HostIdentity();
                Notifications(output);
                ClearCache();
                UpdateTests(assets, output);
                State(assets, output);
                PersonalData(assets, output);
                Relocation(assets, output);
                Skins(assets, output);
                MenuShortcut(assets, output);
                BubbleHits(assets);
                StarBoardControls(assets);
                Scales(assets, output);
                Render(assets, output);
                Console.WriteLine("PASS: " + passed + " checks, six WPF previews.");
                return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e.ToString());
                return 1;
            }
        }
    }
}
