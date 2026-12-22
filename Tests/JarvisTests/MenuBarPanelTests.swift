import Foundation
import XCTest
@testable import JarvisCore

/// Which rows the menu bar panel shows, and with which words.
@MainActor
final class MenuBarPanelTests: XCTestCase {

    private func input(_ change: (inout MenuBarPanelInputs) -> Void = { _ in }) -> MenuBarPanelInputs {
        var value = MenuBarPanelInputs()
        value.wakePhrase = "Hey Benson"
        value.commandBarShortcut = "\u{2325}Space"
        change(&value)
        return value
    }

    private func content(_ change: (inout MenuBarPanelInputs) -> Void = { _ in }) -> MenuBarPanelContent {
        MenuBarPanelContent(input(change))
    }

    private func model(_ change: (inout MenuBarPanelInputs) -> Void = { _ in }) -> MenuBarPanelContent.Model {
        MenuBarPanelContent.model(input(change))
    }

    // MARK: - Status line

    func testStatusLineWhileIdle() {
        XCTAssertEqual(content().statusLine, "Listening for \u{201C}Hey Benson\u{201D}")
        XCTAssertEqual(content { $0.isSessionAwake = true }.statusLine, "Listening for follow-ups")
        XCTAssertEqual(content { $0.isListeningEnabled = false }.statusLine, "Listening is off")
        XCTAssertEqual(content { $0.hasMicPermission = false }.statusLine, "Mic is off")
        XCTAssertEqual(content { $0.micFailureNote = "No input device." }.statusLine, "Mic is off")
        XCTAssertEqual(content { $0.isPausedForLock = true }.statusLine, "Paused")
    }

    func testStatusLineWhileBusy() {
        XCTAssertEqual(content { $0.phase = .listening }.statusLine, "Listening\u{2026}")
        XCTAssertEqual(content { $0.phase = .acting }.statusLine, "Working\u{2026}")
        XCTAssertEqual(content {
            $0.phase = .thinking
            $0.currentTaskCommand = "summarize this page"
        }.statusLine, "Working: summarize this page")
        XCTAssertEqual(content { $0.phase = .confirming }.statusLine, "Waiting for you to confirm")
        XCTAssertEqual(content { $0.phase = .error; $0.errorLabel = "Offline" }.statusLine, "Offline")
        XCTAssertEqual(content { $0.phase = .error }.statusLine, "Something went wrong")
        // A typed command while listening is off still shows the work, not "Listening is off".
        XCTAssertEqual(content { $0.phase = .acting; $0.isListeningEnabled = false }.statusLine, "Working\u{2026}")
    }

    func testLongTasksAreCutAtAWord() {
        let short = MenuBarPanelContent.shortTask("open the quarterly report and email it to everyone on the team")
        XCTAssertEqual(short, "open the quarterly report and\u{2026}")
        XCTAssertLessThanOrEqual(short?.count ?? 0, 35)
        XCTAssertEqual(MenuBarPanelContent.shortTask("  open youtube \n"), "open youtube")
        XCTAssertNil(MenuBarPanelContent.shortTask("   "))
    }

    // MARK: - Alerts

    func testMicAlertDependsOnWhyTheMicFailed() {
        XCTAssertEqual(content { $0.micFailureNote = "Mic off."; $0.isMicAccessDenied = true }.alerts, [.micBlocked(note: "Mic off.")])
        XCTAssertEqual(content { $0.micFailureNote = "No input device." }.alerts, [.micFailed(note: "No input device.")])
        XCTAssertEqual(MenuBarPanelAlert.micFailed(note: "x").actionTitle, "Retry")
        XCTAssertNil(MenuBarPanelAlert.micBlocked(note: "x").actionTitle)
    }

    func testPausedAndMediaAlertsAreInformationOnly() {
        let paused = content { $0.isPausedForLock = true; $0.isOpenMicHeldForMedia = true }
        XCTAssertEqual(paused.alerts, [.pausedForLock])
        XCTAssertFalse(paused.interactiveRows.contains(.alert(.pausedForLock)))
        XCTAssertEqual(content { $0.isOpenMicHeldForMedia = true }.alerts, [.mediaHoldsOpenMic])
        // A mic failure is the more useful thing to show.
        XCTAssertEqual(content { $0.isPausedForLock = true; $0.micFailureNote = "x" }.alerts, [.micFailed(note: "x")])
    }

    func testStalePermissionsAndUpdates() {
        let both = content {
            $0.hasAccessibility = false
            $0.hasScreenRecording = false
            $0.updateTag = "v0.6.0"
        }
        XCTAssertEqual(both.alerts, [.permissionsStale([.accessibility, .screenRecording]), .update(tag: "v0.6.0")])
        XCTAssertEqual(MenuBarPanelAlert.permissionsStale([.accessibility, .screenRecording]).title, "Allow Accessibility and Screen Recording again")
        XCTAssertEqual(MenuBarPanelAlert.update(tag: "v0.6.0").subtitle, "Download Benson v0.6.0")
        // Before onboarding finishes these are the setup checklist, not a stale-permission alert.
        XCTAssertEqual(content { $0.hasAccessibility = false; $0.hasCompletedOnboarding = false }.alerts, [])
        XCTAssertEqual(content { $0.updateTag = "  " }.alerts, [])
    }

    // MARK: - Effort and model

    func testEffortAndModelReplaceTheRecentSection() throws {
        let controls = try XCTUnwrap(content { $0.effort = .balanced }.controls)
        XCTAssertEqual(controls.effort, .balanced)
        XCTAssertEqual(controls.model.title, "Claude Haiku 5.5 \u{00B7} Anthropic")
        // While no model is connected the setup checklist asks for one instead.
        XCTAssertNil(content { $0.isSetupNeeded = true; $0.hasModel = false }.controls)
        XCTAssertNotNil(content { $0.isSetupNeeded = true; $0.hasModel = true }.controls)
    }

    func testEffortSteppingStopsAtTheEnds() {
        XCTAssertEqual(SimpleEffortLevel.fast.stepped(by: 1), .balanced)
        XCTAssertEqual(SimpleEffortLevel.balanced.stepped(by: 1), .thorough)
        XCTAssertEqual(SimpleEffortLevel.thorough.stepped(by: 1), .thorough)
        XCTAssertEqual(SimpleEffortLevel.fast.stepped(by: -1), .fast)
    }

    func testModelNamesInPlainWords() {
        XCTAssertEqual(MenuBarPanelContent.displayName(forModelID: "claude-haiku-5-5"), "Claude Haiku 5.5")
        XCTAssertEqual(MenuBarPanelContent.displayName(forModelID: "anthropic/claude-haiku-5.5"), "Claude Haiku 5.5")
        XCTAssertEqual(MenuBarPanelContent.displayName(forModelID: "gpt-6-luna"), "GPT-6 Luna")
        XCTAssertEqual(MenuBarPanelContent.displayName(forModelID: "openai/gpt-6.1-terra"), "GPT-6.1 Terra")
        XCTAssertEqual(MenuBarPanelContent.displayName(forModelID: "openai/gpt-4o"), "GPT-4o")
        XCTAssertEqual(MenuBarPanelContent.displayName(forModelID: "google/gemini-3-flash"), "Gemini 3 Flash")
        XCTAssertEqual(MenuBarPanelContent.displayName(forModelID: "qwen/qwen3.5-72b:free"), "Qwen3.5 72B")
        XCTAssertEqual(MenuBarPanelContent.displayName(forModelID: "claude-sonnet-4-5-20250929"), "Claude Sonnet 4.5")
    }

    func testModelRowFollowsTheProviderRoute() {
        XCTAssertEqual(model().title, "Claude Haiku 5.5 \u{00B7} Anthropic")
        XCTAssertEqual(model { $0.providerChoice = .openAI; $0.hasOpenAIKey = true }.title, "GPT-6 Luna \u{00B7} OpenAI")
        // OpenAI chosen without its key: the request goes to Anthropic, so that is what is shown.
        XCTAssertEqual(model { $0.providerChoice = .openAI }.title, "Claude Haiku 5.5 \u{00B7} Anthropic")
        XCTAssertEqual(model {
            $0.providerChoice = .openRouter
            $0.hasOpenRouterKey = true
            $0.openRouterModelID = "anthropic/claude-haiku-5.5"
        }.title, "Claude Haiku 5.5 \u{00B7} OpenRouter")
        XCTAssertEqual(model {
            $0.providerChoice = .custom
            $0.customBaseURL = "http://localhost:11434/v1"
            $0.customModelID = "qwen3.5:9b"
        }.title, "Local: qwen3.5:9b")
        let remote = model {
            $0.providerChoice = .custom
            $0.hasCustomKey = true
            $0.customBaseURL = "https://api.example.com/v1"
            $0.customModelID = "big-model"
        }
        XCTAssertEqual(remote.title, "big-model \u{00B7} api.example.com")
        XCTAssertEqual(remote.status, .ready)
    }

    func testModelRowShowsAMissingKey() {
        let noKey = model { $0.hasAnthropicKey = false }
        XCTAssertEqual(noKey.status, .missingKey)
        XCTAssertEqual(noKey.statusLabel, "No API key")
        XCTAssertEqual(noKey.actionTitle, "Add Key")
        XCTAssertEqual(model { $0.providerChoice = .openRouter; $0.hasOpenRouterKey = false }.status, .missingKey)
        // OpenRouter never falls back to another provider's key.
        XCTAssertEqual(model { $0.providerChoice = .openRouter; $0.hasAnthropicKey = true }.status, .missingKey)
        let custom = model {
            $0.providerChoice = .custom
            $0.hasAnthropicKey = false
            $0.customBaseURL = ""
        }
        XCTAssertEqual(custom.status, .notSetUp)
        XCTAssertEqual(custom.actionTitle, "Set Up")
        XCTAssertEqual(model {
            $0.providerChoice = .custom
            $0.hasAnthropicKey = false
            $0.customBaseURL = "https://api.example.com/v1"
            $0.customModelID = "big-model"
        }.status, .missingKey)
    }

    func testModelRowShowsARejectedKeyUntilTheNextRequest() {
        let now = Date()
        let rejected = model {
            $0.now = now
            $0.lastHeardCommandAt = now.addingTimeInterval(-30)
            $0.lastError = "Anthropic rejected your API key. Check or replace it in Settings."
            $0.lastErrorAt = now.addingTimeInterval(-25)
        }
        XCTAssertEqual(rejected.status, .keyRejected)
        XCTAssertEqual(rejected.statusLabel, "Key rejected")
        XCTAssertEqual(rejected.actionTitle, "Fix Key")

        XCTAssertEqual(model {
            $0.now = now
            $0.lastError = "Anthropic rejected your API key."
            $0.lastErrorAt = now.addingTimeInterval(-60)
            $0.lastHeardCommandAt = now.addingTimeInterval(-10)
        }.status, .ready, "a newer request means the key may be fixed")
        XCTAssertEqual(model {
            $0.now = now
            $0.lastError = "Anthropic rejected your API key."
            $0.lastErrorAt = now.addingTimeInterval(-3_700)
        }.status, .ready, "old problems expire after an hour")
        XCTAssertEqual(model {
            $0.now = now
            $0.lastError = "You're offline."
            $0.lastErrorAt = now
        }.status, .ready)
    }

    func testClaudePlanShowsItsModelsAndUsage() {
        let plan = model { $0.providerChoice = .claudePlan; $0.hasClaudeCode = true; $0.hasAnthropicKey = false }
        XCTAssertEqual(plan.title, "Claude Haiku 5.5 \u{00B7} Claude plan")
        XCTAssertEqual(plan.status, .ready)
        XCTAssertEqual(plan.choices.count, ClaudeCodeClient.models.count)
        // Without Claude Code it never falls back to a key that bills per request.
        XCTAssertEqual(model { $0.providerChoice = .claudePlan; $0.hasClaudeCode = false; $0.hasAnthropicKey = true }.status, .missingKey)
        let shown = content {
            $0.providerChoice = .claudePlan
            $0.hasClaudeCode = true
            $0.planUsage = ClaudePlanSnapshot(planName: "Max", windows: [ClaudePlanWindow(id: "five_hour", name: "5 hours", percentUsed: 36.6, resetsAt: nil)])
        }
        XCTAssertEqual(shown.spendLabel, "37% of plan")
    }

    /// The key check matches every way Benson words a rejected key.
    func testKeyProblemMatchesTheRealErrorWording() {
        for provider in [LLMProviderChoice.anthropic, .openAI, .openRouter, .custom] {
            for status in [401, 403] {
                let classified = LLMErrorClassifier.present(LLMClientError.httpError(status, ""), provider: "Anthropic")
                XCTAssertTrue(MenuBarPanelContent.isKeyProblem(classified.message), classified.message)
                let friendly = ErrorPresenter.present(classification: classified, provider: provider)
                XCTAssertTrue(MenuBarPanelContent.isKeyProblem(friendly.message), friendly.message)
                if let raw = ErrorPresenter.present(rawReply: "API HTTP \(status): invalid api key", provider: provider) {
                    XCTAssertTrue(MenuBarPanelContent.isKeyProblem(raw.message), raw.message)
                }
            }
        }
        XCTAssertFalse(MenuBarPanelContent.isKeyProblem("Your Anthropic account is out of credits. Add credits, then try again."))
    }

    func testModelMenuChoices() {
        let anthropic = model()
        XCTAssertEqual(anthropic.choices, [.init(id: "claude-haiku-5-5", name: "Claude Haiku 5.5", isCurrent: true)])

        let router = model {
            $0.providerChoice = .openRouter
            $0.hasOpenRouterKey = true
            $0.openRouterModelID = "google/gemini-3-flash"
        }
        XCTAssertEqual(router.place, "OpenRouter")
        XCTAssertEqual(router.choices, [
            .init(id: "google/gemini-3-flash", name: "Gemini 3 Flash", isCurrent: true),
            .init(id: OpenRouterCatalog.defaultModel, name: "Claude Haiku 5.5", isCurrent: false, note: "Recommended")
        ])
        let onDefault = model {
            $0.providerChoice = .openRouter
            $0.hasOpenRouterKey = true
            $0.openRouterModelID = OpenRouterCatalog.defaultModel
        }
        XCTAssertEqual(onDefault.choices.count, 1)
    }

    // MARK: - Session

    func testSessionRow() throws {
        let fresh = try XCTUnwrap(content().session)
        XCTAssertEqual(fresh.stateLabel, "Fresh session")
        XCTAssertFalse(fresh.hasHistory)
        XCTAssertFalse(fresh.showsStop)

        XCTAssertEqual(content { $0.sessionTurnCount = 2 }.session?.stateLabel, "1 turn")
        XCTAssertEqual(content { $0.sessionTurnCount = 6 }.session?.stateLabel, "3 turns")
        XCTAssertEqual(content { $0.sessionTurnCount = 1 }.session?.stateLabel, "1 turn")
    }

    func testSessionExtrasAppearOnlyWhenTheyApply() throws {
        let busy = try XCTUnwrap(content {
            $0.phase = .acting
            $0.hasDrawings = true
            $0.watcherSummary = "  Watching for \u{201C}Done\u{201D} "
        }.session)
        XCTAssertTrue(busy.showsStop)
        XCTAssertTrue(busy.showsClearDrawings)
        XCTAssertEqual(busy.watcherSummary, "Watching for \u{201C}Done\u{201D}")
        XCTAssertNil(content { $0.watcherSummary = "  " }.session?.watcherSummary)
        XCTAssertTrue(content { $0.phase = .thinking }.session?.showsStop ?? false)
        XCTAssertFalse(content { $0.phase = .listening }.session?.showsStop ?? true)
    }

    func testSessionDuringSetupOnlyWithSomethingInIt() {
        XCTAssertNil(content { $0.isSetupNeeded = true }.session)
        XCTAssertNotNil(content { $0.isSetupNeeded = true; $0.sessionTurnCount = 2 }.session)
        XCTAssertNotNil(content { $0.isSetupNeeded = true; $0.hasDrawings = true }.session)
        XCTAssertNotNil(content { $0.isSetupNeeded = true; $0.phase = .acting }.session)
    }

    // MARK: - Keyboard order

    func testRowsInDisplayOrder() {
        let idle = content()
        XCTAssertEqual(idle.interactiveRows, [.newSession, .effort, .model, .commandBar, .activity, .settings, .quit])

        let busy = content {
            $0.phase = .acting
            $0.hasDrawings = true
            $0.watcherSummary = "Watching"
            $0.updateTag = "v1"
            $0.isPausedForLock = true
        }
        XCTAssertEqual(busy.interactiveRows, [
            .alert(.update(tag: "v1")), .stop, .newSession, .clearDrawings, .cancelWatcher,
            .effort, .model, .commandBar, .activity, .settings, .quit
        ])
        XCTAssertEqual(content { $0.hasCommandBar = false }.interactiveRows.first, .newSession)
        XCTAssertFalse(content { $0.hasCommandBar = false }.interactiveRows.contains(.commandBar))
    }

    func testSetupRowsSkipDoneStepsAndDisabledActions() {
        let setup = content {
            $0.isSetupNeeded = true
            $0.hasCompletedOnboarding = false
            $0.hasModel = false
            $0.hasAccessibility = true
            $0.hasScreenRecording = false
        }
        XCTAssertEqual(setup.interactiveRows, [
            .setupModel, .setupScreenRecording, .continueSetup, .tryDemo,
            .commandBar, .activity, .settings, .quit
        ])
        let blocked = content {
            $0.isSetupNeeded = true
            $0.hasCompletedOnboarding = false
            $0.hasModel = false
            $0.canTryDemo = false
            $0.canContinueSetup = false
        }
        XCTAssertFalse(blocked.interactiveRows.contains(.tryDemo))
        XCTAssertFalse(blocked.interactiveRows.contains(.continueSetup))
        XCTAssertNotNil(blocked.setup)
        XCTAssertNil(content().setup)
    }

    func testArrowKeysWrapLikeAMenu() {
        let rows: [MenuBarPanelRow] = [.newSession, .activity, .quit]
        XCTAssertEqual(MenuBarPanelKeyboard.moved(from: nil, in: rows, by: 1), .newSession)
        XCTAssertEqual(MenuBarPanelKeyboard.moved(from: nil, in: rows, by: -1), .quit)
        XCTAssertEqual(MenuBarPanelKeyboard.moved(from: .newSession, in: rows, by: 1), .activity)
        XCTAssertEqual(MenuBarPanelKeyboard.moved(from: .quit, in: rows, by: 1), .newSession)
        XCTAssertEqual(MenuBarPanelKeyboard.moved(from: .newSession, in: rows, by: -1), .quit)
        XCTAssertEqual(MenuBarPanelKeyboard.moved(from: .stop, in: rows, by: 1), .newSession)
        XCTAssertNil(MenuBarPanelKeyboard.moved(from: nil, in: [], by: 1))
    }

    func testKeysRunRowsChangeEffortAndClose() {
        let keyboard = MenuBarPanelKeyboard()
        var ran: [MenuBarPanelRow] = []
        var steps: [Int] = []
        var closed = 0
        keyboard.perform = { ran.append($0) }
        keyboard.adjustEffort = { steps.append($0) }
        keyboard.close = { closed += 1 }
        keyboard.rows = [.newSession, .effort, .settings]

        XCTAssertFalse(keyboard.handle(.activate), "Return does nothing with no highlight")
        XCTAssertFalse(keyboard.handle(.right), "Left and Right only act on the effort row")
        keyboard.handle(.down)
        keyboard.handle(.down)
        XCTAssertEqual(keyboard.highlighted, .effort)
        XCTAssertTrue(keyboard.handle(.right))
        XCTAssertTrue(keyboard.handle(.left))
        XCTAssertEqual(steps, [1, -1])
        keyboard.handle(.down)
        XCTAssertTrue(keyboard.handle(.activate))
        XCTAssertEqual(ran, [.settings])

        keyboard.rows = [.newSession]
        XCTAssertNil(keyboard.highlighted, "a row that went away is no longer highlighted")

        XCTAssertTrue(keyboard.handle(.cancel))
        XCTAssertEqual(closed, 1)
    }

    // MARK: - Money and shortcuts

    func testSpendHasTwoDecimals() {
        XCTAssertEqual(MenuBarPanelContent.dollars(0.574), "$0.57")
        XCTAssertEqual(MenuBarPanelContent.dollars(1.286), "$1.29")
        XCTAssertEqual(MenuBarPanelContent.dollars(0.004), "<$0.01")
        XCTAssertEqual(MenuBarPanelContent.dollars(0), "$0.00")
        XCTAssertEqual(MenuBarPanelContent.dollars(.nan), "$0.00")

        let spent = content { $0.hasMonthlyUsage = true; $0.monthlySpendUSD = 0.574; $0.sessionSpendUSD = 0.061 }
        XCTAssertEqual(spent.spendLabel, "$0.57 in 30 days")
        XCTAssertEqual(spent.spendHelp, "Spent on model calls in the last 30 days: $0.57. This session: $0.06.")
        XCTAssertNil(content().spendLabel)
    }

    func testShortcutGlyphs() {
        XCTAssertEqual(NotchBarHotkey.optionSpace.menuGlyphs, "\u{2325}Space")
        XCTAssertEqual(NotchBarHotkey.cmdShiftSpace.menuGlyphs, "\u{21E7}\u{2318}Space")
        XCTAssertEqual(NotchBarHotkey.ctrlSpace.menuGlyphs, "\u{2303}Space")
        XCTAssertEqual(NotchBarHotkey.optionJ.menuGlyphs, "\u{2325}J")
        XCTAssertNil(content { $0.hasCommandBar = false }.commandBarShortcut)
    }

    // MARK: - Copy

    func testCopyIsPlain() {
        let alerts: [MenuBarPanelAlert] = [
            .micBlocked(note: "n"), .micFailed(note: "n"), .pausedForLock, .mediaHoldsOpenMic,
            .permissionsStale([.accessibility]), .update(tag: "v1")
        ]
        let models = [model(), model { $0.hasAnthropicKey = false }, model { $0.providerChoice = .custom; $0.hasAnthropicKey = false }]
        let words = alerts.flatMap { [$0.title, $0.subtitle] }
            + models.flatMap { [$0.title, $0.statusLabel ?? "", $0.actionTitle ?? ""] }
            + SimpleEffortLevel.allCases.map(\.detail)
            + [content().statusLine, content { $0.phase = .acting }.statusLine]
        for text in words {
            XCTAssertFalse(text.contains("\u{2014}"), "no em dashes: \(text)")
            for jargon in ["STT", "Parakeet", "Earlybird", "TCC", "token", "Log"] {
                XCTAssertFalse(text.contains(jargon), "\(jargon) in \(text)")
            }
        }
    }
}
