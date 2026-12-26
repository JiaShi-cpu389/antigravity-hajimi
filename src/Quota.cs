using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Hajimi
{
    public sealed class Limit
    {
        public string Name;
        public double? Fraction;
        public long? Count;
        public DateTimeOffset? Reset;

        public string Remaining
        {
            get
            {
                if (Count.HasValue) return Count.Value.ToString(CultureInfo.InvariantCulture) + " 次";
                double pct = Fraction.Value * 100;
                if (pct > 0 && pct < 0.1) return "<0.1%";
                if (pct < 100 && pct > 99.9) return ">99.9%";
                return pct.ToString("0.#", CultureInfo.InvariantCulture) + "%";
            }
        }

        public string ResetLabel
        {
            get
            {
                if (!Reset.HasValue) return "";
                DateTime time = Reset.Value.LocalDateTime;
                string format = time.Date == DateTime.Today ? "今天 HH:mm" : "M月d日 HH:mm";
                return time.ToString(format, CultureInfo.InvariantCulture) + " 重置";
            }
        }
    }

    // Accessed only on the UI thread. The token source also identifies the
    // active read, so a cancelled read cannot replace a newer result.
    internal sealed class QuotaCache
    {
        private CancellationTokenSource pending;
        private Quota preview;
        private bool lastRefresh;
        internal Quota Value { get; private set; }
        internal long RetryAt { get; private set; }
        internal bool InFlight { get { return pending != null; } }
        internal bool RefreshQueued { get; private set; }

        // Several refresh clicks during one ordinary read need just one forced
        // follow-up. A read that was already forced satisfies all those clicks.
        internal bool Merge(bool force)
        {
            if (!InFlight) return false;
            RefreshQueued |= force;
            return true;
        }

        internal void CancelQueuedRefresh() { RefreshQueued = false; }

        internal bool FinalCardReset(DateTimeOffset now)
        {
            return !InFlight && Value != null && Value.ResetPassed(now);
        }

        internal CancellationTokenSource Start()
        {
            if (InFlight) throw new InvalidOperationException("额度查询已在进行中。");
            RefreshQueued = false;
            preview = null;
            return pending = new CancellationTokenSource();
        }

        internal bool Preview(CancellationTokenSource request, Quota result)
        {
            if (pending == null || pending != request || result == null || result.Error != null) return false;
            preview = result;
            return true;
        }

        // Never present an earlier window as the result of a new query.
        internal Quota WhileReading(DateTimeOffset now)
        {
            Quota result = preview ?? Value;
            if (!InFlight || result == null || result.Error != null || now < result.Observed ||
                now - result.Observed >= TimeSpan.FromMinutes(5) || result.ResetPassed(now)) return null;
            return result;
        }

        internal bool Reuse(bool refresh, long elapsed, DateTimeOffset now)
        {
            if (Value == null || elapsed >= RetryAt || (refresh && RefreshQueued)) return false;
            if (Value.Error != null) return true;
            return (!refresh || lastRefresh) && !Value.Expired(now);
        }

        internal bool Finish(CancellationTokenSource request, Quota result, long now, bool refresh = false)
        {
            if (pending == null || pending != request) return false;
            pending = null;
            preview = null;
            // A reset can also occur while the UI dispatch queue is busy.
            Value = result.AtCompletion(DateTimeOffset.UtcNow);
            lastRefresh = refresh;
            if (refresh) RefreshQueued = false;
            RetryAt = now + (Value.Error == null ? 1500 : 5000);
            return true;
        }

        internal void Clear()
        {
            var old = pending;
            pending = null;
            preview = null;
            Value = null;
            RefreshQueued = false;
            lastRefresh = false;
            RetryAt = 0;
            if (old != null) old.Cancel();
        }
    }

    public sealed class Quota
    {
        public readonly List<Limit> Limits = new List<Limit>();
        public string Error;
        public DateTimeOffset Observed = DateTimeOffset.UtcNow;
        internal bool FromDesktop { get; private set; }
        private enum CliIssue { Unknown, Login, Upgrade }
        private CliIssue cliIssue;

        public bool Expired(DateTimeOffset now)
        {
            return now < Observed || now - Observed >= TimeSpan.FromMinutes(1) || ResetPassed(now);
        }

        internal bool ResetPassed(DateTimeOffset now)
        {
            return Limits.Exists(limit => limit.Reset.HasValue && limit.Reset.Value <= now);
        }

        internal Quota AtCompletion(DateTimeOffset now)
        {
            return Error == null && ResetPassed(now) ? Failed("额度已重置，请稍后重试") : this;
        }

        public string Summary()
        {
            if (Error != null) return Error;
            var lines = new List<string>();
            foreach (Limit item in Limits)
                lines.Add(item.Name + "剩余 " + item.Remaining +
                    (item.Reset.HasValue ? "，" + item.ResetLabel : ""));
            return string.Join(Environment.NewLine, lines);
        }

        private static Quota Failed(string error)
        {
            return new Quota { Error = error };
        }

        // Both sources describe the same model groups. The App wraps them in
        // response.groups, while the CLI uses command.data.groups.
        private class UsageResponse
        {
            public string status { get; set; }
            public Command command { get; set; }
            public GroupList response { get; set; }
            public object error { get; set; }
        }

        private class Command
        {
            public string name { get; set; }
            public GroupList data { get; set; }
        }

        private class GroupList
        {
            public Group[] groups { get; set; }
        }

        private class Group
        {
            public string name { get; set; }
            public string displayName { get; set; }
            public Bucket[] buckets { get; set; }
        }

        private class Bucket
        {
            public string id { get; set; }
            public string bucketId { get; set; }
            public string window { get; set; }
            public bool disabled { get; set; }
            public object remaining_fraction { get; set; }
            public object remaining_count { get; set; }
            public string reset_time { get; set; }
            public object remainingFraction { get; set; }
            public object remainingCount { get; set; }
            public object remainingAmount { get; set; }
            public string resetTime { get; set; }
        }

        private static double? Number(object value)
        {
            if (value is int || value is long || value is decimal || value is double)
                return Convert.ToDouble(value, CultureInfo.InvariantCulture);
            return null;
        }

        private static Limit ReadLimit(Bucket bucket, string id, bool desktop)
        {
            if (bucket.disabled) return null;
            id = id.ToLowerInvariant();
            string window = (bucket.window ?? "").ToLowerInvariant();
            string label;
            if (id == "gemini-5h" || window == "5h" || window == "five_hour" || window == "five_hours")
                label = "5 小时";
            else if (id == "gemini-weekly" || window == "weekly")
                label = "本周";
            else if (window == "daily") label = "今日";
            else if (window == "monthly") label = "本月";
            else return null;

            var limit = new Limit { Name = label };
            double? fraction = Number(desktop ? bucket.remainingFraction : bucket.remaining_fraction);
            object amount = desktop ? (bucket.remainingCount ?? bucket.remainingAmount) : bucket.remaining_count;
            double? count = Number(amount);
            long count64;
            if (desktop && amount is string && long.TryParse((string)amount, NumberStyles.None,
                CultureInfo.InvariantCulture, out count64)) count = count64;
            if (fraction >= 0 && fraction <= 1) limit.Fraction = fraction;
            else if (count >= 0 && count <= 9007199254740991 && count == Math.Truncate(count.Value))
                limit.Count = (long)count.Value;
            else return null;

            DateTimeOffset reset;
            if (DateTimeOffset.TryParse(desktop ? bucket.resetTime : bucket.reset_time, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out reset) && reset.Year >= 2000)
                limit.Reset = reset;
            return limit;
        }

        public static Quota Parse(string json)
        {
            return ParseResponse(json, false);
        }

        internal static Quota ParseDesktop(string json)
        {
            return ParseResponse(json, true);
        }

        private static Quota ParseResponse(string json, bool desktop)
        {
            const string invalid = "暂时无法读取额度";
            UsageResponse response;
            try { response = new JavaScriptSerializer().Deserialize<UsageResponse>(json); }
            catch (ArgumentException) { return Failed(invalid); }
            catch (InvalidOperationException) { return Failed(invalid); }
            catch (FormatException) { return Failed(invalid); }
            if (response == null) return Failed(invalid);
            if (!desktop)
            {
                if (response.command == null || response.command.name != "usage") return Failed(invalid);
                if (response.status != "SUCCESS")
                {
                    // Only classify an explicit usage failure. Never search arbitrary
                    // JSON fields, or retain a diagnostic from the user's account.
                    var failure = Failed(invalid);
                    var error = response.error as IDictionary<string, object>;
                    object message;
                    if (response.status == "FAILURE" && error != null && error.TryGetValue("message", out message))
                        failure.cliIssue = Classify(message as string);
                    return failure;
                }
            }
            GroupList data = desktop ? response.response : response.command.data;
            if (data == null || data.groups == null) return Failed(invalid);

            var output = new Quota { FromDesktop = desktop };
            foreach (Group group in data.groups)
            {
                if (group == null || group.buckets == null) continue;
                string name = desktop ? group.displayName : group.name;
                bool geminiGroup = string.Equals(name, "Gemini Models", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(name, "Gemini", StringComparison.OrdinalIgnoreCase);
                foreach (Bucket bucket in group.buckets)
                {
                    if (bucket == null) continue;
                    string id = (desktop ? bucket.bucketId : bucket.id) ?? "";
                    if (!geminiGroup && !id.StartsWith("gemini-", StringComparison.OrdinalIgnoreCase)) continue;
                    Limit next = ReadLimit(bucket, id, desktop);
                    if (next == null || output.Limits.Exists(row => row.Name == next.Name)) continue;
                    if (next.Name == "5 小时") output.Limits.Insert(0, next);
                    else output.Limits.Add(next);
                }
            }
            return output.Limits.Count == 0 ? Failed("暂无 Gemini 额度数据") : output;
        }

        public static Quota Query(string executable, string directory, CancellationToken cancellation)
        {
            return Query(executable, directory, cancellation, null, false);
        }

        // The CLI can print a complete success response well before it exits.
        // Only a validated response may be previewed. The exit code and final
        // output still decide what enters the cache.
        internal static Quota ReadUsage(TextReader reader, Action<Quota> preview,
            Func<DateTimeOffset> utcNow = null)
        {
            const int maxChars = 1024 * 1024;
            var buffer = new char[4096];
            var json = new StringBuilder();
            Quota parsed = null;
            bool oversized = false;
            int count;
            while ((count = reader.Read(buffer, 0, buffer.Length)) > 0)
            {
                // Keep draining the pipe so the CLI can finish writing and exit.
                if (oversized) continue;
                if (json.Length + count > maxChars) { oversized = true; continue; }
                json.Append(buffer, 0, count);
                int end = count - 1;
                while (end >= 0 && char.IsWhiteSpace(buffer[end])) end--;
                if (end < 0) continue;
                parsed = null;
                if (preview == null || buffer[end] != '}') continue;
                parsed = Parse(json.ToString());
                if (parsed.Error != null || parsed.ResetPassed(utcNow == null ? DateTimeOffset.UtcNow : utcNow())) continue;
                preview(parsed);
                preview = null;
            }
            return oversized ? Failed("额度数据过大") : parsed ?? Parse(json.ToString());
        }

        internal static string ReadDiagnostics(TextReader reader)
        {
            // Retain a bounded diagnostic prefix, never an entire CLI log.
            const int maxChars = 64 * 1024;
            var buffer = new char[4096];
            var text = new StringBuilder();
            int count;
            while ((count = reader.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (text.Length < maxChars) text.Append(buffer, 0, Math.Min(count, maxChars - text.Length));
            }
            return text.ToString();
        }

        internal static Quota Query(string executable, string directory, CancellationToken cancellation,
            Action<Quota> preview, bool refresh, Quota previous = null)
        {
            if (cancellation.IsCancellationRequested) return Failed("已取消查询");
            try
            {
                // Usage from a separate script and the desktop UI share this
                // budget. A busy installation must not spawn a second CLI.
                using (var gate = new Mutex(false, Desktop.Channel(directory, "Usage")))
                {
                    // A just-cancelled read can still be releasing its handles.
                    try { if (!gate.WaitOne(200)) return Failed("正在查额度，请稍后再试"); }
                    catch (AbandonedMutexException) { /* This thread now owns the mutex. */ }
                    try
                    {
                        if (cancellation.IsCancellationRequested) return Failed("已取消查询");
                        var local = DesktopQuota.TryRead(refresh, cancellation);
                        if (cancellation.IsCancellationRequested) return Failed("已取消查询");
                        if (local != null) return local;
                        // Always give the App a chance to recover, even during
                        // the minute in which we can reuse a previous CLI read.
                        if (!refresh && previous != null && !previous.FromDesktop &&
                            previous.Error == null && !previous.Expired(DateTimeOffset.UtcNow)) return previous;
                        if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
                            return Failed("暂时读不到额度\n请重开反重力后重试");
                        return RunQuery(executable, directory, cancellation, preview);
                    }
                    finally { gate.ReleaseMutex(); }
                }
            }
            catch (OperationCanceledException) { return Failed("已取消查询"); }
            catch (Exception) { return Failed("暂时无法读取额度"); }
        }

        private static CliIssue Classify(string message)
        {
            if (string.IsNullOrEmpty(message)) return CliIssue.Unknown;
            if (message.IndexOf("sign in", StringComparison.OrdinalIgnoreCase) >= 0 ||
                message.IndexOf("login", StringComparison.OrdinalIgnoreCase) >= 0 ||
                message.IndexOf("not authenticated", StringComparison.OrdinalIgnoreCase) >= 0)
                return CliIssue.Login;
            if (message.IndexOf("unknown command", StringComparison.OrdinalIgnoreCase) >= 0)
                return CliIssue.Upgrade;
            return CliIssue.Unknown;
        }

        internal static Quota ResolveCli(int exitCode, Quota parsed, string stderr, DateTimeOffset now)
        {
            // A valid preview may have crossed a reset while the CLI was exiting.
            if (exitCode == 0 && parsed.Error == null)
                return parsed.AtCompletion(now);

            CliIssue issue = exitCode == 0 ? CliIssue.Unknown : Classify(stderr);
            if (issue == CliIssue.Unknown) issue = parsed.cliIssue;
            if (issue == CliIssue.Login) return Failed("请先运行 agy login");
            if (issue == CliIssue.Upgrade) return Failed("请升级 Antigravity CLI");
            return exitCode == 0 ? parsed : Failed("查询失败，请稍后重试");
        }

        private static Quota RunQuery(string executable, string directory, CancellationToken cancellation, Action<Quota> preview)
        {
            using (var process = QuietCli.Start(executable, directory))
            using (cancellation.Register(process.Stop))
            {
                // Drain both pipes concurrently. On .NET Framework, successive
                // ReadAsync calls on anonymous pipes can race in Stream.EndRead.
                var text = Task.Run(() => ReadUsage(process.StandardOutput, preview));
                var errors = Task.Run(() => ReadDiagnostics(process.StandardError));
                if (!process.WaitForExit(20000))
                {
                    process.Stop();
                    return Failed("查询超时，请稍后重试");
                }
                if (cancellation.IsCancellationRequested) return Failed("已取消查询");
                if (!Task.WaitAll(new Task[] { text, errors }, 1500))
                    return Failed("额度服务没有响应");
                return ResolveCli(process.ExitCode, text.Result, errors.Result, DateTimeOffset.UtcNow);
            }
        }
    }
}
