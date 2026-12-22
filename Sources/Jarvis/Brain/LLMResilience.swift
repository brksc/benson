import Foundation
import os

// MARK: - Retry hints from response headers

/// What the provider said about retrying a failed request (`retry-after`, `x-should-retry`).
public struct LLMRetryHint: Sendable, Equatable {
    public var retryAfterSeconds: Double?
    public var shouldRetry: Bool?

    public init(retryAfterSeconds: Double? = nil, shouldRetry: Bool? = nil) {
        self.retryAfterSeconds = retryAfterSeconds
        self.shouldRetry = shouldRetry
    }

    public init(headers: [AnyHashable: Any]) {
        var retryAfter: Double?
        var should: Bool?
        for (rawKey, rawValue) in headers {
            guard let key = (rawKey as? String)?.lowercased() else { continue }
            let value = (rawValue as? String) ?? "\(rawValue)"
            switch key {
            case "retry-after":
                retryAfter = LLMRetryPolicy.parseRetryAfter(value)
            case "retry-after-ms":
                if let ms = Double(value.trimmingCharacters(in: .whitespaces)), ms >= 0 {
                    retryAfter = ms / 1000.0
                }
            case "x-should-retry":
                let low = value.trimmingCharacters(in: .whitespaces).lowercased()
                if low == "true" { should = true } else if low == "false" { should = false }
            default:
                break
            }
        }
        self.retryAfterSeconds = retryAfter
        self.shouldRetry = should
    }

    public var isEmpty: Bool { retryAfterSeconds == nil && shouldRetry == nil }
}

/// Carries the latest retry hint from the HTTP layer back to the retry loop without changing client signatures.
public final class LLMRetryHintBox: @unchecked Sendable {
    private let lock = OSAllocatedUnfairLock<LLMRetryHint?>(initialState: nil)

    public init() {}

    public func store(_ hint: LLMRetryHint?) {
        lock.withLock { $0 = hint }
    }

    public var hint: LLMRetryHint? {
        lock.withLock { $0 }
    }
}

public enum LLMRetryContext {
    /// Set by `LLMRetryPolicy.run*` for the duration of one attempt. The HTTP layer writes into it.
    @TaskLocal public static var hintBox: LLMRetryHintBox?

    public static func record(response: URLResponse?) {
        guard let box = hintBox, let http = response as? HTTPURLResponse else { return }
        let hint = LLMRetryHint(headers: http.allHeaderFields)
        box.store(hint.isEmpty ? nil : hint)
    }
}

// MARK: - Retry policy

/// Retries transient provider failures (408, 409, 429, 5xx including 529, dropped connections) up to twice with
/// backoff, following `x-should-retry` and `retry-after`, and only while nothing has been emitted to the caller.
/// Once an action or a reply fragment has streamed out, the request is never repeated.
public enum LLMRetryPolicy {
    public static let maxRetries = 2
    /// A `retry-after` longer than this is not waited out: the user gets a clear message instead of a hang.
    public static let maxHonoredRetryAfterSeconds: Double = 10
    public static let baseBackoffSeconds: Double = 0.5
    public static let maxBackoffSeconds: Double = 8

    public enum Decision: Equatable, Sendable {
        case retry(afterSeconds: Double)
        case fail
    }

    /// Accepts delta seconds ("3", "1.5") or an HTTP date.
    public static func parseRetryAfter(_ raw: String?) -> Double? {
        guard let trimmed = raw?.trimmingCharacters(in: .whitespacesAndNewlines), !trimmed.isEmpty else { return nil }
        if let secs = Double(trimmed) {
            return secs >= 0 ? secs : nil
        }
        let fmt = DateFormatter()
        fmt.locale = Locale(identifier: "en_US_POSIX")
        fmt.timeZone = TimeZone(identifier: "GMT")
        fmt.dateFormat = "EEE, dd MMM yyyy HH:mm:ss zzz"
        if let date = fmt.date(from: trimmed) {
            return max(0, date.timeIntervalSinceNow)
        }
        return nil
    }

    public static func isRetryableStatus(_ status: Int) -> Bool {
        status == 408 || status == 409 || status == 429 || status >= 500
    }

    /// Billing and hard quota failures arrive as 429 or 400 but never clear by waiting a second.
    public static func bodySaysDoNotRetry(_ body: String) -> Bool {
        let low = body.lowercased()
        return low.contains("enforced_spend_limit_reached")
            || low.contains("insufficient_quota")
            || low.contains("billing_not_active")
            || low.contains("billing_error")
    }

    public static func isTransient(_ error: Error, hint: LLMRetryHint? = nil) -> Bool {
        if error is CancellationError { return false }
        if let llm = error as? LLMClientError {
            switch llm {
            case .httpError(let status, let body):
                if bodySaysDoNotRetry(body) { return false }
                if let should = hint?.shouldRetry { return should }
                return isRetryableStatus(status)
            case .serverStreamError(let type, let message):
                if bodySaysDoNotRetry(message) { return false }
                return ["overloaded_error", "api_error", "server_error", "timeout_error", "rate_limit_error", "rate_limit_exceeded"].contains(type.lowercased())
            case .missingAPIKey, .invalidEndpoint, .invalidResponse, .refusal:
                return false
            }
        }
        let ns = error as NSError
        guard ns.domain == NSURLErrorDomain else { return false }
        switch ns.code {
        case NSURLErrorTimedOut,
             NSURLErrorNetworkConnectionLost,
             NSURLErrorCannotConnectToHost,
             NSURLErrorCannotFindHost,
             NSURLErrorDNSLookupFailed,
             NSURLErrorNotConnectedToInternet,
             NSURLErrorSecureConnectionFailed,
             NSURLErrorBadServerResponse,
             NSURLErrorResourceUnavailable:
            return true
        default:
            return false
        }
    }

    /// `attempt` counts retries already made (0 for the first failure). `jitter` is 0...1.
    public static func decision(
        for error: Error,
        attempt: Int,
        hint: LLMRetryHint?,
        emittedOutput: Bool,
        jitter: Double = 0.5
    ) -> Decision {
        guard !emittedOutput, attempt < maxRetries, isTransient(error, hint: hint) else { return .fail }
        if let retryAfter = hint?.retryAfterSeconds {
            guard retryAfter <= maxHonoredRetryAfterSeconds else { return .fail }
            return .retry(afterSeconds: max(0.05, retryAfter))
        }
        let exp = min(maxBackoffSeconds, baseBackoffSeconds * pow(2.0, Double(attempt)))
        let clampedJitter = min(max(jitter, 0), 1)
        return .retry(afterSeconds: exp * (0.75 + 0.5 * clampedJitter))
    }

    private final class EmittedFlag: @unchecked Sendable {
        private let lock = OSAllocatedUnfairLock(initialState: false)
        func set() { lock.withLock { $0 = true } }
        var value: Bool { lock.withLock { $0 } }
    }

    public typealias Sleeper = @Sendable (Double) async throws -> Void

    public static let defaultSleeper: Sleeper = { seconds in
        try await Task.sleep(nanoseconds: UInt64(max(0, seconds) * 1_000_000_000))
    }

    /// Runs one streaming request with retries. The callbacks passed to `attempt` mark the request as having
    /// produced output, after which a failure is final.
    public static func runStreaming(
        onActionReady: @escaping @Sendable (ActionStep) -> Void,
        onSayDelta: @escaping @Sendable (String) -> Void,
        sleeper: Sleeper = defaultSleeper,
        onRetry: (@Sendable (_ attempt: Int, _ delay: Double, _ error: Error) -> Void)? = nil,
        attempt: @Sendable (
            _ onActionReady: @escaping @Sendable (ActionStep) -> Void,
            _ onSayDelta: @escaping @Sendable (String) -> Void
        ) async throws -> LLMResponseResult
    ) async throws -> LLMResponseResult {
        try await runStreaming(
            onActionReady: onActionReady,
            onSayDelta: onSayDelta,
            onIgnoreKnown: { _ in },
            sleeper: sleeper,
            onRetry: onRetry
        ) { onA, onS, _ in
            try await attempt(onA, onS)
        }
    }

    /// Streaming retry loop with an early `onIgnoreKnown` barrier: once `onActionReady`, `onSayDelta`, or
    /// `onIgnoreKnown` fires, caller gate state has changed and the request is never repeated on a stale gate.
    public static func runStreaming(
        onActionReady: @escaping @Sendable (ActionStep) -> Void,
        onSayDelta: @escaping @Sendable (String) -> Void,
        onIgnoreKnown: @escaping @Sendable (Bool) -> Void,
        sleeper: Sleeper = defaultSleeper,
        onRetry: (@Sendable (_ attempt: Int, _ delay: Double, _ error: Error) -> Void)? = nil,
        attempt: @Sendable (
            _ onActionReady: @escaping @Sendable (ActionStep) -> Void,
            _ onSayDelta: @escaping @Sendable (String) -> Void,
            _ onIgnoreKnown: @escaping @Sendable (Bool) -> Void
        ) async throws -> LLMResponseResult
    ) async throws -> LLMResponseResult {
        let emitted = EmittedFlag()
        var retries = 0
        while true {
            let box = LLMRetryHintBox()
            do {
                return try await LLMRetryContext.$hintBox.withValue(box) {
                    try await attempt(
                        { step in
                            emitted.set()
                            onActionReady(step)
                        },
                        { delta in
                            emitted.set()
                            onSayDelta(delta)
                        },
                        { flag in
                            emitted.set()
                            onIgnoreKnown(flag)
                        }
                    )
                }
            } catch {
                if Task.isCancelled { throw error }
                let verdict = decision(
                    for: error,
                    attempt: retries,
                    hint: box.hint,
                    emittedOutput: emitted.value,
                    jitter: Double.random(in: 0...1)
                )
                guard case .retry(let delay) = verdict else { throw error }
                retries += 1
                onRetry?(retries, delay, error)
                try await sleeper(delay)
            }
        }
    }

    /// Non-streaming variant: nothing is emitted before the response is complete.
    public static func run(
        sleeper: Sleeper = defaultSleeper,
        onRetry: (@Sendable (_ attempt: Int, _ delay: Double, _ error: Error) -> Void)? = nil,
        attempt: @Sendable () async throws -> LLMResponseResult
    ) async throws -> LLMResponseResult {
        var retries = 0
        while true {
            let box = LLMRetryHintBox()
            do {
                return try await LLMRetryContext.$hintBox.withValue(box) {
                    try await attempt()
                }
            } catch {
                if Task.isCancelled { throw error }
                let verdict = decision(
                    for: error,
                    attempt: retries,
                    hint: box.hint,
                    emittedOutput: false,
                    jitter: Double.random(in: 0...1)
                )
                guard case .retry(let delay) = verdict else { throw error }
                retries += 1
                onRetry?(retries, delay, error)
                try await sleeper(delay)
            }
        }
    }
}

// MARK: - Plain-language error classification

public enum LLMErrorKind: String, Sendable, Equatable {
    case missingKey
    case invalidKey
    case billing
    case permission
    case modelNotFound
    case rateLimited
    case overloaded
    case serverError
    case timeout
    case offline
    case network
    case requestTooLarge
    case badRequest
    case refusal
    case truncated
    case invalidOutput
    case invalidEndpoint
    case unknown
}

public enum LLMErrorAction: String, Sendable, Equatable {
    case openSettings
    case retry
    case newSession
}

public struct LLMErrorPresentation: Sendable, Equatable {
    public let kind: LLMErrorKind
    /// One or two plain sentences that say what went wrong and what to do next.
    public let message: String
    public let actionLabel: String?
    public let action: LLMErrorAction?

    public init(kind: LLMErrorKind, message: String, actionLabel: String? = nil, action: LLMErrorAction? = nil) {
        self.kind = kind
        self.message = message
        self.actionLabel = actionLabel
        self.action = action
    }
}

public enum LLMErrorClassifier {
    /// Pulls `error.type` and `error.message` (plus `error.details.error_code` or `error.code`) out of a JSON error body.
    public static func parseErrorBody(_ body: String) -> (type: String?, message: String?, code: String?) {
        guard let start = body.firstIndex(of: "{"),
              let data = String(body[start...]).data(using: .utf8),
              let root = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else {
            return (nil, nil, nil)
        }
        let err = (root["error"] as? [String: Any]) ?? root
        let type = err["type"] as? String
        let message = err["message"] as? String
        let details = err["details"] as? [String: Any]
        let code = (details?["error_code"] as? String) ?? (err["code"] as? String)
        return (type, message, code)
    }

    public static func kind(of error: Error) -> LLMErrorKind {
        if let plan = error as? ClaudeCodeError { return plan.presentation.kind }
        if let llm = error as? LLMClientError {
            switch llm {
            case .missingAPIKey:
                return .missingKey
            case .invalidEndpoint:
                return .invalidEndpoint
            case .refusal:
                return .refusal
            case .invalidResponse(let detail):
                return detail.lowercased().contains("max_tokens") || detail.lowercased().contains("incomplete")
                    ? .truncated
                    : .invalidOutput
            case .serverStreamError(let type, let message):
                if LLMRetryPolicy.bodySaysDoNotRetry(message) { return .billing }
                switch type.lowercased() {
                case "overloaded_error": return .overloaded
                case "rate_limit_error", "rate_limit_exceeded": return .rateLimited
                case "timeout_error": return .timeout
                case "authentication_error", "invalid_api_key": return .invalidKey
                case "billing_error", "insufficient_quota": return .billing
                case "permission_error": return .permission
                case "invalid_request_error": return .badRequest
                default: return .serverError
                }
            case .httpError(let status, let body):
                let parsed = parseErrorBody(body)
                let low = body.lowercased()
                if LLMRetryPolicy.bodySaysDoNotRetry(body) || status == 402 { return .billing }
                switch status {
                case 401: return .invalidKey
                case 403: return .permission
                case 404: return .modelNotFound
                case 408, 504: return .timeout
                case 413: return .requestTooLarge
                case 429: return .rateLimited
                case 529: return .overloaded
                case 400, 422:
                    if low.contains("credit balance") || low.contains("spend limit") || low.contains("usage limits") {
                        return .billing
                    }
                    if (parsed.type ?? "") == "authentication_error" || low.contains("invalid api key") || low.contains("api key not valid") {
                        return .invalidKey
                    }
                    return .badRequest
                default:
                    if parsed.type == "overloaded_error" || status == 503 { return .overloaded }
                    if parsed.type == "timeout_error" { return .timeout }
                    return status >= 500 ? .serverError : .unknown
                }
            }
        }
        if error is DecodingError {
            return .invalidOutput
        }
        let ns = error as NSError
        if ns.domain == NSCocoaErrorDomain && (ns.code == 3840 || ns.code == 4864 || ns.code == 4865) {
            return .invalidOutput
        }
        if ns.domain == NSURLErrorDomain {
            switch ns.code {
            case NSURLErrorNotConnectedToInternet, NSURLErrorDataNotAllowed, NSURLErrorInternationalRoamingOff:
                return .offline
            case NSURLErrorTimedOut:
                return .timeout
            default:
                return .network
            }
        }
        return .unknown
    }

    /// `provider` is the user-facing name ("Anthropic", "OpenAI", or the custom endpoint's label).
    /// `actionsAlreadyRan` switches the retry button to "Continue" so a half-finished task is resumed, not repeated.
    public static func present(
        _ error: Error,
        provider: String,
        actionsAlreadyRan: Bool = false
    ) -> LLMErrorPresentation {
        if let plan = error as? ClaudeCodeError { return plan.presentation }
        let kind = kind(of: error)
        let name = provider.isEmpty ? "The model provider" : provider
        let retryLabel = actionsAlreadyRan ? "Continue" : "Retry"
        switch kind {
        case .missingKey:
            return LLMErrorPresentation(
                kind: kind,
                message: "No API key saved. Add one in Benson's settings.",
                actionLabel: "Add Key",
                action: .openSettings
            )
        case .invalidKey:
            return LLMErrorPresentation(
                kind: kind,
                message: "\(name) rejected your API key. Check or replace it in Settings.",
                actionLabel: "Open Settings",
                action: .openSettings
            )
        case .billing:
            return LLMErrorPresentation(
                kind: kind,
                message: "Your \(name) account is out of credit or has hit its spend limit. Check billing with \(name), then try again.",
                actionLabel: retryLabel,
                action: .retry
            )
        case .permission:
            return LLMErrorPresentation(
                kind: kind,
                message: "Your \(name) key is not allowed to use this model. Check the key's permissions, or pick another provider in Settings.",
                actionLabel: "Open Settings",
                action: .openSettings
            )
        case .modelNotFound:
            return LLMErrorPresentation(
                kind: kind,
                message: "\(name) does not recognize the selected model. Check the model name in Settings.",
                actionLabel: "Open Settings",
                action: .openSettings
            )
        case .rateLimited:
            return LLMErrorPresentation(
                kind: kind,
                message: "\(name) is rate limiting your key. Benson already retried, so wait a few seconds and try again.",
                actionLabel: retryLabel,
                action: .retry
            )
        case .overloaded:
            return LLMErrorPresentation(
                kind: kind,
                message: "\(name) is overloaded right now. Benson already retried, so try again in a moment.",
                actionLabel: retryLabel,
                action: .retry
            )
        case .serverError:
            return LLMErrorPresentation(
                kind: kind,
                message: "\(name) had a server error. Benson already retried, so try again in a moment.",
                actionLabel: retryLabel,
                action: .retry
            )
        case .timeout:
            return LLMErrorPresentation(
                kind: kind,
                message: "\(name) took too long to answer. Try again.",
                actionLabel: retryLabel,
                action: .retry
            )
        case .offline:
            return LLMErrorPresentation(
                kind: kind,
                message: "You appear to be offline. Check your connection and try again.",
                actionLabel: retryLabel,
                action: .retry
            )
        case .network:
            return LLMErrorPresentation(
                kind: kind,
                message: "Benson could not reach \(name). Check your connection and try again.",
                actionLabel: retryLabel,
                action: .retry
            )
        case .requestTooLarge:
            return LLMErrorPresentation(
                kind: kind,
                message: "This session got too large for \(name). Start a new session and try again.",
                actionLabel: "New Session",
                action: .newSession
            )
        case .badRequest:
            var detail = ""
            if case .httpError(_, let body)? = error as? LLMClientError,
               let msg = parseErrorBody(body).message, !msg.isEmpty {
                detail = " (\(msg.prefix(140)))"
            } else if case .serverStreamError(_, let msg)? = error as? LLMClientError, !msg.isEmpty {
                detail = " (\(msg.prefix(140)))"
            }
            return LLMErrorPresentation(
                kind: kind,
                message: "\(name) rejected the request\(detail). Start a new session if it keeps happening.",
                actionLabel: "New Session",
                action: .newSession
            )
        case .refusal:
            var explanation = ""
            if case .refusal(let text)? = error as? LLMClientError, !text.isEmpty {
                explanation = " " + String(text.prefix(160))
            }
            return LLMErrorPresentation(
                kind: kind,
                message: "\(name) declined this request.\(explanation) Rephrase it, or start a new session if the screen content caused it."
            )
        case .truncated:
            return LLMErrorPresentation(
                kind: kind,
                message: "The model's reply was cut off before it finished. Try again, or split the task into smaller steps.",
                actionLabel: retryLabel,
                action: .retry
            )
        case .invalidOutput:
            return LLMErrorPresentation(
                kind: kind,
                message: "The model sent a reply Benson could not read. Try again.",
                actionLabel: retryLabel,
                action: .retry
            )
        case .invalidEndpoint:
            return LLMErrorPresentation(
                kind: kind,
                message: (error as? LocalizedError)?.errorDescription ?? "The custom endpoint URL is not valid. Check it in Settings.",
                actionLabel: "Open Settings",
                action: .openSettings
            )
        case .unknown:
            let raw = PrivacyRedactor.redactText(error.localizedDescription)
            return LLMErrorPresentation(
                kind: kind,
                message: "Something went wrong talking to \(name): \(raw.prefix(140))",
                actionLabel: retryLabel,
                action: .retry
            )
        }
    }
}

// MARK: - Resilient client (retries + overload failover)

/// Another configured provider to use when the primary one is overloaded.
public struct LLMFallbackTarget: Sendable {
    public let label: String
    public let client: JarvisLLMClient
    public let apiKey: String
    public let customBaseURL: String?
    public let fastModel: String
    public let visionModel: String
    public let deepModel: String

    public init(
        label: String,
        client: JarvisLLMClient,
        apiKey: String,
        customBaseURL: String?,
        fastModel: String,
        visionModel: String,
        deepModel: String
    ) {
        self.label = label
        self.client = client
        self.apiKey = apiKey
        self.customBaseURL = customBaseURL
        self.fastModel = fastModel
        self.visionModel = visionModel
        self.deepModel = deepModel
    }

    func modelID(for tier: ModelTier) -> String {
        switch tier {
        case .fast: return fastModel
        case .vision: return visionModel
        case .deep: return deepModel
        }
    }

    /// Same conversation, re-addressed to this provider. Provider-specific effort tokens are dropped.
    func rewrite(_ payload: LLMRequestPayload) -> LLMRequestPayload {
        var copy = LLMRequestPayload(
            systemPrompt: payload.systemPrompt,
            messages: payload.messages,
            tier: payload.tier,
            modelID: modelID(for: payload.tier),
            apiKey: apiKey,
            customBaseURL: customBaseURL,
            reasoningEffort: payload.reasoningEffort
        )
        copy.toolChoiceAuto = payload.toolChoiceAuto
        copy.perception = payload.perception
        return copy
    }
}

/// Wraps a provider client with the retry policy and, when the provider stays overloaded and nothing has run yet,
/// one hop to another configured provider. The overloaded provider is skipped for a short while afterwards so
/// later turns of the same task do not pay for the retries again.
public final class ResilientLLMClient: JarvisLLMClient, @unchecked Sendable {
    public static let overloadCooldownSeconds: CFAbsoluteTime = 60

    private let primary: JarvisLLMClient
    private let primaryLabel: String
    private let fallback: LLMFallbackTarget?
    private let sleeper: LLMRetryPolicy.Sleeper
    private let onNotice: (@Sendable (String) -> Void)?

    private static let overloadedUntil = OSAllocatedUnfairLock<[String: CFAbsoluteTime]>(initialState: [:])

    public init(
        primary: JarvisLLMClient,
        primaryLabel: String,
        fallback: LLMFallbackTarget? = nil,
        sleeper: @escaping LLMRetryPolicy.Sleeper = LLMRetryPolicy.defaultSleeper,
        onNotice: (@Sendable (String) -> Void)? = nil
    ) {
        self.primary = primary
        self.primaryLabel = primaryLabel
        self.fallback = fallback
        self.sleeper = sleeper
        self.onNotice = onNotice
    }

    public static func resetOverloadMemory() {
        overloadedUntil.withLock { $0.removeAll() }
    }

    private var primaryIsCoolingDown: Bool {
        let now = CFAbsoluteTimeGetCurrent()
        return Self.overloadedUntil.withLock { ($0[primaryLabel] ?? 0) > now }
    }

    private func markPrimaryOverloaded() {
        let until = CFAbsoluteTimeGetCurrent() + Self.overloadCooldownSeconds
        Self.overloadedUntil.withLock { $0[primaryLabel] = until }
    }

    private func noteRetry(_ attempt: Int, _ delay: Double, _ error: Error) {
        let kind = LLMErrorClassifier.kind(of: error).rawValue
        onNotice?("\(primaryLabel) \(kind): retry \(attempt) of \(LLMRetryPolicy.maxRetries) in \(String(format: "%.1f", delay))s")
    }

    public func executePlan(_ payload: LLMRequestPayload) async throws -> LLMResponseResult {
        if let fallback, primaryIsCoolingDown {
            return try await LLMRetryPolicy.run(sleeper: sleeper) {
                try await fallback.client.executePlan(fallback.rewrite(payload))
            }
        }
        do {
            return try await LLMRetryPolicy.run(sleeper: sleeper, onRetry: { [weak self] a, d, e in self?.noteRetry(a, d, e) }) {
                try await self.primary.executePlan(payload)
            }
        } catch {
            guard let fallback, LLMErrorClassifier.kind(of: error) == .overloaded, !Task.isCancelled else { throw error }
            markPrimaryOverloaded()
            onNotice?("\(primaryLabel) is overloaded. Using \(fallback.label) for the next minute.")
            return try await LLMRetryPolicy.run(sleeper: sleeper) {
                try await fallback.client.executePlan(fallback.rewrite(payload))
            }
        }
    }

    public func executePlanStreaming(
        _ payload: LLMRequestPayload,
        onActionReady: @escaping @Sendable (ActionStep) -> Void
    ) async throws -> LLMResponseResult {
        try await executePlanStreaming(payload, onActionReady: onActionReady, onSayDelta: { _ in })
    }

    public func executePlanStreaming(
        _ payload: LLMRequestPayload,
        onActionReady: @escaping @Sendable (ActionStep) -> Void,
        onSayDelta: @escaping @Sendable (String) -> Void
    ) async throws -> LLMResponseResult {
        try await executePlanStreaming(payload, onActionReady: onActionReady, onSayDelta: onSayDelta, onIgnoreKnown: { _ in })
    }

    public func executePlanStreaming(
        _ payload: LLMRequestPayload,
        onActionReady: @escaping @Sendable (ActionStep) -> Void,
        onSayDelta: @escaping @Sendable (String) -> Void,
        onIgnoreKnown: @escaping @Sendable (Bool) -> Void
    ) async throws -> LLMResponseResult {
        let emitted = OSAllocatedUnfairLock(initialState: false)
        let trackedAction: @Sendable (ActionStep) -> Void = { step in
            emitted.withLock { $0 = true }
            onActionReady(step)
        }
        let trackedSay: @Sendable (String) -> Void = { delta in
            emitted.withLock { $0 = true }
            onSayDelta(delta)
        }
        let trackedIgnore: @Sendable (Bool) -> Void = { flag in
            emitted.withLock { $0 = true }
            onIgnoreKnown(flag)
        }

        if let fallback, primaryIsCoolingDown {
            let rewritten = fallback.rewrite(payload)
            return try await LLMRetryPolicy.runStreaming(
                onActionReady: trackedAction,
                onSayDelta: trackedSay,
                onIgnoreKnown: trackedIgnore,
                sleeper: sleeper
            ) { onA, onS, onI in
                try await fallback.client.executePlanStreaming(rewritten, onActionReady: onA, onSayDelta: onS, onIgnoreKnown: onI)
            }
        }

        do {
            return try await LLMRetryPolicy.runStreaming(
                onActionReady: trackedAction,
                onSayDelta: trackedSay,
                onIgnoreKnown: trackedIgnore,
                sleeper: sleeper,
                onRetry: { [weak self] a, d, e in self?.noteRetry(a, d, e) }
            ) { onA, onS, onI in
                try await self.primary.executePlanStreaming(payload, onActionReady: onA, onSayDelta: onS, onIgnoreKnown: onI)
            }
        } catch {
            guard let fallback,
                  LLMErrorClassifier.kind(of: error) == .overloaded,
                  !emitted.withLock({ $0 }),
                  !Task.isCancelled else {
                throw error
            }
            markPrimaryOverloaded()
            onNotice?("\(primaryLabel) is overloaded. Using \(fallback.label) for the next minute.")
            let rewritten = fallback.rewrite(payload)
            return try await LLMRetryPolicy.runStreaming(
                onActionReady: trackedAction,
                onSayDelta: trackedSay,
                onIgnoreKnown: trackedIgnore,
                sleeper: sleeper
            ) { onA, onS, onI in
                try await fallback.client.executePlanStreaming(rewritten, onActionReady: onA, onSayDelta: onS, onIgnoreKnown: onI)
            }
        }
    }
}
