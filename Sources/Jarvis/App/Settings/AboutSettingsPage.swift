import AppKit
import SwiftUI

/// Version, links, credits and licences.
struct AboutSettingsPage: View {
    private static let repositoryURL = URL(string: "https://github.com/kenveroworks/benson")!
    private static let issuesURL = URL(string: "https://github.com/kenveroworks/benson/issues")!

    private var version: String {
        (Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String) ?? "dev"
    }

    /// The licence texts bundled with the app (absent in a `swift run` build).
    private var licensesFolder: URL? {
        guard let url = Bundle.main.resourceURL?.appendingPathComponent("LICENSES", isDirectory: true),
              FileManager.default.fileExists(atPath: url.path) else { return nil }
        return url
    }

    var body: some View {
        SettingsForm(page: .about, showsHeader: false) {
            Section {
                HStack(spacing: 14) {
                    Image(nsImage: NSApp.applicationIconImage ?? NSImage())
                        .resizable()
                        .frame(width: 56, height: 56)
                        .accessibilityHidden(true)
                    VStack(alignment: .leading, spacing: 3) {
                        Text("Benson")
                            .font(.system(size: 20, weight: .semibold))
                        Text("Hands-free voice control for your Mac. Local speech, your own API key.")
                            .font(.subheadline)
                            .foregroundStyle(.secondary)
                            .fixedSize(horizontal: false, vertical: true)
                        Text("Version \(version)")
                            .font(.subheadline.monospacedDigit())
                            .foregroundStyle(.secondary)
                            .textSelection(.enabled)
                    }
                    Spacer(minLength: 0)
                }
                .padding(.vertical, 4)
                .accessibilityElement(children: .combine)
                .settingAnchor(SettingsIndex.version)
            }

            Section("Links") {
                linkRow("Source code", detail: "Benson is open source on GitHub.", url: Self.repositoryURL, entry: SettingsIndex.links)
                linkRow("Releases", detail: "Release notes and downloads.", url: UpdateChecker.releasesPageURL)
                linkRow("Report a problem", detail: "Copy diagnostics on the Activity page and paste them into an issue.", url: Self.issuesURL)
            }

            Section {
                creditRow("Earlybird", detail: "Speech model by Sahil Mahendrakar, fine-tuned from Moonshine Tiny.", licence: "MIT")
                creditRow("FluidAudio", detail: "On-device speech, voice detection and audio models by FluidInference.", licence: "Apache 2.0")
                creditRow("Sparkle", detail: "Signed updates, by the Sparkle Project.", licence: "MIT")
                creditRow("Darian voices", detail: "Spoken reply voices by Austin Way, with the CMU Pronouncing Dictionary.", licence: "MIT")
                if LocalClickModelSlot.creditLine != nil {
                    ForEach(LocalClickModelSlot.credits, id: \.name) { credit in
                        creditRow(credit.name, detail: credit.detail, licence: credit.licence)
                    }
                }
                SettingsRow(title: "Licence texts", detail: "The full licences ship inside Benson.app.") {
                    Button("Show in Finder") {
                        if let folder = licensesFolder {
                            NSWorkspace.shared.activateFileViewerSelecting([folder])
                        }
                    }
                    .disabled(licensesFolder == nil)
                }
            } header: {
                Text("Credits and licences")
            }
            .settingAnchor(SettingsIndex.credits)
        }
    }

    private func linkRow(_ title: String, detail: String, url: URL, entry: SettingsSearchEntry? = nil) -> some View {
        SettingsRow(title: title, detail: detail, entry: entry) {
            Link(destination: url) {
                Label("Open", systemImage: "arrow.up.right")
                    .labelStyle(.titleAndIcon)
            }
            .accessibilityLabel("Open \(title)")
            .help(url.absoluteString)
        }
    }

    private func creditRow(_ name: String, detail: String, licence: String) -> some View {
        SettingsRow(title: name, detail: detail) {
            SettingsStatusBadge(text: licence, tint: .secondary)
        }
    }
}
