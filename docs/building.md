# Build Benson from source

Bug reports and pull requests are welcome. This repo holds all three apps: the Mac app (Swift) is at the root, the Windows app (C# / .NET 9) is in [`windows/`](../windows/), and the Linux app (C# / .NET 9 with Avalonia) is in [`linux/`](../linux/) and shares the Windows app's core. Each has its own CI, and one tag releases all three.

## Mac

Requires Xcode with Swift 6.2.

```zsh
git clone https://github.com/kenveroworks/benson.git
cd benson
swift test
./scripts/build_app.sh
open build/Benson.app
```

> Tip: Create a self-signed code-signing certificate named `Benson Local Dev` in Keychain Access so `./scripts/build_app.sh` preserves macOS Accessibility, Screen Recording, and Keychain permissions across rebuilds. Without it, ad-hoc signing asks you to re-grant permissions after updates.

**Release signing (maintainers).** `./scripts/build_app.sh` signs with `BENSON_SIGN_IDENTITY` when it is set, and otherwise with the Developer ID Application certificate in your keychain that expires last (then `Benson Local Dev`, then ad-hoc). The release workflow signs with the Developer ID certificate in the `BENSON_SIGN_P12_BASE64`, `BENSON_SIGN_P12_PASSWORD` and `BENSON_SIGN_IDENTITY` secrets (Hardened Runtime and a secure timestamp, helpers first), notarizes the app with the App Store Connect API key in `BENSON_NOTARY_KEY_P8` (the base64 of the .p8 file), `BENSON_NOTARY_KEY_ID` and `BENSON_NOTARY_ISSUER_ID`, and staples the ticket before zipping. A tag fails unless Apple accepts it. A pull request that changes the workflow runs the same steps as a dry run.

**Voice regression.** `swift test` replays a shared corpus through the wake, endpoint and addressee logic and fails if wake recall, false wakes, early cut-offs or endpoint delay get worse. To hear how the bundled recognizer does on spoken phrases (system voice, no microphone, no network):

```zsh
swift build -c release
.build/release/Jarvis --voice-regression --audio
```

## Windows

Requires the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0). From `windows/`:

```powershell
dotnet test src/Benson.Tests/Benson.Tests.csproj
./scripts/build.ps1 -Runtime win-x64
.\dist\Benson-win-x64\Benson.exe
```

More options are in the [Windows README](../windows/README.md#build--run-windows-1011).

## Linux

Requires the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0). From `linux/`:

```bash
dotnet test src/Benson.Linux.Tests/Benson.Linux.Tests.csproj
./scripts/build.sh linux-x64
./dist/Benson-linux-x64/Benson
```

More options, including the one-shot `benson --run` mode for scripts and benchmarks, are in the [Linux README](../linux/README.md#build-from-source).
