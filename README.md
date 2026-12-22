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
  &nbsp;·&nbsp; <a href="#what-it-can-do">What it can do</a>
  &nbsp;·&nbsp; <a href="#install">Install</a>
  &nbsp;·&nbsp; <a href="docs/building.md">Build from source</a>
</p>

<p align="center">
  <a href="https://github.com/kenveroworks/benson/releases"><img src="https://img.shields.io/endpoint?url=https%3A%2F%2Fraw.githubusercontent.com%2Fkenveroworks%2Fbenson%2Fbadges%2Fdownloads.json" alt="App downloads" /></a>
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
  <img src="docs/hud-states.png" width="560" alt="Benson's bar: Listening, Thinking, Opening Mail, Waiting for you" />
</p>

https://github.com/user-attachments/assets/a097c641-787c-4eeb-92fe-eb5b4cdb278a

<sub>The video shows an earlier version. The bar in the picture is from the next release.</sub>

> "Been using this on my mac and it works great!! By far the best open source skydive I have used!"
>
> [@ribeck18](https://github.com/kenveroworks/benson/issues/1) on GitHub

## What it can do

- **Starts before you finish:** say "open Calendar and..." and it can open while you're still talking
- **Works in your apps:** clicks, types and scrolls in your browser, email, documents and settings
- **Answers about your screen:** point at something and ask "what is this?"
- **Shows you how:** draws on your screen and guides you step by step
- **Tells you when it's done:** ask it to let you know when something on screen finishes
- **Runs your shortcuts:** say "when I say good morning, open Mail then open Calendar" once, then just say "good morning" (Mac)
- **Does the basics for free:** opening apps, scrolling, dictation and undo use no AI credits
- **Asks first:** you confirm before it deletes files, pays or sends a message it wrote
- **Uses the AI you choose:** Claude, GPT or a model from OpenRouter, with your own key
- **Works with coding agents:** Claude Code, Cursor and Codex can use it to control your computer (MCP)

## Five things to try

1. **"Benson, open YouTube and search for lo-fi beats"**
2. **"What is this?"** while pointing at something
3. **"Reply to the last email and say thanks"**
4. **"Tell me when this build finishes"**
5. **"When I say good morning, open Mail then open Calendar"** (Mac)

Say "Benson" once, then keep talking: it listens for about a minute after each command.

Prefer typing? Press **Option + Space** (Mac), **Alt + Space** (Windows) or **Ctrl + Shift + Space** (Linux).

## How it differs from OpenAI's Skydive

| | Benson | Skydive |
|---|---|---|
| **Cost** | Your own API key. Most tasks cost under a cent | ChatGPT Pro or Business Premium, with a weekly limit |
| **Runs on** | macOS 14+, Windows 10 and 11, Linux | macOS 26 |
| **Where** | Anywhere your API key works | Not on Pro in the EU, the UK or Switzerland |
| **Your voice** | Recognized on your computer | Sent to the cloud |
| **Your screen** | Screenshots, only when needed | Live video stream |
| **Best at** | Everyday tasks: browsing, email, documents | Fast, visual work: games, 3D tools |

## Privacy in one line

Speech is recognized on your computer, and screenshots go only to the AI providers whose keys you add, with passwords, keys and card numbers masked first.

## How to stop it

- **Stop:** press **Esc twice** or say **"stop"**
- **Pause:** move your mouse
- **Undo:** say **"undo that"**
- **End the conversation:** say **"sleep"**

On Linux with Wayland, use the Stop button or `benson --stop`.

## Install

[Download the latest release](https://github.com/kenveroworks/benson/releases/latest), then:

| | Needs | Do this |
|---|---|---|
| **Mac** | Apple Silicon, macOS 14+ | Unzip, drag Benson into Applications and open it |
| **Windows** | Windows 10 (2004+) or 11 | Unzip and run `Benson.exe`. If SmartScreen appears, click **More info**, then **Run anyway** |
| **Linux** | Ubuntu 22.04+, Debian 12, Fedora 40+ or similar | Unpack and run `./install.sh`. X11 works fully, Wayland is experimental |

Benson walks you through the rest. You need an API key from [Anthropic](https://console.anthropic.com/settings/keys) (recommended), [OpenRouter](https://openrouter.ai/settings/keys) or OpenAI.

Benson asks once whether it may keep itself up to date. If you say yes, new versions install when you quit or when Benson is idle. Every update has to be signed by us.

## Learn more

- [Guide](docs/guide.md): setup, costs, shortcuts, updates and troubleshooting
- [How it works](docs/how-it-works.md): models, voice, privacy and the MCP server
- [Build from source](docs/building.md), and the [Windows](windows/README.md) and [Linux](linux/README.md) apps
- Optional local click model: [Swooplet-Omni-2B](https://huggingface.co/kareemgameel/Swooplet-Omni-2B) by [Kareem Gameel](https://github.com/kareem-g)

[Bug reports](https://github.com/kenveroworks/benson/issues) and pull requests are welcome.

## Sponsors

Thanks to [OpenRouter](https://openrouter.ai) for API credits, [InstaBox](https://instabox.sh) (YC) for cloud machines to test Benson on every platform, and [Revyl](https://revyl.com) for cloud Macs with audio to test Benson's voice.

## No token

Benson has no token or coin, and won't have one. Any coin using Benson's name isn't ours, and we never claim fees from one. Anything that says otherwise, or claims to fund Benson, isn't us.

## License

[MIT](LICENSE). Licenses of the models and libraries Benson uses are [listed here](docs/how-it-works.md#licenses).
