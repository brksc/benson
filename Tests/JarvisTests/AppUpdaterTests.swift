import Foundation
import Sparkle
import XCTest
@testable import JarvisCore

final class AppUpdaterTests: XCTestCase {
    private let asleep = KeyboardAbortPolicy.Activity(phase: .sleeping)

    // MARK: - When it may install

    func testInstallsOnlyWhileBensonDoesNothing() {
        XCTAssertTrue(UpdateInstallPolicy.isIdle(.init(work: asleep)))
        XCTAssertTrue(UpdateInstallPolicy.isIdle(.init(work: .init(phase: .error))), "an old error is not work")
        for phase in [JarvisPhase.listening, .thinking, .acting, .confirming] {
            XCTAssertFalse(UpdateInstallPolicy.isIdle(.init(work: .init(phase: phase))), "\(phase)")
        }
        let busy: [UpdateInstallPolicy.Activity] = [
            .init(work: .init(phase: .sleeping, hasRunningTask: true)),
            .init(work: .init(phase: .sleeping, hasPendingConfirmation: true)),
            .init(work: .init(phase: .sleeping, isSpeaking: true)),
            .init(work: .init(phase: .sleeping, isCommandBarVisible: true)),
            .init(work: .init(phase: .sleeping, isGuideActive: true)),
            .init(work: .init(phase: .sleeping, isRecording: true)),
            .init(work: .init(phase: .sleeping, isReplyStreaming: true)),
            .init(work: asleep, isSessionAwake: true),
            .init(work: asleep, isWatching: true),
            .init(work: asleep, hasScheduledItems: true),
            .init(work: asleep, isDownloading: true),
            .init(work: asleep, isWindowOpen: true),
            .init(work: asleep, isLocked: true)
        ]
        for activity in busy {
            XCTAssertFalse(UpdateInstallPolicy.isIdle(activity), "\(activity)")
        }
    }

    func testIdleTimeStartsAgainAfterAnyActivity() {
        var clock = UpdateQuietClock()
        let start = Date(timeIntervalSince1970: 1_000_000)
        func quiet(_ idle: Bool, minutes: Double) -> Bool {
            clock.isQuiet(idle: idle, now: start.addingTimeInterval(minutes * 60), for: UpdateInstallPolicy.quietSeconds)
        }
        XCTAssertFalse(quiet(true, minutes: 0))
        XCTAssertFalse(quiet(true, minutes: 9))
        XCTAssertFalse(quiet(false, minutes: 9.5))
        XCTAssertFalse(quiet(true, minutes: 11))
        clock.noteActivity()
        XCTAssertFalse(quiet(true, minutes: 22))
        XCTAssertTrue(quiet(true, minutes: 32))
        XCTAssertFalse(quiet(true, minutes: -60), "a clock set back starts the count again")
        XCTAssertTrue(quiet(true, minutes: -50))
    }

    // MARK: - The question

    func testAsksOnceAndOnlyWhereItMakesSense() {
        XCTAssertTrue(UpdateQuestion.isOpen(alreadyAsked: false, canUpdateItself: true, isOn: false))
        XCTAssertFalse(UpdateQuestion.isOpen(alreadyAsked: true, canUpdateItself: true, isOn: false), "closing it is a no")
        XCTAssertFalse(UpdateQuestion.isOpen(alreadyAsked: false, canUpdateItself: false, isOn: false))
        XCTAssertFalse(UpdateQuestion.isOpen(alreadyAsked: false, canUpdateItself: true, isOn: true), "already on")
    }

    func testAsksSomeoneWhoDidSetupOnlyWhileBensonIsIdle() {
        func asks(
            isOpen: Bool = true, setupDone: Bool = true, isIdle: Bool = true, phase: JarvisPhase = .sleeping, isReplyVisible: Bool = false
        ) -> Bool {
            UpdateQuestion.shouldAskNow(isOpen: isOpen, setupDone: setupDone, isIdle: isIdle, phase: phase, isReplyVisible: isReplyVisible)
        }
        XCTAssertTrue(asks())
        XCTAssertFalse(asks(isOpen: false))
        XCTAssertFalse(asks(setupDone: false), "setup asks new users")
        XCTAssertFalse(asks(isIdle: false))
        XCTAssertFalse(asks(phase: .error))
        XCTAssertFalse(asks(isReplyVisible: true), "never over an answer")
    }

    func testTheWordsAreTheAgreedOnes() {
        XCTAssertEqual(UpdateQuestion.text, "Keep Benson up to date automatically?")
        XCTAssertEqual(UpdateQuestion.detail, "Updates are signed and install when you're not using it.")
        XCTAssertEqual(UpdateQuestion.yes, "Yes, keep it updated")
        XCTAssertEqual(UpdateQuestion.no, "No, just tell me")
    }

    // MARK: - What it trusts

    func testOnlyACopyWithAKeyAndAFeedUpdatesItself() {
        let key = Data(repeating: 7, count: 32).base64EncodedString()
        XCTAssertTrue(AppUpdater.isConfigured(["SUPublicEDKey": key, "SUFeedURL": "https://example.test/appcast.xml"]))
        XCTAssertFalse(AppUpdater.isConfigured(["SUFeedURL": "https://example.test/appcast.xml"]))
        XCTAssertFalse(AppUpdater.isConfigured(["SUPublicEDKey": key]))
        XCTAssertFalse(AppUpdater.isConfigured(["SUPublicEDKey": "short", "SUFeedURL": "https://example.test/appcast.xml"]))
        XCTAssertFalse(AppUpdater.isConfigured(nil))
    }

    func testTellsARefusedUpdateFromOneThatOnlyFailed() {
        func error(_ code: SUError, under parent: SUError? = nil) -> Error {
            let inner = NSError(domain: SUSparkleErrorDomain, code: Int(code.rawValue))
            guard let parent else { return inner }
            return NSError(domain: SUSparkleErrorDomain, code: Int(parent.rawValue), userInfo: [NSUnderlyingErrorKey: inner])
        }
        XCTAssertTrue(AppUpdater.isRefusal(error(.appcastParseError)))
        XCTAssertTrue(AppUpdater.isRefusal(error(.validationError, under: .installationError)))
        XCTAssertTrue(AppUpdater.isRefusal(error(.downgradeError, under: .installationError)))
        XCTAssertFalse(AppUpdater.isRefusal(error(.downloadError)))
        XCTAssertFalse(AppUpdater.isRefusal(error(.installationError)))
        XCTAssertFalse(AppUpdater.isRefusal(error(.runningTranslocated)))
        // The same number in another domain means something else.
        XCTAssertFalse(AppUpdater.isRefusal(NSError(domain: NSCocoaErrorDomain, code: Int(SUError.validationError.rawValue))))
    }

    /// Sparkle ranks releases by CFBundleVersion, which build_app.sh makes the same as the version.
    func testSparkleRanksReleasesLikeTheUpdateNotice() {
        let versions = ["0.5.9", "0.5.12", "0.6", "0.6.1", "0.10.0", "1.0.0", "1.0.10"]
        for (i, older) in versions.enumerated() {
            for newer in versions.dropFirst(i + 1) {
                XCTAssertEqual(SUStandardVersionComparator.default.compareVersion(older, toVersion: newer), .orderedAscending, "\(older) < \(newer)")
                XCTAssertTrue(UpdateChecker.isNewerVersion(latest: newer, current: older), "\(older) < \(newer)")
                XCTAssertFalse(UpdateChecker.isNewerVersion(latest: older, current: newer))
            }
        }
    }

    // MARK: - The build script

    /// Every switch that makes Sparkle insist on the signature. Losing one would open a way around it.
    func testBuildScriptKeepsSparkleStrict() throws {
        let root = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
        let script = try String(contentsOf: root.appendingPathComponent("scripts/build_app.sh"), encoding: .utf8)
        for (key, value) in [
            ("SURequireSignedFeed", "<true/>"), ("SURequireFeedBundleIdentifier", "<true/>"),
            ("SUSignedFeedFailureExpirationInterval", "<integer>0</integer>"), ("SUVerifyUpdateBeforeExtraction", "<true/>"),
            ("SUAllowsKeyRotationBeforeExtraction", "<false/>"), ("SUAllowsPackageUpdates", "<false/>"),
            ("SUEnableSystemProfiling", "<false/>"), ("SUEnableAutomaticChecks", "<false/>"), ("SUAutomaticallyUpdate", "<false/>")
        ] {
            XCTAssertTrue(script.contains("<key>\(key)</key>\n  \(value)"), key)
        }
        XCTAssertTrue(script.contains("https://github.com/kenveroworks/benson/releases/latest/download/appcast.xml"))
    }

    // MARK: - Wording

    func testTheUpdateLineSaysWhatHappens() {
        XCTAssertEqual(UpdateText.statusTitle(.ready(version: "0.6.0"), automatic: true), "Benson 0.6.0 is ready")
        XCTAssertTrue(UpdateText.statusDetail(.refused, automatic: true).contains("signature"))
        XCTAssertTrue(UpdateText.statusDetail(.manual, automatic: true).contains("cannot update itself"))
        XCTAssertTrue(UpdateText.statusDetail(.idle, automatic: false).contains("installs nothing"))
        for status in [UpdateStatus.idle, .ready(version: "1"), .refused, .manual] {
            for automatic in [true, false] {
                XCTAssertFalse(UpdateText.statusDetail(status, automatic: automatic).contains("\u{2014}"))
            }
        }
    }
}
