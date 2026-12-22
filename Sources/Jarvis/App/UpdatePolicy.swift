import Foundation

/// Where an automatic update stands, as the Updates section shows it.
public enum UpdateStatus: Equatable, Sendable {
    /// Up to date, or nothing found yet.
    case idle
    /// Downloaded and checked. It installs when Benson quits or has been idle for a while.
    case ready(version: String)
    /// The last update failed its signature check. It was thrown away, and no download link is shown for it.
    case refused
    /// This copy cannot update itself (a read-only folder, for example): the download link is shown instead.
    case manual
}

/// When a downloaded update may install and relaunch Benson by itself. Never while it is doing anything.
public enum UpdateInstallPolicy {
    /// How long Benson must have been idle before it relaunches for an update.
    public static let quietSeconds: TimeInterval = 10 * 60

    public struct Activity: Equatable, Sendable {
        /// What Esc twice would stop: a task, a question, speech, the open command bar, a guide or a recording.
        public var work: KeyboardAbortPolicy.Activity
        /// The microphone is open for follow-ups.
        public var isSessionAwake: Bool
        /// A screen watcher is running.
        public var isWatching: Bool
        /// Reminders and timers live in memory, so a relaunch would lose them.
        public var hasScheduledItems: Bool
        /// A voice pack or a model is downloading.
        public var isDownloading: Bool
        /// Settings, setup or the menu bar panel is open.
        public var isWindowOpen: Bool
        /// The Mac is locked or asleep. A fresh launch would not know that and would open the microphone.
        public var isLocked: Bool

        public init(
            work: KeyboardAbortPolicy.Activity,
            isSessionAwake: Bool = false,
            isWatching: Bool = false,
            hasScheduledItems: Bool = false,
            isDownloading: Bool = false,
            isWindowOpen: Bool = false,
            isLocked: Bool = false
        ) {
            self.work = work
            self.isSessionAwake = isSessionAwake
            self.isWatching = isWatching
            self.hasScheduledItems = hasScheduledItems
            self.isDownloading = isDownloading
            self.isWindowOpen = isWindowOpen
            self.isLocked = isLocked
        }
    }

    public static func isIdle(_ activity: Activity) -> Bool {
        !KeyboardAbortPolicy.shouldAct(activity.work)
            && !activity.isSessionAwake
            && !activity.isWatching
            && !activity.hasScheduledItems
            && !activity.isDownloading
            && !activity.isWindowOpen
            && !activity.isLocked
    }
}

/// The question about automatic updates, asked once: in setup, or the first time someone who already did setup runs a
/// version that has it. It counts as asked from the moment it is shown, so closing it is a no and it does not come back.
public enum UpdateQuestion {
    public static let text = "Keep Benson up to date automatically?"
    public static let detail = "Updates are signed and install when you're not using it."
    public static let yes = "Yes, keep it updated"
    public static let no = "No, just tell me"

    static let askedKey = "jarvis.updateQuestionAsked"

    /// Whether the question still has to be asked, and makes sense in this copy.
    public static func isOpen(alreadyAsked: Bool, canUpdateItself: Bool, isOn: Bool) -> Bool {
        !alreadyAsked && canUpdateItself && !isOn
    }

    /// Whether to ask someone who already did setup now: only while Benson does nothing else, and never over an answer.
    public static func shouldAskNow(isOpen: Bool, setupDone: Bool, isIdle: Bool, phase: JarvisPhase, isReplyVisible: Bool) -> Bool {
        isOpen && setupDone && isIdle && phase == .sleeping && !isReplyVisible
    }

    @MainActor static var isOpen: Bool {
        isOpen(
            alreadyAsked: UserDefaults.standard.bool(forKey: askedKey),
            canUpdateItself: AppUpdater.isConfigured(Bundle.main.infoDictionary),
            isOn: AppState.shared.updatesAutomatically
        )
    }

    @MainActor static func markAsked() { UserDefaults.standard.set(true, forKey: askedKey) }
}

/// How long Benson has been idle without a break. Anything it does starts the count again.
public struct UpdateQuietClock: Sendable {
    private var quietSince: Date?

    public init() {}

    public mutating func noteActivity() { quietSince = nil }

    /// Records one look at Benson. True once it has been idle at every look for `seconds`.
    public mutating func isQuiet(idle: Bool, now: Date, for seconds: TimeInterval) -> Bool {
        guard idle else {
            quietSince = nil
            return false
        }
        // A clock set back must not leave the start in the future.
        guard let since = quietSince, since <= now else {
            quietSince = now
            return seconds <= 0
        }
        return now.timeIntervalSince(since) >= seconds
    }
}

/// The wording of the Updates section.
public enum UpdateText {
    public static let switchTitle = "Update automatically"
    public static let switchDetail = "Downloads new releases from GitHub and installs them when you quit, or when Benson has been idle for a while. Never while it is listening or working."

    public static func statusTitle(_ status: UpdateStatus, automatic: Bool) -> String {
        guard automatic else { return "Update check" }
        switch status {
        case .ready(let version): return "Benson \(version) is ready"
        case .refused: return "Update refused"
        case .idle, .manual: return "Update check"
        }
    }

    public static func statusDetail(_ status: UpdateStatus, automatic: Bool) -> String {
        guard automatic else { return "Benson looks for a newer release once a day and tells you here. It installs nothing." }
        switch status {
        case .ready: return "It installs when you quit, or when Benson has been idle for a while."
        case .refused: return "The last update did not pass its signature check, so Benson did not install it."
        case .manual: return "This copy of Benson cannot update itself. New releases are shown here with a link."
        case .idle: return "Benson looks for a newer release once a day."
        }
    }
}
