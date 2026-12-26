using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Hajimi;

// One reader per widget. Never persist quota, diagnostics, or session data.
internal sealed class QuotaService
{
    private readonly Func<bool, CancellationToken, Task<Quota>> readDesktop;
    private readonly Func<CancellationToken, Task<Quota>> readCli;
    private readonly TimeProvider clock;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly object sync = new();
    private CancellationTokenSource lifetime = new();
    private Quota cached;
    private DateTimeOffset checkedAt;
    private bool lastForced;

    internal QuotaService(bool desktopOnly, string cliPath)
        : this(DesktopQuota.TryReadAsync, desktopOnly ? null : stop => RunCliAsync(cliPath, stop), TimeProvider.System) { }

    internal QuotaService(Func<bool, CancellationToken, Task<Quota>> desktop,
        Func<CancellationToken, Task<Quota>> cli, TimeProvider clock)
    {
        readDesktop = desktop;
        readCli = cli;
        this.clock = clock;
    }

    internal void Clear()
    {
        CancellationTokenSource old;
        lock (sync)
        {
            cached = null;
            old = lifetime;
            lifetime = new();
        }
        old.Cancel();
        old.Dispose();
    }

    internal async Task<Quota> QueryAsync(bool force, CancellationToken stop)
    {
        CancellationTokenSource epoch, linked;
        lock (sync)
        {
            epoch = lifetime;
            linked = CancellationTokenSource.CreateLinkedTokenSource(stop, epoch.Token);
        }
        using var request = linked;
        var token = request.Token;
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var now = clock.GetUtcNow();
            Quota previous;
            lock (sync)
            {
                if (epoch != lifetime) throw new OperationCanceledException(token);
                previous = cached;
                // Merge rapid clicks, but a forced read after an ordinary one must run.
                if (previous != null && now >= checkedAt && (!force || lastForced) &&
                    now - checkedAt < TimeSpan.FromMilliseconds(previous.Error == null ? 1500 : 5000) &&
                    !previous.Expired(now)) return previous;
            }

            bool refresh = force || previous?.ResetPassed(now) == true;
            var result = await readDesktop(refresh, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (result == null || result.Error != null || result.ResetPassed(clock.GetUtcNow()))
            {
                // The desktop always gets the first chance, even during the
                // minute in which we can reuse a successful fallback reading.
                if (!refresh && previous is { FromDesktop: false, Error: null } && !previous.Expired(clock.GetUtcNow()))
                    result = previous;
                else if (readCli == null)
                    result = Quota.Failed("暂时读不到额度\n请重开反重力后重试");
                else
                    result = await readCli(token).ConfigureAwait(false);
            }

            lock (sync)
            {
                token.ThrowIfCancellationRequested();
                if (epoch != lifetime) throw new OperationCanceledException(token);
                checkedAt = clock.GetUtcNow();
                lastForced = refresh;
                cached = result.AtCompletion(checkedAt);
                return cached;
            }
        }
        finally { gate.Release(); }
    }

    private static string ResolveCli(string configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
            return Path.GetFullPath(configured, AppContext.BaseDirectory);

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Append(Path.Combine(home, ".local", "bin"));
        foreach (var directory in dirs)
        {
            if (!Path.IsPathFullyQualified(directory)) continue;
            string file = Path.Combine(directory, "agy");
            if (File.Exists(file) && (OperatingSystem.IsWindows() || (File.GetUnixFileMode(file) &
                (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0))
                return file;
        }
        return null;
    }

    // Preserve the user's login store and network preferences. Do not pass
    // the App's CSRF token, service address, or unrelated API keys to the CLI.
    internal static ProcessStartInfo CliStart(string executable)
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            ArgumentList = { "usage", "--json" }
        };
        info.Environment.Clear();
        foreach (string name in new[]
        {
            "PATH", "HOME", "USER", "LOGNAME", "TMPDIR", "LANG", "LC_ALL", "TZ",
            "XDG_CONFIG_HOME", "XDG_DATA_HOME", "XDG_CACHE_HOME", "XDG_RUNTIME_DIR",
            "DBUS_SESSION_BUS_ADDRESS", "SSL_CERT_DIR", "SSL_CERT_FILE", "AGY_HOME",
            "ANTIGRAVITY_HOME", "GEMINI_CLI_HOME", "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY",
            "NO_PROXY", "http_proxy", "https_proxy", "all_proxy", "no_proxy"
        })
        {
            string value = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrEmpty(value)) info.Environment[name] = value;
        }
        info.Environment["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true";
        return info;
    }

    // Never stop draining a redirected pipe at the cap: the child could be
    // blocked on its remaining output while we wait for it to exit.
    internal static async Task<string> DrainAsync(TextReader reader, int limit, bool keepPrefix, CancellationToken stop)
    {
        var text = new StringBuilder();
        var block = new char[4096];
        bool tooLarge = false;
        int n;
        while ((n = await reader.ReadAsync(block.AsMemory(), stop).ConfigureAwait(false)) > 0)
        {
            int take = Math.Min(limit - text.Length, n);
            text.Append(block, 0, take);
            tooLarge |= take != n;
        }
        return tooLarge && !keepPrefix ? null : text.ToString();
    }

    private static async Task<Quota> RunCliAsync(string configured, CancellationToken stop)
    {
        try
        {
            stop.ThrowIfCancellationRequested();
            var file = ResolveCli(configured);
            if (!File.Exists(file)) return Quota.Failed("暂时读不到额度\n请重开反重力后重试");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
            deadline.CancelAfter(TimeSpan.FromSeconds(20));
            var token = deadline.Token;
            using var child = Process.Start(CliStart(file));
            if (child == null) return Quota.Failed("无法启动备用 CLI");
            try
            {
                child.StandardInput.Close();
                var output = DrainAsync(child.StandardOutput, 1024 * 1024, false, token);
                var errors = DrainAsync(child.StandardError, 64 * 1024, true, token);
                await Task.WhenAll(output, errors, child.WaitForExitAsync(token)).WaitAsync(token).ConfigureAwait(false);
                string json = await output.ConfigureAwait(false);
                if (json == null) return Quota.Failed("额度数据过大");
                return Quota.ResolveCli(child.ExitCode, Quota.Parse(json),
                    await errors.ConfigureAwait(false), DateTimeOffset.UtcNow);
            }
            finally
            {
                try { if (!child.HasExited) child.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                catch (Win32Exception) { }
            }
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested)
        {
            return Quota.Failed("查询超时，请稍后重试");
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or UnauthorizedAccessException
            or ArgumentException or InvalidOperationException)
        {
            return Quota.Failed("无法启动备用 CLI\n请检查 agy 路径");
        }
    }
}
