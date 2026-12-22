using System.ComponentModel;
using System.Net;
using System.Security.Cryptography;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.State;

namespace Benson.Core.Updates;

/// <summary>What the updater runs with. Tests and the rehearsal app replace parts of it.</summary>
public sealed record AutoUpdaterOptions
{
    /// <summary>The version this copy has, such as "0.6.0".</summary>
    public required string CurrentVersion { get; init; }
    public required bool Windows { get; init; }
    public byte[]? PublicKey { get; init; } = UpdateTrust.PublicKey;
    public string ManifestUrl { get; init; } = UpdateTrust.ManifestUrl;
    public string Platform { get; init; } = UpdatePlatform.Current;
    public string? Executable { get; init; } = Environment.ProcessPath;
    /// <summary>A published app is one file, and .NET reports no location for code inside it.</summary>
#pragma warning disable IL3000
    public bool IsSingleFile { get; init; } = string.IsNullOrEmpty(typeof(AutoUpdater).Assembly.Location);
#pragma warning restore IL3000
    /// <summary>
    /// False where a relaunch could leave the user with a question from the desktop (Wayland): updates then install
    /// only when Benson quits.
    /// </summary>
    public bool InstallsWhenIdle { get; init; } = true;
    public TimeSpan QuietTime { get; init; } = UpdateInstallPolicy.QuietTime;
    /// <summary>How long a new version has to run before the next <see cref="AutoUpdater.Tick"/> counts it as healthy.</summary>
    public TimeSpan ConfirmAfter { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan FirstCheckAfter { get; init; } = TimeSpan.FromSeconds(2);
    public string? LastCheckPath { get; init; }
    public HttpClient? Http { get; init; }
    public Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.UtcNow;
    /// <summary>
    /// Whether something else runs from the install, so that its files have to stay and Benson does not restart for it.
    /// After a quit the helper finds out by itself.
    /// </summary>
    public Func<UpdateInstaller, bool> IsUsedByAnother { get; init; } = installer => installer.IsUsedByAnother();
    /// <summary>Starts the helper. True asks for Benson to be started again afterwards.</summary>
    public Action<UpdateInstaller, bool> StartHelper { get; init; } = UpdateHelper.Start;
}

/// <summary>
/// Automatic updates for the Windows and Linux apps (the Mac app uses Sparkle with the same key).
///
/// Only after the user has said yes: once a day it reads the signed manifest attached to the latest GitHub release,
/// downloads a newer version in the background and checks it. The update installs when Benson quits, or after Benson has
/// been idle for a while. Before a yes, with the switch off, or in a folder that Benson cannot write to, it downloads
/// nothing: it only looks for a newer release and shows the link.
///
/// The requests carry the user agent "Benson" and nothing about the computer, the app version or the user.
/// </summary>
public sealed class AutoUpdater : IDisposable
{
    private const int MaxRetries = 3;
    private static readonly TimeSpan RetryAfter = TimeSpan.FromHours(1);
    private static readonly TimeSpan StallTimeout = TimeSpan.FromMinutes(1);
    private static readonly HttpClient SharedHttp = NewHttpClient();

    private readonly AppState _state;
    private readonly AutoUpdaterOptions _options;
    private readonly Func<UpdateActivity> _activity;
    private readonly Action _quit;
    private readonly Action _ask;
    private readonly Action<string> _log;
    private readonly UpdateInstaller? _installer;
    private readonly UpdateQuietClock _clock = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly object _lock = new();
    private readonly DateTimeOffset _startedAt;
    private DateTimeOffset? _retryAt;
    private int _retriesLeft = MaxRetries;
    private bool _confirmed;
    private bool _checkNow;
    private volatile bool _checking;
    private bool _handedOver;

    /// <param name="activity">What Benson is doing. Called from <see cref="Tick"/>, on the app's own thread.</param>
    /// <param name="quit">Quits Benson the way the user would, so that the helper can swap the files.</param>
    /// <param name="ask">Shows <see cref="UpdateText.Question"/>. A yes sets <see cref="AppState.UpdatesAutomatically"/>.</param>
    public AutoUpdater(AppState state, AutoUpdaterOptions options, Func<UpdateActivity> activity, Action quit, Action ask, Action<string> log)
    {
        _state = state;
        _options = options;
        _activity = activity;
        _quit = quit;
        _ask = ask;
        _log = log;
        _startedAt = options.Now();
        string? whyNot = options.PublicKey is null
            ? "this build has no update key"
            : InstallLocation.WhyNot(options.Executable, options.Windows, options.IsSingleFile, Environment.GetEnvironmentVariable, InstallLocation.CanWrite);
        if (whyNot is null)
            _installer = new UpdateInstaller(Path.GetDirectoryName(options.Executable)!, options.Windows);
        else
            _log($"Updates: Benson cannot update itself here ({whyNot}), so new releases are only announced.");
        _state.CanUpdateItself = whyNot is null;
        _state.UpdateStatus = new UpdateStatus(whyNot is null ? UpdateState.Idle : UpdateState.Manual);
        _state.PropertyChanged += OnStateChanged;
    }

    /// <summary>
    /// Puts right an update that was cut short. The desktop app calls this when it starts, once it knows that it is the
    /// only Benson running and before it opens anything.
    /// </summary>
    /// <returns>True when this copy has to exit now, because another one is being started instead.</returns>
    public static bool ShouldExitAtStart(string currentVersion, bool windows)
    {
        string? folder = Path.GetDirectoryName(Environment.ProcessPath);
        if (folder is null || !Directory.Exists(Path.Combine(folder, UpdateInstaller.WorkFolderName))) return false;
        var installer = new UpdateInstaller(folder, windows);
        try
        {
            var action = installer.OnStart(currentVersion);
            if (action == UpdateStartAction.Continue) return false;
            if (action == UpdateStartAction.TakeBack)
            {
                // In a folder that became read-only nothing can be put back, and Benson still has to start.
                if (!InstallLocation.CanWrite(folder)) return false;
                try
                {
                    UpdateHelper.StartTakingBack(installer);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
                {
                    // Without the helper the files still come back, but this program cannot start anything after that.
                    installer.TakeBack();
                    UpdateHelper.Log(installer, $"{currentVersion} was taken back. The next start runs the old version.");
                }
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            UpdateHelper.Log(installer, $"Could not tidy up: {ex.Message}");
            return false;
        }
    }

    /// <summary>A check or a download is running.</summary>
    public bool IsChecking => _checking;

    private bool IsHandlingUpdates => _state.UpdatesAutomatically && _installer is not null && _state.UpdateStatus.State != UpdateState.Manual;

    /// <summary>Call this about twice a minute from the app's own thread.</summary>
    public void Tick()
    {
        if (_handedOver || _cts.IsCancellationRequested) return;
        var now = _options.Now();
        if (!_confirmed)
        {
            // A new version that is not confirmed yet still has the old one next to it. Nothing else happens first.
            if (_installer is { IsConfirmed: false } && now - _startedAt < _options.ConfirmAfter) return;
            Confirm();
        }

        bool idle = UpdateInstallPolicy.IsIdle(_activity());
        AskOnce(idle);
        if (_state.UpdateStatus.State == UpdateState.Ready && _options.InstallsWhenIdle && _clock.IsQuiet(idle, now, _options.QuietTime)
            && !_options.IsUsedByAnother(_installer!))
        {
            _log($"Updates: installing {_state.UpdateStatus.Version}. Benson has been idle and restarts.");
            if (HandOver(relaunch: true)) _quit();
            return;
        }
        if (IsCheckDue(now)) _ = CheckAsync();
    }

    /// <summary>
    /// For someone who finished setup before Benson could update itself: asks once, when Benson does nothing else. New
    /// users are asked in setup.
    /// </summary>
    private void AskOnce(bool idle)
    {
        if (!_state.ShouldAskAboutUpdates || !_state.HasCompletedOnboarding) return;
        if (!idle || _state.Phase != JarvisPhase.Sleeping || !string.IsNullOrEmpty(_state.ReplyText)) return;
        _state.UpdateQuestionAsked = true;
        _ask();
    }

    /// <summary>Call this when the user quits Benson, not when the computer shuts down.</summary>
    public void OnQuit()
    {
        if (_handedOver) return;
        Confirm();
        if (_state.UpdatesAutomatically && _state.UpdateStatus.State == UpdateState.Ready) HandOver(relaunch: false);
    }

    private void Confirm()
    {
        if (_confirmed) return;
        _confirmed = true;
        if (_installer is { IsConfirmed: false })
        {
            _installer.Confirm();
            _log($"Updates: now running {_options.CurrentVersion}.");
        }
        if (_installer?.Waiting(_options.PublicKey!, _options.CurrentVersion) is { } waiting)
        {
            // Downloaded before, and not installed because the computer was shut down, for example.
            if (_state.UpdatesAutomatically) _state.UpdateStatus = new UpdateStatus(UpdateState.Ready, waiting.Version);
            else _installer.Discard();
        }
    }

    private bool HandOver(bool relaunch)
    {
        try
        {
            _options.StartHelper(_installer!, relaunch);
            _handedOver = true;
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            _log($"Updates: the helper did not start ({ex.Message}).");
            _installer!.Discard();
            _state.UpdateStatus = new UpdateStatus(UpdateState.Manual);
            _checkNow = true;
            return false;
        }
    }

    private void OnStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppState.Phase) or nameof(AppState.IsSessionAwake):
                _clock.NoteActivity();
                break;
            case nameof(AppState.UpdatesAutomatically):
                // The switch and the question are the same choice, so moving the switch answers it.
                _state.UpdateQuestionAsked = true;
                _state.AvailableUpdateTag = null;
                if (_installer is not null)
                {
                    // A check that is still running sees the switch before it keeps its download.
                    if (!_state.UpdatesAutomatically && _state.UpdateStatus.State == UpdateState.Ready) _installer.Discard();
                    _state.UpdateStatus = new UpdateStatus(UpdateState.Idle);
                }
                _checkNow = true;
                break;
        }
    }

    // ---------------- looking for a release ----------------

    private bool IsCheckDue(DateTimeOffset now)
    {
        if (_checking) return false;
        if (_checkNow) return true;
        if (now - _startedAt < _options.FirstCheckAfter) return false;
        if (_retryAt is { } retry && now < retry && retry - now <= RetryAfter) return false;
        return UpdateChecker.ShouldCheck(now, UpdateChecker.GetLastCheckedAt(_options.LastCheckPath));
    }

    /// <summary>One check. <see cref="Tick"/> starts it when it is due.</summary>
    public async Task CheckAsync()
    {
        lock (_lock)
        {
            if (_checking) return;
            _checking = true;
        }
        _checkNow = false;
        try
        {
            bool done = !IsHandlingUpdates || await UpdateAsync(_cts.Token).ConfigureAwait(false);
            // Off, or it cannot be done here: the plain check, which only ever shows a link.
            if (!IsHandlingUpdates || (!done && _retriesLeft == 0))
            {
                string? tag = await UpdateChecker.CheckForUpdateAsync(_options.CurrentVersion, _options.Http, _cts.Token).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(tag)) _state.AvailableUpdateTag = tag;
                done = true;
            }
            if (done)
            {
                _retryAt = null;
                _retriesLeft = MaxRetries;
                UpdateChecker.SetLastCheckedAt(_options.Now(), _options.LastCheckPath);
            }
            else
            {
                _retriesLeft--;
                _retryAt = _options.Now() + RetryAfter;
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _checking = false;
        }
    }

    /// <returns>False when GitHub could not be reached, so it is worth trying again soon.</returns>
    private async Task<bool> UpdateAsync(CancellationToken ct)
    {
        try
        {
            byte[] manifestFile = await DownloadManifestAsync(ct).ConfigureAwait(false);
            var manifest = UpdateManifest.Verify(manifestFile, _options.PublicKey!);
            if (!UpdateChecker.IsNewerVersion(manifest.Version, _options.CurrentVersion))
            {
                _state.UpdateStatus = new UpdateStatus(UpdateState.Idle);
                return true;
            }
            if (_state.UpdateStatus is { State: UpdateState.Ready, Version: { } ready } && !UpdateChecker.IsNewerVersion(manifest.Version, ready))
                return true;
            var file = manifest.FileFor(_options.Platform);
            if (file is null || _installer!.IsFailedVersion(manifest.Version))
            {
                _log($"Updates: {manifest.Version} needs a manual download.");
                _state.UpdateStatus = new UpdateStatus(UpdateState.Manual);
                return true;
            }

            _state.UpdateStatus = new UpdateStatus(UpdateState.Idle);
            _installer.CreateWorkFolder();
            _installer.Discard();
            await DownloadAsync(file, _installer.DownloadPath, ct).ConfigureAwait(false);
            _installer.Stage(manifestFile, _options.Executable!);
            if (!_state.UpdatesAutomatically)
            {
                _installer.Discard();
                return true;
            }
            _clock.NoteActivity();
            _state.AvailableUpdateTag = null;
            _state.UpdateStatus = new UpdateStatus(UpdateState.Ready, manifest.Version);
            _log($"Updates: {manifest.Version} is downloaded and checked.");
            return true;
        }
        catch (UpdateRefusedException ex)
        {
            _installer!.Discard();
            _log($"Updates: refused. {ex.Message}");
            _state.UpdateStatus = new UpdateStatus(UpdateState.Refused);
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutException or HttpIOException)
        {
            _installer!.Discard();
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _installer!.Discard();
            _log($"Updates: the download could not be kept ({ex.Message}).");
            _state.UpdateStatus = new UpdateStatus(UpdateState.Manual);
            return true;
        }
    }

    private async Task<byte[]> DownloadManifestAsync(CancellationToken ct)
    {
        using var kept = new MemoryStream();
        await FetchAsync(new Uri(_options.ManifestUrl), UpdateManifest.MaxBytes, (bytes, _) =>
        {
            kept.Write(bytes.Span);
            return ValueTask.CompletedTask;
        }, ct).ConfigureAwait(false);
        return kept.ToArray();
    }

    /// <summary>Downloads an archive and checks its size and hash before anything else can see it.</summary>
    private async Task DownloadAsync(UpdateFile file, string path, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long size = 0;
        await using (var kept = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            await FetchAsync(file.Url, file.Size, async (bytes, token) =>
            {
                hash.AppendData(bytes.Span);
                size += bytes.Length;
                await kept.WriteAsync(bytes, token).ConfigureAwait(false);
            }, ct).ConfigureAwait(false);
        }
        if (size != file.Size) throw new UpdateRefusedException("The download has the wrong size.");
        if (!UpdateInstaller.IsHash(hash.GetHashAndReset(), file.Sha256)) throw new UpdateRefusedException("The download has the wrong hash.");
    }

    private async Task FetchAsync(Uri url, long maxBytes, Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask> keep, CancellationToken ct)
    {
        // A connection that stops sending is given up on; a slow one is not.
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            stall.CancelAfter(StallTimeout);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", "Benson");
            using var response = await (_options.Http ?? SharedHttp)
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using var body = await response.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false);
            var buffer = new byte[128 * 1024];
            long total = 0;
            int read;
            while ((read = await body.ReadAsync(buffer, stall.Token).ConfigureAwait(false)) > 0)
            {
                stall.CancelAfter(StallTimeout);
                total += read;
                if (total > maxBytes) throw new UpdateRefusedException("The download is larger than it should be.");
                await keep(buffer.AsMemory(0, read), stall.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("GitHub stopped answering.");
        }
    }

    private static HttpClient NewHttpClient() => new(new SocketsHttpHandler
    {
        // Release files are served through a redirect. .NET never follows one from https to http.
        AllowAutoRedirect = true,
        MaxAutomaticRedirections = 5,
        UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(20),
        AutomaticDecompression = DecompressionMethods.None
    })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    public void Dispose()
    {
        _state.PropertyChanged -= OnStateChanged;
        _cts.Cancel();
    }
}
