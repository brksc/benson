using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Avalonia.Platform;
using Avalonia.Threading;
using Benson.Core;
using Benson.Core.Abstractions;
using Benson.Core.Audio;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.State;
using Benson.Core.Updates;
using Benson.Linux.Platform;
using Benson.Linux.Platform.Audio;
using Benson.Linux.Platform.Input;
using Benson.Linux.Platform.Portal;
using Benson.Linux.Platform.Security;
using Benson.Linux.Platform.Tools;
using Benson.Linux.Platform.Vision;
using Benson.Linux.UI;
using Benson.Windows.Audio;

namespace Benson.Linux.App;

/// <summary>Avalonia's clipboard for tool calls from worker threads (the command-line tools when called on the UI thread).</summary>
internal sealed class AvaloniaClipboardBridge : IClipboardBridge
{
    private readonly Func<IClipboard?> _clipboard;
    private readonly IClipboardBridge _fallback;

    public AvaloniaClipboardBridge(Func<IClipboard?> clipboard, IClipboardBridge fallback)
    {
        _clipboard = clipboard;
        _fallback = fallback;
    }

    public string? GetText()
    {
        if (Dispatcher.UIThread.CheckAccess()) return _fallback.GetText();
        try
        {
            return Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var c = _clipboard();
                return c is null ? null : await c.GetTextAsync();
            }).WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
        }
        catch
        {
            return null;
        }
    }

    public void SetText(string? text)
    {
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var c = _clipboard();
                if (c is null) return;
                if (string.IsNullOrEmpty(text)) await c.ClearAsync();
                else await c.SetTextAsync(text);
            }
            catch
            {
            }
        });
    }

    public bool IsConcealed()
    {
        if (Dispatcher.UIThread.CheckAccess()) return false;
        try
        {
            var formats = Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var c = _clipboard();
                return c is null ? Array.Empty<string>() : await c.GetFormatsAsync();
            }).WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
            return formats.Contains("x-kde-passwordManagerHint");
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>
/// Benson on Linux: owns the platform engines, the shared core (state, wake and speech, orchestrator,
/// safety) and the windows, and wires them together the same way the Windows app does.
/// </summary>
internal sealed class LinuxBensonApplication : IOverlayHost, IOwnWindowsProvider, IDisposable
{
    private readonly IClassicDesktopStyleApplicationLifetime _lifetime;
    private readonly LinuxPlatform _platform;
    private readonly LinuxSecretStore _secrets;
    private readonly AppState _state;
    private readonly SafetyGate _safety = new();
    private readonly ActionJournal _journal = new();
    private readonly JarvisMemoryStore _memory = new();
    private readonly EarlybirdLocalStt _earlybird = EarlybirdLocalStt.Shared;
    private readonly PulseAudioDevices _audioDevices = new();
    private readonly PulseAudioCaptureService _capture;
    private readonly LinuxSoundCuePlayer _cues;
    private readonly LinuxTtsPlayer _tts = new();
    private readonly NoSystemSpeechEngine _systemSpeech = new();
    private readonly SherpaParakeetStt _parakeet;
    private readonly SherpaSileroVad _silero;
    private readonly LocalWatcherManager _watcher;
    private readonly GuideModeController _guide;
    private readonly WakeAndSttController _wakeStt;
    private readonly JarvisOrchestrator _orchestrator;
    private readonly SessionEvents _sessionEvents = new();
    private readonly InstanceChannel? _channel;

    private TopBarWindow _topBar = null!;
    private ReplyCardWindow _reply = null!;
    private OverlayManager _overlays = null!;
    private SettingsWindow _settings = null!;
    private TrayController? _tray;

    private readonly DispatcherTimer _pollTimer;
    private readonly DispatcherTimer _updateTimer;
    private readonly AutoUpdater _updater;
    private UpdateQuestionWindow? _updateQuestion;
    private string _lastLiveBufferKey = string.Empty;
    private bool _lastParakeetShouldLoad;
    private CancellationTokenSource? _parakeetDownloadCts;
    private bool _wasListeningBeforeLock;
    private bool _isLocked;
    private int _shutdown;
    private bool _disposed;

    public LinuxBensonApplication(IClassicDesktopStyleApplicationLifetime lifetime, LinuxPlatform platform, LinuxSecretStore secrets, AppState state, InstanceChannel? channel)
    {
        _lifetime = lifetime;
        _platform = platform;
        _secrets = secrets;
        _state = state;
        _channel = channel;

        _platform.Accessibility.UpdateExcludedApps(_state.ExcludedAppNameSet());
        _platform.Vision.UpdateExcludedApps(_state.ExcludedAppNameSet());
        _platform.Vision.SetOwnWindowsProvider(this);

        _capture = new PulseAudioCaptureService(_audioDevices, _state.AppendLog);
        _cues = new LinuxSoundCuePlayer(_state);
        _parakeet = new SherpaParakeetStt(_state.AppendLog);
        _parakeet.SetActiveModelChoice(_state.ParakeetModelChoice);
        _silero = new SherpaSileroVad(_state.AppendLog);
        _watcher = new LocalWatcherManager(_state, _platform.Vision, _cues);
        _guide = new GuideModeController(_state, _platform.Vision, _cues, this);

        _wakeStt = new WakeAndSttController(_state, _secrets, _capture, _earlybird, _parakeet, _silero, _systemSpeech, _cues,
            hasRunningTask: () => _orchestrator is { HasRunningTask: true });
        _wakeStt.ConfigureInputDevice(_state.SelectedAudioInputDeviceId, _state.PreferBuiltInMicOverBluetooth);
        _wakeStt.IsOpenMicHeldForMedia = () => false;

        _orchestrator = new JarvisOrchestrator(
            _state, _secrets, _safety, _journal, _memory, _watcher, _guide,
            _platform.Accessibility, _platform.Input, _platform.Vision, _platform.Recorder, _platform.Tools,
            _parakeet, _earlybird, _tts, _cues, this,
            _wakeStt.ConsumeLatestCommandWav, _wakeStt.ResetForConfirmation, _wakeStt.MarkEmergencyStop,
            _wakeStt.ResetOpenSessionIdleTimer, _wakeStt.ForceSleep, _wakeStt.SetOutputSpeechMuted, _wakeStt.SetTtsBargeInActive)
        {
            WindowTextReader = _platform.TextReader
        };

        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _pollTimer.Tick += (_, _) => Poll();
        // Wayland may ask for screen access again after a relaunch, with nobody there to answer: install on quit only.
        _updater = new AutoUpdater(
            _state,
            new AutoUpdaterOptions
            {
                CurrentVersion = Program.Version,
                Windows = false,
                InstallsWhenIdle = !_platform.Session.IsWayland
            },
            CurrentActivity, RequestQuit, AskAboutUpdates, _state.AppendLog);
        _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _updateTimer.Tick += (_, _) => _updater.Tick();
    }

    // ---------------- startup ----------------

    public void Start()
    {
        _topBar = new TopBarWindow(
            _state,
            _guide,
            hasRunningTask: () => _orchestrator.HasRunningTask,
            onStop: () =>
            {
                if (_platform.Recorder.IsRecording) _ = StopRecordingAsync();
                else _orchestrator.EmergencyStop();
            },
            onUndo: () => _ = _orchestrator.UndoLastTaskAsync(),
            onResolveConfirmation: (approved, session) => _safety.ResolveConfirmation(approved, session, p => _state.PendingConfirmation = p, _tts.Stop),
            onResume: () => _orchestrator.ResumeFromUserPause(),
            onSubmit: cmd =>
            {
                _wakeStt.CancelPendingCaptureForExternalCommand();
                _orchestrator.HandleUserCommand(cmd, fromOpenSession: false);
            },
            onSteer: note => _orchestrator.InjectSteeringNote(note, fromOpenSession: false),
            onVoiceTap: () => _wakeStt.TriggerManualListen(),
            onEndOpenSession: () => _wakeStt.EndOpenSessionNow(),
            onTypingShown: () => _cues.Play(SoundCue.Wake));
        _reply = new ReplyCardWindow(_state, () => _topBar.ScreenRect(), text => _platform.Tools.SetClipboard(text));
        _overlays = new OverlayManager(_state, _guide, () => _topBar);
        _settings = new SettingsWindow(BuildSettingsHost());

        var avaloniaClipboard = new AvaloniaClipboardBridge(() => TopLevel.GetTopLevel(_topBar)?.Clipboard, _platform.Tools.Clipboard);
        _platform.Tools.Clipboard = avaloniaClipboard;

        _tray = TrayController.TryCreate(this, _state);

        _state.RegionLuminanceSampler = rect => _platform.Vision.RegionLuminance(rect);
        _state.GetFrontmostPid = () => { try { return _platform.Accessibility.GetFrontmostApp().Pid; } catch { return 0; } };
        _state.ReplySpeakRequested += OnReplySpeak;
        _state.VoiceReplyDisabled += _tts.Stop;
        _state.PropertyChanged += OnStateChanged;

        _wakeStt.IsTtsSpeaking = () => _tts.IsSpeaking;
        _wakeStt.StopTtsRequested = _tts.Stop;
        _wakeStt.GetFrontmostApp = () => _platform.Accessibility.GetFrontmostApp();
        _wakeStt.GetMemorySnippet = () => _memory.LoadPromptSnippet();
        _wakeStt.LiveDictationAcceptCheck = _ =>
        {
            if (_platform.Accessibility.IsSecureInputEnabled()) return false;
            var f = _platform.Accessibility.GetFrontmostApp();
            if (PrivacyAppPolicy.IsSystemSecurityOrSelf(f.ProcessName, f.Pid) || PrivacyAppPolicy.IsPrivacyBlocked(f.AppName, f.ProcessName, _state.ExcludedAppNameSet()))
                return false;
            return !SafetyGate.TerminalAndScriptingApps.Contains(PrivacyAppPolicy.NormalizeProcessName(f.AppName)) &&
                   !SafetyGate.TerminalAndScriptingApps.Contains(PrivacyAppPolicy.NormalizeProcessName(f.ProcessName));
        };
        _wakeStt.CommandCommitted += (c, open) => _orchestrator.HandleUserCommand(c, open);
        _wakeStt.SteeringNoteReceived += (n, open) => _orchestrator.InjectSteeringNote(n, open);
        _wakeStt.EmergencyStopRequested += () => _orchestrator.EmergencyStop();
        _wakeStt.SleepRequested += () => _orchestrator.SleepListening();
        _wakeStt.ConfirmationResolved += approved => _safety.ResolveConfirmation(approved, false, p => _state.PendingConfirmation = p, _tts.Stop);
        _wakeStt.WakeDetected += SyncStatusPillNow;
        _wakeStt.SpeculativeTargetDetected += t => _orchestrator.HandleSpeculativeTarget(t);
        _wakeStt.PerceptionWarmupRequested += p => _orchestrator.WarmTurn1Perception(p);
        _wakeStt.SpeculativeDraftRequested += (d, open) => _orchestrator.StartSpeculativeDraft(d, open);
        _wakeStt.SpeculativeDraftCancelled += () => _orchestrator.CancelSpeculativeDraft();
        _wakeStt.LiveScrollDetected += c => _orchestrator.PerformLiveScroll(c);
        _wakeStt.LiveDictationStarted += t => _orchestrator.StartLiveDictation(t);
        _wakeStt.LiveDictationDelta += d => _orchestrator.AppendLiveDictationDelta(d);
        _wakeStt.LiveDictationFinished += () => _orchestrator.FinishLiveDictation();
        _wakeStt.SmartDictationCommitted += c => _orchestrator.HandleSmartDictation(c);
        _wakeStt.SessionSlept += OnSessionSlept;
        _wakeStt.SpeechOnsetPrewarm += () => _orchestrator.PrewarmActiveProvider();
        _wakeStt.MicFailureReported += _ => { _settings.RefreshMicStatus(); _tray?.Refresh(); SyncStatusPillNow(); };
        _wakeStt.MicFailureCleared += () => { _settings.RefreshMicStatus(); _tray?.Refresh(); SyncStatusPillNow(); };
        _capture.CaptureFailed += d => _wakeStt.ReportMicFailure(d);
        _capture.CaptureRecovered += () => _wakeStt.ClearMicFailure();

        _platform.Input.DoubleEscapeAbort += OnKeyboardAbort;
        _platform.Input.ManualWakeHotkey += () => _topBar.ToggleTypingMode();
        _platform.Input.HumanMouseOverride += () => _orchestrator.PauseForUserTakeover();
        _platform.Input.CursorGlideFrame += pt => _state.ShowAgentCursor(pt, autoHideAfter: 0.70);
        _platform.Input.PushToTalkDown += () => _wakeStt.BeginPushToTalkCapture();
        _platform.Input.PushToTalkUp += () => _wakeStt.EndPushToTalkCapture();
        _platform.Input.UserClickObserved += pt => _guide.HandleUserClick(pt);

        _sessionEvents.LockChanged += locked =>
        {
            _isLocked = locked;
            if (locked) PauseForLock("screen locked");
            else ResumeAfterLock();
        };
        _sessionEvents.SleepChanged += sleeping =>
        {
            if (sleeping) PauseForLock("system sleep");
            else ResumeAfterLock();
        };
        _ = _sessionEvents.StartAsync();

        if (_channel is not null) _channel.CommandReceived += OnChannelCommand;

        _state.IsEarlybirdAvailable = EarlybirdLocalStt.IsAvailableOnDisk();
        _state.IsParakeetInstalled = _parakeet.IsModelDownloaded;
        _state.IsSileroVadInstalled = _silero.IsModelCachedOnDisk;
        _platform.Input.UpdateHotkeys(_state.CommandBarHotkey, _state.AbortHotkey, _state.PushToTalkTrigger);
        try { _platform.Input.StartHardwareMonitor(); } catch (Exception ex) { _state.AppendLog($"Input monitor error: {ex.Message}"); }
        OpenAIClient.Shared.UseFastMode = _state.UseOpenAIFastMode;
        _silero.SetEnabled(_state.UseSileroVad);
        if (_state.UseSileroVad) { try { _silero.WarmLoadIfCached(); } catch { } }

        RefreshPermissions();
        if (ListeningPersistencePolicy.ShouldRunWakeListener(_state.ListeningEnabled, _state.IsListeningPausedForLock, _state.Permissions.Microphone) && !_capture.IsRunning)
            StartWakeListener();

        SyncLiveVisionBuffer();
        _topBar.SyncNow();
        _pollTimer.Start();
        _updateTimer.Start();
        try { LocalScheduler.Shared.CheckDueItemsNow(); } catch { }
        if (_platform.Problem is { } problem) _state.AppendLog($"Platform: {problem}");
        _state.AppendLog($"Benson for Linux started: {_platform.Session.Describe()}, input {_platform.Input.BackendName}, capture {_platform.Vision.SourceName}.");

        if (!_state.HasUsablePrimaryProvider || !_state.HasCompletedOnboarding)
            DispatcherTimer.RunOnce(() => _settings.ShowTab(0), TimeSpan.FromMilliseconds(300));
    }

    private SettingsHost BuildSettingsHost() => new(
        State: _state,
        Secrets: _secrets,
        Memory: _memory,
        Devices: _audioDevices,
        PlatformSummary: PlatformSummary,
        Capabilities: Capabilities,
        DiagnosticsText: DiagnosticsText,
        CopyToClipboard: text => _platform.Tools.SetClipboard(text),
        OpenCommandBar: () => _topBar.EnterTypingMode(),
        SetListening: SetListening,
        NewSession: () =>
        {
            _orchestrator.ClearSession();
            _state.ShowReply("Started a new session.", autoHideAfter: 2.0, speak: false);
        },
        DownloadParakeet: () => _ = DownloadParakeetAsync(),
        RemoveParakeet: () => _ = RemoveParakeetAsync(),
        RetryMicrophone: () => _wakeStt.RetryMicrophone(),
        MicFailure: () => _wakeStt.LastMicFailureDetail,
        LaunchAtLogin: () => Autostart.IsEnabled,
        SetLaunchAtLogin: Autostart.SetEnabled,
        UpdatesInstallWhenIdle: !_platform.Session.IsWayland,
        InstallGnomeShortcuts: async () => (await GnomeShortcuts.InstallAsync(Environment.ProcessPath ?? "benson").ConfigureAwait(false)).Detail,
        RefusedShortcuts: RefusedShortcutsText,
        PreviewVoice: () => _tts.Speak("Hi, I'm Benson. This is how replies will sound.", DarianVoiceChoice.Pico, false, _wakeStt.SetOutputSpeechMuted),
        Quit: RequestQuit);

    public string PlatformSummary()
    {
        var s = _platform.Session;
        string text = $"Session: {s.Describe()}. Input: {_platform.Input.BackendName}. Screen: {_platform.Vision.SourceName}.";
        if (_platform.Problem is { } p) text += $" Problem: {p}";
        return text;
    }

    public IReadOnlyList<(string Key, string Value)> Capabilities()
    {
        var s = _platform.Session;
        return
        [
            ("Clicking and typing", _platform.Input.IsAvailable ? _platform.Input.BackendName : "Unavailable"),
            ("Screen capture", _platform.Vision.HasPermission ? _platform.Vision.SourceName : "Unavailable"),
            ("App controls", _platform.Accessibility.HasPermission ? "AT-SPI" : "Unavailable (AT-SPI bus not running)"),
            ("Global shortcuts", _platform.Input.MonitorName ?? (s.IsWayland ? "Desktop shortcuts (see Shortcuts)" : "Unavailable")),
            ("Stop on mouse move, Esc twice", _platform.Input.HasGlobalMonitor ? "On" : "Not available on Wayland"),
            ("Key storage", _secrets.Keyring.IsAvailable() ? "Secret Service keyring" : "No keyring found"),
            ("Text recognition (OCR)", TesseractOcr.IsAvailable ? "tesseract" : "Not installed (sudo apt install tesseract-ocr)"),
            ("Spoken replies", LinuxTtsPlayer.IsAvailable ? LinuxTtsPlayer.EngineName : "Not installed (speech-dispatcher)"),
            ("Screen recording", _platform.Recorder.IsAvailable ? "ffmpeg" : "Needs ffmpeg on X11"),
            ("Overlay drawings", _overlays?.IsEnabled == true ? "On" : "Needs a compositor")
        ];
    }

    private string RefusedShortcutsText()
    {
        var refused = _platform.Input.RefusedHotkeys;
        if (refused.Count == 0)
            return _platform.Input.MonitorName is null ? "Global shortcuts are not available in this session; use desktop shortcuts below." : string.Empty;
        var names = refused.Select(r => r == HotkeyId.CommandBar ? $"{_state.CommandBarHotkey.DisplayName()} (command bar)" : "the stop shortcut");
        return $"Another app already uses {string.Join(" and ", names)}. Benson still sees it, but so does that app. Pick another shortcut.";
    }

    private string DiagnosticsText()
    {
        var perms = _state.Permissions;
        var snapshot = new DiagnosticsSnapshot(
            AppVersion: typeof(LinuxBensonApplication).Assembly.GetName().Version?.ToString(3) ?? BensonInfo.Version,
            Build: "linux",
            OsVersion: $"{Environment.OSVersion.VersionString}; {_platform.Session.Describe()}",
            Settings:
            [
                ("Provider", _state.ProviderChoice.DisplayName()),
                ("Speech", _state.SttMode.ShortLabel()),
                ("Wake word", _state.WakeWord),
                ("Privacy Shield", _state.EnablePrivacyShield ? "on" : "off"),
                ("Listening", _state.IsWakeListeningEnabled ? "on" : "off")
            ],
            Models: [("Anthropic", _state.AnthropicFastModel), ("OpenAI", _state.OpenAIFastModel), ("OpenRouter", _state.OpenRouterModelId)],
            Permissions: Capabilities().Concat([("Microphone", perms.Microphone ? "ok" : "unavailable")]).ToList(),
            Timings: [],
            LastError: _state.LastErrorMessage,
            RecentLog: _state.GetRecentLog().TakeLast(40).ToList(),
            Memory: ProcessMemoryDiagnostics.CaptureRows());
        return DiagnosticsReport.Render(snapshot);
    }

    // ---------------- events ----------------

    private void OnChannelCommand(string command)
    {
        Dispatcher.UIThread.Post(() =>
        {
            switch (command)
            {
                case "command-bar": _topBar.ToggleTypingMode(); break;
                case "stop": _orchestrator.EmergencyStop(); break;
                case "settings": _settings.ShowTab(0); break;
                case "toggle-listening": SetListening(!_state.IsWakeListeningEnabled); break;
                case "quit": RequestQuit(); break;
                case "show": _topBar.EnterTypingMode(); break;
            }
        });
    }

    private void OnKeyboardAbort()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!KeyboardAbortPolicy.ShouldAct(CurrentWork())) return;
            _topBar.ExitTypingMode(restoreFocus: false);
            _orchestrator.EmergencyStop();
        });
    }

    private void OnReplySpeak(string text, bool allowBargeIn)
    {
        var voice = _state.VoiceReplyChoice;
        if (voice == DarianVoiceChoice.Off) return;
        _tts.Speak(text, voice, allowBargeIn, _wakeStt.SetOutputSpeechMuted, _wakeStt.SetTtsBargeInActive);
    }

    private void OnSessionSlept()
    {
        _platform.Vision.StopLiveBuffer();
        _orchestrator.ClearSessionOnSleep();
        _lastLiveBufferKey = string.Empty;
        SyncParakeetResidency();
        SyncStatusPillNow();
    }

    private void OnStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppState.Phase):
                _platform.Vision.SetActingHighFps(_state.Phase == JarvisPhase.Acting);
                _tray?.Refresh();
                break;
            case nameof(AppState.IsWakeListeningEnabled):
            case nameof(AppState.ListeningEnabled):
            case nameof(AppState.IsListeningPausedForLock):
                _tray?.Refresh();
                break;
            case nameof(AppState.SelectedAudioInputDeviceId):
            case nameof(AppState.PreferBuiltInMicOverBluetooth):
                _wakeStt.ConfigureInputDevice(_state.SelectedAudioInputDeviceId, _state.PreferBuiltInMicOverBluetooth);
                _wakeStt.ApplyInputDevicePreferenceChange();
                break;
            case nameof(AppState.IsSessionAwake):
                _tray?.Refresh();
                SyncLiveVisionBuffer();
                SyncParakeetResidency();
                break;
            case nameof(AppState.EnablePrivacyShield):
            case nameof(AppState.ExcludedPrivacyApps):
            {
                var excluded = _state.ExcludedAppNameSet();
                _platform.Vision.UpdateExcludedApps(excluded);
                _platform.Accessibility.UpdateExcludedApps(excluded);
                SyncLiveVisionBuffer();
                break;
            }
            case nameof(AppState.UseSileroVad):
                _silero.SetEnabled(_state.UseSileroVad);
                if (_state.UseSileroVad) _silero.WarmLoadIfCached();
                _state.IsSileroVadInstalled = _silero.IsModelCachedOnDisk;
                break;
            case nameof(AppState.UseOpenAIFastMode):
                OpenAIClient.Shared.UseFastMode = _state.UseOpenAIFastMode;
                break;
            case nameof(AppState.CommandBarHotkey):
            case nameof(AppState.AbortHotkey):
            case nameof(AppState.PushToTalkTrigger):
                _platform.Input.UpdateHotkeys(_state.CommandBarHotkey, _state.AbortHotkey, _state.PushToTalkTrigger);
                _settings.RefreshShortcutStatus();
                break;
            case nameof(AppState.SttMode):
                if (!_state.SttMode.UsesEarlybirdTriggerWhenAvailable())
                    _ = _earlybird.UnloadFromMemoryAsync();
                _wakeStt.SyncSttMode();
                SyncParakeetResidency();
                break;
            case nameof(AppState.ParakeetModelChoice):
                _parakeetDownloadCts?.Cancel();
                _parakeet.SetActiveModelChoice(_state.ParakeetModelChoice);
                _state.IsParakeetDownloading = false;
                _state.ParakeetStatusNote = string.Empty;
                _state.IsParakeetInstalled = _parakeet.IsModelDownloaded;
                _lastParakeetShouldLoad = false;
                SyncParakeetResidency();
                _settings.RefreshVoicePack();
                break;
            case nameof(AppState.ParakeetStatusNote):
            case nameof(AppState.IsParakeetInstalled):
                _settings.RefreshVoicePack();
                break;
        }
    }

    private void Poll()
    {
        if (_disposed) return;
        if (_state.IsWakeListeningEnabled && !_state.IsListeningPausedForLock && !_capture.IsRunning && _state.Permissions.Microphone)
            StartWakeListener();
        try { _state.PopoverMetrics.MemoryMb = (int)(Process.GetCurrentProcess().WorkingSet64 / (1024 * 1024)); } catch { }
    }

    private void SetListening(bool enabled)
    {
        _wasListeningBeforeLock = false;
        _state.IsListeningPausedForLock = false;
        _state.ListeningEnabled = enabled;
        if (enabled) StartWakeListener();
        else _wakeStt.Stop();
        _tray?.Refresh();
        SyncStatusPillNow();
    }

    private void StartWakeListener()
    {
        try
        {
            _wakeStt.Start();
            _state.IsEarlybirdLoadedInRam = _earlybird.IsLoadedInRam;
        }
        catch (Exception ex)
        {
            _state.AppendLog($"Audio capture start failed: {ex.Message}");
        }
    }

    private void RefreshPermissions()
    {
        try
        {
            var perms = _platform.Tools.CheckPermissions();
            _state.Permissions = perms with
            {
                Accessibility = _platform.Accessibility.HasPermission,
                ScreenRecording = _platform.Vision.HasPermission && _platform.Input.IsAvailable
            };
        }
        catch
        {
            _state.Permissions = new PermissionStatus(Microphone: true, Accessibility: _platform.Accessibility.HasPermission, ScreenRecording: _platform.Vision.HasPermission);
        }
    }

    private void PauseForLock(string reason)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var decision = LockScreenListeningPolicy.EvaluatePause(_state.PauseListeningWhenLocked, _state.IsListeningPausedForLock, _capture.IsRunning, _state.IsSessionAwake, reason);
            if (!decision.ShouldPause) return;
            _wasListeningBeforeLock = decision.RememberWasListening;
            _state.IsListeningPausedForLock = true;
            if (decision.ShouldClearSessionAwake) _state.IsSessionAwake = false;
            if (decision.ShouldStopListening) { try { _wakeStt.Stop(); } catch { } }
            if (!string.IsNullOrEmpty(decision.LogMessage)) _state.AppendLog(decision.LogMessage);
            SyncStatusPillNow();
        });
    }

    private void ResumeAfterLock()
    {
        Dispatcher.UIThread.Post(() =>
        {
            try { LocalScheduler.Shared.CheckDueItemsNow(); } catch { }
            var decision = LockScreenListeningPolicy.EvaluateResume(_state.IsListeningPausedForLock, _isLocked, false, _wasListeningBeforeLock, _state.IsWakeListeningEnabled, _capture.IsRunning);
            if (!decision.ShouldResumeNow) return;
            if (decision.ShouldClearPausedFlag) _state.IsListeningPausedForLock = false;
            if (decision.ShouldRestartListening) StartWakeListener();
            _wasListeningBeforeLock = false;
            if (!string.IsNullOrEmpty(decision.LogMessage)) _state.AppendLog(decision.LogMessage);
            SyncStatusPillNow();
        });
    }

    private void SyncLiveVisionBuffer()
    {
        if (!_state.IsSessionAwake)
        {
            if (_lastLiveBufferKey.Length > 0)
            {
                _lastLiveBufferKey = string.Empty;
                _platform.Vision.StopLiveBuffer();
            }
            return;
        }
        string key = $"{(_state.EnablePrivacyShield ? _state.ExcludedPrivacyApps : string.Empty)}";
        if (_lastLiveBufferKey == key) return;
        _lastLiveBufferKey = key;
        _platform.Vision.StartLiveBuffer(false, 0, _state.ExcludedAppNameSet());
    }

    private void SyncParakeetResidency()
    {
        bool shouldLoad = _state.IsSessionAwake && _state.SttMode is STTProviderMode.Parakeet or STTProviderMode.Earlybird && _parakeet.IsModelDownloaded;
        if (shouldLoad == _lastParakeetShouldLoad) return;
        _lastParakeetShouldLoad = shouldLoad;
        if (shouldLoad) _ = _parakeet.WarmLoadIfInstalledAsync();
        else _ = _parakeet.UnloadFromMemoryAsync();
    }

    private async Task DownloadParakeetAsync()
    {
        if (_state.IsParakeetDownloading) return;
        var choice = _state.ParakeetModelChoice;
        var cts = new CancellationTokenSource();
        Interlocked.Exchange(ref _parakeetDownloadCts, cts)?.Cancel();
        _parakeet.SetActiveModelChoice(choice);
        _state.IsParakeetDownloading = true;
        _state.ParakeetStatusNote = $"Downloading {choice.ShortName()} ({choice.ApproxDownloadLabel()})\u2026";
        if (_state.UseSileroVad && !_silero.IsModelCachedOnDisk)
            _ = _silero.DownloadAndLoadAsync(new Progress<string>(m => _state.AppendLog($"Silero VAD: {m}")));
        try
        {
            var progress = new Progress<string>(m => { if (!cts.IsCancellationRequested) _state.ParakeetStatusNote = m; });
            bool ok = await _parakeet.DownloadModelAsync(progress, cts.Token).ConfigureAwait(false);
            if (!cts.IsCancellationRequested)
            {
                _state.IsParakeetInstalled = _parakeet.IsModelDownloaded;
                _state.ParakeetStatusNote = ok ? $"{choice.ShortName()} installed." : $"{choice.ShortName()} download failed.";
                if (ok) SyncParakeetResidency();
            }
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested) _state.ParakeetStatusNote = $"Download failed: {ex.Message}";
        }
        finally
        {
            _state.IsParakeetDownloading = false;
        }
    }

    private async Task RemoveParakeetAsync()
    {
        try
        {
            await _parakeet.UnloadFromMemoryAsync().ConfigureAwait(false);
            _parakeet.RemoveDownloadedModel();
            _lastParakeetShouldLoad = false;
            _state.IsParakeetInstalled = false;
            _state.ParakeetStatusNote = "Voice pack removed.";
        }
        catch (Exception ex)
        {
            _state.ParakeetStatusNote = $"Remove failed: {ex.Message}";
        }
    }

    private async Task StopRecordingAsync()
    {
        var path = await _platform.Recorder.StopRecordingAsync().ConfigureAwait(false);
        _state.IsScreenRecording = false;
        _state.ScreenRecordingCountdown = null;
        if (!string.IsNullOrEmpty(path)) _state.ShowReply($"Saved recording: {System.IO.Path.GetFileName(path)}", autoHideAfter: 3.5);
        SyncStatusPillNow();
    }

    private void AskAboutUpdates()
    {
        _updateQuestion = new UpdateQuestionWindow(_state);
        _updateQuestion.Closed += (_, _) => _updateQuestion = null;
        _updateQuestion.Show();
    }

    /// <summary>What Benson is doing, for the update that waits until it is doing nothing.</summary>
    private UpdateActivity CurrentActivity() => new(
        CurrentWork(),
        IsSessionAwake: _state.IsSessionAwake,
        IsWatching: _state.ActiveWatcherSummary is not null,
        IsDownloading: _state.IsParakeetDownloading,
        IsWindowOpen: _settings.IsVisible || _updateQuestion is not null,
        IsLocked: _isLocked);

    private KeyboardAbortActivity CurrentWork() => new(
        Phase: _state.Phase,
        HasRunningTask: _orchestrator.HasRunningTask,
        HasPendingConfirmation: _state.PendingConfirmation is not null,
        IsSpeaking: _tts.IsSpeaking,
        IsCommandBarVisible: _topBar.IsTypingMode,
        IsGuideActive: _guide.IsActive,
        IsRecording: _platform.Recorder.IsRecording,
        IsReplyStreaming: _state.IsReplyStreaming,
        IsPausedByUserTakeover: _orchestrator.IsPausedByUser || _state.PausedByUserTakeover);

    // ---------------- IOverlayHost ----------------

    public void CloseSettingsPopover() => Dispatcher.UIThread.Post(() => { if (_settings.IsVisible && !_settings.IsActive) _settings.Hide(); });
    public void RecordCommandHistory(string command) => _topBar.RecordCommandHistory(command);
    public Task<T> WithStatusPillDodgeAsync<T>(PointD globalPoint, Func<Task<T>> action) => _topBar.WithTemporaryDodgeAsync(globalPoint, action);
    public void SyncStatusPillNow() => _topBar?.SyncNow();

    public void RunOnUiThread(Action action)
    {
        if (_disposed) return;
        if (Dispatcher.UIThread.CheckAccess()) action();
        else Dispatcher.UIThread.Post(action);
    }

    public void ShowSettingsWindow() => _settings.ShowTab(0);
    public void ToggleCommandBar() => _topBar.ToggleTypingMode();
    public void ToggleSettings() => _settings.ToggleWindow();
    public void Stop() => _orchestrator.EmergencyStop();
    public void NewSession()
    {
        _orchestrator.ClearSession();
        _state.ShowReply("Started a new session.", autoHideAfter: 2.0, speak: false);
    }
    public void ToggleListening() => SetListening(!_state.IsWakeListeningEnabled);
    public string? MicFailure => _wakeStt.LastMicFailureDetail;

    public void RequestQuit() => Dispatcher.UIThread.Post(() =>
    {
        if (Interlocked.Exchange(ref _shutdown, 1) != 0) return;
        _updater.OnQuit();
        Dispose();
        Program.IsQuitting = true;
        _lifetime.Shutdown(0);
    });

    // ---------------- IOwnWindowsProvider ----------------

    public IReadOnlyList<RectD> OwnWindowRects()
    {
        try
        {
            return Dispatcher.UIThread.InvokeAsync(() =>
            {
                var list = new List<RectD>();
                if (_topBar.ScreenRect() is { } t) list.Add(t);
                if (_reply.ScreenRect() is { } r) list.Add(r);
                if (_settings.IsVisible)
                {
                    double s = _settings.Screens.Primary?.Scaling ?? 1.0;
                    list.Add(new RectD(_settings.Position.X, _settings.Position.Y, _settings.Bounds.Width * s, _settings.Bounds.Height * s));
                }
                return (IReadOnlyList<RectD>)list;
            }).GetTask().WaitAsync(TimeSpan.FromMilliseconds(500)).GetAwaiter().GetResult();
        }
        catch
        {
            return Array.Empty<RectD>();
        }
    }

    public async Task<IAsyncDisposable?> HideForCaptureAsync(CancellationToken ct)
    {
        if (!_overlays.IsEnabled) return null; // no compositor: the screenshot masks Benson's windows instead
        var hidden = await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var list = new List<Window>();
            foreach (var w in new Window[] { _topBar, _reply }.Concat(_overlays.Windows))
            {
                if (!w.IsVisible) continue;
                WindowHints.SetOpacity(w, 0);
                list.Add(w);
            }
            return list;
        });
        if (hidden.Count == 0) return null;
        await Task.Delay(45, ct).ConfigureAwait(false);
        return new RestoreOpacity(hidden);
    }

    private sealed class RestoreOpacity(List<Window> windows) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                foreach (var w in windows) WindowHints.SetOpacity(w, 1);
            });
        }
    }

    // ---------------- shutdown ----------------

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _pollTimer.Stop(); _updateTimer.Stop(); } catch { }
        try { _updater.Dispose(); } catch { }
        try { _updateQuestion?.Close(); } catch { }
        try { _wakeStt.Stop(); } catch { }
        try { _tts.Stop(); } catch { }
        try { _watcher.StopWatcher(silent: true); } catch { }
        try { _guide.Stop(completed: false); } catch { }
        try { _platform.Input.StopHardwareMonitor(); } catch { }
        try { _platform.Vision.StopLiveBuffer(); } catch { }
        try { _earlybird.StopAndSuppress(); } catch { }
        try { _tray?.Dispose(); } catch { }
        try { _topBar.DisposeBar(); } catch { }
        try { _reply.DisposeCard(); } catch { }
        try { _overlays.Dispose(); } catch { }
        try { _settings.DisposeWindow(); } catch { }
        try { _orchestrator.Dispose(); } catch { }
        try { _wakeStt.Dispose(); } catch { }
        try { _guide.Dispose(); } catch { }
        try { _watcher.Dispose(); } catch { }
        try { _silero.Dispose(); } catch { }
        try { _parakeet.Dispose(); } catch { }
        try { _cues.Dispose(); } catch { }
        try { _capture.Dispose(); } catch { }
        try { _sessionEvents.Dispose(); } catch { }
        try { _channel?.Dispose(); } catch { }
        try { _platform.Dispose(); } catch { }
        try { _state.FlushLogNow(); } catch { }
    }
}
