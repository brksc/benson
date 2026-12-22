using System.Runtime.InteropServices;
using Avalonia;
using Benson.Core;
using Benson.Core.Audio;
using Benson.Core.Headless;
using Benson.Core.MCP;
using Benson.Core.Models;
using Benson.Core.State;
using Benson.Core.Updates;
using Benson.Linux.App;
using Benson.Linux.Platform;
using Benson.Linux.Platform.Portal;
using Benson.Linux.Platform.Security;
using Benson.Linux.Platform.Tools;
using Benson.Linux.Platform.X11;

namespace Benson.Linux;

public static class Program
{
    public const string Usage =
        "Benson for Linux\n" +
        "  benson                      start the desktop app (top bar, tray, wake word)\n" +
        "  benson --command-bar        open the command bar in the running app\n" +
        "  benson --stop               stop the running task\n" +
        "  benson --toggle-listening   turn the wake word on or off\n" +
        "  benson --settings           open Settings\n" +
        "  benson --quit               quit the running app\n" +
        "  benson --run \"<task>\"       run one task with no UI, then exit (see --run --help)\n" +
        "  benson --mcp                MCP server over stdio for coding agents\n" +
        "  benson --self-test          check screen capture, input, AT-SPI and more on this machine\n" +
        "  benson --voice-regression   run the offline voice regression harness\n" +
        "  benson --version";

    public static string Version { get; } = typeof(Program).Assembly.GetName().Version?.ToString(3) ?? BensonInfo.Version;

    /// <summary>The desktop app has closed everything and is about to end.</summary>
    public static volatile bool IsQuitting;

    [STAThread]
    public static int Main(string[] args)
    {
        HostPlatform.Use(HostOs.Linux);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            // Avalonia's D-Bus connection for the tray reports its own end to a UI thread that has already stopped.
            // Everything is saved and closed by then, so that is a normal quit and not a crash.
            if (IsQuitting && e.ExceptionObject is TaskCanceledException) Environment.Exit(0);
            CrashLog.Write(e.ExceptionObject as Exception, fatal: true);
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            CrashLog.Write(e.Exception, fatal: false);
            e.SetObserved();
        };

        if (args.Contains("--version"))
        {
            Console.WriteLine($"Benson {Version} for Linux");
            return 0;
        }
        if (args.Contains("--help") || args.Contains("-h"))
        {
            Console.WriteLine(HeadlessRunArgs.IsRunInvocation(args) ? HeadlessRunArgs.Usage : Usage);
            return 0;
        }
        if (args.Contains("--voice-regression", StringComparer.Ordinal))
            return VoiceRegressionHarness.RunCommandLine(args);

        // The program an update runs to install itself, and the question whether this version runs here at all.
        if (UpdateHelper.TryRun(args, Version, windows: false, selfCheck: CanLoadDrawingLibraries) is { } updateExit)
            return updateExit;

        X11Connection.EnsureThreadsAndErrorHandlerIfDisplay();

        if (args.Contains("--mcp", StringComparer.Ordinal))
            return RunMcp();
        if (HeadlessRunArgs.IsRunInvocation(args))
            return RunHeadless(args);
        if (args.Contains("--self-test", StringComparer.Ordinal))
            return SelfTest.Run(args);

        if (InstanceChannel.CommandForArgs(args) is { } command)
        {
            if (InstanceChannel.TrySend(command)) return 0;
            if (command is "stop" or "quit" or "toggle-listening") return 0;
            // Nothing running: start the app; command-bar, settings and show open it anyway.
        }

        return RunDesktop(args);
    }

    /// <summary>
    /// The libraries every window needs. A release built for a newer system fails here, before it replaces anything.
    /// </summary>
    private static bool CanLoadDrawingLibraries()
    {
        string extension = OperatingSystem.IsMacOS() ? ".dylib" : ".so";
        return new[] { "libSkiaSharp", "libHarfBuzzSharp" }.All(name =>
            NativeLibrary.TryLoad(Path.Combine(AppContext.BaseDirectory, name + extension), out _));
    }

    private static int RunDesktop(string[] args)
    {
        var session = LinuxSession.Current();
        if (!session.HasXDisplay)
        {
            Console.Error.WriteLine("Benson needs a graphical session: DISPLAY is not set (on Wayland, XWayland must be available).");
            return 2;
        }

        var channel = InstanceChannel.TryListen();
        if (channel is null)
        {
            // Another Benson is running in this session: bring its command bar up instead.
            InstanceChannel.TrySend("show");
            return 0;
        }
        if (AutoUpdater.ShouldExitAtStart(Version, windows: false, letGo: channel.Dispose)) return 0;

        bool firstRun = !File.Exists(BensonPaths.SettingsFilePath);
        var keyring = new SecretServiceStore();
        var secrets = new LinuxSecretStore(keyring);
        var state = new AppState(secrets, earlybirdAvailable: EarlybirdLocalStt.IsAvailableOnDisk());
        if (firstRun) LinuxDefaults.ApplyFirstRun(state);

        LinuxPlatform platform;
        try
        {
            platform = LinuxPlatform.CreateAsync(session, monitorInput: true, new CommandLineClipboard(session.IsWayland),
                    () => state.EnableBrowserCdp, () => state.CdpPort)
                .WaitAsync(TimeSpan.FromMinutes(3)).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Benson could not start its desktop layer: {ex.Message}");
            channel.Dispose();
            return 1;
        }

        BensonAvaloniaApp.Platform = platform;
        BensonAvaloniaApp.Secrets = secrets;
        BensonAvaloniaApp.State = state;
        BensonAvaloniaApp.Channel = channel;
        try
        {
            return AppBuilder.Configure<BensonAvaloniaApp>()
                .UsePlatformDetect()
                .With(new X11PlatformOptions { EnableMultiTouch = false, UseDBusMenu = true })
                .LogToTrace()
                .StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnExplicitShutdown);
        }
        finally
        {
            try { channel.Dispose(); } catch { }
        }
    }

    private static int RunMcp()
    {
        using var cts = new CancellationTokenSource();
        ConsoleCancelEventHandler cancelHandler = (_, e) =>
        {
            e.Cancel = true;
            SafeCancel(cts);
        };
        EventHandler exitHandler = (_, _) => SafeCancel(cts);
        Console.CancelKeyPress += cancelHandler;
        AppDomain.CurrentDomain.ProcessExit += exitHandler;
        try
        {
            return ServeMcp(cts.Token);
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
            AppDomain.CurrentDomain.ProcessExit -= exitHandler;
        }
    }

    private static void SafeCancel(CancellationTokenSource cts)
    {
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private static int ServeMcp(CancellationToken ct)
    {
        var session = LinuxSession.Current();
        // The MCP server must answer initialize even without a desktop (for example in CI); tools then report it.
        using var platform = LinuxPlatform.CreateAsync(session, monitorInput: false, new CommandLineClipboard(session.IsWayland), () => false, () => 9222,
                new PortalOptions(ConsentTimeout: TimeSpan.FromMinutes(2)))
            .WaitAsync(TimeSpan.FromMinutes(3)).GetAwaiter().GetResult();
        using var keyring = new SecretServiceStore();
        var secrets = new LinuxSecretStore(keyring);
        var server = new JarvisMcpServer(platform.Accessibility, platform.Input, platform.Vision, platform.Tools, secrets);
        try
        {
            using var stdin = Console.OpenStandardInput();
            using var stdout = Console.OpenStandardOutput();
            server.RunStdioAsync(stdin, stdout, ct).GetAwaiter().GetResult();
            return 0;
        }
        catch (OperationCanceledException)
        {
            return 0;
        }
    }

    private static int RunHeadless(string[] args)
    {
        if (!HeadlessRunArgs.TryParse(args, out var options, out var error) || options is null)
        {
            Console.Error.WriteLine(error);
            Console.Error.WriteLine(HeadlessRunArgs.Usage);
            return 2;
        }
        if (!HeadlessEnvironment.TryRead(Environment.GetEnvironmentVariable, out var provider, out var envError) || provider is null)
        {
            Console.Error.WriteLine(envError);
            return 2;
        }

        var session = LinuxSession.Current();
        if (session.Server == DisplayServer.None)
        {
            Console.Error.WriteLine("No graphical session: set DISPLAY (X11) or WAYLAND_DISPLAY.");
            return 2;
        }
        using var cts = new CancellationTokenSource();
        ConsoleCancelEventHandler cancelHandler = (_, e) =>
        {
            e.Cancel = true;
            SafeCancel(cts);
        };
        Console.CancelKeyPress += cancelHandler;
        try
        {
            return RunHeadlessCore(session, options, provider, cts.Token);
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
        }
    }

    private static int RunHeadlessCore(LinuxSession session, HeadlessRunOptions options, HeadlessProviderConfig provider, CancellationToken ct)
    {
        Action<string> log = line => Console.Error.WriteLine($"[benson] {line}");
        LinuxPlatform platform;
        try
        {
            platform = LinuxPlatform.CreateAsync(session, monitorInput: false, new CommandLineClipboard(session.IsWayland), () => false, () => 9222)
                .WaitAsync(TimeSpan.FromMinutes(3)).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Benson could not start its desktop layer: {ex.Message}");
            return 2;
        }
        using (platform)
        {
            if (platform.Problem is { } problem) log(problem);
            var report = HeadlessTaskRunner.RunAsync(
                options,
                provider,
                new HeadlessPlatform(platform.Accessibility, platform.Input, platform.Vision, platform.Tools, platform.Recorder, platform.TextReader),
                log,
                ct).GetAwaiter().GetResult();
            Console.Out.WriteLine(options.Json ? report.ToJson() : report.ToText());
            Console.Out.Flush();
            return report.ExitCode;
        }
    }
}

/// <summary>Defaults for a fresh Linux install that differ from Windows.</summary>
internal static class LinuxDefaults
{
    /// <summary>Keyring and password apps on Linux desktops, added to the Privacy Shield list.</summary>
    public const string ExtraExcludedApps = "Passwords and Keys, Seahorse, KWalletManager";

    public static void ApplyFirstRun(AppState state)
    {
        // Alt + Space is the window menu in GNOME, Xfce and Cinnamon, so it would never reach Benson.
        if (state.CommandBarHotkey == CommandBarHotkey.AltSpace) state.CommandBarHotkey = CommandBarHotkey.CtrlShiftSpace;
        // Alt + Esc switches windows in GNOME; Esc twice still stops Benson everywhere on X11.
        if (state.AbortHotkey == AbortHotkey.AltEsc) state.AbortHotkey = AbortHotkey.CtrlEsc;
        state.ExcludedPrivacyApps = MergeExcluded(state.ExcludedPrivacyApps, ExtraExcludedApps);
        if (state.SttMode == STTProviderMode.WindowsLocal && EarlybirdLocalStt.IsAvailableOnDisk()) state.SttMode = STTProviderMode.Earlybird;
    }

    public static string MergeExcluded(string current, string extra)
    {
        var items = (current ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        foreach (var e in extra.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (!items.Contains(e, StringComparer.OrdinalIgnoreCase)) items.Add(e);
        items.RemoveAll(i => i.Equals("Windows Security", StringComparison.OrdinalIgnoreCase));
        return string.Join(", ", items);
    }
}

/// <summary>Writes unhandled exceptions to ~/.local/share/Benson/Logs/crash.log (redacted) and to stderr.</summary>
internal static class CrashLog
{
    private static readonly object Lock = new();

    public static void Write(Exception? ex, bool fatal)
    {
        if (ex is null) return;
        try
        {
            string text = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {(fatal ? "fatal" : "unobserved")}: {Benson.Core.Security.PrivacyRedactor.RedactText(ex.ToString())}";
            lock (Lock)
            {
                Directory.CreateDirectory(BensonPaths.LogsDirectory);
                File.AppendAllText(Path.Combine(BensonPaths.LogsDirectory, "crash.log"), text + Environment.NewLine);
            }
            if (fatal) Console.Error.WriteLine(text);
        }
        catch
        {
        }
    }
}
