using System.Text;
using System.Text.Json;

namespace Benson.Core.Models;

public sealed class AppSettings
{
    public const string DefaultExcludedApps = "1Password, Bitwarden, KeePass, KeePassXC, Dashlane, LastPass, Proton Pass, Signal, Windows Security";

    public LLMProviderChoice ProviderChoice { get; set; } = LLMProviderChoice.Anthropic;
    public ReasoningEffortLevel ReasoningEffort { get; set; } = ReasoningEffortLevel.Lowest;
    public string WakeWord { get; set; } = "benson";
    public bool EnableChimes { get; set; } = true;
    /// <summary>
    /// "Update automatically": install new releases on quit or when idle. Off until the user says yes; Benson then only
    /// announces them.
    /// </summary>
    public bool UpdatesAutomatically { get; set; } = false;
    /// <summary>Benson has asked about it (<c>UpdateText.Question</c>), which it does once. Not a setting.</summary>
    public bool UpdateQuestionAsked { get; set; } = false;
    public DarianVoiceChoice VoiceReplyChoice { get; set; } = DarianVoiceChoice.Off;
    public STTProviderMode SttMode { get; set; } = STTProviderMode.Earlybird;
    public ParakeetModelChoice? ParakeetModelChoice { get; set; } = null;
    public int ScreenshotHistoryTurns { get; set; } = 3;
    public bool PreferActiveWindowCrop { get; set; } = false;
    public bool BackgroundModeEnabled { get; set; } = false;
    public bool EnablePrivacyShield { get; set; } = true;
    public string ExcludedPrivacyApps { get; set; } = DefaultExcludedApps;
    public bool EnableShellAndScripts { get; set; } = true;
    public bool EnableBrowserCdp { get; set; } = false;
    public int CdpPort { get; set; } = 9222;
    public bool RequireVoiceConfirmation { get; set; } = true;
    public bool UseSileroVad { get; set; } = true;
    public bool HasCompletedOnboarding { get; set; } = false;
    public PushToTalkTrigger PushToTalkTrigger { get; set; } = PushToTalkTrigger.Off;
    public PushToTalkMode PushToTalkMode { get; set; } = PushToTalkMode.Command;
    public bool EnableSystemAudioEar { get; set; } = false;
    public int SystemAudioBufferSeconds { get; set; } = 90;
    public bool StealthOnScreenShare { get; set; } = false;
    public CommandBarHotkey CommandBarHotkey { get; set; } = CommandBarHotkey.AltSpace;
    public AbortHotkey AbortHotkey { get; set; } = AbortHotkey.AltEsc;
    public bool EnableTtsBargeIn { get; set; } = false;
    public bool AutoEffortBump { get; set; } = true;
    public bool UseOpenAIFastMode { get; set; } = false;

    public string OpenAIFastModel { get; set; } = "gpt-6-luna";
    public string OpenAIVisionModel { get; set; } = "gpt-6-luna";
    public string OpenAIDeepModel { get; set; } = "gpt-6-luna";
    public string AnthropicFastModel { get; set; } = "claude-haiku-5-5";
    public string AnthropicDeepModel { get; set; } = "claude-haiku-5-5";
    public string OpenRouterModelId { get; set; } = "anthropic/claude-haiku-5.5";
    public string CustomBaseUrl { get; set; } = "https://openrouter.ai/api/v1";
    public string CustomModelId { get; set; } = "anthropic/claude-haiku-5-5";
    public ModelCoordinateSpace CustomCoordinateSpace { get; set; } = ModelCoordinateSpace.Auto;

    public bool AllowShellCommands { get; set; } = true;
    public bool ConfirmSends { get; set; } = true;
    public bool GuardUnrequestedLinks { get; set; } = true;
    public bool HighResScreenshots { get; set; } = false;
    public bool UseOpenAITerraForVision { get; set; } = false;
    public bool EnableAnthropicWebSearch { get; set; } = false;
    public string? SelectedAudioInputDeviceId { get; set; } = null;
    public bool PreferBuiltInMicOverBluetooth { get; set; } = true;
    public bool ShowDeveloperControls { get; set; } = false;
    public string CompletionCheckMode { get; set; } = "local";
    public bool ListeningEnabled { get; set; } = true;

    public bool ScreenshotEveryTurn { get; set; } = true;
    public bool SnapNearMissClicks { get; set; } = true;
    public bool NumberedMarksForCustomModels { get; set; } = false;
    public bool UseDeepEscalation { get; set; } = false;
    public bool UseLocalAddresseeFilter { get; set; } = true;
    public bool RequireWakeWordDuringMedia { get; set; } = false;
    public bool PauseListeningWhenLocked { get; set; } = true;
    public string StatusPillPlacement { get; set; } = "topCenter";
    public bool AlwaysShowCommandBar { get; set; } = true;

    public List<DailyUsageBucket> MonthlyUsageBuckets { get; set; } = [];
}

public static class BensonPaths
{
    public static string DataDirectory
    {
        get
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(local))
                local = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrEmpty(local))
                local = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrEmpty(local))
                throw new InvalidOperationException("Unable to resolve a private user data directory.");
            return Path.Combine(local, "Benson");
        }
    }

    public static string SettingsFilePath => Path.Combine(DataDirectory, "settings.json");
    public static string MemoryFilePath => Path.Combine(DataDirectory, "memory.md");
    public static string ShortcutsFilePath => Path.Combine(DataDirectory, "shortcuts.md");
    public static string LogsDirectory => Path.Combine(DataDirectory, "Logs");
    public static string EventsLogPath => Path.Combine(LogsDirectory, "events.log");
    public static string ModelsDirectory => Path.Combine(DataDirectory, "Models");
    public static string SileroVadModelPath => Path.Combine(ModelsDirectory, "silero-vad", "silero_vad.onnx");
    public static readonly string[] ParakeetRequiredFiles =
    [
        "encoder.int8.onnx",
        "decoder.int8.onnx",
        "joiner.int8.onnx",
        "tokens.txt"
    ];

    public static string ParakeetModelDirectoryFor(ParakeetModelChoice choice) =>
        Path.Combine(ModelsDirectory, choice.ArchiveDirectoryName());

    public static string ParakeetModelDirectory =>
        ParakeetModelDirectoryFor(ParakeetModelChoice.MultilingualV3);

    public static bool IsParakeetModelInstalled(ParakeetModelChoice choice)
    {
        try
        {
            string dir = ParakeetModelDirectoryFor(choice);
            if (!Directory.Exists(dir)) return false;
            foreach (string file in ParakeetRequiredFiles)
            {
                var fi = new FileInfo(Path.Combine(dir, file));
                if (!fi.Exists || fi.Length == 0) return false;
            }
            return true;
        }
        catch
        {
            return false;
        }
    }
    public static string DesktopDirectory
    {
        get
        {
            var d = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            return string.IsNullOrEmpty(d) ? DataDirectory : d;
        }
    }
}

public static class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static readonly object Sync = new();

    public static AppSettings Load(string? path = null)
    {
        var file = path ?? BensonPaths.SettingsFilePath;
        lock (Sync)
        {
            try
            {
                if (!File.Exists(file)) return new AppSettings();
                var json = File.ReadAllText(file);
                var parsed = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
                Normalize(parsed);
                return parsed;
            }
            catch
            {
                return new AppSettings();
            }
        }
    }

    public static void Save(AppSettings settings, string? path = null)
    {
        var file = path ?? BensonPaths.SettingsFilePath;
        lock (Sync)
        {
            string? tmp = null;
            try
            {
                var dir = Path.GetDirectoryName(file);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                var destInfo = new FileInfo(file);
                if ((destInfo.Exists && (destInfo.Attributes & FileAttributes.ReparsePoint) != 0) ||
                    destInfo.LinkTarget is not null)
                    return;

                tmp = $"{file}.{Guid.NewGuid():N}.tmp";
                var json = JsonSerializer.Serialize(settings, JsonOptions);
                var bytes = Encoding.UTF8.GetBytes(json);

                var options = new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    PreallocationSize = bytes.Length
                };
                if (!OperatingSystem.IsWindows())
                {
                    options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                }

                using (var fs = new FileStream(tmp, options))
                {
                    fs.Write(bytes, 0, bytes.Length);
                }

                File.Move(tmp, file, overwrite: true);
            }
            catch
            {
                if (tmp is not null)
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                }
                // Non-fatal persistence error
            }
        }
    }

    private static void Normalize(AppSettings s)
    {
        if (s.ProviderChoice == LLMProviderChoice.Auto || !Enum.IsDefined(s.ProviderChoice)) s.ProviderChoice = LLMProviderChoice.Anthropic;
        if (!Enum.IsDefined(s.SttMode)) s.SttMode = STTProviderMode.Earlybird;
        if (!Enum.IsDefined(s.CustomCoordinateSpace)) s.CustomCoordinateSpace = ModelCoordinateSpace.Auto;
        if (s.ParakeetModelChoice is { } pk && !Enum.IsDefined(pk)) s.ParakeetModelChoice = null;
        s.ScreenshotHistoryTurns = Math.Clamp(s.ScreenshotHistoryTurns, 1, 10);
        if (s.CdpPort is < 1024 or > 65535) s.CdpPort = 9222;
        if (s.SystemAudioBufferSeconds is not (30 or 60 or 90 or 120 or 180)) s.SystemAudioBufferSeconds = 90;
        if (string.IsNullOrWhiteSpace(s.WakeWord)) s.WakeWord = "benson";
        if (string.IsNullOrWhiteSpace(s.OpenRouterModelId)) s.OpenRouterModelId = "anthropic/claude-haiku-5.5";
        if (string.IsNullOrWhiteSpace(s.CustomBaseUrl)) s.CustomBaseUrl = "https://openrouter.ai/api/v1";
        if (string.IsNullOrWhiteSpace(s.CustomModelId)) s.CustomModelId = "anthropic/claude-haiku-5-5";
        if (string.IsNullOrWhiteSpace(s.OpenAIFastModel) || s.OpenAIFastModel.Equals("gpt-6.1-luna", StringComparison.OrdinalIgnoreCase)) s.OpenAIFastModel = "gpt-6-luna";
        if (string.IsNullOrWhiteSpace(s.OpenAIVisionModel) || s.OpenAIVisionModel.Equals("gpt-6.1-luna", StringComparison.OrdinalIgnoreCase)) s.OpenAIVisionModel = "gpt-6-luna";
        if (string.IsNullOrWhiteSpace(s.OpenAIDeepModel) || s.OpenAIDeepModel.Equals("gpt-6.1-luna", StringComparison.OrdinalIgnoreCase)) s.OpenAIDeepModel = "gpt-6-luna";
        if (string.IsNullOrWhiteSpace(s.AnthropicFastModel)) s.AnthropicFastModel = "claude-haiku-5-5";
        if (string.IsNullOrWhiteSpace(s.AnthropicDeepModel)) s.AnthropicDeepModel = "claude-haiku-5-5";
        if (string.IsNullOrWhiteSpace(s.SelectedAudioInputDeviceId)) s.SelectedAudioInputDeviceId = null;
        if (string.IsNullOrWhiteSpace(s.CompletionCheckMode)) s.CompletionCheckMode = "local";
        if (string.IsNullOrWhiteSpace(s.StatusPillPlacement)) s.StatusPillPlacement = "topCenter";
        s.MonthlyUsageBuckets = RollingUsageLedger.Pruned(s.MonthlyUsageBuckets ?? []);
    }
}
