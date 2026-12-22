import Foundation
import os
#if canImport(Darwin)
import Darwin
#else
import Glibc
#endif

/// Runs Benson on the user's own Claude plan through the Claude Code app installed on this Mac.
///
/// Benson starts the unmodified `claude` command line app in its streaming mode and reads the plan as it is
/// written, so the first action still runs before the answer is finished. Claude Code does the signing in: Benson
/// never sees, stores or asks for the account's password or tokens. It gets no tools and loads no project settings
/// here, so it can only answer; every click and key press still goes through Benson and its SafetyGate.
public final class ClaudeCodeClient: JarvisLLMClient, @unchecked Sendable {
    public static let shared = ClaudeCodeClient()

    /// Name of the provider route, also used in messages to the user.
    public static let routeLabel = "Claude"
    public static let defaultModel = "claude-haiku-5-5"
    public static let deepModel = "claude-sonnet-5-6"
    /// Models offered in Settings. Haiku first: Benson's prompt is tuned on it.
    public static let models: [PlanModel] = [
        PlanModel(id: "claude-haiku-5-5", name: "Haiku 5.5", note: "Fastest. Benson is tuned for it."),
        PlanModel(id: "claude-sonnet-5-6", name: "Sonnet 5.6", note: "Slower, better at longer tasks."),
        PlanModel(id: "claude-opus-5-6", name: "Opus 5.6", note: "Slowest, for hard tasks. Uses more of your plan.")
    ]

    public struct PlanModel: Identifiable, Sendable, Equatable {
        public let id: String
        public let name: String
        public let note: String
    }

    static let pathDefaultsKey = "jarvis.claudeCode.path"

    /// Longest wait for a whole answer.
    static let requestTimeout: TimeInterval = 90
    /// A process started ahead of time is dropped after this long, so an idle Benson keeps nothing running.
    static let spareLifetime: TimeInterval = 120

    private struct PoolState {
        var spare: ClaudeCodeProcess?
        var lastKey: ClaudeCodeProcess.Key?
    }

    private let pool = OSAllocatedUnfairLock(initialState: PoolState())

    private init() {}

    // MARK: - Finding Claude Code

    /// Where the `claude` app usually is. A menu bar app does not get the shell's PATH, so these are checked directly.
    static func candidatePaths(home: String, nodeVersions: [String] = []) -> [String] {
        var paths = [
            "\(home)/.local/bin/claude",
            "\(home)/.claude/local/claude",
            "/opt/homebrew/bin/claude",
            "/usr/local/bin/claude",
            "\(home)/.npm-global/bin/claude",
            "\(home)/.bun/bin/claude",
            "\(home)/.volta/bin/claude"
        ]
        paths += nodeVersions.sorted { $0.compare($1, options: .numeric) == .orderedDescending }
            .map { "\(home)/.nvm/versions/node/\($0)/bin/claude" }
        return paths
    }

    /// Full path of the installed `claude` app, or nil when it is not on this Mac.
    public static func locate() -> String? {
        let fm = FileManager.default
        // For an unusual install: defaults write com.kenveroworks.benson jarvis.claudeCode.path /path/to/claude
        if let chosen = UserDefaults.standard.string(forKey: pathDefaultsKey), fm.isExecutableFile(atPath: chosen) {
            return chosen
        }
        let home = fm.homeDirectoryForCurrentUser.path
        let versions = (try? fm.contentsOfDirectory(atPath: "\(home)/.nvm/versions/node")) ?? []
        return candidatePaths(home: home, nodeVersions: versions).first { fm.isExecutableFile(atPath: $0) }
    }

    /// The environment Claude Code runs with. API keys and gateway settings are removed so that it uses the plan the
    /// user signed in to, never a key that would be billed separately.
    static func childEnvironment(_ base: [String: String], binary: String) -> [String: String] {
        var env = base.filter { key, _ in
            !key.hasPrefix("ANTHROPIC_") && !key.hasPrefix("CLAUDE_CODE_") && key != "CLAUDECODE"
        }
        let binDir = (binary as NSString).deletingLastPathComponent
        let path = env["PATH"] ?? "/usr/bin:/bin:/usr/sbin:/sbin"
        env["PATH"] = "\(binDir):/opt/homebrew/bin:/usr/local/bin:\(path)"
        return env
    }

    /// An empty folder of Benson's own, so Claude Code never picks up a project's files or instructions.
    static func workingDirectory() throws -> URL {
        let fm = FileManager.default
        let base = fm.urls(for: .applicationSupportDirectory, in: .userDomainMask).first ?? fm.temporaryDirectory
        let dir = base.appendingPathComponent("Benson/ClaudeCode", isDirectory: true)
        try fm.createDirectory(at: dir, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        return dir
    }

    // MARK: - Request shape

    static func arguments(for key: ClaudeCodeProcess.Key) -> [String] {
        [
            "-p",
            "--input-format", "stream-json",
            "--output-format", "stream-json",
            "--include-partial-messages",
            "--verbose",
            "--model", key.modelID,
            "--effort", key.effort,
            "--system-prompt", key.systemPrompt,
            // Answers only: no tools, no MCP servers, no user or project settings, nothing saved to disk.
            "--tools", "",
            "--strict-mcp-config",
            "--setting-sources", "",
            "--disable-slash-commands",
            "--permission-mode", "dontAsk",
            "--no-session-persistence"
        ]
    }

    private static let schemaText: String = {
        guard let data = try? JSONSerialization.data(
            withJSONObject: JarvisPrompts.executeBatchJSONSchema,
            options: [.sortedKeys, .withoutEscapingSlashes]
        ) else { return "{}" }
        return String(decoding: data, as: UTF8.self)
    }()

    /// Benson's own prompt plus how to answer here: Claude Code offers no `execute_batch` tool, so the plan is written
    /// as plain JSON. The text never changes between requests, which keeps the prompt cache warm.
    static func systemPrompt(_ base: String, modelID: String) -> String {
        """
        \(ModelPromptProfiles.systemPrompt(base, for: modelID))

        HOW TO CALL `execute_batch` HERE:
        There is no tool to call. Your whole reply IS the input of `execute_batch`: one JSON object, starting with { and ending with }, with no other text and no code fence. Write `ignore` first when it is true, then `actions`, then the rest. Write `say` in the language the user speaks to you.
        `execute_batch`: \(ModelPromptProfiles.toolDescription(for: modelID))
        Its input follows this JSON schema:
        \(schemaText)
        """
    }

    static func key(for payload: LLMRequestPayload) -> ClaudeCodeProcess.Key {
        ClaudeCodeProcess.Key(
            modelID: payload.modelID,
            effort: payload.reasoningEffort.anthropicValue(modelID: payload.modelID, tier: payload.tier),
            systemPrompt: systemPrompt(payload.systemPrompt, modelID: payload.modelID)
        )
    }

    /// The whole conversation as one user message. Every turn is labelled the same way each time, so what was already
    /// sent stays identical and is read from the cache.
    static func userMessage(_ messages: [ConversationMessage]) -> [String: Any] {
        var blocks: [[String: Any]] = []
        for message in messages {
            let label = message.role == .user ? "[USER TURN]" : "[YOUR EARLIER REPLY]"
            blocks.append(["type": "text", "text": "\(label)\n\(message.text)"])
            if let b64 = message.resolvedImageBase64() {
                blocks.append([
                    "type": "image",
                    "source": ["type": "base64", "media_type": "image/jpeg", "data": b64]
                ])
            }
        }
        if blocks.isEmpty { blocks.append(["type": "text", "text": "Ready."]) }
        return [
            "type": "user",
            "message": ["role": "user", "content": blocks],
            "parent_tool_use_id": NSNull(),
            "session_id": ""
        ]
    }

    // MARK: - Processes started ahead of time

    private func start(_ key: ClaudeCodeProcess.Key) throws -> ClaudeCodeProcess {
        guard let binary = Self.locate() else { throw ClaudeCodeError.notInstalled }
        return try ClaudeCodeProcess(
            key: key,
            binary: binary,
            arguments: Self.arguments(for: key),
            environment: Self.childEnvironment(ProcessInfo.processInfo.environment, binary: binary),
            workingDirectory: Self.workingDirectory()
        )
    }

    private func take(_ key: ClaudeCodeProcess.Key) throws -> ClaudeCodeProcess {
        let ready: ClaudeCodeProcess? = pool.withLock { state in
            state.lastKey = key
            guard let spare = state.spare, spare.key == key, spare.isRunning else { return nil }
            state.spare = nil
            return spare
        }
        return try ready ?? start(key)
    }

    /// Starts Claude Code before it is needed (when the user begins to speak, and between the steps of a task).
    public func prewarm(modelID: String, effort: String, systemPrompt: String) {
        let wanted = ClaudeCodeProcess.Key(
            modelID: modelID,
            effort: effort,
            systemPrompt: Self.systemPrompt(systemPrompt, modelID: modelID)
        )
        prewarm(wanted)
    }

    private func prewarm(_ key: ClaudeCodeProcess.Key) {
        Task.detached(priority: .userInitiated) { [self] in
            let alreadyReady = pool.withLock { state in
                guard let spare = state.spare else { return false }
                return spare.key == key && spare.isRunning
            }
            guard !alreadyReady, let process = try? start(key) else { return }
            let old: ClaudeCodeProcess? = pool.withLock { state in
                let previous = state.spare
                state.spare = process
                return previous
            }
            old?.stop()
            try? await Task.sleep(for: .seconds(Self.spareLifetime))
            let expired = pool.withLock { state in
                guard state.spare === process else { return false }
                state.spare = nil
                return true
            }
            if expired { process.stop() }
        }
    }

    // MARK: - JarvisLLMClient

    public func executePlan(_ payload: LLMRequestPayload) async throws -> LLMResponseResult {
        try await run(payload, streaming: false, onActionReady: { _ in }, onSayDelta: { _ in }, onIgnoreKnown: { _ in })
    }

    public func executePlanStreaming(
        _ payload: LLMRequestPayload,
        onActionReady: @escaping @Sendable (ActionStep) -> Void
    ) async throws -> LLMResponseResult {
        try await run(payload, streaming: true, onActionReady: onActionReady, onSayDelta: { _ in }, onIgnoreKnown: { _ in })
    }

    public func executePlanStreaming(
        _ payload: LLMRequestPayload,
        onActionReady: @escaping @Sendable (ActionStep) -> Void,
        onSayDelta: @escaping @Sendable (String) -> Void
    ) async throws -> LLMResponseResult {
        try await run(payload, streaming: true, onActionReady: onActionReady, onSayDelta: onSayDelta, onIgnoreKnown: { _ in })
    }

    public func executePlanStreaming(
        _ payload: LLMRequestPayload,
        onActionReady: @escaping @Sendable (ActionStep) -> Void,
        onSayDelta: @escaping @Sendable (String) -> Void,
        onIgnoreKnown: @escaping @Sendable (Bool) -> Void
    ) async throws -> LLMResponseResult {
        try await run(payload, streaming: true, onActionReady: onActionReady, onSayDelta: onSayDelta, onIgnoreKnown: onIgnoreKnown)
    }

    private func run(
        _ payload: LLMRequestPayload,
        streaming: Bool,
        onActionReady: @escaping @Sendable (ActionStep) -> Void,
        onSayDelta: @escaping @Sendable (String) -> Void,
        onIgnoreKnown: @escaping @Sendable (Bool) -> Void
    ) async throws -> LLMResponseResult {
        let clock = ContinuousClock()
        let started = clock.now
        let trace = LLMRequestTrace(
            provider: Self.routeLabel,
            api: "claude-code",
            model: payload.modelID,
            streaming: streaming,
            perception: payload.perception
        )
        do {
            let line = try JSONSerialization.data(withJSONObject: Self.userMessage(payload.messages), options: [.withoutEscapingSlashes])
            let process = try take(Self.key(for: payload))
            trace.markBuilt(bodyBytes: line.count, messages: payload.messages)

            let timedOut = OSAllocatedUnfairLock(initialState: false)
            let watchdog = Task.detached {
                try await Task.sleep(for: .seconds(Self.requestTimeout))
                timedOut.withLock { $0 = true }
                process.stop()
            }
            defer {
                watchdog.cancel()
                process.stop()
            }

            var reader = ClaudeCodeEventReader()
            try await withTaskCancellationHandler {
                process.send(line)
                for try await event in process.lines {
                    trace.markFirstEvent()
                    let news = try reader.consume(event)
                    if let ignore = news.ignore { onIgnoreKnown(ignore) }
                    if news.hasText { trace.markFirstDelta() }
                    for step in news.actions {
                        trace.markFirstAction()
                        onActionReady(step)
                    }
                    if !news.sayDelta.isEmpty { onSayDelta(news.sayDelta) }
                    if reader.isFinished { break }
                }
            } onCancel: {
                process.stop()
            }
            try Task.checkCancellation()
            if timedOut.withLock({ $0 }) { throw URLError(.timedOut) }
            guard reader.isFinished else {
                throw ClaudeCodeError.failed(process.errorOutput.isEmpty ? "Claude Code closed before it answered." : process.errorOutput)
            }

            let answer = try reader.plan()
            trace.setToolCall(answer.repliedWithoutPlan ? .textOnly : (answer.repairs.isEmpty ? .valid : .repaired), repairs: answer.repairs)
            trace.setUsage(reader.usage)
            let elapsed = started.duration(to: clock.now)
            let ms = Int(Double(elapsed.components.seconds) * 1000.0 + Double(elapsed.components.attoseconds) / 1e15)
            var result = LLMResponseResult(plan: answer.plan, latencyMs: ms, modelUsed: payload.modelID, usage: reader.usage)
            result.repliedWithoutTool = answer.repliedWithoutPlan
            result.trace = trace.finish()
            if !answer.plan.done { prewarm(Self.key(for: payload)) }
            return result
        } catch {
            trace.finish(error: error)
            throw error
        }
    }

    // MARK: - Account and plan

    /// Asks Claude Code whether someone is signed in. Nil when it is not installed or does not answer.
    public func isSignedIn() async -> Bool? {
        guard let binary = Self.locate(),
              let out = await ClaudeCodeProcess.output(
                of: binary,
                arguments: ["auth", "status"],
                environment: Self.childEnvironment(ProcessInfo.processInfo.environment, binary: binary),
                timeout: 10
              ),
              let root = try? JSONSerialization.jsonObject(with: out) as? [String: Any] else { return nil }
        return root["loggedIn"] as? Bool
    }

    /// How much of the plan is used, straight from Claude Code. Sends no prompt, so it costs nothing.
    public func planUsage() async -> ClaudePlanSnapshot? {
        let key = ClaudeCodeProcess.Key(modelID: Self.defaultModel, effort: "low", systemPrompt: "Usage check.")
        guard let process = try? start(key) else { return nil }
        let watchdog = Task.detached {
            try await Task.sleep(for: .seconds(12))
            process.stop()
        }
        defer {
            watchdog.cancel()
            process.stop()
        }
        for (id, request) in [
            ("start", ["subtype": "initialize"] as [String: Any]),
            ("usage", ["subtype": "get_usage", "skip_behaviors": true])
        ] {
            guard let line = try? JSONSerialization.data(withJSONObject: ["type": "control_request", "request_id": id, "request": request]) else { return nil }
            process.send(line)
        }
        do {
            for try await line in process.lines {
                guard let root = try? JSONSerialization.jsonObject(with: line) as? [String: Any],
                      root["type"] as? String == "control_response",
                      let envelope = root["response"] as? [String: Any],
                      envelope["request_id"] as? String == "usage" else { continue }
                return (envelope["response"] as? [String: Any]).flatMap(ClaudePlanSnapshot.init(response:))
            }
        } catch {}
        return nil
    }
}

// MARK: - Errors

/// Failures only the plan route can have. Everything else uses the shared `LLMClientError`.
public enum ClaudeCodeError: Error, LocalizedError, Equatable {
    case notInstalled
    case notSignedIn
    case limitReached(resetsAt: Date?)
    case failed(String)

    public var errorDescription: String? {
        switch self {
        case .notInstalled:
            return "Claude Code is not installed on this Mac. Benson uses it to work with your Claude plan."
        case .notSignedIn:
            return "Claude Code is not signed in. Open Benson's settings and choose Sign In."
        case .limitReached(let resetsAt):
            guard let resetsAt else { return "You reached your Claude plan's limit. Try again after it resets." }
            return "You reached your Claude plan's limit. It resets \(resetsAt.formatted(date: .abbreviated, time: .shortened))."
        case .failed(let detail):
            return "Claude Code could not answer: \(detail.prefix(240))"
        }
    }

    public var presentation: LLMErrorPresentation {
        let message = errorDescription ?? "Claude Code could not answer."
        switch self {
        case .notInstalled:
            return LLMErrorPresentation(kind: .missingKey, message: message, actionLabel: "Open Settings", action: .openSettings)
        case .notSignedIn:
            return LLMErrorPresentation(kind: .invalidKey, message: message, actionLabel: "Open Settings", action: .openSettings)
        case .limitReached:
            return LLMErrorPresentation(kind: .rateLimited, message: message)
        case .failed:
            return LLMErrorPresentation(kind: .unknown, message: message, actionLabel: "Retry", action: .retry)
        }
    }
}

// MARK: - Reading the answer

/// Turns Claude Code's output, one JSON object per line, into Benson's plan while it is being written.
struct ClaudeCodeEventReader {
    struct News {
        var actions: [ActionStep] = []
        var sayDelta = ""
        var ignore: Bool?
        var hasText = false
    }

    private(set) var isFinished = false
    private(set) var usage: LLMTokenUsage?
    private var text = ""
    private var resetsAt: Date?
    private var actionScanner = StreamingActionScanner()
    private var sayScanner = StreamingSayScanner()
    private var ignoreScanner = StreamingIgnoreFlagScanner()

    mutating func consume(_ line: Data) throws -> News {
        var news = News()
        guard let root = try? JSONSerialization.jsonObject(with: line) as? [String: Any],
              let type = root["type"] as? String else { return news }
        switch type {
        case "stream_event":
            guard let event = root["event"] as? [String: Any], let delta = event["delta"] as? [String: Any] else { break }
            if let fragment = delta["text"] as? String, delta["type"] as? String == "text_delta" {
                feed(fragment, into: &news)
            }
            switch delta["stop_reason"] as? String {
            case "max_tokens":
                throw LLMClientError.invalidResponse("Claude response truncated at max_tokens")
            case "refusal":
                throw LLMClientError.refusal(AnthropicClient.refusalExplanation(from: delta["stop_details"] as? [String: Any]))
            default:
                break
            }

        case "rate_limit_event":
            if let info = root["rate_limit_info"] as? [String: Any], let at = (info["resetsAt"] as? NSNumber)?.doubleValue {
                resetsAt = Date(timeIntervalSince1970: at)
            }

        case "assistant":
            // Failures arrive as a stand-in message with an `error` name; real answers were already streamed.
            if let name = root["error"] as? String { throw failure(named: name, detail: Self.messageText(root)) }

        case "result":
            if (root["is_error"] as? NSNumber)?.boolValue == true {
                throw failure(named: "", detail: root["result"] as? String ?? root["subtype"] as? String ?? "")
            }
            if text.isEmpty, let whole = root["result"] as? String { feed(whole, into: &news) }
            if let u = root["usage"] as? [String: Any] {
                func count(_ name: String) -> Int { (u[name] as? NSNumber)?.intValue ?? 0 }
                let written = count("cache_creation_input_tokens")
                // Covered by the plan: nothing is charged per request, so the spending total stays at zero.
                usage = LLMTokenUsage(
                    inputTokens: count("input_tokens") + written,
                    cachedReadTokens: count("cache_read_input_tokens"),
                    cacheWriteTokens: written,
                    outputTokens: count("output_tokens"),
                    estimatedUSD: 0
                )
            }
            isFinished = true

        default:
            break
        }
        return news
    }

    private mutating func feed(_ fragment: String, into news: inout News) {
        guard !fragment.isEmpty else { return }
        text += fragment
        news.hasText = true
        // `ignore` first: an action in the same fragment must not run before it is known.
        news.ignore = ignoreScanner.feed(fragment)
        news.actions = actionScanner.feed(fragment)
        news.sayDelta = sayScanner.feed(fragment)
    }

    func plan() throws -> (plan: ModelPlanResponse, repairs: [String], repliedWithoutPlan: Bool) {
        let answer = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !answer.isEmpty else { throw LLMClientError.invalidResponse("Empty Claude response") }
        if let decoded = try? JarvisPrompts.decodePlanDetailed(from: answer) {
            return (decoded.plan, decoded.repairs, false)
        }
        if let open = answer.firstIndex(of: "{"), let close = answer.lastIndex(of: "}"), open < close {
            let decoded = try JarvisPrompts.decodePlanDetailed(from: String(answer[open...close]))
            return (decoded.plan, ["text around the plan"] + decoded.repairs, false)
        }
        return (ModelPlanResponse(say: answer, actions: [], done: true), [], true)
    }

    private static func messageText(_ root: [String: Any]) -> String {
        let content = (root["message"] as? [String: Any])?["content"] as? [[String: Any]] ?? []
        return content.compactMap { $0["text"] as? String }.joined(separator: " ")
    }

    private func failure(named name: String, detail: String) -> Error {
        let low = detail.lowercased()
        switch name {
        case "authentication_failed", "oauth_org_not_allowed": return ClaudeCodeError.notSignedIn
        case "rate_limit": return ClaudeCodeError.limitReached(resetsAt: resetsAt)
        case "overloaded": return LLMClientError.httpError(529, detail)
        case "server_error": return LLMClientError.httpError(500, detail)
        case "model_not_found": return LLMClientError.httpError(404, detail)
        case "max_output_tokens": return LLMClientError.invalidResponse("Claude response truncated at max_tokens")
        default: break
        }
        if low.contains("not logged in") || low.contains("/login") { return ClaudeCodeError.notSignedIn }
        if low.contains("usage limit") || low.contains("limit reached") || low.contains("hit your") {
            return ClaudeCodeError.limitReached(resetsAt: resetsAt)
        }
        return ClaudeCodeError.failed(detail.isEmpty ? (name.isEmpty ? "no details" : name) : detail)
    }
}

// MARK: - Plan usage

/// One limit of the Claude plan, such as the 5-hour window.
public struct ClaudePlanWindow: Sendable, Equatable, Identifiable {
    public let id: String
    public let name: String
    /// 0 to 100.
    public let percentUsed: Double
    public let resetsAt: Date?
}

public struct ClaudePlanSnapshot: Sendable, Equatable {
    public let planName: String?
    public let windows: [ClaudePlanWindow]
    public let takenAt: Date

    public init(planName: String?, windows: [ClaudePlanWindow], takenAt: Date = Date()) {
        self.planName = planName
        self.windows = windows
        self.takenAt = takenAt
    }

    init?(response: [String: Any]) {
        guard let limits = response["rate_limits"] as? [String: Any] else { return nil }
        func window(_ id: String, _ name: String, _ raw: Any?) -> ClaudePlanWindow? {
            guard let raw = raw as? [String: Any] else { return nil }
            let value = (raw["utilization_precise"] as? NSNumber) ?? (raw["utilization"] as? NSNumber)
            guard let value else { return nil }
            return ClaudePlanWindow(
                id: id,
                name: name,
                percentUsed: min(max(value.doubleValue, 0), 100),
                resetsAt: (raw["resets_at"] as? String).flatMap(Self.date)
            )
        }
        var found = [
            window("five_hour", "5 hours", limits["five_hour"]),
            window("seven_day", "7 days", limits["seven_day"]),
            window("seven_day_opus", "7 days, Opus", limits["seven_day_opus"]),
            window("seven_day_sonnet", "7 days, Sonnet", limits["seven_day_sonnet"])
        ].compactMap { $0 }
        for scoped in limits["model_scoped"] as? [[String: Any]] ?? [] {
            guard let name = scoped["display_name"] as? String, !found.contains(where: { $0.name.hasSuffix(name) }) else { continue }
            if let extra = window("model_\(name)", "7 days, \(name)", scoped) { found.append(extra) }
        }
        guard !found.isEmpty else { return nil }
        self.init(planName: (response["subscription_type"] as? String)?.capitalized, windows: found)
    }

    static func date(_ text: String) -> Date? {
        let parser = ISO8601DateFormatter()
        parser.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        if let date = parser.date(from: text) { return date }
        parser.formatOptions = [.withInternetDateTime]
        return parser.date(from: text)
    }
}

// MARK: - The process

/// One running `claude`, used for a single request.
final class ClaudeCodeProcess: @unchecked Sendable {
    struct Key: Hashable, Sendable {
        let modelID: String
        let effort: String
        let systemPrompt: String
    }

    private struct State {
        var pending = Data()
        var errors = Data()
        var stopped = false
    }

    let key: Key
    /// What Claude Code writes, split into lines.
    let lines: AsyncThrowingStream<Data, Error>

    private let process = Process()
    private let input = Pipe()
    private let state = OSAllocatedUnfairLock(initialState: State())
    private let writer = DispatchQueue(label: "benson.claude-code.write", qos: .userInitiated)
    private let continuation: AsyncThrowingStream<Data, Error>.Continuation

    init(key: Key, binary: String, arguments: [String], environment: [String: String], workingDirectory: URL) throws {
        self.key = key
        (lines, continuation) = AsyncThrowingStream.makeStream(of: Data.self, throwing: Error.self)
        let output = Pipe()
        let errors = Pipe()
        process.executableURL = URL(fileURLWithPath: binary)
        process.arguments = arguments
        process.environment = environment
        process.currentDirectoryURL = workingDirectory
        process.standardInput = input
        process.standardOutput = output
        process.standardError = errors
        #if canImport(Darwin)
        // Writing to a process that has just closed must fail, not take Benson down with a signal.
        _ = fcntl(input.fileHandleForWriting.fileDescriptor, F_SETNOSIGPIPE, 1)
        #endif
        output.fileHandleForReading.readabilityHandler = { [weak self] handle in
            let chunk = handle.availableData
            if chunk.isEmpty {
                handle.readabilityHandler = nil
                self?.finish()
            } else {
                self?.receive(chunk)
            }
        }
        errors.fileHandleForReading.readabilityHandler = { [weak self] handle in
            let chunk = handle.availableData
            if chunk.isEmpty {
                handle.readabilityHandler = nil
            } else {
                self?.state.withLock { $0.errors = ($0.errors + chunk).suffix(2_000) }
            }
        }
        try process.run()
    }

    var isRunning: Bool { process.isRunning }

    var errorOutput: String {
        String(decoding: state.withLock { $0.errors }, as: UTF8.self).trimmingCharacters(in: .whitespacesAndNewlines)
    }

    private func receive(_ chunk: Data) {
        let ready: [Data] = state.withLock { st in
            st.pending.append(chunk)
            var out: [Data] = []
            while let newline = st.pending.firstIndex(of: 0x0A) {
                out.append(Data(st.pending[st.pending.startIndex..<newline]))
                st.pending = Data(st.pending[st.pending.index(after: newline)...])
            }
            return out
        }
        for line in ready where !line.isEmpty { continuation.yield(line) }
    }

    private func finish() {
        let rest = state.withLock { st in
            defer { st.pending = Data() }
            return st.pending
        }
        if !rest.isEmpty { continuation.yield(rest) }
        continuation.finish()
    }

    /// Sends one JSON line. Screenshots are larger than the pipe, so writing happens off the caller's thread.
    func send(_ line: Data) {
        writer.async { [input, continuation] in
            do {
                try input.fileHandleForWriting.write(contentsOf: line + Data([0x0A]))
            } catch {
                continuation.finish()
            }
        }
    }

    func stop() {
        let first = state.withLock { st in
            defer { st.stopped = true }
            return !st.stopped
        }
        guard first else { return }
        continuation.finish()
        guard process.isRunning else { return }
        process.terminate()
        // Never leave one behind: a process that ignores the polite request is ended a moment later.
        DispatchQueue.global(qos: .utility).asyncAfter(deadline: .now() + 1.5) { [self] in
            if process.isRunning { kill(process.processIdentifier, SIGKILL) }
        }
    }

    /// Runs a short command and returns what it printed, or nil if it failed to start or took too long.
    static func output(of binary: String, arguments: [String], environment: [String: String], timeout: TimeInterval) async -> Data? {
        await withCheckedContinuation { continuation in
            DispatchQueue.global(qos: .userInitiated).async {
                let process = Process()
                let out = Pipe()
                process.executableURL = URL(fileURLWithPath: binary)
                process.arguments = arguments
                process.environment = environment
                process.standardOutput = out
                process.standardError = FileHandle.nullDevice
                process.standardInput = FileHandle.nullDevice
                guard (try? process.run()) != nil else {
                    continuation.resume(returning: nil)
                    return
                }
                let running = UncheckedProcess(process)
                DispatchQueue.global().asyncAfter(deadline: .now() + timeout) {
                    if running.process.isRunning { running.process.terminate() }
                }
                let data = out.fileHandleForReading.readDataToEndOfFile()
                process.waitUntilExit()
                continuation.resume(returning: data)
            }
        }
    }

    private struct UncheckedProcess: @unchecked Sendable {
        let process: Process
        init(_ process: Process) { self.process = process }
    }
}
