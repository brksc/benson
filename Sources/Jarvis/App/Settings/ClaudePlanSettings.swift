import AppKit
import SwiftUI

/// The last known use of the Claude plan, shared by Settings and the menu bar panel.
@MainActor
final class ClaudePlanUsage: ObservableObject {
    static let shared = ClaudePlanUsage()
    private static let minimumInterval: TimeInterval = 60

    @Published private(set) var snapshot: ClaudePlanSnapshot?
    /// Nil until Claude Code has answered once.
    @Published private(set) var isSignedIn: Bool?
    @Published private(set) var isChecking = false
    private var lastCheck: Date?

    private init() {}

    /// Asks Claude Code again, at most once a minute unless the user asked for it.
    func refresh(force: Bool = false) {
        guard !isChecking else { return }
        if !force, let lastCheck, Date().timeIntervalSince(lastCheck) < Self.minimumInterval { return }
        isChecking = true
        lastCheck = Date()
        Task {
            let signedIn = await ClaudeCodeClient.shared.isSignedIn()
            let usage = signedIn == true ? await ClaudeCodeClient.shared.planUsage() : nil
            isSignedIn = signedIn
            if let usage { snapshot = usage }
            if signedIn == false { snapshot = nil }
            isChecking = false
        }
    }
}

/// Provider rows for the Claude plan: whether Claude Code is ready, and which model to use.
struct ClaudePlanRows: View {
    @ObservedObject var appState: AppState
    @ObservedObject private var plan = ClaudePlanUsage.shared
    @State private var signInProblem: String?

    var body: some View {
        Group {
            SettingsRow(title: "Claude Code", detail: statusDetail) {
                if plan.isChecking {
                    ProgressView().controlSize(.small)
                        .accessibilityLabel("Checking Claude Code")
                }
                status
            }
            if let signInProblem {
                SettingsNote(text: signInProblem, systemImage: "exclamationmark.triangle.fill", tint: .orange)
            }
            Picker(selection: $appState.claudePlanModelID) {
                ForEach(ClaudeCodeClient.models) { model in
                    Text(model.name).tag(model.id)
                }
            } label: {
                SettingLabel(title: "Model", detail: ClaudeCodeClient.models.first { $0.id == appState.claudePlanModelID }?.note)
            }
        }
        .onAppear { check(force: false) }
    }

    private var statusDetail: String {
        if !appState.hasClaudeCode { return "Benson uses the Claude Code app to work with your plan. Install it, then check again." }
        if plan.isSignedIn == false { return "Sign in once with your Claude account. Benson never sees your password." }
        return "Uses your Claude plan. No API key and no charge per request."
    }

    @ViewBuilder
    private var status: some View {
        if !appState.hasClaudeCode {
            if let url = URL(string: "https://code.claude.com/docs/en/setup") {
                Link("Get Claude Code", destination: url)
            }
            Button("Check Again") { check(force: true) }
        } else if plan.isSignedIn == false {
            Button("Sign In") { signIn() }
            Button("Check Again") { check(force: true) }
        } else if plan.isSignedIn == true {
            SettingsStatusBadge(text: plan.snapshot?.planName ?? "Signed in", systemImage: "checkmark")
        } else {
            Button("Check") { check(force: true) }
        }
    }

    private func check(force: Bool) {
        appState.refreshKeychainStatus()
        if appState.hasClaudeCode { plan.refresh(force: force) }
    }

    /// Opens Terminal on Claude Code's own sign-in, which finishes in the browser.
    private func signIn() {
        signInProblem = nil
        guard let binary = ClaudeCodeClient.locate() else { return }
        do {
            let script = try ClaudeCodeClient.workingDirectory().appendingPathComponent("Sign in to Claude.command")
            let quoted = "'" + binary.replacingOccurrences(of: "'", with: "'\\''") + "'"
            try "#!/bin/zsh\nclear\n\(quoted) auth login\n".write(to: script, atomically: true, encoding: .utf8)
            try FileManager.default.setAttributes([.posixPermissions: 0o700], ofItemAtPath: script.path)
            if !NSWorkspace.shared.open(script) { throw CocoaError(.executableNotLoadable) }
        } catch {
            signInProblem = "Could not open Terminal. Open it yourself and run: claude auth login"
        }
    }
}

/// How much of the plan is used, one bar per limit.
struct ClaudePlanUsageSection: View {
    @ObservedObject private var plan = ClaudePlanUsage.shared

    var body: some View {
        Section {
            if let snapshot = plan.snapshot {
                ForEach(snapshot.windows) { window in
                    VStack(alignment: .leading, spacing: 6) {
                        HStack(alignment: .firstTextBaseline) {
                            SettingLabel(title: window.name, detail: window.resetsAt.map {
                                "Resets \($0.formatted(date: .abbreviated, time: .shortened))"
                            })
                            Spacer()
                            Text("\(Int(window.percentUsed.rounded()))% used")
                                .font(.body.monospacedDigit())
                                .foregroundStyle(.secondary)
                        }
                        ProgressView(value: window.percentUsed, total: 100)
                            .tint(Self.barColor(window.percentUsed))
                            .accessibilityHidden(true)
                    }
                }
            } else {
                Text(emptyText)
                    .font(.subheadline)
                    .foregroundStyle(.secondary)
            }
            HStack {
                Button("Refresh") { plan.refresh(force: true) }
                    .disabled(plan.isChecking)
                if plan.isChecking {
                    ProgressView().controlSize(.small)
                        .accessibilityLabel("Checking plan usage")
                }
            }
        } header: {
            Text("Claude plan")
        } footer: {
            Text(footerText)
                .foregroundStyle(.secondary)
        }
        .onAppear { plan.refresh() }
    }

    private static func barColor(_ percent: Double) -> Color {
        if percent >= 90 { return Color.red }
        if percent >= 70 { return Color.orange }
        return Color.accentColor
    }

    private var footerText: String {
        let note = "Everything you do with Claude counts here, not only Benson."
        guard let taken = plan.snapshot?.takenAt else { return note }
        return "\(note) Checked at \(taken.formatted(date: .omitted, time: .shortened))."
    }

    private var emptyText: String {
        if plan.isChecking { return "Checking\u{2026}" }
        if plan.isSignedIn == false { return "Claude Code is not signed in. Sign in under Model & Keys." }
        return "Claude Code did not report your plan's usage yet."
    }
}
