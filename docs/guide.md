# Benson guide

The details behind the [README](../README.md).

- [Install](#install)
- [The API key and what it costs](#the-api-key-and-what-it-costs)
- [Talking to Benson](#talking-to-benson)
- [How to stop it](#how-to-stop-it)
- [Privacy](#privacy)
- [Updates](#updates)
- [Troubleshooting](#troubleshooting)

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

The Windows app is a native .NET port in [`windows/`](../windows/). Its [README](../windows/README.md) covers its features and shortcuts in detail.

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

On X11 there is nothing to grant. On Wayland your desktop asks once to share the screen and allow remote interaction; allow it and let it remember the choice. API keys go into your desktop keyring (GNOME Keyring or KWallet). Optional extras: `tesseract-ocr` for finding text on screen and masking secrets shown as text, `speech-dispatcher` for spoken replies, `ffmpeg` for screen recording. The Linux app lives in [`linux/`](../linux/); its [README](../linux/README.md) covers supported desktops, shortcuts and limitations in detail, and `benson --self-test` shows what works on your machine.

## The API key and what it costs

Benson uses your own key, so you pay the model provider directly for what you use and nothing to Benson.

- Get an Anthropic key at [console.anthropic.com/settings/keys](https://console.anthropic.com/settings/keys). Claude Haiku 5.5 is the recommended model.
- Rough cost: about a tenth of a cent per step on Haiku 5.5, so most tasks cost less than a cent. That is an estimate from Anthropic's published prices; Benson shows the real running cost.
- Opening apps and sites, scrolling, tab and window commands, dictation and your own shortcuts run on your computer and cost nothing.
- **OpenAI** (`GPT-6 Luna`) and **OpenRouter** also work. For OpenRouter, save your [OpenRouter API key](https://openrouter.ai/settings/keys) and search the live model picker, which lists models with image input and tool calling and shows their prices (it defaults to `anthropic/claude-haiku-5.5`). Local and custom models are experimental.

## Talking to Benson

Say the wake word once, then keep talking naturally. You can choose "Benson" or "Hey Benson" in Settings.

Prefer typing? Press **Option + Space** on a Mac, **Alt + Space** on Windows or **Ctrl + Shift + Space** on Linux for a silent command bar at the top of the screen.

After each command Benson keeps listening for follow-ups for about a minute, so you do not have to repeat the wake word. The microphone on the bar shows when that is on. Click it to end it early.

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

## Privacy

Your speech is recognized on your computer and never leaves it; screenshots go only to the model provider whose key you entered, only when a task needs them, with passwords, keys and card numbers masked first.

API keys are stored only in the macOS Keychain, Windows Credential Manager or the Linux desktop keyring (Secret Service: GNOME Keyring or KWallet). Password managers and any apps you block are never captured.

## Updates

Benson asks once whether it may keep itself up to date. If you say yes, it looks for a new release on GitHub once a day, downloads it in the background and installs it when you quit, or when Benson has been idle for ten minutes. It installs only what carries Benson's signature. Change your answer with **Update automatically** in Settings.

If you say no, Benson only tells you when a new version is out. Download the new archive and replace the app (on Linux, run `./install.sh` from the new folder). v0.5.12 and earlier always work that way.

On a Mac, releases from v0.5.12 on are signed with Benson's Apple Developer ID every time, so macOS keeps Benson's permissions across updates. Updating from v0.5.11 or earlier asks you to grant them once more, because the app's signature changed. If Benson stops responding to commands after an update, open its Settings: it explains what happened and has a **Reset Benson's Entry** button that clears the stale entry so you can grant it again.

## Troubleshooting

- **Nothing happens when I talk.** Check that listening is on. Then hover the Benson menu-bar or tray icon: its tooltip says what is wrong (microphone in use, key rejected, offline).
- **The command bar shortcut does nothing.** Another app may own it (ChatGPT also uses Option + Space on a Mac). Pick a different one in Settings.
- **It wakes when people only mention its name.** Switch the wake phrase to "Hey Benson" in Settings.
- **Linux: clicks or the screen do not work.** Run `benson --self-test` in a terminal: it checks capture, input, the accessibility bus and the keyring in your session and says what is missing.
- **Reporting a problem.** **Copy Diagnostics** in Settings (under Advanced on a Mac) puts a summary on the clipboard. It contains no keys, and what you said is reduced to word counts. Then [open an issue](https://github.com/kenveroworks/benson/issues).
