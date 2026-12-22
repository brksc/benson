using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Benson.Core.Updates;

/// <summary>
/// The program that installs a waiting update while Benson is closed. It is a copy of the version being replaced, so it
/// is known to run on this computer, and it trusts nothing it is told: it checks the update again with its own key.
///
/// 1. Check the signature, version, size and hash, and unpack.
/// 2. Run the new program once with <see cref="SelfCheckFlag"/>. If it does not run here, stop: nothing was changed.
/// 3. Wait for Benson to quit, then swap the files. If another app uses Benson's MCP server, leave it for later.
/// 4. Start the new version if Benson has to come back, and watch it. If it ends or hangs before it reports itself
///    healthy, put the old version back and start that.
///
/// A new version that never got that far without the helper watching asks it to take the update back.
/// </summary>
public static class UpdateHelper
{
    public const string ApplyFlag = "--apply-update";

    /// <summary>
    /// "Do you run here?": prints the version and exits with 0. Every later version has to keep this flag, because the
    /// version before it asks.
    /// </summary>
    public const string SelfCheckFlag = "--update-self-check";

    private const string RelaunchFlag = "--relaunch";
    private const string TakeBackFlag = "--take-back";
    private static readonly TimeSpan QuitTimeout = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan SelfCheckTimeout = TimeSpan.FromMinutes(1);

    /// <summary>
    /// How long a new version may take to report itself healthy. Longer than the three minutes the Linux app may wait
    /// for the desktop's permission question.
    /// </summary>
    private static readonly TimeSpan HealthTimeout = TimeSpan.FromMinutes(5);

    /// <summary>Handles the two update flags. Returns null when the arguments hold neither.</summary>
    public static int? TryRun(string[] args, string currentVersion, bool windows, Func<bool>? selfCheck = null)
    {
        if (args.Contains(SelfCheckFlag, StringComparer.Ordinal))
        {
            if (selfCheck?.Invoke() == false) return 1;
            Console.Out.WriteLine(currentVersion);
            Console.Out.Flush();
            return 0;
        }
        if (args.Length < 3 || args[0] != ApplyFlag || !int.TryParse(args[2], out int pid)) return null;
        var installer = new UpdateInstaller(args[1], windows);
        return args.Contains(TakeBackFlag, StringComparer.Ordinal)
            ? TakeBack(installer, pid)
            : Apply(installer, pid, currentVersion, args.Contains(RelaunchFlag, StringComparer.Ordinal));
    }

    /// <summary>Starts the helper, which installs the waiting update once this process has ended.</summary>
    public static void Start(UpdateInstaller installer, bool relaunch) => StartHelper(installer, relaunch ? RelaunchFlag : null);

    /// <summary>Starts the helper, which puts the old version back once this process has ended, and starts it.</summary>
    public static void StartTakingBack(UpdateInstaller installer) => StartHelper(installer, TakeBackFlag);

    private static void StartHelper(UpdateInstaller installer, string? flag)
    {
        var info = new ProcessStartInfo(installer.HelperPath) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath() };
        info.ArgumentList.Add(ApplyFlag);
        info.ArgumentList.Add(installer.InstallFolder);
        info.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (flag is not null) info.ArgumentList.Add(flag);
        using var started = Process.Start(info) ?? throw new InvalidOperationException("The update helper did not start.");
    }

    private static int Apply(UpdateInstaller installer, int pid, string currentVersion, bool relaunch)
    {
        // Closing the terminal Benson was started from must not end the swap halfway.
        using var hangup = OperatingSystem.IsWindows() ? null : PosixSignalRegistration.Create(PosixSignal.SIGHUP, c => c.Cancel = true);
        Action<string> log = line => Log(installer, line);
        bool swapped = false;
        using (var held = installer.TryLock())
        {
            if (held is null) return 3;
            string? version = null;
            try
            {
                byte[] key = UpdateTrust.PublicKey ?? throw new UpdateRefusedException("This build has no update key.");
                bool inUse = StaysInUse(installer, except: pid);
                if (inUse) log("Another app uses Benson. The update waits.");
                else version = installer.Prepare(key, currentVersion, UpdatePlatform.Current);
                if (version is not null && !RunsHere(installer.PreparedExecutable, version))
                {
                    installer.MarkFailed(version);
                    installer.Discard();
                    log($"{version} does not run on this computer. Nothing was changed.");
                    version = null;
                }
            }
            catch (UpdateRefusedException ex)
            {
                installer.Discard();
                log($"Refused: {ex.Message}");
                version = null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                log($"Could not unpack: {ex.Message}");
                version = null;
            }

            if (!HasQuit(pid))
            {
                log("Benson did not quit. The update waits.");
                return 4;
            }
            if (version is not null && StaysInUse(installer))
            {
                log("Another app uses Benson. The update waits.");
                version = null;
            }
            if (version is not null)
            {
                try
                {
                    installer.Swap(currentVersion, version);
                    swapped = true;
                    log($"{currentVersion} replaced by {version}.");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or UpdateRefusedException)
                {
                    log($"Could not replace the files, so {currentVersion} was put back: {ex.Message}");
                }
            }
        }

        // The lock is free from here on. A Benson that the user started a moment ago saw it held, and asked.
        if (!relaunch) relaunch = WasRelaunchRequested(installer);
        if (!relaunch) return 0;
        if (!swapped)
        {
            Launch(installer);
            return 0;
        }
        if (IsHealthy(installer)) return 0;
        log("The new version did not start, so the old one was put back.");
        installer.RollbackFailedVersion();
        Launch(installer);
        return 5;
    }

    private static int TakeBack(UpdateInstaller installer, int pid)
    {
        using (var held = installer.TryLock())
        {
            if (held is null) return 3;
            if (!HasQuit(pid)) return 4;
            try
            {
                installer.TakeBack();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The next start tries again. Starting Benson from here would only ask for this again, without end.
                Log(installer, $"Could not put the old version back: {ex.Message}");
                return 5;
            }
            Log(installer, "The new version did not start, so the old one was put back.");
        }
        installer.TakeRelaunchRequest();
        Launch(installer);
        return 0;
    }

    private static bool RunsHere(string executable, string version)
    {
        try
        {
            var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            info.ArgumentList.Add(SelfCheckFlag);
            using var process = Process.Start(info);
            if (process is null) return false;
            var output = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(SelfCheckTimeout))
            {
                process.Kill(entireProcessTree: true);
                return false;
            }
            return process.ExitCode == 0 && output.Wait(TimeSpan.FromSeconds(5)) && UpdateInstaller.IsSameVersion(output.Result.Trim(), version);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool HasQuit(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.WaitForExit(QuitTimeout);
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    /// <summary>
    /// Looks more than once: "benson --quit", or a Benson that the user starts right now, only leaves a note and exits.
    /// </summary>
    private static bool StaysInUse(UpdateInstaller installer, int except = 0)
    {
        for (int i = 0; i < 6; i++)
        {
            if (!installer.IsUsedByAnother(except)) return false;
            Thread.Sleep(500);
        }
        return true;
    }

    private static bool WasRelaunchRequested(UpdateInstaller installer)
    {
        for (int i = 0; i < 5; i++)
        {
            if (installer.TakeRelaunchRequest()) return true;
            Thread.Sleep(200);
        }
        return false;
    }

    private static Process? Launch(UpdateInstaller installer) =>
        Process.Start(new ProcessStartInfo(installer.ExecutablePath) { UseShellExecute = false, WorkingDirectory = installer.InstallFolder });

    private static bool IsHealthy(UpdateInstaller installer)
    {
        try
        {
            using var process = Launch(installer);
            if (process is null) return false;
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed < HealthTimeout)
            {
                if (installer.IsConfirmed) return true;
                // A Benson that ends has confirmed itself by then, unless it crashed.
                if (process.WaitForExit(TimeSpan.FromMilliseconds(200))) return installer.IsConfirmed;
            }
            process.Kill(entireProcessTree: true);
            process.WaitForExit(TimeSpan.FromSeconds(10));
            return false;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>What the last few updates did, next to the app: ".update/log.txt".</summary>
    internal static void Log(UpdateInstaller installer, string line)
    {
        try
        {
            string path = Path.Combine(installer.WorkFolder, "log.txt");
            if (File.Exists(path) && new FileInfo(path).Length > 64 * 1024) File.Delete(path);
            File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}

public static class UpdatePlatform
{
    /// <summary>This build's name in the update manifest, such as "win-x64" or "linux-arm64".</summary>
    public static string Current { get; } =
        $"{(OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux")}-{RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()}";
}
