// swift-tools-version: 6.2
import PackageDescription

/// Benson.app keeps Sparkle.framework in Contents/Frameworks.
let bundledFrameworks: LinkerSetting = .unsafeFlags(["-Xlinker", "-rpath", "-Xlinker", "@executable_path/../Frameworks"])

let package = Package(
    name: "Jarvis",
    platforms: [
        .macOS(.v14)
    ],
    products: [
        .executable(name: "Jarvis", targets: ["Jarvis"]),
        .library(name: "JarvisCore", targets: ["JarvisCore"])
    ],
    dependencies: [
        // Pure ASR + VAD traits only (`traits: []` drops TTS, Diarizer & the 8 MB Rust xcframework).
        // The `TTS` trait was tried for spoken replies and left out: it builds, but adds about 5 MB
        // to the binary plus a 1 MB resource bundle, and every backend downloads its models on
        // first use (PocketTTS English is about 550 MB). The macOS system voice already gives
        // spoken replies with no download (Audio/SystemVoiceSpeaker.swift).
        .package(url: "https://github.com/FluidInference/FluidAudio.git", from: "0.18.4", traits: []),
        // Signed automatic updates (App/AppUpdater.swift, docs/auto-updates.md). 2.11 is the first version that can
        // refuse every update without a valid EdDSA signature, with no code-signing fallback.
        .package(url: "https://github.com/sparkle-project/Sparkle", from: "2.11.0")
    ],
    targets: [
        .target(
            name: "JarvisCore",
            dependencies: [
                .product(name: "FluidAudio", package: "FluidAudio"),
                .product(name: "Sparkle", package: "Sparkle")
            ],
            path: "Sources/Jarvis",
            exclude: ["LipSync"],
            linkerSettings: [
                .linkedFramework("AppKit"),
                .linkedFramework("SwiftUI"),
                .linkedFramework("AVFoundation"),
                .linkedFramework("AudioToolbox"),
                .linkedFramework("Speech"),
                .linkedFramework("CoreML"),
                .linkedFramework("Accelerate"),
                .linkedFramework("Vision"),
                .linkedFramework("ScreenCaptureKit"),
                .linkedFramework("CoreMedia"),
                .linkedFramework("CoreText"),
                .linkedFramework("VideoToolbox"),
                .linkedFramework("ApplicationServices"),
                .linkedFramework("Security"),
                .linkedFramework("QuartzCore"),
                .linkedFramework("Carbon")
            ]
        ),
        .executableTarget(
            name: "Jarvis",
            dependencies: ["JarvisCore"],
            path: "Sources/JarvisEntry",
            linkerSettings: [bundledFrameworks]
        ),
        // Never shipped: the updater on its own (no microphone, hotkeys or windows), for scripts/update_rehearsal.py.
        .executableTarget(
            name: "BensonUpdateRehearsal",
            dependencies: ["JarvisCore"],
            path: "Sources/BensonUpdateRehearsal",
            linkerSettings: [bundledFrameworks]
        ),
        .testTarget(
            name: "JarvisTests",
            dependencies: ["JarvisCore"],
            path: "Tests/JarvisTests"
        )
    ]
)
