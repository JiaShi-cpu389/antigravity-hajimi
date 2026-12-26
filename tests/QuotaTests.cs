using System.Net;

namespace Hajimi;

// No installed App, credentials, network or external CLI required.
internal static class QuotaTests
{
    private const string Desktop = """
        {"response":{"groups":[{"displayName":"Gemini","buckets":[
            {"bucketId":"gemini-weekly","remainingFraction":0.625,"resetTime":"2099-02-18T02:11:00Z"},
            {"bucketId":"gemini-5h","remainingCount":"7"},
            {"bucketId":"gemini-5h","remainingFraction":0.9},
            {"window":"daily","remainingFraction":1,"disabled":true}
        ]}]}}
        """;
    private const string Cli = """
        {"status":"SUCCESS","command":{"name":"usage","data":{"groups":[
            {"name":"Other","buckets":[{"window":"daily","remaining_fraction":0.5}]},
            {"name":"Gemini Models","buckets":[{"id":"gemini-weekly","remaining_fraction":0.9999}]}
        ]}}}
        """;

    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    internal static async Task Run()
    {
        var desktop = Quota.ParseDesktop(Desktop);
        Check(desktop.FromDesktop && desktop.Limits.Count == 2 && desktop.Limits[0].Name == "5 小时" &&
            desktop.Limits[0].Remaining == "7 次" && desktop.Limits[1].Remaining == "62.5%" &&
            desktop.Limits[1].Reset.Value.Minute == 11, "Dual limits, desktop counts and duplicate windows");
        var cli = Quota.Parse(Cli);
        Check(cli.Limits.Count == 1 && cli.Limits[0].Remaining == ">99.9%" &&
            cli.Limits[0].Name == "本周", "Weekly only; ignore other models");
        Check(Quota.Parse(Cli.Replace("0.9999", "-1")).Error != null &&
            Quota.Parse(Cli.Replace("0.9999", "0.0001")).Limits[0].Remaining == "<0.1%", "Boundary percentages");
        var now = DateTimeOffset.UtcNow;
        desktop.Limits[0].Reset = now;
        Check(!desktop.ResetPassed(now.AddTicks(-1)) && desktop.AtCompletion(now).Limits.Count == 0,
            "Reset invalidates entire card at the boundary");
        Check(!cli.Expired(cli.Observed.AddSeconds(59)) && cli.Expired(cli.Observed.AddSeconds(60)),
            "Cached CLI reading expires after one minute");
        const string login = """{"status":"FAILURE","command":{"name":"usage"},"error":{"message":"not authenticated"}}""";
        Check(Quota.ResolveCli(0, Quota.Parse(login), "", now).Error == "请先运行 agy login" &&
            Quota.ResolveCli(1, cli, "unknown command", now).Error == "请升级 Antigravity CLI",
            "CLI authentication and version diagnostics");
        Check(Quota.ResolveCli(0, Quota.Parse("{"), "login", now).Error == "暂时无法读取额度" &&
            Quota.Parse("private-detail").Summary() == "暂时无法读取额度", "Treat invalid output as opaque");
        await CheckHttp();
        await CheckCli();
        await CheckCache();
    }

    private sealed class Reply : HttpMessageHandler
    {
        internal int Calls;
        internal HttpStatusCode Status = HttpStatusCode.OK;
        internal string Body = Desktop;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            Check(request.Method == HttpMethod.Post && request.RequestUri.IsLoopback &&
                request.Headers.GetValues("x-codeium-csrf-token").Single() == "sample" &&
                request.Headers.GetValues("Connect-Protocol-Version").Single() == "1", "Local App request");
            string body = await request.Content.ReadAsStringAsync(token);
            Check(body == "{\"forceRefresh\":true}", "Manual refresh payload");
            return new HttpResponseMessage(Status) { Content = new StringContent(Body) };
        }
    }

    private static async Task CheckHttp()
    {
        string loop = IPAddress.Loopback.ToString();
        string host = "http://" + loop + ":5678";
        Check(DesktopQuota.Endpoint(host).IsLoopback &&
            DesktopQuota.Endpoint("[" + IPAddress.IPv6Loopback + "]:5678").IsLoopback &&
            DesktopQuota.Endpoint("localhost:5678").Host == loop, "Only numeric loopback is called");
        foreach (string bad in new[] { "example.invalid:123", host + "/other", host + "?test",
            "https://" + loop + ":5678", loop + ":0", loop + ":65536", "user@" + host, host + "\nheader: 8" })
            Check(DesktopQuota.Endpoint(bad) == null, "Reject unexpected service address");
        var server = new Reply();
        using var http = DesktopQuota.CreateClient(server);
        Task<Quota> Send(string session = "sample") => DesktopQuota.TryReadAsync(http, host, session, true, default);
        Check(await Send("bad\nvalue") == null && server.Calls == 0, "Reject malformed session locally");
        Check((await Send()).FromDesktop, "Accept valid desktop result");
        server.Status = HttpStatusCode.Redirect;
        Check(await Send() == null, "Reject redirect");
        server.Status = HttpStatusCode.OK;
        server.Body = Desktop.Replace("2099-", "2001-");
        Check(await Send() == null, "Reject stale desktop result");
        server.Body = Desktop + new string(' ', 256 * 1024);
        Check(await Send() == null, "Cap desktop response");
    }

    private static async Task CheckCli()
    {
        var info = QuotaService.CliStart("agy");
        Check(!info.UseShellExecute && info.RedirectStandardInput && info.ArgumentList.SequenceEqual(new[] { "usage", "--json" }) &&
            info.Environment["AGY_CLI_DISABLE_AUTO_UPDATE"] == "true" &&
            !info.Environment.ContainsKey("ANTIGRAVITY_CSRF_TOKEN") && !info.Environment.ContainsKey("ANTIGRAVITY_LS_ADDRESS"),
            "Fixed CLI arguments without the desktop session");
        foreach (bool prefix in new[] { false, true })
        {
            using var reader = new StringReader(new string('x', 1024 * 1024 + 1));
            string text = await QuotaService.DrainAsync(reader, 65536, prefix, default);
            Check(reader.Peek() == -1 && (prefix ? text.Length == 65536 : text == null), "Bound and drain both streams");
        }
    }

    private sealed class Clock : TimeProvider
    {
        internal DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static async Task CheckCache()
    {
        var clock = new Clock();
        int fallback = 0;
        bool offline = true;
        var reads = new List<bool>();
        var service = new QuotaService((force, token) =>
        {
            reads.Add(force);
            return Task.FromResult(offline ? null : Quota.ParseDesktop(Desktop));
        }, token => { fallback++; return Task.FromResult(Quota.Parse(Cli)); }, clock);
        var result = await service.QueryAsync(false, default);
        clock.Now = result.Observed.AddSeconds(1);
        Check(result == await service.QueryAsync(false, default) && reads.Count == 1, "Rapid clicks coalesce");
        clock.Now = result.Observed.AddSeconds(3);
        Check(result == await service.QueryAsync(false, default) && reads.Count == 2 && fallback == 1,
            "Retry desktop before reusing CLI");
        offline = false;
        Check((await service.QueryAsync(true, default)).FromDesktop && reads.Last() && fallback == 1,
            "Force refresh bypasses ordinary read and prefers the desktop");
        service.Clear();
        await service.QueryAsync(false, default);
        Check(reads.Count == 4, "Cache can be cleared");

        var delayed = new TaskCompletionSource<Quota>(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocked = new QuotaService((force, token) => delayed.Task.WaitAsync(token), null, clock);
        var pending = blocked.QueryAsync(false, default);
        var queued = blocked.QueryAsync(true, default);
        blocked.Clear();
        try { await Task.WhenAll(pending, queued); }
        catch (OperationCanceledException) { }
        Check(pending.IsCanceled && queued.IsCanceled, "Clear cancels in-flight and queued reads");
        delayed.SetResult(null);
        Check((await blocked.QueryAsync(false, default)).Error != null, "Desktop-only mode needs no CLI");
    }
}
