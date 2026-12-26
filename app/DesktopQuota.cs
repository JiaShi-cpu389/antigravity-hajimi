using System.Globalization;
using System.Net;
using System.Text;

namespace Hajimi;

internal static class DesktopQuota
{
    private const string Method = "/exa.language_server_pb.LanguageServerService/RetrieveUserQuotaSummary";
    private static readonly HttpClient Client = CreateClient(new SocketsHttpHandler
    {
        UseProxy = false, AllowAutoRedirect = false, UseCookies = false, ActivityHeadersPropagator = null
    });

    internal static HttpClient CreateClient(HttpMessageHandler handler) => new(handler)
    {
        Timeout = TimeSpan.FromSeconds(5),
        MaxResponseContentBufferSize = 256 * 1024
    };

    // Only accept an authority from the sidecar environment. No DNS queries,
    // redirects, port scanning or credential discovery outside this process.
    internal static Uri Endpoint(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 140) return null;
        var authority = value.Trim();
        if (authority.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) authority = authority[7..];
        int split = authority.LastIndexOf(':');
        if (split < 1) return null;
        var host = authority[..split];
        var portText = authority[(split + 1)..];
        if (portText.Length is < 1 or > 5 || !ushort.TryParse(portText, NumberStyles.None,
            CultureInfo.InvariantCulture, out ushort port) || port == 0) return null;
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) host = IPAddress.Loopback.ToString();
        if (host != IPAddress.Loopback.ToString() && host != "[" + IPAddress.IPv6Loopback + "]") return null;
        return new UriBuilder(Uri.UriSchemeHttp, host, port, Method).Uri;
    }

    internal static Task<Quota> TryReadAsync(bool force, CancellationToken stop) =>
        TryReadAsync(Client, Environment.GetEnvironmentVariable("ANTIGRAVITY_LS_ADDRESS"),
            Environment.GetEnvironmentVariable("ANTIGRAVITY_CSRF_TOKEN"), force, stop);

    internal static async Task<Quota> TryReadAsync(HttpClient client, string address, string session,
        bool force, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        var endpoint = Endpoint(address);
        if (endpoint == null || string.IsNullOrWhiteSpace(session) || session.Length > 1024 ||
            session.Any(c => c <= ' ' || c > '~')) return null;

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Headers.Add("Connect-Protocol-Version", "1");
        request.Headers.Add("x-codeium-csrf-token", session);
        request.Content = new StringContent(force ? "{\"forceRefresh\":true}" : "{\"forceRefresh\":false}",
            Encoding.UTF8, "application/json");
        try
        {
            // Default completion mode buffers the entire response under both
            // the byte limit and the same deadline, including chunked bodies.
            using var response = await client.SendAsync(request, stop).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK) return null;
            var bytes = await response.Content.ReadAsByteArrayAsync(stop).ConfigureAwait(false);
            var quota = Quota.ParseDesktop(new UTF8Encoding(false, true).GetString(bytes));
            return quota.Error == null && !quota.ResetPassed(DateTimeOffset.UtcNow) ? quota : null;
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { return null; }
        catch (HttpRequestException) { return null; }
        catch (IOException) { return null; }
        catch (DecoderFallbackException) { return null; }
    }
}
