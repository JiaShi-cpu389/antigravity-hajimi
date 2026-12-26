using System.Globalization;
using System.Text.Json;

namespace Hajimi;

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
            if (!Fraction.HasValue) return "—";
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

public sealed class Quota
{
    public readonly List<Limit> Limits = new();
    public string Error;
    public DateTimeOffset Observed = DateTimeOffset.UtcNow;
    internal bool FromDesktop { get; private set; }
    private enum CliIssue { Unknown, Login, Upgrade }
    private CliIssue cliIssue;

    public bool Expired(DateTimeOffset now) =>
        now < Observed || now - Observed >= TimeSpan.FromMinutes(1) || ResetPassed(now);

    internal bool ResetPassed(DateTimeOffset now) => Limits.Exists(limit => limit.Reset <= now);

    internal Quota AtCompletion(DateTimeOffset now) =>
        Error == null && ResetPassed(now) ? Failed("额度已重置，请稍后重试") : this;

    public string Summary() => Error ?? string.Join(Environment.NewLine,
        Limits.Select(item => item.Name + "剩余 " + item.Remaining +
            (item.Reset.HasValue ? "，" + item.ResetLabel : "")));

    internal static Quota Failed(string error) => new() { Error = error };

    private static JsonElement Field(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) ? value : default;

    private static string Text(JsonElement item, string name)
    {
        var value = Field(item, name);
        return value.ValueKind == JsonValueKind.String ? value.GetString() : "";
    }

    private static Limit ReadLimit(JsonElement bucket, string id, bool desktop)
    {
        if (Field(bucket, "disabled").ValueKind == JsonValueKind.True) return null;
        string window = Text(bucket, "window").ToLowerInvariant();
        string label;
        if (id == "gemini-5h" || window is "5h" or "five_hour" or "five_hours") label = "5 小时";
        else if (id == "gemini-weekly" || window == "weekly") label = "本周";
        else if (window == "daily") label = "今日";
        else if (window == "monthly") label = "本月";
        else return null;

        var limit = new Limit { Name = label };
        var fraction = Field(bucket, desktop ? "remainingFraction" : "remaining_fraction");
        var count = Field(bucket, desktop ? "remainingCount" : "remaining_count");
        if (desktop && count.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            count = Field(bucket, "remainingAmount");

        if (fraction.ValueKind == JsonValueKind.Number && fraction.TryGetDouble(out double pct)
            && pct is >= 0 and <= 1)
            limit.Fraction = pct;
        else if (count.ValueKind == JsonValueKind.Number && count.TryGetDecimal(out decimal number)
            && number is >= 0 and <= 9007199254740991 && decimal.Truncate(number) == number)
            limit.Count = (long)number;
        else if (desktop && count.ValueKind == JsonValueKind.String &&
            long.TryParse(count.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out long value)
            && value <= 9007199254740991)
            limit.Count = value;
        else return null;

        if (DateTimeOffset.TryParse(Text(bucket, desktop ? "resetTime" : "reset_time"), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var reset) && reset.Year >= 2000) limit.Reset = reset;
        return limit;
    }

    public static Quota Parse(string json) => ParseResponse(json, false);
    internal static Quota ParseDesktop(string json) => ParseResponse(json, true);

    // Return only normalized quota fields. Neither the source JSON nor the
    // account or error details are stored, logged or shown in a bubble.
    private static Quota ParseResponse(string json, bool desktop)
    {
        const string invalid = "暂时无法读取额度";
        if (string.IsNullOrWhiteSpace(json)) return Failed(invalid);
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var command = Field(root, "command");
            if (!desktop)
            {
                if (Text(command, "name") != "usage") return Failed(invalid);
                var status = Text(root, "status");
                if (status != "SUCCESS")
                {
                    var failure = Failed(invalid);
                    if (status == "FAILURE") failure.cliIssue = Classify(Text(Field(root, "error"), "message"));
                    return failure;
                }
            }
            var groups = Field(desktop ? Field(root, "response") : Field(command, "data"), "groups");
            if (groups.ValueKind != JsonValueKind.Array) return Failed(invalid);
            var output = new Quota { FromDesktop = desktop };
            foreach (var group in groups.EnumerateArray())
            {
                var buckets = Field(group, "buckets");
                if (buckets.ValueKind != JsonValueKind.Array) continue;
                string name = Text(group, desktop ? "displayName" : "name").ToLowerInvariant();
                foreach (var bucket in buckets.EnumerateArray())
                {
                    string id = Text(bucket, desktop ? "bucketId" : "id").ToLowerInvariant();
                    if (name is not ("gemini models" or "gemini") && !id.StartsWith("gemini-", StringComparison.Ordinal))
                        continue;
                    var next = ReadLimit(bucket, id, desktop);
                    if (next == null || output.Limits.Exists(row => row.Name == next.Name)) continue;
                    if (next.Name == "5 小时") output.Limits.Insert(0, next);
                    else output.Limits.Add(next);
                }
            }
            return output.Limits.Count == 0 ? Failed("暂无 Gemini 额度数据") : output;
        }
        catch (JsonException) { return Failed(invalid); }
        catch (InvalidOperationException) { return Failed(invalid); }
    }

    private static CliIssue Classify(string message)
    {
        if (string.IsNullOrEmpty(message)) return CliIssue.Unknown;
        if (message.Contains("unknown command", StringComparison.OrdinalIgnoreCase)) return CliIssue.Upgrade;
        if (message.Contains("sign in", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("login", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("not authenticated", StringComparison.OrdinalIgnoreCase)) return CliIssue.Login;
        return CliIssue.Unknown;
    }

    internal static Quota ResolveCli(int exitCode, Quota parsed, string stderr, DateTimeOffset now)
    {
        if (exitCode == 0 && parsed.Error == null) return parsed.AtCompletion(now);
        var issue = exitCode == 0 ? CliIssue.Unknown : Classify(stderr);
        if (issue == CliIssue.Unknown) issue = parsed.cliIssue;
        if (issue == CliIssue.Login) return Failed("请先运行 agy login");
        if (issue == CliIssue.Upgrade) return Failed("请升级 Antigravity CLI");
        return exitCode == 0 ? parsed : Failed("查询失败，请稍后重试");
    }
}
