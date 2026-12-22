import Foundation

/// Passive, read-only check for a newer stable GitHub release, run shortly after launch and then
/// once a day while Benson stays running (a menu-bar app that launches at login is rarely relaunched).
/// Sends no app version, telemetry, or cookies, and only ever shows a link. It runs unless
/// "Update automatically" is on and this copy can update itself; `AppUpdater` downloads and installs updates then.
public enum UpdateChecker: Sendable {
    /// How often a running app looks for a newer release.
    public static let checkInterval: TimeInterval = 24 * 60 * 60
    private static let lastCheckKey = "jarvis.lastUpdateCheckAt"

    /// Pure schedule decision: check when never checked, when the interval has passed, or when the
    /// clock moved backwards (so a bad timestamp can never suppress checks forever).
    public static func shouldCheck(now: Date, lastCheckedAt: Date?, interval: TimeInterval = checkInterval) -> Bool {
        guard let last = lastCheckedAt else { return true }
        let elapsed = now.timeIntervalSince(last)
        return elapsed < 0 || elapsed >= interval
    }

    public static var lastCheckedAt: Date? {
        get {
            let raw = UserDefaults.standard.double(forKey: lastCheckKey)
            return raw > 0 ? Date(timeIntervalSince1970: raw) : nil
        }
        set {
            if let newValue {
                UserDefaults.standard.set(newValue.timeIntervalSince1970, forKey: lastCheckKey)
            } else {
                UserDefaults.standard.removeObject(forKey: lastCheckKey)
            }
        }
    }

    public static let releasesPageURL = URL(string: "https://github.com/kenveroworks/benson/releases/latest")!
    private static let latestAPIURL = URL(string: "https://api.github.com/repos/kenveroworks/benson/releases/latest")!
    private static let maxResponseBytes = 262_144

    private struct LatestReleasePayload: Decodable {
        let tag_name: String?
        let draft: Bool?
        let prerelease: Bool?
    }

    public static func parseVersion(_ raw: String, allowSuffix: Bool = false) -> [Int]? {
        var s = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        if s.hasPrefix("v") || s.hasPrefix("V") {
            s.removeFirst()
        }
        if allowSuffix, let cut = s.firstIndex(where: { $0 == "-" || $0 == "+" }) {
            s = String(s[..<cut])
        } else if s.contains("-") || s.contains("+") {
            return nil
        }
        let parts = s.split(separator: ".", omittingEmptySubsequences: false)
        guard (2...4).contains(parts.count) else { return nil }
        var nums: [Int] = []
        nums.reserveCapacity(parts.count)
        for part in parts {
            guard !part.isEmpty, part.allSatisfy({ $0.isASCII && $0.isNumber }), let n = Int(part) else {
                return nil
            }
            nums.append(n)
        }
        return nums
    }

    public static func isNewerVersion(latest: String, current: String) -> Bool {
        guard let l = parseVersion(latest),
              let c = parseVersion(current, allowSuffix: true) else {
            return false
        }
        let count = max(l.count, c.count)
        for i in 0..<count {
            let lv = i < l.count ? l[i] : 0
            let cv = i < c.count ? c[i] : 0
            if lv != cv { return lv > cv }
        }
        return false
    }

    public static func extractNewerTag(from data: Data, currentVersion: String) -> String? {
        guard !data.isEmpty, data.count <= maxResponseBytes,
              let payload = try? JSONDecoder().decode(LatestReleasePayload.self, from: data),
              payload.draft != true,
              payload.prerelease != true,
              let rawTag = payload.tag_name?.trimmingCharacters(in: .whitespacesAndNewlines),
              isNewerVersion(latest: rawTag, current: currentVersion) else {
            return nil
        }
        let stripped = (rawTag.hasPrefix("v") || rawTag.hasPrefix("V")) ? String(rawTag.dropFirst()) : rawTag
        return "v\(stripped)"
    }

    public static func checkForUpdate(
        currentVersion: String? = Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String
    ) async -> String? {
        // A copy built from a changed source must not offer the original app, which would replace the changes.
        if Bundle.main.object(forInfoDictionaryKey: "BensonPersonalBuild") != nil { return nil }
        guard let current = currentVersion?.trimmingCharacters(in: .whitespacesAndNewlines),
              !current.isEmpty,
              parseVersion(current, allowSuffix: true) != nil else {
            return nil
        }
        let cfg = URLSessionConfiguration.ephemeral
        cfg.timeoutIntervalForRequest = 6
        cfg.timeoutIntervalForResource = 6
        cfg.httpShouldSetCookies = false
        cfg.httpCookieAcceptPolicy = .never
        cfg.urlCache = nil
        cfg.requestCachePolicy = .reloadIgnoringLocalCacheData

        let session = URLSession(configuration: cfg)
        defer { session.finishTasksAndInvalidate() }

        var req = URLRequest(url: latestAPIURL)
        req.httpMethod = "GET"
        req.setValue("application/vnd.github+json", forHTTPHeaderField: "Accept")
        req.setValue("2022-11-28", forHTTPHeaderField: "X-GitHub-Api-Version")
        req.setValue("Benson", forHTTPHeaderField: "User-Agent")

        guard let (data, response) = try? await session.data(for: req),
              let http = response as? HTTPURLResponse,
              http.statusCode == 200 else {
            return nil
        }
        return extractNewerTag(from: data, currentVersion: current)
    }
}
