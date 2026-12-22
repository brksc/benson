using System.ComponentModel;
using System.Diagnostics;
using Benson.Core.Abstractions;
using Benson.Core.Audio;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.State;
using Benson.Core.Updates;
using Benson.Windows.Audio;
using Benson.Windows.Hands;
using Benson.Windows.Security;
using Microsoft.Win32;
using Wpf = System.Windows;
using WpfThreading = System.Windows.Threading;

namespace Benson.Windows.UI;

/// <summary>
/// Root application coordinator for Benson on Windows.
/// Owns lifecycle and wiring for all platform engines, Core controllers, overlays, settings window, and tray icon.
/// </summary>
public sealed class BensonApplication : IOverlayHost, IDisposable
{
    public const string SingleInstanceMutexName = @"Global\KenveroWorks.Benson.Windows";
    public const string FallbackSingleInstanceMutexName = @"Local\KenveroWorks.Benson.Windows";

    private readonly Wpf.Application _app;
    private readonly WpfThreading.Dispatcher _dispatcher;

    private readonly ISecretStore _secrets;
    private readonly AppState _state;
    private readonly SafetyGate _safety;
    private readonly ActionJournal _journal;
    private readonly JarvisMemoryStore _memory;
    private readonly EarlybirdLocalStt _earlybird;

    private readonly IAccessibilityEngine _ax;
    private readonly IInputInjector _input;
    private readonly IScreenVisionEngine _vision;
    private readonly IScreenRecorderEngine _recorder;
    private readonly ISystemToolsEngine _tools;
    private readonly WindowsWindowTextReader _windowTextReader;

    private readonly WindowsAudioInputDevices _audioDevices;
    private readonly IAudioCaptureService _capture;
    private readonly ISoundCuePlayer _cues;
    private readonly ITtsPlayer _tts;
    private readonly IWindowsSpeechEngine _windowsSpeech;
    private readonly IParakeetStt _parakeet;
    private readonly ISileroVad _silero;

    private readonly LocalWatcherManager _watcher;
    private readonly GuideModeController _guide;
    private readonly WakeAndSttController _wakeStt;
    private readonly JarvisOrchestrator _orchestrator;

    private readonly StatusPillWindow _statusPill;
    private readonly HudOverlayManager _hud;
    private readonly SettingsWindow _settings;
    private readonly TrayIconManager _tray;
    private OnboardingWindow? _onboarding;

    private readonly WpfThreading.DispatcherTimer _memoryPollTimer;
    private readonly WpfThreading.DispatcherTimer _drawingWatchTimer;
    private readonly WpfThreading.DispatcherTimer _updateCheckTimer;
    private readonly AutoUpdater _updater;
    private UpdateQuestionWindow? _updateQuestion;
    private WpfThreading.DispatcherTimer? _firstRunTimer;

    private string _lastLiveBufferKey = string.Empty;
    private bool _lastParakeetShouldLoad;
    private CancellationTokenSource? _parakeetDownloadCts;
    private CancellationTokenSource? _unlockRetryCts;
    private bool _wasListeningBeforeLock;
    private bool _isSessionLocked;
    private bool _hasStarted;
    private int _micPollTick;
    private int _shutdownStarted;
    private bool _disposed;

    public BensonApplication(Wpf.Application app)
    {
        _app = app ?? throw new ArgumentNullException(nameof(app));
        _dispatcher = app.Dispatcher;

        _secrets = new WindowsCredentialStore();
        _earlybird = EarlybirdLocalStt.Shared;
        bool earlybirdOnDisk = EarlybirdLocalStt.IsAvailableOnDisk();
        _state = new AppState(_secrets, earlybirdAvailable: earlybirdOnDisk);
        _safety = new SafetyGate();
        _journal = new ActionJournal();
        _memory = new JarvisMemoryStore();

        _ax = new WindowsAccessibilityEngine(_state.PopoverMetrics);
        _input = new WindowsInputInjector();
        ((WindowsAccessibilityEngine)_ax).UpdateExcludedApps(_state.ExcludedAppNameSet());
        ((WindowsInputInjector)_input).SetSecureInputProvider(() => _ax.IsSecureInputEnabled());
        _vision = new WindowsScreenVisionEngine();
        _recorder = new WindowsScreenRecorderEngine();
        _tools = new WindowsSystemToolsEngine(_ax, _input);
        _windowTextReader = new WindowsWindowTextReader(_ax, _tools, () => _state.EnableBrowserCdp, () => _state.CdpPort);

        _audioDevices = new WindowsAudioInputDevices();
        _capture = new WasapiAudioCaptureService(_state.AppendLog, _audioDevices);
        _cues = new WindowsSoundCuePlayer(_state);
        _tts = new WindowsDarianTtsPlayer();
        _windowsSpeech = new WindowsSpeechFallbackEngine();
        _parakeet = new SherpaParakeetStt(_state.AppendLog);
        _parakeet.SetActiveModelChoice(_state.ParakeetModelChoice);
        _silero = new SherpaSileroVad(_state.AppendLog);

        _watcher = new LocalWatcherManager(_state, _vision, _cues);
        _guide = new GuideModeController(_state, _vision, _cues, this);

        _wakeStt = new WakeAndSttController(
            _state,
            _secrets,
            _capture,
            _earlybird,
            _parakeet,
            _silero,
            _windowsSpeech,
            _cues,
            hasRunningTask: () => _orchestrator is { HasRunningTask: true });
        _wakeStt.ConfigureInputDevice(_state.SelectedAudioInputDeviceId, _state.PreferBuiltInMicOverBluetooth);
        _wakeStt.IsOpenMicHeldForMedia = () => _audioDevices.IsLikelyPlayingThroughSpeakers();

        _orchestrator = new JarvisOrchestrator(
            _state,
            _secrets,
            _safety,
            _journal,
            _memory,
            _watcher,
            _guide,
            _ax,
            _input,
            _vision,
            _recorder,
            _tools,
            _parakeet,
            _earlybird,
            _tts,
            _cues,
            this,
            _wakeStt.ConsumeLatestCommandWav,
            _wakeStt.ResetForConfirmation,
            _wakeStt.MarkEmergencyStop,
            _wakeStt.ResetOpenSessionIdleTimer,
            _wakeStt.ForceSleep,
            _wakeStt.SetOutputSpeechMuted,
            _wakeStt.SetTtsBargeInActive);
        _orchestrator.WindowTextReader = _windowTextReader;

        _statusPill = new StatusPillWindow(
            _state,
            _guide,
            hasRunningTask: () => _orchestrator.HasRunningTask,
            onEmergencyStop: () => _orchestrator.EmergencyStop(),
            onStopRecording: () => _ = StopScreenRecordingAsync(),
            onUndoLastTask: () => _ = _orchestrator.UndoLastTaskAsync(),
            onFocusPipTab: tabId =>
            {
                if (!string.IsNullOrEmpty(tabId))
                    _ = _tools.CdpFocusTabAsync(_state.CdpPort, tabId);
            },
            onResolveConfirmation: (approved, allowSession) =>
                _safety.ResolveConfirmation(approved, allowSession, p => _state.PendingConfirmation = p, _tts.Stop),
            onResumeFromPause: () => _orchestrator.ResumeFromUserPause(),
            // Typing happens inside the top bar itself, as on the Mac.
            onSubmitCommand: cmd =>
            {
                _wakeStt.CancelPendingCaptureForExternalCommand();
                _orchestrator.HandleUserCommand(cmd, fromOpenSession: false);
            },
            onSteerCommand: note => _orchestrator.InjectSteeringNote(note, fromOpenSession: false),
            onVoiceTap: () => _wakeStt.TriggerManualListen(),
            onEndOpenSession: () => _wakeStt.EndOpenSessionNow(),
            onTypingShownCue: () => _cues.Play(SoundCue.Wake));

        _hud = new HudOverlayManager(_state, _guide, _dispatcher);

        _settings = new SettingsWindow(
            _state,
            _secrets,
            _memory,
            _tools,
            _tts,
            _vision,
            isEarlybirdAvailable: () => EarlybirdLocalStt.IsAvailableOnDisk(),
            onOpenCommandBar: () => _statusPill.EnterTypingMode(),
            onToggleWakeListening: enabled =>
            {
                CancelUnlockRetry();
                _wasListeningBeforeLock = false;
                _state.IsListeningPausedForLock = false;
                if (enabled) StartWakeListenerSafe();
                else _wakeStt.Stop();
                _tray?.UpdatePhase(_state.Phase, _state.IsWakeListeningEnabled, _state.IsSessionAwake);
            },
            onNewSession: () =>
            {
                _orchestrator.ClearSession();
                _state.ShowReply("Started a new session.", autoHideAfter: 2.0, speak: false);
            },
            onRunCommand: cmd =>
            {
                _wakeStt.CancelPendingCaptureForExternalCommand();
                _orchestrator.HandleUserCommand(cmd, fromOpenSession: false);
            },
            onEmergencyStop: () => _orchestrator.EmergencyStop(),
            onDownloadParakeet: () => _ = DownloadParakeetAsync(),
            onRemoveParakeet: () => _ = RemoveParakeetAsync(),
            onDownloadSileroVad: () => _ = DownloadSileroVadAsync(),
            onRefreshPermissions: RefreshPermissionsAndMemory,
            onQuit: RequestQuit,
            onTryDemo: StartOfflineDemo,
            onRerunSetup: () => ShowOnboardingWindow(startStep: 0),
            audioInputDevices: _audioDevices,
            getMicFailureDetail: () => _wakeStt.LastMicFailureDetail,
            onRetryMicrophone: () => _wakeStt.RetryMicrophone());

        _tray = new TrayIconManager(
            _state,
            onToggleSettings: () => _settings.ToggleWindow(),
            onShowCommandBar: () =>
            {
                _settings.HideWindow();
                _statusPill.EnterTypingMode();
            },
            onEmergencyStop: () => _orchestrator.EmergencyStop(),
            onNewSession: () =>
            {
                _orchestrator.ClearSession();
                _state.ShowReply("Started a new session.", autoHideAfter: 2.0, speak: false);
            },
            onQuit: RequestQuit,
            dispatcher: _dispatcher);

        _memoryPollTimer = new WpfThreading.DispatcherTimer(WpfThreading.DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromSeconds(3)
        };
        _memoryPollTimer.Tick += (_, _) =>
        {
            if (_disposed) return;
            if (_settings.IsVisible)
            {
                SampleWorkingSetMb();
                _state.IsEarlybirdLoadedInRam = _earlybird.IsLoadedInRam;
                _state.IsParakeetLoadedInRam = _parakeet.IsLoadedInRam;
                _state.IsSileroVadLoaded = _silero.IsReadyForAudioTap;
            }
            if (_hasStarted && _state.IsWakeListeningEnabled && !_state.IsListeningPausedForLock && !_capture.IsRunning && !_state.Permissions.Microphone)
            {
                _micPollTick++;
                if (_micPollTick % 3 == 0)
                {
                    try
                    {
                        var perms = _tools.CheckPermissions();
                        if (perms.Microphone)
                        {
                            _state.Permissions = perms with
                            {
                                Accessibility = _ax.HasPermission && perms.Accessibility,
                                ScreenRecording = _vision.HasPermission && perms.ScreenRecording
                            };
                            StartWakeListenerSafe();
                        }
                    }
                    catch { }
                }
            }
            else
            {
                _micPollTick = 0;
            }
        };

        _drawingWatchTimer = new WpfThreading.DispatcherTimer(WpfThreading.DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(350)
        };
        _drawingWatchTimer.Tick += (_, _) =>
        {
            if (_disposed || _state.Drawings.Count == 0)
            {
                _drawingWatchTimer.Stop();
                return;
            }
            try
            {
                _state.HandleForegroundAppChanged(_ax.GetFrontmostApp().Pid, ownPid: Environment.ProcessId);
            }
            catch { }
        };

        _updater = new AutoUpdater(
            _state,
            new AutoUpdaterOptions { CurrentVersion = Program.Version, Windows = true },
            CurrentActivity,
            RequestQuit,
            AskAboutUpdates,
            _state.AppendLog);
        _updateCheckTimer = new WpfThreading.DispatcherTimer(WpfThreading.DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromSeconds(30)
        };
        _updateCheckTimer.Tick += (_, _) =>
        {
            if (!_disposed)
                _updater.Tick();
        };

        WireEvents();
    }

    public void Start()
    {
        if (_disposed) return;

        _state.IsEarlybirdAvailable = EarlybirdLocalStt.IsAvailableOnDisk();
        _state.IsEarlybirdLoadedInRam = _earlybird.IsLoadedInRam;
        _state.IsParakeetInstalled = _parakeet.IsModelDownloaded;
        _state.IsParakeetLoadedInRam = _parakeet.IsLoadedInRam;
        _state.IsSileroVadInstalled = _silero.IsModelCachedOnDisk;
        _state.IsSileroVadLoaded = _silero.IsReadyForAudioTap;

        _input.UpdateHotkeys(_state.CommandBarHotkey, _state.AbortHotkey, _state.PushToTalkTrigger);
        try { _input.StartHardwareMonitor(); }
        catch (Exception ex) { _state.AppendLog($"Hardware monitor error: {ex.Message}"); }

        OpenAIClient.Shared.UseFastMode = _state.UseOpenAIFastMode;
        _silero.SetEnabled(_state.UseSileroVad);
        if (_state.UseSileroVad)
        {
            try { _silero.WarmLoadIfCached(); } catch { }
            _state.IsSileroVadLoaded = _silero.IsReadyForAudioTap;
        }

        RefreshPermissionsAndMemory();
        _hasStarted = true;

        if (ListeningPersistencePolicy.ShouldRunWakeListener(
                _state.ListeningEnabled,
                _state.IsListeningPausedForLock,
                _state.Permissions.Microphone)
            && !_capture.IsRunning)
        {
            StartWakeListenerSafe();
        }

        _tray.UpdatePhase(_state.Phase, _state.IsWakeListeningEnabled && !_state.IsListeningPausedForLock, _state.IsSessionAwake);
        _tray.RefreshMenuLabels();
        SyncLiveVisionBuffer();
        _memoryPollTimer.Start();
        _updateCheckTimer.Start();
        try { LocalScheduler.Shared.CheckDueItemsNow(); } catch { }

        bool needsProvider = !_state.HasUsablePrimaryProvider;
        bool needsVoicePack = AppState.NeedsVoicePack(
            _state.SttMode,
            _state.IsParakeetInstalled,
            _state.IsSileroVadInstalled,
            _state.UseSileroVad);
        int? onboardingStep = AppState.AutoPresentOnboardingStep(_state.HasCompletedOnboarding, needsProvider, needsVoicePack);
        if (!_state.HasCompletedOnboarding && !needsProvider && !needsVoicePack)
        {
            _state.HasCompletedOnboarding = true;
        }
        if (onboardingStep is { } stepToOpen || needsProvider)
        {
            int? capturedStep = onboardingStep;
            _firstRunTimer = new WpfThreading.DispatcherTimer(WpfThreading.DispatcherPriority.Normal, _dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(250)
            };
            _firstRunTimer.Tick += (_, _) =>
            {
                _firstRunTimer.Stop();
                _firstRunTimer = null;
                if (_disposed) return;
                if (capturedStep is { } step) ShowOnboardingWindow(step);
                else if (!_state.HasUsablePrimaryProvider) ShowSettingsWindow();
            };
            _firstRunTimer.Start();
        }

    }

    private void WireEvents()
    {
        _state.RegionLuminanceSampler = rect => _vision.RegionLuminance(rect);
        _state.GetFrontmostPid = () => { try { return _ax.GetFrontmostApp().Pid; } catch { return 0; } };
        _state.DrawingsChanged += OnDrawingsChanged;
        _state.ReplySpeakRequested += OnReplySpeakRequested;
        _state.VoiceReplyDisabled += OnVoiceReplyDisabled;
        _state.PropertyChanged += OnAppStatePropertyChanged;

        // WakeAndSttController hooks & events
        _wakeStt.IsTtsSpeaking = () => _tts.IsSpeaking;
        _wakeStt.StopTtsRequested = _tts.Stop;
        _wakeStt.GetFrontmostApp = () => _ax.GetFrontmostApp();
        _wakeStt.GetMemorySnippet = () => _memory.LoadPromptSnippet();
        _wakeStt.LiveDictationAcceptCheck = _ =>
        {
            if (_ax.IsSecureInputEnabled()) return false;
            var front = _ax.GetFrontmostApp();
            if (PrivacyAppPolicy.IsSystemSecurityOrSelf(front.ProcessName, front.Pid) ||
                PrivacyAppPolicy.IsSystemSecurityOrSelf(front.AppName, front.Pid) ||
                PrivacyAppPolicy.IsPrivacyBlocked(front.AppName, front.ProcessName, _state.ExcludedAppNameSet()))
            {
                return false;
            }
            return !SafetyGate.TerminalAndScriptingApps.Contains(PrivacyAppPolicy.NormalizeProcessName(front.AppName))
                   && !SafetyGate.TerminalAndScriptingApps.Contains(PrivacyAppPolicy.NormalizeProcessName(front.ProcessName));
        };

        _wakeStt.CommandCommitted += OnCommandCommitted;
        _wakeStt.SteeringNoteReceived += OnSteeringNoteReceived;
        _wakeStt.EmergencyStopRequested += OnVoiceEmergencyStop;
        _wakeStt.SleepRequested += OnVoiceSleepRequested;
        _wakeStt.ConfirmationResolved += OnVoiceConfirmationResolved;
        _wakeStt.WakeDetected += OnWakeDetected;
        _wakeStt.SpeculativeTargetDetected += OnSpeculativeTargetDetected;
        _wakeStt.PerceptionWarmupRequested += OnPerceptionWarmupRequested;
        _wakeStt.SpeculativeDraftRequested += OnSpeculativeDraftRequested;
        _wakeStt.SpeculativeDraftCancelled += OnSpeculativeDraftCancelled;
        _wakeStt.LiveScrollDetected += OnLiveScrollDetected;
        _wakeStt.LiveDictationStarted += OnLiveDictationStarted;
        _wakeStt.LiveDictationDelta += OnLiveDictationDelta;
        _wakeStt.LiveDictationFinished += OnLiveDictationFinished;
        _wakeStt.SmartDictationCommitted += OnSmartDictationCommitted;
        _wakeStt.SessionSlept += OnSessionSlept;
        _wakeStt.SpeechOnsetPrewarm += OnSpeechOnsetPrewarm;
        _wakeStt.MicFailureReported += OnMicFailureReported;
        _wakeStt.MicFailureCleared += OnMicFailureCleared;

        if (_capture is WasapiAudioCaptureService wasapi)
        {
            wasapi.CaptureFailed += OnCaptureFailed;
            wasapi.CaptureRecovered += OnCaptureRecovered;
        }

        // IInputInjector events
        _input.DoubleEscapeAbort += OnDoubleEscapeAbort;
        _input.ManualWakeHotkey += OnManualWakeHotkey;
        _input.HumanMouseOverride += OnHumanMouseOverride;
        _input.CursorGlideFrame += OnCursorGlideFrame;
        _input.PushToTalkDown += OnPushToTalkDown;
        _input.PushToTalkUp += OnPushToTalkUp;
        _input.UserClickObserved += OnUserClickObserved;

        // Local watcher, scheduler & OS lifecycle events
        _watcher.TriggeredCommandWithTrust += OnWatcherTriggeredCommandWithTrust;
        LocalScheduler.Shared.ItemFired += OnScheduledItemFired;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
    }

    private void UnwireEvents()
    {
        _state.RegionLuminanceSampler = null;
        _state.GetFrontmostPid = null;
        _state.DrawingsChanged -= OnDrawingsChanged;
        _state.ReplySpeakRequested -= OnReplySpeakRequested;
        _state.VoiceReplyDisabled -= OnVoiceReplyDisabled;
        _state.PropertyChanged -= OnAppStatePropertyChanged;

        _wakeStt.IsTtsSpeaking = null;
        _wakeStt.StopTtsRequested = null;
        _wakeStt.GetFrontmostApp = null;
        _wakeStt.GetMemorySnippet = null;
        _wakeStt.LiveDictationAcceptCheck = null;
        _wakeStt.IsOpenMicHeldForMedia = null;

        _wakeStt.CommandCommitted -= OnCommandCommitted;
        _wakeStt.SteeringNoteReceived -= OnSteeringNoteReceived;
        _wakeStt.EmergencyStopRequested -= OnVoiceEmergencyStop;
        _wakeStt.SleepRequested -= OnVoiceSleepRequested;
        _wakeStt.ConfirmationResolved -= OnVoiceConfirmationResolved;
        _wakeStt.WakeDetected -= OnWakeDetected;
        _wakeStt.SpeculativeTargetDetected -= OnSpeculativeTargetDetected;
        _wakeStt.PerceptionWarmupRequested -= OnPerceptionWarmupRequested;
        _wakeStt.SpeculativeDraftRequested -= OnSpeculativeDraftRequested;
        _wakeStt.SpeculativeDraftCancelled -= OnSpeculativeDraftCancelled;
        _wakeStt.LiveScrollDetected -= OnLiveScrollDetected;
        _wakeStt.LiveDictationStarted -= OnLiveDictationStarted;
        _wakeStt.LiveDictationDelta -= OnLiveDictationDelta;
        _wakeStt.LiveDictationFinished -= OnLiveDictationFinished;
        _wakeStt.SmartDictationCommitted -= OnSmartDictationCommitted;
        _wakeStt.SessionSlept -= OnSessionSlept;
        _wakeStt.SpeechOnsetPrewarm -= OnSpeechOnsetPrewarm;
        _wakeStt.MicFailureReported -= OnMicFailureReported;
        _wakeStt.MicFailureCleared -= OnMicFailureCleared;

        if (_capture is WasapiAudioCaptureService wasapi)
        {
            wasapi.CaptureFailed -= OnCaptureFailed;
            wasapi.CaptureRecovered -= OnCaptureRecovered;
        }

        _input.DoubleEscapeAbort -= OnDoubleEscapeAbort;
        _input.ManualWakeHotkey -= OnManualWakeHotkey;
        _input.HumanMouseOverride -= OnHumanMouseOverride;
        _input.CursorGlideFrame -= OnCursorGlideFrame;
        _input.PushToTalkDown -= OnPushToTalkDown;
        _input.PushToTalkUp -= OnPushToTalkUp;
        _input.UserClickObserved -= OnUserClickObserved;

        _watcher.TriggeredCommandWithTrust -= OnWatcherTriggeredCommandWithTrust;
        LocalScheduler.Shared.ItemFired -= OnScheduledItemFired;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
    }

    // WakeAndSttController handlers
    private void OnCommandCommitted(string command, bool fromOpenSession) => _orchestrator.HandleUserCommand(command, fromOpenSession);
    private void OnSteeringNoteReceived(string note, bool fromOpenSession) => _orchestrator.InjectSteeringNote(note, fromOpenSession);
    private void OnVoiceEmergencyStop() => _orchestrator.EmergencyStop();
    private void OnVoiceSleepRequested() => _orchestrator.SleepListening();
    private void OnVoiceConfirmationResolved(bool approved) => _safety.ResolveConfirmation(approved, allowSession: false, p => _state.PendingConfirmation = p, _tts.Stop);
    private void OnWakeDetected() => SyncStatusPillNow();
    private void OnSpeculativeTargetDetected(SpeculativeTarget target) => _orchestrator.HandleSpeculativeTarget(target);
    private void OnPerceptionWarmupRequested(string partial) => _orchestrator.WarmTurn1Perception(partial);
    private void OnSpeculativeDraftRequested(string draft, bool fromOpenSession) => _orchestrator.StartSpeculativeDraft(draft, fromOpenSession);
    private void OnSpeculativeDraftCancelled() => _orchestrator.CancelSpeculativeDraft();
    private void OnLiveScrollDetected(LiveScrollCommand cmd) => _orchestrator.PerformLiveScroll(cmd);
    private void OnLiveDictationStarted(string? targetBox) => _orchestrator.StartLiveDictation(targetBox);
    private void OnLiveDictationDelta(string delta) => _orchestrator.AppendLiveDictationDelta(delta);
    private void OnLiveDictationFinished() => _orchestrator.FinishLiveDictation();
    private void OnSmartDictationCommitted(string cleaned) => _orchestrator.HandleSmartDictation(cleaned);
    private void OnSpeechOnsetPrewarm() => _orchestrator.PrewarmActiveProvider();

    private void OnSessionSlept()
    {
        _vision.PurgeSystemAudio();
        _vision.StopLiveBuffer();
        _orchestrator.ClearSessionOnSleep();
        _lastLiveBufferKey = string.Empty;
        SyncParakeetResidency();
        SyncStatusPillNow();
    }

    // IInputInjector handlers
    private void OnDoubleEscapeAbort()
    {
        RunOnUiThread(() =>
        {
            if (_disposed) return;
            if (!KeyboardAbortPolicy.ShouldAct(CurrentWork()))
                return;

            _statusPill.ExitTypingMode(restoreFocus: false);
            _orchestrator.EmergencyStop();
        });
    }

    private void OnManualWakeHotkey() => _statusPill.ToggleTypingMode();
    private void OnHumanMouseOverride() => _orchestrator.PauseForUserTakeover();
    private void OnCursorGlideFrame(PointD pt) => _state.ShowAgentCursor(pt, autoHideAfter: 0.70);
    private void OnPushToTalkDown() => _wakeStt.BeginPushToTalkCapture();
    private void OnPushToTalkUp() => _wakeStt.EndPushToTalkCapture();
    private void OnUserClickObserved(PointD pt) => _guide.HandleUserClick(pt);

    private void OnCaptureFailed(string detail) => _wakeStt.ReportMicFailure(detail);
    private void OnCaptureRecovered() => _wakeStt.ClearMicFailure();

    private void OnMicFailureReported(string message)
    {
        _settings.RefreshMicStatus();
        _tray.UpdatePhase(_state.Phase, _state.IsWakeListeningEnabled && !_state.IsListeningPausedForLock, _state.IsSessionAwake);
        SyncStatusPillNow();
    }

    private void OnMicFailureCleared()
    {
        _settings.RefreshMicStatus();
        _tray.UpdatePhase(_state.Phase, _state.IsWakeListeningEnabled && !_state.IsListeningPausedForLock, _state.IsSessionAwake);
        SyncStatusPillNow();
    }

    private void OnScheduledItemFired(ScheduledItem item)
    {
        // JarvisOrchestrator executes/announces the scheduled item; keep overlay UI synchronized here.
        SyncStatusPillNow();
    }

    // AppState / Watcher / System handlers
    private void OnReplySpeakRequested(string text, bool allowBargeIn)
    {
        var voice = _state.VoiceReplyChoice;
        if (voice == DarianVoiceChoice.Off) return;
        _tts.Speak(text, voice, allowBargeIn, _wakeStt.SetOutputSpeechMuted, _wakeStt.SetTtsBargeInActive);
    }

    private void OnVoiceReplyDisabled() => _tts.Stop();

    private void OnWatcherTriggeredCommandWithTrust(string cmd, bool fromUntrustedPlan)
    {
        _wakeStt.CancelPendingCaptureForExternalCommand();
        _orchestrator.HandleWatcherTriggeredCommand(cmd, fromUntrustedPlan);
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        _hud.RebuildOverlays();
        _statusPill.SyncNow();
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        switch (e.Reason)
        {
            case SessionSwitchReason.SessionLock:
            case SessionSwitchReason.ConsoleDisconnect:
            case SessionSwitchReason.RemoteDisconnect:
                _isSessionLocked = true;
                PauseListeningForLockOrSleep("screen locked");
                break;

            case SessionSwitchReason.SessionUnlock:
            case SessionSwitchReason.ConsoleConnect:
            case SessionSwitchReason.RemoteConnect:
                _isSessionLocked = false;
                try { LocalScheduler.Shared.CheckDueItemsNow(); } catch { }
                ResumeListeningAfterLockOrSleep(retryIndex: 0);
                break;
        }
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        switch (e.Mode)
        {
            case PowerModes.Suspend:
                PauseListeningForLockOrSleep("system sleep");
                break;

            case PowerModes.Resume:
                try { LocalScheduler.Shared.CheckDueItemsNow(); } catch { }
                ResumeListeningAfterLockOrSleep(retryIndex: 0);
                break;
        }
    }

    private void PauseListeningForLockOrSleep(string reason)
    {
        RunOnUiThread(() =>
        {
            if (_disposed) return;
            CancelUnlockRetry();
            var decision = LockScreenListeningPolicy.EvaluatePause(
                pauseListeningWhenLocked: _state.PauseListeningWhenLocked,
                isAlreadyPausedForLock: _state.IsListeningPausedForLock,
                isWakeCaptureRunning: _capture.IsRunning,
                isSessionAwake: _state.IsSessionAwake,
                reason: reason);
            if (!decision.ShouldPause) return;

            _wasListeningBeforeLock = decision.RememberWasListening;
            _state.IsListeningPausedForLock = true;
            if (decision.ShouldClearSessionAwake)
                _state.IsSessionAwake = false;
            if (decision.ShouldStopListening)
            {
                try { _wakeStt.Stop(); } catch { }
            }
            if (!string.IsNullOrEmpty(decision.LogMessage))
                _state.AppendLog(decision.LogMessage);
            _tray.UpdatePhase(_state.Phase, false, _state.IsSessionAwake);
            SyncStatusPillNow();
        });
    }

    private void ResumeListeningAfterLockOrSleep(int retryIndex)
    {
        RunOnUiThread(() =>
        {
            if (_disposed) return;
            var delays = LockScreenListeningPolicy.UnlockRetryDelaysMs;
            var decision = LockScreenListeningPolicy.EvaluateResume(
                isPausedForLock: _state.IsListeningPausedForLock,
                isScreenStillLocked: _isSessionLocked,
                retryIfStillLocked: retryIndex < delays.Length,
                wasListeningBeforeLock: _wasListeningBeforeLock,
                isWakeListeningEnabled: _state.IsWakeListeningEnabled,
                isWakeCaptureRunning: _capture.IsRunning);

            if (decision.ShouldScheduleRetry)
            {
                ScheduleUnlockRetry(delays[retryIndex], retryIndex + 1);
                return;
            }

            if (!decision.ShouldResumeNow) return;

            CancelUnlockRetry();
            if (decision.ShouldClearPausedFlag)
                _state.IsListeningPausedForLock = false;

            bool shouldRetryAudioStart = false;
            if (decision.ShouldRestartListening)
            {
                StartWakeListenerSafe();
                if (!_capture.IsRunning && retryIndex < delays.Length)
                    shouldRetryAudioStart = true;
            }

            _wasListeningBeforeLock = false;
            if (!string.IsNullOrEmpty(decision.LogMessage))
                _state.AppendLog(decision.LogMessage);
            _tray.UpdatePhase(_state.Phase, _state.IsWakeListeningEnabled && !_state.IsListeningPausedForLock, _state.IsSessionAwake);
            SyncStatusPillNow();

            if (shouldRetryAudioStart)
                ScheduleAudioStartRetryAfterUnlock(delays[retryIndex], retryIndex + 1);
        });
    }

    private void ScheduleUnlockRetry(int delayMs, int nextRetryIndex)
    {
        CancelUnlockRetry();
        var cts = new CancellationTokenSource();
        _unlockRetryCts = cts;
        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delayMs, token).ConfigureAwait(false);
                if (!token.IsCancellationRequested && !_disposed)
                    ResumeListeningAfterLockOrSleep(nextRetryIndex);
            }
            catch (OperationCanceledException) { }
            catch { }
        });
    }

    private void ScheduleAudioStartRetryAfterUnlock(int delayMs, int nextRetryIndex)
    {
        CancelUnlockRetry();
        var cts = new CancellationTokenSource();
        _unlockRetryCts = cts;
        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delayMs, token).ConfigureAwait(false);
                if (token.IsCancellationRequested || _disposed) return;
                RunOnUiThread(() =>
                {
                    if (_disposed || _isSessionLocked || _state.IsListeningPausedForLock || !_state.IsWakeListeningEnabled || _capture.IsRunning)
                        return;
                    StartWakeListenerSafe();
                    var delays = LockScreenListeningPolicy.UnlockRetryDelaysMs;
                    if (!_capture.IsRunning && nextRetryIndex < delays.Length)
                        ScheduleAudioStartRetryAfterUnlock(delays[nextRetryIndex], nextRetryIndex + 1);
                });
            }
            catch (OperationCanceledException) { }
            catch { }
        });
    }

    private void CancelUnlockRetry()
    {
        var old = Interlocked.Exchange(ref _unlockRetryCts, null);
        if (old is not null)
        {
            try { old.Cancel(); } catch { }
            try { old.Dispose(); } catch { }
        }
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
        IsDownloading: _state.IsParakeetDownloading || _state.IsSileroVadDownloading,
        IsWindowOpen: _settings.IsVisible || _onboarding is not null || _updateQuestion is not null,
        IsLocked: _state.IsListeningPausedForLock);

    private KeyboardAbortActivity CurrentWork() => new(
        Phase: _state.Phase,
        HasRunningTask: _orchestrator.HasRunningTask,
        HasPendingConfirmation: _state.PendingConfirmation is not null,
        IsSpeaking: _tts.IsSpeaking,
        IsCommandBarVisible: _statusPill.IsTypingMode,
        IsGuideActive: _guide.IsActive,
        IsRecording: _recorder.IsRecording || (_recorder.CountdownSeconds ?? 0) > 0,
        IsReplyStreaming: _state.IsReplyStreaming,
        IsPausedByUserTakeover: _orchestrator.IsPausedByUser || _state.PausedByUserTakeover);

    private void OnAppStatePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppState.Phase):
                _vision.SetActingHighFps(_state.Phase == JarvisPhase.Acting);
                _tray.UpdatePhase(_state.Phase, _state.IsWakeListeningEnabled && !_state.IsListeningPausedForLock, _state.IsSessionAwake);
                break;

            case nameof(AppState.IsWakeListeningEnabled):
            case nameof(AppState.ListeningEnabled):
            case nameof(AppState.IsListeningPausedForLock):
                _tray.UpdatePhase(_state.Phase, _state.IsWakeListeningEnabled && !_state.IsListeningPausedForLock, _state.IsSessionAwake);
                break;

            case nameof(AppState.SelectedAudioInputDeviceId):
            case nameof(AppState.PreferBuiltInMicOverBluetooth):
                _wakeStt.ConfigureInputDevice(_state.SelectedAudioInputDeviceId, _state.PreferBuiltInMicOverBluetooth);
                _wakeStt.ApplyInputDevicePreferenceChange();
                break;

            case nameof(AppState.PausedByUserTakeover):
            case nameof(AppState.ErrorPillLabel):
                SyncStatusPillNow();
                break;

            case nameof(AppState.IsSessionAwake):
                _tray.UpdatePhase(_state.Phase, _state.IsWakeListeningEnabled && !_state.IsListeningPausedForLock, _state.IsSessionAwake);
                SyncLiveVisionBuffer();
                SyncParakeetResidency();
                break;

            case nameof(AppState.EnablePrivacyShield):
            case nameof(AppState.ExcludedPrivacyApps):
            {
                var excluded = _state.ExcludedAppNameSet();
                _vision.UpdateExcludedApps(excluded);
                ((WindowsAccessibilityEngine)_ax).UpdateExcludedApps(excluded);
                SyncLiveVisionBuffer();
                break;
            }

            case nameof(AppState.EnableSystemAudioEar):
            case nameof(AppState.SystemAudioBufferSeconds):
                if (!_state.EnableSystemAudioEar)
                    _vision.PurgeSystemAudio();
                SyncLiveVisionBuffer();
                break;

            case nameof(AppState.UseSileroVad):
                _silero.SetEnabled(_state.UseSileroVad);
                if (_state.UseSileroVad) _silero.WarmLoadIfCached();
                _state.IsSileroVadInstalled = _silero.IsModelCachedOnDisk;
                _state.IsSileroVadLoaded = _silero.IsReadyForAudioTap;
                break;

            case nameof(AppState.UseOpenAIFastMode):
                OpenAIClient.Shared.UseFastMode = _state.UseOpenAIFastMode;
                break;

            case nameof(AppState.CommandBarHotkey):
            case nameof(AppState.AbortHotkey):
            case nameof(AppState.PushToTalkTrigger):
                _input.UpdateHotkeys(_state.CommandBarHotkey, _state.AbortHotkey, _state.PushToTalkTrigger);
                _tray.RefreshMenuLabels();
                break;

            case nameof(AppState.SttMode):
                if (!_state.SttMode.UsesEarlybirdTriggerWhenAvailable())
                {
                    _ = _earlybird.UnloadFromMemoryAsync().ContinueWith(_ =>
                        _state.IsEarlybirdLoadedInRam = _earlybird.IsLoadedInRam);
                }
                _wakeStt.SyncSttMode();
                SyncParakeetResidency();
                break;

            case nameof(AppState.ParakeetModelChoice):
            {
                var oldCts = Interlocked.Exchange(ref _parakeetDownloadCts, null);
                if (oldCts is not null)
                {
                    try { oldCts.Cancel(); } catch { }
                    oldCts.Dispose();
                }
                var choice = _state.ParakeetModelChoice;
                _parakeet.SetActiveModelChoice(choice);
                _state.IsParakeetDownloading = false;
                _state.ParakeetStatusNote = string.Empty;
                _state.IsParakeetInstalled = _parakeet.IsModelDownloaded;
                _state.IsParakeetLoadedInRam = _parakeet.IsLoadedInRam;
                _lastParakeetShouldLoad = false;
                _state.AppendLog($"Switched Parakeet model to {choice.ShortName()} ({(_state.IsParakeetInstalled ? "cached" : "not downloaded")})");
                SyncParakeetResidency();
                break;
            }
        }
    }

    private void SyncLiveVisionBuffer()
    {
        if (!_state.IsSessionAwake)
        {
            if (_lastLiveBufferKey.Length > 0)
            {
                _lastLiveBufferKey = string.Empty;
                _vision.StopLiveBuffer();
            }
            return;
        }

        string key = $"{(_state.EnableSystemAudioEar ? 1 : 0)}|{_state.SystemAudioBufferSeconds}|{(_state.EnablePrivacyShield ? _state.ExcludedPrivacyApps : string.Empty)}";
        if (_lastLiveBufferKey == key) return;
        _lastLiveBufferKey = key;

        try
        {
            _vision.StartLiveBuffer(_state.EnableSystemAudioEar, _state.SystemAudioBufferSeconds, _state.ExcludedAppNameSet());
        }
        catch (Exception ex)
        {
            _state.AppendLog($"Live buffer error: {ex.Message}");
        }
    }

    private void SyncParakeetResidency()
    {
        bool shouldLoad = _state.IsSessionAwake
                          && _state.SttMode is STTProviderMode.Parakeet or STTProviderMode.Earlybird
                          && _parakeet.IsModelDownloaded;
        if (shouldLoad == _lastParakeetShouldLoad) return;
        _lastParakeetShouldLoad = shouldLoad;

        if (shouldLoad)
        {
            _ = _parakeet.WarmLoadIfInstalledAsync().ContinueWith(_ =>
                _state.IsParakeetLoadedInRam = _parakeet.IsLoadedInRam);
        }
        else
        {
            _ = _parakeet.UnloadFromMemoryAsync().ContinueWith(_ =>
                _state.IsParakeetLoadedInRam = _parakeet.IsLoadedInRam);
        }
    }

    private void StartWakeListenerSafe()
    {
        try
        {
            _wakeStt.Start();
            _state.IsEarlybirdLoadedInRam = _earlybird.IsLoadedInRam;
            _state.IsSileroVadLoaded = _silero.IsReadyForAudioTap;
        }
        catch (Exception ex)
        {
            _state.AppendLog($"Audio capture start failed: {ex.Message}");
        }
    }

    private void StartOfflineDemo()
    {
        _settings.HideWindow();
        if (_orchestrator.HasRunningTask)
            _orchestrator.EmergencyStop();
        _state.StartOfflineDemo(WpfHelpers.GetPrimaryScreenInfo().PhysicalBounds);
        SyncStatusPillNow();
    }

    private void RefreshPermissionsAndMemory()
    {
        bool micConfirmedAvailable = false;
        try
        {
            var perms = _tools.CheckPermissions();
            micConfirmedAvailable = perms.Microphone;
            _state.Permissions = perms with
            {
                Accessibility = _ax.HasPermission && perms.Accessibility,
                ScreenRecording = _vision.HasPermission && perms.ScreenRecording
            };
        }
        catch
        {
            _state.Permissions = new PermissionStatus(
                Microphone: true,
                SpeechRecognition: true,
                Accessibility: _ax.HasPermission,
                ScreenRecording: _vision.HasPermission);
        }

        if (_hasStarted && micConfirmedAvailable && _state.IsWakeListeningEnabled && !_state.IsListeningPausedForLock && !_capture.IsRunning)
            StartWakeListenerSafe();

        _state.IsEarlybirdAvailable = EarlybirdLocalStt.IsAvailableOnDisk();
        _state.IsEarlybirdLoadedInRam = _earlybird.IsLoadedInRam;
        _state.IsParakeetInstalled = _parakeet.IsModelDownloaded;
        _state.IsParakeetLoadedInRam = _parakeet.IsLoadedInRam;
        _state.IsSileroVadInstalled = _silero.IsModelCachedOnDisk;
        _state.IsSileroVadLoaded = _silero.IsReadyForAudioTap;
        SampleWorkingSetMb();
    }

    private void SampleWorkingSetMb()
    {
        try
        {
            using var proc = Process.GetCurrentProcess();
            _state.PopoverMetrics.MemoryMb = (int)(proc.WorkingSet64 / (1024L * 1024L));
        }
        catch { }
    }

    private async Task StopScreenRecordingAsync()
    {
        try
        {
            var path = await _recorder.StopRecordingAsync().ConfigureAwait(false);
            _state.IsScreenRecording = false;
            _state.ScreenRecordingCountdown = null;
            if (!string.IsNullOrEmpty(path))
                _state.ShowReply($"Saved recording: {System.IO.Path.GetFileName(path)}", autoHideAfter: 3.5);
            SyncStatusPillNow();
        }
        catch (Exception ex)
        {
            _state.AppendLog($"Stop recording error: {ex.Message}");
        }
    }

    private async Task DownloadParakeetAsync()
    {
        if (_state.IsParakeetDownloading) return;
        var choice = _state.ParakeetModelChoice;
        var cts = new CancellationTokenSource();
        var token = cts.Token;
        var prev = Interlocked.Exchange(ref _parakeetDownloadCts, cts);
        if (prev is not null)
        {
            try { prev.Cancel(); } catch { }
            prev.Dispose();
        }
        _parakeet.SetActiveModelChoice(choice);
        _state.IsParakeetDownloading = true;
        _state.ParakeetStatusNote = $"Downloading {choice.ShortName()} ({choice.ApproxDownloadLabel()})\u2026";
        if (_state.UseSileroVad && !_silero.IsModelCachedOnDisk)
        {
            _ = DownloadSileroVadAsync();
        }
        try
        {
            var progress = new Progress<string>(msg =>
            {
                if (!token.IsCancellationRequested && _state.ParakeetModelChoice == choice)
                    _state.ParakeetStatusNote = msg;
            });
            bool ok = await _parakeet.DownloadModelAsync(progress, token).ConfigureAwait(false);
            if (!token.IsCancellationRequested && _state.ParakeetModelChoice == choice)
            {
                _state.IsParakeetInstalled = _parakeet.IsModelDownloaded;
                _state.IsParakeetLoadedInRam = _parakeet.IsLoadedInRam;
                _state.ParakeetStatusNote = ok ? $"{choice.ShortName()} installed ($0 offline)." : $"{choice.ShortName()} download failed.";
                if (ok) SyncParakeetResidency();
            }
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested && _state.ParakeetModelChoice == choice)
                _state.ParakeetStatusNote = $"Download failed: {ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(Interlocked.CompareExchange(ref _parakeetDownloadCts, null, cts), cts))
            {
                if (_state.ParakeetModelChoice == choice)
                    _state.IsParakeetDownloading = false;
                cts.Dispose();
            }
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
            _state.IsParakeetLoadedInRam = false;
            _state.ParakeetStatusNote = "Parakeet model removed.";
        }
        catch (Exception ex)
        {
            _state.ParakeetStatusNote = $"Remove failed: {ex.Message}";
        }
    }

    private async Task DownloadSileroVadAsync()
    {
        if (_state.IsSileroVadDownloading) return;
        _state.IsSileroVadDownloading = true;
        try
        {
            var progress = new Progress<string>(msg => _state.AppendLog($"Silero VAD: {msg}"));
            bool ok = await _silero.DownloadAndLoadAsync(progress).ConfigureAwait(false);
            _state.IsSileroVadInstalled = _silero.IsModelCachedOnDisk;
            _state.IsSileroVadLoaded = _silero.IsReadyForAudioTap;
            _state.AppendLog(ok ? "Silero VAD ready." : "Silero VAD download failed.");
        }
        catch (Exception ex)
        {
            _state.AppendLog($"Silero VAD download failed: {ex.Message}");
        }
        finally
        {
            _state.IsSileroVadDownloading = false;
        }
    }

    // MARK: - IOverlayHost

    public void CloseSettingsPopover() => _settings.HideWindow();

    public void RecordCommandHistory(string command) => _statusPill.RecordCommandHistory(command);

    public Task<T> WithStatusPillDodgeAsync<T>(PointD globalPoint, Func<Task<T>> action) =>
        _statusPill.WithTemporaryDodgeAsync(globalPoint, action);

    public void SyncStatusPillNow() => _statusPill.SyncNow();

    public void RunOnUiThread(Action action)
    {
        if (_disposed || _dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished) return;
        if (_dispatcher.CheckAccess()) action();
        else _dispatcher.BeginInvoke(action);
    }

    public void ShowSettingsWindow() => _settings.ShowWindow();

    public void ShowOnboardingWindow(int startStep = 0)
    {
        RunOnUiThread(() =>
        {
            if (_disposed) return;
            _settings.HideWindow();
            try { _onboarding?.Close(); } catch { }
            var win = new OnboardingWindow(
                _state,
                _secrets,
                onDownloadParakeet: DownloadParakeetAsync,
                onDownloadSileroVad: DownloadSileroVadAsync,
                onRefreshPermissions: RefreshPermissionsAndMemory,
                startStep: startStep);
            win.Closed += (_, _) =>
            {
                if (ReferenceEquals(_onboarding, win)) _onboarding = null;
            };
            _onboarding = win;
            win.Show();
            win.Activate();
        });
    }

    public void ToggleCommandBar() => _statusPill.ToggleTypingMode();

    public void RequestQuit() => RunOnUiThread(() => _ = ShutdownAsync());

    // MARK: - Shutdown & Disposal

    /// <summary>The user quits Benson (or an update does). A computer that shuts down does not come through here.</summary>
    public async Task ShutdownAsync()
    {
        if (Interlocked.Exchange(ref _shutdownStarted, 1) != 0) return;

        _updater.OnQuit();
        try { _wakeStt.Stop(); } catch { }
        if (_silero is IAsyncDisposable asyncSilero)
        {
            try
            {
                await asyncSilero.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(true);
            }
            catch { }
        }

        if (_dispatcher.CheckAccess() || _dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished)
            CleanupResources();
        else
            try { _dispatcher.Invoke(CleanupResources); } catch { CleanupResources(); }

        ShutdownDispatcher();
    }

    public void Shutdown()
    {
        if (Interlocked.Exchange(ref _shutdownStarted, 1) != 0) return;

        CleanupResources();
        ShutdownDispatcher();
    }

    private void ShutdownDispatcher()
    {
        try
        {
            if (!_dispatcher.HasShutdownStarted && !_dispatcher.HasShutdownFinished)
            {
                if (_dispatcher.CheckAccess()) _app.Shutdown(0);
                else _dispatcher.BeginInvoke(new Action(() => _app.Shutdown(0)));
            }
        }
        catch { }
    }

    private void CleanupResources()
    {
        if (_disposed) return;
        _disposed = true;

        try { _memoryPollTimer.Stop(); } catch { }
        try { _drawingWatchTimer.Stop(); } catch { }
        try { _updateCheckTimer.Stop(); _updater.Dispose(); } catch { }
        try { _firstRunTimer?.Stop(); _firstRunTimer = null; } catch { }
        CancelUnlockRetry();
        UnwireEvents();

        try { _state.StopOfflineDemo(); } catch { }
        try { _tts.Stop(); } catch { }
        try { _watcher.StopWatcher(silent: true); } catch { }
        try { _guide.Stop(completed: false); } catch { }
        if (_recorder.IsRecording || _recorder.CountdownSeconds is > 0)
        {
            try { _recorder.StopRecordingAsync().Wait(TimeSpan.FromSeconds(2)); } catch { }
        }
        try { _wakeStt.Stop(); } catch { }
        try { _input.StopHardwareMonitor(); } catch { }
        try { _vision.PurgeSystemAudio(); _vision.StopLiveBuffer(); } catch { }
        var dlCts = Interlocked.Exchange(ref _parakeetDownloadCts, null);
        if (dlCts is not null)
        {
            try { dlCts.Cancel(); } catch { }
            dlCts.Dispose();
        }
        try { _earlybird.StopAndSuppress(); _ = _earlybird.UnloadFromMemoryAsync(); } catch { }
        try { _ = _parakeet.UnloadFromMemoryAsync(); } catch { }

        try { _tray.Dispose(); } catch { }
        try { _statusPill.HideImmediately(); _statusPill.Dispose(); } catch { }
        try { _hud.Dispose(); } catch { }
        try { _onboarding?.Close(); _onboarding = null; } catch { }
        try { _updateQuestion?.Close(); } catch { }
        try { _settings.Dispose(); } catch { }

        try { _orchestrator.Dispose(); } catch { }
        try { _wakeStt.Dispose(); } catch { }
        try { _guide.Dispose(); } catch { }
        try { _watcher.Dispose(); } catch { }
        try
        {
            if (_silero is IAsyncDisposable asyncSilero)
                Task.Run(() => asyncSilero.DisposeAsync().AsTask()).Wait(TimeSpan.FromSeconds(2));
            else
                _silero.Dispose();
        }
        catch { }
        try { _parakeet.Dispose(); } catch { }
        try { _windowsSpeech.Dispose(); } catch { }
        try { _tts.Dispose(); } catch { }
        try { _cues.Dispose(); } catch { }
        try { _capture.Dispose(); } catch { }
        try { (_recorder as IDisposable)?.Dispose(); } catch { }
        try { (_tools as IDisposable)?.Dispose(); } catch { }
        try { _vision.Dispose(); } catch { }
        try { _input.Dispose(); } catch { }

        try { _state.FlushLogNow(); } catch { }
    }

    public void Dispose()
    {
        CleanupResources();
    }

    private void OnDrawingsChanged()
    {
        if (_disposed || _dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished) return;
        void Sync()
        {
            if (_disposed) return;
            if (_state.Drawings.Count > 0)
            {
                if (!_drawingWatchTimer.IsEnabled) _drawingWatchTimer.Start();
            }
            else if (_drawingWatchTimer.IsEnabled)
            {
                _drawingWatchTimer.Stop();
            }
        }
        if (_dispatcher.CheckAccess()) Sync();
        else _dispatcher.BeginInvoke(Sync);
    }
}
