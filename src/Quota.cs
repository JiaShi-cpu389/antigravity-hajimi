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
        internal Quota Value { get; private set; }
        internal long RetryAt { get; private set; }
        internal bool InFlight { get { return pending != null; } }

        internal CancellationTokenSource Start()
        {
            if (InFlight) throw new InvalidOperationException("额度查询已在进行中。");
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

        internal bool Finish(CancellationTokenSource request, Quota result, long now)
        {
            if (pending == null || pending != request) return false;
            pending = null;
            preview = null;
            Value = result;
            RetryAt = now + (result.Error == null ? 1500 : 5000);
            return true;
        }

        internal void Clear()
        {
            var old = pending;
            pending = null;
            preview = null;
            Value = null;
            RetryAt = 0;
            if (old != null) old.Cancel();
        }
    }

    public sealed class Quota
    {
        public readonly List<Limit> Limits = new List<Limit>();
        public string Error;
        public DateTimeOffset Observed = DateTimeOffset.UtcNow;

        public bool Expired(DateTimeOffset now)
        {
            return now < Observed || now - Observed >= TimeSpan.FromMinutes(1) || ResetPassed(now);
        }

        internal bool ResetPassed(DateTimeOffset now)
        {
            return Limits.Exists(limit => limit.Reset.HasValue && limit.Reset.Value <= now);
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

        // Use only the quota command's structured response. No credential files,
        // conversation histories or private endpoints are needed.
        private class UsageResponse
        {
            public string status { get; set; }
            public Command command { get; set; }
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
            public Bucket[] buckets { get; set; }
        }

        private class Bucket
        {
            public string id { get; set; }
            public string window { get; set; }
            public bool disabled { get; set; }
            public object remaining_fraction { get; set; }
            public object remaining_count { get; set; }
            public string reset_time { get; set; }
        }

        private static double? Number(object value)
        {
            if (value is int || value is long || value is decimal || value is double)
                return Convert.ToDouble(value, CultureInfo.InvariantCulture);
            return null;
        }

        private static Limit ReadLimit(Bucket bucket)
        {
            if (bucket == null || bucket.disabled) return null;
            string id = (bucket.id ?? "").ToLowerInvariant();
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
            double? fraction = Number(bucket.remaining_fraction);
            double? count = Number(bucket.remaining_count);
            if (fraction >= 0 && fraction <= 1) limit.Fraction = fraction;
            else if (count >= 0 && count <= 9007199254740991 && count == Math.Truncate(count.Value))
                limit.Count = (long)count.Value;
            else return null;

            DateTimeOffset reset;
            if (DateTimeOffset.TryParse(bucket.reset_time, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out reset) && reset.Year >= 2000)
                limit.Reset = reset;
            return limit;
        }

        public static Quota Parse(string json)
        {
            const string invalid = "暂时无法读取额度";
            UsageResponse response;
            try { response = new JavaScriptSerializer().Deserialize<UsageResponse>(json); }
            catch (ArgumentException) { return Failed(invalid); }
            catch (InvalidOperationException) { return Failed(invalid); }
            catch (FormatException) { return Failed(invalid); }
            if (response == null || response.status != "SUCCESS" || response.command == null ||
                response.command.name != "usage" || response.command.data == null ||
                response.command.data.groups == null) return Failed(invalid);

            var output = new Quota();
            foreach (Group group in response.command.data.groups)
            {
                if (group == null || group.buckets == null) continue;
                bool geminiGroup = string.Equals(group.name, "Gemini Models", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(group.name, "Gemini", StringComparison.OrdinalIgnoreCase);
                foreach (Bucket bucket in group.buckets)
                {
                    if (bucket == null) continue;
                    if (!geminiGroup && !(bucket.id ?? "").StartsWith("gemini-", StringComparison.OrdinalIgnoreCase)) continue;
                    Limit next = ReadLimit(bucket);
                    if (next == null || output.Limits.Exists(row => row.Name == next.Name)) continue;
                    if (next.Name == "5 小时") output.Limits.Insert(0, next);
                    else output.Limits.Add(next);
                }
            }
            return output.Limits.Count == 0 ? Failed("暂无 Gemini 额度数据") : output;
        }

        public static Quota Query(string executable, string directory, CancellationToken cancellation)
        {
            return Query(executable, directory, cancellation, null);
        }

        // The CLI can print a complete success response well before it exits.
        // Only a validated response may be previewed. The exit code and final
        // output still decide what enters the cache.
        internal static async Task<Quota> ReadUsage(TextReader reader, Action<Quota> preview)
        {
            const int maxChars = 1024 * 1024;
            var buffer = new char[4096];
            var json = new StringBuilder();
            Quota parsed = null;
            int count;
            while ((count = await reader.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
            {
                if (json.Length + count > maxChars) return Failed("额度数据过大");
                json.Append(buffer, 0, count);
                int end = count - 1;
                while (end >= 0 && char.IsWhiteSpace(buffer[end])) end--;
                if (end < 0) continue;
                parsed = null;
                if (preview == null || buffer[end] != '}') continue;
                parsed = Parse(json.ToString());
                if (parsed.Error != null) continue;
                preview(parsed);
                preview = null;
            }
            return parsed ?? Parse(json.ToString());
        }

        internal static Quota Query(string executable, string directory, CancellationToken cancellation, Action<Quota> preview)
        {
            if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
                return Failed("请安装 Antigravity CLI");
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
                        return RunQuery(executable, directory, cancellation, preview);
                    }
                    finally { gate.ReleaseMutex(); }
                }
            }
            catch (Exception) { return Failed("暂时无法读取额度"); }
        }

        private static Quota RunQuery(string executable, string directory, CancellationToken cancellation, Action<Quota> preview)
        {
            using (var process = QuietCli.Start(executable, directory))
            using (cancellation.Register(process.Stop))
            {
                Task<Quota> text = ReadUsage(process.StandardOutput, preview);
                Task<string> errors = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(20000))
                {
                    process.Stop();
                    return Failed("查询超时，请稍后重试");
                }
                if (cancellation.IsCancellationRequested) return Failed("已取消查询");
                if (!Task.WaitAll(new Task[] { text, errors }, 1500))
                    return Failed("额度服务没有响应");
                if (process.ExitCode == 0) return text.Result;
                string error = errors.Result.ToLowerInvariant();
                if (error.Contains("sign in") || error.Contains("login") || error.Contains("not authenticated"))
                    return Failed("请先运行 agy login");
                if (error.Contains("unknown command")) return Failed("请升级 Antigravity CLI");
                return Failed("查询失败，请稍后重试");
            }
        }
    }
}
