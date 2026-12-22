import AppKit
import SwiftUI

/// Spending, the activity log and diagnostics.
struct ActivitySettingsPage: View {
    @ObservedObject var appState: AppState
    @ObservedObject private var metrics = PopoverMetricsState.shared
    @State private var diagnosticsCopiedNote = false

    private var hasMonthlyUsageStats: Bool {
        appState.monthlyUsageStats.totalInputTokens > 0
            || appState.monthlyUsageStats.totalCachedReadTokens > 0
            || appState.monthlyUsageStats.totalEstimatedUSD > 0
    }

    var body: some View {
        SettingsForm(page: .activity) {
            if appState.providerChoice == .claudePlan {
                ClaudePlanUsageSection()
            }
            spendingSection
            logSection
            diagnosticsSection
        }
    }

    // MARK: - Spending

    private var spendingSection: some View {
        Section {
            SettingsRow(title: "This session", detail: "Since the current session began.", entry: SettingsIndex.spending) {
                Text(appState.usageStats.formattedCost)
                    .font(.body.monospacedDigit())
                    .foregroundStyle(.secondary)
            }
            SettingsRow(title: "Last 30 days", detail: "\(appState.monthlyUsageStats.cacheHitPercent)% of prompt tokens came from the cache.") {
                Text(appState.monthlyUsageStats.formattedCost)
                    .font(.body.monospacedDigit())
                    .foregroundStyle(.secondary)
            }
            if hasMonthlyUsageStats {
                SettingsRow(title: "Reset 30-day total", detail: "Starts the 30-day count again from zero.", entry: SettingsIndex.resetSpending) {
                    Button("Reset") { appState.resetMonthlyUsage() }
                }
            }
        } header: {
            Text("Spending")
        } footer: {
            Text("Estimated from token counts. Only daily totals are kept, never prompts or transcripts.")
                .foregroundStyle(.secondary)
        }
    }

    // MARK: - Log

    private var logSection: some View {
        Section {
            VStack(alignment: .leading, spacing: 8) {
                HStack {
                    SettingLabel(title: "Activity log", detail: "The most recent events, newest at the bottom.")
                    Spacer()
                    if !appState.recentLog.isEmpty {
                        Button("Clear Log") { appState.clearLogs() }
                            .help("Clear the activity log (in memory and on disk)")
                    }
                }
                if appState.recentLog.isEmpty {
                    Text("Nothing yet.")
                        .font(.subheadline)
                        .foregroundStyle(.secondary)
                } else {
                    let lines = appState.recentLog.suffix(60)
                    let text = Text(lines.joined(separator: "\n"))
                        .font(.system(size: 10.5, design: .monospaced))
                        .foregroundStyle(.secondary)
                        .textSelection(.enabled)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .padding(10)
                    Group {
                        if lines.count > 12 {
                            ScrollView { text }
                                .defaultScrollAnchor(.bottom)
                                .frame(height: 220)
                        } else {
                            text
                        }
                    }
                    .background(
                        RoundedRectangle(cornerRadius: 8, style: .continuous)
                            .fill(Color.primary.opacity(0.045))
                    )
                    .overlay(
                        RoundedRectangle(cornerRadius: 8, style: .continuous)
                            .strokeBorder(Color.primary.opacity(0.07), lineWidth: 0.5)
                    )
                    .accessibilityLabel("Activity log")
                }
            }
            .settingAnchor(SettingsIndex.activityLog)
        } header: {
            Text("Recent activity")
        }
    }

    // MARK: - Diagnostics

    private var diagnosticsSection: some View {
        Section("Diagnostics") {
            SettingsRow(
                title: "Copy diagnostics",
                detail: appState.lastTurnTimingSummary.isEmpty
                    ? "Stage timings, model versions, settings and the recent log. No keys; what was said becomes word counts."
                    : "Last command: \(appState.lastTurnTimingSummary)",
                entry: SettingsIndex.diagnostics
            ) {
                Button(diagnosticsCopiedNote ? "Copied!" : "Copy Diagnostics") {
                    DiagnosticsReport.copyToClipboard(from: appState)
                    diagnosticsCopiedNote = true
                    Task { @MainActor in
                        try? await Task.sleep(nanoseconds: 1_800_000_000)
                        diagnosticsCopiedNote = false
                    }
                }
                .help("Copies a report you can paste into a GitHub issue")
            }
            SettingsRow(
                title: "Memory use",
                detail: "\(appState.isSessionAwake ? "Active session" : "Standby"). Browser: \(SystemToolsEngine.defaultBrowserName()). Messages this session: \(appState.sessionTurnCount).",
                entry: SettingsIndex.memoryUse
            ) {
                Text("\(metrics.memoryMB) MB")
                    .font(.body.monospacedDigit())
                    .foregroundStyle(.secondary)
                Button("Refresh") {
                    SettingsActions.refreshPermissions(appState)
                }
                .help("Refresh macOS permissions and memory use")
            }
        }
    }
}
