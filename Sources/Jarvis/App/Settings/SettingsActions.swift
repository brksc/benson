import AppKit
import AVFoundation
import Speech

public extension Notification.Name {
    /// Posted when the Settings window closes, so typed key fields and pending checks are cleared.
    static let bensonSettingsWindowClosed = Notification.Name("com.kenveroworks.benson.settingsWindowClosed")
}

/// Actions shared by the menu bar panel and the Settings window. Each one does exactly what the
/// single Settings popover used to do, so moving a control between the two never changes behavior.
@MainActor
enum SettingsActions {
    /// Set only while rendering snapshot images of the settings UI: the refreshes below then leave
    /// the sample state alone instead of reading this Mac's Keychain, permissions and microphone.
    static var isRenderingSnapshot = false

    // MARK: System Settings links

    enum PrivacyPane: String {
        case microphone = "Privacy_Microphone"
        case speechRecognition = "Privacy_SpeechRecognition"
        case accessibility = "Privacy_Accessibility"
        case screenRecording = "Privacy_ScreenCapture"
        case inputMonitoring = "Privacy_ListenEvent"

        var url: URL? {
            URL(string: "x-apple.systempreferences:com.apple.preference.security?\(rawValue)")
        }
    }

    static func openSystemSettings(_ pane: PrivacyPane) {
        if let url = pane.url {
            NSWorkspace.shared.open(url)
        }
    }

    // MARK: Setup state

    static func isSetupNeeded(_ appState: AppState) -> Bool {
        JarvisAppDelegate.needsSetup(
            providerChoice: appState.providerChoice,
            hasAnthropicKey: appState.hasAnthropicKey,
            hasOpenAIKey: appState.hasOpenAIKey,
            hasCustomKey: appState.hasCustomKey,
            hasOpenRouterKey: appState.hasOpenRouterKey,
            hasClaudeCode: appState.hasClaudeCode,
            customBaseURL: appState.customBaseURL,
            customModelID: appState.customModelID,
            hasAccessibility: appState.permissions.accessibility,
            hasScreenRecording: appState.permissions.screenRecording
        )
    }

    /// True once a provider is configured (the model half of `isSetupNeeded`).
    static func hasConfiguredModel(_ appState: AppState) -> Bool {
        !JarvisAppDelegate.needsSetup(
            providerChoice: appState.providerChoice,
            hasAnthropicKey: appState.hasAnthropicKey,
            hasOpenAIKey: appState.hasOpenAIKey,
            hasCustomKey: appState.hasCustomKey,
            hasOpenRouterKey: appState.hasOpenRouterKey,
            hasClaudeCode: appState.hasClaudeCode,
            customBaseURL: appState.customBaseURL,
            customModelID: appState.customModelID,
            hasAccessibility: true,
            hasScreenRecording: true
        )
    }

    /// True while a permission the polling loop watches is still missing.
    static func hasMissingPermission(_ appState: AppState) -> Bool {
        !appState.permissions.microphone || !appState.permissions.accessibility
            || !appState.permissions.screenRecording || !appState.permissions.inputMonitoring
    }

    // MARK: Refreshes run when a settings surface opens

    /// The install, Keychain and memory checks the Settings popover ran every time it appeared.
    static func refreshOnOpen(_ appState: AppState) {
        guard !isRenderingSnapshot else { return }
        appState.refreshKeychainStatus()
        appState.isEarlybirdAvailable = EarlybirdLocalSTT.isAvailableOnDisk()
        appState.isSileroVADInstalled = SileroVADController.isModelCachedOnDisk()
        appState.isSmartTurnInstalled = SmartTurnController.isModelCachedOnDisk()
        appState.isSpeakerModelInstalled = SpeakerVerifierController.isModelCachedOnDisk()
        appState.isSpeakerEnrolled = SpeakerVerifierController.shared.isEnrolled
        appState.speakerEnrollProgress = SpeakerVerifierController.shared.isEnrolled
            ? SpeakerVerifierController.requiredEnrollmentPhrases
            : SpeakerVerifierController.shared.pendingEnrollmentCount(deviceID: SpeakerVerifierController.currentDefaultInputDeviceUID())
        appState.isEnhancerModelInstalled = SpeechEnhancerController.isModelCachedOnDisk()
        ParakeetLocalSTT.shared.refreshInstallState()
        appState.refreshMemoryUsage()
        refreshPermissions(appState)
    }

    static func dismissFocus() {
        NSApp.keyWindow?.makeFirstResponder(nil)
    }

    // MARK: Permissions

    static func refreshPermissions(_ appState: AppState) {
        guard !isRenderingSnapshot else { return }
        let wasMic = appState.permissions.microphone
        let wasSpeech = appState.permissions.speechRecognition
        let micGranted = AVCaptureDevice.authorizationStatus(for: .audio) == .authorized
        let speechGranted = SFSpeechRecognizer.authorizationStatus() == .authorized
        appState.permissions.microphone = micGranted
        appState.permissions.speechRecognition = speechGranted
        if micGranted && !wasMic {
            appState.micFailureNote = nil
        }
        let canUseEarlybirdOnly = EarlybirdLocalSTT.isAvailableOnDisk()
            && appState.sttMode.usesEarlybirdTriggerWhenAvailable
        if micGranted && (speechGranted || canUseEarlybirdOnly)
            && appState.isWakeListeningEnabled
            && !WakeAndSTTManager.shared.isRunning
            && (!wasMic || (!wasSpeech && speechGranted)) {
            WakeAndSTTManager.shared.startListening()
        }
        let axTrusted = AccessibilityEngine.shared.isTrusted(prompt: false)
        appState.permissions.accessibility = axTrusted
        appState.permissions.screenRecording = ScreenVisionEngine.shared.hasScreenRecordingPermission()
        if axTrusted {
            InputInjector.shared.startHardwareMonitor()
        }
        let shortcutsWork = InputInjector.tapShortcutsWork(
            health: InputInjector.shared.eventTapHealth,
            hasListenAccess: InputInjector.hasInputMonitoringAccess(),
            hasAccessibility: axTrusted
        )
        if appState.permissions.inputMonitoring != shortcutsWork {
            appState.permissions.inputMonitoring = shortcutsWork
        }
        appState.refreshMemoryUsage()
    }

    /// Whether the Speech Recognition permission matters with the current engine.
    static func needsSpeechPermission(_ appState: AppState) -> Bool {
        !appState.isEarlybirdAvailable || !appState.sttMode.usesEarlybirdTriggerWhenAvailable
    }

    static func requestMicrophone(_ appState: AppState) {
        let status = AVCaptureDevice.authorizationStatus(for: .audio)
        if status == .denied || status == .restricted {
            openSystemSettings(.microphone)
            refreshPermissions(appState)
        } else {
            Task { _ = await WakeAndSTTManager.shared.requestPermissions() }
        }
    }

    static func requestSpeechRecognition(_ appState: AppState) {
        let status = SFSpeechRecognizer.authorizationStatus()
        if status == .denied || status == .restricted {
            openSystemSettings(.speechRecognition)
            refreshPermissions(appState)
        } else {
            Task { _ = await WakeAndSTTManager.shared.requestSpeechPermission() }
        }
    }

    static func requestAccessibility(_ appState: AppState) {
        _ = AccessibilityEngine.shared.isTrusted(prompt: true)
        openSystemSettings(.accessibility)
        refreshPermissions(appState)
    }

    static func requestScreenRecording(_ appState: AppState) {
        _ = ScreenVisionEngine.shared.requestScreenRecordingPermission()
        openSystemSettings(.screenRecording)
        refreshPermissions(appState)
    }

    static func requestInputMonitoring(_ appState: AppState) {
        InputInjector.requestInputMonitoringAccess()
        openSystemSettings(.inputMonitoring)
        InputInjector.shared.startHardwareMonitor()
        refreshPermissions(appState)
    }

    /// Resets Benson's stale TCC entry, asks again and opens the list. Returns the note to show.
    static func repairPermission(_ kind: PermissionRepair.Kind, appState: AppState) -> String {
        let cleared = PermissionRepair.resetOwnEntry(kind: kind)
        switch kind {
        case .accessibility:
            _ = AccessibilityEngine.shared.isTrusted(prompt: true)
        case .screenRecording:
            _ = ScreenVisionEngine.shared.requestScreenRecordingPermission()
        }
        if let url = URL(string: kind.settingsURL) {
            NSWorkspace.shared.open(url)
        }
        refreshPermissions(appState)
        return cleared
            ? "Old entry removed. Turn Benson on in the \(kind.title) list. Screen Recording also needs Benson to be quit and reopened."
            : "Could not remove the old entry automatically. In the \(kind.title) list, select Benson, click the minus button, then add it again."
    }

    // MARK: Listening switch

    /// What happens when the listening switch changes (from any surface).
    static func wakeListeningChanged(_ enabled: Bool, appState: AppState) {
        appState.isListeningPausedForLock = false
        if enabled {
            let micStatus = AVCaptureDevice.authorizationStatus(for: .audio)
            switch micStatus {
            case .authorized:
                appState.micFailureNote = nil
                WakeAndSTTManager.shared.startListening()
            case .notDetermined:
                appState.micFailureNote = "Microphone access is needed before Benson can listen."
                Task { @MainActor in
                    let perms = await WakeAndSTTManager.shared.requestPermissions()
                    refreshPermissions(appState)
                    if perms.mic {
                        appState.micFailureNote = nil
                    } else {
                        appState.micFailureNote = "Microphone permission is off. Allow Benson in System Settings > Privacy & Security > Microphone."
                    }
                }
            case .denied, .restricted:
                appState.permissions.microphone = false
                appState.micFailureNote = "Microphone permission is off. Allow Benson in System Settings > Privacy & Security > Microphone."
            @unknown default:
                appState.micFailureNote = "Microphone permission is unavailable. Check System Settings > Privacy & Security > Microphone."
            }
        } else {
            appState.micFailureNote = nil
            WakeAndSTTManager.shared.stopListening()
        }
    }

    // MARK: Quick test

    static func tryDemo(_ appState: AppState) {
        PopoverMetricsState.shared.onRequestCloseSettingsPopover?()
        appState.playOfflineDemoTour()
    }

    static func canTryDemo(_ appState: AppState) -> Bool {
        appState.phase == .sleeping && appState.pendingConfirmation == nil
    }

    /// Runs a typed command. Returns false when there was nothing to run.
    @discardableResult
    static func runCommand(_ text: String) -> Bool {
        let cmd = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !cmd.isEmpty else { return false }
        dismissFocus()
        JarvisOrchestrator.shared.handleUserCommand(cmd)
        return true
    }

    // MARK: Voice ID and echo cancellation models

    static func downloadSpeakerModel(_ appState: AppState) {
        Task { @MainActor in
            appState.isSpeakerDownloading = true
            let ok = await SpeakerVerifierController.shared.downloadModelIfNeeded { msg in
                appState.speakerStatusNote = msg
            }
            let verifier = SpeakerVerifierController.shared
            appState.isSpeakerDownloading = verifier.isDownloading
            appState.isSpeakerModelInstalled = verifier.isModelInstalled
            appState.isSpeakerEnrolled = verifier.isEnrolled
            if ok && verifier.statusNote.isEmpty {
                appState.speakerStatusNote = ""
            }
        }
    }

    static func recordSpeakerEnrollmentPhrase(_ appState: AppState) {
        Task { @MainActor in
            guard WakeAndSTTManager.shared.isRunning else {
                appState.speakerStatusNote = "Enable wake listening and Microphone access to record."
                return
            }
            let previousCount = appState.speakerEnrollProgress
            appState.isSpeakerEnrollingPhrase = true
            appState.speakerStatusNote = ""
            let result = await WakeAndSTTManager.shared.captureSpeakerEnrollmentSample()
            appState.isSpeakerEnrollingPhrase = false
            appState.speakerEnrollProgress = result.enrolledCount
            appState.isSpeakerEnrolled = SpeakerVerifierController.shared.isEnrolled || result.completed
            if result.completed {
                appState.speakerStatusNote = ""
            } else if result.enrolledCount == previousCount {
                appState.speakerStatusNote = "Could not capture phrase · speak clearly and try again."
            }
        }
    }

    static func clearSpeakerProfile(_ appState: AppState) {
        SpeakerVerifierController.shared.clearProfile()
        appState.isSpeakerEnrolled = false
        appState.speakerEnrollProgress = 0
        appState.speakerStatusNote = ""
    }

    static func downloadEnhancerModel(_ appState: AppState) {
        Task { @MainActor in
            appState.isEnhancerDownloading = true
            let ok = await SpeechEnhancerController.shared.downloadModelIfNeeded { msg in
                appState.enhancerStatusNote = msg
            }
            let enhancer = SpeechEnhancerController.shared
            appState.isEnhancerDownloading = enhancer.isDownloading
            appState.isEnhancerModelInstalled = enhancer.isModelInstalled
            if ok && enhancer.statusNote.isEmpty {
                appState.enhancerStatusNote = ""
            }
        }
    }

    // MARK: Quit

    static func quit(_ onQuit: (() -> Void)?) {
        if let onQuit {
            onQuit()
        } else {
            WakeAndSTTManager.shared.stopListening()
            AppState.shared.flushLogsNow()
            NSApplication.shared.terminate(nil)
        }
    }
}
