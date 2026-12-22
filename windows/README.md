<p align="center">
  <img src="docs/icon.png" width="96" height="96" alt="Benson app icon" />
</p>

<h1 align="center">Benson for Windows</h1>

<p align="center">
  <strong>The fastest open-source Skydive alternative for Windows.</strong><br/>
  Native C# / .NET 9, 100% local voice, streaming actions that start before you finish speaking, BYOK.
</p>

<p align="center">
  <img src="docs/hud-states.png" width="560" alt="Benson Listening, Thinking, and Working status pills" />
</p>

> The Windows app. It lives in the `windows/` folder of [kenveroworks/benson](https://github.com/kenveroworks/benson), next to the Mac app, and ships in the same releases. Bug reports and PRs are welcome there.

## Features

- **Fast & low cost (BYOK) with 3 main providers:**
  - **Anthropic (Recommended):** Tuned for **Anthropic Claude Haiku 5.5** with prompt caching, adaptive reasoning effort, optional high-resolution screenshots (up to `2576px`), and opt-in Anthropic web search.
  - **OpenAI:** Supports the OpenAI Responses API (`gpt-6-luna`) plus optional OpenAI Terra routing for vision turns.
  - **OpenRouter:** First-class 3rd provider in Settings and Onboarding with a live, searchable catalog picker of vision + tool-calling models (defaulting to `anthropic/claude-haiku-5.5`), automatic routing of `anthropic/*` models through OpenRouter's native Anthropic Messages API, and secure key storage in Windows Credential Manager.
  - **Custom / Local (Advanced):** OpenAI-compatible endpoints (**Ollama**, **LM Studio**, **Vercel DeepSeek 1k/s**, and custom URLs) live under Advanced, with live API key validation on save and during onboarding.
- **Hands-free local voice ($0) & microphone intelligence:**
  - **Earlybird-29M** bundled directly (`resources/Earlybird/`, ~17 MB, MIT) with a native C# SIMD Group-128 Q4/Q8 streaming decoder (zero Python required).
  - **Optional Parakeet TDT & Silero VAD** powered by **sherpa-onnx** (downloaded in the background after non-blocking onboarding or via Settings to `%LOCALAPPDATA%\Benson\Models`). Includes **English (v2)** (`~460 MB`) and **Multilingual (v3)** (`~640 MB`, 25 languages).
  - **Microphone & lock-screen resilience:** Pick any input device in Settings, prefer the built-in mic over Bluetooth headsets, hold open-mic handoff during speaker media playback, pause automatically on Windows lock/sleep and resume on unlock/wake, and retry immediately if WASAPI capture drops.
  - **Windows Speech** fallback when Earlybird assets are absent, plus opt-in **OpenAI** (`gpt-4o-mini-transcribe`) and **Groq** (`whisper-large-v3-turbo`) cloud refine with privacy-safe context prompts.
  - **Local voice replies:** Bundled native `darian-{pico,nano,clear}.exe` helpers (via `scripts/build_darian.ps1`) with automatic fallback to Windows OneCore / SAPI TTS.
  - **Headless voice regression harness:** Run `Benson.exe --voice-regression` against the bundled `resources/Shared/` lexicon and corpus.
- **Accurate reading, clicking, and chat-safe typing:**
  - **Window text reader:** Reads visible text via UI Automation (`TextPattern`, `ValuePattern`, reading-order tree walk) with Browser CDP fallback and full Privacy Shield filtering.
  - **Richer UI Automation & OCR:** Tracks element focus/enabled/selected/expanded state, refreshes live element bounds before clicking, extracts Windows OCR text targets in logical screen coordinates, and runs tight-ROI checks for small toggles.
  - **Chat-safe newlines:** Remaps `\n` to `Shift+Enter` in Slack, Discord, WhatsApp, Telegram, Microsoft Teams, ChatGPT, and browser chat/messaging tabs while preserving raw `Enter` in Mail and Notepad.
- **Instant local commands ($0):** Open and close apps or websites (reusing exact-host browser tabs via CDP / UI Automation), live voice scrolling, live dictation, push-to-talk smart dictation, YouTube seeking, in-page find, window tiling (left/right/maximize with DWM border compensation), dark mode toggle, media/volume/brightness keys, zero-token local screen watchers, local reminders/scheduler, screen recording (`.mp4` via `ffmpeg` if available, `.avi` MJPEG fallback), personal memory (`memory.md`), and multi-step undo.
- **Native Windows UI & controls:**
  - Floating non-activating status pill with animated orb, **Pause / Resume** controls when you move the mouse during a task, concise dismissible error pill, draining open-mic countdown bar, Guide Mode controls, 4s Undo chip, Background CDP Mini-PiP preview, confirmation popover, and temporary click-dodge.
  - Per-monitor click-through transparent HUD overlay with hand-drawn, OCR-snapped annotations, interactive step-by-step Guide Mode, Pre-Flight amber spotlight, custom lockstep cursor, and adaptive light/dark streaming reply cards.
  - Pure-black Dynamic Island Command Bar (`Alt + Space`, always hidden from screen shares via `WDA_EXCLUDEFROMCAPTURE`) with rotating example placeholders, mid-task steering mode, and 30-entry `↑`/`↓` history.
  - System tray icon + docked dark Settings popover with provider readiness diagnostics, one-click **Copy Diagnostics**, **Developer** controls toggle, **Launch at Login**, daily update check, and keyless offline **Try Demo** preview.
- **Private & secure by default:**
  - **Local Privacy Shield** hides Benson overlays (`WDA_EXCLUDEFROMCAPTURE`) and masks password managers (`1Password`, `Bitwarden`, `KeePass`, `KeePassXC`, `Dashlane`, `LastPass`, `Proton Pass`, `Signal`, `Windows Security`) and custom blocked apps, plus password fields and OCR-detected API keys, JWTs, PEM keys, SSNs, and Luhn credit cards locally before upload.
  - API keys are stored only in **Windows Credential Manager** (`CRED_TYPE_GENERIC` under `com.kenveroworks.benson.byok/*`).
  - OS-layer **SafetyGate** hard-blocks credential/DPAPI/SAM/SSH/AWS/self-tampering commands and UAC dialogs, confirms destructive actions (voice or button, 15s timeout, session allowlist), and includes instant controls (move mouse to pause, `"STOP"`, `Alt + Esc`, or `Esc × 2` when active).
- **OS-layer controls & roadmap:** Move your mouse to pause with a **Resume** button, say **"sleep"** to end the open-mic window early, or stop immediately via **"stop"**, `Alt + Esc`, or `Esc × 2`. Dedicated local GUI models and real-time modes are on the roadmap.
- **Built-in MCP server (`Benson.exe --mcp`):** Drive Windows safely over JSON-RPC 2.0 stdio (`2024-11-05`, `benson-windows`) from Claude Code, Cursor, or Codex using `benson_*` tools (legacy `jarvis_*` aliases remain accepted).
- **One-shot runs (`Benson.exe --run "<task>" [--max-turns N] [--json]`):** Carry out one instruction with the normal agent loop and no UI, with the key and model from `BENSON_API_KEY`, `BENSON_PROVIDER` and `BENSON_MODEL`. Confirmations are declined, and a JSON summary (status, turns, actions, time, cost) is printed. Shared with the Linux app; see the [Linux README](../linux/README.md#one-shot-runs---run) for the details.

## Keyboard Shortcuts (Windows)

| Action | Default | Configurable in Settings |
|---|---|---|
| Command Bar (type / steer) | `Alt + Space` | `Alt + Space`, `Ctrl + Shift + Space`, `Ctrl + Space`, `Alt + J` |
| Emergency Stop / Abort | `Alt + Esc` or `Esc × 2` | `Alt + Esc`, `Ctrl + Esc`, `Esc × 2 only` |
| Push-to-Talk | `Off` | `Right Ctrl + Alt`, `Right Alt`, `F13 / Copilot Key` |

## Build & Run (Windows 10/11)

Requires [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0) on Windows 10 (19041+) or Windows 11 to build from source. Prebuilt self-contained `win-x64` and `win-arm64` release zips (with `SHA256SUMS.txt`) are also attached on [GitHub Releases](https://github.com/kenveroworks/benson/releases/latest).

Run these from the `windows/` folder:

```powershell
# Run core unit tests (also runs on macOS/Linux)
dotnet test src/Benson.Tests/Benson.Tests.csproj

# Optional: run headless voice regression harness
dotnet run --project src/Benson.Windows/Benson.Windows.csproj -- --voice-regression

# Optional: compile native Darian TTS helpers at a pinned 40-char commit SHA (requires C++17 toolchain or CMake)
./scripts/build_darian.ps1 -CommitSha <40-char-commit-sha>

# Build single-file self-contained Benson.exe (win-x64 or win-arm64)
./scripts/build.ps1 -Runtime win-x64

# Run
.\dist\Benson-win-x64\Benson.exe
```

## Architecture

- `src/Benson.Core` (`net9.0`): Cross-platform core shared with the Linux app in [`../linux`](../linux/): Earlybird-29M SIMD streaming decoder, Wake/STT controller, shared voice lexicon & regression harness, Privacy Shield, SafetyGate, Anthropic/OpenAI/OpenRouter/Custom/Jev/Gemini Decision clients, API key validator, SSE streaming action scanner, SSRF-hardened web search, 30-turn orchestrator, Tier-0 local commands, local scheduler, ActionJournal, memory store, watcher, Guide Mode, and MCP server.
- `src/Benson.Windows` (`net9.0-windows10.0.19041.0`): Native Windows backend & programmatic WPF UI: Win32 P/Invoke, Credential Manager, UI Automation, UIA + CDP window text reader, `SendInput` + `WH_KEYBOARD_LL`/`WH_MOUSE_LL` hooks, dynamic-FPS screen capture + `Windows.Media.Ocr` + WASAPI loopback audio ear, screen recorder, PowerShell/CDP/UIA browser tools, WASAPI capture & input device management, `sherpa-onnx` Parakeet + Silero VAD, Darian/OneCore/SAPI TTS, and all floating overlays.
- `src/Benson.Tests` (`net9.0`): NUnit test suite covering security, privacy redaction, LLM clients, OpenRouter catalog, API key validation, streaming scanners, Earlybird-29M real-weight smoke test, STT accuracy helpers, voice regression & golden vectors, wake word & voice parsers, vision math, browser helpers, orchestrator logic, and MCP protocol.

## License

- **Benson:** [MIT License](LICENSE)
- **Earlybird-29M / Moonshine:** MIT License (`resources/LICENSES/EARLYBIRD-LICENSE.txt`)
- **Darian Voice / CMU Dict:** MIT + BSD-2-Clause (`resources/LICENSES/DARIAN-LICENSE.txt`)
- **sherpa-onnx:** Apache License 2.0 (`resources/LICENSES/SHERPA-ONNX-LICENSE.txt`)
- **NAudio:** MIT License (`resources/LICENSES/NAUDIO-LICENSE.txt`)
- **Bouncy Castle** (update signatures): MIT License (`resources/LICENSES/BOUNCYCASTLE-LICENSE.txt`)
