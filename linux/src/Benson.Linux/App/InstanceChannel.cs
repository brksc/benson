using System.Net.Sockets;
using System.Text;

namespace Benson.Linux.App;

/// <summary>
/// One Benson per user session: the first instance listens on a Unix socket in $XDG_RUNTIME_DIR, and
/// later launches (or desktop shortcuts such as "benson --command-bar") send it a command and exit.
/// The socket is private to the user (the runtime directory is mode 0700).
/// </summary>
internal sealed class InstanceChannel : IDisposable
{
    public static readonly string[] Commands = ["show", "command-bar", "stop", "settings", "toggle-listening", "quit"];

    private readonly Socket _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly string _path;

    private InstanceChannel(Socket listener, string path)
    {
        _listener = listener;
        _path = path;
    }

    public event Action<string>? CommandReceived;

    public static string SocketPath
    {
        get
        {
            string? runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            if (string.IsNullOrEmpty(runtime) || !Directory.Exists(runtime))
                runtime = Path.Combine(Path.GetTempPath(), $"benson-{Environment.UserName}");
            string display = DisplayName(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"), Environment.GetEnvironmentVariable("DISPLAY"));
            return Path.Combine(runtime, $"benson-{display}.sock");
        }
    }

    /// <summary>
    /// One name for one display. ":0" and ":0.0" are the same X display, and Xfce gives the second form to programs it
    /// starts at login and the first to others.
    /// </summary>
    public static string DisplayName(string? wayland, string? x11)
    {
        string name = wayland ?? x11 ?? "0";
        int colon = name.LastIndexOf(':'), dot = name.LastIndexOf('.');
        if (wayland is null && colon >= 0 && dot > colon) name = name[..dot];
        return name.Replace(':', '_').Replace('/', '_');
    }

    /// <summary>Maps a command-line flag to a channel command (for example --command-bar to "command-bar").</summary>
    public static string? CommandForArgs(IReadOnlyList<string> args)
    {
        foreach (var a in args)
        {
            string flag = (a ?? string.Empty).Trim();
            if (!flag.StartsWith("--", StringComparison.Ordinal)) continue;
            string name = flag[2..].ToLowerInvariant();
            if (Commands.Contains(name)) return name;
        }
        return null;
    }

    /// <summary>Sends a command to the running instance. Returns false when no instance is listening.</summary>
    public static bool TrySend(string command)
    {
        try
        {
            using var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            s.Connect(new UnixDomainSocketEndPoint(SocketPath));
            s.Send(Encoding.UTF8.GetBytes(command + "\n"));
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Becomes the listening instance, or returns null when another instance already listens.</summary>
    public static InstanceChannel? TryListen()
    {
        string path = SocketPath;
        try { Directory.CreateDirectory(Path.GetDirectoryName(path)!); } catch { }
        if (File.Exists(path))
        {
            if (TrySend("ping")) return null;
            try { File.Delete(path); } catch { return null; }
        }
        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            listener.Bind(new UnixDomainSocketEndPoint(path));
            try { File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
            listener.Listen(4);
        }
        catch
        {
            listener.Dispose();
            return null;
        }
        var channel = new InstanceChannel(listener, path);
        _ = channel.AcceptLoopAsync();
        return channel;
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            Socket client;
            try { client = await _listener.AcceptAsync(_cts.Token).ConfigureAwait(false); }
            catch { return; }
            _ = Task.Run(async () =>
            {
                using (client)
                {
                    try
                    {
                        var buf = new byte[256];
                        int n = await client.ReceiveAsync(buf, SocketFlags.None, _cts.Token).AsTask().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                        string cmd = Encoding.UTF8.GetString(buf, 0, n).Trim();
                        if (Commands.Contains(cmd)) CommandReceived?.Invoke(cmd);
                    }
                    catch
                    {
                    }
                }
            });
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener.Dispose(); } catch { }
        try { File.Delete(_path); } catch { }
    }
}
