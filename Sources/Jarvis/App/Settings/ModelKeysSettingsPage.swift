import Security
import SwiftUI

/// Provider, API keys (saved to the Keychain and checked right away), model, effort, the custom
/// endpoint and the optional helper keys.
struct ModelKeysSettingsPage: View {
    @ObservedObject var appState: AppState
    @EnvironmentObject private var navigator: SettingsNavigator

    enum Field: Hashable {
        case anthropicKey, openAIKey, openRouterKey, customBaseURL, customModelID, customKey, jevKey, geminiDecisionKey
    }

    /// Which section last produced a key message, so it shows next to the field that caused it.
    enum NoteContext {
        case main, custom, helpers
    }

    @FocusState private var focusedField: Field?
    @State private var openAIInput = ""
    @State private var openRouterInput = ""
    @State private var anthropicInput = ""
    @State private var customKeyInput = ""
    @State private var jevKeyInput = ""
    @State private var geminiDecisionKeyInput = ""
    @State private var keyStatusNote = ""
    @State private var keyStatusContext: NoteContext = .main
    @State private var keyStatusIsProblem = false
    @State private var isCheckingKey = false
    @State private var verifyKeyGeneration = 0
    @State private var detectedModels: [String] = []
    @State private var detectedModelsBaseURL = ""
    @State private var endpointStatusNote = ""
    @State private var isDetectingModels = false

    var body: some View {
        SettingsForm(page: .modelAndKeys) {
            if appState.providerChoice == .custom {
                customActiveSection
                CustomEndpointSection(
                    appState: appState,
                    focusedField: $focusedField,
                    customKeyInput: $customKeyInput,
                    detectedModels: $detectedModels,
                    detectedModelsBaseURL: $detectedModelsBaseURL,
                    endpointStatusNote: $endpointStatusNote,
                    isDetectingModels: $isDetectingModels,
                    keyStatusNote: keyNote(for: .custom),
                    keyStatusIsWarning: keyNoteIsWarning,
                    isCheckingKey: isCheckingKey && keyStatusContext == .custom,
                    onToggle: customToggleChanged,
                    onSaveKey: saveCustomKey,
                    onClearKey: clearCustomKey,
                    onDismissFocus: dismissFocus,
                    showsToggle: false
                )
            } else {
                providerSection
            }
            effortSection

            SettingsAdvancedToggle(page: .modelAndKeys)
            if navigator.isAdvancedExpanded(.modelAndKeys) {
                exactEffortSection
                speedSection
                screenshotsSection
                accuracySection
                if appState.providerChoice != .custom {
                    CustomEndpointSection(
                        appState: appState,
                        focusedField: $focusedField,
                        customKeyInput: $customKeyInput,
                        detectedModels: $detectedModels,
                        detectedModelsBaseURL: $detectedModelsBaseURL,
                        endpointStatusNote: $endpointStatusNote,
                        isDetectingModels: $isDetectingModels,
                        keyStatusNote: keyNote(for: .custom),
                        keyStatusIsWarning: keyNoteIsWarning,
                        isCheckingKey: isCheckingKey && keyStatusContext == .custom,
                        onToggle: customToggleChanged,
                        onSaveKey: saveCustomKey,
                        onClearKey: clearCustomKey,
                        onDismissFocus: dismissFocus
                    )
                }
                helperKeysSection
            }
        }
        .onReceive(NotificationCenter.default.publisher(for: .bensonSettingsWindowClosed)) { _ in
            cancelPendingKeyVerification()
            openAIInput = ""
            openRouterInput = ""
            anthropicInput = ""
            customKeyInput = ""
            jevKeyInput = ""
            geminiDecisionKeyInput = ""
            keyStatusNote = ""
            detectedModels = []
            detectedModelsBaseURL = ""
            endpointStatusNote = ""
        }
    }

    // MARK: - Key status note

    private func keyNote(for context: NoteContext) -> String? {
        guard !keyStatusNote.isEmpty, keyStatusContext == context else { return nil }
        return keyStatusNote
    }

    private var keyNoteIsWarning: Bool {
        keyStatusNote.hasPrefix("Could not save") || keyStatusNote.hasPrefix("Could not remove") || keyStatusIsProblem
    }

    private func setNote(_ note: String, _ context: NoteContext) {
        keyStatusNote = note
        keyStatusContext = context
    }

    @ViewBuilder
    private func keyStatusRow(_ context: NoteContext) -> some View {
        if let note = keyNote(for: context) {
            HStack(spacing: 6) {
                if isCheckingKey {
                    ProgressView().controlSize(.small)
                        .accessibilityLabel("Checking key")
                }
                SettingsNote(
                    text: note,
                    systemImage: keyNoteIsWarning ? "exclamationmark.triangle.fill" : nil,
                    tint: keyNoteIsWarning ? .orange : .secondary
                )
            }
        }
    }

    // MARK: - Provider and key

    private var customActiveSection: some View {
        Section("Provider") {
            SettingsRow(
                title: "Custom or local endpoint (Experimental)",
                detail: appState.customModelID.isEmpty ? appState.customBaseURL : appState.customModelID,
                entry: SettingsIndex.provider
            ) {
                Button("Use Cloud") {
                    cancelPendingKeyVerification()
                    keyStatusNote = ""
                    appState.providerChoice = .anthropic
                }
                .help("Switch back to Anthropic, OpenAI or OpenRouter")
            }
        }
    }

    private var providerSection: some View {
        Section {
            Picker(selection: $appState.providerChoice) {
                Text("Claude plan").tag(LLMProviderChoice.claudePlan)
                Text("Anthropic").tag(LLMProviderChoice.anthropic)
                Text("OpenAI").tag(LLMProviderChoice.openAI)
                Text("OpenRouter").tag(LLMProviderChoice.openRouter)
            } label: {
                SettingLabel(title: "Provider", detail: "Benson is tuned best for Claude Haiku 5.5.")
            }
            .pickerStyle(.segmented)
            .accessibilityLabel("Provider")
            .settingAnchor(SettingsIndex.provider)
            .onChange(of: appState.providerChoice) { _, _ in
                cancelPendingKeyVerification()
                keyStatusNote = ""
                openRouterInput = ""
                dismissFocus()
            }

            switch appState.providerChoice {
            case .claudePlan:
                ClaudePlanRows(appState: appState)
            case .openRouter:
                openRouterKeyRow
                if !appState.hasOpenRouterKey, let url = URL(string: "https://openrouter.ai/settings/keys") {
                    LabeledContent {
                        Link("Get an OpenRouter key", destination: url)
                    } label: {
                        EmptyView()
                    }
                }
                keyStatusRow(.main)
                OpenRouterModelPicker(selection: $appState.openRouterModelID, listHeight: 190)
                    .settingAnchor(SettingsIndex.openRouterModel)
            case .openAI:
                SettingsRow(title: "Model", detail: "Benson is tuned best for Claude Haiku 5.5.") {
                    SettingsStatusBadge(text: "GPT-6 Luna", tint: .secondary)
                }
                SettingsKeyRow(
                    title: "OpenAI API key",
                    detail: "Stored in your Keychain and sent only to OpenAI.",
                    placeholder: "sk-...",
                    isSaved: appState.hasOpenAIKey,
                    input: $openAIInput,
                    focus: $focusedField,
                    field: .openAIKey,
                    entry: SettingsIndex.apiKey,
                    onSave: saveOpenAIKey,
                    onClear: {
                        cancelPendingKeyVerification()
                        KeychainStore.delete(.openAI)
                        appState.refreshKeychainStatus()
                        setNote("OpenAI key removed.", .main)
                        dismissFocus()
                    }
                )
                keyStatusRow(.main)
            default:
                SettingsRow(title: "Model", detail: "The model Benson is tuned for.") {
                    SettingsStatusBadge(text: "Claude Haiku 5.5", tint: .accentColor)
                }
                SettingsKeyRow(
                    title: "Anthropic API key",
                    detail: "Stored in your Keychain and sent only to Anthropic.",
                    placeholder: "sk-ant-...",
                    isSaved: appState.hasAnthropicKey,
                    input: $anthropicInput,
                    focus: $focusedField,
                    field: .anthropicKey,
                    entry: SettingsIndex.apiKey,
                    onSave: saveAnthropicKey,
                    onClear: {
                        cancelPendingKeyVerification()
                        KeychainStore.delete(.anthropic)
                        appState.refreshKeychainStatus()
                        setNote("Anthropic key removed.", .main)
                        dismissFocus()
                    }
                )
                keyStatusRow(.main)
            }
        } header: {
            Text("Provider")
        }
    }

    private var openRouterKeyRow: some View {
        SettingsKeyRow(
            title: "OpenRouter API key",
            detail: "Stored in your Keychain and sent only to OpenRouter.",
            placeholder: "sk-or-v1-…",
            isSaved: appState.hasOpenRouterKey,
            input: $openRouterInput,
            focus: $focusedField,
            field: .openRouterKey,
            entry: SettingsIndex.apiKey,
            onSave: {
                let savedKey = openRouterInput.trimmingCharacters(in: .whitespacesAndNewlines)
                guard !savedKey.isEmpty else { return }
                let status = KeychainStore.saveWithStatus(savedKey, for: .openRouter)
                guard status == errSecSuccess else {
                    cancelPendingKeyVerification()
                    setNote("Could not save key: \(KeychainStore.describeError(status))", .main)
                    return
                }
                openRouterInput = ""
                appState.refreshKeychainStatus()
                setNote("OpenRouter key saved.", .main)
                dismissFocus()
                verifySavedKey(savedKey, provider: .openRouter, context: .main)
            },
            onClear: {
                cancelPendingKeyVerification()
                let removed = KeychainStore.delete(.openRouter)
                setNote(removed ? "OpenRouter key removed." : "Could not remove OpenRouter key.", .main)
                appState.refreshKeychainStatus()
                dismissFocus()
            }
        )
    }

    private func saveOpenAIKey() {
        let savedKey = openAIInput
        let status = KeychainStore.saveWithStatus(openAIInput, for: .openAI)
        if status == errSecSuccess {
            openAIInput = ""
            appState.refreshKeychainStatus()
            setNote("OpenAI key saved.", .main)
            dismissFocus()
            verifySavedKey(savedKey, provider: .openAI, context: .main)
        } else {
            cancelPendingKeyVerification()
            setNote("Could not save key: \(KeychainStore.describeError(status))", .main)
        }
    }

    private func saveAnthropicKey() {
        let savedKey = anthropicInput
        let status = KeychainStore.saveWithStatus(anthropicInput, for: .anthropic)
        if status == errSecSuccess {
            anthropicInput = ""
            appState.refreshKeychainStatus()
            setNote("Anthropic key saved.", .main)
            dismissFocus()
            verifySavedKey(savedKey, provider: .anthropic, context: .main)
        } else {
            cancelPendingKeyVerification()
            setNote("Could not save key: \(KeychainStore.describeError(status))", .main)
        }
    }

    // MARK: - Effort

    private var simpleEffortBinding: Binding<SimpleEffortLevel> {
        Binding(
            get: { SimpleEffortLevel(effort: appState.reasoningEffort) },
            set: { appState.reasoningEffort = $0.effort }
        )
    }

    private var effortSection: some View {
        Section("Thinking") {
            Picker(selection: simpleEffortBinding) {
                ForEach(SimpleEffortLevel.allCases) { level in
                    Text(level.displayName).tag(level)
                }
            } label: {
                SettingLabel(title: "Effort", detail: SimpleEffortLevel(effort: appState.reasoningEffort).detail)
            }
            .pickerStyle(.segmented)
            .accessibilityLabel("Effort")
            .help("How hard the model thinks before acting (you can also say it). The exact level is under Show advanced.")
            .settingAnchor(SettingsIndex.effort)
        }
    }

    // MARK: - Advanced

    private var effortNote: String {
        if appState.providerChoice == .openAI {
            return "On GPT-6 Luna, Lowest skips thinking (fastest), Low adds a little, and Max equals High."
        }
        if appState.providerChoice == .claudePlan {
            return "Lowest and Low are the same (both use low). Higher levels take longer and use more of your plan."
        }
        if appState.providerChoice == .openRouter {
            if OpenRouterCatalog.usesAnthropicMessagesAPI(modelID: appState.openRouterModelID) {
                return "On Anthropic models via OpenRouter, Lowest and Low are the same (both use low). Medium is the first step up."
            }
            return "Lowest omits the reasoning setting. Low to High send it; Max sends High."
        }
        if appState.providerChoice == .custom {
            return "Lowest omits the reasoning setting. Low to High send it; Max sends High."
        }
        return "On Anthropic, Lowest and Low are the same (both use low). Medium is the first step up."
    }

    private var exactEffortSection: some View {
        Section("Effort") {
            Picker(selection: $appState.reasoningEffort) {
                ForEach(ReasoningEffortLevel.allCases) { level in
                    Text(level.shortLabel).tag(level)
                }
            } label: {
                SettingLabel(title: "Exact effort", detail: effortNote)
            }
            .pickerStyle(.segmented)
            .accessibilityLabel("Exact effort level")
            .settingAnchor(SettingsIndex.exactEffort)

            SettingsToggle(
                title: "Boost effort when stuck",
                detail: "Raises thinking to Medium for one step if a step stalls.",
                isOn: $appState.autoEffortBump,
                entry: SettingsIndex.autoBoostEffort
            )
            SettingsToggle(
                title: "Deep model escalation",
                detail: "Hands hard or stuck turns to Sonnet 5.5 or Sol. Off keeps every turn on the fast model.",
                isOn: $appState.useDeepEscalation,
                entry: SettingsIndex.deepEscalation
            )
        }
    }

    private var speedSection: some View {
        Section("Speed") {
            SettingsToggle(
                title: "Speculative open-mic overlap",
                detail: "Starts the model while open-mic speech is still being checked (about 120-170 ms faster).",
                isOn: $appState.useSpeculativeTriageOverlap,
                entry: SettingsIndex.speculativeOverlap
            )
            SettingsToggle(
                title: "Trim long accessibility lists",
                detail: "Sends the controls that matter to the command, not every one on screen. The focused one and any you name always go.",
                isOn: $appState.trimAccessibilityList,
                entry: SettingsIndex.trimAccessibilityList
            )
            if appState.providerChoice == .openAI {
                SettingsToggle(
                    title: "OpenAI fast mode",
                    detail: "Uses service_tier: fast on OpenAI (about 2x the token cost).",
                    isOn: $appState.useOpenAIFastMode,
                    entry: SettingsIndex.openAIFastMode
                )
                SettingsToggle(
                    title: "OpenAI WebSocket mode (Beta)",
                    detail: "Keeps one connection open with store: false, and falls back to REST.",
                    isOn: $appState.useOpenAIWebSocket,
                    entry: SettingsIndex.openAIWebSocket
                )
            }
        }
    }

    private var screenshotsSection: some View {
        Section("Screenshots") {
            SettingsToggle(
                title: "Crop screenshots to the active window",
                detail: "Faster and about 40% cheaper. Off sends the full display for more context.",
                isOn: $appState.preferActiveWindowCrop,
                entry: SettingsIndex.cropToActiveWindow
            )
            LabeledContent {
                HStack(spacing: 6) {
                    Text("\(appState.screenshotHistoryTurns)")
                        .monospacedDigit()
                        .foregroundStyle(.secondary)
                        .accessibilityHidden(true)
                    Stepper(
                        "Screenshots kept in context",
                        value: $appState.screenshotHistoryTurns,
                        in: 1...10
                    )
                    .labelsHidden()
                    .accessibilityValue("\(appState.screenshotHistoryTurns)")
                }
            } label: {
                SettingLabel(
                    title: "Screenshots kept in context",
                    detail: "Keep the last \(appState.screenshotHistoryTurns) screenshot\(appState.screenshotHistoryTurns == 1 ? "" : "s") in the conversation."
                )
            }
            .settingAnchor(SettingsIndex.screenshotHistory)
            SettingsToggle(
                title: "Screenshot on every turn",
                detail: "Sends a screenshot with each step, not only in browsers and chat apps. Off uses fewer image tokens.",
                isOn: $appState.screenshotEveryTurn,
                entry: SettingsIndex.screenshotEveryTurn
            )
            SettingsToggle(
                title: "Skip the screenshot when opening a site or app",
                detail: "\"Open YouTube and ...\" starts without a picture of the screen it is about to leave. The next step sees the opened page.",
                isOn: $appState.skipNavigationScreenshot,
                entry: SettingsIndex.skipNavigationScreenshot
            )
            SettingsToggle(
                title: "Drop earlier commands' screenshots",
                detail: "A new command sends only its own screenshots. What earlier commands said and did stays in the conversation.",
                isOn: $appState.dropEarlierCommandScreenshots,
                entry: SettingsIndex.dropEarlierCommandScreenshots
            )
            SettingsToggle(
                title: "High-resolution screenshots",
                detail: "Experimental. Native resolution on Claude models: sharper small text, bigger uploads. Compare timings in the log.",
                isOn: $appState.highResScreenshots,
                entry: SettingsIndex.highResScreenshots
            )
            SettingsToggle(
                title: "OpenAI: GPT-6.1 Terra for screenshots",
                detail: "Stronger vision on the OpenAI route, at about 10x the token price of Luna.",
                isOn: $appState.openAIUseTerraForVision,
                entry: SettingsIndex.openAITerra
            )
            SettingsToggle(
                title: "Numbered marks for custom models",
                detail: "Experimental. Labels controls on screenshots so non-Claude models can click by number.",
                isOn: $appState.numberedMarksForCustomModels,
                entry: SettingsIndex.numberedMarks
            )
        }
    }

    private var accuracySection: some View {
        Section("Accuracy") {
            SettingsToggle(
                title: "Check finished tasks",
                detail: "After a change, looks for the text that proves it worked and tells you if it is missing (local, free).",
                isOn: $appState.verifyCompletionLocally,
                entry: SettingsIndex.checkFinishedTasks
            )
            SettingsToggle(
                title: "Ask the model to double-check",
                detail: "Experimental. One extra small model call per task when there is nothing to look for locally.",
                isOn: $appState.modelCompletionCheck,
                entry: SettingsIndex.doubleCheck
            )
            SettingsToggle(
                title: "Snap near-miss clicks",
                detail: "Moves a click that lands within 10 points of a button or field onto it.",
                isOn: $appState.snapNearMissClicks,
                entry: SettingsIndex.snapNearMissClicks
            )
            SettingsToggle(
                title: "Anthropic: server-side web search",
                detail: "Experimental. Results arrive in the same reply for $10 per 1,000 searches; local search stays as the fallback.",
                isOn: $appState.anthropicServerWebSearch,
                entry: SettingsIndex.serverWebSearch
            )
        }
    }

    private var helperKeysSection: some View {
        Section {
            SettingsKeyRow(
                title: "Gemini Decision 2",
                detail: appState.hasGeminiDecisionKey
                    ? "On: ~140 ms side-talk filter, faster button picking and an injection guard" + (appState.geminiDecisionCallsCount > 0 ? " (\(appState.geminiDecisionCallsCount) calls)." : ".")
                    : "Optional. Filters background chatter, picks buttons faster and checks for prompt injection.",
                placeholder: "Google AI Studio key",
                isSaved: appState.hasGeminiDecisionKey,
                input: $geminiDecisionKeyInput,
                focus: $focusedField,
                field: .geminiDecisionKey,
                entry: SettingsIndex.helperKeys,
                onSave: {
                    cancelPendingKeyVerification()
                    let status = KeychainStore.saveWithStatus(geminiDecisionKeyInput, for: .geminiDecision)
                    if status == errSecSuccess {
                        geminiDecisionKeyInput = ""
                        appState.refreshKeychainStatus()
                        setNote("Gemini Decision 2 key saved.", .helpers)
                        dismissFocus()
                    } else {
                        setNote("Could not save key: \(KeychainStore.describeError(status))", .helpers)
                    }
                },
                onClear: {
                    cancelPendingKeyVerification()
                    KeychainStore.delete(.geminiDecision)
                    appState.refreshKeychainStatus()
                    setNote("Gemini Decision 2 key removed.", .helpers)
                    dismissFocus()
                }
            )
            SettingsKeyRow(
                title: "Jev Turbo",
                detail: appState.hasJevKey
                    ? "On: ~90 ms icon finder, side-talk filter and injection guard" + (appState.jevCallsCount > 0 ? " (\(appState.jevCallsCount) calls)." : ".")
                    : "Optional. Finds unlabeled icons faster, filters side talk and checks for prompt injection.",
                placeholder: "TypeSafe Jev key",
                isSaved: appState.hasJevKey,
                input: $jevKeyInput,
                focus: $focusedField,
                field: .jevKey,
                onSave: {
                    cancelPendingKeyVerification()
                    let status = KeychainStore.saveWithStatus(jevKeyInput, for: .jev)
                    if status == errSecSuccess {
                        jevKeyInput = ""
                        appState.refreshKeychainStatus()
                        setNote("Jev Turbo key saved.", .helpers)
                        dismissFocus()
                    } else {
                        setNote("Could not save key: \(KeychainStore.describeError(status))", .helpers)
                    }
                },
                onClear: {
                    cancelPendingKeyVerification()
                    KeychainStore.delete(.jev)
                    appState.refreshKeychainStatus()
                    setNote("Jev Turbo key removed.", .helpers)
                    dismissFocus()
                }
            )
            keyStatusRow(.helpers)
        } header: {
            Text("Helper keys")
        } footer: {
            Text("Optional keys that make Benson faster and more accurate. Each one stays in your Keychain.")
                .foregroundStyle(.secondary)
        }
    }

    // MARK: - Custom endpoint key handlers

    private func customToggleChanged(_ enabled: Bool) {
        cancelPendingKeyVerification()
        keyStatusNote = ""
        appState.providerChoice = enabled ? .custom : .anthropic
    }

    private func saveCustomKey() {
        let savedKey = customKeyInput.trimmingCharacters(in: .whitespacesAndNewlines)
        let status = KeychainStore.saveWithStatus(savedKey, for: .custom)
        if status == errSecSuccess {
            customKeyInput = ""
            appState.refreshKeychainStatus()
            setNote("Custom key saved.", .custom)
            dismissFocus()
            if !savedKey.isEmpty,
               !appState.customBaseURL.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
                verifySavedKey(savedKey, provider: .custom(baseURL: appState.customBaseURL), context: .custom)
            } else {
                cancelPendingKeyVerification()
            }
        } else {
            cancelPendingKeyVerification()
            setNote("Could not save key: \(KeychainStore.describeError(status))", .custom)
        }
    }

    private func clearCustomKey() {
        cancelPendingKeyVerification()
        KeychainStore.delete(.custom)
        appState.refreshKeychainStatus()
        setNote("Custom key removed.", .custom)
        dismissFocus()
    }

    // MARK: - Verification

    private func cancelPendingKeyVerification() {
        verifyKeyGeneration &+= 1
        isCheckingKey = false
        keyStatusIsProblem = false
    }

    /// Checks a freshly saved key with one read-only request, so a typo or an empty
    /// account shows up now instead of on the first real command.
    private func verifySavedKey(_ key: String, provider: APIKeyValidator.Provider, context: NoteContext) {
        verifyKeyGeneration &+= 1
        let generation = verifyKeyGeneration
        isCheckingKey = true
        keyStatusIsProblem = false
        setNote("Key saved. Checking it…", context)
        Task { @MainActor in
            let result = await APIKeyValidator.validate(provider: provider, key: key)
            guard verifyKeyGeneration == generation else { return }
            isCheckingKey = false
            keyStatusIsProblem = result.isProblem
            setNote(result.note, context)
        }
    }

    private func dismissFocus() {
        focusedField = nil
        SettingsActions.dismissFocus()
    }
}
