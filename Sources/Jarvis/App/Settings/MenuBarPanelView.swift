import AppKit
import AVFoundation
import SwiftUI

/// The menu bar popover, laid out like Apple's own menu bar extras (the Wi-Fi menu): a bold
/// "Benson" header with the listening switch, plain sections with small grey headers and thin
/// separators, and menu-item rows at the bottom with their shortcuts in grey. Its only controls
/// are the listening switch, effort and the model; everything else opens Settings. Which rows
/// appear is decided in `MenuBarPanelContent`.
public struct MenuBarPanelView: View {
    @ObservedObject var appState: AppState
    @ObservedObject private var planUsage = ClaudePlanUsage.shared
    @StateObject private var keyboard = MenuBarPanelKeyboard()
    private let onOpenNotchBar: (() -> Void)?
    private let onOpenSettings: ((SettingsPage?) -> Void)?
    private let onRerunSetup: (() -> Void)?
    private let onQuit: (() -> Void)?

    public init(
        appState: AppState = .shared,
        onOpenNotchBar: (() -> Void)? = nil,
        onOpenSettings: ((SettingsPage?) -> Void)? = nil,
        onRerunSetup: (() -> Void)? = nil,
        onQuit: (() -> Void)? = nil
    ) {
        self.appState = appState
        self.onOpenNotchBar = onOpenNotchBar
        self.onOpenSettings = onOpenSettings
        self.onRerunSetup = onRerunSetup
        self.onQuit = onQuit
    }

    static let width: CGFloat = 300

    /// Snapshot renders only: the row drawn highlighted, to check the hover look.
    static var snapshotHighlight: MenuBarPanelRow?

    public var body: some View {
        let content = MenuBarPanelContent(inputs)
        VStack(alignment: .leading, spacing: 0) {
            header(content)

            if !content.alerts.isEmpty {
                PanelSeparator()
                ForEach(content.alerts, id: \.self) { alert in
                    alertRow(alert)
                }
            }

            if let setup = content.setup {
                PanelSeparator()
                setupSection(setup)
            }

            if let session = content.session {
                PanelSeparator()
                sessionSection(session)
            }

            if let controls = content.controls {
                PanelSeparator()
                effortSection(controls.effort)
                PanelSeparator()
                modelSection(controls.model)
            }

            PanelSeparator()
            menuItems(content)
        }
        .padding(.top, 10)
        .padding(.bottom, 5)
        .frame(width: Self.width, alignment: .leading)
        .fixedSize(horizontal: false, vertical: true)
        .background(PanelWindowReader(keyboard: keyboard))
        .environmentObject(keyboard)
        .onAppear {
            if appState.providerChoice == .claudePlan { ClaudePlanUsage.shared.refresh() }
            keyboard.rows = content.interactiveRows
            keyboard.perform = { row in perform(row) }
            keyboard.adjustEffort = { step in stepEffort(by: step) }
            keyboard.close = { PopoverMetricsState.shared.onRequestCloseSettingsPopover?() }
            keyboard.installMonitor()
            if SettingsActions.isRenderingSnapshot {
                keyboard.highlighted = Self.snapshotHighlight
            }
            SettingsActions.refreshOnOpen(appState)
        }
        .onChange(of: content.interactiveRows) { _, rows in
            keyboard.rows = rows
        }
        .onChange(of: appState.isWakeListeningEnabled) { _, enabled in
            SettingsActions.wakeListeningChanged(enabled, appState: appState)
        }
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in
            SettingsActions.refreshPermissions(appState)
        }
        .onReceive(NotificationCenter.default.publisher(for: .bensonSettingsPopoverClosed)) { _ in
            keyboard.highlighted = nil
        }
        .task {
            while !Task.isCancelled {
                try? await Task.sleep(nanoseconds: 1_500_000_000)
                if SettingsActions.hasMissingPermission(appState) {
                    SettingsActions.refreshPermissions(appState)
                }
            }
        }
    }

    // MARK: - Inputs

    private var inputs: MenuBarPanelInputs {
        let micStatus = AVCaptureDevice.authorizationStatus(for: .audio)
        var input = MenuBarPanelInputs()
        input.isListeningEnabled = appState.isWakeListeningEnabled
        input.hasMicPermission = appState.permissions.microphone
        input.isMicAccessDenied = micStatus == .denied || micStatus == .restricted
        input.micFailureNote = appState.micFailureNote
        input.isPausedForLock = appState.isListeningPausedForLock
        input.isOpenMicHeldForMedia = appState.isOpenMicHeldForMedia
        input.phase = appState.phase
        input.isSessionAwake = appState.isSessionAwake
        input.errorLabel = appState.errorPillLabel
        input.wakePhrase = WakePhraseChoice.displayName(forPreset: appState.wakeWord.lowercased())
        input.isSetupNeeded = SettingsActions.isSetupNeeded(appState)
        input.hasModel = SettingsActions.hasConfiguredModel(appState)
        input.hasAccessibility = appState.permissions.accessibility
        input.hasScreenRecording = appState.permissions.screenRecording
        input.hasCompletedOnboarding = appState.hasCompletedOnboarding
        input.canContinueSetup = onRerunSetup != nil
        input.canTryDemo = SettingsActions.canTryDemo(appState)
        input.sessionTurnCount = appState.sessionTurnCount
        input.hasDrawings = !appState.drawings.isEmpty
        input.watcherSummary = appState.activeWatcherSummary
        input.currentTaskCommand = appState.recentHeardCommand()
        input.lastHeardCommandAt = appState.lastHeardCommandAt
        input.lastError = appState.lastErrorSummary
        input.lastErrorAt = appState.lastErrorAt
        input.updateTag = appState.availableUpdateTag
        let monthly = appState.monthlyUsageStats
        input.hasMonthlyUsage = monthly.totalInputTokens > 0 || monthly.totalCachedReadTokens > 0 || monthly.totalEstimatedUSD > 0
        input.monthlySpendUSD = monthly.totalEstimatedUSD
        input.sessionSpendUSD = appState.usageStats.totalEstimatedUSD
        input.commandBarShortcut = appState.commandShortcut.name == nil ? nil : appState.notchBarHotkey.menuGlyphs
        input.hasCommandBar = onOpenNotchBar != nil
        input.effort = SimpleEffortLevel(effort: appState.reasoningEffort)
        input.providerChoice = appState.providerChoice
        input.hasAnthropicKey = appState.hasAnthropicKey
        input.hasOpenAIKey = appState.hasOpenAIKey
        input.hasOpenRouterKey = appState.hasOpenRouterKey
        input.hasClaudeCode = appState.hasClaudeCode
        input.claudePlanModelID = appState.claudePlanModelID
        input.planUsage = planUsage.snapshot
        input.hasCustomKey = appState.hasCustomKey
        input.anthropicModelID = appState.anthropicFastModel
        input.openAIModelID = appState.openAIFastModel
        input.openRouterModelID = appState.openRouterModelID
        input.customBaseURL = appState.customBaseURL
        input.customModelID = appState.customModelID
        input.now = Date()
        return input
    }

    // MARK: - Actions

    /// What each row does. These are the same calls the earlier panel's buttons made.
    private func perform(_ row: MenuBarPanelRow) {
        switch row {
        case .alert(let alert):
            switch alert {
            case .micBlocked:
                SettingsActions.openSystemSettings(.microphone)
                SettingsActions.refreshPermissions(appState)
            case .micFailed:
                WakeAndSTTManager.shared.retryMicrophone()
            case .permissionsStale:
                onOpenSettings?(.permissions)
            case .update:
                NSWorkspace.shared.open(UpdateChecker.releasesPageURL)
            case .pausedForLock, .mediaHoldsOpenMic:
                break
            }
        case .setupModel:
            onOpenSettings?(.modelAndKeys)
        case .setupAccessibility:
            SettingsActions.requestAccessibility(appState)
        case .setupScreenRecording:
            SettingsActions.requestScreenRecording(appState)
        case .continueSetup:
            onRerunSetup?()
        case .tryDemo:
            SettingsActions.tryDemo(appState)
        case .stop:
            JarvisOrchestrator.shared.emergencyStop()
        case .newSession:
            JarvisOrchestrator.shared.clearSession(showConfirmation: true)
        case .clearDrawings:
            appState.clearDrawings()
        case .cancelWatcher:
            LocalWatcherManager.shared.cancelAll()
        case .effort:
            break
        case .model:
            guard let model = MenuBarPanelContent(inputs).controls?.model else { return }
            if model.status == .ready {
                showModelMenu(model)
            } else {
                onOpenSettings?(.modelAndKeys)
            }
        case .commandBar:
            onOpenNotchBar?()
        case .activity:
            onOpenSettings?(.activity)
        case .settings:
            onOpenSettings?(nil)
        case .quit:
            SettingsActions.quit(onQuit)
        }
    }

    /// The same binding as the Effort control on Settings > Model & Keys.
    private var effortBinding: Binding<SimpleEffortLevel> {
        Binding(
            get: { SimpleEffortLevel(effort: appState.reasoningEffort) },
            set: { appState.reasoningEffort = $0.effort }
        )
    }

    private func stepEffort(by step: Int) {
        let current = SimpleEffortLevel(effort: appState.reasoningEffort)
        let next = current.stepped(by: step)
        if next != current {
            appState.reasoningEffort = next.effort
        }
    }

    /// The model menu: the current model ticked, the recommended one when it differs, and
    /// More Models… for the full list in Settings.
    private func showModelMenu(_ model: MenuBarPanelContent.Model) {
        guard let anchor = keyboard.modelAnchor else {
            onOpenSettings?(.modelAndKeys)
            return
        }
        let actions = PanelMenuActions()
        let menu = NSMenu()
        menu.autoenablesItems = false
        menu.addItem(.sectionHeader(title: model.place))
        for choice in model.choices {
            let title = choice.note.map { "\(choice.name) (\($0))" } ?? choice.name
            let item = actions.item(title, state: choice.isCurrent ? .on : .off) { [appState] in
                if !choice.isCurrent, model.provider == .claudePlan {
                    appState.claudePlanModelID = choice.id
                    return
                }
                guard !choice.isCurrent, model.provider == .openRouter else { return }
                appState.openRouterModelID = choice.id
            }
            item.toolTip = choice.id
            menu.addItem(item)
        }
        menu.addItem(.separator())
        menu.addItem(actions.item("More Models\u{2026}") { [onOpenSettings] in
            onOpenSettings?(.modelAndKeys)
        })
        keyboard.menuActions = actions
        menu.popUp(positioning: nil, at: NSPoint(x: PanelMetrics.highlightInset, y: -4), in: anchor)
    }

    // MARK: - Header

    private func header(_ content: MenuBarPanelContent) -> some View {
        HStack(alignment: .center, spacing: 8) {
            VStack(alignment: .leading, spacing: 1) {
                Text("Benson")
                    .font(.system(size: 13, weight: .bold))
                Text(content.statusLine)
                    .font(.system(size: 11))
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
                    .truncationMode(.tail)
            }
            .accessibilityElement(children: .combine)
            .accessibilityAddTraits(.isHeader)

            Spacer(minLength: 8)

            Toggle("Listening", isOn: $appState.isWakeListeningEnabled)
                .toggleStyle(.switch)
                .labelsHidden()
                .controlSize(.small)
                .accessibilityLabel("Listening")
                .accessibilityHint("Turns the microphone and wake word on or off")
                .help("Turn the microphone and wake word on or off. Benson remembers this after a restart.")
        }
        .padding(.horizontal, PanelMetrics.contentInset)
        .padding(.bottom, 4)
    }

    // MARK: - Alerts

    @ViewBuilder
    private func alertRow(_ alert: MenuBarPanelAlert) -> some View {
        let icon = PanelIcon(symbol: alert.symbol, tone: alert.tone.iconTone)
        if alert.isActionable {
            PanelActionRow(
                row: .alert(alert),
                icon: icon,
                title: alert.title,
                titleLines: 2,
                subtitle: alert.subtitle,
                subtitleLines: 2,
                trailing: alert.actionTitle.map { .text($0) } ?? .chevron,
                help: alert.help,
                accessibilityHint: alert.accessibilityHint
            ) { perform(.alert(alert)) }
        } else {
            PanelInfoRow(icon: icon, title: alert.title, subtitle: alert.subtitle, subtitleLines: 2)
        }
    }

    // MARK: - Setup

    private func setupSection(_ setup: MenuBarPanelContent.Setup) -> some View {
        VStack(alignment: .leading, spacing: 0) {
            PanelSectionHeader(title: "Finish Setting Up")
            setupStep(.setupModel, symbol: "cpu", title: "Connect a model", action: "Add Key", done: setup.hasModel)
            setupStep(.setupAccessibility, symbol: "accessibility", title: "Accessibility", action: "Allow", done: setup.hasAccessibility)
            setupStep(.setupScreenRecording, symbol: "rectangle.dashed.badge.record", title: "Screen Recording", action: "Allow", done: setup.hasScreenRecording)
            PanelActionRow(
                row: .continueSetup,
                icon: PanelIcon(symbol: "arrow.right", tone: .accent),
                title: "Continue Setup\u{2026}",
                isEnabled: setup.canContinue,
                accessibilityHint: "Opens the setup window"
            ) { perform(.continueSetup) }
            PanelActionRow(
                row: .tryDemo,
                icon: PanelIcon(symbol: "play.fill", tone: .neutral),
                title: "Try Demo",
                isEnabled: setup.canTryDemo,
                help: "Preview the orb, drawings and reply card offline. No key or permissions needed.",
                accessibilityHint: "Plays a short offline preview"
            ) { perform(.tryDemo) }
        }
    }

    @ViewBuilder
    private func setupStep(_ row: MenuBarPanelRow, symbol: String, title: String, action: String, done: Bool) -> some View {
        if done {
            PanelInfoRow(
                icon: PanelIcon(symbol: symbol, tone: .accent),
                title: title,
                trailing: .checkmark,
                accessibilityLabel: "\(title), done"
            )
        } else {
            PanelActionRow(
                row: row,
                icon: PanelIcon(symbol: symbol, tone: .neutral),
                title: title,
                trailing: .text(action),
                accessibilityLabel: "\(action): \(title)"
            ) { perform(row) }
        }
    }

    // MARK: - Session

    private func sessionSection(_ session: MenuBarPanelContent.Session) -> some View {
        VStack(alignment: .leading, spacing: 0) {
            PanelSectionHeader(title: "Session")
            if session.showsStop {
                PanelActionRow(
                    row: .stop,
                    icon: PanelIcon(symbol: "stop.fill", tone: .danger),
                    title: "Stop",
                    help: "Stop what Benson is doing",
                    accessibilityHint: "Stops what Benson is doing"
                ) { perform(.stop) }
            }
            PanelActionRow(
                row: .newSession,
                icon: PanelIcon(symbol: "bubble.left.and.bubble.right.fill", tone: session.hasHistory ? .accent : .neutral),
                title: session.stateLabel,
                trailing: .text("New Session"),
                help: "Clear the conversation and start fresh (or say \u{201C}new session\u{201D})",
                accessibilityLabel: "New Session",
                accessibilityValue: session.stateLabel,
                accessibilityHint: "Clears the conversation and starts fresh"
            ) { perform(.newSession) }
            if session.showsClearDrawings {
                PanelActionRow(
                    row: .clearDrawings,
                    icon: PanelIcon(symbol: "scribble", tone: .neutral),
                    title: "Clear Drawings",
                    help: "Remove Benson\u{2019}s drawings from the screen"
                ) { perform(.clearDrawings) }
            }
            if let watcher = session.watcherSummary {
                PanelActionRow(
                    row: .cancelWatcher,
                    icon: PanelIcon(symbol: "eye.fill", tone: .accent),
                    title: watcher,
                    trailing: .text("Cancel"),
                    help: "Stop watching the screen",
                    accessibilityLabel: "Cancel screen watcher",
                    accessibilityValue: watcher
                ) { perform(.cancelWatcher) }
            }
        }
    }

    // MARK: - Effort and model

    private func effortSection(_ effort: SimpleEffortLevel) -> some View {
        VStack(alignment: .leading, spacing: 0) {
            PanelSectionHeader(title: "Effort")
            PanelEffortRow(selection: effortBinding, detail: effort.detail)
        }
    }

    private func modelSection(_ model: MenuBarPanelContent.Model) -> some View {
        VStack(alignment: .leading, spacing: 0) {
            PanelSectionHeader(title: "Model")
            PanelActionRow(
                row: .model,
                icon: model.status == .ready
                    ? PanelIcon(symbol: model.place == "Local" ? "desktopcomputer" : "cpu", tone: .accent)
                    : PanelIcon(symbol: "key.fill", tone: .warning),
                title: model.title,
                subtitle: model.statusLabel,
                trailing: model.actionTitle.map { .text($0) } ?? .popUp,
                help: model.status == .ready ? "Choose a model" : "Open Model & Keys in Settings",
                accessibilityLabel: "Model",
                accessibilityValue: [model.title, model.statusLabel].compactMap { $0 }.joined(separator: ", "),
                accessibilityHint: model.status == .ready ? "Shows the models you can switch to" : "Opens Model & Keys in Settings"
            ) { perform(.model) }
            .background(PanelAnchorReader(keyboard: keyboard))
        }
    }

    // MARK: - Menu items

    private func menuItems(_ content: MenuBarPanelContent) -> some View {
        VStack(alignment: .leading, spacing: 0) {
            if content.hasCommandBar {
                PanelActionRow(
                    row: .commandBar,
                    title: "Command Bar",
                    trailing: content.commandBarShortcut.map { .shortcut($0) } ?? .none,
                    help: content.commandBarShortcut.map { "Open the command bar (\($0))" } ?? "Open the command bar",
                    accessibilityLabel: "Open command bar"
                ) { perform(.commandBar) }
            }
            PanelActionRow(
                row: .activity,
                title: "Activity\u{2026}",
                trailing: content.spendLabel.map { .text($0) } ?? .none,
                help: content.spendHelp ?? "Open the activity log in Settings",
                accessibilityValue: content.spendLabel.map { "Spent \($0)" },
                accessibilityHint: "Opens the activity log in Settings"
            ) { perform(.activity) }
            PanelActionRow(
                row: .settings,
                title: "Settings\u{2026}",
                trailing: .shortcut("\u{2318},"),
                help: "Open Benson Settings"
            ) { perform(.settings) }
            .keyboardShortcut(",", modifiers: .command)
            PanelActionRow(
                row: .quit,
                title: "Quit Benson",
                trailing: .shortcut("\u{2318}Q"),
                help: "Quit Benson completely"
            ) { perform(.quit) }
            .keyboardShortcut("q", modifiers: .command)
        }
    }
}

// MARK: - Metrics

private enum PanelMetrics {
    /// Where text starts, measured from the panel edge (the highlight starts at `highlightInset`).
    static let contentInset: CGFloat = 14
    static let highlightInset: CGFloat = 5
    static let plainRowHeight: CGFloat = 22
    static let iconRowHeight: CGFloat = 26
    static let iconSize: CGFloat = 22
    static let cornerRadius: CGFloat = 6
}

// MARK: - Keyboard

/// One highlight shared by the mouse and the keyboard, the way NSMenu works: hovering a row or
/// pressing the arrow keys moves it, Return runs the highlighted row, Left and Right change the
/// effort while it is highlighted, and Esc closes the panel.
@MainActor
final class MenuBarPanelKeyboard: ObservableObject {
    @Published var highlighted: MenuBarPanelRow?
    var rows: [MenuBarPanelRow] = [] {
        didSet {
            if let highlighted, !rows.contains(highlighted) {
                self.highlighted = nil
            }
        }
    }
    var perform: ((MenuBarPanelRow) -> Void)?
    var adjustEffort: ((Int) -> Void)?
    var close: (() -> Void)?
    weak var window: NSWindow?
    /// The model row's view, so its menu opens under it.
    weak var modelAnchor: NSView?
    /// Keeps the open model menu's item targets alive.
    var menuActions: AnyObject?
    nonisolated(unsafe) private var monitor: Any?

    func installMonitor() {
        guard monitor == nil else { return }
        monitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [weak self] event in
            let handled = MainActor.assumeIsolated { self?.handle(event) ?? false }
            return handled ? nil : event
        }
    }

    deinit {
        if let monitor {
            NSEvent.removeMonitor(monitor)
        }
    }

    enum Key { case up, down, left, right, activate, cancel }

    /// Handles a key aimed at the panel's window. Returns false for keys the panel leaves alone.
    private func handle(_ event: NSEvent) -> Bool {
        guard let window, event.window === window, window.isVisible else { return false }
        guard event.modifierFlags.intersection([.command, .control, .option]).isEmpty else { return false }
        let key: Key
        switch event.keyCode {
        case 125: key = .down
        case 126: key = .up
        case 123: key = .left
        case 124: key = .right
        case 36, 76: key = .activate
        case 53: key = .cancel
        default: return false
        }
        return handle(key)
    }

    @discardableResult
    func handle(_ key: Key) -> Bool {
        switch key {
        case .up, .down:
            highlighted = Self.moved(from: highlighted, in: rows, by: key == .down ? 1 : -1)
            return true
        case .left, .right:
            guard highlighted == .effort, let adjustEffort else { return false }
            adjustEffort(key == .right ? 1 : -1)
            return true
        case .activate:
            guard let highlighted else { return false }
            perform?(highlighted)
            return true
        case .cancel:
            guard let close else { return false }
            highlighted = nil
            close()
            return true
        }
    }

    /// The next row up or down, wrapping at the ends like a menu. With nothing highlighted, Down
    /// picks the first row and Up the last.
    static func moved(from current: MenuBarPanelRow?, in rows: [MenuBarPanelRow], by step: Int) -> MenuBarPanelRow? {
        guard !rows.isEmpty else { return nil }
        guard let current, let index = rows.firstIndex(of: current) else {
            return step > 0 ? rows.first : rows.last
        }
        let next = (index + step + rows.count) % rows.count
        return rows[next]
    }
}

/// Reports the window the panel is in, so the key monitor only reacts to the panel's own keys.
private struct PanelWindowReader: NSViewRepresentable {
    let keyboard: MenuBarPanelKeyboard

    func makeNSView(context: Context) -> NSView {
        let view = ReportingView()
        view.keyboard = keyboard
        return view
    }

    func updateNSView(_ nsView: NSView, context: Context) {
        (nsView as? ReportingView)?.keyboard = keyboard
        keyboard.window = nsView.window
    }

    final class ReportingView: NSView {
        weak var keyboard: MenuBarPanelKeyboard?

        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            keyboard?.window = window
        }
    }
}

/// Gives the model menu a view to open under.
private struct PanelAnchorReader: NSViewRepresentable {
    let keyboard: MenuBarPanelKeyboard

    func makeNSView(context: Context) -> NSView {
        let view = NSView()
        keyboard.modelAnchor = view
        return view
    }

    func updateNSView(_ nsView: NSView, context: Context) {
        keyboard.modelAnchor = nsView
    }
}

/// Targets for the model menu's items.
@MainActor
private final class PanelMenuActions: NSObject {
    private var actions: [() -> Void] = []

    func item(_ title: String, state: NSControl.StateValue = .off, action: @escaping () -> Void) -> NSMenuItem {
        let item = NSMenuItem(title: title, action: #selector(run(_:)), keyEquivalent: "")
        item.target = self
        item.tag = actions.count
        item.state = state
        actions.append(action)
        return item
    }

    @objc private func run(_ sender: NSMenuItem) {
        guard actions.indices.contains(sender.tag) else { return }
        actions[sender.tag]()
    }
}

// MARK: - Row parts

/// An SF Symbol in a small filled circle, like the network rows in the Wi-Fi menu.
private struct PanelIcon: Equatable {
    enum Tone: Equatable { case neutral, accent, warning, danger }
    let symbol: String
    let tone: Tone
}

private extension MenuBarPanelAlert.Tone {
    var iconTone: PanelIcon.Tone {
        switch self {
        case .warning: return .warning
        case .info: return .neutral
        case .accent: return .accent
        }
    }
}

private struct PanelIconCircle: View {
    let icon: PanelIcon
    @Environment(\.colorScheme) private var colorScheme
    @Environment(\.isEnabled) private var isEnabled

    var body: some View {
        Image(systemName: icon.symbol)
            .font(.system(size: 10.5, weight: .semibold))
            .foregroundStyle(glyph)
            .frame(width: PanelMetrics.iconSize, height: PanelMetrics.iconSize)
            .background(Circle().fill(fill))
            .opacity(isEnabled ? 1 : 0.5)
            .accessibilityHidden(true)
    }

    private var fill: Color {
        switch icon.tone {
        case .neutral: return Color.primary.opacity(colorScheme == .dark ? 0.16 : 0.09)
        case .accent: return .accentColor
        case .warning: return Color(nsColor: .systemOrange)
        case .danger: return Color(nsColor: .systemRed)
        }
    }

    private var glyph: Color {
        icon.tone == .neutral ? Color.primary.opacity(0.8) : .white
    }
}

/// What sits at the end of a row.
private enum PanelTrailing: Equatable {
    case none
    /// A word or value in grey ("Allow", "New Session", "$0.57 in 30 days").
    case text(String)
    /// A key equivalent in grey, like NSMenu ("⌘,").
    case shortcut(String)
    case chevron
    /// Opens a menu of choices, like a pop-up button.
    case popUp
    case checkmark
}

/// The rounded fill behind a highlighted row.
private struct PanelHighlight: View {
    let isHighlighted: Bool
    var isPressed = false
    @Environment(\.colorScheme) private var colorScheme

    var body: some View {
        let base = colorScheme == .dark ? 0.12 : 0.085
        RoundedRectangle(cornerRadius: PanelMetrics.cornerRadius, style: .continuous)
            .fill(Color.primary.opacity(isHighlighted || isPressed ? (isPressed ? base + 0.06 : base) : 0))
    }
}

/// The shared row layout: an optional icon circle, a title with an optional grey line under it,
/// and something at the end. The highlight is a rounded fill inset from the panel edges.
private struct PanelRowLabel: View {
    var icon: PanelIcon? = nil
    let title: String
    var titleLines: Int = 1
    var subtitle: String? = nil
    var subtitleLines: Int = 1
    var trailing: PanelTrailing = .none
    var isHighlighted = false
    @Environment(\.isEnabled) private var isEnabled
    @Environment(\.panelRowPressed) private var isPressed

    var body: some View {
        HStack(alignment: isMultiline ? .top : .center, spacing: 8) {
            if let icon {
                PanelIconCircle(icon: icon)
            }
            VStack(alignment: .leading, spacing: 1) {
                Text(title)
                    .font(.system(size: 13))
                    .foregroundStyle(isEnabled ? Color.primary : Color.secondary.opacity(0.7))
                    .lineLimit(titleLines)
                    .truncationMode(.tail)
                    .fixedSize(horizontal: false, vertical: true)
                if let subtitle, !subtitle.isEmpty {
                    Text(subtitle)
                        .font(.system(size: 11))
                        .foregroundStyle(.secondary)
                        .lineLimit(subtitleLines)
                        .truncationMode(.tail)
                        .fixedSize(horizontal: false, vertical: true)
                }
            }
            // Centre a single title line on the icon; longer text starts level with it.
            .padding(.top, isMultiline && icon != nil ? 3 : 0)
            Spacer(minLength: 8)
            trailingView
                .padding(.top, isMultiline && icon != nil ? 3 : 0)
        }
        .padding(.horizontal, PanelMetrics.contentInset - PanelMetrics.highlightInset)
        .padding(.vertical, icon == nil ? 3 : 2)
        .frame(maxWidth: .infinity, minHeight: icon == nil ? PanelMetrics.plainRowHeight : PanelMetrics.iconRowHeight, alignment: .leading)
        .background(PanelHighlight(isHighlighted: isEnabled && isHighlighted, isPressed: isEnabled && isPressed))
        .contentShape(Rectangle())
        .padding(.horizontal, PanelMetrics.highlightInset)
    }

    private var isMultiline: Bool {
        subtitle != nil || titleLines > 1
    }

    @ViewBuilder
    private var trailingView: some View {
        switch trailing {
        case .none:
            EmptyView()
        case .text(let text), .shortcut(let text):
            Text(text)
                .font(.system(size: 13))
                .foregroundStyle(.secondary)
                .lineLimit(1)
                .layoutPriority(1)
        case .chevron:
            Image(systemName: "chevron.right")
                .font(.system(size: 11, weight: .semibold))
                .foregroundStyle(.tertiary)
        case .popUp:
            Image(systemName: "chevron.up.chevron.down")
                .font(.system(size: 10, weight: .semibold))
                .foregroundStyle(.tertiary)
        case .checkmark:
            Image(systemName: "checkmark")
                .font(.system(size: 12, weight: .semibold))
                .foregroundStyle(Color.accentColor)
        }
    }
}

/// A clickable row: highlights on hover or arrow keys, runs its action on click or Return.
private struct PanelActionRow: View {
    let row: MenuBarPanelRow
    var icon: PanelIcon? = nil
    let title: String
    var titleLines: Int = 1
    var subtitle: String? = nil
    var subtitleLines: Int = 1
    var trailing: PanelTrailing = .none
    var isEnabled: Bool = true
    var help: String? = nil
    var accessibilityLabel: String? = nil
    var accessibilityValue: String? = nil
    var accessibilityHint: String? = nil
    let action: () -> Void
    @EnvironmentObject private var keyboard: MenuBarPanelKeyboard

    var body: some View {
        Button(action: action) {
            PanelRowLabel(
                icon: icon,
                title: title,
                titleLines: titleLines,
                subtitle: subtitle,
                subtitleLines: subtitleLines,
                trailing: trailing,
                isHighlighted: keyboard.highlighted == row
            )
        }
        .buttonStyle(PanelRowButtonStyle())
        .disabled(!isEnabled)
        .onHover { inside in
            if inside, isEnabled {
                keyboard.highlighted = row
            } else if keyboard.highlighted == row {
                keyboard.highlighted = nil
            }
        }
        .help(help ?? "")
        .accessibilityLabel(accessibilityLabel ?? title)
        .accessibilityValue(accessibilityValue ?? subtitle ?? trailingValue ?? "")
        .accessibilityHint(accessibilityHint ?? "")
    }

    private var trailingValue: String? {
        switch trailing {
        case .text(let text) where accessibilityLabel == nil: return text
        case .shortcut(let text): return text
        default: return nil
        }
    }
}

/// Tells the row label the mouse is down, so it draws a slightly darker highlight.
private struct PanelRowButtonStyle: ButtonStyle {
    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .environment(\.panelRowPressed, configuration.isPressed)
    }
}

private struct PanelRowPressedKey: EnvironmentKey {
    static let defaultValue = false
}

private extension EnvironmentValues {
    var panelRowPressed: Bool {
        get { self[PanelRowPressedKey.self] }
        set { self[PanelRowPressedKey.self] = newValue }
    }
}

/// A row that only shows something (a done setup step, an information alert).
private struct PanelInfoRow: View {
    var icon: PanelIcon? = nil
    let title: String
    var titleLines: Int = 1
    var subtitle: String? = nil
    var subtitleLines: Int = 1
    var trailing: PanelTrailing = .none
    var accessibilityLabel: String? = nil

    var body: some View {
        PanelRowLabel(
            icon: icon,
            title: title,
            titleLines: titleLines,
            subtitle: subtitle,
            subtitleLines: subtitleLines,
            trailing: trailing
        )
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(accessibilityLabel ?? [title, subtitle].compactMap { $0 }.joined(separator: ", "))
    }
}

/// Fast / Balanced / Thorough as a compact segmented control with the choice explained under
/// it, the way Control Center embeds a control in a module.
private struct PanelEffortRow: View {
    @Binding var selection: SimpleEffortLevel
    let detail: String
    @EnvironmentObject private var keyboard: MenuBarPanelKeyboard

    var body: some View {
        VStack(alignment: .leading, spacing: 5) {
            PanelSegmentedControl(selection: $selection)
                .frame(maxWidth: .infinity)

            Text(detail)
                .font(.system(size: 11))
                .foregroundStyle(.secondary)
                .lineLimit(2)
                .fixedSize(horizontal: false, vertical: true)
                .accessibilityHidden(true)
        }
        .padding(.horizontal, PanelMetrics.contentInset - PanelMetrics.highlightInset)
        .padding(.vertical, 4)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(PanelHighlight(isHighlighted: keyboard.highlighted == .effort))
        .padding(.horizontal, PanelMetrics.highlightInset)
        .help("How hard the model thinks before acting. You can also say it. The exact level is in Settings > Model & Keys.")
    }
}

/// A small segmented control whose segments share the full row width, like the controls
/// Control Center embeds in its modules. SwiftUI's segmented picker keeps its own width.
private struct PanelSegmentedControl: NSViewRepresentable {
    @Binding var selection: SimpleEffortLevel

    func makeCoordinator() -> Coordinator {
        Coordinator(selection: $selection)
    }

    func makeNSView(context: Context) -> NSSegmentedControl {
        let control = NSSegmentedControl(
            labels: SimpleEffortLevel.allCases.map(\.displayName),
            trackingMode: .selectOne,
            target: context.coordinator,
            action: #selector(Coordinator.changed(_:))
        )
        control.segmentDistribution = .fillEqually
        control.controlSize = .small
        control.font = .systemFont(ofSize: NSFont.systemFontSize(for: .small))
        control.setAccessibilityLabel("Effort")
        control.setAccessibilityHelp("How hard the model thinks before acting")
        control.setContentHuggingPriority(.defaultLow, for: .horizontal)
        return control
    }

    func updateNSView(_ control: NSSegmentedControl, context: Context) {
        context.coordinator.selection = $selection
        let index = SimpleEffortLevel.allCases.firstIndex(of: selection) ?? 0
        if control.selectedSegment != index {
            control.selectedSegment = index
        }
    }

    func sizeThatFits(_ proposal: ProposedViewSize, nsView: NSSegmentedControl, context: Context) -> CGSize? {
        CGSize(width: proposal.width ?? nsView.intrinsicContentSize.width, height: nsView.intrinsicContentSize.height)
    }

    @MainActor
    final class Coordinator: NSObject {
        var selection: Binding<SimpleEffortLevel>

        init(selection: Binding<SimpleEffortLevel>) {
            self.selection = selection
        }

        @objc func changed(_ sender: NSSegmentedControl) {
            let all = SimpleEffortLevel.allCases
            guard all.indices.contains(sender.selectedSegment) else { return }
            selection.wrappedValue = all[sender.selectedSegment]
        }
    }
}

/// A small grey section title, like "Known Network" in the Wi-Fi menu.
private struct PanelSectionHeader: View {
    let title: String

    var body: some View {
        Text(title)
            .font(.system(size: 11, weight: .semibold))
            .foregroundStyle(.secondary)
            .padding(.horizontal, PanelMetrics.contentInset)
            .padding(.top, 2)
            .padding(.bottom, 3)
            .accessibilityAddTraits(.isHeader)
    }
}

/// The thin line between sections.
private struct PanelSeparator: View {
    var body: some View {
        Divider()
            .padding(.horizontal, PanelMetrics.contentInset)
            .padding(.vertical, 5)
            .accessibilityHidden(true)
    }
}
