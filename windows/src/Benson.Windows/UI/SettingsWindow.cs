using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Benson.Core.Abstractions;
using Benson.Core.Audio;
using Benson.Core.Brain;
using Benson.Core.MCP;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.State;
using Benson.Core.Updates;
using Benson.Windows.Hands;
using Benson.Windows.Security;
using Microsoft.Win32;
using Wpf = System.Windows;
using WpfControls = System.Windows.Controls;
using WpfData = System.Windows.Data;
using WpfInput = System.Windows.Input;
using WpfMedia = System.Windows.Media;
using WpfPrimitives = System.Windows.Controls.Primitives;
using WpfShapes = System.Windows.Shapes;
using WpfThreading = System.Windows.Threading;

namespace Benson.Windows.UI;

/// <summary>
/// Sleek dark 444×600 borderless rounded Settings popover window docked above the Windows taskbar.
/// Mirrors SettingsView.swift cards and reports visibility/frame into AppState.PopoverMetrics.
/// </summary>
public sealed class SettingsWindow : Wpf.Window, IDisposable
{
    private const double PopoverWidth = 444.0;
    private const double PopoverHeight = 600.0;
    private const int MaxOllamaResponseBytes = 1024 * 1024;
    private const string OllamaBaseUrl = "http://127.0.0.1:11434/v1";
    private const string OllamaTagsUrl = "http://127.0.0.1:11434/api/tags";
    private const string VercelBaseUrl = "https://ai-gateway.vercel.sh/v1";
    private const string VercelModelId = "deepseek/deepseek-v4.1-flash-1017-ultrafast";
    private const string StartupRunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupRunValueName = "Benson";

    private static readonly HttpClient OllamaHttp = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        ConnectTimeout = TimeSpan.FromSeconds(2)
    })
    {
        Timeout = TimeSpan.FromSeconds(5)
    };

    private readonly AppState _appState;
    private readonly ISecretStore _secrets;
    private readonly JarvisMemoryStore _memory;
    private readonly ISystemToolsEngine _tools;
    private readonly ITtsPlayer _tts;
    private readonly IScreenVisionEngine _vision;
    private readonly Func<bool> _isEarlybirdAvailable;
    private readonly Action _onOpenCommandBar;
    private readonly Action<bool> _onToggleWakeListening;
    private readonly Action _onNewSession;
    private readonly Action<string> _onRunCommand;
    private readonly Action _onEmergencyStop;
    private readonly Action _onDownloadParakeet;
    private readonly Action _onRemoveParakeet;
    private readonly Action _onDownloadSileroVad;
    private readonly Action _onRefreshPermissions;
    private readonly Action _onQuit;
    private readonly Action? _onTryDemo;
    private readonly Action? _onRerunSetup;
    private readonly IAudioInputDeviceProvider? _audioInputDevices;
    private readonly Func<string?>? _getMicFailureDetail;
    private readonly Action? _onRetryMicrophone;

    // Header
    private readonly WpfShapes.Ellipse _statusDot;
    private readonly WpfControls.Border _usageCapsule;
    private readonly WpfControls.TextBlock _usageCapsuleText;
    private readonly WpfControls.TextBlock _subtitleText;
    private readonly WpfControls.CheckBox _wakeToggle;
    private readonly WpfControls.Button _cmdBarButton;
    private readonly WpfControls.Border _updateBanner;
    private readonly WpfControls.TextBlock _updateBannerText;

    // Session bar
    private readonly WpfControls.TextBlock _sessionIcon;
    private readonly WpfControls.TextBlock _sessionLabel;
    private readonly WpfControls.Button _clearDrawingsBtn;
    private readonly WpfControls.Button _newSessionBtn;

    // API Keys card
    private readonly Dictionary<LLMProviderChoice, WpfControls.Button> _providerButtons = [];
    private readonly WpfControls.Border _modelBadge;
    private readonly WpfControls.TextBlock _modelBadgeText;
    private readonly KeyRowControls _anthropicKeyRow;
    private readonly KeyRowControls _openAIKeyRow;
    private readonly WpfControls.StackPanel _openRouterPanel;
    private readonly KeyRowControls _openRouterKeyRow;
    private readonly OpenRouterModelPickerControl _openRouterPicker;
    private readonly WpfControls.StackPanel _customKeyCardPanel;
    private readonly KeyRowControls _customKeyCardRow;
    private readonly WpfControls.Border _providerReadinessBanner;
    private readonly WpfControls.TextBlock _providerReadinessText;
    private readonly WpfControls.TextBlock _providerCompatNote;
    private readonly WpfControls.TextBlock _keyStatusNote;
    private readonly Dictionary<ReasoningEffortLevel, WpfControls.Button> _effortButtons = [];
    private readonly WpfControls.TextBlock _effortNoteText;

    // Listening & Privacy card
    private readonly WpfControls.TextBox _wakeWordBox;
    private readonly WpfControls.ProgressBar _micBar;
    private readonly WpfControls.TextBlock _micIcon;
    private readonly WpfControls.TextBlock _lastHeardText;
    private readonly WpfControls.ComboBox _micDeviceCombo;
    private readonly WpfControls.CheckBox _preferBuiltInMicToggle;
    private readonly WpfControls.Border _micFailureBanner;
    private readonly WpfControls.TextBlock _micFailureText;
    private readonly WpfControls.ComboBox _sttModeCombo;
    private readonly WpfControls.ComboBoxItem _sttEarlybirdItem;
    private readonly WpfControls.ComboBoxItem _sttParakeetItem;
    private readonly Dictionary<ParakeetModelChoice, WpfControls.Button> _parakeetModelButtons = [];
    private readonly WpfControls.StackPanel _parakeetStatusPanel;
    private readonly WpfControls.TextBlock _localVoiceStatusText;
    private readonly WpfControls.Button _addParakeetBtn;
    private readonly WpfControls.Button _removeParakeetBtn;
    private readonly WpfControls.TextBlock _parakeetNoteText;
    private readonly WpfControls.TextBlock _openAISttNoteText;
    private readonly WpfControls.StackPanel _groqSttPanel;
    private readonly KeyRowControls _groqKeyRow;
    private readonly WpfControls.TextBlock _windowsSttNoteText;
    private readonly Dictionary<DarianVoiceChoice, WpfControls.Button> _voiceButtons = [];
    private readonly WpfControls.Button _voicePreviewBtn;
    private readonly WpfControls.TextBlock _voiceNoteText;
    private readonly WpfControls.CheckBox _backgroundModeToggle;
    private readonly WpfControls.CheckBox _privacyShieldToggle;
    private readonly WpfControls.TextBlock _privacySubtitleText;
    private readonly WpfControls.StackPanel _blockedAppsSection;
    private readonly WpfControls.WrapPanel _blockedAppsWrap;
    private readonly WpfControls.TextBox _addBlockedAppBox;
    private string _lastBlockedAppsCsv = "\0";

    // Permissions & Quick Command card
    private readonly PermPillControls _permMic;
    private readonly PermPillControls _permSpeech;
    private readonly PermPillControls _permAx;
    private readonly PermPillControls _permScreen;
    private readonly WpfControls.TextBox _manualCmdBox;
    private readonly WpfControls.TextBlock _manualCmdPlaceholder;
    private readonly WpfControls.Button _stopCmdBtn;
    private readonly WpfControls.TextBlock _hotkeyHintText;

    // Advanced Expander
    private readonly WpfControls.CheckBox _showDeveloperControlsToggle;
    private readonly WpfControls.StackPanel _developerControlsPanel;
    private readonly WpfControls.CheckBox _useCustomEndpointToggle;
    private readonly WpfControls.StackPanel _customEndpointPanel;
    private readonly WpfControls.Button _presetVercelBtn;
    private readonly WpfControls.Button _presetOllamaBtn;
    private readonly WpfControls.Button _presetLmStudioBtn;
    private readonly WpfControls.Button _presetVllmBtn;
    private readonly Dictionary<ModelCoordinateSpace, WpfControls.Button> _customCoordButtons = [];
    private readonly WpfControls.TextBlock _customCoordNoteText;
    private readonly WpfControls.Button _detectOllamaBtn;
    private readonly WpfControls.WrapPanel _ollamaModelsWrap;
    private readonly WpfControls.TextBlock _ollamaStatusText;
    private readonly WpfControls.TextBox _customBaseUrlBox;
    private readonly WpfControls.TextBox _customModelIdBox;
    private readonly KeyRowControls _customKeyAdvRow;
    private readonly KeyRowControls _geminiKeyRow;
    private readonly WpfControls.TextBlock _geminiNoteText;
    private readonly KeyRowControls _jevKeyRow;
    private readonly WpfControls.TextBlock _jevNoteText;
    private readonly WpfControls.CheckBox _autoEffortToggle;
    private readonly Wpf.UIElement _openAIFastModeRow;
    private readonly WpfControls.CheckBox _openAIFastModeToggle;
    private readonly Wpf.UIElement _openAITerraVisionRow;
    private readonly WpfControls.CheckBox _openAITerraVisionToggle;
    private readonly WpfControls.CheckBox _anthropicWebSearchToggle;
    private readonly WpfControls.CheckBox _chimesToggle;
    private readonly WpfControls.Grid _bargeInRow;
    private readonly WpfControls.CheckBox _bargeInToggle;
    private readonly WpfControls.CheckBox _sileroToggle;
    private readonly WpfControls.TextBlock _sileroSubtitleText;
    private readonly WpfControls.Button _downloadSileroBtn;
    private readonly WpfControls.ComboBox _pttTriggerCombo;
    private readonly WpfControls.Grid _pttModeRow;
    private readonly WpfControls.ComboBox _pttModeCombo;
    private readonly WpfControls.CheckBox _pauseWhenLockedToggle;
    private readonly WpfControls.CheckBox _highResScreenshotsToggle;
    private readonly WpfControls.CheckBox _activeWindowCropToggle;
    private readonly WpfControls.TextBlock _historyTurnsLabel;
    private readonly WpfControls.CheckBox _shellScriptsToggle;
    private readonly WpfControls.CheckBox _browserCdpToggle;
    private readonly Wpf.UIElement _cdpPortContainer;
    private readonly WpfControls.TextBox _cdpPortBox;
    private readonly WpfControls.CheckBox _confirmRiskyToggle;
    private readonly WpfControls.CheckBox _confirmSendsToggle;
    private readonly WpfControls.CheckBox _guardLinksToggle;
    private readonly WpfControls.CheckBox _stealthToggle;
    private readonly WpfControls.ComboBox _pillPlacementCombo;
    private readonly WpfControls.CheckBox _launchAtLoginToggle;
    private readonly WpfControls.TextBlock _launchAtLoginSubtitle;
    private readonly WpfControls.CheckBox _updatesToggle;
    private readonly WpfControls.TextBlock _updatesSubtitle;
    private readonly WpfControls.ComboBox _cmdBarHotkeyCombo;
    private readonly WpfControls.CheckBox _alwaysShowCommandBarToggle;
    private readonly WpfControls.ComboBox _abortHotkeyCombo;
    private readonly WpfControls.CheckBox _systemAudioEarToggle;
    private readonly WpfControls.Grid _systemAudioBufferRow;
    private readonly Dictionary<int, WpfControls.Button> _bufferButtons = [];
    private readonly WpfControls.TextBlock _memorySubtitleText;
    private readonly WpfControls.Button _copyMcpBtn;
    private readonly WpfControls.Button _copyDiagnosticsBtn;
    private readonly WpfControls.TextBlock _footerInfoText;
    private readonly WpfControls.Button _reset30dBtn;
    private readonly WpfControls.Button _clearLogBtn;
    private readonly WpfControls.Border _logBoxBorder;
    private readonly WpfControls.TextBlock _logBoxText;

    private readonly string _versionString;
    private readonly string _defaultBrowser;
    private bool _isSyncing;
    private bool _suppressDeactivateHide;
    private bool _hasBeenPositioned;
    private bool _isDetectingOllama;
    private int _keyValidationGen;
    private CancellationTokenSource? _keyValidationCts;
    private bool _disposed;

    public SettingsWindow(
        AppState appState,
        ISecretStore secrets,
        JarvisMemoryStore memory,
        ISystemToolsEngine tools,
        ITtsPlayer tts,
        IScreenVisionEngine vision,
        Func<bool> isEarlybirdAvailable,
        Action onOpenCommandBar,
        Action<bool> onToggleWakeListening,
        Action onNewSession,
        Action<string> onRunCommand,
        Action onEmergencyStop,
        Action onDownloadParakeet,
        Action onRemoveParakeet,
        Action onDownloadSileroVad,
        Action onRefreshPermissions,
        Action onQuit,
        Action? onTryDemo = null,
        Action? onRerunSetup = null,
        IAudioInputDeviceProvider? audioInputDevices = null,
        Func<string?>? getMicFailureDetail = null,
        Action? onRetryMicrophone = null)
    {
        _appState = appState;
        _secrets = secrets;
        _memory = memory;
        _tools = tools;
        _tts = tts;
        _vision = vision;
        _isEarlybirdAvailable = isEarlybirdAvailable;
        _onOpenCommandBar = onOpenCommandBar;
        _onToggleWakeListening = onToggleWakeListening;
        _onNewSession = onNewSession;
        _onRunCommand = onRunCommand;
        _onEmergencyStop = onEmergencyStop;
        _onDownloadParakeet = onDownloadParakeet;
        _onRemoveParakeet = onRemoveParakeet;
        _onDownloadSileroVad = onDownloadSileroVad;
        _onRefreshPermissions = onRefreshPermissions;
        _onQuit = onQuit;
        _onTryDemo = onTryDemo;
        _onRerunSetup = onRerunSetup;
        _audioInputDevices = audioInputDevices;
        _getMicFailureDetail = getMicFailureDetail;
        _onRetryMicrophone = onRetryMicrophone;

        var ver = Assembly.GetExecutingAssembly().GetName().Version;
        _versionString = ver is not null ? $"v{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}" : "v0.5.8";
        _defaultBrowser = SafeDefaultBrowser();

        Title = "Benson Settings";
        Width = PopoverWidth;
        Height = PopoverHeight;
        AllowsTransparency = true;
        WindowStyle = Wpf.WindowStyle.None;
        Background = WpfHelpers.TransparentBrush;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = Wpf.ResizeMode.NoResize;
        FontFamily = WpfHelpers.UiFont;
        Foreground = WpfHelpers.TextPrimaryBrush;

        WpfHelpers.ApplyOverlayWindowStyles(this, clickThrough: false, noActivate: false);
        WpfHelpers.SetStealthExcludeFromCapture(this, true);

        var contentStack = new WpfControls.StackPanel
        {
            Orientation = WpfControls.Orientation.Vertical,
            Margin = new Wpf.Thickness(15, 14, 15, 16)
        };

        // 1. Header
        var header = BuildHeader(out _statusDot, out _usageCapsule, out _usageCapsuleText, out _subtitleText, out _cmdBarButton, out _wakeToggle);
        header.Margin = new Wpf.Thickness(0, 0, 0, 10);
        contentStack.Children.Add(header);

        var (updateBanner, updateBannerText) = BuildUpdateBanner();
        _updateBanner = updateBanner;
        _updateBannerText = updateBannerText;
        _updateBanner.Margin = new Wpf.Thickness(0, 0, 0, 10);
        _updateBanner.Visibility = Wpf.Visibility.Collapsed;
        contentStack.Children.Add(_updateBanner);

        // 2. Session bar
        var sessionBar = BuildSessionBar(out _sessionIcon, out _sessionLabel, out _clearDrawingsBtn, out _newSessionBtn);
        sessionBar.Margin = new Wpf.Thickness(0, 0, 0, 10);
        contentStack.Children.Add(sessionBar);

        // 3. API Keys card
        var apiCard = BuildApiCard(
            out _modelBadge, out _modelBadgeText,
            out _anthropicKeyRow, out _openAIKeyRow,
            out _openRouterPanel, out _openRouterKeyRow, out _openRouterPicker,
            out _customKeyCardPanel, out _customKeyCardRow,
            out _providerReadinessBanner, out _providerReadinessText,
            out _providerCompatNote, out _keyStatusNote, out _effortNoteText);
        apiCard.Margin = new Wpf.Thickness(0, 0, 0, 10);
        contentStack.Children.Add(apiCard);

        // 4. Listening & Privacy card
        var listeningCard = BuildListeningAndPrivacyCard(
            out _wakeWordBox, out _micIcon, out _micBar, out _lastHeardText,
            out _micDeviceCombo, out _preferBuiltInMicToggle, out _micFailureBanner, out _micFailureText,
            out _sttModeCombo, out _sttEarlybirdItem, out _sttParakeetItem, out _parakeetStatusPanel,
            out _localVoiceStatusText, out _addParakeetBtn, out _removeParakeetBtn, out _parakeetNoteText,
            out _openAISttNoteText, out _groqSttPanel, out _groqKeyRow, out _windowsSttNoteText,
            out _voicePreviewBtn, out _voiceNoteText,
            out _backgroundModeToggle, out _privacyShieldToggle, out _privacySubtitleText,
            out _blockedAppsSection, out _blockedAppsWrap, out _addBlockedAppBox);
        listeningCard.Margin = new Wpf.Thickness(0, 0, 0, 10);
        contentStack.Children.Add(listeningCard);

        // 5. Permissions & Quick Command card
        var permCard = BuildPermissionsAndCommandCard(
            out _permMic, out _permSpeech, out _permAx, out _permScreen,
            out _manualCmdBox, out _manualCmdPlaceholder, out _stopCmdBtn, out _hotkeyHintText);
        permCard.Margin = new Wpf.Thickness(0, 0, 0, 10);
        contentStack.Children.Add(permCard);

        // 6. Collapsible Advanced & Activity Log Expander
        var advanced = BuildAdvancedExpander(
            out _showDeveloperControlsToggle, out _developerControlsPanel,
            out _useCustomEndpointToggle, out _customEndpointPanel,
            out _presetVercelBtn, out _presetOllamaBtn, out _presetLmStudioBtn, out _presetVllmBtn,
            out _detectOllamaBtn, out _ollamaModelsWrap, out _ollamaStatusText,
            out _customBaseUrlBox, out _customModelIdBox, out _customCoordNoteText, out _customKeyAdvRow,
            out _geminiKeyRow, out _geminiNoteText, out _jevKeyRow, out _jevNoteText,
            out _autoEffortToggle, out _openAIFastModeRow, out _openAIFastModeToggle,
            out _openAITerraVisionRow, out _openAITerraVisionToggle, out _anthropicWebSearchToggle,
            out _chimesToggle, out _bargeInRow, out _bargeInToggle,
            out _sileroToggle, out _sileroSubtitleText, out _downloadSileroBtn,
            out _pttTriggerCombo, out _pttModeRow, out _pttModeCombo, out _pauseWhenLockedToggle,
            out _highResScreenshotsToggle, out _activeWindowCropToggle, out _historyTurnsLabel, out _shellScriptsToggle,
            out _browserCdpToggle, out _cdpPortContainer, out _cdpPortBox,
            out _confirmRiskyToggle, out _confirmSendsToggle, out _guardLinksToggle,
            out _stealthToggle, out _pillPlacementCombo,
            out _launchAtLoginToggle, out _launchAtLoginSubtitle,
            out _updatesToggle, out _updatesSubtitle,
            out _cmdBarHotkeyCombo, out _alwaysShowCommandBarToggle, out _abortHotkeyCombo,
            out _systemAudioEarToggle, out _systemAudioBufferRow,
            out _memorySubtitleText, out _copyMcpBtn, out _copyDiagnosticsBtn,
            out _footerInfoText, out _reset30dBtn, out _clearLogBtn,
            out _logBoxBorder, out _logBoxText);
        contentStack.Children.Add(advanced);

        var scroll = new WpfControls.ScrollViewer
        {
            Content = contentStack,
            VerticalScrollBarVisibility = WpfControls.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = WpfControls.ScrollBarVisibility.Disabled,
            PanningMode = WpfControls.PanningMode.VerticalOnly,
            CanContentScroll = false
        };

        var outer = new WpfControls.Border
        {
            Background = WpfHelpers.HexBrush("#F714161B"),
            BorderBrush = WpfHelpers.HexBrush("#2AFFFFFF"),
            BorderThickness = new Wpf.Thickness(1),
            CornerRadius = new Wpf.CornerRadius(14),
            SnapsToDevicePixels = true,
            Child = scroll
        };

        // Keep window draggable from the header area without blocking buttons/toggles
        header.Background = WpfHelpers.TransparentBrush;
        header.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == WpfInput.MouseButtonState.Pressed)
            {
                try { DragMove(); } catch { }
            }
        };

        Content = outer;

        LocationChanged += (_, _) =>
        {
            if (IsVisible) _appState.PopoverMetrics.SetPopoverVisible(true, CurrentDipFrame());
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                _appState.PopoverMetrics.SetPopoverVisible(true, CurrentDipFrame());
            }
            else
            {
                ClearAllPasswordBoxes();
                _appState.PopoverMetrics.SetPopoverVisible(false, null);
            }
        };
        Deactivated += (_, _) =>
        {
            if (!_suppressDeactivateHide && IsVisible)
                HideWindow();
        };
        Closing += (_, e) =>
        {
            if (!_disposed)
            {
                e.Cancel = true;
                HideWindow();
            }
        };

        _appState.PropertyChanged += OnAppStatePropertyChanged;
        _appState.DrawingsChanged += OnDrawingsChanged;
        _appState.LogChanged += OnLogChanged;
        _appState.PopoverMetrics.PropertyChanged += OnPopoverMetricsChanged;

        WpfHelpers.EnsureWindowHandle(this);
        RefreshMicDeviceDropdown();
        SyncAllFromState();
        SyncMetricsFromState();
        SyncLogFromState();
    }

    public void RefreshMicStatus()
    {
        RunOnUi(() =>
        {
            if (_disposed) return;
            RefreshMicDeviceDropdown();
            SyncMicFailureBanner();
        });
    }

    public void ToggleWindow()
    {
        RunOnUi(() =>
        {
            if (IsVisible) HideWindow();
            else ShowWindow();
        });
    }

    public void ShowWindow()
    {
        RunOnUi(() =>
        {
            if (_disposed) return;

            _appState.RefreshSecretStatus();
            _appState.IsEarlybirdAvailable = _isEarlybirdAvailable();
            _onRefreshPermissions();
            RefreshMicDeviceDropdown();
            SyncAllFromState();
            SyncMetricsFromState();
            SyncLogFromState();
            if (_appState.ProviderChoice == LLMProviderChoice.OpenRouter)
                _openRouterPicker.EnsureLoaded();

            if (!_hasBeenPositioned || !IsPositionOnAnyScreen())
            {
                DockNearBottomRight();
                _hasBeenPositioned = true;
            }

            _suppressDeactivateHide = true;
            try
            {
                Show();
                WpfHelpers.SetStealthExcludeFromCapture(this, true);
                Topmost = true;
                Activate();
                _appState.PopoverMetrics.SetPopoverVisible(true, CurrentDipFrame());
            }
            finally
            {
                Dispatcher.BeginInvoke(WpfThreading.DispatcherPriority.Background, new Action(() =>
                {
                    _suppressDeactivateHide = false;
                }));
            }
        });
    }

    public void HideWindow()
    {
        RunOnUi(() =>
        {
            if (_disposed) return;
            ClearAllPasswordBoxes();
            if (IsVisible) Hide();
            _appState.PopoverMetrics.SetPopoverVisible(false, null);
        });
    }

    protected override void OnDpiChanged(Wpf.DpiScale oldDpi, Wpf.DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (!_disposed)
            WpfHelpers.SetStealthExcludeFromCapture(this, true);
    }

    private void ClearAllPasswordBoxes()
    {
        _anthropicKeyRow.Box.Clear();
        _openAIKeyRow.Box.Clear();
        _openRouterKeyRow.Box.Clear();
        _customKeyCardRow.Box.Clear();
        _customKeyAdvRow.Box.Clear();
        _geminiKeyRow.Box.Clear();
        _jevKeyRow.Box.Clear();
        _groqKeyRow.Box.Clear();
    }

    private void DockNearBottomRight()
    {
        var primary = WpfHelpers.GetPrimaryScreenInfo();
        var wa = primary.DipWorkArea;
        Left = Math.Max(wa.Left + 8, wa.Right - PopoverWidth - 12);
        Top = Math.Max(wa.Top + 8, wa.Bottom - PopoverHeight - 12);
    }

    private bool IsPositionOnAnyScreen()
    {
        var pt = new PointD(Left + PopoverWidth * 0.5, Top + 40);
        return WpfHelpers.GetAllScreensDipBounds().Any(b => b.Contains(pt));
    }

    private RectD CurrentDipFrame() => WpfHelpers.GetWindowPhysicalBounds(this);

    private string SafeDefaultBrowser()
    {
        try
        {
            var b = _tools.DefaultBrowserName();
            return string.IsNullOrWhiteSpace(b) ? "Default" : b;
        }
        catch { return "Default"; }
    }

    // MARK: - Event Listeners

    private void OnAppStatePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppState.GetRecentLog)) return;
        RunOnUi(SyncAllFromState);
    }

    private void OnDrawingsChanged() => RunOnUi(SyncAllFromState);
    private void OnLogChanged() => RunOnUi(SyncLogFromState);

    private void OnPopoverMetricsChanged(object? sender, PropertyChangedEventArgs e)
    {
        RunOnUi(SyncMetricsFromState);
    }

    // MARK: - Sync From State

    private void SyncAllFromState()
    {
        if (_disposed) return;
        _isSyncing = true;
        try
        {
            // Header
            var dotColor = ResolveStatusColor();
            _statusDot.Fill = WpfHelpers.BrushOf(dotColor);
            _statusDot.Effect = WpfHelpers.MakeShadow(blurRadius: 8, shadowDepth: 0, opacity: 0.7, color: dotColor);

            var monthly = _appState.MonthlyUsageStats;
            bool hasMonthly = monthly.TotalInputTokens > 0 || monthly.TotalCachedReadTokens > 0 || monthly.TotalEstimatedUsd > 0;
            _usageCapsule.Visibility = hasMonthly ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            if (hasMonthly)
            {
                _usageCapsuleText.Text = $"{monthly.FormattedCost} / 30d \u00B7 {monthly.CacheHitPercent}% cached";
                _usageCapsule.ToolTip = $"Last 30 days: {monthly.FormattedCost} \u00B7 Session: {_appState.UsageStats.FormattedCost} \u00B7 {monthly.CacheHitPercent}% cached";
            }

            _cmdBarButton.ToolTip = $"Open Command Bar ({_appState.CommandBarHotkey.DisplayName()})";
            _wakeToggle.IsChecked = _appState.IsWakeListeningEnabled;
            SyncSubtitle();

            bool hasUpdate = !string.IsNullOrEmpty(_appState.AvailableUpdateTag);
            _updateBanner.Visibility = hasUpdate ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            if (hasUpdate)
                _updateBannerText.Text = $"Update available: {_appState.AvailableUpdateTag}";

            // Session bar
            int turns = Math.Max(1, _appState.SessionTurnCount / 2);
            bool hasHistory = _appState.SessionTurnCount > 0;
            _sessionIcon.Text = hasHistory ? "\uD83D\uDCAC" : "\u25CF";
            _sessionIcon.FontSize = hasHistory ? 12 : 9;
            _sessionIcon.Foreground = hasHistory ? WpfHelpers.AccentBlueBrush : WpfHelpers.TextSecondaryBrush;
            _sessionLabel.Text = hasHistory ? $"Session active \u00B7 {turns} {(turns == 1 ? "turn" : "turns")}" : "Fresh session ready";
            _sessionLabel.Foreground = hasHistory ? WpfHelpers.TextPrimaryBrush : WpfHelpers.TextSecondaryBrush;
            _clearDrawingsBtn.Visibility = _appState.Drawings.Count > 0 ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            _newSessionBtn.Background = hasHistory ? WpfHelpers.AccentBlueBrush : WpfHelpers.HexBrush("#1CFFFFFF");

            // Provider selector (3 main options: Anthropic | OpenAI | OpenRouter; Custom lives in Advanced)
            var provider = _appState.ProviderChoice == LLMProviderChoice.Auto ? LLMProviderChoice.Anthropic : _appState.ProviderChoice;
            foreach (var (choice, btn) in _providerButtons)
                ApplySegmentStyle(btn, choice == provider);

            _anthropicKeyRow.Row.Visibility = provider == LLMProviderChoice.Anthropic ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            _openAIKeyRow.Row.Visibility = provider == LLMProviderChoice.OpenAI ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            _openRouterPanel.Visibility = provider == LLMProviderChoice.OpenRouter ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            _customKeyCardPanel.Visibility = provider == LLMProviderChoice.Custom ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;

            if (provider == LLMProviderChoice.OpenRouter)
            {
                _openRouterPicker.SelectedModelId = _appState.OpenRouterModelId;
                _openRouterPicker.EnsureLoaded();
            }

            if (provider == LLMProviderChoice.Anthropic)
            {
                _modelBadgeText.Text = "Claude Haiku 5.5 \u00B7 Recommended";
                _modelBadge.Background = WpfHelpers.HexBrush("#243A9BFF");
                _providerCompatNote.Visibility = Wpf.Visibility.Collapsed;
            }
            else if (provider == LLMProviderChoice.OpenAI)
            {
                _modelBadgeText.Text = "GPT-6 Luna";
                _modelBadge.Background = WpfHelpers.HexBrush("#18FFFFFF");
                _providerCompatNote.Foreground = WpfHelpers.TextMutedBrush;
                _providerCompatNote.Text = "Benson is tuned best for Claude Haiku 5.5.";
                _providerCompatNote.Visibility = Wpf.Visibility.Visible;
            }
            else if (provider == LLMProviderChoice.OpenRouter)
            {
                string orModel = _appState.OpenRouterModelId;
                _modelBadgeText.Text = orModel;
                _modelBadge.Background = OpenRouterCatalog.UsesAnthropicMessagesApi(orModel)
                    ? WpfHelpers.HexBrush("#243A9BFF")
                    : WpfHelpers.HexBrush("#18FFFFFF");
                if (OpenRouterCatalog.UsesAnthropicMessagesApi(orModel))
                {
                    _providerCompatNote.Foreground = WpfHelpers.TextMutedBrush;
                    _providerCompatNote.Text = "Uses OpenRouter Anthropic Messages API for prompt caching & adaptive thinking.";
                    _providerCompatNote.Visibility = Wpf.Visibility.Visible;
                }
                else
                {
                    _providerCompatNote.Foreground = WpfHelpers.TextMutedBrush;
                    _providerCompatNote.Text = "Tuned best for Claude Haiku 5.5; any vision + tool-calling model on OpenRouter works.";
                    _providerCompatNote.Visibility = Wpf.Visibility.Visible;
                }
            }
            else
            {
                _providerCompatNote.Foreground = WpfHelpers.AccentAmberBrush;
                var customUrl = _appState.CustomBaseUrl ?? string.Empty;
                var customModel = _appState.CustomModelId ?? string.Empty;
                _modelBadgeText.Text = string.IsNullOrWhiteSpace(customModel) ? customUrl : customModel;
                _modelBadge.Background = WpfHelpers.HexBrush("#18FFFFFF");
                bool isGemini = customUrl.Contains("googleapis.com", StringComparison.OrdinalIgnoreCase)
                    || customUrl.Contains("gemini", StringComparison.OrdinalIgnoreCase)
                    || customModel.Contains("gemini", StringComparison.OrdinalIgnoreCase);
                if (isGemini)
                {
                    _providerCompatNote.Text = "Experimental \u00B7 Uses 0-1000 coordinates automatically on Auto (tuned best for Claude Haiku 5.5).";
                    _providerCompatNote.Visibility = Wpf.Visibility.Visible;
                }
                else if (!customModel.Contains("haiku-5-5", StringComparison.OrdinalIgnoreCase))
                {
                    _providerCompatNote.Text = "Experimental \u00B7 Tuned best for Claude Haiku 5.5.";
                    _providerCompatNote.Visibility = Wpf.Visibility.Visible;
                }
                else
                {
                    _providerCompatNote.Visibility = Wpf.Visibility.Collapsed;
                }
            }

            var providerDiag = DiagnosticsReport.DiagnoseProvider(
                provider,
                _appState.HasAnthropicKey,
                _appState.HasOpenAIKey,
                _appState.HasOpenRouterKey,
                _appState.HasCustomKey,
                _appState.OpenRouterModelId,
                _appState.CustomBaseUrl,
                _appState.CustomModelId,
                _appState.AnthropicFastModel,
                _appState.OpenAIFastModel);
            if (!providerDiag.IsReady && !string.IsNullOrWhiteSpace(providerDiag.ProblemMessage))
            {
                _providerReadinessText.Text = providerDiag.ProblemMessage;
                _providerReadinessBanner.Visibility = Wpf.Visibility.Visible;
            }
            else
            {
                _providerReadinessBanner.Visibility = Wpf.Visibility.Collapsed;
            }

            UpdateKeyRow(_anthropicKeyRow, _appState.HasAnthropicKey, "sk-ant-...");
            UpdateKeyRow(_openAIKeyRow, _appState.HasOpenAIKey, "sk-...");
            UpdateKeyRow(_openRouterKeyRow, _appState.HasOpenRouterKey, "sk-or-v1-...");
            UpdateKeyRow(_customKeyCardRow, _appState.HasCustomKey, "Optional for localhost Ollama");
            UpdateKeyRow(_customKeyAdvRow, _appState.HasCustomKey, "Optional for localhost Ollama");
            UpdateKeyRow(_geminiKeyRow, _appState.HasGeminiDecisionKey, "Optional Google AI Studio key");
            UpdateKeyRow(_jevKeyRow, _appState.HasJevKey, "Optional Jev API key");
            UpdateKeyRow(_groqKeyRow, _appState.HasGroqKey, "gsk_...");

            foreach (var (level, btn) in _effortButtons)
                ApplySegmentStyle(btn, level == _appState.ReasoningEffort);
            _effortNoteText.Text = provider switch
            {
                LLMProviderChoice.OpenAI => "On GPT-6 Luna, Lowest skips thinking (fastest), Low adds a little, and Max equals High.",
                LLMProviderChoice.OpenRouter => OpenRouterCatalog.UsesAnthropicMessagesApi(_appState.OpenRouterModelId)
                    ? "Routes via OpenRouter Anthropic Messages API. Lowest and Low both use low; Medium is the first step up."
                    : "On OpenRouter, Lowest omits extra reasoning. Low to High send it; Max sends High.",
                LLMProviderChoice.Custom => "Lowest omits the reasoning setting. Low to High send it; Max sends High.",
                _ => "On Anthropic, Lowest and Low are the same (both use low). Medium is the first step up."
            };

            // Listening & Privacy
            if (!_wakeWordBox.IsKeyboardFocusWithin && _wakeWordBox.Text != _appState.WakeWord)
                _wakeWordBox.Text = _appState.WakeWord;
            SelectComboByTag(_micDeviceCombo, _appState.SelectedAudioInputDeviceId ?? string.Empty);
            _preferBuiltInMicToggle.IsChecked = _appState.PreferBuiltInMicOverBluetooth;
            SyncMicFailureBanner();

            var sttMode = _appState.SttMode;
            var pkChoice = _appState.ParakeetModelChoice;
            string pkName = pkChoice.ShortName();
            string pkSize = pkChoice.ApproxDownloadLabel();
            _sttEarlybirdItem.Content = _appState.IsParakeetInstalled
                ? "Earlybird + Parakeet ($0)"
                : "Earlybird (Fast, $0)";
            _sttParakeetItem.Content = $"{pkName} ($0, Best Offline)";
            SelectComboByTag(_sttModeCombo, sttMode);
            foreach (var (choice, btn) in _parakeetModelButtons)
                ApplySegmentStyle(btn, choice == pkChoice);

            bool showParakeetPanel = sttMode is STTProviderMode.Earlybird or STTProviderMode.Parakeet;
            _parakeetStatusPanel.Visibility = showParakeetPanel ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            _openAISttNoteText.Visibility = sttMode == STTProviderMode.OpenAI ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            _groqSttPanel.Visibility = sttMode == STTProviderMode.Groq ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            _windowsSttNoteText.Visibility = sttMode == STTProviderMode.WindowsLocal ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;

            if (showParakeetPanel)
            {
                if (_appState.IsParakeetDownloading)
                {
                    _localVoiceStatusText.Text = string.IsNullOrWhiteSpace(_appState.ParakeetStatusNote)
                        ? $"Installing {pkName} ({pkSize})\u2026"
                        : _appState.ParakeetStatusNote;
                    _localVoiceStatusText.Foreground = WpfHelpers.TextSecondaryBrush;
                }
                else if (_appState.IsParakeetInstalled)
                {
                    string prefix = _appState.IsEarlybirdAvailable ? $"Earlybird + {pkName}" : pkName;
                    _localVoiceStatusText.Text = _appState.IsParakeetLoadedInRam
                        ? $"{prefix} Loaded ($0 offline)"
                        : $"{prefix} Ready ($0 offline)";
                    _localVoiceStatusText.Foreground = WpfHelpers.AccentGreenBrush;
                }
                else if (!_appState.IsEarlybirdAvailable)
                {
                    _localVoiceStatusText.Text = "Earlybird weights missing \u00B7 Windows Speech trigger";
                    _localVoiceStatusText.Foreground = WpfHelpers.AccentAmberBrush;
                }
                else
                {
                    _localVoiceStatusText.Text = sttMode == STTProviderMode.Parakeet
                        ? $"Download {pkName} ({pkSize}, $0 offline)"
                        : $"Earlybird-29M Ready \u00B7 Download {pkName} ({pkSize}, $0 offline) for full accuracy";
                    _localVoiceStatusText.Foreground = sttMode == STTProviderMode.Parakeet
                        ? WpfHelpers.AccentAmberBrush
                        : WpfHelpers.AccentBlueBrush;
                }
            }

            _addParakeetBtn.Visibility = !_appState.IsParakeetInstalled ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            _addParakeetBtn.IsEnabled = !_appState.IsParakeetDownloading;
            _removeParakeetBtn.Visibility = _appState.IsParakeetInstalled && !_appState.IsParakeetDownloading ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            _parakeetNoteText.Visibility = showParakeetPanel && !string.IsNullOrWhiteSpace(_appState.ParakeetStatusNote)
                ? Wpf.Visibility.Visible
                : Wpf.Visibility.Collapsed;
            _parakeetNoteText.Text = _appState.ParakeetStatusNote;

            if (sttMode == STTProviderMode.OpenAI)
            {
                if (_appState.HasOpenAIKey)
                {
                    _openAISttNoteText.Text = "Uses gpt-4o-mini-transcribe (~$0.003/min). Only short command clips are sent.";
                    _openAISttNoteText.Foreground = WpfHelpers.TextMutedBrush;
                }
                else
                {
                    _openAISttNoteText.Text = "Add an OpenAI API key above to enable OpenAI cloud refine (falls back locally otherwise).";
                    _openAISttNoteText.Foreground = WpfHelpers.AccentAmberBrush;
                }
            }

            var voice = _appState.VoiceReplyChoice;
            foreach (var (choice, btn) in _voiceButtons)
                ApplySegmentStyle(btn, choice == voice);
            _voicePreviewBtn.Visibility = voice != DarianVoiceChoice.Off ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            if (voice != DarianVoiceChoice.Off && !_tts.IsDarianBinaryAvailable(voice))
            {
                _voiceNoteText.Text = $"Using Windows SAPI fallback (place {voice.HelperBinaryName()} in Helpers\\ for Darian {voice.DisplayName()}).";
                _voiceNoteText.Visibility = Wpf.Visibility.Visible;
            }
            else
            {
                _voiceNoteText.Visibility = Wpf.Visibility.Collapsed;
            }

            _backgroundModeToggle.IsChecked = _appState.BackgroundModeEnabled;
            _privacyShieldToggle.IsChecked = _appState.EnablePrivacyShield;
            var redNote = _appState.LastRedactionCount > 0 ? $" \u00B7 Redacted {_appState.LastRedactionCount} item(s) last shot" : string.Empty;
            _privacySubtitleText.Text = $"Hides blocked apps & masks keys, cards & passwords locally{redNote}";
            _blockedAppsSection.Visibility = _appState.EnablePrivacyShield ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            if (_lastBlockedAppsCsv != _appState.ExcludedPrivacyApps)
            {
                _lastBlockedAppsCsv = _appState.ExcludedPrivacyApps;
                RebuildBlockedAppsChips();
            }

            // Permissions & Quick Command
            var perms = _appState.Permissions;
            UpdatePermPill(_permMic, perms.Microphone, perms.Microphone ? "Microphone access ready" : "Click to open Windows Microphone Privacy");
            UpdatePermPill(_permSpeech, perms.SpeechRecognition, "Windows Speech ready");
            UpdatePermPill(_permAx, perms.Accessibility, "Windows UI Automation ready");
            UpdatePermPill(_permScreen, perms.ScreenRecording, "Windows Screen Capture ready");

            _manualCmdPlaceholder.Text = $"Command (or press {_appState.CommandBarHotkey.DisplayName()} anywhere)";
            _hotkeyHintText.Text = $"{_appState.CommandBarHotkey.DisplayName()}: Command bar \u00B7 {_appState.AbortHotkey.DisplayName()}: halt";
            _stopCmdBtn.Visibility = _appState.Phase is JarvisPhase.Thinking or JarvisPhase.Acting or JarvisPhase.Confirming or JarvisPhase.Paused
                ? Wpf.Visibility.Visible
                : Wpf.Visibility.Collapsed;

            // Advanced
            _showDeveloperControlsToggle.IsChecked = _appState.ShowDeveloperControls;
            _developerControlsPanel.Visibility = _appState.ShowDeveloperControls ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;

            bool isCustom = provider == LLMProviderChoice.Custom;
            _useCustomEndpointToggle.IsChecked = isCustom;
            _customEndpointPanel.Visibility = isCustom ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            var curUrl = (_appState.CustomBaseUrl ?? string.Empty).Trim();
            var curModel = (_appState.CustomModelId ?? string.Empty).Trim();
            ApplyPresetStyle(_presetVercelBtn, curUrl == VercelBaseUrl && string.Equals(curModel, VercelModelId, StringComparison.OrdinalIgnoreCase));
            ApplyPresetStyle(_presetOllamaBtn, curUrl == OllamaBaseUrl);
            ApplyPresetStyle(_presetLmStudioBtn, curUrl == "http://localhost:1234/v1");
            ApplyPresetStyle(_presetVllmBtn, curUrl == "http://localhost:8000/v1");
            if (!_customBaseUrlBox.IsKeyboardFocusWithin && _customBaseUrlBox.Text != _appState.CustomBaseUrl)
                _customBaseUrlBox.Text = _appState.CustomBaseUrl;
            if (!_customModelIdBox.IsKeyboardFocusWithin && _customModelIdBox.Text != _appState.CustomModelId)
                _customModelIdBox.Text = _appState.CustomModelId;
            foreach (var (cs, btn) in _customCoordButtons)
                ApplySegmentStyle(btn, cs == _appState.CustomCoordinateSpace);
            if (_appState.CustomCoordinateSpace == ModelCoordinateSpace.Auto)
            {
                var resolvedSpace = _appState.CustomCoordinateSpace.Resolve(_appState.CustomModelId, _appState.CustomBaseUrl);
                _customCoordNoteText.Text = $"Auto currently using: {resolvedSpace.ShortLabel()}";
                _customCoordNoteText.Visibility = Wpf.Visibility.Visible;
            }
            else
            {
                _customCoordNoteText.Visibility = Wpf.Visibility.Collapsed;
            }

            _geminiNoteText.Text = _appState.HasGeminiDecisionKey
                ? "Active \u00B7 ~140ms chatter filter, AX picker & injection shield" + (_appState.GeminiDecisionCallsCount > 0 ? $" ({_appState.GeminiDecisionCallsCount} calls)" : "")
                : "Optional \u00B7 Google AI Studio key for chatter filter, AX picker & injection guard";
            _jevNoteText.Text = _appState.HasJevKey
                ? "Active \u00B7 ~90ms visual icon grounding, chatter filter & injection shield" + (_appState.JevCallsCount > 0 ? $" ({_appState.JevCallsCount} calls)" : "")
                : "Optional \u00B7 Jev key for visual icon grounding, chatter filter & injection guard";

            _autoEffortToggle.IsChecked = _appState.AutoEffortBump;
            _openAIFastModeRow.Visibility = provider == LLMProviderChoice.OpenAI ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            _openAIFastModeToggle.IsChecked = _appState.UseOpenAIFastMode;
            _openAITerraVisionRow.Visibility = provider == LLMProviderChoice.OpenAI ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            _openAITerraVisionToggle.IsChecked = _appState.UseOpenAITerraForVision;
            _anthropicWebSearchToggle.IsChecked = _appState.EnableAnthropicWebSearch;
            _chimesToggle.IsChecked = _appState.EnableChimes;
            _bargeInRow.Visibility = voice != DarianVoiceChoice.Off ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            _bargeInToggle.IsChecked = _appState.EnableTtsBargeIn;
            _sileroToggle.IsChecked = _appState.UseSileroVad;
            _sileroSubtitleText.Text = !_appState.UseSileroVad
                ? "Off \u00B7 using local RMS speech detector"
                : _appState.IsSileroVadLoaded
                    ? "Active on ONNX Runtime (rejects clicks & room noise)"
                    : _appState.IsSileroVadInstalled
                        ? "Cached locally \u00B7 warms automatically on listen"
                        : "Not cached yet \u00B7 using local RMS VAD fallback";
            _downloadSileroBtn.Visibility = _appState.UseSileroVad && !_appState.IsSileroVadInstalled ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            _downloadSileroBtn.IsEnabled = !_appState.IsSileroVadDownloading;
            _downloadSileroBtn.Content = _appState.IsSileroVadDownloading ? "Downloading\u2026" : "Download (~2 MB)";

            SelectComboByTag(_pttTriggerCombo, _appState.PushToTalkTrigger);
            _pttModeRow.Visibility = _appState.PushToTalkTrigger != PushToTalkTrigger.Off ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            SelectComboByTag(_pttModeCombo, _appState.PushToTalkMode);
            _pauseWhenLockedToggle.IsChecked = _appState.PauseListeningWhenLocked;

            _highResScreenshotsToggle.IsChecked = _appState.HighResScreenshots;
            _activeWindowCropToggle.IsChecked = _appState.PreferActiveWindowCrop;
            int n = _appState.ScreenshotHistoryTurns;
            _historyTurnsLabel.Text = $"Keep last {n} screenshot{(n == 1 ? "" : "s")} in context";
            _shellScriptsToggle.IsChecked = _appState.AllowShellCommands;
            _browserCdpToggle.IsChecked = _appState.EnableBrowserCdp;
            _cdpPortContainer.Visibility = _appState.EnableBrowserCdp ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            if (!_cdpPortBox.IsKeyboardFocusWithin)
                _cdpPortBox.Text = _appState.CdpPort.ToString(CultureInfo.InvariantCulture);
            _confirmRiskyToggle.IsChecked = _appState.RequireVoiceConfirmation;
            _confirmSendsToggle.IsChecked = _appState.ConfirmSends;
            _guardLinksToggle.IsChecked = _appState.GuardUnrequestedLinks;
            _stealthToggle.IsChecked = _appState.StealthOnScreenShare;
            SelectComboByTag(_pillPlacementCombo, StatusPillPolicy.ParsePlacement(_appState.StatusPillPlacement));
            _launchAtLoginToggle.IsChecked = ReadLaunchAtLogin();
            _updatesToggle.IsChecked = _appState.UpdatesAutomatically;
            _updatesSubtitle.Text = _appState.UpdatesAutomatically && _appState.UpdateStatus.State == UpdateState.Idle && string.IsNullOrEmpty(_appState.AvailableUpdateTag)
                ? UpdateText.SwitchDetail(installsWhenIdle: true)
                : UpdateText.Describe(_appState.UpdateStatus, _appState.UpdatesAutomatically, _appState.AvailableUpdateTag, installsWhenIdle: true);
            SelectComboByTag(_cmdBarHotkeyCombo, _appState.CommandBarHotkey);
            _alwaysShowCommandBarToggle.IsChecked = _appState.AlwaysShowCommandBar;
            SelectComboByTag(_abortHotkeyCombo, _appState.AbortHotkey);

            _systemAudioEarToggle.IsChecked = _appState.EnableSystemAudioEar;
            _systemAudioBufferRow.Visibility = _appState.EnableSystemAudioEar ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            foreach (var (secs, btn) in _bufferButtons)
                ApplySegmentStyle(btn, secs == _appState.SystemAudioBufferSeconds);

            _footerInfoText.Text = $"Browser: {_defaultBrowser} \u00B7 Msgs: {_appState.SessionTurnCount}";
            _reset30dBtn.Visibility = hasMonthly ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
        }
        finally
        {
            _isSyncing = false;
        }
    }

    private void SyncMetricsFromState()
    {
        if (_disposed) return;
        float lvl = Math.Clamp(_appState.PopoverMetrics.MicLevel, 0f, 1f);
        _micBar.Value = lvl;
        _micIcon.Foreground = lvl > 0.05f ? WpfHelpers.AccentGreenBrush : WpfHelpers.TextSecondaryBrush;

        var heard = _appState.PopoverMetrics.LastHeardPreview;
        _lastHeardText.Text = string.IsNullOrWhiteSpace(heard) ? "Listening for speech\u2026" : $"\"{heard}\"";
        SyncSubtitle();
    }

    private void SyncSubtitle()
    {
        var mode = _appState.IsSessionAwake ? "Active Session" : "Standby";
        var mb = _appState.PopoverMetrics.MemoryMb;
        _subtitleText.Text = mb > 0 ? $"{mode} \u00B7 {mb} MB RAM \u00B7 {_versionString}" : $"{mode} \u00B7 {_versionString}";
    }

    private void SyncLogFromState()
    {
        if (_disposed) return;
        var lines = _appState.GetRecentLog();
        bool hasLog = lines.Count > 0;
        _clearLogBtn.Visibility = hasLog ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
        _logBoxBorder.Visibility = hasLog ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
        if (hasLog)
        {
            int skip = Math.Max(0, lines.Count - 8);
            _logBoxText.Text = string.Join("\n", lines.Skip(skip));
        }
        else
        {
            _logBoxText.Text = string.Empty;
        }
    }

    private WpfMedia.Color ResolveStatusColor()
    {
        if (!_appState.IsWakeListeningEnabled) return WpfMedia.Color.FromRgb(142, 142, 147);
        return _appState.Phase switch
        {
            JarvisPhase.Sleeping => WpfMedia.Color.FromRgb(48, 209, 88),
            JarvisPhase.Listening => WpfMedia.Color.FromRgb(58, 199, 255),
            JarvisPhase.Thinking => WpfMedia.Color.FromRgb(189, 143, 255),
            JarvisPhase.Acting => WpfMedia.Color.FromRgb(58, 155, 255),
            JarvisPhase.Confirming or JarvisPhase.Paused => WpfMedia.Color.FromRgb(255, 179, 64),
            JarvisPhase.Error => WpfMedia.Color.FromRgb(255, 90, 95),
            _ => WpfMedia.Color.FromRgb(48, 209, 88)
        };
    }

    // MARK: - Section Builders

    private WpfControls.Grid BuildHeader(
        out WpfShapes.Ellipse statusDot,
        out WpfControls.Border usageCapsule,
        out WpfControls.TextBlock usageText,
        out WpfControls.TextBlock subtitle,
        out WpfControls.Button cmdBarBtn,
        out WpfControls.CheckBox wakeToggle)
    {
        var grid = new WpfControls.Grid();
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });

        statusDot = new WpfShapes.Ellipse
        {
            Width = 9,
            Height = 9,
            Fill = WpfHelpers.AccentGreenBrush,
            VerticalAlignment = Wpf.VerticalAlignment.Center,
            Margin = new Wpf.Thickness(0, 0, 9, 0)
        };
        WpfControls.Grid.SetColumn(statusDot, 0);

        var titleStack = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical, VerticalAlignment = Wpf.VerticalAlignment.Center };
        var titleRow = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Horizontal, VerticalAlignment = Wpf.VerticalAlignment.Center };
        titleRow.Children.Add(new WpfControls.TextBlock
        {
            Text = "Benson",
            FontFamily = WpfHelpers.DisplayFont,
            FontSize = 17,
            FontWeight = Wpf.FontWeights.SemiBold,
            Foreground = WpfHelpers.WhiteBrush
        });
        usageText = new WpfControls.TextBlock
        {
            FontFamily = WpfHelpers.MonoFont,
            FontSize = 10,
            Foreground = WpfHelpers.TextSecondaryBrush
        };
        usageCapsule = WpfHelpers.MakeRoundedBorder(
            child: usageText,
            cornerRadius: 8,
            background: WpfHelpers.HexBrush("#16FFFFFF"),
            padding: new Wpf.Thickness(6, 2, 6, 2));
        usageCapsule.Margin = new Wpf.Thickness(7, 1, 0, 0);
        usageCapsule.VerticalAlignment = Wpf.VerticalAlignment.Center;
        usageCapsule.Visibility = Wpf.Visibility.Collapsed;
        titleRow.Children.Add(usageCapsule);

        subtitle = new WpfControls.TextBlock
        {
            FontSize = 11,
            Foreground = WpfHelpers.TextSecondaryBrush,
            Margin = new Wpf.Thickness(0, 1, 0, 0)
        };
        titleStack.Children.Add(titleRow);
        titleStack.Children.Add(subtitle);
        WpfControls.Grid.SetColumn(titleStack, 1);

        cmdBarBtn = WpfHelpers.MakeModernButton(
            content: "\u2318",
            onClick: () => { HideWindow(); _onOpenCommandBar(); },
            cornerRadius: 7,
            padding: new Wpf.Thickness(7, 4, 7, 4),
            background: WpfHelpers.HexBrush("#12FFFFFF"),
            hoverBackground: WpfHelpers.HexBrush("#26FFFFFF"),
            foreground: WpfHelpers.TextSecondaryBrush,
            fontSize: 12,
            toolTip: "Open Command Bar");
        cmdBarBtn.Margin = new Wpf.Thickness(0, 0, 8, 0);
        WpfControls.Grid.SetColumn(cmdBarBtn, 2);

        wakeToggle = WpfHelpers.MakeDarkToggle(
            _appState.IsWakeListeningEnabled,
            on =>
            {
                if (_isSyncing) return;
                _appState.IsListeningPausedForLock = false;
                _appState.ListeningEnabled = on;
                _onToggleWakeListening(on);
            },
            toolTip: "Toggle wake word listening");
        wakeToggle.Margin = new Wpf.Thickness(0, 0, 8, 0);
        WpfControls.Grid.SetColumn(wakeToggle, 3);

        var quitBtn = WpfHelpers.MakeModernButton(
            content: "Quit",
            onClick: _onQuit,
            cornerRadius: 7,
            padding: new Wpf.Thickness(9, 4, 9, 4),
            fontSize: 11.5,
            toolTip: "Quit Benson completely");
        WpfControls.Grid.SetColumn(quitBtn, 4);

        grid.Children.Add(statusDot);
        grid.Children.Add(titleStack);
        grid.Children.Add(cmdBarBtn);
        grid.Children.Add(wakeToggle);
        grid.Children.Add(quitBtn);
        return grid;
    }

    private WpfControls.Border BuildSessionBar(
        out WpfControls.TextBlock icon,
        out WpfControls.TextBlock label,
        out WpfControls.Button clearDrawingsBtn,
        out WpfControls.Button newSessionBtn)
    {
        var grid = new WpfControls.Grid();
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });

        icon = new WpfControls.TextBlock
        {
            Text = "\u25CF",
            FontSize = 9,
            Foreground = WpfHelpers.TextSecondaryBrush,
            VerticalAlignment = Wpf.VerticalAlignment.Center,
            Margin = new Wpf.Thickness(0, 0, 7, 0)
        };
        label = new WpfControls.TextBlock
        {
            Text = "Fresh session ready",
            FontSize = 12.5,
            FontWeight = Wpf.FontWeights.SemiBold,
            Foreground = WpfHelpers.TextSecondaryBrush,
            VerticalAlignment = Wpf.VerticalAlignment.Center,
            TextTrimming = Wpf.TextTrimming.CharacterEllipsis
        };
        clearDrawingsBtn = WpfHelpers.MakeModernButton(
            content: "Clear Drawings",
            onClick: () => _appState.ClearDrawings(),
            cornerRadius: 7,
            padding: new Wpf.Thickness(8, 3.5, 8, 3.5),
            fontSize: 11,
            toolTip: "Clear on-screen drawings");
        clearDrawingsBtn.Margin = new Wpf.Thickness(6, 0, 6, 0);
        clearDrawingsBtn.Visibility = Wpf.Visibility.Collapsed;

        newSessionBtn = WpfHelpers.MakeModernButton(
            content: "\u21BA New Session",
            onClick: _onNewSession,
            cornerRadius: 7,
            padding: new Wpf.Thickness(9, 3.5, 9, 3.5),
            fontSize: 11,
            toolTip: "Clear conversation context and start fresh");

        WpfControls.Grid.SetColumn(icon, 0);
        WpfControls.Grid.SetColumn(label, 1);
        WpfControls.Grid.SetColumn(clearDrawingsBtn, 2);
        WpfControls.Grid.SetColumn(newSessionBtn, 3);
        grid.Children.Add(icon);
        grid.Children.Add(label);
        grid.Children.Add(clearDrawingsBtn);
        grid.Children.Add(newSessionBtn);

        return WpfHelpers.MakeRoundedBorder(
            child: grid,
            cornerRadius: 10,
            background: WpfHelpers.HexBrush("#0DFFFFFF"),
            borderBrush: WpfHelpers.HexBrush("#16FFFFFF"),
            borderThickness: 0.75,
            padding: new Wpf.Thickness(11, 7, 10, 7));
    }

    private WpfControls.Border BuildApiCard(
        out WpfControls.Border modelBadge,
        out WpfControls.TextBlock modelBadgeText,
        out KeyRowControls anthropicRow,
        out KeyRowControls openAIRow,
        out WpfControls.StackPanel openRouterPanel,
        out KeyRowControls openRouterRow,
        out OpenRouterModelPickerControl openRouterPicker,
        out WpfControls.StackPanel customPanel,
        out KeyRowControls customRow,
        out WpfControls.Border providerReadinessBanner,
        out WpfControls.TextBlock providerReadinessText,
        out WpfControls.TextBlock providerCompatNote,
        out WpfControls.TextBlock keyNote,
        out WpfControls.TextBlock effortNote)
    {
        var stack = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical };

        // Provider segmented selector (3 main options: Anthropic | OpenAI | OpenRouter; Custom lives in Advanced)
        var segWrap = MakeSegmentedContainer();
        var segGrid = (WpfControls.Grid)segWrap.Child;
        var providers = new[]
        {
            (LLMProviderChoice.Anthropic, "Anthropic"),
            (LLMProviderChoice.OpenAI, "OpenAI"),
            (LLMProviderChoice.OpenRouter, "OpenRouter")
        };
        for (int i = 0; i < providers.Length; i++)
        {
            segGrid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
            var (choice, label) = providers[i];
            var btn = MakeSegmentButton(label, () =>
            {
                CancelKeyValidation(clearStatus: true);
                _appState.ProviderChoice = choice;
            });
            WpfControls.Grid.SetColumn(btn, i);
            segGrid.Children.Add(btn);
            _providerButtons[choice] = btn;
        }
        segWrap.Margin = new Wpf.Thickness(0, 0, 0, 8);
        stack.Children.Add(segWrap);

        // Model pill + keyless offline Try Demo button
        var modelRow = new WpfControls.Grid { Margin = new Wpf.Thickness(0, 0, 0, 7) };
        modelRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        modelRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        modelRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        var modelLabel = new WpfControls.TextBlock
        {
            Text = "Model",
            FontSize = 11,
            Foreground = WpfHelpers.TextSecondaryBrush,
            VerticalAlignment = Wpf.VerticalAlignment.Center,
            Margin = new Wpf.Thickness(0, 0, 7, 0)
        };
        WpfControls.Grid.SetColumn(modelLabel, 0);
        modelBadgeText = new WpfControls.TextBlock
        {
            Text = "Claude Haiku 5.5",
            FontSize = 11,
            FontWeight = Wpf.FontWeights.SemiBold,
            Foreground = WpfHelpers.TextPrimaryBrush,
            TextTrimming = Wpf.TextTrimming.CharacterEllipsis,
            MaxWidth = 230
        };
        modelBadge = WpfHelpers.MakeRoundedBorder(
            child: modelBadgeText,
            cornerRadius: 8,
            background: WpfHelpers.HexBrush("#243A9BFF"),
            padding: new Wpf.Thickness(7, 2, 7, 2));
        modelBadge.HorizontalAlignment = Wpf.HorizontalAlignment.Left;
        modelBadge.VerticalAlignment = Wpf.VerticalAlignment.Center;
        WpfControls.Grid.SetColumn(modelBadge, 1);

        var tryDemoBtn = WpfHelpers.MakeModernButton(
            content: "Try Demo",
            onClick: TriggerOfflineDemo,
            cornerRadius: 7,
            padding: new Wpf.Thickness(8, 2.5, 8, 2.5),
            background: WpfHelpers.HexBrush("#1AFFFFFF"),
            hoverBackground: WpfHelpers.HexBrush("#2CFFFFFF"),
            foreground: WpfHelpers.TextPrimaryBrush,
            fontSize: 10.5,
            toolTip: "Preview Benson's orb, highlight box, and reply card offline (no API key required)");
        tryDemoBtn.Margin = new Wpf.Thickness(6, 0, 0, 0);
        tryDemoBtn.VerticalAlignment = Wpf.VerticalAlignment.Center;
        WpfControls.Grid.SetColumn(tryDemoBtn, 2);

        modelRow.Children.Add(modelLabel);
        modelRow.Children.Add(modelBadge);
        modelRow.Children.Add(tryDemoBtn);
        stack.Children.Add(modelRow);

        anthropicRow = BuildKeyRow("Anthropic", SecretAccount.Anthropic, "Anthropic");
        openAIRow = BuildKeyRow("OpenAI", SecretAccount.OpenAI, "OpenAI");
        openRouterRow = BuildKeyRow("OpenRouter", SecretAccount.OpenRouter, "OpenRouter");
        customRow = BuildKeyRow("Custom", SecretAccount.Custom, "Custom");

        openRouterPanel = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical };
        openRouterPanel.Children.Add(openRouterRow.Row);

        var openRouterLinkRow = new WpfControls.StackPanel
        {
            Orientation = WpfControls.Orientation.Horizontal,
            Margin = new Wpf.Thickness(78, 3, 0, 7)
        };
        var openRouterLinkBtn = WpfHelpers.MakeModernButton(
            content: "Get an OpenRouter key \u2197",
            onClick: () => OpenExternalUrl("https://openrouter.ai/settings/keys"),
            cornerRadius: 5,
            padding: new Wpf.Thickness(4, 1, 4, 1),
            background: WpfHelpers.TransparentBrush,
            hoverBackground: WpfHelpers.HexBrush("#16FFFFFF"),
            pressedBackground: WpfHelpers.HexBrush("#24FFFFFF"),
            foreground: WpfHelpers.AccentBlueBrush,
            borderBrush: WpfHelpers.TransparentBrush,
            borderThickness: 0,
            fontSize: 10.5,
            fontWeight: Wpf.FontWeights.Medium,
            toolTip: "Open OpenRouter API keys page in your browser");
        openRouterLinkRow.Children.Add(openRouterLinkBtn);
        openRouterPanel.Children.Add(openRouterLinkRow);

        openRouterPicker = new OpenRouterModelPickerControl
        {
            SelectedModelId = _appState.OpenRouterModelId,
            Margin = new Wpf.Thickness(0, 0, 0, 2)
        };
        openRouterPicker.SelectionChanged += modelId =>
        {
            if (!_isSyncing && !string.IsNullOrWhiteSpace(modelId))
                _appState.OpenRouterModelId = modelId;
        };
        openRouterPanel.Children.Add(openRouterPicker);

        customPanel = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical };
        customPanel.Children.Add(customRow.Row);
        customPanel.Children.Add(new WpfControls.TextBlock
        {
            Text = "Configure Base URL, Model ID & local presets (Vercel, Ollama, LM Studio, vLLM) in Advanced > Developer Controls below.",
            FontSize = 10,
            Foreground = WpfHelpers.TextMutedBrush,
            TextWrapping = Wpf.TextWrapping.Wrap,
            Margin = new Wpf.Thickness(0, 4, 0, 0)
        });

        stack.Children.Add(anthropicRow.Row);
        stack.Children.Add(openAIRow.Row);
        stack.Children.Add(openRouterPanel);
        stack.Children.Add(customPanel);

        providerReadinessText = new WpfControls.TextBlock
        {
            FontSize = 10.5,
            Foreground = WpfHelpers.AccentAmberBrush,
            TextWrapping = Wpf.TextWrapping.Wrap
        };
        providerReadinessBanner = WpfHelpers.MakeRoundedBorder(
            child: providerReadinessText,
            cornerRadius: 7,
            background: WpfHelpers.HexBrush("#24FFB340"),
            borderBrush: WpfHelpers.HexBrush("#59FFB340"),
            borderThickness: 0.75,
            padding: new Wpf.Thickness(8, 5, 8, 5));
        providerReadinessBanner.Margin = new Wpf.Thickness(0, 6, 0, 0);
        providerReadinessBanner.Visibility = Wpf.Visibility.Collapsed;
        stack.Children.Add(providerReadinessBanner);

        providerCompatNote = new WpfControls.TextBlock
        {
            FontSize = 10,
            Foreground = WpfHelpers.AccentAmberBrush,
            TextWrapping = Wpf.TextWrapping.Wrap,
            Margin = new Wpf.Thickness(0, 5, 0, 0),
            Visibility = Wpf.Visibility.Collapsed
        };
        stack.Children.Add(providerCompatNote);

        keyNote = new WpfControls.TextBlock
        {
            FontSize = 10.5,
            Foreground = WpfHelpers.AccentGreenBrush,
            TextWrapping = Wpf.TextWrapping.Wrap,
            Margin = new Wpf.Thickness(0, 5, 0, 0),
            Visibility = Wpf.Visibility.Collapsed
        };
        stack.Children.Add(keyNote);

        stack.Children.Add(WpfHelpers.MakeDivider(8));

        // Reasoning effort segmented picker
        var effortRow = new WpfControls.Grid();
        effortRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(68) });
        effortRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        effortRow.Children.Add(new WpfControls.TextBlock
        {
            Text = "Effort",
            FontSize = 12,
            Foreground = WpfHelpers.TextPrimaryBrush,
            VerticalAlignment = Wpf.VerticalAlignment.Center
        });
        var effWrap = MakeSegmentedContainer();
        var effGrid = (WpfControls.Grid)effWrap.Child;
        var levels = Enum.GetValues<ReasoningEffortLevel>();
        for (int i = 0; i < levels.Length; i++)
        {
            effGrid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
            var lv = levels[i];
            var btn = MakeSegmentButton(lv.ShortLabel(), () => _appState.ReasoningEffort = lv, fontSize: 10.8);
            WpfControls.Grid.SetColumn(btn, i);
            effGrid.Children.Add(btn);
            _effortButtons[lv] = btn;
        }
        WpfControls.Grid.SetColumn(effWrap, 1);
        effortRow.Children.Add(effWrap);
        effortRow.ToolTip = "How hard the model thinks before acting (also controllable by voice)";
        stack.Children.Add(effortRow);

        effortNote = new WpfControls.TextBlock
        {
            FontSize = 10,
            Foreground = WpfHelpers.TextMutedBrush,
            TextWrapping = Wpf.TextWrapping.Wrap,
            Margin = new Wpf.Thickness(0, 4, 0, 0)
        };
        stack.Children.Add(effortNote);

        return WpfHelpers.MakeSectionCard("Model & API Key (Credential Manager)", stack);
    }

    private WpfControls.Border BuildListeningAndPrivacyCard(
        out WpfControls.TextBox wakeWordBox,
        out WpfControls.TextBlock micIcon,
        out WpfControls.ProgressBar micBar,
        out WpfControls.TextBlock lastHeard,
        out WpfControls.ComboBox micDeviceCombo,
        out WpfControls.CheckBox preferBuiltInMicToggle,
        out WpfControls.Border micFailureBanner,
        out WpfControls.TextBlock micFailureText,
        out WpfControls.ComboBox sttModeCombo,
        out WpfControls.ComboBoxItem sttEarlybirdItem,
        out WpfControls.ComboBoxItem sttParakeetItem,
        out WpfControls.StackPanel parakeetStatusPanel,
        out WpfControls.TextBlock localVoiceStatus,
        out WpfControls.Button addParakeetBtn,
        out WpfControls.Button removeParakeetBtn,
        out WpfControls.TextBlock parakeetNote,
        out WpfControls.TextBlock openAISttNote,
        out WpfControls.StackPanel groqSttPanel,
        out KeyRowControls groqKeyRow,
        out WpfControls.TextBlock windowsSttNote,
        out WpfControls.Button voicePreviewBtn,
        out WpfControls.TextBlock voiceNote,
        out WpfControls.CheckBox bgToggle,
        out WpfControls.CheckBox privacyToggle,
        out WpfControls.TextBlock privacySubtitle,
        out WpfControls.StackPanel blockedSection,
        out WpfControls.WrapPanel blockedWrap,
        out WpfControls.TextBox addBlockedBox)
    {
        var stack = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical };

        // Wake word
        var wakeRow = new WpfControls.Grid { Margin = new Wpf.Thickness(0, 0, 0, 7) };
        wakeRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        wakeRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        wakeRow.Children.Add(new WpfControls.TextBlock
        {
            Text = "Wake Word",
            FontSize = 12,
            VerticalAlignment = Wpf.VerticalAlignment.Center
        });
        var (wakeContainer, wakeTb, _) = WpfHelpers.MakeDarkTextBox("benson", _appState.WakeWord, width: 124);
        wakeWordBox = wakeTb;
        wakeTb.LostKeyboardFocus += (_, _) => CommitWakeWord();
        wakeTb.KeyDown += (_, e) => { if (e.Key == WpfInput.Key.Enter) { CommitWakeWord(); e.Handled = true; } };
        WpfControls.Grid.SetColumn(wakeContainer, 1);
        wakeRow.Children.Add(wakeContainer);
        stack.Children.Add(wakeRow);

        // Live mic meter + last heard
        var micRow = new WpfControls.Grid { Margin = new Wpf.Thickness(0, 0, 0, 8) };
        micRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        micRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(72) });
        micRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });

        micIcon = new WpfControls.TextBlock
        {
            Text = "\uD83C\uDF99",
            FontSize = 11,
            Foreground = WpfHelpers.TextSecondaryBrush,
            VerticalAlignment = Wpf.VerticalAlignment.Center,
            Margin = new Wpf.Thickness(0, 0, 7, 0)
        };
        micBar = new WpfControls.ProgressBar
        {
            Minimum = 0,
            Maximum = 1,
            Value = 0,
            Height = 6,
            Background = WpfHelpers.HexBrush("#18FFFFFF"),
            Foreground = WpfHelpers.AccentGreenBrush,
            BorderThickness = new Wpf.Thickness(0),
            VerticalAlignment = Wpf.VerticalAlignment.Center
        };
        lastHeard = new WpfControls.TextBlock
        {
            Text = "Listening for speech\u2026",
            FontSize = 11,
            Foreground = WpfHelpers.TextSecondaryBrush,
            VerticalAlignment = Wpf.VerticalAlignment.Center,
            TextTrimming = Wpf.TextTrimming.CharacterEllipsis,
            Margin = new Wpf.Thickness(9, 0, 0, 0)
        };
        WpfControls.Grid.SetColumn(micIcon, 0);
        WpfControls.Grid.SetColumn(micBar, 1);
        WpfControls.Grid.SetColumn(lastHeard, 2);
        micRow.Children.Add(micIcon);
        micRow.Children.Add(micBar);
        micRow.Children.Add(lastHeard);
        stack.Children.Add(micRow);

        // Microphone input device picker + Bluetooth preference + mic failure recovery banner
        var (micDevRow, micDevCb) = MakeLabeledCombo(
            "Microphone",
            new (object Value, string Display)[] { (string.Empty, "System Default") },
            v =>
            {
                if (_isSyncing) return;
                var id = v as string;
                _appState.SelectedAudioInputDeviceId = string.IsNullOrWhiteSpace(id) ? null : id;
            });
        micDevRow.Margin = new Wpf.Thickness(0, 0, 0, 5);
        micDeviceCombo = micDevCb;
        stack.Children.Add(micDevRow);

        var (btRow, btCb, _) = MakeToggleRow(
            "Prefer built-in mic over Bluetooth",
            "Keeps Bluetooth audio high quality by using your built-in mic when available",
            _appState.PreferBuiltInMicOverBluetooth,
            on => { if (!_isSyncing) _appState.PreferBuiltInMicOverBluetooth = on; });
        preferBuiltInMicToggle = btCb;
        btRow.Margin = new Wpf.Thickness(0, 0, 0, 6);
        stack.Children.Add(btRow);

        var micFailGrid = new WpfControls.Grid();
        micFailGrid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        micFailGrid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        micFailureText = new WpfControls.TextBlock
        {
            FontSize = 10.2,
            Foreground = WpfHelpers.AccentAmberBrush,
            TextWrapping = Wpf.TextWrapping.Wrap,
            VerticalAlignment = Wpf.VerticalAlignment.Center
        };
        var retryMicBtn = WpfHelpers.MakeModernButton(
            content: "Retry Mic",
            onClick: () =>
            {
                _onRetryMicrophone?.Invoke();
                RefreshMicStatus();
            },
            cornerRadius: 6,
            padding: new Wpf.Thickness(8, 2.5, 8, 2.5),
            fontSize: 10.2);
        retryMicBtn.Margin = new Wpf.Thickness(8, 0, 0, 0);
        WpfControls.Grid.SetColumn(micFailureText, 0);
        WpfControls.Grid.SetColumn(retryMicBtn, 1);
        micFailGrid.Children.Add(micFailureText);
        micFailGrid.Children.Add(retryMicBtn);
        micFailureBanner = WpfHelpers.MakeRoundedBorder(
            child: micFailGrid,
            cornerRadius: 7,
            background: WpfHelpers.HexBrush("#24FFB340"),
            borderBrush: WpfHelpers.HexBrush("#59FFB340"),
            borderThickness: 0.75,
            padding: new Wpf.Thickness(8, 5, 8, 5));
        micFailureBanner.Margin = new Wpf.Thickness(0, 0, 0, 7);
        micFailureBanner.Visibility = Wpf.Visibility.Collapsed;
        stack.Children.Add(micFailureBanner);

        // Voice engine picker (persisted across launches)
        var (engineRow, sttCombo) = MakeLabeledCombo(
            "Voice Engine",
            new (object Value, string Display)[]
            {
                (STTProviderMode.Earlybird, "Earlybird (Fast, $0)"),
                (STTProviderMode.Parakeet, "Parakeet TDT ($0, Best Offline)"),
                (STTProviderMode.WindowsLocal, "Windows Speech ($0, Built-in)"),
                (STTProviderMode.OpenAI, "OpenAI Cloud (Accurate)"),
                (STTProviderMode.Groq, "Groq Whisper Turbo (Fast Cloud)")
            },
            v => { if (!_isSyncing) _appState.SttMode = (STTProviderMode)v; });
        engineRow.Margin = new Wpf.Thickness(0, 0, 0, 4);
        sttModeCombo = sttCombo;
        sttEarlybirdItem = (WpfControls.ComboBoxItem)sttCombo.Items[0]!;
        sttParakeetItem = (WpfControls.ComboBoxItem)sttCombo.Items[1]!;
        stack.Children.Add(engineRow);

        // Local voice / Parakeet variant picker + status + Download/Remove button
        parakeetStatusPanel = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical };
        var pkRow = new WpfControls.Grid { Margin = new Wpf.Thickness(0, 2, 0, 5) };
        pkRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(88) });
        pkRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        pkRow.Children.Add(new WpfControls.TextBlock
        {
            Text = "Parakeet",
            FontSize = 10.8,
            Foreground = WpfHelpers.TextSecondaryBrush,
            VerticalAlignment = Wpf.VerticalAlignment.Center
        });
        var pkWrap = MakeSegmentedContainer();
        var pkGrid = (WpfControls.Grid)pkWrap.Child;
        var pkChoices = Enum.GetValues<ParakeetModelChoice>();
        for (int i = 0; i < pkChoices.Length; i++)
        {
            pkGrid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
            var pc = pkChoices[i];
            var btn = MakeSegmentButton(pc.DisplayName(), () => _appState.ParakeetModelChoice = pc, fontSize: 10.5);
            WpfControls.Grid.SetColumn(btn, i);
            pkGrid.Children.Add(btn);
            _parakeetModelButtons[pc] = btn;
        }
        WpfControls.Grid.SetColumn(pkWrap, 1);
        pkRow.Children.Add(pkWrap);
        pkRow.ToolTip = "English (v2) is English-only (~460 MB, higher accuracy); Multilingual (v3) supports 25 languages (~640 MB)";
        parakeetStatusPanel.Children.Add(pkRow);
        var lvRow = new WpfControls.Grid { Margin = new Wpf.Thickness(88, 0, 0, 2) };
        lvRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        lvRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });

        localVoiceStatus = new WpfControls.TextBlock
        {
            FontSize = 10.8,
            Foreground = WpfHelpers.TextSecondaryBrush,
            VerticalAlignment = Wpf.VerticalAlignment.Center,
            TextTrimming = Wpf.TextTrimming.CharacterEllipsis,
            Margin = new Wpf.Thickness(0, 0, 6, 0)
        };
        var parakeetBtns = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Horizontal };
        addParakeetBtn = WpfHelpers.MakeModernButton("Add Parakeet", _onDownloadParakeet, cornerRadius: 6, padding: new Wpf.Thickness(7, 2.5, 7, 2.5), fontSize: 10.5);
        removeParakeetBtn = WpfHelpers.MakeModernButton("Remove Parakeet", _onRemoveParakeet, cornerRadius: 6, padding: new Wpf.Thickness(7, 2.5, 7, 2.5), fontSize: 10.5, isDestructive: true);
        parakeetBtns.Children.Add(addParakeetBtn);
        parakeetBtns.Children.Add(removeParakeetBtn);
        WpfControls.Grid.SetColumn(localVoiceStatus, 0);
        WpfControls.Grid.SetColumn(parakeetBtns, 1);
        lvRow.Children.Add(localVoiceStatus);
        lvRow.Children.Add(parakeetBtns);
        parakeetStatusPanel.Children.Add(lvRow);

        parakeetNote = new WpfControls.TextBlock
        {
            FontSize = 10,
            Foreground = WpfHelpers.TextMutedBrush,
            Margin = new Wpf.Thickness(88, 0, 0, 4),
            TextWrapping = Wpf.TextWrapping.Wrap,
            Visibility = Wpf.Visibility.Collapsed
        };
        parakeetStatusPanel.Children.Add(parakeetNote);
        stack.Children.Add(parakeetStatusPanel);

        openAISttNote = new WpfControls.TextBlock
        {
            FontSize = 10,
            Foreground = WpfHelpers.TextMutedBrush,
            Margin = new Wpf.Thickness(88, 0, 0, 4),
            TextWrapping = Wpf.TextWrapping.Wrap,
            Visibility = Wpf.Visibility.Collapsed
        };
        stack.Children.Add(openAISttNote);

        groqSttPanel = new WpfControls.StackPanel
        {
            Orientation = WpfControls.Orientation.Vertical,
            Margin = new Wpf.Thickness(0, 2, 0, 2),
            Visibility = Wpf.Visibility.Collapsed
        };
        groqKeyRow = BuildKeyRow("Groq Key", SecretAccount.Groq, "Groq");
        groqSttPanel.Children.Add(groqKeyRow.Row);
        groqSttPanel.Children.Add(new WpfControls.TextBlock
        {
            Text = "Uses Groq whisper-large-v3-turbo (~150-300 ms, ~$0.04/hr). Only short command clips are sent.",
            FontSize = 10,
            Foreground = WpfHelpers.TextMutedBrush,
            Margin = new Wpf.Thickness(78, 2, 0, 2),
            TextWrapping = Wpf.TextWrapping.Wrap
        });
        stack.Children.Add(groqSttPanel);

        windowsSttNote = new WpfControls.TextBlock
        {
            Text = "Uses built-in offline Windows Speech Recognition.",
            FontSize = 10,
            Foreground = WpfHelpers.TextMutedBrush,
            Margin = new Wpf.Thickness(88, 0, 0, 4),
            TextWrapping = Wpf.TextWrapping.Wrap,
            Visibility = Wpf.Visibility.Collapsed
        };
        stack.Children.Add(windowsSttNote);

        // Voice reply picker
        var vrRow = new WpfControls.Grid { Margin = new Wpf.Thickness(0, 6, 0, 2) };
        vrRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(68) });
        vrRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        vrRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });

        vrRow.Children.Add(new WpfControls.TextBlock
        {
            Text = "Voice Reply",
            FontSize = 11.5,
            VerticalAlignment = Wpf.VerticalAlignment.Center
        });
        var voiceWrap = MakeSegmentedContainer();
        var voiceGrid = (WpfControls.Grid)voiceWrap.Child;
        var voices = Enum.GetValues<DarianVoiceChoice>();
        for (int i = 0; i < voices.Length; i++)
        {
            voiceGrid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
            var vc = voices[i];
            var btn = MakeSegmentButton(vc.DisplayName(), () => _appState.VoiceReplyChoice = vc, fontSize: 11);
            WpfControls.Grid.SetColumn(btn, i);
            voiceGrid.Children.Add(btn);
            _voiceButtons[vc] = btn;
        }
        WpfControls.Grid.SetColumn(voiceWrap, 1);
        vrRow.Children.Add(voiceWrap);

        voicePreviewBtn = WpfHelpers.MakeModernButton(
            content: "\uD83D\uDD0A",
            onClick: () =>
            {
                if (_appState.VoiceReplyChoice != DarianVoiceChoice.Off)
                    _tts.Speak("Ready whenever you need me.", _appState.VoiceReplyChoice);
            },
            cornerRadius: 7,
            padding: new Wpf.Thickness(7, 3.5, 7, 3.5),
            fontSize: 11.5,
            toolTip: "Preview selected voice");
        voicePreviewBtn.Margin = new Wpf.Thickness(6, 0, 0, 0);
        WpfControls.Grid.SetColumn(voicePreviewBtn, 2);
        vrRow.Children.Add(voicePreviewBtn);
        stack.Children.Add(vrRow);

        voiceNote = new WpfControls.TextBlock
        {
            FontSize = 10,
            Foreground = WpfHelpers.AccentAmberBrush,
            TextWrapping = Wpf.TextWrapping.Wrap,
            Margin = new Wpf.Thickness(68, 2, 0, 2),
            Visibility = Wpf.Visibility.Collapsed
        };
        stack.Children.Add(voiceNote);

        // Background mode toggle
        var (bgRow, bgCb, _) = MakeToggleRow(
            "Background Mode",
            "Keeps your cursor in place and prefers background UIA clicks; typing and shortcuts still use the front window",
            _appState.BackgroundModeEnabled,
            on => { if (!_isSyncing) _appState.BackgroundModeEnabled = on; });
        bgToggle = bgCb;
        bgRow.Margin = new Wpf.Thickness(0, 7, 0, 4);
        stack.Children.Add(bgRow);

        stack.Children.Add(WpfHelpers.MakeDivider(5));

        // Local Privacy Shield
        var (privRow, privCb, privSub) = MakeToggleRow(
            "Local Privacy Shield",
            "Hides blocked apps & masks keys, cards & passwords locally",
            _appState.EnablePrivacyShield,
            on =>
            {
                if (_isSyncing) return;
                _appState.EnablePrivacyShield = on;
                _vision.UpdateExcludedApps(_appState.ExcludedAppNameSet());
            });
        privacyToggle = privCb;
        privacySubtitle = privSub!;
        privRow.Margin = new Wpf.Thickness(0, 2, 0, 4);
        stack.Children.Add(privRow);

        blockedSection = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical, Margin = new Wpf.Thickness(0, 4, 0, 0) };
        blockedWrap = new WpfControls.WrapPanel { Orientation = WpfControls.Orientation.Horizontal };
        blockedSection.Children.Add(blockedWrap);

        var addRow = new WpfControls.Grid { Margin = new Wpf.Thickness(0, 6, 0, 0) };
        addRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        addRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        var (addCont, addTb, _) = WpfHelpers.MakeDarkTextBox("Add app to hide (e.g. Banking, WhatsApp)", fontSize: 11, height: 25);
        addBlockedBox = addTb;
        addTb.KeyDown += (_, e) => { if (e.Key == WpfInput.Key.Enter) { AddBlockedApp(); e.Handled = true; } };
        var addBtn = WpfHelpers.MakeModernButton("+", AddBlockedApp, cornerRadius: 6, padding: new Wpf.Thickness(10, 2, 10, 2), fontSize: 13, fontWeight: Wpf.FontWeights.Bold, toolTip: "Hide app from Benson");
        addBtn.Margin = new Wpf.Thickness(6, 0, 0, 0);
        WpfControls.Grid.SetColumn(addCont, 0);
        WpfControls.Grid.SetColumn(addBtn, 1);
        addRow.Children.Add(addCont);
        addRow.Children.Add(addBtn);
        blockedSection.Children.Add(addRow);
        stack.Children.Add(blockedSection);

        return WpfHelpers.MakeSectionCard("Listening & Privacy", stack);
    }

    private WpfControls.Border BuildPermissionsAndCommandCard(
        out PermPillControls mic,
        out PermPillControls speech,
        out PermPillControls ax,
        out PermPillControls screen,
        out WpfControls.TextBox cmdBox,
        out WpfControls.TextBlock cmdPlaceholder,
        out WpfControls.Button stopBtn,
        out WpfControls.TextBlock hotkeyHint)
    {
        var stack = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical };

        var pills = new WpfControls.WrapPanel { Orientation = WpfControls.Orientation.Horizontal, Margin = new Wpf.Thickness(0, 0, 0, 4) };
        mic = BuildPermPill("Mic", OpenMicrophonePrivacySettings);
        speech = BuildPermPill("Speech", _onRefreshPermissions);
        ax = BuildPermPill("Accessibility", _onRefreshPermissions);
        screen = BuildPermPill("Screen", _onRefreshPermissions);
        pills.Children.Add(mic.Button);
        pills.Children.Add(speech.Button);
        pills.Children.Add(ax.Button);
        pills.Children.Add(screen.Button);
        stack.Children.Add(pills);

        stack.Children.Add(new WpfControls.TextBlock
        {
            Text = "Windows enables UI Automation & Screen Capture automatically; click Mic for Windows Privacy.",
            FontSize = 10,
            Foreground = WpfHelpers.TextMutedBrush,
            TextWrapping = Wpf.TextWrapping.Wrap,
            Margin = new Wpf.Thickness(0, 0, 0, 8)
        });

        var cmdRow = new WpfControls.Grid { Margin = new Wpf.Thickness(0, 0, 0, 4) };
        cmdRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        cmdRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        cmdRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });

        var (cmdCont, tb, ph) = WpfHelpers.MakeDarkTextBox($"Command (or press {_appState.CommandBarHotkey.DisplayName()} anywhere)", fontSize: 11.5);
        cmdBox = tb;
        cmdPlaceholder = ph;
        tb.KeyDown += (_, e) => { if (e.Key == WpfInput.Key.Enter) { RunManualCommand(); e.Handled = true; } };

        var runBtn = WpfHelpers.MakeModernButton("Run", RunManualCommand, cornerRadius: 7, padding: new Wpf.Thickness(10, 4, 10, 4), isPrimary: true);
        runBtn.Margin = new Wpf.Thickness(6, 0, 0, 0);

        stopBtn = WpfHelpers.MakeModernButton("Stop", _onEmergencyStop, cornerRadius: 7, padding: new Wpf.Thickness(9, 4, 9, 4), isDestructive: true);
        stopBtn.Margin = new Wpf.Thickness(5, 0, 0, 0);
        stopBtn.Visibility = Wpf.Visibility.Collapsed;

        WpfControls.Grid.SetColumn(cmdCont, 0);
        WpfControls.Grid.SetColumn(runBtn, 1);
        WpfControls.Grid.SetColumn(stopBtn, 2);
        cmdRow.Children.Add(cmdCont);
        cmdRow.Children.Add(runBtn);
        cmdRow.Children.Add(stopBtn);
        stack.Children.Add(cmdRow);

        hotkeyHint = new WpfControls.TextBlock
        {
            FontSize = 10,
            Foreground = WpfHelpers.TextMutedBrush
        };
        stack.Children.Add(hotkeyHint);

        return WpfHelpers.MakeSectionCard("Permissions & Quick Command", stack);
    }

    private WpfControls.Border BuildAdvancedExpander(
        out WpfControls.CheckBox showDeveloperControlsToggle,
        out WpfControls.StackPanel developerControlsPanel,
        out WpfControls.CheckBox useCustomToggle,
        out WpfControls.StackPanel customPanel,
        out WpfControls.Button presetVercel,
        out WpfControls.Button presetOllama,
        out WpfControls.Button presetLmStudio,
        out WpfControls.Button presetVllm,
        out WpfControls.Button detectOllamaBtn,
        out WpfControls.WrapPanel ollamaWrap,
        out WpfControls.TextBlock ollamaStatus,
        out WpfControls.TextBox baseUrlBox,
        out WpfControls.TextBox modelIdBox,
        out WpfControls.TextBlock customCoordNote,
        out KeyRowControls customKeyAdvRow,
        out KeyRowControls geminiRow,
        out WpfControls.TextBlock geminiNote,
        out KeyRowControls jevRow,
        out WpfControls.TextBlock jevNote,
        out WpfControls.CheckBox autoEffortToggle,
        out Wpf.UIElement openAIFastModeRow,
        out WpfControls.CheckBox openAIFastModeToggle,
        out Wpf.UIElement openAITerraVisionRow,
        out WpfControls.CheckBox openAITerraVisionToggle,
        out WpfControls.CheckBox anthropicWebSearchToggle,
        out WpfControls.CheckBox chimesToggle,
        out WpfControls.Grid bargeInRow,
        out WpfControls.CheckBox bargeInToggle,
        out WpfControls.CheckBox sileroToggle,
        out WpfControls.TextBlock sileroSubtitle,
        out WpfControls.Button downloadSileroBtn,
        out WpfControls.ComboBox pttTriggerCombo,
        out WpfControls.Grid pttModeRow,
        out WpfControls.ComboBox pttModeCombo,
        out WpfControls.CheckBox pauseWhenLockedToggle,
        out WpfControls.CheckBox highResScreenshotsToggle,
        out WpfControls.CheckBox cropToggle,
        out WpfControls.TextBlock historyTurnsLabel,
        out WpfControls.CheckBox shellToggle,
        out WpfControls.CheckBox cdpToggle,
        out Wpf.UIElement cdpPortContainer,
        out WpfControls.TextBox cdpPortBox,
        out WpfControls.CheckBox confirmToggle,
        out WpfControls.CheckBox confirmSendsToggle,
        out WpfControls.CheckBox guardLinksToggle,
        out WpfControls.CheckBox stealthToggle,
        out WpfControls.ComboBox pillPlacementCombo,
        out WpfControls.CheckBox launchAtLoginToggle,
        out WpfControls.TextBlock launchAtLoginSubtitle,
        out WpfControls.CheckBox updatesToggle,
        out WpfControls.TextBlock updatesSubtitle,
        out WpfControls.ComboBox cmdBarHkCombo,
        out WpfControls.CheckBox alwaysShowCommandBarToggle,
        out WpfControls.ComboBox abortHkCombo,
        out WpfControls.CheckBox sysAudioToggle,
        out WpfControls.Grid sysAudioBufRow,
        out WpfControls.TextBlock memorySubtitle,
        out WpfControls.Button copyMcpBtn,
        out WpfControls.Button copyDiagnosticsBtn,
        out WpfControls.TextBlock footerInfo,
        out WpfControls.Button reset30dBtn,
        out WpfControls.Button clearLogBtn,
        out WpfControls.Border logBorder,
        out WpfControls.TextBlock logText)
    {
        var body = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical, Margin = new Wpf.Thickness(0, 8, 0, 0) };

        // Developer Controls master toggle
        var (devRow, devCb, _) = MakeToggleRow(
            "Developer Controls",
            "Show local endpoints, helper models, vision tuning, shell/CDP & MCP",
            _appState.ShowDeveloperControls,
            on => { if (!_isSyncing) _appState.ShowDeveloperControls = on; });
        showDeveloperControlsToggle = devCb;
        devRow.Margin = new Wpf.Thickness(2, 0, 2, 8);
        body.Children.Add(devRow);

        developerControlsPanel = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical };

        // 1. Model & Speed (inside Developer Controls)
        var modelBody = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical };
        var (ucRow, ucCb, _) = MakeToggleRow(
            "Use Local / Custom Endpoint (Experimental)",
            null,
            _appState.ProviderChoice == LLMProviderChoice.Custom,
            on =>
            {
                if (_isSyncing) return;
                CancelKeyValidation(clearStatus: true);
                _appState.ProviderChoice = on ? LLMProviderChoice.Custom : LLMProviderChoice.Anthropic;
            });
        useCustomToggle = ucCb;
        modelBody.Children.Add(ucRow);

        customPanel = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical, Margin = new Wpf.Thickness(0, 7, 0, 0) };
        var presetsWrap = new WpfControls.WrapPanel { Orientation = WpfControls.Orientation.Horizontal, Margin = new Wpf.Thickness(0, 0, 0, 6) };
        presetVercel = MakePresetChip("Vercel DeepSeek 1k/s", VercelBaseUrl, VercelModelId);
        presetOllama = MakePresetChip("Ollama", OllamaBaseUrl, "qwen3.5:9b");
        presetLmStudio = MakePresetChip("LM Studio", "http://localhost:1234/v1", "local-model");
        presetVllm = MakePresetChip("vLLM", "http://localhost:8000/v1", "Qwen/Qwen3.8-27B");
        presetVllm.ToolTip = "Local or SSH-tunneled vLLM / SGLang server (e.g. Qwen/Qwen3.8-27B or Hcompany/Holo3.1-35B-A3B)";
        detectOllamaBtn = WpfHelpers.MakeModernButton("Detect Ollama", DetectOllamaModels, cornerRadius: 6, padding: new Wpf.Thickness(8, 2.5, 8, 2.5), fontSize: 10.5);
        detectOllamaBtn.Margin = new Wpf.Thickness(0, 0, 4, 4);
        presetsWrap.Children.Add(presetVercel);
        presetsWrap.Children.Add(presetOllama);
        presetsWrap.Children.Add(presetLmStudio);
        presetsWrap.Children.Add(presetVllm);
        presetsWrap.Children.Add(detectOllamaBtn);
        customPanel.Children.Add(presetsWrap);

        ollamaWrap = new WpfControls.WrapPanel { Orientation = WpfControls.Orientation.Horizontal, Margin = new Wpf.Thickness(0, 0, 0, 4), Visibility = Wpf.Visibility.Collapsed };
        ollamaStatus = new WpfControls.TextBlock { FontSize = 10, Foreground = WpfHelpers.TextSecondaryBrush, Margin = new Wpf.Thickness(0, 0, 0, 5), Visibility = Wpf.Visibility.Collapsed };
        customPanel.Children.Add(ollamaWrap);
        customPanel.Children.Add(ollamaStatus);

        var (urlRow, urlTb) = MakeLabeledTextField("Base URL", OllamaBaseUrl, _appState.CustomBaseUrl, v => { if (!_isSyncing) _appState.CustomBaseUrl = v; });
        var (modRow, modTb) = MakeLabeledTextField("Model ID", "qwen3.5:9b", _appState.CustomModelId, v => { if (!_isSyncing) _appState.CustomModelId = v; });
        baseUrlBox = urlTb;
        modelIdBox = modTb;
        urlRow.Margin = new Wpf.Thickness(0, 0, 0, 5);
        modRow.Margin = new Wpf.Thickness(0, 0, 0, 5);
        customPanel.Children.Add(urlRow);
        customPanel.Children.Add(modRow);

        var coordRow = new WpfControls.Grid { Margin = new Wpf.Thickness(0, 0, 0, 3) };
        coordRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(78) });
        coordRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        coordRow.Children.Add(new WpfControls.TextBlock
        {
            Text = "Coords",
            FontSize = 11.5,
            VerticalAlignment = Wpf.VerticalAlignment.Center
        });
        var coordWrap = MakeSegmentedContainer();
        var coordGrid = (WpfControls.Grid)coordWrap.Child;
        var coordSpaces = Enum.GetValues<ModelCoordinateSpace>();
        for (int i = 0; i < coordSpaces.Length; i++)
        {
            coordGrid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
            var cs = coordSpaces[i];
            var btn = MakeSegmentButton(cs.ShortLabel(), () => _appState.CustomCoordinateSpace = cs, fontSize: 10.5);
            WpfControls.Grid.SetColumn(btn, i);
            coordGrid.Children.Add(btn);
            _customCoordButtons[cs] = btn;
        }
        WpfControls.Grid.SetColumn(coordWrap, 1);
        coordRow.Children.Add(coordWrap);
        coordRow.ToolTip = "Click coordinate scale for custom models. Auto picks 0-1000 for Gemini, Qwen3+, Holo, and GUI-Owl; 0-1 for Moondream; exact pixels otherwise.";
        customPanel.Children.Add(coordRow);

        customCoordNote = new WpfControls.TextBlock
        {
            FontSize = 10,
            Foreground = WpfHelpers.TextMutedBrush,
            Margin = new Wpf.Thickness(78, 0, 0, 5),
            Visibility = Wpf.Visibility.Collapsed
        };
        customPanel.Children.Add(customCoordNote);

        customKeyAdvRow = BuildKeyRow("API Key", SecretAccount.Custom, "Custom");
        customPanel.Children.Add(customKeyAdvRow.Row);
        modelBody.Children.Add(customPanel);

        modelBody.Children.Add(WpfHelpers.MakeDivider(8));

        // Optional fast decision keys
        modelBody.Children.Add(new WpfControls.TextBlock
        {
            Text = "Optional Fast Decision Models",
            FontSize = 11,
            FontWeight = Wpf.FontWeights.SemiBold,
            Foreground = WpfHelpers.TextSecondaryBrush,
            Margin = new Wpf.Thickness(0, 0, 0, 6)
        });
        geminiRow = BuildKeyRow("Gemini Dec 2", SecretAccount.GeminiDecision, "Gemini Decision 2");
        geminiNote = new WpfControls.TextBlock { FontSize = 10, Foreground = WpfHelpers.TextMutedBrush, Margin = new Wpf.Thickness(0, 2, 0, 6), TextWrapping = Wpf.TextWrapping.Wrap };
        jevRow = BuildKeyRow("Jev Turbo", SecretAccount.Jev, "Jev Turbo");
        jevNote = new WpfControls.TextBlock { FontSize = 10, Foreground = WpfHelpers.TextMutedBrush, Margin = new Wpf.Thickness(0, 2, 0, 6), TextWrapping = Wpf.TextWrapping.Wrap };
        modelBody.Children.Add(geminiRow.Row);
        modelBody.Children.Add(geminiNote);
        modelBody.Children.Add(jevRow.Row);
        modelBody.Children.Add(jevNote);

        modelBody.Children.Add(WpfHelpers.MakeDivider(6));

        var (aeRow, aeCb, _) = MakeToggleRow("Auto Effort Bump", "Auto 1-turn effort bump on repetition recovery", _appState.AutoEffortBump, on => { if (!_isSyncing) _appState.AutoEffortBump = on; });
        autoEffortToggle = aeCb;
        modelBody.Children.Add(aeRow);

        var (fmRow, fmCb, _) = MakeToggleRow("OpenAI Fast Mode", "Uses service_tier: fast on OpenAI (~2x token cost)", _appState.UseOpenAIFastMode, on => { if (!_isSyncing) _appState.UseOpenAIFastMode = on; });
        openAIFastModeRow = fmRow;
        openAIFastModeToggle = fmCb;
        fmRow.Margin = new Wpf.Thickness(0, 6, 0, 0);
        modelBody.Children.Add(fmRow);

        var (terraRow, terraCb, _) = MakeToggleRow("OpenAI Terra for Vision Turns", "Use GPT-6 Terra on screenshot turns for stronger visual grounding", _appState.UseOpenAITerraForVision, on => { if (!_isSyncing) _appState.UseOpenAITerraForVision = on; });
        openAITerraVisionRow = terraRow;
        openAITerraVisionToggle = terraCb;
        terraRow.Margin = new Wpf.Thickness(0, 6, 0, 0);
        modelBody.Children.Add(terraRow);

        var (wsRow, wsCb, _) = MakeToggleRow("Anthropic Web Search (Opt-in)", "Allow Claude to use built-in web search for live answers", _appState.EnableAnthropicWebSearch, on => { if (!_isSyncing) _appState.EnableAnthropicWebSearch = on; });
        anthropicWebSearchToggle = wsCb;
        wsRow.Margin = new Wpf.Thickness(0, 6, 0, 0);
        modelBody.Children.Add(wsRow);

        developerControlsPanel.Children.Add(MakeAdvSubGroup("Model & Speed", modelBody));

        // 2. Developer Vision, Shell & MCP (inside Developer Controls)
        var devAutoBody = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical };
        var (hrRow, hrCb, _) = MakeToggleRow("High-Res Screenshots", "Capture up to 2576px for sharper small text on supported high-res models", _appState.HighResScreenshots, on => { if (!_isSyncing) _appState.HighResScreenshots = on; });
        highResScreenshotsToggle = hrCb;
        hrRow.Margin = new Wpf.Thickness(0, 0, 0, 6);
        devAutoBody.Children.Add(hrRow);

        var (crRow, crCb, _) = MakeToggleRow("Prefer Active Window Crop", "Faster & ~40% cheaper vision tokens (off = full display)", _appState.PreferActiveWindowCrop, on => { if (!_isSyncing) _appState.PreferActiveWindowCrop = on; });
        cropToggle = crCb;
        crRow.Margin = new Wpf.Thickness(0, 0, 0, 6);
        devAutoBody.Children.Add(crRow);

        // Screenshot history turns stepper
        var histRow = new WpfControls.Grid { Margin = new Wpf.Thickness(0, 0, 0, 6) };
        histRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        histRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        historyTurnsLabel = new WpfControls.TextBlock { FontSize = 11.5, VerticalAlignment = Wpf.VerticalAlignment.Center };
        var stepBtns = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Horizontal };
        var minusBtn = WpfHelpers.MakeModernButton("\u2212", () => _appState.ScreenshotHistoryTurns = Math.Max(1, _appState.ScreenshotHistoryTurns - 1), cornerRadius: 6, padding: new Wpf.Thickness(8, 1.5, 8, 1.5), fontSize: 12);
        var plusBtn = WpfHelpers.MakeModernButton("+", () => _appState.ScreenshotHistoryTurns = Math.Min(10, _appState.ScreenshotHistoryTurns + 1), cornerRadius: 6, padding: new Wpf.Thickness(8, 1.5, 8, 1.5), fontSize: 12);
        plusBtn.Margin = new Wpf.Thickness(4, 0, 0, 0);
        stepBtns.Children.Add(minusBtn);
        stepBtns.Children.Add(plusBtn);
        WpfControls.Grid.SetColumn(historyTurnsLabel, 0);
        WpfControls.Grid.SetColumn(stepBtns, 1);
        histRow.Children.Add(historyTurnsLabel);
        histRow.Children.Add(stepBtns);
        devAutoBody.Children.Add(histRow);

        var (shRow, shCb, _) = MakeToggleRow("Instant App & Tab Shortcuts (Shell/Scripts)", "Allow sandboxed PowerShell & browser tab reuse helpers", _appState.AllowShellCommands, on => { if (!_isSyncing) _appState.AllowShellCommands = on; });
        shellToggle = shCb;
        shRow.Margin = new Wpf.Thickness(0, 0, 0, 6);
        devAutoBody.Children.Add(shRow);

        // Browser CDP + port
        var cdpOuter = new WpfControls.Grid { Margin = new Wpf.Thickness(0, 0, 0, 6) };
        cdpOuter.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        cdpOuter.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        var (cdpRow, cdpCb, _) = MakeToggleRow("Background Browser Control (CDP)", "Optional Chrome / Edge / Brave DevTools bridge", _appState.EnableBrowserCdp, on => { if (!_isSyncing) _appState.EnableBrowserCdp = on; });
        cdpToggle = cdpCb;
        var (portCont, portTb, _) = WpfHelpers.MakeDarkTextBox("9222", _appState.CdpPort.ToString(CultureInfo.InvariantCulture), width: 62, fontSize: 11.5, height: 25);
        cdpPortContainer = portCont;
        cdpPortBox = portTb;
        portTb.LostKeyboardFocus += (_, _) => CommitCdpPort();
        portTb.KeyDown += (_, e) => { if (e.Key == WpfInput.Key.Enter) { CommitCdpPort(); e.Handled = true; } };
        portCont.Margin = new Wpf.Thickness(8, 0, 0, 0);
        portCont.Visibility = _appState.EnableBrowserCdp ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
        WpfControls.Grid.SetColumn(cdpRow, 0);
        WpfControls.Grid.SetColumn(portCont, 1);
        cdpOuter.Children.Add(cdpRow);
        cdpOuter.Children.Add(portCont);
        devAutoBody.Children.Add(cdpOuter);

        devAutoBody.Children.Add(WpfHelpers.MakeDivider(6));

        // MCP Server
        var mcpRow = new WpfControls.Grid();
        mcpRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        mcpRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        var mcpTextStack = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical };
        mcpTextStack.Children.Add(new WpfControls.TextBlock { Text = "MCP Server (Benson.exe --mcp)", FontSize = 12 });
        mcpTextStack.Children.Add(new WpfControls.TextBlock { Text = "Drive Benson safely from Claude Code, Cursor, or Codex", FontSize = 10, Foreground = WpfHelpers.TextMutedBrush });
        WpfControls.Button? localCopyBtn = null;
        copyMcpBtn = WpfHelpers.MakeModernButton("Copy Config", () =>
        {
            var snippet = JarvisMcpServer.McpConfigSnippet();
            try { Wpf.Clipboard.SetText(snippet); }
            catch { _tools.SetClipboard(snippet); }
            if (localCopyBtn is not null)
            {
                localCopyBtn.Content = "Copied!";
                FlashLater(1800, () => localCopyBtn.Content = "Copy Config");
            }
        }, cornerRadius: 6, padding: new Wpf.Thickness(8, 3, 8, 3), fontSize: 11);
        localCopyBtn = copyMcpBtn;
        copyMcpBtn.Margin = new Wpf.Thickness(6, 0, 0, 0);
        WpfControls.Grid.SetColumn(mcpTextStack, 0);
        WpfControls.Grid.SetColumn(copyMcpBtn, 1);
        mcpRow.Children.Add(mcpTextStack);
        mcpRow.Children.Add(copyMcpBtn);
        devAutoBody.Children.Add(mcpRow);

        developerControlsPanel.Children.Add(MakeAdvSubGroup("Vision, Shell & MCP", devAutoBody));
        body.Children.Add(developerControlsPanel);

        // 2. Voice & Audio
        var voiceBody = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical };
        var (chRow, chCb, _) = MakeToggleRow("Chimes", "Subtle audio cues on wake, confirm, done & stop", _appState.EnableChimes, on => { if (!_isSyncing) _appState.EnableChimes = on; });
        chimesToggle = chCb;
        chRow.Margin = new Wpf.Thickness(0, 0, 0, 6);
        voiceBody.Children.Add(chRow);

        var (biRow, biCb, _) = MakeToggleRow("TTS Barge-In", "Interrupt Benson voice reply mid-sentence", _appState.EnableTtsBargeIn, on => { if (!_isSyncing) _appState.EnableTtsBargeIn = on; });
        bargeInRow = biRow;
        bargeInToggle = biCb;
        biRow.Margin = new Wpf.Thickness(0, 0, 0, 6);
        voiceBody.Children.Add(biRow);

        var sileroOuter = new WpfControls.Grid();
        sileroOuter.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        sileroOuter.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        var (silRow, silCb, silSub) = MakeToggleRow("Smart Speech Detection (Recommended)", "Filters out room noise & clicks before listening", _appState.UseSileroVad, on => { if (!_isSyncing) _appState.UseSileroVad = on; });
        sileroToggle = silCb;
        sileroSubtitle = silSub!;
        downloadSileroBtn = WpfHelpers.MakeModernButton("Download (~2 MB)", _onDownloadSileroVad, cornerRadius: 6, padding: new Wpf.Thickness(8, 3, 8, 3), fontSize: 10.5);
        downloadSileroBtn.Margin = new Wpf.Thickness(8, 0, 0, 0);
        WpfControls.Grid.SetColumn(silRow, 0);
        WpfControls.Grid.SetColumn(downloadSileroBtn, 1);
        sileroOuter.Children.Add(silRow);
        sileroOuter.Children.Add(downloadSileroBtn);
        voiceBody.Children.Add(sileroOuter);

        voiceBody.Children.Add(WpfHelpers.MakeDivider(6));

        var (pttRow, pttCb) = MakeLabeledCombo("Push-to-Talk", Enum.GetValues<PushToTalkTrigger>().Select(t => ((object)t, t.DisplayName())), v => { if (!_isSyncing) _appState.PushToTalkTrigger = (PushToTalkTrigger)v; });
        pttTriggerCombo = pttCb;
        pttRow.Margin = new Wpf.Thickness(0, 0, 0, 6);
        voiceBody.Children.Add(pttRow);

        var (ptmRow, ptmCb) = MakeLabeledCombo("PTT Mode", Enum.GetValues<PushToTalkMode>().Select(m => ((object)m, m.DisplayName())), v => { if (!_isSyncing) _appState.PushToTalkMode = (PushToTalkMode)v; });
        pttModeRow = ptmRow;
        pttModeCombo = ptmCb;
        ptmRow.Margin = new Wpf.Thickness(0, 0, 0, 6);
        voiceBody.Children.Add(ptmRow);

        var (plRow, plCb, _) = MakeToggleRow("Pause Listening When Locked", "Stop listening automatically while Windows is locked or asleep", _appState.PauseListeningWhenLocked, on => { if (!_isSyncing) _appState.PauseListeningWhenLocked = on; });
        pauseWhenLockedToggle = plCb;
        plRow.Margin = new Wpf.Thickness(0, 0, 0, 6);
        voiceBody.Children.Add(plRow);

        // System Audio Ear
        var (saRow, saCb, _) = MakeToggleRow("System Audio Ear (RAM-only)", "Rolling loopback buffer (purged on sleep; transcribed only when asked)", _appState.EnableSystemAudioEar, on => { if (!_isSyncing) _appState.EnableSystemAudioEar = on; });
        sysAudioToggle = saCb;
        voiceBody.Children.Add(saRow);

        sysAudioBufRow = new WpfControls.Grid { Margin = new Wpf.Thickness(0, 5, 0, 0) };
        sysAudioBufRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(56) });
        sysAudioBufRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        sysAudioBufRow.Children.Add(new WpfControls.TextBlock { Text = "Buffer", FontSize = 11, Foreground = WpfHelpers.TextSecondaryBrush, VerticalAlignment = Wpf.VerticalAlignment.Center });
        var bufWrap = MakeSegmentedContainer();
        var bufGrid = (WpfControls.Grid)bufWrap.Child;
        int[] bufOptions = [30, 60, 90, 120, 180];
        for (int i = 0; i < bufOptions.Length; i++)
        {
            bufGrid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
            int secs = bufOptions[i];
            var btn = MakeSegmentButton($"{secs}s", () => _appState.SystemAudioBufferSeconds = secs, fontSize: 10.5);
            WpfControls.Grid.SetColumn(btn, i);
            bufGrid.Children.Add(btn);
            _bufferButtons[secs] = btn;
        }
        WpfControls.Grid.SetColumn(bufWrap, 1);
        sysAudioBufRow.Children.Add(bufWrap);
        voiceBody.Children.Add(sysAudioBufRow);
        body.Children.Add(MakeAdvSubGroup("Voice & Audio", voiceBody));

        // 3. Safety & Privacy
        var autoBody = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical };
        var (cfRow, cfCb, _) = MakeToggleRow("Confirm Before Risky Actions", "Require explicit approval for destructive or outbound actions", _appState.RequireVoiceConfirmation, on => { if (!_isSyncing) _appState.RequireVoiceConfirmation = on; });
        confirmToggle = cfCb;
        cfRow.Margin = new Wpf.Thickness(0, 0, 0, 6);
        autoBody.Children.Add(cfRow);

        var (csRow, csCb, _) = MakeToggleRow("Confirm Before Sending", "Ask before sending emails, chat messages, or posts", _appState.ConfirmSends, on => { if (!_isSyncing) _appState.ConfirmSends = on; });
        confirmSendsToggle = csCb;
        csRow.Margin = new Wpf.Thickness(0, 0, 0, 6);
        autoBody.Children.Add(csRow);

        var (glRow, glCb, _) = MakeToggleRow("Guard Unrequested Links", "Block unexpected URLs from untrusted pages or prompts", _appState.GuardUnrequestedLinks, on => { if (!_isSyncing) _appState.GuardUnrequestedLinks = on; });
        guardLinksToggle = glCb;
        glRow.Margin = new Wpf.Thickness(0, 0, 0, 6);
        autoBody.Children.Add(glRow);

        var (stRow, stCb, _) = MakeToggleRow("Stealth on Screen Share", "Hide orb, status pill & HUD overlays during screen shares", _appState.StealthOnScreenShare, on => { if (!_isSyncing) _appState.StealthOnScreenShare = on; });
        stealthToggle = stCb;
        stRow.Margin = new Wpf.Thickness(0, 0, 0, 6);
        autoBody.Children.Add(stRow);

        var (pillRow, pillCb) = MakeLabeledCombo(
            "Status Pill",
            Enum.GetValues<StatusPillPlacement>().Select(p => ((object)p, StatusPillPolicy.DisplayName(p))),
            v => { if (!_isSyncing) _appState.StatusPillPlacement = StatusPillPolicy.ToWireValue((StatusPillPlacement)v); });
        pillPlacementCombo = pillCb;
        autoBody.Children.Add(pillRow);
        body.Children.Add(MakeAdvSubGroup("Safety & Display", autoBody));

        // 4. System & Data
        var sysBody = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical };
        var (llRow, llCb, llSub) = MakeToggleRow("Launch at Login", "Start Benson automatically when you sign in to Windows", ReadLaunchAtLogin(), on =>
        {
            if (_isSyncing) return;
            ApplyLaunchAtLogin(on);
        });
        launchAtLoginToggle = llCb;
        launchAtLoginSubtitle = llSub!;
        llRow.Margin = new Wpf.Thickness(0, 0, 0, 6);
        sysBody.Children.Add(llRow);

        var (upRow, upCb, upSub) = MakeToggleRow(
            UpdateText.SwitchTitle,
            UpdateText.SwitchDetail(installsWhenIdle: true),
            _appState.UpdatesAutomatically,
            on => { if (!_isSyncing) _appState.UpdatesAutomatically = on; });
        updatesToggle = upCb;
        updatesSubtitle = upSub!;
        upRow.Margin = new Wpf.Thickness(0, 0, 0, 6);
        sysBody.Children.Add(upRow);

        var (cbHkRow, cbHk) = MakeLabeledCombo("Command Bar", Enum.GetValues<CommandBarHotkey>().Select(h => ((object)h, h.DisplayName())), v => { if (!_isSyncing) _appState.CommandBarHotkey = (CommandBarHotkey)v; });
        cmdBarHkCombo = cbHk;
        cbHkRow.Margin = new Wpf.Thickness(0, 0, 0, 6);
        sysBody.Children.Add(cbHkRow);

        var (ascRow, ascCb, _) = MakeToggleRow(
            "Always show command bar",
            "Keeps the \"Ask Benson...\" bar at the top of the screen while Benson is idle. Click it or press the Command Bar shortcut to type.",
            _appState.AlwaysShowCommandBar,
            on => { if (!_isSyncing) _appState.AlwaysShowCommandBar = on; });
        alwaysShowCommandBarToggle = ascCb;
        ascRow.Margin = new Wpf.Thickness(0, 0, 0, 6);
        sysBody.Children.Add(ascRow);

        var (abHkRow, abHk) = MakeLabeledCombo("Abort Hotkey", Enum.GetValues<AbortHotkey>().Select(h => ((object)h, h.DisplayName())), v => { if (!_isSyncing) _appState.AbortHotkey = (AbortHotkey)v; });
        abortHkCombo = abHk;
        sysBody.Children.Add(abHkRow);

        sysBody.Children.Add(WpfHelpers.MakeDivider(8));

        // Personal memory
        var memRow = new WpfControls.Grid { Margin = new Wpf.Thickness(0, 0, 0, 8) };
        memRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        memRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        memRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        var memTextStack = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical };
        memTextStack.Children.Add(new WpfControls.TextBlock { Text = "Personal Memory (memory.md)", FontSize = 12 });
        memorySubtitle = new WpfControls.TextBlock { Text = "Say \"Benson, remember that\u2026\" \u00B7 0 tokens when empty", FontSize = 10, Foreground = WpfHelpers.TextMutedBrush };
        memTextStack.Children.Add(memorySubtitle);
        var openMemBtn = WpfHelpers.MakeModernButton("Open", () => _memory.OpenInDefaultEditor(_tools), cornerRadius: 6, padding: new Wpf.Thickness(8, 3, 8, 3), fontSize: 11);
        openMemBtn.Margin = new Wpf.Thickness(6, 0, 4, 0);
        var capturedMemSub = memorySubtitle;
        var clearMemBtn = WpfHelpers.MakeModernButton("Clear", () =>
        {
            _memory.Clear();
            capturedMemSub.Text = "Memory cleared.";
            FlashLater(2000, () => capturedMemSub.Text = "Say \"Benson, remember that\u2026\" \u00B7 0 tokens when empty");
        }, cornerRadius: 6, padding: new Wpf.Thickness(8, 3, 8, 3), fontSize: 11, isDestructive: true);
        WpfControls.Grid.SetColumn(memTextStack, 0);
        WpfControls.Grid.SetColumn(openMemBtn, 1);
        WpfControls.Grid.SetColumn(clearMemBtn, 2);
        memRow.Children.Add(memTextStack);
        memRow.Children.Add(openMemBtn);
        memRow.Children.Add(clearMemBtn);
        sysBody.Children.Add(memRow);

        // Share-safe Diagnostics report
        var diagRow = new WpfControls.Grid();
        diagRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        diagRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        var diagTextStack = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical };
        diagTextStack.Children.Add(new WpfControls.TextBlock { Text = "Diagnostics Report", FontSize = 12 });
        diagTextStack.Children.Add(new WpfControls.TextBlock { Text = "Share-safe snapshot with timings (no keys or speech text)", FontSize = 10, Foreground = WpfHelpers.TextMutedBrush });
        WpfControls.Button? localDiagBtn = null;
        copyDiagnosticsBtn = WpfHelpers.MakeModernButton("Copy Diagnostics", () =>
        {
            CopyDiagnosticsReport();
            if (localDiagBtn is not null)
            {
                localDiagBtn.Content = "Copied!";
                FlashLater(1800, () => localDiagBtn.Content = "Copy Diagnostics");
            }
        }, cornerRadius: 6, padding: new Wpf.Thickness(8, 3, 8, 3), fontSize: 11);
        localDiagBtn = copyDiagnosticsBtn;
        copyDiagnosticsBtn.Margin = new Wpf.Thickness(6, 0, 0, 0);
        WpfControls.Grid.SetColumn(diagTextStack, 0);
        WpfControls.Grid.SetColumn(copyDiagnosticsBtn, 1);
        diagRow.Children.Add(diagTextStack);
        diagRow.Children.Add(copyDiagnosticsBtn);
        sysBody.Children.Add(diagRow);
        body.Children.Add(MakeAdvSubGroup("System & Data", sysBody));

        // Footer
        var footRow = new WpfControls.Grid { Margin = new Wpf.Thickness(0, 2, 0, 6) };
        footRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        footRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        footRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        footRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        footRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });

        footerInfo = new WpfControls.TextBlock { FontSize = 10.5, Foreground = WpfHelpers.TextSecondaryBrush, VerticalAlignment = Wpf.VerticalAlignment.Center, TextTrimming = Wpf.TextTrimming.CharacterEllipsis };
        reset30dBtn = WpfHelpers.MakeModernButton("Reset 30d", () => _appState.ResetMonthlyUsage(), cornerRadius: 6, padding: new Wpf.Thickness(7, 2.5, 7, 2.5), fontSize: 10);
        reset30dBtn.Margin = new Wpf.Thickness(4, 0, 0, 0);
        clearLogBtn = WpfHelpers.MakeModernButton("Clear Log", () =>
        {
            _logBoxText.Text = string.Empty;
            _appState.ClearLog();
        }, cornerRadius: 6, padding: new Wpf.Thickness(7, 2.5, 7, 2.5), fontSize: 10);
        clearLogBtn.Margin = new Wpf.Thickness(4, 0, 0, 0);
        WpfControls.Button? setupBtn = null;
        if (_onRerunSetup is not null)
        {
            setupBtn = WpfHelpers.MakeModernButton("Setup", _onRerunSetup, cornerRadius: 6, padding: new Wpf.Thickness(7, 2.5, 7, 2.5), fontSize: 10, toolTip: "Re-run the setup & voice pack window");
            setupBtn.Margin = new Wpf.Thickness(4, 0, 0, 0);
            WpfControls.Grid.SetColumn(setupBtn, 3);
        }
        var refreshBtn = WpfHelpers.MakeModernButton("Refresh", () =>
        {
            _onRefreshPermissions();
            RefreshMicStatus();
        }, cornerRadius: 6, padding: new Wpf.Thickness(7, 2.5, 7, 2.5), fontSize: 10);
        refreshBtn.Margin = new Wpf.Thickness(4, 0, 0, 0);

        WpfControls.Grid.SetColumn(footerInfo, 0);
        WpfControls.Grid.SetColumn(reset30dBtn, 1);
        WpfControls.Grid.SetColumn(clearLogBtn, 2);
        WpfControls.Grid.SetColumn(refreshBtn, 4);
        footRow.Children.Add(footerInfo);
        footRow.Children.Add(reset30dBtn);
        footRow.Children.Add(clearLogBtn);
        if (setupBtn is not null) footRow.Children.Add(setupBtn);
        footRow.Children.Add(refreshBtn);
        body.Children.Add(footRow);

        // Recent log box (last 8 lines)
        logText = new WpfControls.TextBlock
        {
            FontFamily = WpfHelpers.MonoFont,
            FontSize = 10,
            Foreground = WpfHelpers.TextSecondaryBrush,
            TextWrapping = Wpf.TextWrapping.Wrap
        };
        logBorder = WpfHelpers.MakeRoundedBorder(
            child: logText,
            cornerRadius: 8,
            background: WpfHelpers.HexBrush("#4D000000"),
            borderBrush: WpfHelpers.HexBrush("#14FFFFFF"),
            borderThickness: 0.75,
            padding: new Wpf.Thickness(8, 6, 8, 6));
        logBorder.Visibility = Wpf.Visibility.Collapsed;
        body.Children.Add(logBorder);

        var expander = MakeDarkExpander("Advanced & Activity Log", body);
        return WpfHelpers.MakeRoundedBorder(
            child: expander,
            cornerRadius: 12,
            background: WpfHelpers.SurfaceCardBrush,
            borderBrush: WpfHelpers.HexBrush("#16FFFFFF"),
            borderThickness: 0.75,
            padding: new Wpf.Thickness(12, 9, 12, 9));
    }

    // MARK: - Actions

    private void TriggerOfflineDemo()
    {
        HideWindow();
        if (_onTryDemo is not null)
        {
            _onTryDemo();
        }
        else
        {
            _appState.StartOfflineDemo(WpfHelpers.GetPrimaryScreenInfo().PhysicalBounds);
        }
    }

    private static bool ReadLaunchAtLogin()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(StartupRunKeyPath, writable: false);
            return key?.GetValue(StartupRunValueName) is string s && !string.IsNullOrWhiteSpace(s);
        }
        catch
        {
            return false;
        }
    }

    private void ApplyLaunchAtLogin(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(StartupRunKeyPath, writable: true)
                            ?? (enable ? Registry.CurrentUser.CreateSubKey(StartupRunKeyPath) : null);
            if (enable)
            {
                string? exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath))
                    throw new InvalidOperationException("could not determine executable path");
                if (key is null)
                    throw new InvalidOperationException("could not open Windows startup registry key");
                key.SetValue(StartupRunValueName, $"\"{exePath}\"", RegistryValueKind.String);
            }
            else
            {
                key?.DeleteValue(StartupRunValueName, throwOnMissingValue: false);
            }

            _launchAtLoginSubtitle.Text = "Start Benson automatically when you sign in to Windows";
            _launchAtLoginSubtitle.Foreground = WpfHelpers.TextMutedBrush;
        }
        catch (Exception ex)
        {
            _launchAtLoginSubtitle.Text = $"Could not update startup setting: {ex.Message}";
            _launchAtLoginSubtitle.Foreground = WpfHelpers.AccentAmberBrush;
            bool prev = _isSyncing;
            _isSyncing = true;
            try { _launchAtLoginToggle.IsChecked = ReadLaunchAtLogin(); }
            finally { _isSyncing = prev; }
        }
    }

    private void CommitWakeWord()
    {
        var v = (_wakeWordBox.Text ?? string.Empty).Trim();
        _appState.WakeWord = string.IsNullOrEmpty(v) ? "benson" : v;
        if (_wakeWordBox.Text != _appState.WakeWord)
            _wakeWordBox.Text = _appState.WakeWord;
    }

    private void CommitCdpPort()
    {
        if (int.TryParse(_cdpPortBox.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var port))
            _appState.CdpPort = Math.Clamp(port, 1024, 65535);
        _cdpPortBox.Text = _appState.CdpPort.ToString(CultureInfo.InvariantCulture);
    }

    private void RunManualCommand()
    {
        var cmd = (_manualCmdBox.Text ?? string.Empty).Trim();
        if (cmd.Length == 0) return;
        _manualCmdBox.Text = string.Empty;
        HideWindow();
        _onRunCommand(cmd);
    }

    private List<string> ParseBlockedAppList()
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in (_appState.ExcludedPrivacyApps ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var t = part.Trim();
            if (t.Length > 0 && seen.Add(t)) list.Add(t);
        }
        return list;
    }

    private void AddBlockedApp()
    {
        var name = (_addBlockedAppBox.Text ?? string.Empty).Trim();
        if (name.Length == 0) return;
        var list = ParseBlockedAppList();
        if (!list.Any(x => x.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            list.Add(name);
            _appState.ExcludedPrivacyApps = string.Join(", ", list);
            _vision.UpdateExcludedApps(_appState.ExcludedAppNameSet());
        }
        _addBlockedAppBox.Text = string.Empty;
    }

    private void RemoveBlockedApp(string name)
    {
        var list = ParseBlockedAppList();
        list.RemoveAll(x => x.Equals(name, StringComparison.OrdinalIgnoreCase));
        _appState.ExcludedPrivacyApps = string.Join(", ", list);
        _vision.UpdateExcludedApps(_appState.ExcludedAppNameSet());
    }

    private void RebuildBlockedAppsChips()
    {
        _blockedAppsWrap.Children.Clear();
        foreach (var app in ParseBlockedAppList())
        {
            var captured = app;
            var row = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Horizontal, VerticalAlignment = Wpf.VerticalAlignment.Center };
            row.Children.Add(new WpfControls.TextBlock
            {
                Text = captured,
                FontSize = 10.5,
                FontWeight = Wpf.FontWeights.Medium,
                Foreground = WpfHelpers.TextPrimaryBrush,
                VerticalAlignment = Wpf.VerticalAlignment.Center
            });
            var rmBtn = WpfHelpers.MakeModernButton(
                content: "\u00D7",
                onClick: () => RemoveBlockedApp(captured),
                cornerRadius: 6,
                padding: new Wpf.Thickness(4, 0, 2, 0),
                background: WpfHelpers.TransparentBrush,
                hoverBackground: WpfHelpers.HexBrush("#26FFFFFF"),
                foreground: WpfHelpers.TextSecondaryBrush,
                borderBrush: WpfHelpers.TransparentBrush,
                fontSize: 12);
            row.Children.Add(rmBtn);

            var chip = WpfHelpers.MakeRoundedBorder(
                child: row,
                cornerRadius: 9,
                background: WpfHelpers.HexBrush("#18FFFFFF"),
                padding: new Wpf.Thickness(7, 2, 4, 2));
            chip.Margin = new Wpf.Thickness(0, 0, 5, 5);
            _blockedAppsWrap.Children.Add(chip);
        }
    }

    private void OpenMicrophonePrivacySettings()
    {
        if (_tools is WindowsSystemToolsEngine winTools)
        {
            try { winTools.OpenWindowsMicrophonePrivacySettings(); } catch { }
            return;
        }

        try
        {
            using var _ = Process.Start(new ProcessStartInfo("ms-settings:privacy-microphone") { UseShellExecute = true });
        }
        catch
        {
        }
    }

    private async void DetectOllamaModels()
    {
        if (_isDetectingOllama || _disposed) return;
        _isDetectingOllama = true;
        _detectOllamaBtn.IsEnabled = false;
        _detectOllamaBtn.Content = "Detecting\u2026";
        _ollamaModelsWrap.Children.Clear();
        _ollamaModelsWrap.Visibility = Wpf.Visibility.Collapsed;
        _ollamaStatusText.Visibility = Wpf.Visibility.Collapsed;

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            using var resp = await OllamaHttp.GetAsync(OllamaTagsUrl, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (_disposed) return;
            if (!resp.IsSuccessStatusCode)
            {
                SetOllamaStatus("Ollama not reachable at 127.0.0.1:11434");
                return;
            }
            if (resp.Content.Headers.ContentLength is > MaxOllamaResponseBytes)
            {
                SetOllamaStatus("Ollama response exceeded 1 MB limit");
                return;
            }
            var json = await ReadResponseStringCappedAsync(resp.Content, MaxOllamaResponseBytes, cts.Token);
            if (_disposed) return;
            if (json is null)
            {
                SetOllamaStatus("Ollama response exceeded 1 MB limit");
                return;
            }
            var names = new List<string>();
            using (var doc = JsonDocument.Parse(json))
            {
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("models", out var arr) &&
                    arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in arr.EnumerateArray())
                    {
                        if (el.ValueKind == JsonValueKind.Object &&
                            el.TryGetProperty("name", out var n) &&
                            n.ValueKind == JsonValueKind.String &&
                            n.GetString() is { Length: > 0 } name)
                            names.Add(name);
                    }
                }
            }

            if (names.Count == 0)
            {
                SetOllamaStatus("Ollama running, but no models pulled yet");
                return;
            }

            _appState.CustomBaseUrl = OllamaBaseUrl;
            if (string.IsNullOrWhiteSpace(_appState.CustomModelId))
                _appState.CustomModelId = names[0];

            foreach (var model in names)
            {
                var captured = model;
                var chip = WpfHelpers.MakeModernButton(captured, () =>
                {
                    _appState.CustomBaseUrl = OllamaBaseUrl;
                    _appState.CustomModelId = captured;
                    SetOllamaStatus($"Selected Ollama model: {captured}");
                }, cornerRadius: 6, padding: new Wpf.Thickness(7, 2, 7, 2), fontSize: 10);
                chip.Margin = new Wpf.Thickness(0, 0, 4, 4);
                _ollamaModelsWrap.Children.Add(chip);
            }
            _ollamaModelsWrap.Visibility = Wpf.Visibility.Visible;
            SetOllamaStatus($"Found {names.Count} Ollama model(s)");
        }
        catch
        {
            if (!_disposed)
                SetOllamaStatus("Ollama not running on 127.0.0.1:11434");
        }
        finally
        {
            if (!_disposed)
            {
                _isDetectingOllama = false;
                _detectOllamaBtn.IsEnabled = true;
                _detectOllamaBtn.Content = "Detect Ollama";
            }
        }
    }

    private static async Task<string?> ReadResponseStringCappedAsync(HttpContent content, int maxBytes, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var ms = new MemoryStream();
        byte[] buffer = new byte[16_384];
        int total = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > maxBytes) return null;
            ms.Write(buffer, 0, read);
        }
        return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
    }

    private void SetOllamaStatus(string text)
    {
        _ollamaStatusText.Text = text;
        _ollamaStatusText.Visibility = string.IsNullOrEmpty(text) ? Wpf.Visibility.Collapsed : Wpf.Visibility.Visible;
    }

    private void ShowKeyStatus(string message, bool isError = false, WpfMedia.Brush? foreground = null)
    {
        _keyStatusNote.Text = message;
        _keyStatusNote.Foreground = foreground ?? (isError ? WpfHelpers.AccentRedBrush : WpfHelpers.AccentGreenBrush);
        _keyStatusNote.Visibility = Wpf.Visibility.Visible;
    }

    private void CancelKeyValidation(bool clearStatus = false)
    {
        _keyValidationGen++;
        try { _keyValidationCts?.Cancel(); } catch { }
        try { _keyValidationCts?.Dispose(); } catch { }
        _keyValidationCts = null;
        if (clearStatus)
        {
            _keyStatusNote.Text = string.Empty;
            _keyStatusNote.Visibility = Wpf.Visibility.Collapsed;
        }
    }

    private void ValidateSavedKeyAsync(SecretAccount account, string rawKey, string friendlyName)
    {
        ApiKeyValidationTarget? target = account switch
        {
            SecretAccount.Anthropic => ApiKeyValidationTarget.Anthropic,
            SecretAccount.OpenAI => ApiKeyValidationTarget.OpenAI,
            SecretAccount.OpenRouter => ApiKeyValidationTarget.OpenRouter,
            SecretAccount.Custom => ApiKeyValidationTarget.Custom(_appState.CustomBaseUrl),
            _ => null
        };

        if (target is null)
        {
            ShowKeyStatus($"{friendlyName} key saved.");
            return;
        }

        CancelKeyValidation(clearStatus: false);
        int gen = _keyValidationGen;
        var cts = new CancellationTokenSource();
        _keyValidationCts = cts;
        var ct = cts.Token;

        ShowKeyStatus($"{friendlyName} key saved. Checking...", foreground: WpfHelpers.TextSecondaryBrush);

        _ = Task.Run(async () =>
        {
            ApiKeyCheckResult result;
            try
            {
                result = await ApiKeyValidator.ValidateAsync(target, rawKey, ct: ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch
            {
                result = ApiKeyCheckResult.Inconclusive("network error");
            }

            RunOnUi(() =>
            {
                if (_disposed || gen != _keyValidationGen) return;
                var brush = result.IsProblem
                    ? WpfHelpers.AccentAmberBrush
                    : result.Status == ApiKeyCheckStatus.Valid
                        ? WpfHelpers.AccentGreenBrush
                        : WpfHelpers.TextSecondaryBrush;
                ShowKeyStatus(result.Note, isError: result.IsProblem, foreground: brush);
            });
        });
    }

    private void RefreshMicDeviceDropdown()
    {
        if (_disposed) return;
        bool prevSync = _isSyncing;
        _isSyncing = true;
        try
        {
            string selectedId = _appState.SelectedAudioInputDeviceId ?? string.Empty;
            _micDeviceCombo.Items.Clear();
            _micDeviceCombo.Items.Add(new WpfControls.ComboBoxItem
            {
                Content = "System Default",
                Tag = string.Empty
            });

            IReadOnlyList<AudioInputDeviceInfo> devices = [];
            try
            {
                if (_audioInputDevices is not null)
                    devices = _audioInputDevices.GetInputDevices();
            }
            catch
            {
                devices = [];
            }

            bool foundSelected = string.IsNullOrEmpty(selectedId);
            foreach (var dev in devices)
            {
                string suffix = dev.IsBluetooth
                    ? " [Bluetooth]"
                    : dev.IsBuiltIn
                        ? " [Built-in]"
                        : string.Empty;
                if (dev.IsDefault)
                    suffix += " (Default)";
                _micDeviceCombo.Items.Add(new WpfControls.ComboBoxItem
                {
                    Content = $"{dev.Name}{suffix}",
                    Tag = dev.Id
                });
                if (!foundSelected && string.Equals(dev.Id, selectedId, StringComparison.OrdinalIgnoreCase))
                    foundSelected = true;
            }

            if (!foundSelected)
            {
                _micDeviceCombo.Items.Add(new WpfControls.ComboBoxItem
                {
                    Content = "Saved device (disconnected)",
                    Tag = selectedId
                });
            }

            SelectComboByTag(_micDeviceCombo, selectedId);
        }
        finally
        {
            _isSyncing = prevSync;
        }
    }

    private void SyncMicFailureBanner()
    {
        string? detail = null;
        try { detail = _getMicFailureDetail?.Invoke(); } catch { }
        if (!string.IsNullOrWhiteSpace(detail))
        {
            _micFailureText.Text = detail.Trim();
            _micFailureBanner.Visibility = Wpf.Visibility.Visible;
        }
        else
        {
            _micFailureBanner.Visibility = Wpf.Visibility.Collapsed;
        }
    }

    private void CopyDiagnosticsReport()
    {
        var provider = _appState.ProviderChoice == LLMProviderChoice.Auto
            ? LLMProviderChoice.Anthropic
            : _appState.ProviderChoice;
        string readiness = DiagnosticsReport.ProviderReadinessSummary(
            provider,
            _appState.HasAnthropicKey,
            _appState.HasOpenAIKey,
            _appState.HasOpenRouterKey,
            _appState.HasCustomKey,
            _appState.OpenRouterModelId,
            _appState.CustomBaseUrl,
            _appState.CustomModelId,
            _appState.AnthropicFastModel,
            _appState.OpenAIFastModel);

        var perms = _appState.Permissions;
        var build = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.5.8";
        var activeModel = provider switch
        {
            LLMProviderChoice.OpenAI => _appState.OpenAIFastModel,
            LLMProviderChoice.OpenRouter => _appState.OpenRouterModelId,
            LLMProviderChoice.Custom => string.IsNullOrWhiteSpace(_appState.CustomModelId) ? "(unset)" : _appState.CustomModelId,
            _ => _appState.AnthropicFastModel
        };

        var settingsRows = new List<(string Key, string Value)>
        {
            ("provider", $"{provider} ({readiness})"),
            ("effort", _appState.ReasoningEffort.ToString()),
            ("stt_mode", _appState.SttMode.ToString()),
            ("parakeet_choice", _appState.ParakeetModelChoice.ToString()),
            ("voice_reply", _appState.VoiceReplyChoice.ToString()),
            ("listening_enabled", _appState.ListeningEnabled ? "on" : "off"),
            ("paused_for_lock", _appState.IsListeningPausedForLock ? "yes" : "no"),
            ("pause_when_locked", _appState.PauseListeningWhenLocked ? "on" : "off"),
            ("mic_selection", string.IsNullOrWhiteSpace(_appState.SelectedAudioInputDeviceId) ? "system_default" : "custom_device"),
            ("prefer_builtin_mic", _appState.PreferBuiltInMicOverBluetooth ? "on" : "off"),
            ("background_mode", _appState.BackgroundModeEnabled ? "on" : "off"),
            ("privacy_shield", _appState.EnablePrivacyShield ? "on" : "off"),
            ("high_res_screenshots", _appState.HighResScreenshots ? "on" : "off"),
            ("openai_terra_vision", _appState.UseOpenAITerraForVision ? "on" : "off"),
            ("anthropic_web_search", _appState.EnableAnthropicWebSearch ? "on" : "off"),
            ("allow_shell_commands", _appState.AllowShellCommands ? "on" : "off"),
            ("confirm_sends", _appState.ConfirmSends ? "on" : "off"),
            ("guard_unrequested_links", _appState.GuardUnrequestedLinks ? "on" : "off"),
            ("status_pill_placement", _appState.StatusPillPlacement),
            ("developer_controls", _appState.ShowDeveloperControls ? "on" : "off")
        };

        var modelRows = new List<(string Key, string Value)>
        {
            ("active_model", activeModel),
            ("openrouter_messages_api", provider == LLMProviderChoice.OpenRouter
                ? (OpenRouterCatalog.UsesAnthropicMessagesApi(_appState.OpenRouterModelId) ? "yes" : "no")
                : "n/a"),
            ("earlybird", _appState.IsEarlybirdAvailable ? (_appState.IsEarlybirdLoadedInRam ? "loaded" : "available") : "missing"),
            ("parakeet", _appState.IsParakeetInstalled ? (_appState.IsParakeetLoadedInRam ? "loaded" : "installed") : "not_installed"),
            ("silero_vad", _appState.IsSileroVadInstalled ? (_appState.IsSileroVadLoaded ? "loaded" : "installed") : "not_installed")
        };

        var permRows = new List<(string Key, string Value)>
        {
            ("microphone", perms.Microphone ? "granted" : "missing"),
            ("speech", perms.SpeechRecognition ? "ready" : "missing"),
            ("accessibility", perms.Accessibility ? "ready" : "missing"),
            ("screen_capture", perms.ScreenRecording ? "ready" : "missing")
        };

        string? lastError = _appState.LastErrorMessage;
        string? micFail = null;
        try { micFail = _getMicFailureDetail?.Invoke(); } catch { }
        if (string.IsNullOrWhiteSpace(lastError) && !string.IsNullOrWhiteSpace(micFail))
            lastError = micFail;

        var snapshot = new DiagnosticsSnapshot(
            AppVersion: _versionString,
            Build: build,
            OsVersion: Environment.OSVersion.VersionString,
            Settings: settingsRows,
            Models: modelRows,
            Permissions: permRows,
            Timings: StageTimingRecorder.Shared.Recent(),
            LastError: lastError,
            RecentLog: _appState.GetRecentLog());

        string rendered = DiagnosticsReport.Render(snapshot);
        try { Wpf.Clipboard.SetText(rendered); }
        catch { _tools.SetClipboard(rendered); }
    }

    private static void OpenExternalUrl(string url)
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
        }
    }

    // MARK: - Small Widget Builders

    private sealed record KeyRowControls(
        WpfControls.Grid Row,
        WpfControls.PasswordBox Box,
        WpfControls.TextBlock Placeholder,
        WpfControls.Button SaveBtn,
        WpfControls.Button ClearBtn);

    private KeyRowControls BuildKeyRow(string label, SecretAccount account, string friendlyName)
    {
        var grid = new WpfControls.Grid { Margin = new Wpf.Thickness(0, 1, 0, 1) };
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(78) });
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });

        var lbl = new WpfControls.TextBlock
        {
            Text = label,
            FontSize = 11.5,
            VerticalAlignment = Wpf.VerticalAlignment.Center
        };
        var (pbCont, pb, ph) = WpfHelpers.MakeDarkPasswordBox("Enter key\u2026", fontSize: 11.5);

        void DoSave()
        {
            var raw = (pb.Password ?? string.Empty).Trim();
            if (raw.Length == 0) return;
            if (_secrets.Save(raw, account))
            {
                pb.Clear();
                _appState.RefreshSecretStatus();
                ValidateSavedKeyAsync(account, raw, friendlyName);
            }
            else
            {
                ClearAllPasswordBoxes();
                _appState.RefreshSecretStatus();
                string detail = _secrets is WindowsCredentialStore winStore && winStore.LastWin32Error != 0
                    ? $" (Win32 error {winStore.LastWin32Error})"
                    : string.Empty;
                ShowKeyStatus($"Failed to save {friendlyName} key to Windows Credential Manager{detail}.", isError: true);
            }
        }

        void DoClear()
        {
            CancelKeyValidation(clearStatus: false);
            bool ok = _secrets.Delete(account);
            pb.Clear();
            _appState.RefreshSecretStatus();
            string detail = !ok && _secrets is WindowsCredentialStore winStore && winStore.LastWin32Error != 0
                ? $" (Win32 error {winStore.LastWin32Error})"
                : string.Empty;
            ShowKeyStatus(
                ok ? $"{friendlyName} key removed." : $"Failed to remove {friendlyName} key from Windows Credential Manager{detail}.",
                isError: !ok);
        }

        var saveBtn = WpfHelpers.MakeModernButton("Save", DoSave, cornerRadius: 6, padding: new Wpf.Thickness(8, 3.5, 8, 3.5), fontSize: 11, isPrimary: true);
        saveBtn.Margin = new Wpf.Thickness(5, 0, 0, 0);
        saveBtn.IsEnabled = false;

        var clearBtn = WpfHelpers.MakeModernButton("Clear", DoClear, cornerRadius: 6, padding: new Wpf.Thickness(8, 3.5, 8, 3.5), fontSize: 11, isDestructive: true);
        clearBtn.Margin = new Wpf.Thickness(4, 0, 0, 0);

        pb.PasswordChanged += (_, _) => saveBtn.IsEnabled = !string.IsNullOrWhiteSpace(pb.Password);
        pb.KeyDown += (_, e) => { if (e.Key == WpfInput.Key.Enter) { DoSave(); e.Handled = true; } };

        WpfControls.Grid.SetColumn(lbl, 0);
        WpfControls.Grid.SetColumn(pbCont, 1);
        WpfControls.Grid.SetColumn(saveBtn, 2);
        WpfControls.Grid.SetColumn(clearBtn, 3);
        grid.Children.Add(lbl);
        grid.Children.Add(pbCont);
        grid.Children.Add(saveBtn);
        grid.Children.Add(clearBtn);

        return new KeyRowControls(grid, pb, ph, saveBtn, clearBtn);
    }

    private static void UpdateKeyRow(KeyRowControls row, bool isSaved, string unsavedPlaceholder)
    {
        row.Placeholder.Text = isSaved ? "Saved \u2022\u2022\u2022\u2022\u2022\u2022\u2022\u2022" : unsavedPlaceholder;
        row.Placeholder.Foreground = isSaved ? WpfHelpers.AccentGreenBrush : WpfHelpers.TextMutedBrush;
        row.ClearBtn.Visibility = isSaved ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
    }

    private sealed record PermPillControls(WpfControls.Button Button, WpfShapes.Ellipse Dot);

    private static PermPillControls BuildPermPill(string title, Action onClick)
    {
        var row = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Horizontal, VerticalAlignment = Wpf.VerticalAlignment.Center };
        var dot = new WpfShapes.Ellipse
        {
            Width = 7,
            Height = 7,
            Fill = WpfHelpers.AccentGreenBrush,
            Margin = new Wpf.Thickness(0, 0, 5, 0),
            VerticalAlignment = Wpf.VerticalAlignment.Center
        };
        row.Children.Add(dot);
        row.Children.Add(new WpfControls.TextBlock
        {
            Text = title,
            FontSize = 11,
            FontWeight = Wpf.FontWeights.Medium,
            Foreground = WpfHelpers.TextPrimaryBrush
        });
        var btn = WpfHelpers.MakeModernButton(row, onClick, cornerRadius: 11, padding: new Wpf.Thickness(9, 4, 9, 4), background: WpfHelpers.HexBrush("#16FFFFFF"), hoverBackground: WpfHelpers.HexBrush("#26FFFFFF"));
        btn.Margin = new Wpf.Thickness(0, 0, 6, 5);
        return new PermPillControls(btn, dot);
    }

    private static void UpdatePermPill(PermPillControls pill, bool ok, string tip)
    {
        pill.Dot.Fill = ok ? WpfHelpers.AccentGreenBrush : WpfHelpers.AccentAmberBrush;
        pill.Button.ToolTip = tip;
    }

    private static WpfControls.Border MakeSegmentedContainer()
    {
        return new WpfControls.Border
        {
            CornerRadius = new Wpf.CornerRadius(8),
            Background = WpfHelpers.HexBrush("#FF191C23"),
            BorderBrush = WpfHelpers.HexBrush("#18FFFFFF"),
            BorderThickness = new Wpf.Thickness(0.75),
            Padding = new Wpf.Thickness(2),
            Child = new WpfControls.Grid()
        };
    }

    private static WpfControls.Button MakeSegmentButton(string text, Action onClick, double fontSize = 11.2)
    {
        return WpfHelpers.MakeModernButton(
            content: text,
            onClick: onClick,
            cornerRadius: 6,
            padding: new Wpf.Thickness(4, 3.5, 4, 3.5),
            background: WpfHelpers.TransparentBrush,
            hoverBackground: WpfHelpers.HexBrush("#18FFFFFF"),
            pressedBackground: WpfHelpers.HexBrush("#28FFFFFF"),
            foreground: WpfHelpers.TextSecondaryBrush,
            borderBrush: WpfHelpers.TransparentBrush,
            borderThickness: 0,
            fontSize: fontSize,
            fontWeight: Wpf.FontWeights.Medium);
    }

    private static void ApplySegmentStyle(WpfControls.Button btn, bool selected)
    {
        btn.Background = selected ? WpfHelpers.AccentBlueBrush : WpfHelpers.TransparentBrush;
        btn.Foreground = selected ? WpfHelpers.WhiteBrush : WpfHelpers.TextSecondaryBrush;
        btn.FontWeight = selected ? Wpf.FontWeights.SemiBold : Wpf.FontWeights.Medium;
    }

    private WpfControls.Button MakePresetChip(string title, string url, string model)
    {
        var btn = WpfHelpers.MakeModernButton(title, () =>
        {
            _appState.ProviderChoice = LLMProviderChoice.Custom;
            _appState.CustomBaseUrl = url;
            _appState.CustomModelId = model;
            SetOllamaStatus(string.Empty);
        }, cornerRadius: 6, padding: new Wpf.Thickness(8, 2.5, 8, 2.5), fontSize: 10.5);
        btn.Margin = new Wpf.Thickness(0, 0, 4, 4);
        return btn;
    }

    private static void ApplyPresetStyle(WpfControls.Button btn, bool selected)
    {
        btn.Background = selected ? WpfHelpers.AccentBlueTintBrush : WpfHelpers.HexBrush("#1CFFFFFF");
        btn.Foreground = selected ? WpfHelpers.HexBrush("#FF80CCFF") : WpfHelpers.TextPrimaryBrush;
    }

    private static (WpfControls.Grid Row, WpfControls.CheckBox Toggle, WpfControls.TextBlock? Subtitle) MakeToggleRow(
        string title,
        string? subtitle,
        bool initial,
        Action<bool> onChanged)
    {
        var grid = new WpfControls.Grid();
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });

        WpfControls.TextBlock? subTb = null;
        if (!string.IsNullOrEmpty(subtitle))
        {
            var stack = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical, VerticalAlignment = Wpf.VerticalAlignment.Center, Margin = new Wpf.Thickness(0, 0, 10, 0) };
            stack.Children.Add(new WpfControls.TextBlock { Text = title, FontSize = 11.8, TextWrapping = Wpf.TextWrapping.Wrap });
            subTb = new WpfControls.TextBlock { Text = subtitle, FontSize = 10, Foreground = WpfHelpers.TextMutedBrush, TextWrapping = Wpf.TextWrapping.Wrap, Margin = new Wpf.Thickness(0, 1, 0, 0) };
            stack.Children.Add(subTb);
            WpfControls.Grid.SetColumn(stack, 0);
            grid.Children.Add(stack);
        }
        else
        {
            var tb = new WpfControls.TextBlock { Text = title, FontSize = 11.8, VerticalAlignment = Wpf.VerticalAlignment.Center, TextWrapping = Wpf.TextWrapping.Wrap, Margin = new Wpf.Thickness(0, 0, 10, 0) };
            WpfControls.Grid.SetColumn(tb, 0);
            grid.Children.Add(tb);
        }

        var toggle = WpfHelpers.MakeDarkToggle(initial, onChanged);
        WpfControls.Grid.SetColumn(toggle, 1);
        grid.Children.Add(toggle);
        return (grid, toggle, subTb);
    }

    private static (WpfControls.Grid Row, WpfControls.TextBox Box) MakeLabeledTextField(
        string label,
        string placeholder,
        string initial,
        Action<string> onCommit)
    {
        var grid = new WpfControls.Grid();
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(78) });
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        grid.Children.Add(new WpfControls.TextBlock { Text = label, FontSize = 11.5, VerticalAlignment = Wpf.VerticalAlignment.Center });
        var (cont, tb, _) = WpfHelpers.MakeDarkTextBox(placeholder, initial, fontSize: 11.5);
        tb.LostKeyboardFocus += (_, _) => onCommit((tb.Text ?? string.Empty).Trim());
        tb.KeyDown += (_, e) => { if (e.Key == WpfInput.Key.Enter) { onCommit((tb.Text ?? string.Empty).Trim()); e.Handled = true; } };
        WpfControls.Grid.SetColumn(cont, 1);
        grid.Children.Add(cont);
        return (grid, tb);
    }

    private static (WpfControls.Grid Row, WpfControls.ComboBox Combo) MakeLabeledCombo(
        string label,
        IEnumerable<(object Value, string Display)> items,
        Action<object> onSelected)
    {
        var grid = new WpfControls.Grid();
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(88) });
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        grid.Children.Add(new WpfControls.TextBlock { Text = label, FontSize = 11.5, VerticalAlignment = Wpf.VerticalAlignment.Center });
        var combo = WpfHelpers.MakeDarkComboBox();
        foreach (var (val, display) in items)
            combo.Items.Add(new WpfControls.ComboBoxItem { Content = display, Tag = val });
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is WpfControls.ComboBoxItem { Tag: { } tag })
                onSelected(tag);
        };
        WpfControls.Grid.SetColumn(combo, 1);
        grid.Children.Add(combo);
        return (grid, combo);
    }

    private static void SelectComboByTag(WpfControls.ComboBox combo, object value)
    {
        for (int i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is WpfControls.ComboBoxItem item && Equals(item.Tag, value))
            {
                if (combo.SelectedIndex != i) combo.SelectedIndex = i;
                return;
            }
        }
    }

    private static WpfControls.Expander MakeDarkExpander(string headerText, Wpf.UIElement content)
    {
        var chevron = new WpfControls.TextBlock
        {
            Text = "\u25B8",
            FontSize = 11,
            Foreground = WpfHelpers.TextSecondaryBrush,
            Margin = new Wpf.Thickness(0, 0, 6, 0),
            VerticalAlignment = Wpf.VerticalAlignment.Center
        };
        var title = new WpfControls.TextBlock
        {
            Text = headerText,
            FontSize = 12,
            FontWeight = Wpf.FontWeights.SemiBold,
            Foreground = WpfHelpers.TextSecondaryBrush,
            VerticalAlignment = Wpf.VerticalAlignment.Center
        };
        var headerRow = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Horizontal };
        headerRow.Children.Add(chevron);
        headerRow.Children.Add(title);

        var toggleTemplate = new WpfControls.ControlTemplate(typeof(WpfPrimitives.ToggleButton));
        var cp = new Wpf.FrameworkElementFactory(typeof(WpfControls.ContentPresenter));
        cp.SetValue(Wpf.FrameworkElement.HorizontalAlignmentProperty, Wpf.HorizontalAlignment.Left);
        cp.SetValue(Wpf.FrameworkElement.VerticalAlignmentProperty, Wpf.VerticalAlignment.Center);
        var headerWrap = new Wpf.FrameworkElementFactory(typeof(WpfControls.Border));
        headerWrap.SetValue(WpfControls.Border.BackgroundProperty, WpfHelpers.TransparentBrush);
        headerWrap.SetValue(WpfControls.Border.PaddingProperty, new Wpf.Thickness(0, 2, 0, 2));
        headerWrap.AppendChild(cp);
        toggleTemplate.VisualTree = headerWrap;

        var expTemplate = new WpfControls.ControlTemplate(typeof(WpfControls.Expander));
        var stack = new Wpf.FrameworkElementFactory(typeof(WpfControls.StackPanel));
        var headerToggle = new Wpf.FrameworkElementFactory(typeof(WpfPrimitives.ToggleButton));
        headerToggle.SetValue(WpfControls.Control.TemplateProperty, toggleTemplate);
        headerToggle.SetValue(Wpf.FrameworkElement.CursorProperty, WpfInput.Cursors.Hand);
        headerToggle.SetValue(Wpf.UIElement.FocusableProperty, false);
        headerToggle.SetValue(WpfControls.ContentControl.ContentProperty, new Wpf.TemplateBindingExtension(WpfControls.HeaderedContentControl.HeaderProperty));
        headerToggle.SetBinding(WpfPrimitives.ToggleButton.IsCheckedProperty, new WpfData.Binding("IsExpanded")
        {
            Mode = WpfData.BindingMode.TwoWay,
            RelativeSource = WpfData.RelativeSource.TemplatedParent
        });
        var bodySite = new Wpf.FrameworkElementFactory(typeof(WpfControls.ContentPresenter)) { Name = "ExpandSite" };
        bodySite.SetValue(Wpf.UIElement.VisibilityProperty, Wpf.Visibility.Collapsed);
        stack.AppendChild(headerToggle);
        stack.AppendChild(bodySite);
        expTemplate.VisualTree = stack;

        var expandedTrigger = new Wpf.Trigger { Property = WpfControls.Expander.IsExpandedProperty, Value = true };
        expandedTrigger.Setters.Add(new Wpf.Setter(Wpf.UIElement.VisibilityProperty, Wpf.Visibility.Visible, "ExpandSite"));
        expTemplate.Triggers.Add(expandedTrigger);

        var exp = new WpfControls.Expander
        {
            Header = headerRow,
            Content = content,
            Template = expTemplate,
            // WPF gives an Expander its own black text, and the rows inside inherit it.
            Foreground = WpfHelpers.TextPrimaryBrush,
            IsExpanded = false
        };
        exp.Expanded += (_, _) => chevron.Text = exp.IsExpanded ? "\u25BE" : "\u25B8";
        exp.Collapsed += (_, _) => chevron.Text = exp.IsExpanded ? "\u25BE" : "\u25B8";
        return exp;
    }

    private static WpfControls.Border MakeAdvSubGroup(string title, WpfControls.StackPanel content)
    {
        content.Margin = new Wpf.Thickness(0, 7, 0, 1);
        var exp = MakeDarkExpander(title, content);
        var border = WpfHelpers.MakeRoundedBorder(
            child: exp,
            cornerRadius: 9,
            background: WpfHelpers.HexBrush("#0AFFFFFF"),
            borderBrush: WpfHelpers.HexBrush("#12FFFFFF"),
            borderThickness: 0.75,
            padding: new Wpf.Thickness(9, 6, 9, 6));
        border.Margin = new Wpf.Thickness(0, 0, 0, 6);
        return border;
    }

    private static (WpfControls.Border Banner, WpfControls.TextBlock Label) BuildUpdateBanner()
    {
        var grid = new WpfControls.Grid();
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });

        var icon = new WpfControls.TextBlock
        {
            Text = "\u2B07",
            FontSize = 11.5,
            FontWeight = Wpf.FontWeights.Bold,
            Foreground = WpfHelpers.AccentBlueBrush,
            VerticalAlignment = Wpf.VerticalAlignment.Center,
            Margin = new Wpf.Thickness(0, 0, 7, 0)
        };
        var label = new WpfControls.TextBlock
        {
            Text = "Update available",
            FontSize = 11.5,
            FontWeight = Wpf.FontWeights.Medium,
            Foreground = WpfHelpers.TextPrimaryBrush,
            VerticalAlignment = Wpf.VerticalAlignment.Center
        };
        var btn = WpfHelpers.MakeModernButton(
            "Download \u2197",
            () =>
            {
                try { Process.Start(new ProcessStartInfo(UpdateChecker.ReleasesPageUrl) { UseShellExecute = true }); }
                catch { }
            },
            cornerRadius: 6,
            padding: new Wpf.Thickness(8, 2.5, 8, 2.5),
            fontSize: 10.5,
            isPrimary: true,
            toolTip: "Opens the latest Benson release on GitHub, for you to download");
        btn.Margin = new Wpf.Thickness(8, 0, 0, 0);

        WpfControls.Grid.SetColumn(icon, 0);
        WpfControls.Grid.SetColumn(label, 1);
        WpfControls.Grid.SetColumn(btn, 2);
        grid.Children.Add(icon);
        grid.Children.Add(label);
        grid.Children.Add(btn);

        var border = WpfHelpers.MakeRoundedBorder(
            child: grid,
            cornerRadius: 10,
            background: WpfHelpers.HexBrush("#1E3A9BFF"),
            borderBrush: WpfHelpers.HexBrush("#403A9BFF"),
            borderThickness: 0.75,
            padding: new Wpf.Thickness(10, 6, 10, 6));
        return (border, label);
    }

    private void FlashLater(int ms, Action action)
    {
        var timer = new WpfThreading.DispatcherTimer(WpfThreading.DispatcherPriority.Normal, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(ms)
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!_disposed) action();
        };
        timer.Start();
    }

    private void RunOnUi(Action action)
    {
        if (_disposed || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        if (Dispatcher.CheckAccess()) action();
        else Dispatcher.BeginInvoke(action);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CancelKeyValidation();
        try { _openRouterPicker.Dispose(); } catch { }
        _appState.PropertyChanged -= OnAppStatePropertyChanged;
        _appState.DrawingsChanged -= OnDrawingsChanged;
        _appState.LogChanged -= OnLogChanged;
        _appState.PopoverMetrics.PropertyChanged -= OnPopoverMetricsChanged;
        _appState.PopoverMetrics.SetPopoverVisible(false, null);

        if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
        {
            void Cleanup()
            {
                try { ClearAllPasswordBoxes(); } catch { }
                try { Close(); } catch { }
            }
            if (Dispatcher.CheckAccess()) Cleanup();
            else Dispatcher.BeginInvoke(Cleanup);
        }
    }
}
