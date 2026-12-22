import AppKit
import JarvisCore

/// Benson's updater inside a real app bundle, with nothing else: no microphone, hotkeys, windows or keychain. Built and
/// run only by scripts/update_rehearsal.py, under its own bundle ID, so it can never touch an installed Benson.
///
/// It keeps its files in "data" next to the app. `log.txt` says what happened. A file named `busy` stands for Benson
/// working, `no` for automatic updates being off, and `quit` asks for a normal quit.
@MainActor
final class Rehearsal: NSObject, NSApplicationDelegate {
    private let data = Bundle.main.bundleURL.deletingLastPathComponent().appendingPathComponent("data", isDirectory: true)
    private let version = Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "?"
    private var switchIsOn = true
    private var isQuitting = false

    func applicationDidFinishLaunching(_ notification: Notification) {
        try? FileManager.default.createDirectory(at: data, withIntermediateDirectories: true)
        log("started")
        switchIsOn = !has("no")
        AppUpdater.shared.start(automatic: switchIsOn, host: AppUpdater.Host(
            isIdle: { [weak self] in self.map { !$0.has("busy") } ?? false },
            statusChanged: { [weak self] in self?.log("status \($0)") },
            showDownloadLink: { [weak self] in self?.log("link") },
            log: { [weak self] in self?.log("updater: \($0)") },
            quietSeconds: 3,
            pollSeconds: 0.5
        ))
        Timer.scheduledTimer(withTimeInterval: 0.25, repeats: true) { _ in
            MainActor.assumeIsolated { self.readRequests() }
        }
    }

    func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply {
        AppUpdater.shared.mayQuitNow(userAsked: isQuitting) ? .terminateNow : .terminateCancel
    }

    func applicationWillTerminate(_ notification: Notification) { log("quit") }

    private func readRequests() {
        if has("no") == switchIsOn {
            switchIsOn.toggle()
            log("switch \(switchIsOn ? "on" : "off")")
            AppUpdater.shared.switchChanged(to: switchIsOn)
        }
        if has("quit") {
            try? FileManager.default.removeItem(at: data.appendingPathComponent("quit"))
            isQuitting = true
            NSApp.terminate(nil)
        }
    }

    private func has(_ name: String) -> Bool {
        FileManager.default.fileExists(atPath: data.appendingPathComponent(name).path)
    }

    private func log(_ line: String) {
        let url = data.appendingPathComponent("log.txt")
        let entry = Data("\(version) [\(ProcessInfo.processInfo.processIdentifier)] \(line)\n".utf8)
        if let handle = try? FileHandle(forWritingTo: url) {
            handle.seekToEndOfFile()
            handle.write(entry)
            try? handle.close()
        } else {
            try? entry.write(to: url)
        }
    }
}

guard Bundle.main.bundleIdentifier == "com.kenveroworks.benson.updatetest" else {
    FileHandle.standardError.write(Data("Run this through scripts/update_rehearsal.py.\n".utf8))
    exit(2)
}
MainActor.assumeIsolated {
    let delegate = Rehearsal()
    NSApplication.shared.setActivationPolicy(.accessory)
    NSApplication.shared.delegate = delegate
    withExtendedLifetime(delegate) { NSApplication.shared.run() }
}
