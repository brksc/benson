# Automatic updates

Benson can update itself on the Mac, Windows and Linux. It asks each person once, and does nothing until they say yes. Every update has to be signed with one key, which only you and the release workflow on GitHub have. These are the steps to set it up. You do them once.

## Set up the key

Run these on your Mac, in the repository folder.

1. Make the key. It is saved in your login keychain. The last command prints the public half: one line of 44 characters, ending in `=`.

   ```zsh
   swift package resolve
   .build/artifacts/sparkle/Sparkle/bin/generate_keys --account benson
   .build/artifacts/sparkle/Sparkle/bin/generate_keys --account benson -p
   ```

2. Open `Resources/update-public-key.txt`, add that line at the end, then commit and push it. It is not a secret.

3. Give GitHub the private half. (Git ignores files that end in `.key`.)

   ```zsh
   .build/artifacts/sparkle/Sparkle/bin/generate_keys --account benson -x update.key
   gh secret set BENSON_UPDATE_PRIVATE_KEY --repo kenveroworks/benson < update.key
   ```

4. Copy the one line in `update.key` into your password manager. Then delete the file: `rm update.key`.

That is all. Tag a release as you always do. If the public key or the secret is missing, or the two do not belong together, the release stops in its first minute and says so.

## Keep the key safe

- **If you lose it,** no installed copy accepts another update. Everyone has to download the next version by hand once.
- **If someone else gets it,** and they can also change a release on GitHub, they can install anything on every computer that runs Benson. Make a new key at once.
- **Anyone who can push a tag or change the workflows** in this repository can have an update signed. The signature stops a changed download or a swapped file, not someone who takes over the GitHub account. Protect it with a passkey, and give write access only to people you trust.
- **Changing the key** cuts off every copy already installed, for the same reason as losing it. There is no way around the signature, on purpose.

## What people see

- v0.5.12 and earlier only show a link. People install the next version by hand once.
- That version asks: "Keep Benson up to date automatically?" New people see it as a step in setup. People who already did setup see it once in a small window, when Benson is idle.
- Until they say yes, nothing is downloaded or installed, and new releases show the link as before. "No, just tell me" and closing the question are the same. Benson does not ask again.
- Settings has one switch, **Update automatically**. It shows their answer and can change it. Turning it off also throws away an update that was waiting.
- An update downloads in the background. It installs when Benson quits, or when Benson has been idle for ten minutes. It never installs while Benson is listening, working, recording or asking something, or while its Settings are open or the screen is locked.
- On Windows and Linux an update also waits while another app, such as an editor, has Benson's MCP server open. Replacing the files under it would break that server.
- On Linux with Wayland it installs only on quit, because a restart could make the desktop ask for screen access again.
- Copies in a read-only folder, or from a package manager, show the link.
- A copy you build yourself asks too. Say no if you want to keep it: a yes replaces it with the next release.

## How it works

The release workflow attaches two small signed files to every release, next to the archives:

- `appcast.xml` is for the Mac app. [Sparkle](https://sparkle-project.org) reads it.
- `benson-update.json` is for Windows and Linux. `windows/src/Benson.Core/Updates` reads it. It holds the version, and the size and SHA-256 of each archive.

A copy installs an update only if the file and the archive both check out against the public key built into it, and the version is newer than its own. A failed check is never skipped and has no fallback. The Windows and Linux updater checks everything a second time right before it swaps the files.

On Windows and Linux the new version is started once to see if it runs before anything is replaced. The old files are kept until the new version has run for about half a minute. If it does not get that far, the old version comes back and that release is not tried again. There is a working Benson in the folder at every moment, so a restart halfway through is put right at the next start. What happened is in `.update/log.txt` in the Benson folder. On the Mac, Sparkle puts the old app back if installing fails, but it does not watch whether the new one starts.

The requests go to GitHub with the user agent `Benson`. They carry no version, no system details and no identifier.

Pre-releases (tags with a dash, such as `v0.6.0-beta.1`) are never offered as updates.

## Try it without releasing

These build an old and a new copy with a throwaway key, serve the new one from your own computer, and watch the old one become the new one. They also offer tampered and broken updates, which must be refused.

```zsh
python3 scripts/update_rehearsal.py mac
python3 scripts/update_rehearsal.py dotnet
python3 scripts/update_rehearsal.py linux-app
```

The test copies hold only the updater and have their own bundle ID, so your installed Benson is not touched. The Windows and Linux checks run in CI as well.
