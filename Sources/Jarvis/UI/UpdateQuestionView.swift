import AppKit
import SwiftUI

/// "Keep Benson up to date automatically?", in setup and in `UpdateQuestionWindowController`.
struct UpdateQuestionView: View {
    let orbSize: CGFloat
    let onAnswer: (Bool) -> Void

    @Environment(\.colorScheme) private var colorScheme

    var body: some View {
        let p = OnboardingPalette(isDark: colorScheme == .dark)
        VStack(spacing: 0) {
            Spacer(minLength: 0)

            BensonOnboardingOrb(size: orbSize, symbol: "arrow.up", isDark: colorScheme == .dark)
                .padding(.bottom, orbSize * 0.27)

            Text(UpdateQuestion.text)
                .font(.system(size: 22, weight: .semibold))
                .tracking(-0.35)
                .foregroundStyle(p.textPrimary)
                .multilineTextAlignment(.center)
                .fixedSize(horizontal: false, vertical: true)

            Text(UpdateQuestion.detail)
                .font(.system(size: 14))
                .foregroundStyle(p.textSecondary)
                .multilineTextAlignment(.center)
                .fixedSize(horizontal: false, vertical: true)
                .padding(.top, 9)

            Spacer(minLength: 24)

            VStack(spacing: 10) {
                button(UpdateQuestion.yes, foreground: p.primaryFg, background: p.primaryBg) { onAnswer(true) }
                button(UpdateQuestion.no, foreground: p.primaryMutedFg, background: p.primaryMutedBg) { onAnswer(false) }
            }
        }
    }

    private func button(_ title: String, foreground: Color, background: Color, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Text(title)
                .font(.system(size: 14, weight: .semibold))
                .foregroundStyle(foreground)
                .frame(maxWidth: .infinity)
                .frame(height: 41)
                .background(Capsule().fill(background))
        }
        .buttonStyle(.plain)
    }
}

/// Asks someone who already finished setup, once. It never takes the keyboard from the app in front, and closing it is
/// a no.
@MainActor
final class UpdateQuestionWindowController: NSObject, NSWindowDelegate {
    static let shared = UpdateQuestionWindowController()
    static let size = NSSize(width: 432, height: 330)

    private var panel: NSPanel?

    func show() {
        guard panel == nil else { return }
        UpdateQuestion.markAsked()
        let panel = NSPanel(
            contentRect: NSRect(origin: .zero, size: Self.size),
            styleMask: [.titled, .closable, .fullSizeContentView, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )
        panel.titlebarAppearsTransparent = true
        panel.titleVisibility = .hidden
        panel.title = "Benson Updates"
        panel.isMovableByWindowBackground = true
        panel.isReleasedWhenClosed = false
        panel.hidesOnDeactivate = false
        panel.level = .floating
        panel.standardWindowButton(.miniaturizeButton)?.isHidden = true
        panel.standardWindowButton(.zoomButton)?.isHidden = true
        panel.delegate = self
        panel.contentView = Self.contentView { [weak self] yes in
            AppState.shared.updatesAutomatically = yes
            self?.panel?.close()
        }
        panel.center()
        panel.orderFrontRegardless()
        self.panel = panel
    }

    static func contentView(onAnswer: @escaping (Bool) -> Void) -> NSView {
        let hosting = NSHostingView(rootView: UpdateQuestionPanelContent(onAnswer: onAnswer))
        // The panel has a fixed size. Left alone, the hosting view adds the title bar's height to it.
        hosting.sizingOptions = []
        hosting.frame = NSRect(origin: .zero, size: size)
        return hosting
    }

    func windowWillClose(_ notification: Notification) { panel = nil }
}

private struct UpdateQuestionPanelContent: View {
    let onAnswer: (Bool) -> Void
    @Environment(\.colorScheme) private var colorScheme

    var body: some View {
        ZStack {
            OnboardingPalette(isDark: colorScheme == .dark).bg.ignoresSafeArea()
            UpdateQuestionView(orbSize: 62, onAnswer: onAnswer)
                .padding(.horizontal, 26)
                .padding(.top, 34)
                .padding(.bottom, 24)
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .ignoresSafeArea()
    }
}
