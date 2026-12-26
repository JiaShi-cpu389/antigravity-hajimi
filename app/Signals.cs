using System.IO.Pipes;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Hajimi;

// One instance per data directory. Keep the file itself across restarts:
// unlinking a lock while another process opens it could split ownership.
internal sealed class Signals : IDisposable
{
    private const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
    private const int MaxLength = 12; // ask: + eight hexadecimal digits
    private readonly string lockPath, pipeName;
    private readonly CancellationTokenSource stopping = new();
    private FileStream owner;
    private NamedPipeServerStream server;

    internal Signals(string dataDirectory)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataDirectory));
        lockPath = Path.Combine(path, ".instance.lock");
        if (OperatingSystem.IsWindows()) path = path.ToUpperInvariant();
        var key = SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserName + "\n" + path));
        string id = "hajimi-" + Convert.ToHexString(key.AsSpan(0, 16));
        // A macOS TMPDIR plus a long home directory can exceed sockaddr_un.
        pipeName = OperatingSystem.IsWindows() ? id : "/tmp/" + id;
    }

    internal bool Start(Action<string> message)
    {
        ArgumentNullException.ThrowIfNull(message);
        ObjectDisposedException.ThrowIf(stopping.IsCancellationRequested, this);
        if (owner != null) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(lockPath)!);
        try { owner = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) when (File.Exists(lockPath)) { return false; }
        try
        {
            // Acquire ownership before creating the pipe. On Unix its constructor
            // cleans up the socket left by a previous, unclean shutdown.
            var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, Options, 128, 128);
            server = pipe;
            var token = stopping.Token;
            _ = Task.Run(() => ListenAsync(pipe, message, token));
            return true;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private static bool Valid(string value) =>
        value is "show" or "refresh" or "exit" or "status" or "done" ||
        (value is { Length: MaxLength } && value.StartsWith("ask:", StringComparison.Ordinal)
            && value.AsSpan(4).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0);

    private static bool ConnectionFailure(Exception e) =>
        e is IOException or SocketException or TimeoutException or UnauthorizedAccessException
            or OperationCanceledException or InvalidOperationException;

    // One length-prefixed ASCII command per connection. A one-byte reply
    // confirms receipt; the desktop never sends quota or conversation data.
    internal async Task<bool> SendAsync(string message)
    {
        if (!Valid(message) || stopping.IsCancellationRequested) return false;
        try
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, Options);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
            timeout.CancelAfter(1200);
            await client.ConnectAsync(450, timeout.Token).ConfigureAwait(false);
            var frame = new byte[message.Length + 1];
            frame[0] = (byte)message.Length;
            Encoding.ASCII.GetBytes(message, frame.AsSpan(1));
            await client.WriteAsync(frame, timeout.Token).ConfigureAwait(false);
            await client.ReadExactlyAsync(frame.AsMemory(0, 1), timeout.Token).ConfigureAwait(false);
            return frame[0] == 1;
        }
        catch (Exception e) when (ConnectionFailure(e)) { return false; }
    }

    private static async Task ListenAsync(NamedPipeServerStream pipe, Action<string> receive, CancellationToken stop)
    {
        var frame = new byte[MaxLength + 1];
        while (!stop.IsCancellationRequested)
        {
            string command = null;
            try
            {
                await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(500);
                await pipe.ReadExactlyAsync(frame.AsMemory(0, 1), timeout.Token).ConfigureAwait(false);
                int size = frame[0];
                if (size is < 1 or > MaxLength) continue;
                await pipe.ReadExactlyAsync(frame.AsMemory(1, size), timeout.Token).ConfigureAwait(false);
                string value = Encoding.ASCII.GetString(frame, 1, size);
                if (!Valid(value)) continue;
                frame[0] = 1;
                await pipe.WriteAsync(frame.AsMemory(0, 1), timeout.Token).ConfigureAwait(false);
                command = value;
                // Disconnect may discard unread bytes on Windows. Let the
                // client consume its reply and close, within the same deadline.
                await pipe.ReadAsync(frame.AsMemory(0, 1), timeout.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (ConnectionFailure(e)) { }
            finally
            {
                try { pipe.Disconnect(); }
                catch (Exception e) when (ConnectionFailure(e)) { }
            }
            if (command != null && !stop.IsCancellationRequested) receive(command);
        }
    }

    public void Dispose()
    {
        if (stopping.IsCancellationRequested) return;
        stopping.Cancel();
        server?.Dispose();
        owner?.Dispose();
        stopping.Dispose();
    }
}
