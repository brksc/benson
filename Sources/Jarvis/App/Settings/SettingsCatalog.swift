import Foundation

/// The pages of the Settings window, in sidebar order.
public enum SettingsPage: String, CaseIterable, Identifiable, Sendable {
    case general
    case voice
    case modelAndKeys
    case permissions
    case privacy
    case localModels
    case activity
    case about

    public var id: String { rawValue }

    public var title: String {
        switch self {
        case .general: return "General"
        case .voice: return "Voice"
        case .modelAndKeys: return "Model & Keys"
        case .permissions: return "Permissions"
        case .privacy: return "Privacy & Safety"
        case .localModels: return "Local Models"
        case .activity: return "Activity"
        case .about: return "About"
        }
    }

    /// SF Symbol shown in the sidebar tile and the page header.
    public var symbol: String {
        switch self {
        case .general: return "gearshape.fill"
        case .voice: return "waveform"
        case .modelAndKeys: return "key.fill"
        case .permissions: return "hand.raised.fill"
        case .privacy: return "lock.shield.fill"
        case .localModels: return "internaldrive.fill"
        case .activity: return "chart.bar.fill"
        case .about: return "info.circle.fill"
        }
    }

    /// One plain line under the page title.
    public var summary: String {
        switch self {
        case .general: return "Startup, shortcuts, the top bar and updates."
        case .voice: return "How Benson hears you and how it answers."
        case .modelAndKeys: return "The model Benson thinks with and the keys it uses."
        case .permissions: return "What macOS lets Benson do, and a quick test."
        case .privacy: return "What Benson can see, and when it asks first."
        case .localModels: return "Models stored on this Mac, and the space they use."
        case .activity: return "Spending, the activity log and diagnostics."
        case .about: return "Version, links, credits and licences."
        }
    }
}

/// One searchable setting: its name, the page it lives on, and other words people might type.
public struct SettingsSearchEntry: Identifiable, Hashable, Sendable {
    /// Stable anchor used to scroll to the row on its page.
    public let id: String
    public let title: String
    public let page: SettingsPage
    public let keywords: [String]
    /// True when the row sits under the page's "Show advanced" section.
    public let isAdvanced: Bool

    public init(id: String, title: String, page: SettingsPage, keywords: [String] = [], isAdvanced: Bool = false) {
        self.id = id
        self.title = title
        self.page = page
        self.keywords = keywords
        self.isAdvanced = isAdvanced
    }
}

/// Every searchable setting. Pages tag their rows with these entries so a search result can
/// scroll to the right row (and open "Show advanced" first when it is needed).
public enum SettingsIndex {
    private static func entry(
        _ id: String,
        _ title: String,
        _ page: SettingsPage,
        _ keywords: [String] = [],
        advanced: Bool = false
    ) -> SettingsSearchEntry {
        SettingsSearchEntry(id: id, title: title, page: page, keywords: keywords, isAdvanced: advanced)
    }

    // MARK: General
    public static let launchAtLogin = entry("general.launchAtLogin", "Launch at login", .general, ["startup", "login items", "start automatically", "open at login"])
    public static let commandBarShortcut = entry("general.commandBarShortcut", "Command bar shortcut", .general, ["hotkey", "notch bar", "keyboard", "option space", "type a command"])
    public static let alwaysShowCommandBar = entry("general.alwaysShowCommandBar", "Always show command bar", .general, ["type bar", "resting bar", "idle", "top bar"])
    public static let stopShortcut = entry("general.stopShortcut", "Stop shortcut", .general, ["abort", "escape", "esc twice", "halt", "cancel", "hotkey"])
    public static let pushToTalk = entry("general.pushToTalk", "Push to talk", .general, ["hold to talk", "ptt", "fn", "globe", "right option", "key"])
    public static let pushToTalkMode = entry("general.pushToTalkMode", "Push-to-talk mode", .general, ["smart dictation", "voice command", "ptt"])
    public static let topBarPosition = entry("general.topBarPosition", "Top bar position", .general, ["status pill", "placement", "move", "drag", "top center", "reset", "left", "right"])
    public static let updateAutomatically = entry("general.updateAutomatically", "Update automatically", .general, ["auto update", "automatic updates", "install updates", "upgrade"])
    public static let updates = entry("general.updates", "Updates", .general, ["version", "release", "download", "new version", "github"])
    public static let personalMemory = entry("general.personalMemory", "Personal memory", .general, ["memory.md", "remember", "instructions", "preferences", "clear"])
    public static let voiceShortcuts = entry("general.voiceShortcuts", "Voice shortcuts", .general, ["shortcuts.md", "when i say", "macros", "clear"])
    public static let thingsToTry = entry("general.thingsToTry", "Things to try", .general, ["examples", "help", "tips", "how to stop", "commands"])
    public static let rerunSetup = entry("general.rerunSetup", "Run setup again", .general, ["onboarding", "welcome", "first run", "voice pack"], advanced: true)
    public static let mcpServer = entry("general.mcpServer", "MCP server", .general, ["claude code", "cursor", "codex", "config", "integration", "--mcp"], advanced: true)

    // MARK: Voice
    public static let wakePhrase = entry("voice.wakePhrase", "Wake phrase", .voice, ["wake word", "hey benson", "name", "trigger", "custom"])
    public static let voicePack = entry("voice.voicePack", "Voice pack", .voice, ["speech recognition", "parakeet", "download", "accuracy", "transcription"])
    public static let replyVoice = entry("voice.replyVoice", "Reply voice", .voice, ["spoken replies", "tts", "text to speech", "system voice", "darian", "speak"])
    public static let interruptWhileSpeaking = entry("voice.interrupt", "Interrupt while speaking", .voice, ["barge-in", "barge in", "stop", "cut off"])
    public static let soundChimes = entry("voice.chimes", "Sound chimes", .voice, ["sounds", "chime", "beep", "audio cues"])
    public static let microphone = entry("voice.microphone", "Microphone", .voice, ["input device", "mic", "audio input", "airpods"])
    public static let builtInMicWithBluetooth = entry("voice.builtInMic", "Use built-in mic with Bluetooth headphones", .voice, ["airpods", "bluetooth", "call mode", "headset"])
    public static let voiceID = entry("voice.voiceID", "Voice ID", .voice, ["speaker verification", "speaker recognition", "my voice", "enroll", "fingerprint"])
    public static let echoCancellation = entry("voice.echoCancellation", "Echo cancellation", .voice, ["speech enhancer", "localvqe", "speakers", "music", "media", "aec"])
    public static let speechEngine = entry("voice.speechEngine", "Speech engine", .voice, ["voice engine", "stt", "transcription", "earlybird", "parakeet", "apple speech", "openai", "groq", "whisper"], advanced: true)
    public static let parakeetModel = entry("voice.parakeetModel", "Parakeet model", .voice, ["english", "multilingual", "ultra", "v2", "languages"], advanced: true)
    public static let groqKey = entry("voice.groqKey", "Groq API key", .voice, ["groq", "whisper", "key"], advanced: true)
    public static let ignoreSideConversation = entry("voice.ignoreSideConversation", "Ignore side conversation", .voice, ["addressee", "background talk", "other people"], advanced: true)
    public static let wakeWordDuringMedia = entry("voice.wakeWordDuringMedia", "Wake word while media plays", .voice, ["music", "video", "youtube", "playback", "speakers"], advanced: true)
    public static let pauseWhenLocked = entry("voice.pauseWhenLocked", "Pause when locked or asleep", .voice, ["lock screen", "sleep", "display", "privacy"], advanced: true)
    public static let smartSpeechDetection = entry("voice.smartSpeechDetection", "Smart speech detection", .voice, ["silero", "vad", "voice activity", "noise", "keyboard clicks"], advanced: true)
    public static let smartTurn = entry("voice.smartTurn", "Smart turn detection", .voice, ["end of turn", "pause", "finished thought"], advanced: true)
    public static let rememberMacAudio = entry("voice.rememberMacAudio", "Remember recent Mac audio", .voice, ["system audio", "buffer", "what did they say", "transcribe"], advanced: true)

    // MARK: Model & Keys
    public static let provider = entry("model.provider", "Provider", .modelAndKeys, ["anthropic", "openai", "openrouter", "claude", "gpt", "api", "model"])
    public static let apiKey = entry("model.apiKey", "API key", .modelAndKeys, ["key", "keychain", "token", "secret", "verify", "sk-"])
    public static let openRouterModel = entry("model.openRouterModel", "OpenRouter model", .modelAndKeys, ["model picker", "price", "models", "catalog"])
    public static let effort = entry("model.effort", "Effort", .modelAndKeys, ["reasoning", "thinking", "fast", "balanced", "thorough", "speed"])
    public static let customEndpoint = entry("model.customEndpoint", "Local or custom endpoint", .modelAndKeys, ["ollama", "lm studio", "mlx", "omlx", "vllm", "vercel", "base url", "model id", "local model", "self-hosted"], advanced: true)
    public static let exactEffort = entry("model.exactEffort", "Exact effort", .modelAndKeys, ["lowest", "low", "medium", "high", "max", "reasoning"], advanced: true)
    public static let autoBoostEffort = entry("model.autoBoost", "Boost effort when stuck", .modelAndKeys, ["auto", "stalls", "repetition"], advanced: true)
    public static let deepEscalation = entry("model.deepEscalation", "Deep model escalation", .modelAndKeys, ["sonnet", "sol", "hard tasks"], advanced: true)
    public static let speculativeOverlap = entry("model.speculativeOverlap", "Speculative open-mic overlap", .modelAndKeys, ["latency", "faster", "stream"], advanced: true)
    public static let openAIFastMode = entry("model.openAIFastMode", "OpenAI fast mode", .modelAndKeys, ["service tier", "openai"], advanced: true)
    public static let openAIWebSocket = entry("model.openAIWebSocket", "OpenAI WebSocket mode", .modelAndKeys, ["persistent connection", "openai"], advanced: true)
    public static let trimAccessibilityList = entry("model.trimAccessibilityList", "Trim long accessibility lists", .modelAndKeys, ["accessibility", "elements", "controls", "faster", "tokens", "latency"], advanced: true)
    public static let cropToActiveWindow = entry("model.cropToActiveWindow", "Crop screenshots to the active window", .modelAndKeys, ["vision", "tokens", "cheaper", "screenshot"], advanced: true)
    public static let screenshotHistory = entry("model.screenshotHistory", "Screenshots kept in context", .modelAndKeys, ["history", "context", "turns", "screenshot"], advanced: true)
    public static let screenshotEveryTurn = entry("model.screenshotEveryTurn", "Screenshot on every turn", .modelAndKeys, ["screenshot", "image tokens"], advanced: true)
    public static let skipNavigationScreenshot = entry("model.skipNavigationScreenshot", "Skip the screenshot when opening a site or app", .modelAndKeys, ["screenshot", "open", "navigation", "first turn", "faster", "latency"], advanced: true)
    public static let dropEarlierCommandScreenshots = entry("model.dropEarlierScreenshots", "Drop earlier commands' screenshots", .modelAndKeys, ["screenshot", "history", "context", "image tokens", "cache", "faster"], advanced: true)
    public static let highResScreenshots = entry("model.highResScreenshots", "High-resolution screenshots", .modelAndKeys, ["screenshot", "native resolution", "sharper"], advanced: true)
    public static let openAITerra = entry("model.openAITerra", "OpenAI: GPT-6.1 Terra for screenshots", .modelAndKeys, ["openai", "vision", "terra"], advanced: true)
    public static let numberedMarks = entry("model.numberedMarks", "Numbered marks for custom models", .modelAndKeys, ["set of marks", "labels", "custom model", "click by number"], advanced: true)
    public static let checkFinishedTasks = entry("model.checkFinishedTasks", "Check finished tasks", .modelAndKeys, ["verify", "completion", "done"], advanced: true)
    public static let doubleCheck = entry("model.doubleCheck", "Ask the model to double-check", .modelAndKeys, ["verify", "completion", "extra call"], advanced: true)
    public static let snapNearMissClicks = entry("model.snapNearMiss", "Snap near-miss clicks", .modelAndKeys, ["click accuracy", "missed clicks"], advanced: true)
    public static let serverWebSearch = entry("model.serverWebSearch", "Anthropic: server-side web search", .modelAndKeys, ["search", "web", "anthropic"], advanced: true)
    public static let helperKeys = entry("model.helperKeys", "Helper keys", .modelAndKeys, ["gemini", "jev", "typesafe", "google ai studio", "speed", "accuracy"], advanced: true)

    // MARK: Permissions
    public static let micPermission = entry("permissions.microphone", "Microphone access", .permissions, ["permission", "mic", "privacy", "allow"])
    public static let accessibilityPermission = entry("permissions.accessibility", "Accessibility access", .permissions, ["permission", "click", "type", "control", "allow"])
    public static let screenRecordingPermission = entry("permissions.screenRecording", "Screen Recording access", .permissions, ["permission", "screen capture", "see the screen", "allow"])
    public static let speechPermission = entry("permissions.speech", "Speech Recognition access", .permissions, ["permission", "apple speech", "dictation", "allow"])
    public static let inputMonitoringPermission = entry("permissions.inputMonitoring", "Keyboard shortcuts access", .permissions, ["input monitoring", "esc twice", "push to talk", "event tap", "allow"])
    public static let tryDemo = entry("permissions.tryDemo", "Try the demo", .permissions, ["preview", "tour", "test", "offline"])
    public static let testCommand = entry("permissions.testCommand", "Run a test command", .permissions, ["type", "command", "test", "quick command"])

    // MARK: Privacy & Safety
    public static let privacyShield = entry("privacy.shield", "Privacy shield", .privacy, ["redact", "mask", "passwords", "credit cards", "keys", "blur"])
    public static let hiddenApps = entry("privacy.hiddenApps", "Hidden apps", .privacy, ["blocked apps", "exclude", "1password", "banking", "privacy"])
    public static let stealthOnScreenShare = entry("privacy.stealth", "Hide Benson when sharing your screen", .privacy, ["stealth", "zoom", "meet", "discord", "screen share"])
    public static let confirmRiskyActions = entry("privacy.confirmRisky", "Confirm before risky actions", .privacy, ["confirmation", "delete", "send", "safety"])
    public static let countdownBeforeSending = entry("privacy.countdownSending", "Countdown before sending messages", .privacy, ["send", "chat", "mail", "cancel"])
    public static let countdownBeforeLinks = entry("privacy.countdownLinks", "Countdown before unrequested links", .privacy, ["links", "prompt injection", "web"])
    public static let terminalCommands = entry("privacy.terminal", "Terminal and AppleScript commands", .privacy, ["shell", "scripts", "applescript", "terminal"])
    public static let instantShortcuts = entry("privacy.instantShortcuts", "Instant app and tab shortcuts", .privacy, ["tabs", "browser", "applescript", "switch apps"], advanced: true)
    public static let backgroundMode = entry("privacy.backgroundMode", "Background mode", .privacy, ["cursor", "mouse", "accessibility", "scripts"], advanced: true)
    public static let browserCDP = entry("privacy.browserCDP", "Background browser control", .privacy, ["cdp", "chrome", "brave", "arc", "debug port", "devtools"], advanced: true)

    // MARK: Local Models
    public static let localVoicePack = entry("models.voicePack", "Voice pack (Parakeet)", .localModels, ["download", "delete", "disk", "storage", "speech model"])
    public static let localSilero = entry("models.silero", "Smart speech detection model", .localModels, ["silero", "vad", "delete", "disk"])
    public static let localSmartTurn = entry("models.smartTurn", "Smart turn model", .localModels, ["delete", "disk", "end of turn"])
    public static let localVoiceID = entry("models.voiceID", "Voice ID model", .localModels, ["speaker", "wespeaker", "delete", "disk"])
    public static let localEchoCancellation = entry("models.echoCancellation", "Echo cancellation model", .localModels, ["localvqe", "delete", "disk"])
    public static let localEarlybird = entry("models.earlybird", "Earlybird", .localModels, ["built in", "bundled", "wake", "speech model"])

    // MARK: Activity
    public static let spending = entry("activity.spending", "Spending", .activity, ["cost", "usd", "price", "tokens", "30 days", "money", "usage", "cache"])
    public static let resetSpending = entry("activity.resetSpending", "Reset 30-day total", .activity, ["reset", "usage", "spending"])
    public static let activityLog = entry("activity.log", "Activity log", .activity, ["log", "history", "recent", "events", "clear"])
    public static let diagnostics = entry("activity.diagnostics", "Copy diagnostics", .activity, ["report", "bug", "github issue", "timings", "debug"])
    public static let memoryUse = entry("activity.memory", "Memory use", .activity, ["ram", "mb", "performance"])

    // MARK: About
    public static let version = entry("about.version", "Version", .about, ["about", "build", "release"])
    public static let links = entry("about.links", "Links", .about, ["github", "website", "source code", "issues", "report a problem"])
    public static let credits = entry("about.credits", "Credits and licences", .about, ["license", "licence", "open source", "attribution", "earlybird", "fluidaudio", "darian"])

    /// Every entry, in page order. Settings added by other features append their own entries here.
    public static let all: [SettingsSearchEntry] = [
        launchAtLogin, commandBarShortcut, alwaysShowCommandBar, stopShortcut, pushToTalk, pushToTalkMode,
        topBarPosition, updateAutomatically, updates, personalMemory, voiceShortcuts, thingsToTry, rerunSetup, mcpServer,

        wakePhrase, voicePack, replyVoice, interruptWhileSpeaking, soundChimes, microphone,
        builtInMicWithBluetooth, voiceID, echoCancellation, speechEngine, parakeetModel, groqKey,
        ignoreSideConversation, wakeWordDuringMedia, pauseWhenLocked, smartSpeechDetection, smartTurn,
        rememberMacAudio,

        provider, apiKey, openRouterModel, effort, customEndpoint, exactEffort, autoBoostEffort,
        deepEscalation, speculativeOverlap, trimAccessibilityList, openAIFastMode, openAIWebSocket,
        cropToActiveWindow, screenshotHistory, screenshotEveryTurn, skipNavigationScreenshot,
        dropEarlierCommandScreenshots, highResScreenshots, openAITerra, numberedMarks,
        checkFinishedTasks, doubleCheck, snapNearMissClicks, serverWebSearch, helperKeys,

        micPermission, accessibilityPermission, screenRecordingPermission, speechPermission,
        inputMonitoringPermission, tryDemo, testCommand,

        privacyShield, hiddenApps, stealthOnScreenShare, confirmRiskyActions, countdownBeforeSending,
        countdownBeforeLinks, terminalCommands, instantShortcuts, backgroundMode, browserCDP,

        localVoicePack, localSilero, localSmartTurn, localVoiceID, localEchoCancellation, localEarlybird,
    ] + LocalClickModelSlot.searchEntries + [
        spending, resetSpending, activityLog, diagnostics, memoryUse,

        version, links, credits,
    ]

    public static func entry(withID id: String) -> SettingsSearchEntry? {
        all.first { $0.id == id }
    }
}

/// The search behind the Settings sidebar. Pure, so it can be tested without any UI.
public enum SettingsSearch {
    /// Lowercased, accent-free, single-spaced text for matching.
    public static func normalized(_ text: String) -> String {
        text.folding(options: [.caseInsensitive, .diacriticInsensitive, .widthInsensitive], locale: Locale(identifier: "en_US_POSIX"))
            .split(whereSeparator: { $0.isWhitespace })
            .joined(separator: " ")
    }

    /// The words of a query, normalized. An empty or blank query has no tokens.
    public static func tokens(_ query: String) -> [String] {
        normalized(query).split(separator: " ").map(String.init)
    }

    /// True when every word of the query appears in the setting's name or its other words.
    /// Page names are matched separately by `pages(matching:)`.
    public static func matches(_ entry: SettingsSearchEntry, query: String) -> Bool {
        let words = tokens(query)
        guard !words.isEmpty else { return false }
        let haystack = normalized(([entry.title] + entry.keywords).joined(separator: " "))
        return words.allSatisfy { haystack.contains($0) }
    }

    /// How well an entry matches (lower is better), or nil when it does not match.
    static func rank(_ entry: SettingsSearchEntry, query: String) -> Int? {
        guard matches(entry, query: query) else { return nil }
        let title = normalized(entry.title)
        let phrase = tokens(query).joined(separator: " ")
        if title.hasPrefix(phrase) { return 0 }
        let titleWords = title.split(separator: " ").map(String.init)
        let words = tokens(query)
        if words.allSatisfy({ word in titleWords.contains(where: { $0.hasPrefix(word) }) }) { return 1 }
        if words.allSatisfy({ title.contains($0) }) { return 2 }
        return 3
    }

    /// Settings that match the query, best matches first (ties keep page order). Empty for a blank query.
    public static func results(for query: String, in entries: [SettingsSearchEntry] = SettingsIndex.all) -> [SettingsSearchEntry] {
        entries.enumerated()
            .compactMap { offset, entry in rank(entry, query: query).map { (rank: $0, offset: offset, entry: entry) } }
            .sorted { ($0.rank, $0.offset) < ($1.rank, $1.offset) }
            .map(\.entry)
    }

    /// Pages to list in the sidebar: all of them for a blank query, otherwise the pages whose name
    /// matches (first), then those whose description matches, then those that hold a matching
    /// setting, each group in sidebar order.
    public static func pages(matching query: String, in entries: [SettingsSearchEntry] = SettingsIndex.all) -> [SettingsPage] {
        let words = tokens(query)
        guard !words.isEmpty else { return SettingsPage.allCases }
        let hits = Set(results(for: query, in: entries).map(\.page))
        func rank(_ page: SettingsPage) -> Int? {
            let title = normalized(page.title)
            if words.allSatisfy({ title.contains($0) }) { return 0 }
            let described = normalized(page.title + " " + page.summary)
            if words.allSatisfy({ described.contains($0) }) { return 1 }
            return hits.contains(page) ? 2 : nil
        }
        return SettingsPage.allCases.enumerated()
            .compactMap { offset, page in rank(page).map { (rank: $0, offset: offset, page: page) } }
            .sorted { ($0.rank, $0.offset) < ($1.rank, $1.offset) }
            .map(\.page)
    }
}
