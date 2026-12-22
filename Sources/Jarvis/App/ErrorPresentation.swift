import AppKit
import Foundation

/// A failure rewritten for a person: one plain sentence, a short pill label, and (when there is
/// something to do about it) a single action.
public struct FriendlyError: Equatable, Sendable {
    public enum Kind: String, Sendable {
        case missingKey
        case rejectedKey
        case noCredits
        case rateLimited
        case overloaded
        case offline
        case timedOut
        case modelUnavailable
        case requestTooLarge
        case refused
        case serverError
        case microphone
        case generic
    }

    public enum ActionTarget: Equatable, Sendable {
        case openSettings
        case openURL(String)
    }

    public let kind: Kind
    /// Shown in the reply card and the menu-bar tooltip.
    public let message: String
    /// Two or three words for the status pill.
    public let pillLabel: String
    public let actionLabel: String?
    public let action: ActionTarget?

    public init(kind: Kind, message: String, pillLabel: String, actionLabel: String? = nil, action: ActionTarget? = nil) {
        self.kind = kind
        self.message = message
        self.pillLabel = pillLabel
        self.actionLabel = actionLabel
        self.action = action
    }
}

/// Turns raw provider failures ("API error: API HTTP 401: {json...}") into plain sentences with
/// one action button. The raw detail still goes to the activity log; it is just not what the
/// user is shown first.
public enum ErrorPresenter {

    private static func providerName(_ provider: LLMProviderChoice) -> String {
        switch provider {
        case .anthropic, .auto: return "Anthropic"
        case .openAI: return "OpenAI"
        case .openRouter: return "OpenRouter"
        case .custom: return "custom endpoint"
        case .claudePlan: return "Claude"
        }
    }

    private static func billingURL(_ provider: LLMProviderChoice) -> String? {
        switch provider {
        case .anthropic, .auto: return "https://console.anthropic.com/settings/billing"
        case .openAI: return "https://platform.openai.com/settings/organization/billing/overview"
        case .openRouter: return "https://openrouter.ai/credits"
        case .custom: return nil
        case .claudePlan: return "https://claude.ai/settings/usage"
        }
    }

    /// A 401 from a custom endpoint is as often a missing key (a local server started with one, such
    /// as oMLX `--api-key`) as a wrong key, so the message covers both.
    static let customKeyRejectedMessage = "Your custom endpoint rejected the request. If the server needs an API key, save the right one in Settings."

    /// Extracts the HTTP status from "API HTTP 401: ..." style text.
    public static func httpStatus(in text: String) -> Int? {
        let low = text.lowercased()
        guard let range = low.range(of: "http ") else { return nil }
        let digits = low[range.upperBound...].prefix(while: { $0.isNumber })
        guard digits.count == 3, let code = Int(digits) else { return nil }
        return code
    }

    /// Returns a friendly rewrite for replies that are raw failures, or nil for ordinary replies.
    public static func present(rawReply: String, provider: LLMProviderChoice) -> FriendlyError? {
        let trimmed = rawReply.trimmingCharacters(in: .whitespacesAndNewlines)
        let low = trimmed.lowercased()
        let name = providerName(provider)

        if low.hasPrefix("no api key") {
            return FriendlyError(
                kind: .missingKey,
                message: "Benson needs an API key before it can act. Add an Anthropic, OpenAI, or OpenRouter key in Settings.",
                pillLabel: "No API key",
                actionLabel: "Add Key",
                action: .openSettings
            )
        }

        guard low.hasPrefix("api error:") || low.hasPrefix("llm error:") else { return nil }
        let status = httpStatus(in: trimmed)

        let creditCues = [
            "credit balance", "insufficient_quota", "insufficient quota", "billing", "payment required",
            "exceeded your current quota", "enforced_spend_limit_reached", "spend limit"
        ]
        if status == 402 || creditCues.contains(where: { low.contains($0) }) {
            let url = billingURL(provider)
            return FriendlyError(
                kind: .noCredits,
                message: "Your \(name) account is out of credits. Add credits, then try again.",
                pillLabel: "No credits",
                actionLabel: url == nil ? nil : "Open Billing",
                action: url.map { FriendlyError.ActionTarget.openURL($0) }
            )
        }
        if status == 401 || low.contains("invalid x-api-key") || low.contains("invalid api key")
            || low.contains("incorrect api key") || low.contains("authentication_error") {
            return FriendlyError(
                kind: .rejectedKey,
                message: provider == .custom
                    ? customKeyRejectedMessage
                    : "Your \(name) API key was rejected. Check that the key is correct and still active.",
                pillLabel: "Key rejected",
                actionLabel: "Fix Key",
                action: .openSettings
            )
        }
        if status == 403 || low.contains("permission_error") {
            return FriendlyError(
                kind: .rejectedKey,
                message: "Your \(name) API key is not allowed to do that. Check the key's permissions, or use a different key.",
                pillLabel: "Key not allowed",
                actionLabel: "Fix Key",
                action: .openSettings
            )
        }
        if status == 429 || low.contains("rate_limit") || low.contains("rate limit") {
            return FriendlyError(
                kind: .rateLimited,
                message: "\(name) is rate limiting this key right now. Wait a moment and try again.",
                pillLabel: "Busy"
            )
        }
        if status == 529 || status == 503 || low.contains("overloaded") {
            return FriendlyError(
                kind: .overloaded,
                message: "\(name) is overloaded right now. Try again in a moment.",
                pillLabel: "Busy"
            )
        }
        if status == 404 || low.contains("model_not_found") || low.contains("does not exist") {
            return FriendlyError(
                kind: .modelUnavailable,
                message: "That model is not available with this key. Check the model and provider in Settings.",
                pillLabel: "Model unavailable",
                actionLabel: "Open Settings",
                action: .openSettings
            )
        }
        if status == 413 || low.contains("request_too_large") || low.contains("context length") || low.contains("too many tokens") {
            return FriendlyError(
                kind: .requestTooLarge,
                message: "That task grew too large for the model. Say \"new session\" and try again.",
                pillLabel: "Too large"
            )
        }
        if low.contains("refus") {
            return FriendlyError(
                kind: .refused,
                message: "The model declined that request.",
                pillLabel: "Declined"
            )
        }
        let offlineCues = [
            "offline", "internet connection", "network connection was lost", "hostname could not be found",
            "could not connect to the server", "cannot connect to host", "not connected to the internet"
        ]
        if offlineCues.contains(where: { low.contains($0) }) {
            return FriendlyError(
                kind: .offline,
                message: "Benson can't reach \(name). Check your internet connection and try again.",
                pillLabel: "Offline"
            )
        }
        if low.contains("timed out") || low.contains("timeout") {
            return FriendlyError(
                kind: .timedOut,
                message: "\(name) took too long to answer. Try again.",
                pillLabel: "Timed out"
            )
        }
        if let status, (500...599).contains(status) {
            return FriendlyError(
                kind: .serverError,
                message: "\(name) had a server problem (HTTP \(status)). Try again in a moment.",
                pillLabel: "Provider error"
            )
        }
        return FriendlyError(
            kind: .generic,
            message: "Something went wrong talking to \(name). The details are in the activity log.",
            pillLabel: "Error",
            actionLabel: "Open Settings",
            action: .openSettings
        )
    }

    /// Maps an already-classified provider failure (`LLMErrorClassifier.present`) to a pill label,
    /// plain message, and single provider-aware action (such as Open Billing or Fix Key).
    public static func present(
        classification: LLMErrorPresentation,
        provider: LLMProviderChoice
    ) -> FriendlyError {
        let name = providerName(provider)
        let classifiedMessage = classification.message.trimmingCharacters(in: .whitespacesAndNewlines)
        func message(fallback: String) -> String {
            classifiedMessage.isEmpty ? fallback : classifiedMessage
        }

        switch classification.kind {
        case .missingKey:
            return FriendlyError(
                kind: .missingKey,
                message: message(fallback: "Benson needs an API key before it can act. Add an Anthropic, OpenAI, or OpenRouter key in Settings."),
                pillLabel: provider == .claudePlan ? "Claude Code missing" : "No API key",
                actionLabel: provider == .claudePlan ? "Open Settings" : "Add Key",
                action: .openSettings
            )
        case .invalidKey:
            return FriendlyError(
                kind: .rejectedKey,
                message: provider == .custom
                    ? customKeyRejectedMessage
                    : message(fallback: "Your \(name) API key was rejected. Check that the key is correct and still active."),
                pillLabel: provider == .claudePlan ? "Not signed in" : "Key rejected",
                actionLabel: provider == .claudePlan ? "Open Settings" : "Fix Key",
                action: .openSettings
            )
        case .permission:
            return FriendlyError(
                kind: .rejectedKey,
                message: message(fallback: "Your \(name) API key is not allowed to use this model. Check the key's permissions in Settings."),
                pillLabel: "Key rejected",
                actionLabel: "Fix Key",
                action: .openSettings
            )
        case .billing:
            let url = billingURL(provider)
            return FriendlyError(
                kind: .noCredits,
                message: message(fallback: "Your \(name) account is out of credits. Add credits, then try again."),
                pillLabel: "No credits",
                actionLabel: url == nil ? nil : "Open Billing",
                action: url.map { FriendlyError.ActionTarget.openURL($0) }
            )
        case .rateLimited:
            return FriendlyError(
                kind: .rateLimited,
                message: message(fallback: "\(name) is rate limiting this key right now. Wait a moment and try again."),
                pillLabel: provider == .claudePlan ? "Plan limit" : "Rate limited"
            )
        case .overloaded:
            return FriendlyError(
                kind: .overloaded,
                message: message(fallback: "\(name) is overloaded right now. Try again in a moment."),
                pillLabel: "Busy"
            )
        case .offline:
            return FriendlyError(
                kind: .offline,
                message: message(fallback: "You appear to be offline. Check your connection and try again."),
                pillLabel: "Offline"
            )
        case .network:
            return FriendlyError(
                kind: .offline,
                message: message(fallback: "Benson can't reach \(name). Check your internet connection and try again."),
                pillLabel: "Offline"
            )
        case .timeout:
            return FriendlyError(
                kind: .timedOut,
                message: message(fallback: "\(name) took too long to answer. Try again."),
                pillLabel: "Timed out"
            )
        case .modelNotFound:
            return FriendlyError(
                kind: .modelUnavailable,
                message: message(fallback: "\(name) does not recognize the selected model. Check the model name in Settings."),
                pillLabel: "Model error",
                actionLabel: "Open Settings",
                action: .openSettings
            )
        case .requestTooLarge:
            return FriendlyError(
                kind: .requestTooLarge,
                message: message(fallback: "This session got too large for \(name). Start a new session and try again."),
                pillLabel: "Too large"
            )
        case .refusal:
            return FriendlyError(
                kind: .refused,
                message: message(fallback: "\(name) declined this request."),
                pillLabel: "Refused"
            )
        case .serverError:
            return FriendlyError(
                kind: .serverError,
                message: message(fallback: "\(name) had a server error. Try again in a moment."),
                pillLabel: "Server error"
            )
        case .invalidEndpoint:
            return FriendlyError(
                kind: .generic,
                message: message(fallback: "The custom endpoint URL is not valid. Check it in Settings."),
                pillLabel: "Error",
                actionLabel: "Open Settings",
                action: .openSettings
            )
        case .badRequest, .truncated, .invalidOutput, .unknown:
            return FriendlyError(
                kind: .generic,
                message: message(fallback: "Something went wrong talking to \(name). The details are in the activity log."),
                pillLabel: "Error"
            )
        }
    }

    @MainActor
    public static func perform(_ target: FriendlyError.ActionTarget) {
        switch target {
        case .openSettings:
            PopoverMetricsState.shared.openSettings(page: .modelAndKeys)
        case .openURL(let raw):
            if let url = URL(string: raw) {
                NSWorkspace.shared.open(url)
            }
        }
    }
}

/// Result of checking an API key right after the user saves it.
public enum APIKeyCheckResult: Equatable, Sendable {
    case valid
    case rejected
    case noCredits
    /// The check could not finish (offline, timeout, unexpected status). The key is kept.
    case inconclusive(String)

    public var note: String {
        switch self {
        case .valid: return "Key saved and verified."
        case .rejected: return "Key saved, but the provider rejected it. Check for a typo or a revoked key."
        case .noCredits: return "Key saved and accepted, but the account has no credits."
        case .inconclusive(let why): return "Key saved. Could not verify it right now (\(why))."
        }
    }

    public var isProblem: Bool {
        switch self {
        case .rejected, .noCredits: return true
        case .valid, .inconclusive: return false
        }
    }
}

/// Checks a freshly saved key with one cheap, read-only "list models" request, so a bad key shows
/// up at setup instead of on the first real command. No prompt, screenshot or user data is sent.
public enum APIKeyValidator {

    public enum Provider: Equatable, Sendable {
        case anthropic
        case openAI
        case openRouter
        case custom(baseURL: String)
    }

    /// Builds the validation request (pure, so the shape is testable without a network).
    public static func makeRequest(provider: Provider, key: String) -> URLRequest? {
        let trimmedKey = key.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmedKey.isEmpty else { return nil }
        var request: URLRequest
        switch provider {
        case .anthropic:
            guard let url = URL(string: "https://api.anthropic.com/v1/models") else { return nil }
            request = URLRequest(url: url)
            request.setValue(trimmedKey, forHTTPHeaderField: "x-api-key")
            request.setValue("2023-06-01", forHTTPHeaderField: "anthropic-version")
        case .openAI:
            guard let url = URL(string: "https://api.openai.com/v1/models") else { return nil }
            request = URLRequest(url: url)
            request.setValue("Bearer \(trimmedKey)", forHTTPHeaderField: "Authorization")
        case .openRouter:
            guard let url = URL(string: "https://openrouter.ai/api/v1/key") else { return nil }
            request = URLRequest(url: url)
            request.setValue("Bearer \(trimmedKey)", forHTTPHeaderField: "Authorization")
            request.setValue("Benson", forHTTPHeaderField: "X-Title")
            request.setValue("https://github.com/kenveroworks/benson", forHTTPHeaderField: "HTTP-Referer")
        case .custom(let baseURL):
            // Same rule as the chat client: HTTPS anywhere, plain HTTP only to this Mac. A key is
            // never sent in plaintext across a network, not even to check it.
            guard let url = CustomOpenAIClient.modelsURL(from: baseURL),
                  (try? CustomOpenAIClient.validateEndpointSecurity(url)) != nil,
                  CustomOpenAIClient.shouldAttachBearerKey(
                      trimmedKey,
                      scheme: url.scheme,
                      isLocal: CustomOpenAIClient.isLocalEndpoint(url)
                  ) else {
                return nil
            }
            request = URLRequest(url: url)
            request.setValue("Bearer \(trimmedKey)", forHTTPHeaderField: "Authorization")
        }
        request.httpMethod = "GET"
        request.timeoutInterval = 8
        request.cachePolicy = .reloadIgnoringLocalCacheData
        return request
    }

    /// Maps the validation response to a result (pure).
    public static func interpret(statusCode: Int, body: String, provider: Provider? = nil) -> APIKeyCheckResult {
        let low = body.lowercased()
        switch statusCode {
        case 200...299:
            return .valid
        case 401:
            return .rejected
        case 402:
            return .noCredits
        case 403:
            if provider == .openRouter {
                return .rejected
            }
            // The key exists but may be restricted from listing models; that says nothing about commands.
            return .inconclusive("the key is not allowed to list models")
        case 429:
            // A rate limit still proves the key was accepted; a spend cap or empty balance does not help the user.
            let spendCues = ["insufficient_quota", "credit", "enforced_spend_limit_reached", "spend limit"]
            return spendCues.contains(where: { low.contains($0) }) ? .noCredits : .valid
        default:
            return .inconclusive("HTTP \(statusCode)")
        }
    }

    public static func validate(provider: Provider, key: String) async -> APIKeyCheckResult {
        guard let request = makeRequest(provider: provider, key: key) else {
            return .inconclusive("no endpoint to check")
        }
        let config = URLSessionConfiguration.ephemeral
        config.timeoutIntervalForRequest = 8
        config.timeoutIntervalForResource = 10
        config.httpShouldSetCookies = false
        config.urlCache = nil
        let session = URLSession(configuration: config)
        defer { session.finishTasksAndInvalidate() }
        do {
            let (data, response) = try await session.data(for: request)
            guard let http = response as? HTTPURLResponse else { return .inconclusive("no response") }
            let body = String(data: data.prefix(2_048), encoding: .utf8) ?? ""
            return interpret(statusCode: http.statusCode, body: body, provider: provider)
        } catch {
            let urlError = error as? URLError
            if urlError?.code == .notConnectedToInternet || urlError?.code == .networkConnectionLost {
                return .inconclusive("offline")
            }
            if urlError?.code == .timedOut {
                return .inconclusive("timed out")
            }
            return .inconclusive("network error")
        }
    }
}

/// VoiceOver announcements for state changes and replies. Benson's surfaces are non-activating
/// panels, so without these a VoiceOver user never learns that it woke, started, finished or failed.
@MainActor
public enum AccessibilityAnnouncer {

    /// Pure mapping from a phase change to what VoiceOver should say (nil = say nothing).
    public nonisolated static func phaseAnnouncement(from old: JarvisPhase, to new: JarvisPhase) -> String? {
        switch new {
        case .listening:
            return "Benson is listening"
        case .thinking:
            return old == .acting ? nil : "Benson is thinking"
        case .acting:
            return old == .thinking || old == .listening || old == .sleeping ? "Benson is working" : nil
        case .confirming:
            return nil // The confirmation card announces itself with the action summary.
        case .error:
            return "Benson hit a problem"
        case .sleeping:
            return (old == .acting || old == .thinking) ? "Benson is done" : nil
        }
    }

    public static var isVoiceOverRunning: Bool {
        NSWorkspace.shared.isVoiceOverEnabled
    }

    public static func announce(_ message: String, highPriority: Bool = false) {
        guard isVoiceOverRunning, !message.isEmpty, let app = NSApp else { return }
        let priority: NSAccessibilityPriorityLevel = highPriority ? .high : .medium
        NSAccessibility.post(
            element: app,
            notification: .announcementRequested,
            userInfo: [
                .announcement: message,
                .priority: NSNumber(value: priority.rawValue)
            ]
        )
    }

    public static func phaseChanged(from old: JarvisPhase, to new: JarvisPhase) {
        guard isVoiceOverRunning, let message = phaseAnnouncement(from: old, to: new) else { return }
        announce(message, highPriority: new == .error)
    }
}
