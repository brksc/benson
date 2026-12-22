// Makes the two files that installed copies of Benson read to find a new release:
//   appcast.xml         the Mac app (Sparkle)
//   benson-update.json  the Windows and Linux apps
// Both are signed with the same Ed25519 key, and so is the Mac archive. See docs/auto-updates.md.
//
//   swift scripts/update_feeds.swift check-key
//       Is the key in BENSON_UPDATE_PRIVATE_KEY the one Resources/update-public-key.txt belongs to?
//   swift scripts/update_feeds.swift public-key
//       Prints the public half of BENSON_UPDATE_PRIVATE_KEY (for the throwaway keys that tests and dry runs use).
//   swift scripts/update_feeds.swift make --version 0.6.0 --archives <folder> --download-url <url> --out <folder>
//       --sign-update <Sparkle's sign_update>
//       Every file is checked against the public key again before this succeeds.
//
// Options: --public-key-file <file>, --bundle-id <id>, and --dry-run, which lets the Mac app carry another key (a dry
// run of the release signs with a throwaway one). The private key is only ever read from the environment, and is
// never printed or written to a file.

import CryptoKit
import Foundation

struct Failure: Error, CustomStringConvertible {
    let description: String
    init(_ description: String) { self.description = description }
}

func option(_ name: String, default fallback: String? = nil) throws -> String {
    let arguments = CommandLine.arguments
    if let at = arguments.firstIndex(of: "--" + name), at + 1 < arguments.count { return arguments[at + 1] }
    guard let fallback else { throw Failure("Missing --\(name).") }
    return fallback
}

// MARK: - Keys

func privateKey() throws -> Curve25519.Signing.PrivateKey {
    let text = (ProcessInfo.processInfo.environment["BENSON_UPDATE_PRIVATE_KEY"] ?? "")
        .trimmingCharacters(in: .whitespacesAndNewlines)
    guard !text.isEmpty else {
        throw Failure("The secret BENSON_UPDATE_PRIVATE_KEY is not set. A release without it could never reach anyone automatically. Follow docs/auto-updates.md.")
    }
    guard let seed = Data(base64Encoded: text), seed.count == 32,
          let key = try? Curve25519.Signing.PrivateKey(rawRepresentation: seed) else {
        throw Failure("BENSON_UPDATE_PRIVATE_KEY is not a private key from Sparkle's generate_keys (32 bytes in base64). Export it again: docs/auto-updates.md.")
    }
    return key
}

func publicKey() throws -> Curve25519.Signing.PublicKey {
    let path = try option("public-key-file", default: "Resources/update-public-key.txt")
    let lines = try String(contentsOfFile: path, encoding: .utf8).split(separator: "\n").map { $0.trimmingCharacters(in: .whitespaces) }
    guard let line = lines.first(where: { !$0.isEmpty && !$0.hasPrefix("#") }) else {
        throw Failure("\(path) has no public key yet. Benson cannot be released until it does. Follow docs/auto-updates.md.")
    }
    guard let bytes = Data(base64Encoded: line), let key = try? Curve25519.Signing.PublicKey(rawRepresentation: bytes) else {
        throw Failure("\(path) does not hold a public key as generate_keys prints it (44 characters of base64).")
    }
    return key
}

func matchingKeys() throws -> (Curve25519.Signing.PrivateKey, Curve25519.Signing.PublicKey) {
    let (secret, known) = (try privateKey(), try publicKey())
    guard secret.publicKey.rawRepresentation == known.rawRepresentation else {
        throw Failure("BENSON_UPDATE_PRIVATE_KEY and the public key in the repository are not a pair. Every installed copy would refuse this release. Its public half is \(secret.publicKey.rawRepresentation.base64EncodedString()).")
    }
    return (secret, known)
}

// MARK: - Files

@discardableResult
func run(_ tool: String, _ arguments: [String], input: String = "") throws -> Data {
    let process = Process()
    process.executableURL = URL(fileURLWithPath: tool)
    process.arguments = arguments
    let (stdin, stdout) = (Pipe(), Pipe())
    process.standardInput = stdin
    process.standardOutput = stdout
    try process.run()
    stdin.fileHandleForWriting.write(Data(input.utf8))
    try stdin.fileHandleForWriting.close()
    let output = stdout.fileHandleForReading.readDataToEndOfFile()
    process.waitUntilExit()
    guard process.terminationStatus == 0 else {
        throw Failure("\(URL(fileURLWithPath: tool).lastPathComponent) failed (\(process.terminationStatus)).")
    }
    return output
}

struct Archive {
    let url: URL
    let data: Data
    var name: String { url.lastPathComponent }
    var sha256: String { SHA256.hash(data: data).map { String(format: "%02x", $0) }.joined() }

    init(_ url: URL) throws {
        self.url = url
        data = try Data(contentsOf: url, options: .mappedIfSafe)
        guard !data.isEmpty else { throw Failure("\(url.lastPathComponent) is empty.") }
    }
}

struct Manifest: Encodable {
    struct File: Encodable {
        let platform, name, url: String
        let size: Int
        let sha256: String
    }
    let format = 1
    let product = "Benson"
    let version: String
    let files: [File]
}

struct SignedManifest: Codable {
    let manifest, signature: Data
}

/// The signed part of a feed and its signature, read back the way Sparkle does.
func signedPart(of feed: Data) throws -> (Data, Data) {
    guard let start = feed.range(of: Data("<!-- sparkle-signatures:".utf8), options: .backwards) else {
        throw Failure("sign_update did not sign the feed.")
    }
    let block = String(decoding: feed[start.lowerBound...], as: UTF8.self)
    guard let line = block.split(separator: "\n").first(where: { $0.hasPrefix("edSignature:") }),
          let signature = Data(base64Encoded: line.dropFirst("edSignature:".count).trimmingCharacters(in: .whitespaces)) else {
        throw Failure("The feed has no signature.")
    }
    return (Data(feed[..<start.lowerBound]), signature)
}

func make() throws {
    let (secret, known) = try matchingKeys()
    let version = try option("version")
    guard version.range(of: #"^\d+\.\d+(\.\d+)?$"#, options: .regularExpression) != nil else {
        throw Failure("\(version) is not a release version such as 0.6.0.")
    }
    let folder = URL(fileURLWithPath: try option("archives"), isDirectory: true)
    let out = URL(fileURLWithPath: try option("out"), isDirectory: true)
    let base = try option("download-url")
    let bundleID = try option("bundle-id", default: "com.kenveroworks.benson")
    try FileManager.default.createDirectory(at: out, withIntermediateDirectories: true)

    // The Mac app.
    let mac = try Archive(folder.appendingPathComponent("Benson-v\(version)-macos-arm64.zip"))
    let info = try PropertyListSerialization.propertyList(
        from: run("/usr/bin/unzip", ["-p", mac.url.path, "Benson.app/Contents/Info.plist"]), format: nil
    ) as? [String: Any] ?? [:]
    var expected = [
        "CFBundleVersion": version, "CFBundleShortVersionString": version, "CFBundleIdentifier": bundleID,
        "SUPublicEDKey": known.rawRepresentation.base64EncodedString()
    ]
    if CommandLine.arguments.contains("--dry-run") { expected["SUPublicEDKey"] = nil }
    for (key, value) in expected where info[key] as? String != value {
        throw Failure("The Mac app in \(mac.name) has \(key) \(info[key] ?? "missing") instead of \(value), so it could not update itself.")
    }
    let macSignature = try secret.signature(for: mac.data)
    let date = DateFormatter()
    date.locale = Locale(identifier: "en_US_POSIX")
    date.timeZone = TimeZone(identifier: "UTC")
    date.dateFormat = "EEE, dd MMM yyyy HH:mm:ss Z"
    let feedURL = out.appendingPathComponent("appcast.xml")
    try Data("""
    <?xml version="1.0" encoding="utf-8"?>
    <rss version="2.0" xmlns:sparkle="http://www.andymatuschak.org/xml-namespaces/sparkle">
      <channel>
        <title>Benson</title>
        <sparkle:bundleIdentifier>\(bundleID)</sparkle:bundleIdentifier>
        <item>
          <title>Benson \(version)</title>
          <pubDate>\(date.string(from: Date()))</pubDate>
          <sparkle:version>\(version)</sparkle:version>
          <sparkle:shortVersionString>\(version)</sparkle:shortVersionString>
          <sparkle:minimumSystemVersion>\(info["LSMinimumSystemVersion"] as? String ?? "14.0")</sparkle:minimumSystemVersion>
          <sparkle:hardwareRequirements>arm64</sparkle:hardwareRequirements>
          <enclosure url="\(base)/\(mac.name)" length="\(mac.data.count)" type="application/octet-stream" sparkle:edSignature="\(macSignature.base64EncodedString())"/>
        </item>
      </channel>
    </rss>

    """.utf8).write(to: feedURL)
    try run(
        option("sign-update"), ["--ed-key-file", "-", "--disable-signing-warning", feedURL.path],
        input: secret.rawRepresentation.base64EncodedString() + "\n"
    )

    // The Windows and Linux apps.
    let platforms = [("win-x64", "zip"), ("win-arm64", "zip"), ("linux-x64", "tar.gz"), ("linux-arm64", "tar.gz")]
    let files = try platforms.map { platform, type in
        let archive = try Archive(folder.appendingPathComponent("Benson-v\(version)-\(platform).\(type)"))
        return Manifest.File(platform: platform, name: archive.name, url: "\(base)/\(archive.name)", size: archive.data.count, sha256: archive.sha256)
    }
    let encoder = JSONEncoder()
    encoder.outputFormatting = [.sortedKeys, .withoutEscapingSlashes]
    let manifest = try encoder.encode(Manifest(version: version, files: files))
    let manifestURL = out.appendingPathComponent("benson-update.json")
    try encoder.encode(SignedManifest(manifest: manifest, signature: secret.signature(for: manifest))).write(to: manifestURL)

    // Read everything back, and check it with nothing but the public key that installed copies have.
    let (feed, feedSignature) = try signedPart(of: Data(contentsOf: feedURL))
    let written = try JSONDecoder().decode(SignedManifest.self, from: Data(contentsOf: manifestURL))
    guard known.isValidSignature(macSignature, for: mac.data),
          known.isValidSignature(feedSignature, for: feed),
          known.isValidSignature(written.signature, for: written.manifest) else {
        throw Failure("A signature did not check out against the public key. Nothing was published.")
    }
    print("Signed appcast.xml and benson-update.json for \(version), and checked them against the public key.")
}

do {
    switch CommandLine.arguments.dropFirst().first {
    case "check-key":
        _ = try matchingKeys()
        print("The update key and the public key in the repository are a pair.")
    case "public-key": print(try privateKey().publicKey.rawRepresentation.base64EncodedString())
    case "make": try make()
    default: throw Failure("Use check-key, public-key or make (see the top of this file).")
    }
} catch {
    // GitHub shows a line that starts with ::error:: on the run's page.
    print(ProcessInfo.processInfo.environment["GITHUB_ACTIONS"] == "true" ? "::error::\(error)" : "error: \(error)")
    exit(1)
}
