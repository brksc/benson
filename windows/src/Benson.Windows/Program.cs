using Benson.Core.Audio;
using Benson.Core.Headless;
using Benson.Core.MCP;
using Benson.Core.State;
using Benson.Core.Updates;
using Benson.Windows.Hands;
using Benson.Windows.Security;
using Benson.Windows.UI;
using Wpf = System.Windows;

namespace Benson.Windows;

public static class Program
{
    private const uint AttachParentProcess = 0xFFFFFFFFu;

    public static string Version { get; } = typeof(Program).Assembly.GetName().Version?.ToString(3) ?? Benson.Core.BensonInfo.Version;

    [STAThread]
    public static int Main(string[] args)
    {
        // The program an update runs to install itself, and the question whether this version runs here at all.
        if (UpdateHelper.TryRun(args, Version, windows: true) is { } updateExit)
        {
            return updateExit;
        }

        if (args.Contains("--voice-regression", StringComparer.Ordinal))
        {
            if (!Console.IsOutputRedirected)
            {
                _ = WpfHelpers.AttachConsole(AttachParentProcess);
            }
            return VoiceRegressionHarness.RunCommandLine(args);
        }

        if (args.Contains("--mcp", StringComparer.Ordinal))
        {
            return RunMcpServer();
        }

        if (HeadlessRunArgs.IsRunInvocation(args))
        {
            return RunHeadless(args);
        }

        if (!TryAcquireSingleInstanceMutex(out var mutex))
        {
            return 0;
        }

        using (mutex)
        {
            if (AutoUpdater.ShouldExitAtStart(Version, windows: true, letGo: () => mutex?.Dispose()))
            {
                return 0;
            }

            var app = new Wpf.Application
            {
                ShutdownMode = Wpf.ShutdownMode.OnExplicitShutdown
            };

            BensonApplication? host = null;
            try
            {
                host = new BensonApplication(app);
                app.Exit += (_, _) => host?.Dispose();
                host.Start();
                return app.Run();
            }
            finally
            {
                host?.Dispose();
            }
        }
    }

    private static int RunMcpServer()
    {
        if (!Console.IsInputRedirected && !Console.IsOutputRedirected)
        {
            _ = WpfHelpers.AttachConsole(AttachParentProcess);
        }

        using var cts = new CancellationTokenSource();
        ConsoleCancelEventHandler cancelHandler = (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };
        EventHandler exitHandler = (_, _) => cts.Cancel();
        Console.CancelKeyPress += cancelHandler;
        AppDomain.CurrentDomain.ProcessExit += exitHandler;

        var metrics = new PopoverMetricsState();
        var secrets = new WindowsCredentialStore();
        var ax = new WindowsAccessibilityEngine(metrics);
        using var input = new WindowsInputInjector();
        using var vision = new WindowsScreenVisionEngine();
        using var tools = new WindowsSystemToolsEngine(ax, input);
        var server = new JarvisMcpServer(ax, input, vision, tools, secrets);

        try
        {
            using var stdin = Console.OpenStandardInput();
            using var stdout = Console.OpenStandardOutput();
            server.RunStdioAsync(stdin, stdout, cts.Token).GetAwaiter().GetResult();
            return 0;
        }
        catch (OperationCanceledException)
        {
            return 0;
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
            AppDomain.CurrentDomain.ProcessExit -= exitHandler;
        }
    }

    /// <summary>
    /// <c>Benson.exe --run "&lt;instruction&gt;"</c>: one task with the normal agent loop and no UI, then exit.
    /// Settings and key come from the environment (BENSON_API_KEY, BENSON_PROVIDER, BENSON_MODEL).
    /// </summary>
    private static int RunHeadless(string[] args)
    {
        if (!Console.IsOutputRedirected)
        {
            _ = WpfHelpers.AttachConsole(AttachParentProcess);
        }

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

        using var cts = new CancellationTokenSource();
        ConsoleCancelEventHandler cancelHandler = (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };
        Console.CancelKeyPress += cancelHandler;
        try
        {
            var metrics = new PopoverMetricsState();
            var ax = new WindowsAccessibilityEngine(metrics);
            using var input = new WindowsInputInjector();
            input.SetSecureInputProvider(() => ax.IsSecureInputEnabled());
            using var vision = new WindowsScreenVisionEngine();
            using var tools = new WindowsSystemToolsEngine(ax, input);
            using var recorder = new WindowsScreenRecorderEngine();
            var reader = new WindowsWindowTextReader(ax, tools, () => false, () => 9222);
            var report = HeadlessTaskRunner.RunAsync(
                options,
                provider,
                new HeadlessPlatform(ax, input, vision, tools, recorder, reader),
                line => Console.Error.WriteLine($"[benson] {line}"),
                cts.Token).GetAwaiter().GetResult();
            Console.Out.WriteLine(options.Json ? report.ToJson() : report.ToText());
            Console.Out.Flush();
            return report.ExitCode;
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
        }
    }

    private static bool TryAcquireSingleInstanceMutex(out Mutex? mutex)
    {
        // Use session-local mutex so another user on a shared Windows machine cannot block launch.
        try
        {
            mutex = new Mutex(initiallyOwned: true, BensonApplication.FallbackSingleInstanceMutexName, out bool createdNew);
            if (!createdNew)
            {
                mutex.Dispose();
                mutex = null;
                return false;
            }
            return true;
        }
        catch
        {
            mutex = null;
            return true;
        }
    }
}
