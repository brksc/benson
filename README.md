<p align="center">
  <img src="docs/icon.png" width="96" height="96" alt="Benson app icon" />
</p>

<h1 align="center">Benson</h1>

<p align="center">
  <strong>The fastest open-source Skydive alternative for macOS, Windows and Linux.</strong><br/>
  Tell it what you want, and it looks at your screen, then clicks and types to get it done.<br/>
  100% local voice, streaming actions that start before you finish speaking, BYOK, zero subscription.
</p>

<p align="center">
  <a href="https://usebenson.com"><strong>usebenson.com</strong></a>
  &nbsp;·&nbsp; <a href="https://github.com/kenveroworks/benson/releases/latest"><strong>Download for Mac, Windows and Linux</strong></a>
  &nbsp;·&nbsp; <a href="#five-things-to-try">What it can do</a>
  &nbsp;·&nbsp; <a href="#install">Install</a>
  &nbsp;·&nbsp; <a href="#build-from-source">Build from source</a>
</p>

<p align="center">
  <a href="https://github.com/kenveroworks/benson/releases"><img src="https://img.shields.io/github/downloads/kenveroworks/benson/total?label=downloads" alt="Total downloads" /></a>
</p>

<p align="center">Sponsored by</p>

<p align="center">
  <a href="https://openrouter.ai"><picture><source media="(prefers-color-scheme: dark)" srcset="docs/sponsors/openrouter-dark.svg" /><img src="docs/sponsors/openrouter-light.svg" width="31" height="22" align="absmiddle" alt="OpenRouter logo" /></picture></a>&nbsp;&nbsp;<a href="https://openrouter.ai"><strong>OpenRouter</strong></a>
  &nbsp;&nbsp;&nbsp;&nbsp;&nbsp;
  <a href="https://instabox.sh"><img src="docs/sponsors/instabox.svg" width="28" height="28" align="absmiddle" alt="InstaBox logo" /></a>&nbsp;&nbsp;<a href="https://instabox.sh"><strong>InstaBox</strong></a> (YC)
  &nbsp;&nbsp;&nbsp;&nbsp;&nbsp;
  <a href="https://revyl.com"><picture><source media="(prefers-color-scheme: dark)" srcset="docs/sponsors/revyl-dark.svg" /><img src="docs/sponsors/revyl-light.svg" width="36" height="36" align="absmiddle" alt="Revyl logo" /></picture></a>&nbsp;&nbsp;<a href="https://revyl.com"><strong>Revyl</strong></a>
</p>

<p align="center">
  <img src="docs/hud-states.png" width="560" alt="Benson Listening, Thinking, and Working status pills" />
</p>

https://github.com/user-attachments/assets/a097c641-787c-4eeb-92fe-eb5b4cdb278a

<sub>The video and the picture above were recorded on an earlier version. Benson now uses one floating bar at the top of the screen for typing, voice and status. It shows what Benson is doing ("Opening YouTube") and never shows your words.</sub>

## Five things to try

Say the wake word once, then keep talking naturally. You can choose "Benson" or "Hey Benson" in Settings.

1. **"Benson, open YouTube"** (instant, handled on your computer)
2. **"What is this?"** while pointing at something (explains what is under your cursor)
3. **"Summarize this page"** (reads the screen and answers in a card)
4. **"Reply to the last email and say thanks"** (a multi-step task across apps)
5. **"When I say good morning, open Mail then open Calendar"** (creates a voice shortcut)

Prefer typing? Press **Option + Space** on a Mac, **Alt + Space** on Windows or **Ctrl + Shift + Space** on Linux for a silent command bar at the top of the screen.

After each command Benson keeps listening for follow-ups for about a minute, so you do not have to repeat the wake word. The microphone on the bar shows when that is on. Click it to end it early.

## How it differs from OpenAI's Skydive

Skydive is the closest product, so here is an honest comparison as of this writing.

- **No plan and no weekly cap.** Benson runs on your own API key and you pay per use. Skydive needs a ChatGPT Pro or Business plan and draws on a weekly allowance.
- **Works wherever your API key works**, including the EU, the UK and Switzerland, where Skydive is not offered.
- **Speech stays on your computer.** Skydive processes a live video stream of your desktop and your microphone audio in the cloud. Benson recognizes speech locally and sends still screenshots only when needed.
- **Runs on macOS 14 and later, on Windows 10 and 11, and on Linux.** Skydive needs macOS 26.
- **Where Skydive is better:** its live video loop handles fast-moving, highly visual work such as games and 3D tools far better. Benson looks at the screen one step at a time, which suits everyday tasks: browsing, email, documents, settings. Dedicated local GUI models and real-time modes are on the roadmap.

## Privacy in one line

Your speech is recognized on your computer and never leaves it; screenshots go only to the model provider whose key you entered, only when a task needs them, with passwords, keys and card numbers masked first.

API keys are stored only in the macOS Keychain, Windows Credential Manager or the Linux desktop keyring (Secret Service: GNOME Keyring or KWallet). Password managers and any apps you block are never captured.

## How to stop it

| To do this | Do this |
|---|---|
| Stop Benson right now | Press **Esc twice**, press **Option + Esc** (Mac), **Alt + Esc** (Windows) or **Ctrl + Esc** (Linux), or say **"stop"**. On Linux under Wayland, use the Stop button or `benson --stop` |
| Pause and take over yourself | Move your mouse (on Linux, X11 only). Benson pauses with a Resume button; click it or say "continue" to carry on |
| Approve or refuse a risky action | Click the card or say "confirm" or "cancel". On a Mac you can also press **Control + Option + Return** or **Control + Option + Esc** |
| Undo what it just did | Say **"undo that"** or click the Undo chip |
| End open mic early | Say **"sleep"** or click the microphone on the bar |
| Stop listening | Turn off **Listening** in the Benson menu (Mac) or the tray menu (Linux), or the wake word in Settings (Windows) |

Benson asks before destructive actions such as deleting files, and it refuses to tamper with credentials and system security settings.

## Install

Every [release](https://github.com/kenveroworks/benson/releases/latest) has all three apps: one zip for the Mac, one zip for each kind of Windows PC, and one archive for each kind of Linux PC.

### Mac

Needs an Apple Silicon Mac on macOS 14 or later.

1. **Download** the latest `Benson-…-macos-arm64.zip` from [Releases](https://github.com/kenveroworks/benson/releases/latest) and unzip it.
2. **Drag `Benson.app` into Applications** and open it. Benson is signed with an Apple Developer ID and notarized by Apple, so it opens like any other app.
3. Benson appears in the menu bar and walks you through setup: an API key, three permissions (Microphone, Accessibility, Screen Recording), and your voice.

Setup finishes right away. A more accurate voice pack (about 632 MB) downloads in the background while you start using Benson, and you can skip it.

### Windows

Needs Windows 10 (version 2004 or later) or Windows 11.

1. **Download** `Benson-…-win-x64.zip` from [Releases](https://github.com/kenveroworks/benson/releases/latest). On an ARM PC (Snapdragon), take `Benson-…-win-arm64.zip` instead.
2. **Unzip it** and run `Benson.exe`. If Windows SmartScreen says it protected your PC, click **More info**, then **Run anyway**.
3. Benson appears in the system tray and walks you through setup.

The Windows app is a native .NET port in [`windows/`](windows/). Its [README](windows/README.md) covers its features and shortcuts in detail.

### Linux

Needs a 64-bit x86 or ARM PC with Ubuntu 22.04 or later, Debian 12, Fedora 40 or later, or a similar distribution. An **X11 session** (GNOME on Xorg, KDE Plasma X11, Xfce, Cinnamon, MATE and others) gets everything. **Wayland** (GNOME, KDE Plasma) is experimental: Benson sees the screen and clicks and types through the desktop's screen-sharing portal, but cannot stop when you press Esc twice or move the mouse.

1. **Download** `Benson-…-linux-x64.tar.gz` from [Releases](https://github.com/kenveroworks/benson/releases/latest) (`linux-arm64` on an ARM PC).
2. **Unpack and install** for your user, no root needed:
   ```bash
   tar -xzf Benson-*-linux-x64.tar.gz
   cd Benson-*-linux-x64
   ./install.sh
   ```
3. **Start Benson** from your app menu (or run `benson`). It appears in the tray and at the top of the screen and walks you through setup.

On X11 there is nothing to grant. On Wayland your desktop asks once to share the screen and allow remote interaction; allow it and let it remember the choice. API keys go into your desktop keyring (GNOME Keyring or KWallet). Optional extras: `tesseract-ocr` for finding text on screen and masking secrets shown as text, `speech-dispatcher` for spoken replies, `ffmpeg` for screen recording. The Linux app lives in [`linux/`](linux/); its [README](linux/README.md) covers supported desktops, shortcuts and limitations in detail, and `benson --self-test` shows what works on your machine.

### The API key and what it costs

Benson uses your own key, so you pay the model provider directly for what you use and nothing to Benson.

- Get an Anthropic key at [console.anthropic.com/settings/keys](https://console.anthropic.com/settings/keys). Claude Haiku 5.5 is the recommended model.
- Rough cost: about a tenth of a cent per step on Haiku 5.5, so most tasks cost less than a cent. That is an estimate from Anthropic's published prices; Benson shows the real running cost.
- Opening apps and sites, scrolling, tab and window commands, dictation and your own shortcuts run on your computer and cost nothing.
- **OpenAI** (`GPT-6 Luna`) and **OpenRouter** also work. For OpenRouter, save your [OpenRouter API key](https://openrouter.ai/settings/keys) and search the live model picker, which lists models with image input and tool calling and shows their prices (it defaults to `anthropic/claude-haiku-5.5`). Local and custom models are experimental.

## Updates

Benson checks for a new version once a day and tells you when one is out. Download the new archive and replace the app (on Linux, run `./install.sh` from the new folder).

On a Mac, releases from v0.5.12 on are signed with Benson's Apple Developer ID every time, so macOS keeps Benson's permissions across updates. Updating from v0.5.11 or earlier asks you to grant them once more, because the app's signature changed. If Benson stops responding to commands after an update, open its Settings: it explains what happened and has a **Reset Benson's Entry** button that clears the stale entry so you can grant it again.

## Troubleshooting

- **Nothing happens when I talk.** Check that listening is on. Then hover the Benson menu-bar or tray icon: its tooltip says what is wrong (microphone in use, key rejected, offline).
- **The command bar shortcut does nothing.** Another app may own it (ChatGPT also uses Option + Space on a Mac). Pick a different one in Settings.
- **It wakes when people only mention its name.** Switch the wake phrase to "Hey Benson" in Settings.
- **Linux: clicks or the screen do not work.** Run `benson --self-test` in a terminal: it checks capture, input, the accessibility bus and the keyring in your session and says what is missing.
- **Reporting a problem.** **Copy Diagnostics** in Settings (under Advanced on a Mac) puts a summary on the clipboard. It contains no keys, and what you said is reduced to word counts. Then [open an issue](https://github.com/kenveroworks/benson/issues).

## Contributing

Bug reports and pull requests are welcome. This repo holds all three apps: the Mac app (Swift) is at the root, the Windows app (C# / .NET 9) is in [`windows/`](windows/), and the Linux app (C# / .NET 9 with Avalonia) is in [`linux/`](linux/) and shares the Windows app's core. Each has its own CI, and one tag releases all three.

## Build from source

### Mac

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

### Windows

Requires the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0). From `windows/`:

```powershell
dotnet test src/Benson.Tests/Benson.Tests.csproj
./scripts/build.ps1 -Runtime win-x64
.\dist\Benson-win-x64\Benson.exe
```

More options are in the [Windows README](windows/README.md#build--run-windows-1011).

### Linux

Requires the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0). From `linux/`:

```bash
dotnet test src/Benson.Linux.Tests/Benson.Linux.Tests.csproj
./scripts/build.sh linux-x64
./dist/Benson-linux-x64/Benson
```

More options, including the one-shot `benson --run` mode for scripts and benchmarks, are in the [Linux README](linux/README.md#build-from-source).

## Under the hood

<details>
<summary>Models, voice, UI, privacy and the MCP server, in detail (Mac)</summary>

- **Models (bring your own key):** Tuned for **Anthropic Claude Haiku 5.5** *(strongly recommended for accurate clicking)*. Also supports **OpenAI GPT-6 Luna** (stateless `store: false`) and **OpenRouter** (dedicated Keychain key and live searchable vision + tools model picker, defaulting to `anthropic/claude-haiku-5.5`), plus **experimental** custom/local endpoints (**Ollama**, **LM Studio**, **MLX**, **vLLM**, plus a 1-click **Vercel DeepSeek 1k/s** preset) under Advanced. Non-Haiku models (especially Gemini via custom OpenAI-compatible endpoints) currently miss clicks more often; Gemini Decision 2 is an optional helper only, not a supported main brain yet. Includes automatic transient retry and overload failover, opt-in **Deep Model Escalation** (Sonnet 5.5 / Sol on hard or stuck turns), **OpenAI Fast Mode** (`service_tier: fast`, ~2x token cost), **OpenAI WebSocket Mode (Beta)** (persistent connection with automatic REST fallback), **Speculative Open-Mic Overlap**, a faster static-screen and Turn-1 pipeline, adaptive screenshot resolution (`1024px` routine, `1280px` detail/annotations), and deterministic prompt caching.
- **Local voice ($0):** **Earlybird-29M** streaming recognition is bundled and works with no download. The optional **Parakeet** voice pack runs on the Apple Neural Engine (about 2.5x more accurate on casual speech, with automatic custom vocabulary boosting) and is kept loaded between commands. Built-in **Apple Speech** and optional cloud refine (**OpenAI** `gpt-4o-mini-transcribe` or **Groq** `whisper-large-v3-turbo`) are also available. Includes **Silero VAD** speech detection, opt-in **Smart Turn v3.2** (Beta, ~16 MB CoreML download), opt-in **Voice ID** (`wespeaker_v2`, Beta, macOS 15+, ~8 MB, stores only a ~1 KB local fingerprint and zero raw audio), and opt-in **Speaker Echo Cancellation** (`LocalVQE`, Beta, macOS 14.2+, ~19 MB, cancels loud laptop-speaker media via Core Audio Process Tap).
- **Local click model (Mac, optional, off by default):** [Swooplet-Omni-2B](https://huggingface.co/kareemgameel/Swooplet-Omni-2B) by [Kareem Gameel](https://github.com/kareem-g) finds what to click, entirely on your Mac.
- **Who it listens to:** While dormant, only direct address wakes Benson ("Benson, open ...", "Hey Benson"); a mention such as "the Benson team" does not. During the open-mic window a local check drops speech that reads as conversation with someone else. With Voice ID enrolled, open-mic commands, mid-task steering and spoken approvals must match your voice.
- **Spoken replies (optional, off by default):** The macOS system voice works with no download and speaks sentence by sentence as the reply streams. The standalone [Darian Voice](https://github.com/AustinAWay/Darian-Voice) binaries are an alternative for source builds (not bundled in git; place them in `Resources/Darian/` before running `./scripts/build_app.sh`).
- **Instant local commands and routines ($0):** Open and close apps or websites (reusing exact-host browser tabs), custom **`shortcuts.md`** voice routines, live voice scrolling, live dictation, YouTube seeking, window tiling, screen recording, and multi-step undo.
- **Native macOS UI and grounding:** One floating bar at the top of the screen for typing (`Option + Space`), voice and status. It names the action and a known app or site but never your words or screen text, is hidden from Benson's own screenshots, and can be dragged to the left, center or right. Also warm glass chimes, a voice-reactive open-mic indicator, an active watcher indicator, draining countdown bars on Undo and Confirm, live-streaming adaptive light/dark reply cards (safe inline Markdown, 1-click actions, recall/copy last reply from the menu bar, hover to pause, scroll long replies), stronger grounding (AX BFS + 2x Retina zoom), OCR-snapped semantic on-screen drawings, interactive step-by-step guides, optional **Launch at Login**, VoiceOver labels, and a keyless **Try Demo** preview.
- **Private and secure by default:**
  - Hardened **Local Privacy Shield** excludes password managers and custom blocked apps from ScreenCaptureKit, Accessibility, and OCR, and masks password fields, API keys, JWTs, PEM keys, SSNs, and credit cards locally before upload.
  - API keys are stored only in macOS Keychain.
  - Hardened OS-level **SafetyGate** blocks credential/system tampering, confirms destructive actions, pauses with a **Resume** button when you move your mouse, and includes instant hard-stop kill-switches (`"STOP"`, `Option + Esc`, or `Esc × 2`).
  - Listening pauses while the Mac is locked or the display is asleep.
- **Shared voice data:** Control words, wake and endpoint timings, localized stop/confirm/cancel words (Spanish, French, German, Italian, Portuguese, Dutch) and golden test vectors live in `Resources/Shared/*.json`, so the macOS and Windows apps load the same data.
- **Hardened MCP server (`Benson --mcp`):** Drive macOS safely from Claude Code, Cursor, or Codex with `benson_*` tools (legacy `jarvis_*` aliases still accepted), covered by macOS PR CI.

The Windows and Linux apps' equivalents are described in the [Windows README](windows/README.md) and the [Linux README](linux/README.md).

</details>

## Sponsors

Thanks to [OpenRouter](https://openrouter.ai) for API credits, [InstaBox](https://instabox.sh) (YC) for cloud machines to test Benson on every platform, and [Revyl](https://revyl.com) for cloud Macs with audio to test Benson's voice.

## No token

Benson has no token or coin, and won't have one. Any coin using Benson's name isn't ours, and we never claim fees from one. Anything that says otherwise, or claims to fund Benson, isn't us.

## License

- **Benson:** [MIT License](LICENSE)
- **FluidAudio:** Apache License 2.0 (`Resources/LICENSES/FLUIDAUDIO-LICENSE.txt`)
- **Earlybird-29M / Moonshine:** MIT License (`Resources/LICENSES/EARLYBIRD-LICENSE.txt`)
- **Darian Voice / CMU Dict:** MIT + BSD-2-Clause (`Resources/LICENSES/DARIAN-LICENSE.txt`)
- Optional runtime-downloaded models (**Parakeet Ultra** CC-BY-4.0, **Silero VAD**, **Smart Turn v3.2** BSD-2-Clause, **wespeaker_v2** CC BY 4.0, **LocalVQE** Apache License 2.0) are fetched on demand to local Application Support storage and are not bundled in this repository.
- The Windows app's third-party licenses (including sherpa-onnx and NAudio) are listed in the [Windows README](windows/README.md#license), and the Linux app's (including Avalonia, SkiaSharp and Tmds.DBus) in the [Linux README](linux/README.md#license).
