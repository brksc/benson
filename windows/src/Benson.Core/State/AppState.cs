using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text;
using Benson.Core.Abstractions;
using Benson.Core.Audio;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.Updates;

namespace Benson.Core.State;

public sealed class PopoverMetricsState : INotifyPropertyChanged
{
    private readonly object _visLock = new();
    private bool _isVisible;
    private RectD? _popoverFrame;
    private string _bufferedHeardPreview = string.Empty;
    private float _micLevel;
    private string _lastHeardPreview = string.Empty;
    private int _memoryMb;

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsVisibleForAudioTap
    {
        get { lock (_visLock) return _isVisible; }
    }

    public bool IsPointInsideOpenSettingsPopover(PointD point, double padding = 12)
    {
        lock (_visLock)
        {
            if (!_isVisible) return false;
            if (_popoverFrame is null) return true;
            return _popoverFrame.Value.InsetBy(-padding, -padding).Contains(point);
        }
    }

    public string CurrentHeardPreview
    {
        get { lock (_visLock) return _bufferedHeardPreview; }
    }

    public float MicLevel
    {
        get => _micLevel;
        private set { if (SetField(ref _micLevel, value)) { } }
    }

    public string LastHeardPreview
    {
        get => _lastHeardPreview;
        private set { SetField(ref _lastHeardPreview, value); }
    }

    public int MemoryMb
    {
        get => _memoryMb;
        set { SetField(ref _memoryMb, value); }
    }

    public void SetPopoverVisible(bool visible, RectD? frame = null)
    {
        string preview;
        lock (_visLock)
        {
            _isVisible = visible;
            _popoverFrame = visible ? frame : null;
            preview = _bufferedHeardPreview;
        }
        if (visible)
        {
            if (LastHeardPreview != preview) LastHeardPreview = preview;
        }
        else if (MicLevel != 0)
        {
            MicLevel = 0;
        }
    }

    public void UpdateMicLevelIfVisible(float level)
    {
        if (!IsVisibleForAudioTap) return;
        if (MathF.Abs(_micLevel - level) > 0.002f || (level == 0 && _micLevel != 0))
            MicLevel = level;
    }

    public void UpdateHeardPreviewIfVisible(string preview)
    {
        bool vis;
        lock (_visLock)
        {
            _bufferedHeardPreview = preview;
            vis = _isVisible;
        }
        if (vis && LastHeardPreview != preview)
            LastHeardPreview = preview;
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }
}

public sealed class CursorOverlayState : INotifyPropertyChanged
{
    private PointD? _agentCursorPoint;
    private int _agentCursorClickTick;

    public event PropertyChangedEventHandler? PropertyChanged;

    public PointD? AgentCursorPoint
    {
        get => _agentCursorPoint;
        set
        {
            if (_agentCursorPoint == value) return;
            _agentCursorPoint = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AgentCursorPoint)));
        }
    }

    public int AgentCursorClickTick
    {
        get => _agentCursorClickTick;
        set
        {
            if (_agentCursorClickTick == value) return;
            _agentCursorClickTick = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AgentCursorClickTick)));
        }
    }
}

/// <summary>
/// Isolated ~15-20 Hz live voice level state for the unified top bar's mic/waveform indicator.
/// Kept off <see cref="AppState"/>'s main <see cref="INotifyPropertyChanged"/> stream so audio
/// ticks never cause Settings or unrelated HUD layers to re-evaluate.
/// </summary>
public sealed class VoiceMeterState : INotifyPropertyChanged
{
    public const float NoiseFloor = 0.025f;
    public const float MinDelta = 0.002f;

    private readonly object _lock = new();
    private float _level;

    public event PropertyChangedEventHandler? PropertyChanged;

    public float Level
    {
        get { lock (_lock) return _level; }
    }

    public void Update(float rawLevel)
    {
        float clamped = float.IsFinite(rawLevel) ? Math.Clamp(rawLevel, 0f, 1f) : 0f;
        float clean = clamped < NoiseFloor ? 0f : clamped;
        bool changed;
        lock (_lock)
        {
            changed = MathF.Abs(_level - clean) > MinDelta || (clean == 0f && _level != 0f);
            if (changed) _level = clean;
        }
        if (changed)
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Level)));
    }

    public void Reset() => Update(0f);
}

public sealed class AppState : INotifyPropertyChanged
{
    public const double DefaultDrawingFadeSeconds = 8.0;

    private readonly ISecretStore _secrets;
    private readonly string? _settingsPath;
    private readonly string _eventsLogPath;
    private readonly object _logLock = new();
    private readonly object _flushIoLock = new();
    private readonly object _usageLock = new();
    private readonly List<string> _recentLog = [];
    private bool _logFlushPending;
    private CancellationTokenSource? _replyHideCts;
    private CancellationTokenSource? _errorPillHideCts;
    private CancellationTokenSource? _cursorHideCts;
    private CancellationTokenSource? _undoHideCts;
    private CancellationTokenSource? _drawingsHideCts;
    private CancellationTokenSource? _demoCts;
    private DateTimeOffset _drawingsFadeAt = DateTimeOffset.MinValue;
    private bool _isReplyHoverPaused;
    private double _lastReplyAutoHideSeconds = 6.0;

    private AppSettings _settings;

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action<string, bool>? ReplySpeakRequested;
    public event Action? VoiceReplyDisabled;
    public event Action? DrawingsChanged;
    public event Action? LogChanged;

    public PopoverMetricsState PopoverMetrics { get; } = new();
    public CursorOverlayState CursorOverlay { get; } = new();
    public VoiceMeterState VoiceMeter { get; } = new();
    public Func<RectD, double?>? RegionLuminanceSampler { get; set; }
    public Func<int>? GetFrontmostPid { get; set; }
    private int _drawingsOwnerPid;

    public AppState(ISecretStore secrets, bool earlybirdAvailable = false, string? settingsPath = null, string? eventsLogPath = null)
    {
        _secrets = secrets;
        _settingsPath = settingsPath;
        _eventsLogPath = eventsLogPath ?? BensonPaths.EventsLogPath;
        _settings = SettingsStore.Load(settingsPath);
        if (string.IsNullOrWhiteSpace(_settings.OpenRouterModelId))
            _settings.OpenRouterModelId = OpenRouterCatalog.DefaultModel;
        _isWakeListeningEnabled = ListeningPersistencePolicy.ResolveInitialListeningEnabled(_settings);
        _isEarlybirdAvailable = earlybirdAvailable;
        if (!earlybirdAvailable && _settings.SttMode == STTProviderMode.Earlybird)
            _settings.SttMode = STTProviderMode.WindowsLocal;
        _parakeetModelChoice = ResolveDefaultParakeetChoice(
            _settings.ParakeetModelChoice,
            BensonPaths.IsParakeetModelInstalled(ParakeetModelChoice.EnglishV2),
            BensonPaths.IsParakeetModelInstalled(ParakeetModelChoice.MultilingualV3),
            System.Globalization.CultureInfo.CurrentUICulture.Name);
        _monthlyUsageStats = RollingUsageLedger.Aggregate(_settings.MonthlyUsageBuckets);
        RefreshSecretStatus();
    }

    public AppSettings SnapshotSettings() => _settings;

    // Runtime state
    private JarvisPhase _phase = JarvisPhase.Sleeping;
    public JarvisPhase Phase { get => _phase; set => SetField(ref _phase, value); }

    private bool _isSessionAwake;
    public bool IsSessionAwake { get => _isSessionAwake; set => SetField(ref _isSessionAwake, value); }

    private bool _isWakeListeningEnabled = true;
    public bool IsWakeListeningEnabled
    {
        get => _isWakeListeningEnabled;
        set
        {
            if (_isWakeListeningEnabled == value && _settings.ListeningEnabled == value) return;
            _isWakeListeningEnabled = value;
            _settings.ListeningEnabled = value;
            Persist();
            OnPropertyChanged();
            OnPropertyChanged(nameof(ListeningEnabled));
        }
    }

    private string? _errorPillLabel;
    public string? ErrorPillLabel { get => _errorPillLabel; set => SetField(ref _errorPillLabel, value); }

    private bool _pausedByUserTakeover;
    public bool PausedByUserTakeover { get => _pausedByUserTakeover; set => SetField(ref _pausedByUserTakeover, value); }

    private bool _isListeningPausedForLock;
    public bool IsListeningPausedForLock { get => _isListeningPausedForLock; set => SetField(ref _isListeningPausedForLock, value); }

    private DateTimeOffset? _openSessionDeadline;
    public DateTimeOffset? OpenSessionDeadline { get => _openSessionDeadline; set => SetField(ref _openSessionDeadline, value); }

    private double _openSessionDuration;
    public double OpenSessionDuration { get => _openSessionDuration; set => SetField(ref _openSessionDuration, value); }

    private bool _isReplyError;
    public bool IsReplyError { get => _isReplyError; private set => SetField(ref _isReplyError, value); }

    private string? _replyActionLabel;
    public string? ReplyActionLabel { get => _replyActionLabel; set => SetField(ref _replyActionLabel, value); }

    private Action? _replyAction;
    public Action? ReplyAction { get => _replyAction; set => SetField(ref _replyAction, value); }

    private string? _lastHeardCommand;
    public string? LastHeardCommand { get => _lastHeardCommand; set => SetField(ref _lastHeardCommand, value); }

    private string? _lastErrorMessage;
    public string? LastErrorMessage { get => _lastErrorMessage; private set => SetField(ref _lastErrorMessage, value); }

    private DateTimeOffset? _lastErrorAt;
    public DateTimeOffset? LastErrorAt { get => _lastErrorAt; private set => SetField(ref _lastErrorAt, value); }

    private string? _replyText;
    public string? ReplyText { get => _replyText; set => SetField(ref _replyText, value); }

    private PointD? _replyAnchorPoint;
    public PointD? ReplyAnchorPoint { get => _replyAnchorPoint; set => SetField(ref _replyAnchorPoint, value); }

    private RectD? _replyAvoidRect;
    public RectD? ReplyAvoidRect { get => _replyAvoidRect; set => SetField(ref _replyAvoidRect, value); }

    private bool _replyUseLightSurface;
    public bool ReplyUseLightSurface { get => _replyUseLightSurface; set => SetField(ref _replyUseLightSurface, value); }

    private bool _isReplyStreaming;
    public bool IsReplyStreaming { get => _isReplyStreaming; set => SetField(ref _isReplyStreaming, value); }

    private IReadOnlyList<HUDDrawing> _drawings = [];
    public IReadOnlyList<HUDDrawing> Drawings
    {
        get => _drawings;
        set
        {
            _drawings = value;
            OnPropertyChanged();
            DrawingsChanged?.Invoke();
        }
    }

    private PendingConfirmation? _pendingConfirmation;
    public PendingConfirmation? PendingConfirmation { get => _pendingConfirmation; set => SetField(ref _pendingConfirmation, value); }

    private string _liveStatusText = string.Empty;
    public string LiveStatusText { get => _liveStatusText; set => SetField(ref _liveStatusText, value); }

    private byte[]? _backgroundPipThumbnail;
    public byte[]? BackgroundPipThumbnail { get => _backgroundPipThumbnail; set => SetField(ref _backgroundPipThumbnail, value); }

    private string? _backgroundPipTabId;
    public string? BackgroundPipTabId { get => _backgroundPipTabId; set => SetField(ref _backgroundPipTabId, value); }

    private string _backgroundPipTabTitle = string.Empty;
    public string BackgroundPipTabTitle { get => _backgroundPipTabTitle; set => SetField(ref _backgroundPipTabTitle, value); }

    private bool _canUndoLastTask;
    public bool CanUndoLastTask { get => _canUndoLastTask; set => SetField(ref _canUndoLastTask, value); }

    private string _lastTaskUndoSummary = string.Empty;
    public string LastTaskUndoSummary { get => _lastTaskUndoSummary; set => SetField(ref _lastTaskUndoSummary, value); }

    private string? _availableUpdateTag;
    public string? AvailableUpdateTag { get => _availableUpdateTag; set => SetField(ref _availableUpdateTag, value); }

    private bool _canUpdateItself;
    /// <summary>This copy sits where it may replace itself, and was built with an update key.</summary>
    public bool CanUpdateItself { get => _canUpdateItself; set => SetField(ref _canUpdateItself, value); }

    /// <summary>
    /// The question about automatic updates still has to be asked, and makes sense here. Asking counts from the moment
    /// it is shown: closing it is a no, and it does not come back.
    /// </summary>
    public bool ShouldAskAboutUpdates => CanUpdateItself && !UpdateQuestionAsked && !UpdatesAutomatically;

    private UpdateStatus _updateStatus;
    /// <summary>Where an automatic update stands (see <see cref="AutoUpdater"/>).</summary>
    public UpdateStatus UpdateStatus { get => _updateStatus; set => SetField(ref _updateStatus, value); }

    private string? _activeWatcherSummary;
    public string? ActiveWatcherSummary { get => _activeWatcherSummary; set => SetField(ref _activeWatcherSummary, value); }

    private bool _isScreenRecording;
    public bool IsScreenRecording { get => _isScreenRecording; set => SetField(ref _isScreenRecording, value); }

    private int? _screenRecordingCountdown;
    public int? ScreenRecordingCountdown { get => _screenRecordingCountdown; set => SetField(ref _screenRecordingCountdown, value); }

    private PermissionStatus _permissions = new();
    public PermissionStatus Permissions { get => _permissions; set => SetField(ref _permissions, value); }

    private int _lastLatencyMs;
    public int LastLatencyMs { get => _lastLatencyMs; set => SetField(ref _lastLatencyMs, value); }

    private int _sessionTurnCount;
    public int SessionTurnCount { get => _sessionTurnCount; set => SetField(ref _sessionTurnCount, value); }

    private TokenUsageStats _usageStats = new();
    public TokenUsageStats UsageStats
    {
        get { lock (_usageLock) return _usageStats; }
        set
        {
            bool changed;
            lock (_usageLock)
            {
                changed = !EqualityComparer<TokenUsageStats>.Default.Equals(_usageStats, value);
                if (changed) _usageStats = value;
            }
            if (changed) OnPropertyChanged();
        }
    }

    private TokenUsageStats _monthlyUsageStats;
    public TokenUsageStats MonthlyUsageStats
    {
        get { lock (_usageLock) return _monthlyUsageStats; }
        set
        {
            bool changed;
            lock (_usageLock)
            {
                changed = !EqualityComparer<TokenUsageStats>.Default.Equals(_monthlyUsageStats, value);
                if (changed) _monthlyUsageStats = value;
            }
            if (changed) OnPropertyChanged();
        }
    }

    private int _lastRedactionCount;
    public int LastRedactionCount { get => _lastRedactionCount; set => SetField(ref _lastRedactionCount, value); }

    private int _jevCallsCount;
    public int JevCallsCount { get => _jevCallsCount; set => SetField(ref _jevCallsCount, value); }

    private int _geminiDecisionCallsCount;
    public int GeminiDecisionCallsCount { get => _geminiDecisionCallsCount; set => SetField(ref _geminiDecisionCallsCount, value); }

    private bool _isParakeetInstalled;
    public bool IsParakeetInstalled { get => _isParakeetInstalled; set => SetField(ref _isParakeetInstalled, value); }

    private bool _isParakeetDownloading;
    public bool IsParakeetDownloading { get => _isParakeetDownloading; set => SetField(ref _isParakeetDownloading, value); }

    private bool _isParakeetLoadedInRam;
    public bool IsParakeetLoadedInRam { get => _isParakeetLoadedInRam; set => SetField(ref _isParakeetLoadedInRam, value); }

    private string _parakeetStatusNote = string.Empty;
    public string ParakeetStatusNote { get => _parakeetStatusNote; set => SetField(ref _parakeetStatusNote, value); }

    private bool _isEarlybirdAvailable;
    public bool IsEarlybirdAvailable { get => _isEarlybirdAvailable; set => SetField(ref _isEarlybirdAvailable, value); }

    private bool _isEarlybirdLoadedInRam;
    public bool IsEarlybirdLoadedInRam { get => _isEarlybirdLoadedInRam; set => SetField(ref _isEarlybirdLoadedInRam, value); }

    private bool _isSileroVadInstalled;
    public bool IsSileroVadInstalled { get => _isSileroVadInstalled; set => SetField(ref _isSileroVadInstalled, value); }

    private bool _isSileroVadLoaded;
    public bool IsSileroVadLoaded { get => _isSileroVadLoaded; set => SetField(ref _isSileroVadLoaded, value); }

    private bool _isSileroVadDownloading;
    public bool IsSileroVadDownloading { get => _isSileroVadDownloading; set => SetField(ref _isSileroVadDownloading, value); }

    // Secret presence flags
    private bool _hasOpenAIKey; public bool HasOpenAIKey { get => _hasOpenAIKey; private set => SetField(ref _hasOpenAIKey, value); }
    private bool _hasAnthropicKey; public bool HasAnthropicKey { get => _hasAnthropicKey; private set => SetField(ref _hasAnthropicKey, value); }
    private bool _hasOpenRouterKey;
    public bool HasOpenRouterKey
    {
        get => _hasOpenRouterKey;
        set
        {
            if (SetField(ref _hasOpenRouterKey, value))
            {
                OnPropertyChanged(nameof(HasAnyPrimaryKey));
                OnPropertyChanged(nameof(HasUsablePrimaryProvider));
            }
        }
    }
    private bool _hasCustomKey; public bool HasCustomKey { get => _hasCustomKey; private set => SetField(ref _hasCustomKey, value); }
    private bool _hasJevKey; public bool HasJevKey { get => _hasJevKey; private set => SetField(ref _hasJevKey, value); }
    private bool _hasGeminiDecisionKey; public bool HasGeminiDecisionKey { get => _hasGeminiDecisionKey; private set => SetField(ref _hasGeminiDecisionKey, value); }
    private bool _hasGroqKey; public bool HasGroqKey { get => _hasGroqKey; private set => SetField(ref _hasGroqKey, value); }

    public bool HasAnyPrimaryKey => HasAnthropicKey || HasOpenAIKey || HasOpenRouterKey || HasCustomKey;

    public bool HasKeylessLocalCustomEndpoint =>
        !string.IsNullOrWhiteSpace(CustomModelId) &&
        CustomOpenAIClient.ResolvedEndpointUrl(CustomBaseUrl) is { } uri &&
        CustomOpenAIClient.IsLocalEndpoint(uri);

    public bool HasUsablePrimaryProvider => ProviderChoice == LLMProviderChoice.OpenRouter
        ? HasOpenRouterKey
        : (HasAnthropicKey || HasOpenAIKey || HasCustomKey || HasKeylessLocalCustomEndpoint);

    /// <summary>
    /// Returns true when required default voice-pack models are still missing for the chosen STT mode.
    /// <summary>
    /// Picks the best default Parakeet model without forcing existing v3 upgraders to re-download.
    /// </summary>
    public static ParakeetModelChoice ResolveDefaultParakeetChoice(
        ParakeetModelChoice? saved,
        bool hasV2Cached,
        bool hasV3Cached,
        string? preferredLanguage)
    {
        if (saved is { } s && Enum.IsDefined(s)) return s;
        if (hasV3Cached && !hasV2Cached) return ParakeetModelChoice.MultilingualV3;
        if (hasV2Cached) return ParakeetModelChoice.EnglishV2;
        var lang = (preferredLanguage ?? string.Empty).Trim().ToLowerInvariant();
        if (lang.Length > 0 && !lang.StartsWith("en", StringComparison.Ordinal))
            return ParakeetModelChoice.MultilingualV3;
        return ParakeetModelChoice.EnglishV2;
    }

    /// <summary>
    /// Returns true when required voice-pack downloads are still missing for the active STT and VAD settings.
    /// Earlybird and Parakeet require Parakeet; Windows Speech and cloud modes do not.
    /// Silero VAD is only required when Smart Speech Detection (<paramref name="useSileroVad"/>) is enabled.
    /// </summary>
    public static bool NeedsVoicePack(
        STTProviderMode sttMode,
        bool isParakeetInstalled,
        bool isSileroVadInstalled,
        bool useSileroVad = true)
    {
        bool needsSilero = useSileroVad && !isSileroVadInstalled;
        bool needsParakeet = sttMode.RequiresParakeet() && !isParakeetInstalled;
        return needsSilero || needsParakeet;
    }

    /// <summary>
    /// Returns the onboarding step to open automatically on launch (0 = welcome, 2 = voice pack), or null.
    /// Never reopens onboarding once <paramref name="hasCompletedOnboarding"/> is true.
    /// </summary>
    public static int? AutoPresentOnboardingStep(bool hasCompletedOnboarding, bool needsProvider, bool needsVoicePack)
    {
        if (hasCompletedOnboarding) return null;
        if (needsProvider) return 0;
        if (needsVoicePack) return 3;
        return null;
    }

    public void RefreshSecretStatus()
    {
        HasOpenAIKey = _secrets.Exists(SecretAccount.OpenAI);
        HasAnthropicKey = _secrets.Exists(SecretAccount.Anthropic);
        HasOpenRouterKey = _secrets.Exists(SecretAccount.OpenRouter);
        HasCustomKey = _secrets.Exists(SecretAccount.Custom);
        HasJevKey = _secrets.Exists(SecretAccount.Jev);
        HasGeminiDecisionKey = _secrets.Exists(SecretAccount.GeminiDecision);
        HasGroqKey = _secrets.Exists(SecretAccount.Groq);
        OnPropertyChanged(nameof(HasAnyPrimaryKey));
        OnPropertyChanged(nameof(HasUsablePrimaryProvider));
    }

    // Persisted preferences
    private void Persist()
    {
        lock (_usageLock)
        {
            SettingsStore.Save(_settings, _settingsPath);
        }
    }

    public LLMProviderChoice ProviderChoice
    {
        get => _settings.ProviderChoice;
        set
        {
            if (_settings.ProviderChoice != value)
            {
                _settings.ProviderChoice = value;
                Persist();
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasUsablePrimaryProvider));
            }
        }
    }
    public ReasoningEffortLevel ReasoningEffort { get => _settings.ReasoningEffort; set { if (_settings.ReasoningEffort != value) { _settings.ReasoningEffort = value; Persist(); OnPropertyChanged(); } } }
    public string WakeWord { get => _settings.WakeWord; set { var v = string.IsNullOrWhiteSpace(value) ? "benson" : value.Trim(); if (_settings.WakeWord != v) { _settings.WakeWord = v; Persist(); OnPropertyChanged(); } } }
    public bool UpdateQuestionAsked { get => _settings.UpdateQuestionAsked; set { if (_settings.UpdateQuestionAsked != value) { _settings.UpdateQuestionAsked = value; Persist(); OnPropertyChanged(); } } }
    public bool UpdatesAutomatically { get => _settings.UpdatesAutomatically; set { if (_settings.UpdatesAutomatically != value) { _settings.UpdatesAutomatically = value; Persist(); OnPropertyChanged(); } } }
    public bool EnableChimes { get => _settings.EnableChimes; set { if (_settings.EnableChimes != value) { _settings.EnableChimes = value; Persist(); OnPropertyChanged(); } } }
    public DarianVoiceChoice VoiceReplyChoice
    {
        get => _settings.VoiceReplyChoice;
        set
        {
            if (_settings.VoiceReplyChoice == value) return;
            _settings.VoiceReplyChoice = value;
            Persist();
            OnPropertyChanged();
            if (value == DarianVoiceChoice.Off) VoiceReplyDisabled?.Invoke();
        }
    }
    public STTProviderMode SttMode { get => _settings.SttMode; set { if (_settings.SttMode != value) { _settings.SttMode = value; Persist(); OnPropertyChanged(); } } }
    private ParakeetModelChoice _parakeetModelChoice = ParakeetModelChoice.EnglishV2;
    public ParakeetModelChoice ParakeetModelChoice
    {
        get => _parakeetModelChoice;
        set
        {
            if (_parakeetModelChoice == value && _settings.ParakeetModelChoice == value) return;
            _parakeetModelChoice = value;
            _settings.ParakeetModelChoice = value;
            Persist();
            OnPropertyChanged();
        }
    }
    public int ScreenshotHistoryTurns { get => _settings.ScreenshotHistoryTurns; set { var c = Math.Clamp(value, 1, 10); if (_settings.ScreenshotHistoryTurns != c) { _settings.ScreenshotHistoryTurns = c; Persist(); OnPropertyChanged(); } } }
    public bool PreferActiveWindowCrop { get => _settings.PreferActiveWindowCrop; set { if (_settings.PreferActiveWindowCrop != value) { _settings.PreferActiveWindowCrop = value; Persist(); OnPropertyChanged(); } } }
    public bool BackgroundModeEnabled { get => _settings.BackgroundModeEnabled; set { if (_settings.BackgroundModeEnabled != value) { _settings.BackgroundModeEnabled = value; Persist(); OnPropertyChanged(); } } }
    public bool EnablePrivacyShield { get => _settings.EnablePrivacyShield; set { if (_settings.EnablePrivacyShield != value) { _settings.EnablePrivacyShield = value; Persist(); OnPropertyChanged(); } } }
    public string ExcludedPrivacyApps { get => _settings.ExcludedPrivacyApps; set { if (_settings.ExcludedPrivacyApps != value) { _settings.ExcludedPrivacyApps = value; Persist(); OnPropertyChanged(); } } }
    public bool EnableShellAndScripts
    {
        get => _settings.EnableShellAndScripts;
        set
        {
            if (_settings.EnableShellAndScripts != value || _settings.AllowShellCommands != value)
            {
                _settings.EnableShellAndScripts = value;
                _settings.AllowShellCommands = value;
                Persist();
                OnPropertyChanged();
                OnPropertyChanged(nameof(AllowShellCommands));
            }
        }
    }
    public bool EnableBrowserCdp { get => _settings.EnableBrowserCdp; set { if (_settings.EnableBrowserCdp != value) { _settings.EnableBrowserCdp = value; Persist(); OnPropertyChanged(); } } }
    public int CdpPort { get => _settings.CdpPort; set { var c = Math.Clamp(value, 1024, 65535); if (_settings.CdpPort != c) { _settings.CdpPort = c; Persist(); OnPropertyChanged(); } } }
    public bool RequireVoiceConfirmation { get => _settings.RequireVoiceConfirmation; set { if (_settings.RequireVoiceConfirmation != value) { _settings.RequireVoiceConfirmation = value; Persist(); OnPropertyChanged(); } } }
    public bool UseSileroVad { get => _settings.UseSileroVad; set { if (_settings.UseSileroVad != value) { _settings.UseSileroVad = value; Persist(); OnPropertyChanged(); } } }
    public bool HasCompletedOnboarding { get => _settings.HasCompletedOnboarding; set { if (_settings.HasCompletedOnboarding != value) { _settings.HasCompletedOnboarding = value; Persist(); OnPropertyChanged(); } } }
    public PushToTalkTrigger PushToTalkTrigger { get => _settings.PushToTalkTrigger; set { if (_settings.PushToTalkTrigger != value) { _settings.PushToTalkTrigger = value; Persist(); OnPropertyChanged(); } } }
    public PushToTalkMode PushToTalkMode { get => _settings.PushToTalkMode; set { if (_settings.PushToTalkMode != value) { _settings.PushToTalkMode = value; Persist(); OnPropertyChanged(); } } }
    public bool EnableSystemAudioEar { get => _settings.EnableSystemAudioEar; set { if (_settings.EnableSystemAudioEar != value) { _settings.EnableSystemAudioEar = value; Persist(); OnPropertyChanged(); } } }
    public int SystemAudioBufferSeconds { get => _settings.SystemAudioBufferSeconds; set { if (_settings.SystemAudioBufferSeconds != value) { _settings.SystemAudioBufferSeconds = value; Persist(); OnPropertyChanged(); } } }
    public bool StealthOnScreenShare { get => _settings.StealthOnScreenShare; set { if (_settings.StealthOnScreenShare != value) { _settings.StealthOnScreenShare = value; Persist(); OnPropertyChanged(); } } }
    public CommandBarHotkey CommandBarHotkey { get => _settings.CommandBarHotkey; set { if (_settings.CommandBarHotkey != value) { _settings.CommandBarHotkey = value; Persist(); OnPropertyChanged(); } } }
    public AbortHotkey AbortHotkey { get => _settings.AbortHotkey; set { if (_settings.AbortHotkey != value) { _settings.AbortHotkey = value; Persist(); OnPropertyChanged(); } } }
    public bool EnableTtsBargeIn { get => _settings.EnableTtsBargeIn; set { if (_settings.EnableTtsBargeIn != value) { _settings.EnableTtsBargeIn = value; Persist(); OnPropertyChanged(); } } }
    public bool AutoEffortBump { get => _settings.AutoEffortBump; set { if (_settings.AutoEffortBump != value) { _settings.AutoEffortBump = value; Persist(); OnPropertyChanged(); } } }
    public bool UseOpenAIFastMode { get => _settings.UseOpenAIFastMode; set { if (_settings.UseOpenAIFastMode != value) { _settings.UseOpenAIFastMode = value; Persist(); OnPropertyChanged(); } } }
    public string OpenAIFastModel { get => _settings.OpenAIFastModel; set { if (_settings.OpenAIFastModel != value) { _settings.OpenAIFastModel = value; Persist(); OnPropertyChanged(); } } }
    public string OpenAIVisionModel { get => _settings.OpenAIVisionModel; set { if (_settings.OpenAIVisionModel != value) { _settings.OpenAIVisionModel = value; Persist(); OnPropertyChanged(); } } }
    public string OpenAIDeepModel { get => _settings.OpenAIDeepModel; set { if (_settings.OpenAIDeepModel != value) { _settings.OpenAIDeepModel = value; Persist(); OnPropertyChanged(); } } }
    public string AnthropicFastModel { get => _settings.AnthropicFastModel; set { if (_settings.AnthropicFastModel != value) { _settings.AnthropicFastModel = value; Persist(); OnPropertyChanged(); } } }
    public string AnthropicDeepModel { get => _settings.AnthropicDeepModel; set { if (_settings.AnthropicDeepModel != value) { _settings.AnthropicDeepModel = value; Persist(); OnPropertyChanged(); } } }
    public string CustomBaseUrl
    {
        get => _settings.CustomBaseUrl;
        set
        {
            if (_settings.CustomBaseUrl != value)
            {
                _settings.CustomBaseUrl = value;
                Persist();
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasKeylessLocalCustomEndpoint));
                OnPropertyChanged(nameof(HasUsablePrimaryProvider));
            }
        }
    }
    public string CustomModelId
    {
        get => _settings.CustomModelId;
        set
        {
            if (_settings.CustomModelId != value)
            {
                _settings.CustomModelId = value;
                Persist();
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasKeylessLocalCustomEndpoint));
                OnPropertyChanged(nameof(HasUsablePrimaryProvider));
            }
        }
    }
    public ModelCoordinateSpace CustomCoordinateSpace { get => _settings.CustomCoordinateSpace; set { if (_settings.CustomCoordinateSpace != value) { _settings.CustomCoordinateSpace = value; Persist(); OnPropertyChanged(); } } }

    public string OpenRouterModelId
    {
        get => string.IsNullOrWhiteSpace(_settings.OpenRouterModelId) ? OpenRouterCatalog.DefaultModel : _settings.OpenRouterModelId;
        set
        {
            var v = string.IsNullOrWhiteSpace(value) ? OpenRouterCatalog.DefaultModel : value.Trim();
            if (_settings.OpenRouterModelId != v) { _settings.OpenRouterModelId = v; Persist(); OnPropertyChanged(); }
        }
    }
    public bool HighResScreenshots { get => _settings.HighResScreenshots; set { if (_settings.HighResScreenshots != value) { _settings.HighResScreenshots = value; Persist(); OnPropertyChanged(); } } }
    public bool UseOpenAITerraForVision { get => _settings.UseOpenAITerraForVision; set { if (_settings.UseOpenAITerraForVision != value) { _settings.UseOpenAITerraForVision = value; Persist(); OnPropertyChanged(); } } }
    public bool EnableAnthropicWebSearch { get => _settings.EnableAnthropicWebSearch; set { if (_settings.EnableAnthropicWebSearch != value) { _settings.EnableAnthropicWebSearch = value; Persist(); OnPropertyChanged(); } } }
    public string? SelectedAudioInputDeviceId
    {
        get => _settings.SelectedAudioInputDeviceId;
        set
        {
            var v = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (_settings.SelectedAudioInputDeviceId != v) { _settings.SelectedAudioInputDeviceId = v; Persist(); OnPropertyChanged(); }
        }
    }
    public bool PreferBuiltInMicOverBluetooth { get => _settings.PreferBuiltInMicOverBluetooth; set { if (_settings.PreferBuiltInMicOverBluetooth != value) { _settings.PreferBuiltInMicOverBluetooth = value; Persist(); OnPropertyChanged(); } } }
    public bool ShowDeveloperControls { get => _settings.ShowDeveloperControls; set { if (_settings.ShowDeveloperControls != value) { _settings.ShowDeveloperControls = value; Persist(); OnPropertyChanged(); } } }
    public bool AllowShellCommands
    {
        get => _settings.AllowShellCommands && _settings.EnableShellAndScripts;
        set
        {
            if (_settings.AllowShellCommands != value || _settings.EnableShellAndScripts != value)
            {
                _settings.AllowShellCommands = value;
                _settings.EnableShellAndScripts = value;
                Persist();
                OnPropertyChanged();
                OnPropertyChanged(nameof(EnableShellAndScripts));
            }
        }
    }
    public bool ConfirmSends { get => _settings.ConfirmSends; set { if (_settings.ConfirmSends != value) { _settings.ConfirmSends = value; Persist(); OnPropertyChanged(); } } }
    public bool GuardUnrequestedLinks { get => _settings.GuardUnrequestedLinks; set { if (_settings.GuardUnrequestedLinks != value) { _settings.GuardUnrequestedLinks = value; Persist(); OnPropertyChanged(); } } }
    public bool ListeningEnabled
    {
        get => _settings.ListeningEnabled;
        set
        {
            if (_settings.ListeningEnabled != value || _isWakeListeningEnabled != value)
            {
                _settings.ListeningEnabled = value;
                _isWakeListeningEnabled = value;
                Persist();
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsWakeListeningEnabled));
            }
        }
    }
    public string CompletionCheckMode
    {
        get => string.IsNullOrWhiteSpace(_settings.CompletionCheckMode) ? "local" : _settings.CompletionCheckMode;
        set
        {
            var v = string.IsNullOrWhiteSpace(value) ? "local" : value.Trim();
            if (_settings.CompletionCheckMode != v) { _settings.CompletionCheckMode = v; Persist(); OnPropertyChanged(); }
        }
    }
    public string StatusPillPlacement
    {
        get => string.IsNullOrWhiteSpace(_settings.StatusPillPlacement) ? "topCenter" : _settings.StatusPillPlacement;
        set
        {
            var v = string.IsNullOrWhiteSpace(value) ? "topCenter" : value.Trim();
            if (_settings.StatusPillPlacement != v) { _settings.StatusPillPlacement = v; Persist(); OnPropertyChanged(); }
        }
    }
    public bool AlwaysShowCommandBar { get => _settings.AlwaysShowCommandBar; set { if (_settings.AlwaysShowCommandBar != value) { _settings.AlwaysShowCommandBar = value; Persist(); OnPropertyChanged(); } } }
    public bool ScreenshotEveryTurn { get => _settings.ScreenshotEveryTurn; set { if (_settings.ScreenshotEveryTurn != value) { _settings.ScreenshotEveryTurn = value; Persist(); OnPropertyChanged(); } } }
    public bool SnapNearMissClicks { get => _settings.SnapNearMissClicks; set { if (_settings.SnapNearMissClicks != value) { _settings.SnapNearMissClicks = value; Persist(); OnPropertyChanged(); } } }
    public bool NumberedMarksForCustomModels { get => _settings.NumberedMarksForCustomModels; set { if (_settings.NumberedMarksForCustomModels != value) { _settings.NumberedMarksForCustomModels = value; Persist(); OnPropertyChanged(); } } }
    public bool UseDeepEscalation { get => _settings.UseDeepEscalation; set { if (_settings.UseDeepEscalation != value) { _settings.UseDeepEscalation = value; Persist(); OnPropertyChanged(); } } }
    public bool UseLocalAddresseeFilter { get => _settings.UseLocalAddresseeFilter; set { if (_settings.UseLocalAddresseeFilter != value) { _settings.UseLocalAddresseeFilter = value; Persist(); OnPropertyChanged(); } } }
    public bool RequireWakeWordDuringMedia { get => _settings.RequireWakeWordDuringMedia; set { if (_settings.RequireWakeWordDuringMedia != value) { _settings.RequireWakeWordDuringMedia = value; Persist(); OnPropertyChanged(); } } }
    public bool PauseListeningWhenLocked { get => _settings.PauseListeningWhenLocked; set { if (_settings.PauseListeningWhenLocked != value) { _settings.PauseListeningWhenLocked = value; Persist(); OnPropertyChanged(); } } }

    public HashSet<string> ExcludedAppNameSet() => EnablePrivacyShield
        ? PrivacyAppPolicy.ParseExcludedAppNames(ExcludedPrivacyApps)
        : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    public void RecordUsage(int inputTokens, int cachedReadTokens, int outputTokens, double estimatedUsd)
    {
        lock (_usageLock)
        {
            _usageStats = new TokenUsageStats(
                _usageStats.TotalInputTokens + inputTokens,
                _usageStats.TotalCachedReadTokens + cachedReadTokens,
                _usageStats.TotalOutputTokens + outputTokens,
                _usageStats.TotalEstimatedUsd + estimatedUsd);
            _settings.MonthlyUsageBuckets = RollingUsageLedger.Record(
                _settings.MonthlyUsageBuckets, inputTokens, cachedReadTokens, outputTokens, estimatedUsd);
            _monthlyUsageStats = RollingUsageLedger.Aggregate(_settings.MonthlyUsageBuckets);
            Persist();
        }
        OnPropertyChanged(nameof(UsageStats));
        OnPropertyChanged(nameof(MonthlyUsageStats));
    }

    public void ResetMonthlyUsage()
    {
        lock (_usageLock)
        {
            _settings.MonthlyUsageBuckets = [];
            _monthlyUsageStats = new TokenUsageStats();
            Persist();
        }
        OnPropertyChanged(nameof(MonthlyUsageStats));
    }

    public void UpdateStreamingReply(string text, PointD? anchor = null, RectD? avoidRect = null)
    {
        var clean = PrivacyRedactor.RedactText(text).TrimStart();
        if (clean.Length == 0) return;

        if (ReplyText is null && RegionLuminanceSampler is not null)
        {
            var sampleRect = anchor is { } a
                ? new RectD(a.X - 160, a.Y - 40, 320, 80)
                : new RectD(600, 110, 320, 80);
            var luma = RegionLuminanceSampler(sampleRect);
            if (luma.HasValue) ReplyUseLightSurface = luma.Value < 0.44;
        }
        if (ReplyText is null || !IsReplyStreaming || avoidRect is not null)
            ReplyAvoidRect = avoidRect;
        _replyHideCts?.Cancel();
        IsReplyStreaming = true;
        ReplyAnchorPoint = anchor;
        ReplyText = clean;
    }

    public void RefreshReplySurfaceLuminance(RectD globalRect)
    {
        if (RegionLuminanceSampler is null || globalRect.IsEmpty) return;
        var luma = RegionLuminanceSampler(globalRect);
        if (luma.HasValue) ReplyUseLightSurface = luma.Value < 0.44;
    }

    public void DismissErrorPill()
    {
        _errorPillHideCts?.Cancel();
        ErrorPillLabel = null;
        if (Phase == JarvisPhase.Error)
            Phase = JarvisPhase.Sleeping;
    }

    public void ShowErrorPill(string label, double autoHideAfter = 8.0)
    {
        var clean = PrivacyRedactor.RedactText(label).Trim();
        ErrorPillLabel = clean.Length == 0 ? "Error" : clean;
        Phase = JarvisPhase.Error;
        ScheduleErrorPillAutoHide(ErrorPillLabel, Math.Max(0.05, autoHideAfter));
    }

    private void ScheduleErrorPillAutoHide(string expectedLabel, double delaySeconds)
    {
        _errorPillHideCts?.Cancel();
        var cts = new CancellationTokenSource();
        _errorPillHideCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(delaySeconds), cts.Token).ConfigureAwait(false);
                if (!cts.IsCancellationRequested && ErrorPillLabel == expectedLabel)
                {
                    ErrorPillLabel = null;
                    if (Phase == JarvisPhase.Error)
                        Phase = JarvisPhase.Sleeping;
                }
            }
            catch (OperationCanceledException) { }
        });
    }

    public void ShowReply(
        string text,
        double autoHideAfter = 6.0,
        bool speak = true,
        PointD? anchor = null,
        RectD? avoidRect = null,
        bool isError = false,
        string? actionLabel = null,
        Action? action = null)
    {
        var clean = PrivacyRedactor.RedactText(text).Trim();
        if (clean.Length == 0) return;

        bool invitesAnswer = ShortAnswerWindow.ReplyInvitesAnswer(clean);
        // Keep every reply card as one unified text block (what was heard stays in the log and tooltip).
        string display = clean;

        if (isError)
        {
            _errorPillHideCts?.Cancel();
            LastErrorMessage = clean;
            LastErrorAt = DateTimeOffset.UtcNow;
        }
        else
        {
            _errorPillHideCts?.Cancel();
            ErrorPillLabel = null;
        }

        bool wasStreaming = IsReplyStreaming;
        if (!wasStreaming && RegionLuminanceSampler is not null)
        {
            var sampleRect = anchor is { } a
                ? new RectD(a.X - 160, a.Y - 40, 320, 80)
                : new RectD(600, 110, 320, 80);
            var luma = RegionLuminanceSampler(sampleRect);
            if (luma.HasValue) ReplyUseLightSurface = luma.Value < 0.44;
        }
        IsReplyStreaming = false;
        IsReplyError = isError;
        ReplyActionLabel = string.IsNullOrWhiteSpace(actionLabel) ? null : actionLabel.Trim();
        ReplyAction = action;
        ReplyAnchorPoint = anchor;
        ReplyAvoidRect = avoidRect;
        ReplyText = display;

        if (invitesAnswer)
            ShortAnswerWindow.Open(Math.Max(autoHideAfter, 15.0));
        else
            ShortAnswerWindow.Close();

        if (speak && VoiceReplyChoice != DarianVoiceChoice.Off)
            ReplySpeakRequested?.Invoke(clean, EnableTtsBargeIn);

        double effective = Math.Max(autoHideAfter, Math.Min(14.0, clean.Length * 0.045 + 2.5));
        _lastReplyAutoHideSeconds = effective;

        if (Drawings.Any(d => !d.Persist))
            ExtendEphemeralDrawings(effective + 1.0);

        if (_isReplyHoverPaused)
        {
            _replyHideCts?.Cancel();
            return;
        }
        ScheduleReplyAutoHide(display, effective, isError);
    }

    public void InvokeReplyAction()
    {
        var act = ReplyAction;
        HideReply();
        try { act?.Invoke(); } catch { }
    }

    public void SetReplyHoverPaused(bool paused)
    {
        if (_isReplyHoverPaused == paused) return;
        _isReplyHoverPaused = paused;
        if (paused)
        {
            _replyHideCts?.Cancel();
        }
        else if (!IsReplyStreaming && ReplyText is { Length: > 0 } current)
        {
            double resume = Math.Clamp(_lastReplyAutoHideSeconds * 0.6, 2.5, 6.0);
            ScheduleReplyAutoHide(current, resume, IsReplyError);
        }
    }

    private void ScheduleReplyAutoHide(string expectedText, double delaySeconds, bool isError = false)
    {
        _replyHideCts?.Cancel();
        var cts = new CancellationTokenSource();
        _replyHideCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(delaySeconds), cts.Token).ConfigureAwait(false);
                if (!cts.IsCancellationRequested && !IsReplyStreaming && !_isReplyHoverPaused && ReplyText == expectedText)
                {
                    ReplyText = null;
                    ReplyAnchorPoint = null;
                    ReplyAvoidRect = null;
                    ReplyActionLabel = null;
                    ReplyAction = null;
                    IsReplyError = false;
                    ShortAnswerWindow.Close();
                    if (isError)
                    {
                        ErrorPillLabel = null;
                        if (Phase == JarvisPhase.Error)
                            Phase = JarvisPhase.Sleeping;
                    }
                }
            }
            catch (OperationCanceledException) { }
        });
    }

    public void HideReply()
    {
        _replyHideCts?.Cancel();
        bool wasError = IsReplyError;
        _isReplyHoverPaused = false;
        IsReplyStreaming = false;
        IsReplyError = false;
        ReplyText = null;
        ReplyAnchorPoint = null;
        ReplyAvoidRect = null;
        ReplyActionLabel = null;
        ReplyAction = null;
        ShortAnswerWindow.Close();
        if (wasError)
            DismissErrorPill();
    }

    public void DismissReply() => HideReply();

    private int SafeGetFrontmostPid()
    {
        try { return GetFrontmostPid?.Invoke() ?? 0; }
        catch { return 0; }
    }

    public void SetDrawings(
        IReadOnlyList<HUDDrawing> items,
        double ephemeralFadeSeconds = DefaultDrawingFadeSeconds,
        int? ownerPid = null,
        bool trackOwner = true)
    {
        if (items.Count == 0 || !trackOwner)
        {
            _drawingsOwnerPid = 0;
        }
        else
        {
            int own = Environment.ProcessId;
            int resolved = ownerPid ?? SafeGetFrontmostPid();
            if (resolved > 0 && resolved != own)
                _drawingsOwnerPid = resolved;
        }
        Drawings = items;
        _drawingsHideCts?.Cancel();
        _drawingsFadeAt = DateTimeOffset.MinValue;
        if (items.Any(d => !d.Persist))
            ScheduleEphemeralDrawingsFade(ephemeralFadeSeconds);
    }

    public void AddDrawings(
        IReadOnlyList<HUDDrawing> items,
        double ephemeralFadeSeconds = DefaultDrawingFadeSeconds,
        int? ownerPid = null,
        bool trackOwner = true)
    {
        if (items.Count == 0) return;
        var combined = new List<HUDDrawing>(Drawings.Count + items.Count);
        combined.AddRange(Drawings);
        combined.AddRange(items);
        if (combined.Count > 24)
            combined.RemoveRange(0, combined.Count - 24);
        SetDrawings(combined, ephemeralFadeSeconds, ownerPid, trackOwner);
    }

    public void ExtendEphemeralDrawings(double fadeSeconds)
    {
        if (!Drawings.Any(d => !d.Persist)) return;
        var desired = DateTimeOffset.UtcNow.AddSeconds(Math.Max(0.5, fadeSeconds));
        if (desired <= _drawingsFadeAt) return;
        ScheduleEphemeralDrawingsFade(Math.Max(0.5, fadeSeconds));
    }

    private void ScheduleEphemeralDrawingsFade(double fadeSeconds)
    {
        _drawingsHideCts?.Cancel();
        var clamped = Math.Max(0.5, fadeSeconds);
        _drawingsFadeAt = DateTimeOffset.UtcNow.AddSeconds(clamped);
        var cts = new CancellationTokenSource();
        _drawingsHideCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(clamped), cts.Token).ConfigureAwait(false);
                if (!cts.IsCancellationRequested)
                {
                    _drawingsFadeAt = DateTimeOffset.MinValue;
                    var remaining = Drawings.Where(d => d.Persist).ToList();
                    if (remaining.Count == 0) _drawingsOwnerPid = 0;
                    Drawings = remaining;
                }
            }
            catch (OperationCanceledException) { }
        });
    }

    public void ClearEphemeralDrawings()
    {
        _drawingsHideCts?.Cancel();
        _drawingsFadeAt = DateTimeOffset.MinValue;
        if (Drawings.Count == 0) { _drawingsOwnerPid = 0; return; }
        var remaining = Drawings.Where(d => d.Persist).ToList();
        if (remaining.Count == 0) _drawingsOwnerPid = 0;
        if (remaining.Count != Drawings.Count)
            Drawings = remaining;
    }

    public void ClearDrawings()
    {
        _drawingsHideCts?.Cancel();
        _drawingsFadeAt = DateTimeOffset.MinValue;
        _drawingsOwnerPid = 0;
        if (Drawings.Count > 0)
            Drawings = [];
    }

    /// <summary>
    /// Auto-clears on-screen annotations when the app they were drawn on loses focus or exits (ignoring Benson itself).
    /// </summary>
    public void HandleForegroundAppChanged(int activePid, int? terminatedPid = null, int? ownPid = null)
    {
        int owner = _drawingsOwnerPid;
        if (Drawings.Count == 0 || owner <= 0) return;
        if (terminatedPid is > 0 && terminatedPid.Value == owner)
        {
            ClearDrawings();
            return;
        }
        int selfPid = ownPid ?? Environment.ProcessId;
        if (activePid > 0 && activePid != selfPid && activePid != owner)
        {
            ClearDrawings();
        }
    }

    public bool IsDemoRunning { get; private set; }

    public void StartOfflineDemo(RectD screenBounds)
    {
        StopOfflineDemo();
        IsDemoRunning = true;
        var cts = new CancellationTokenSource();
        _demoCts = cts;

        double w = Math.Max(640, screenBounds.Width);
        double h = Math.Max(400, screenBounds.Height);
        double boxW = Math.Clamp(w * 0.24, 240, 380);
        double boxH = Math.Clamp(h * 0.16, 110, 170);
        double boxX = screenBounds.Left + w * 0.5 - boxW * 0.5;
        double boxY = screenBounds.Top + h * 0.44 - boxH * 0.5;

        LiveStatusText = "Demo preview";
        Phase = JarvisPhase.Acting;
        SetDrawings(
            [
                new HUDDrawing(
                    Guid.NewGuid(),
                    HUDDrawingKind.Box,
                    boxX,
                    boxY,
                    boxX + boxW,
                    boxY + boxH,
                    boxW,
                    boxH,
                    "Sample highlight",
                    "#63B3FF",
                    Persist: false)
            ],
            ephemeralFadeSeconds: 7.5,
            trackOwner: false);
        ShowReply(
            "Offline Demo\nThis is how Benson highlights regions on screen and displays live answers. Add an API key in Settings whenever you are ready.",
            autoHideAfter: 6.5,
            speak: false,
            anchor: new PointD(boxX, boxY));

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(6.8), cts.Token).ConfigureAwait(false);
                if (!cts.IsCancellationRequested)
                    StopOfflineDemo();
            }
            catch (OperationCanceledException) { }
        });
    }

    public void StopOfflineDemo()
    {
        var cts = Interlocked.Exchange(ref _demoCts, null);
        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }
        if (!IsDemoRunning) return;
        IsDemoRunning = false;
        if (Phase == JarvisPhase.Acting && LiveStatusText == "Demo preview")
        {
            LiveStatusText = string.Empty;
            Phase = JarvisPhase.Sleeping;
        }
        ClearEphemeralDrawings();
        HideReply();
    }

    public void ShowAgentCursor(PointD pt, double autoHideAfter = 0.75)
    {
        CursorOverlay.AgentCursorPoint = pt;
        _cursorHideCts?.Cancel();
        var cts = new CancellationTokenSource();
        _cursorHideCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(autoHideAfter), cts.Token).ConfigureAwait(false);
                if (!cts.IsCancellationRequested) CursorOverlay.AgentCursorPoint = null;
            }
            catch (OperationCanceledException) { }
        });
    }

    public void HideAgentCursor()
    {
        _cursorHideCts?.Cancel();
        CursorOverlay.AgentCursorPoint = null;
    }

    public void ShowUndoChip(string summary, double durationSeconds = 4.2)
    {
        LastTaskUndoSummary = summary;
        CanUndoLastTask = true;
        _undoHideCts?.Cancel();
        var cts = new CancellationTokenSource();
        _undoHideCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(durationSeconds), cts.Token).ConfigureAwait(false);
                if (!cts.IsCancellationRequested)
                {
                    CanUndoLastTask = false;
                    LastTaskUndoSummary = string.Empty;
                }
            }
            catch (OperationCanceledException) { }
        });
    }

    public void HideUndoChip()
    {
        _undoHideCts?.Cancel();
        CanUndoLastTask = false;
        LastTaskUndoSummary = string.Empty;
    }

    public void ClearBackgroundPip()
    {
        BackgroundPipThumbnail = null;
        BackgroundPipTabId = null;
        BackgroundPipTabTitle = string.Empty;
    }

    public IReadOnlyList<string> GetRecentLog()
    {
        lock (_logLock) return [.. _recentLog];
    }

    public void AppendLog(string message)
    {
        var safe = PrivacyRedactor.RedactText(message).Trim();
        if (safe.Length == 0) return;
        var line = $"[{DateTime.Now:HH:mm:ss}] {safe}";
        bool scheduleFlush = false;
        lock (_logLock)
        {
            _recentLog.Add(line);
            if (_recentLog.Count > 80) _recentLog.RemoveRange(0, _recentLog.Count - 80);
            if (!_logFlushPending)
            {
                _logFlushPending = true;
                scheduleFlush = true;
            }
        }
        LogChanged?.Invoke();
        OnPropertyChanged(nameof(GetRecentLog));
        if (scheduleFlush)
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(250).ConfigureAwait(false);
                FlushLogNow();
            });
        }
    }

    public void ClearLog()
    {
        lock (_logLock) _recentLog.Clear();
        LogChanged?.Invoke();
        OnPropertyChanged(nameof(GetRecentLog));
        FlushLogNow();
    }

    public void FlushLogNow()
    {
        lock (_flushIoLock)
        {
            string content;
            lock (_logLock)
            {
                _logFlushPending = false;
                content = string.Join(Environment.NewLine, _recentLog) + (_recentLog.Count > 0 ? Environment.NewLine : string.Empty);
            }
            string? tmp = null;
            try
            {
                var dir = Path.GetDirectoryName(_eventsLogPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                tmp = $"{_eventsLogPath}.{Guid.NewGuid():N}.tmp";
                File.WriteAllText(tmp, content, Encoding.UTF8);
                File.Move(tmp, _eventsLogPath, overwrite: true);
            }
            catch
            {
                if (tmp is not null)
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                }
            }
        }
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
