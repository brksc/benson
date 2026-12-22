import Foundation
import XCTest
@testable import JarvisCore

final class ClaudeCodeClientTests: XCTestCase {
    private var folder: URL!

    override func setUpWithError() throws {
        folder = FileManager.default.temporaryDirectory.appendingPathComponent("benson-claude-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
    }

    override func tearDown() {
        UserDefaults.standard.removeObject(forKey: ClaudeCodeClient.pathDefaultsKey)
        try? FileManager.default.removeItem(at: folder)
    }

    /// Installs a stand-in `claude` that runs `body` in the shell.
    private func install(_ body: String) throws {
        let file = folder.appendingPathComponent("claude")
        try "#!/bin/sh\n\(body)\n".write(to: file, atomically: true, encoding: .utf8)
        try FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: file.path)
        UserDefaults.standard.set(file.path, forKey: ClaudeCodeClient.pathDefaultsKey)
    }

    private func delta(_ text: String) -> String {
        let event: [String: Any] = ["type": "stream_event", "event": ["type": "content_block_delta", "index": 0, "delta": ["type": "text_delta", "text": text]]]
        return String(decoding: try! JSONSerialization.data(withJSONObject: event, options: [.withoutEscapingSlashes]), as: UTF8.self)
    }

    private let done = #"{"type":"result","subtype":"success","is_error":false,"result":"","usage":{"input_tokens":10,"cache_read_input_tokens":900,"cache_creation_input_tokens":5,"output_tokens":20}}"#

    private func payload(_ text: String = "abre o Notas", image: Data? = nil) -> LLMRequestPayload {
        LLMRequestPayload(
            systemPrompt: JarvisPrompts.systemPrompt,
            messages: [ConversationMessage(role: .user, text: text, imageJPEG: image)],
            tier: .vision,
            modelID: ClaudeCodeClient.defaultModel,
            apiKey: ""
        )
    }

    private final class Seen: @unchecked Sendable {
        private let lock = NSLock()
        private var items: [(String, Date)] = []
        func add(_ item: String) { lock.withLock { items.append((item, Date())) } }
        var all: [(String, Date)] { lock.withLock { items } }
    }

    func testActionsRunBeforeTheAnswerEnds() async throws {
        try install("""
        read -r line
        printf '%s\\n' "$line" > "\(folder.path)/request.json"
        printf '%s\\n' "$@" > "\(folder.path)/arguments.txt"
        env > "\(folder.path)/environment.txt"
        cat <<'EOF'
        {"type":"system","subtype":"init"}
        \(delta(#"{"actions":[{"op":"open_app","text":"Notes"}"#))
        EOF
        sleep 1
        cat <<'EOF'
        \(delta(#"],"say":"Pronto","done":true}"#))
        \(done)
        EOF
        sleep 30
        """)
        let seen = Seen()
        let image = Data(repeating: 7, count: 400_000)
        let result = try await ClaudeCodeClient.shared.executePlanStreaming(
            payload(image: image),
            onActionReady: { seen.add($0.op) },
            onSayDelta: { seen.add("say:\($0)") }
        )
        let finished = Date()

        XCTAssertEqual(result.plan.actions.map(\.op), ["open_app"])
        XCTAssertEqual(result.plan.say, "Pronto")
        XCTAssertTrue(result.plan.done)
        XCTAssertEqual(seen.all.first?.0, "open_app")
        XCTAssertGreaterThan(finished.timeIntervalSince(try XCTUnwrap(seen.all.first?.1)), 0.7)
        XCTAssertEqual(result.usage, LLMTokenUsage(inputTokens: 15, cachedReadTokens: 900, cacheWriteTokens: 5, outputTokens: 20, estimatedUSD: 0))

        let request = try XCTUnwrap(JSONSerialization.jsonObject(with: Data(contentsOf: folder.appendingPathComponent("request.json"))) as? [String: Any])
        let content = try XCTUnwrap((request["message"] as? [String: Any])?["content"] as? [[String: Any]])
        XCTAssertEqual(content.count, 2)
        XCTAssertEqual((content[1]["source"] as? [String: Any])?["data"] as? String, image.base64EncodedString())
        let arguments = try String(contentsOf: folder.appendingPathComponent("arguments.txt"), encoding: .utf8)
        XCTAssertTrue(arguments.contains("--tools\n\n--strict-mcp-config"), "Claude Code must run without tools")
    }

    func testPlanIsUsedInsteadOfAPIKeys() {
        let env = ClaudeCodeClient.childEnvironment(
            ["ANTHROPIC_API_KEY": "sk-ant-x", "ANTHROPIC_BASE_URL": "https://x", "CLAUDE_CODE_USE_BEDROCK": "1", "HOME": "/Users/a", "PATH": "/usr/bin"],
            binary: "/opt/homebrew/bin/claude"
        )
        XCTAssertNil(env["ANTHROPIC_API_KEY"])
        XCTAssertNil(env["ANTHROPIC_BASE_URL"])
        XCTAssertNil(env["CLAUDE_CODE_USE_BEDROCK"])
        XCTAssertEqual(env["HOME"], "/Users/a")
        XCTAssertTrue(env["PATH"]?.hasPrefix("/opt/homebrew/bin:") == true)
    }

    func testNotSignedInIsExplained() async throws {
        try install("""
        read -r line
        cat <<'EOF'
        {"type":"assistant","message":{"content":[{"type":"text","text":"Not logged in · Please run /login"}]},"error":"authentication_failed"}
        EOF
        """)
        do {
            _ = try await ClaudeCodeClient.shared.executePlan(payload())
            XCTFail("expected an error")
        } catch {
            XCTAssertEqual(error as? ClaudeCodeError, .notSignedIn)
            XCTAssertEqual(LLMErrorClassifier.kind(of: error), .invalidKey)
            let shown = LLMErrorClassifier.present(error, provider: ClaudeCodeClient.routeLabel)
            XCTAssertTrue(shown.message.contains("not signed in"))
        }
    }

    func testPlanLimitSaysWhenItResets() async throws {
        try install("""
        read -r line
        cat <<'EOF'
        {"type":"rate_limit_event","rate_limit_info":{"status":"rejected","resetsAt":1797990000,"rateLimitType":"five_hour"}}
        {"type":"assistant","message":{"content":[{"type":"text","text":"You've hit your limit"}]},"error":"rate_limit"}
        EOF
        """)
        do {
            _ = try await ClaudeCodeClient.shared.executePlan(payload())
            XCTFail("expected an error")
        } catch {
            XCTAssertEqual(error as? ClaudeCodeError, .limitReached(resetsAt: Date(timeIntervalSince1970: 1_797_990_000)))
            XCTAssertFalse(LLMRetryPolicy.isTransient(error))
        }
    }

    func testClosingEarlyReportsWhatItPrinted() async throws {
        try install("echo 'unknown option --tools' >&2; exit 1")
        do {
            _ = try await ClaudeCodeClient.shared.executePlan(payload())
            XCTFail("expected an error")
        } catch let error as ClaudeCodeError {
            guard case .failed = error else { return XCTFail("\(error)") }
        }
    }

    func testCancellingStopsTheProcess() async throws {
        try install("read -r line; echo $$ > \"\(folder.path)/pid\"; trap '' TERM; while :; do sleep 0.1; done")
        let request = payload()
        let task = Task { try await ClaudeCodeClient.shared.executePlan(request) }
        let pidFile = folder.appendingPathComponent("pid")
        for _ in 0..<100 where !FileManager.default.fileExists(atPath: pidFile.path) { try await Task.sleep(for: .milliseconds(50)) }
        task.cancel()
        let started = Date()
        do {
            _ = try await task.value
            XCTFail("expected cancellation")
        } catch {
            XCTAssertTrue(error is CancellationError, "\(error)")
        }
        XCTAssertLessThan(Date().timeIntervalSince(started), 3)
        let pid = try XCTUnwrap(pid_t(String(contentsOf: pidFile, encoding: .utf8).trimmingCharacters(in: .whitespacesAndNewlines)))
        for _ in 0..<80 where kill(pid, 0) == 0 { try await Task.sleep(for: .milliseconds(50)) }
        XCTAssertNotEqual(kill(pid, 0), 0)
    }

    func testAnswerWrappedInAFenceStillWorks() throws {
        var reader = ClaudeCodeEventReader()
        for part in ["```json\n{\"actions\"", ":[{\"op\":\"wait_ms\",\"ms\":5}],\"done\":false}\n```"] {
            _ = try reader.consume(Data(delta(part).utf8))
        }
        _ = try reader.consume(Data(done.utf8))
        let plan = try reader.plan()
        XCTAssertEqual(plan.plan.actions.first?.op, "wait_ms")
        XCTAssertFalse(plan.plan.done)
    }

    func testPlanUsage() async throws {
        try install("""
        read -r a; read -r b
        cat <<'EOF'
        {"type":"control_response","response":{"subtype":"success","request_id":"start","response":{}}}
        {"type":"control_response","response":{"subtype":"success","request_id":"usage","response":{"subscription_type":"max","rate_limits_available":true,"rate_limits":{"five_hour":{"utilization":37,"utilization_precise":36.6,"resets_at":"2026-12-23T03:00:00.123456+00:00"},"seven_day":{"utilization":12,"resets_at":null},"seven_day_opus":null}}}}
        EOF
        sleep 30
        """)
        let read = await ClaudeCodeClient.shared.planUsage()
        let usage = try XCTUnwrap(read)
        XCTAssertEqual(usage.planName, "Max")
        XCTAssertEqual(usage.windows.map(\.name), ["5 hours", "7 days"])
        XCTAssertEqual(usage.windows[0].percentUsed, 36.6, accuracy: 0.01)
        XCTAssertNotNil(usage.windows[0].resetsAt)
    }

    func testAPIKeyAccountHasNoPlanUsage() {
        XCTAssertNil(ClaudePlanSnapshot(response: ["rate_limits_available": false, "rate_limits": NSNull()]))
    }
}
