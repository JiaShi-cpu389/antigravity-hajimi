using System;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;

namespace Hajimi
{
    // Only the parent App supplies the session for a sidecar. Do not discover
    // services by scanning ports, inspecting processes or opening login files.
    internal static class DesktopQuota
    {
        private const string Method = "/exa.language_server_pb.LanguageServerService/RetrieveUserQuotaSummary";
        private const int MaxBytes = 256 * 1024;
        private const int TimeoutMs = 5000;

        internal static Uri Endpoint(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > 140) return null;
            string authority = value.Trim();
            if (authority.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                authority = authority.Substring(7);
            if (authority.IndexOfAny(new[] { '/', '\\', '@', '#', '?', '%', ' ', '\t', '\r', '\n' }) >= 0) return null;

            int split = authority.LastIndexOf(':');
            if (split < 1) return null;
            string host = authority.Substring(0, split);
            string portText = authority.Substring(split + 1);
            int port;
            if (portText.Length < 1 || portText.Length > 5 ||
                !int.TryParse(portText, System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out port) || port < 1 || port > 65535) return null;
            // Resolve a loopback alias locally. Never send the App session to
            // a host selected by DNS, a redirect, or the system HTTP proxy.
            Uri parsed;
            if (!Uri.TryCreate("http://" + authority, UriKind.Absolute, out parsed) || !parsed.IsLoopback)
                return null;
            if (parsed.HostNameType == UriHostNameType.Dns) host = IPAddress.Loopback.ToString();
            if (host != IPAddress.Loopback.ToString() && host != "[" + IPAddress.IPv6Loopback + "]") return null;
            return new UriBuilder(Uri.UriSchemeHttp, host, port, Method).Uri;
        }

        internal static Quota TryRead(bool refresh, CancellationToken stop)
        {
            try
            {
                string json = Read(refresh, stop);
                if (string.IsNullOrEmpty(json)) return null;
                var value = Quota.ParseDesktop(json);
                if (value.Error != null || value.ResetPassed(DateTimeOffset.UtcNow)) return null;
                return value;
            }
            catch (WebException) { return null; }
            catch (IOException) { return null; }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        private static string Read(bool refresh, CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            var url = Endpoint(Environment.GetEnvironmentVariable("ANTIGRAVITY_LS_ADDRESS"));
            if (url == null) return null;
            string session = Environment.GetEnvironmentVariable("ANTIGRAVITY_CSRF_TOKEN");
            if (string.IsNullOrWhiteSpace(session) || session.Length > 1024) return null;
            foreach (char c in session) if (c <= ' ' || c > '~') return null;

            byte[] payload = Encoding.ASCII.GetBytes(refresh ? "{\"forceRefresh\":true}" : "{\"forceRefresh\":false}");
            var request = WebRequest.CreateHttp(url);
            request.Method = "POST";
            request.Proxy = null;
            request.AllowAutoRedirect = false;
            request.KeepAlive = false;
            request.Timeout = request.ReadWriteTimeout = TimeoutMs;
            request.ContentType = "application/json";
            request.Headers["Connect-Protocol-Version"] = "1";
            request.Headers["x-codeium-csrf-token"] = session;
            request.ContentLength = payload.Length;
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop))
            using (deadline.Token.Register(request.Abort))
            {
                deadline.CancelAfter(TimeoutMs);
                try
                {
                    using (var input = request.GetRequestStream())
                        input.Write(payload, 0, payload.Length);
                    using (var response = (HttpWebResponse)request.GetResponse())
                    {
                        if (response.StatusCode != HttpStatusCode.OK || response.ContentLength > MaxBytes)
                            return null;
                        using (var body = response.GetResponseStream())
                            return ReadBody(body, deadline.Token);
                    }
                }
                catch (WebException e)
                {
                    if (e.Response != null) e.Response.Close();
                    return null;
                }
                catch (OperationCanceledException) { return null; }
            }
        }

        internal static string ReadBody(Stream body, CancellationToken stop)
        {
            var buffer = new byte[4096];
            using (var result = new MemoryStream())
            {
                int count;
                while ((count = body.Read(buffer, 0, buffer.Length)) > 0)
                {
                    stop.ThrowIfCancellationRequested();
                    if (result.Length + count > MaxBytes) return null;
                    result.Write(buffer, 0, count);
                }
                return new UTF8Encoding(false, true).GetString(result.GetBuffer(), 0, (int)result.Length);
            }
        }
    }
}
