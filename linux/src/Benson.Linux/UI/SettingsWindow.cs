using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Benson.Core;
using Benson.Core.Abstractions;
using Benson.Core.Brain;
using Benson.Core.MCP;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.State;
using Benson.Core.Updates;

namespace Benson.Linux.UI;

/// <summary>Everything the settings window needs from the app, as callbacks so the window stays plain UI.</summary>
internal sealed record SettingsHost(
    AppState State,
    ISecretStore Secrets,
    JarvisMemoryStore Memory,
    IAudioInputDeviceProvider Devices,
    Func<string> PlatformSummary,
    Func<IReadOnlyList<(string Key, string Value)>> Capabilities,
    Func<string> DiagnosticsText,
    Action<string> CopyToClipboard,
    Action OpenCommandBar,
    Action<bool> SetListening,
    Action NewSession,
    Action DownloadParakeet,
    Action RemoveParakeet,
    Action RetryMicrophone,
    Func<string?> MicFailure,
    Func<bool> LaunchAtLogin,
    Func<bool, bool> SetLaunchAtLogin,
    bool UpdatesInstallWhenIdle,
    Func<Task<string>> InstallGnomeShortcuts,
    Func<string> RefusedShortcuts,
    Action PreviewVoice,
    Action Quit);

/// <summary>Benson's settings, grouped like the Windows app: Setup, Voice, Shortcuts, Privacy and Safety, About.</summary>
internal sealed class SettingsWindow : Window
{
    private readonly SettingsHost _host;
    private readonly AppState _state;
    private readonly TabControl _tabs = new();
    private TextBlock? _keyStatus;
    private TextBlock? _voicePackStatus;
    private TextBlock? _micStatus;
    private TextBlock? _shortcutStatus;
    private TextBlock? _updateLine;
    private bool _disposed;

    public SettingsWindow(SettingsHost host)
    {
        _host = host;
        _state = host.State;
        Title = "Benson Settings";
        Width = 640;
        Height = 720;
        MinWidth = 520;
        MinHeight = 480;
        Background = UiKit.PanelBg;
        RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
        Closing += (_, e) =>
        {
            if (_disposed) return;
            e.Cancel = true;
            Hide();
        };
        _state.PropertyChanged += OnUpdateStateChanged;
        Rebuild();
    }

    private void OnUpdateStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppState.UpdateStatus) or nameof(AppState.AvailableUpdateTag) or nameof(AppState.UpdatesAutomatically))
            Dispatcher.UIThread.Post(RefreshUpdateLine);
    }

    public void Rebuild()
    {
        int selected = Math.Max(0, _tabs.SelectedIndex);
        _tabs.Items.Clear();
        _tabs.Items.Add(Tab("Setup", BuildSetup()));
        _tabs.Items.Add(Tab("Voice", BuildVoice()));
        _tabs.Items.Add(Tab("Shortcuts", BuildShortcuts()));
        _tabs.Items.Add(Tab("Privacy", BuildPrivacy()));
        _tabs.Items.Add(Tab("About", BuildAbout()));
        _tabs.SelectedIndex = Math.Min(selected, _tabs.Items.Count - 1);
        // The tab control is created once and only its pages are rebuilt; re-parenting it would throw.
        Content ??= new DockPanel { Margin = new Thickness(12), Children = { _tabs } };
    }

    public void ShowTab(int index)
    {
        Dispatcher.UIThread.Post(() =>
        {
            Rebuild();
            _tabs.SelectedIndex = Math.Clamp(index, 0, _tabs.Items.Count - 1);
            if (!IsVisible) Show();
            Activate();
        });
    }

    public void ToggleWindow()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible) Hide();
            else ShowTab(_tabs.SelectedIndex);
        });
    }

    private static TabItem Tab(string header, Control content) => new()
    {
        Header = new TextBlock { Text = header, FontSize = 13 },
        Content = new ScrollViewer { Content = new StackPanel { Margin = new Thickness(0, 10, 6, 10), Children = { content } } }
    };

    // ---------------- Setup ----------------

    private Control BuildSetup()
    {
        var stack = new StackPanel();
        if (!_state.HasUsablePrimaryProvider)
        {
            stack.Children.Add(UiKit.Section("Welcome to Benson",
                UiKit.Text("Add a model provider key below. Benson uses your own key, so you pay the provider directly and nothing to Benson. Claude Haiku 5.5 from Anthropic is recommended.", 12, UiKit.Muted, wrap: true),
                UiKit.Text(_host.PlatformSummary(), 12, UiKit.Accent, wrap: true)));
        }

        var providers = new (LLMProviderChoice, string)[]
        {
            (LLMProviderChoice.Anthropic, "Anthropic (recommended)"),
            (LLMProviderChoice.OpenAI, "OpenAI"),
            (LLMProviderChoice.OpenRouter, "OpenRouter"),
            (LLMProviderChoice.Custom, "Custom / local (advanced)")
        };
        var providerCombo = UiKit.Combo(providers, _state.ProviderChoice == LLMProviderChoice.Auto ? LLMProviderChoice.Anthropic : _state.ProviderChoice, v =>
        {
            _state.ProviderChoice = v;
            Dispatcher.UIThread.Post(Rebuild);
        });

        var account = _state.ProviderChoice switch
        {
            LLMProviderChoice.OpenAI => SecretAccount.OpenAI,
            LLMProviderChoice.OpenRouter => SecretAccount.OpenRouter,
            LLMProviderChoice.Custom => SecretAccount.Custom,
            _ => SecretAccount.Anthropic
        };
        var keyBox = new TextBox { PasswordChar = '\u2022', Watermark = "Paste your API key", MinWidth = 280, FontSize = 12 };
        _keyStatus = UiKit.Text(_host.Secrets.Exists(account) ? "A key is saved in your keyring." : "No key saved yet.", 11.5, UiKit.Muted, wrap: true);
        var save = UiKit.Button("Save key", () => _ = SaveKeyAsync(account, keyBox), primary: true);
        var remove = UiKit.Button("Remove", () =>
        {
            _host.Secrets.Delete(account);
            _state.RefreshSecretStatus();
            _keyStatus!.Text = "Key removed.";
        }, destructive: true);
        var keyRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { keyBox, save, remove } };

        var model = _state.ProviderChoice switch
        {
            LLMProviderChoice.OpenAI => TextField(_state.OpenAIFastModel, v => { _state.OpenAIFastModel = v; _state.OpenAIVisionModel = v; }),
            LLMProviderChoice.OpenRouter => TextField(_state.OpenRouterModelId, v => _state.OpenRouterModelId = v),
            LLMProviderChoice.Custom => TextField(_state.CustomModelId, v => _state.CustomModelId = v),
            _ => TextField(_state.AnthropicFastModel, v => _state.AnthropicFastModel = v)
        };
        var providerSection = UiKit.Section("Model provider",
            UiKit.Row("Provider", providerCombo),
            keyRow,
            _keyStatus,
            UiKit.Row("Model", model, "The model ID the provider expects."));
        if (_state.ProviderChoice == LLMProviderChoice.Custom)
        {
            ((StackPanel)providerSection.Child!).Children.Add(UiKit.Row("Base URL", TextField(_state.CustomBaseUrl, v => _state.CustomBaseUrl = v),
                "An OpenAI-compatible endpoint, for example http://localhost:11434/v1 for Ollama."));
        }
        stack.Children.Add(providerSection);

        var effort = UiKit.Combo(Enum.GetValues<ReasoningEffortLevel>().Select(l => (l, l.DisplayName())), _state.ReasoningEffort, v => _state.ReasoningEffort = v);
        stack.Children.Add(UiKit.Section("Behaviour",
            UiKit.Row("Reasoning effort", effort, "Higher is slower and costs more."),
            UiKit.Row("Show the bar when idle", UiKit.Toggle(_state.AlwaysShowCommandBar, v => _state.AlwaysShowCommandBar = v), "The resting \"Ask Benson\" bar at the top of the screen."),
            UiKit.Row("Bar position", UiKit.Combo(new[] { ("topLeft", "Left"), ("topCenter", "Center"), ("topRight", "Right") }, _state.StatusPillPlacement, v => _state.StatusPillPlacement = v)),
            UiKit.Row("Launch at login", UiKit.Toggle(_host.LaunchAtLogin(), v => _host.SetLaunchAtLogin(v)), "Adds Benson to your desktop's autostart."),
            UiKit.Row("Check the screen after each task", UiKit.Combo(new[] { ("off", "Off"), ("local", "On this computer"), ("model", "Ask the model") }, _state.CompletionCheckMode, v => _state.CompletionCheckMode = v))));

        if (!_state.HasCompletedOnboarding)
        {
            if (_state.ShouldAskAboutUpdates)
            {
                Border question = null!;
                question = UiKit.Section(UpdateText.Question, UpdateQuestionWindow.Answers(yes =>
                {
                    _state.UpdateQuestionAsked = true;
                    _state.UpdatesAutomatically = yes;
                    question.IsVisible = false;
                }));
                question.Name = "UpdateQuestion";
                stack.Children.Add(question);
            }
            stack.Children.Add(UiKit.Button("Finish setup", () =>
            {
                // Setup without an answer is a no, and Benson does not ask again.
                if (_state.CanUpdateItself) _state.UpdateQuestionAsked = true;
                _state.HasCompletedOnboarding = true;
                Hide();
                _host.OpenCommandBar();
            }, primary: true));
        }
        return stack;
    }

    private static TextBox TextField(string value, Action<string> onCommit)
    {
        var box = new TextBox { Text = value, MinWidth = 260, FontSize = 12 };
        box.LostFocus += (_, _) =>
        {
            string v = (box.Text ?? string.Empty).Trim();
            if (v.Length > 0 && v != value) onCommit(v);
        };
        return box;
    }

    private async Task SaveKeyAsync(SecretAccount account, TextBox keyBox)
    {
        string key = (keyBox.Text ?? string.Empty).Trim();
        if (key.Length == 0) return;
        keyBox.Text = string.Empty;
        _keyStatus!.Text = "Saving to your keyring...";
        bool saved = await Task.Run(() => _host.Secrets.Save(key, account));
        if (!saved)
        {
            _keyStatus.Text = "Could not save the key. Benson stores keys only in the desktop keyring (GNOME Keyring or KWallet); install and unlock one, or start Benson with BENSON_API_KEY set.";
            return;
        }
        _state.RefreshSecretStatus();
        var target = account switch
        {
            SecretAccount.OpenAI => ApiKeyValidationTarget.OpenAI,
            SecretAccount.OpenRouter => ApiKeyValidationTarget.OpenRouter,
            SecretAccount.Custom => ApiKeyValidationTarget.Custom(_state.CustomBaseUrl),
            _ => ApiKeyValidationTarget.Anthropic
        };
        _keyStatus.Text = "Saved. Checking it with the provider...";
        try
        {
            var result = await ApiKeyValidator.ValidateAsync(target, key);
            _keyStatus.Text = result.Note;
        }
        catch
        {
            _keyStatus.Text = "Key saved.";
        }
    }

    // ---------------- Voice ----------------

    private Control BuildVoice()
    {
        var stack = new StackPanel();
        var wake = UiKit.Combo(new[] { ("benson", "Benson"), ("hey benson", "Hey Benson") }, _state.WakeWord.ToLowerInvariant() == "hey benson" ? "hey benson" : "benson", v => _state.WakeWord = v);
        stack.Children.Add(UiKit.Section("Listening",
            UiKit.Row("Listen for the wake word", UiKit.Toggle(_state.IsWakeListeningEnabled, v => _host.SetListening(v))),
            UiKit.Row("Wake phrase", wake, "\"Hey Benson\" wakes less often when people only mention the name."),
            UiKit.Row("Pause while locked or asleep", UiKit.Toggle(_state.PauseListeningWhenLocked, v => _state.PauseListeningWhenLocked = v)),
            UiKit.Row("Chimes", UiKit.Toggle(_state.EnableChimes, v => _state.EnableChimes = v))));

        var engines = new (STTProviderMode, string)[]
        {
            (STTProviderMode.Earlybird, "Earlybird (bundled, local)"),
            (STTProviderMode.Parakeet, "Parakeet voice pack (local, more accurate)"),
            (STTProviderMode.OpenAI, "OpenAI cloud refine"),
            (STTProviderMode.Groq, "Groq cloud refine")
        };
        var sttMode = _state.SttMode == STTProviderMode.WindowsLocal ? STTProviderMode.Earlybird : _state.SttMode;
        _voicePackStatus = UiKit.Text(VoicePackLine(), 11.5, UiKit.Muted, wrap: true);
        var packChoice = UiKit.Combo(Enum.GetValues<ParakeetModelChoice>().Select(c => (c, $"{c.DisplayName()} ({c.ApproxDownloadLabel()})")), _state.ParakeetModelChoice, v => _state.ParakeetModelChoice = v);
        stack.Children.Add(UiKit.Section("Speech recognition",
            UiKit.Row("Engine", UiKit.Combo(engines, sttMode, v => _state.SttMode = v), "Speech is recognized on this computer unless you pick a cloud refine."),
            UiKit.Row("Voice pack", packChoice),
            new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children = { UiKit.Button("Download voice pack", _host.DownloadParakeet, primary: true), UiKit.Button("Remove", _host.RemoveParakeet, destructive: true) }
            },
            _voicePackStatus,
            UiKit.Row("Silero speech detection", UiKit.Toggle(_state.UseSileroVad, v => _state.UseSileroVad = v), "Small download; detects speech more reliably in noise.")));

        var devices = new List<(string, string)> { (string.Empty, "System default") };
        try { devices.AddRange(_host.Devices.GetInputDevices().Select(d => (d.Id, d.Name + (d.IsDefault ? " (default)" : string.Empty)))); } catch { }
        _micStatus = UiKit.Text(_host.MicFailure() ?? "Microphone ready.", 11.5, _host.MicFailure() is null ? UiKit.Muted : UiKit.ErrorText, wrap: true);
        stack.Children.Add(UiKit.Section("Microphone",
            UiKit.Row("Input", UiKit.Combo(devices, _state.SelectedAudioInputDeviceId ?? string.Empty, v => _state.SelectedAudioInputDeviceId = v.Length == 0 ? null : v)),
            UiKit.Row("Prefer the built-in mic over Bluetooth", UiKit.Toggle(_state.PreferBuiltInMicOverBluetooth, v => _state.PreferBuiltInMicOverBluetooth = v)),
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { UiKit.Button("Retry microphone", _host.RetryMicrophone) } },
            _micStatus));

        var voices = new (DarianVoiceChoice, string)[] { (DarianVoiceChoice.Off, "Off"), (DarianVoiceChoice.Pico, "System voice") };
        stack.Children.Add(UiKit.Section("Spoken replies",
            UiKit.Row("Read replies aloud", UiKit.Combo(voices, _state.VoiceReplyChoice == DarianVoiceChoice.Off ? DarianVoiceChoice.Off : DarianVoiceChoice.Pico, v => _state.VoiceReplyChoice = v),
                "Uses speech-dispatcher or eSpeak NG when installed."),
            new StackPanel { Orientation = Orientation.Horizontal, Children = { UiKit.Button("Preview", _host.PreviewVoice) } }));
        return stack;
    }

    private string VoicePackLine()
    {
        string note = _state.ParakeetStatusNote;
        if (!string.IsNullOrWhiteSpace(note)) return note;
        return _state.IsParakeetInstalled ? $"{_state.ParakeetModelChoice.ShortName()} installed." : "Voice pack not downloaded. Earlybird works without it.";
    }

    public void RefreshVoicePack() => Dispatcher.UIThread.Post(() => { if (_voicePackStatus is not null) _voicePackStatus.Text = VoicePackLine(); });

    public void RefreshMicStatus() => Dispatcher.UIThread.Post(() =>
    {
        if (_micStatus is null) return;
        string? f = _host.MicFailure();
        _micStatus.Text = f ?? "Microphone ready.";
        _micStatus.Foreground = f is null ? UiKit.Muted : UiKit.ErrorText;
    });

    // ---------------- Shortcuts ----------------

    private Control BuildShortcuts()
    {
        var stack = new StackPanel();
        _shortcutStatus = UiKit.Text(_host.RefusedShortcuts(), 11.5, UiKit.Amber, wrap: true);
        stack.Children.Add(UiKit.Section("Keyboard",
            UiKit.Row("Command bar", UiKit.Combo(Enum.GetValues<CommandBarHotkey>().Select(h => (h, h.DisplayName())), _state.CommandBarHotkey, v => _state.CommandBarHotkey = v),
                "Alt + Space opens the window menu in GNOME and Xfce, so Ctrl + Shift + Space is the default here."),
            UiKit.Row("Stop", UiKit.Combo(Enum.GetValues<AbortHotkey>().Select(h => (h, h.DisplayName())), _state.AbortHotkey, v => _state.AbortHotkey = v), "Esc twice always works on X11."),
            UiKit.Row("Push to talk", UiKit.Combo(Enum.GetValues<PushToTalkTrigger>().Select(t => (t, t.DisplayName())), _state.PushToTalkTrigger, v => _state.PushToTalkTrigger = v)),
            _shortcutStatus));

        var install = UiKit.Text(string.Empty, 11.5, UiKit.Muted, wrap: true);
        stack.Children.Add(UiKit.Section("Desktop shortcuts",
            UiKit.Text("On Wayland apps cannot watch the keyboard, so the desktop runs these commands for you. GNOME can add them in one click; on other desktops add them in the keyboard settings.", 12, UiKit.Muted, wrap: true),
            Mono("benson --command-bar    open the command bar\nbenson --stop           stop Benson\nbenson --toggle-listening\nbenson --settings"),
            new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    UiKit.Button("Add GNOME shortcuts", () => _ = Task.Run(async () =>
                    {
                        string msg = await _host.InstallGnomeShortcuts();
                        Dispatcher.UIThread.Post(() => install.Text = msg);
                    }))
                }
            },
            install));
        return stack;
    }

    public void RefreshShortcutStatus() => Dispatcher.UIThread.Post(() => { if (_shortcutStatus is not null) _shortcutStatus.Text = _host.RefusedShortcuts(); });

    private static Control Mono(string text) => new Border
    {
        Background = UiKit.FieldBg,
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(10, 8),
        Child = new SelectableTextBlock { Text = text, FontFamily = new FontFamily("monospace"), FontSize = 11.5, Foreground = UiKit.White, TextWrapping = TextWrapping.Wrap }
    };

    // ---------------- Privacy ----------------

    private Control BuildPrivacy()
    {
        var stack = new StackPanel();
        var excluded = new TextBox { Text = _state.ExcludedPrivacyApps, AcceptsReturn = false, TextWrapping = TextWrapping.Wrap, MinWidth = 300, FontSize = 12 };
        excluded.LostFocus += (_, _) => _state.ExcludedPrivacyApps = (excluded.Text ?? string.Empty).Trim();
        stack.Children.Add(UiKit.Section("Privacy Shield",
            UiKit.Row("Privacy Shield", UiKit.Toggle(_state.EnablePrivacyShield, v => _state.EnablePrivacyShield = v),
                "Hides password managers and the apps below from screenshots and the accessibility tree, and masks password fields and keys shown on screen."),
            UiKit.Text("Hidden apps (comma separated)", 12),
            excluded));
        stack.Children.Add(UiKit.Section("Safety",
            UiKit.Row("Confirm risky actions", UiKit.Toggle(_state.RequireVoiceConfirmation, v => _state.RequireVoiceConfirmation = v), "Ask before deleting, buying, sending or changing settings."),
            UiKit.Row("Confirm before sending", UiKit.Toggle(_state.ConfirmSends, v => _state.ConfirmSends = v)),
            UiKit.Row("Guard unrequested links", UiKit.Toggle(_state.GuardUnrequestedLinks, v => _state.GuardUnrequestedLinks = v)),
            UiKit.Row("Allow shell commands", UiKit.Toggle(_state.AllowShellCommands, v => _state.AllowShellCommands = v), "Short bash commands in a clean environment; risky ones always ask.")));
        var port = new NumericUpDown { Value = _state.CdpPort, Minimum = 1024, Maximum = 65535, Increment = 1, FormatString = "0", MinWidth = 120 };
        port.ValueChanged += (_, _) => { if (port.Value is { } v) _state.CdpPort = (int)v; };
        stack.Children.Add(UiKit.Section("Browser bridge",
            UiKit.Row("Use the browser's debugging port", UiKit.Toggle(_state.EnableBrowserCdp, v => _state.EnableBrowserCdp = v),
                "Faster tab switching and page reading in Chrome or Chromium started with --remote-debugging-port. Local only."),
            UiKit.Row("Port", port)));
        return stack;
    }

    // ---------------- About ----------------

    private Control BuildAbout()
    {
        var stack = new StackPanel();
        var caps = new StackPanel { Spacing = 4 };
        foreach (var (k, v) in _host.Capabilities())
            caps.Children.Add(UiKit.Row(k, UiKit.Text(v, 12, UiKit.Muted)));
        stack.Children.Add(UiKit.Section("This computer", UiKit.Text(_host.PlatformSummary(), 12, UiKit.Accent, wrap: true), caps));

        var copyDiag = UiKit.Button("Copy diagnostics", () => _host.CopyToClipboard(_host.DiagnosticsText()));
        var mcp = JarvisMcpServer.McpConfigSnippet(Environment.ProcessPath);
        stack.Children.Add(UiKit.Section("Diagnostics",
            UiKit.Text("Contains no keys, and what you said is reduced to word counts.", 11.5, UiKit.Muted, wrap: true),
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { copyDiag, UiKit.Button("New session", _host.NewSession) } }));
        stack.Children.Add(UiKit.Section("Use Benson from coding agents (MCP)",
            UiKit.Text("Add this to Claude Code, Cursor or Codex to give them Benson's privacy-shielded eyes and hands:", 12, UiKit.Muted, wrap: true),
            Mono(mcp),
            new StackPanel { Orientation = Orientation.Horizontal, Children = { UiKit.Button("Copy config", () => _host.CopyToClipboard(mcp)) } }));
        string version = typeof(SettingsWindow).Assembly.GetName().Version?.ToString(3) ?? BensonInfo.Version;
        _updateLine = UiKit.Text(string.Empty, 12, UiKit.Muted, wrap: true);
        RefreshUpdateLine();
        stack.Children.Add(UiKit.Section($"Benson {version} for Linux",
            _updateLine,
            UiKit.Row(UpdateText.SwitchTitle, UiKit.Toggle(_state.UpdatesAutomatically, v => _state.UpdatesAutomatically = v), UpdateText.SwitchDetail(_host.UpdatesInstallWhenIdle)),
            UiKit.Text("MIT License. Earlybird-29M (MIT), sherpa-onnx (Apache 2.0), Avalonia (MIT), SkiaSharp (MIT), Tmds.DBus (MIT), Bouncy Castle (MIT).", 11, UiKit.Faint, wrap: true),
            new StackPanel { Orientation = Orientation.Horizontal, Children = { UiKit.Button("Quit Benson", _host.Quit, destructive: true) } }));
        return stack;
    }

    private void RefreshUpdateLine()
    {
        if (_updateLine is { } line)
            line.Text = UpdateText.Describe(_state.UpdateStatus, _state.UpdatesAutomatically, _state.AvailableUpdateTag, _host.UpdatesInstallWhenIdle);
    }

    public void DisposeWindow()
    {
        _state.PropertyChanged -= OnUpdateStateChanged;
        _disposed = true;
        try { Close(); } catch { }
    }
}
