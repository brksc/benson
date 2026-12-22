#!/usr/bin/env python3
"""Watches an old copy of Benson turn into a new one, for real, with a throwaway key and a feed on this computer.

    python3 scripts/update_rehearsal.py dotnet      the Windows and Linux updater, on any system with .NET 9
    python3 scripts/update_rehearsal.py linux-app   the same swap with the real Linux app as the old and new version
    python3 scripts/update_rehearsal.py mac         the Mac updater (Sparkle), in a signed app bundle

It also offers updates that must be refused: tampered, signed with another key, unsigned, older, and ones that do not
start. Everything is built and run in build/update-rehearsal inside the repository. The test copies hold only the
updater (no microphone, hotkeys or windows), use their own bundle ID and data folder, and are closed at the end, so an
installed Benson is never touched.
"""
import base64, hashlib, http.server, json, os, pathlib, platform, shutil, signal, stat, subprocess, sys, tarfile, threading, time, zipfile

REPO = pathlib.Path(__file__).resolve().parent.parent
ROOT = REPO / "build" / "update-rehearsal"
WINDOWS = os.name == "nt"
MAC_TEST_ID = "com.kenveroworks.benson.updatetest"
if sys.platform == "darwin":
    # .NET 9.0.10 programs crash about once in 15 starts on macOS 26.5, whatever they do, unless its precompiled code is
    # off. Benson never runs on .NET on a Mac; only this rehearsal does.
    os.environ["DOTNET_ReadyToRun"] = "0"


class Feed:
    """A local web server for the feed and the archives, which keeps a list of what was asked for."""

    def __init__(self):
        self.files, self.requests = {}, []
        feed = self

        class Handler(http.server.BaseHTTPRequestHandler):
            def do_GET(self):
                feed.requests.append((self.path, self.headers.get("User-Agent")))
                body = feed.files.get(self.path)
                self.send_response(200 if body is not None else 404)
                self.send_header("Content-Length", str(len(body or b"")))
                self.end_headers()
                self.wfile.write(body or b"")

            def log_message(self, *_):
                pass

        self.server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        self.url = f"http://127.0.0.1:{self.server.server_port}"
        threading.Thread(target=self.server.serve_forever, daemon=True).start()


class Copy:
    """One installed test copy, and everything it wrote to its log."""

    def __init__(self, name, source, program):
        self.home = ROOT / "run" / name
        self.app = self.home / pathlib.Path(source).name
        self.data = self.home / "data"
        self.program = self.app / program
        self.data.mkdir(parents=True)
        # ditto keeps an app bundle's links and signature.
        if sys.platform == "darwin":
            run("/usr/bin/ditto", source, self.app)
        else:
            shutil.copytree(source, self.app, symlinks=True)
        self.processes = []

    def start(self, *arguments):
        environment = {k: v for k, v in os.environ.items() if not k.startswith("BENSON_")}
        if sys.platform != "darwin" or self.app.suffix != ".app":
            environment["HOME"] = str(self.home)
        self.processes.append(subprocess.Popen([str(self.program), *arguments], cwd=str(self.home), env=environment))

    def ask(self, name):
        (self.data / name).touch()

    def stop_asking(self, name):
        (self.data / name).unlink(missing_ok=True)

    @property
    def log(self):
        path = self.data / "log.txt"
        return path.read_text() if path.exists() else ""

    def wait_for(self, text, count=1, seconds=90):
        end = time.time() + seconds
        while time.time() < end:
            for process in self.processes:
                process.poll()
            if self.log.count(text) >= count:
                return
            time.sleep(0.1)
        raise AssertionError(f"{self.home.name}: no '{text}' within {seconds} s. Its log:\n{self.log}{self.helper_log}")

    @property
    def helper_log(self):
        path = self.app / ".update" / "log.txt"
        return path.read_text() if path.exists() else ""

    def running(self):
        """The IDs of this copy's processes that still run. Only ones that wrote to this copy's own log count."""
        ids = {int(line.split("[")[1].split("]")[0]) for line in self.log.splitlines() if "[" in line}
        return [pid for pid in ids if is_running(pid)]

    def wait_until_quiet(self, seconds=60):
        end = time.time() + seconds
        while self.running() and time.time() < end:
            for process in self.processes:
                process.poll()
            time.sleep(0.1)
        assert not self.running(), f"{self.home.name} is still running"

    def quit(self):
        if self.running():
            self.ask("quit")
            self.wait_until_quiet()

    def close(self):
        try:
            self.quit()
        except AssertionError:
            for pid in self.running():
                os.kill(pid, signal.SIGTERM)


def is_running(pid):
    if WINDOWS:
        return str(pid) in subprocess.run(["tasklist", "/FI", f"PID eq {pid}", "/NH"], capture_output=True, text=True).stdout
    try:
        os.kill(pid, 0)
        return True
    except ProcessLookupError:
        return False


def run(*command, **options):
    result = subprocess.run([str(c) for c in command], capture_output=True, text=True, **options)
    if result.returncode != 0:
        sys.exit(f"{' '.join(map(str, command))}\nfailed ({result.returncode}):\n{result.stdout[-4000:]}\n{result.stderr[-4000:]}")
    return result.stdout


def passed(text):
    print(f"  ok  {text}", flush=True)


def contents(folder):
    """Every file with its hash, without the updater's own folder."""
    return {str(p.relative_to(folder)): hashlib.sha256(p.read_bytes()).hexdigest()
            for p in sorted(pathlib.Path(folder).rglob("*")) if p.is_file() and ".update" not in p.parts}


def flipped(data, at):
    changed = bytearray(data)
    changed[at] ^= 1
    return bytes(changed)


# ---------------------------------------------------------------- Windows and Linux

def dotnet_platform():
    system = {"Darwin": "osx", "Linux": "linux", "Windows": "win"}[platform.system()]
    return f"{system}-{'arm64' if platform.machine().lower() in ('arm64', 'aarch64') else 'x64'}"


class DotnetLab:
    program = "Benson.exe" if WINDOWS else "Benson"

    def __init__(self, project):
        self.project, self.feed, self.keys = project, Feed(), ROOT / "keys"
        tool = REPO / "windows/src/Benson.UpdateRehearsal/Benson.UpdateRehearsal.csproj"
        run("dotnet", "build", tool, "-c", "Release", "-m:2", "-o", ROOT / "tool", "--nologo")
        self.tool = ["dotnet", ROOT / "tool" / "Benson.dll"]
        for name in ("key", "other-key"):
            run(*self.tool, "--new-key", self.keys / name)

    def publish(self, version, *extra):
        folder = ROOT / "published" / version / "Benson"
        print(f"  publishing {version} {' '.join(extra)}", flush=True)
        run("dotnet", "publish", self.project, "-c", "Release", "-r", dotnet_platform(), "--self-contained", "true", "-m:2",
            "-p:PublishSingleFile=true", "-p:EnableCompressionInSingleFile=true", f"-p:IncludeNativeLibrariesForSelfExtract={str(WINDOWS).lower()}",
            "-p:DebugType=none", "-p:DebugSymbols=false", f"-p:Version={version}",
            f"-p:BensonUpdatePublicKeyFile={self.keys / 'key' / 'public-key.txt'}",
            f"-p:BensonUpdateManifestUrl={self.feed.url}/benson-update.json", *extra, "-o", folder, "--nologo")
        return folder

    def archive(self, folder, version):
        """Packed the way release.yml packs them."""
        path = ROOT / f"Benson-v{version}-{dotnet_platform()}.{'zip' if WINDOWS else 'tar.gz'}"
        if WINDOWS:
            with zipfile.ZipFile(path, "w", zipfile.ZIP_DEFLATED, compresslevel=1) as out:
                for file in folder.rglob("*"):
                    out.write(file, file.relative_to(folder))
        else:
            with tarfile.open(path, "w:gz", compresslevel=1) as out:
                out.add(folder, f"Benson-v{version}-{dotnet_platform()}")
        return path

    def offer(self, archive, version, key="key", sent=None):
        data = archive.read_bytes()
        text = json.dumps({"format": 1, "product": "Benson", "version": version, "files": [{
            "platform": dotnet_platform(), "name": archive.name, "url": f"{self.feed.url}/{archive.name}",
            "size": len(data), "sha256": hashlib.sha256(data).hexdigest()}]})
        (ROOT / "manifest.json").write_text(text)
        run(*self.tool, "--sign", self.keys / key / "private-key.txt", ROOT / "manifest.json", ROOT / "signed.json")
        self.feed.files = {"/benson-update.json": (ROOT / "signed.json").read_bytes(), f"/{archive.name}": sent or data}


def rehearse_dotnet():
    lab = DotnetLab(REPO / "windows/src/Benson.UpdateRehearsal/Benson.UpdateRehearsal.csproj")
    old = lab.publish("1.0.0")
    good = lab.archive(lab.publish("1.0.1"), "1.0.1")
    crashes = lab.archive(lab.publish("1.0.2", "-p:RehearsalFault=crash"), "1.0.2")
    unusable = lab.archive(lab.publish("1.0.3", "-p:RehearsalFault=unusable"), "1.0.3")
    copies = []

    def copy(name):
        copies.append(Copy(name, old, lab.program))
        return copies[-1]

    try:
        print("Refused:")
        data = good.read_bytes()
        for name, offer in {
            "tampered-archive": lambda: lab.offer(good, "1.0.1", sent=flipped(data, len(data) // 2)),
            "other-key": lambda: lab.offer(good, "1.0.1", key="other-key"),
        }.items():
            c = copy(name)
            before = contents(c.app)
            offer()
            c.start()
            c.wait_for("status Refused")
            c.quit()
            time.sleep(1)
            assert contents(c.app) == before and "1.0.1" not in c.log, c.log
            passed(f"{name}: refused, and no file changed")

        print("An update while Benson runs:")
        c = copy("idle")
        (c.app / "my-notes.txt").write_text("not Benson's")
        c.ask("busy")
        lab.offer(good, "1.0.1")
        lab.feed.requests.clear()
        c.start()
        c.wait_for("status Ready 1.0.1")
        time.sleep(6)
        assert "] quit" not in c.log and "1.0.1 [" not in c.log, c.log
        passed("downloaded, and left alone for as long as Benson was busy")
        c.stop_asking("busy")
        c.wait_for("1.0.1 [")
        c.wait_for("now running 1.0.1")
        assert (c.app / "my-notes.txt").read_text() == "not Benson's"
        passed("1.0.0 became 1.0.1 once idle, and 1.0.1 is running")
        assert {agent for _, agent in lab.feed.requests} == {"Benson"} and not any("?" in path for path, _ in lab.feed.requests), lab.feed.requests
        passed(f"all {len(lab.feed.requests)} requests sent only the user agent \"Benson\"")
        c.quit()

        lab.offer(lab.archive(old, "1.0.0"), "1.0.0")
        (c.data / "last-check.txt").unlink(missing_ok=True)
        lab.feed.requests.clear()
        c.start()
        c.wait_for("1.0.1 [", count=1)
        time.sleep(4)
        c.quit()
        assert [path for path, _ in lab.feed.requests] == ["/benson-update.json"] and "Ready 1.0.0" not in c.log, c.log
        passed("an older version is not even downloaded")

        print("A new version that does not start:")
        lab.offer(crashes, "1.0.2")
        (c.data / "last-check.txt").unlink(missing_ok=True)
        starts = c.log.count("] started")
        c.start()
        # 1.0.1, then 1.0.2, then 1.0.1 again.
        c.wait_for("] started", count=starts + 3)
        assert c.log.splitlines()[-1].startswith("1.0.1 ["), c.log
        c.quit()
        assert run(c.program, "--update-self-check").strip() == "1.0.1"
        passed("1.0.2 crashed, so 1.0.1 was put back and started")
        (c.data / "last-check.txt").unlink(missing_ok=True)
        crashed = c.log.count("1.0.2 [")
        c.start()
        c.wait_for("status Manual")
        time.sleep(4)
        c.quit()
        assert c.log.count("1.0.2 [") == crashed, c.log
        passed("1.0.2 is not tried again")

        c = copy("unusable")
        before = contents(c.app)
        lab.offer(unusable, "1.0.3")
        c.start()
        c.wait_for("1.0.0 [")
        c.wait_for("] started", count=2)
        c.quit()
        assert contents(c.app) == before and "1.0.3 [" not in c.log, c.log
        passed("1.0.3 failed its self-check, so nothing was changed and 1.0.0 came back")

        print("An update on quit:")
        c = copy("quit")
        c.ask("busy")
        lab.offer(good, "1.0.1")
        c.start()
        c.wait_for("status Ready 1.0.1")
        c.quit()
        wait(lambda: "replaced by 1.0.1" in c.helper_log, c)
        time.sleep(2)
        assert "1.0.1 [" not in c.log and not c.running(), c.log
        assert run(c.program, "--update-self-check").strip() == "1.0.1"
        passed("installed after the quit, and stayed closed")
        c.start()
        c.wait_for("now running 1.0.1")
        c.quit()
        passed("1.0.1 started the next time")

        c = copy("in-use")
        c.start("--serve")
        c.wait_for("serving")
        c.start()
        c.wait_for("status Ready 1.0.1")
        time.sleep(8)
        c.ask("quit")
        c.wait_for("] quit")
        wait(lambda: "The update waits." in c.helper_log, c)
        assert "1.0.1 [" not in c.log and run(c.program, "--update-self-check").strip() == "1.0.0", c.log
        c.ask("served")
        c.wait_for("served 2 <ok />")
        c.wait_until_quiet()
        passed("waited while another app used Benson, which went on working")
        c.start()
        c.wait_for("now running 1.0.1")
        c.quit()
        passed("1.0.1 was installed once that app was done")

        c = copy("crash-after-quit")
        c.ask("busy")
        lab.offer(crashes, "1.0.2")
        c.start()
        c.wait_for("status Ready 1.0.2")
        c.quit()
        wait(lambda: "replaced by 1.0.2" in c.helper_log, c)
        for start in 1, 2:
            c.start()
            c.wait_for("1.0.2 [", count=start)
            c.wait_until_quiet()
        # Nobody watched those starts. The third one hands over to the helper and never runs 1.0.2 again.
        (c.data / "last-check.txt").unlink(missing_ok=True)
        c.start()
        c.wait_for("] started", count=4)
        assert c.log.splitlines()[-1].startswith("1.0.0 ["), c.log
        c.wait_for("status Manual")
        c.quit()
        assert run(c.program, "--update-self-check").strip() == "1.0.0"
        passed("1.0.2 crashed twice after a quit, so the third start put 1.0.0 back and started it")
        lab.offer(good, "1.0.1")

        c = copy("no-answer")
        c.ask("no")
        lab.feed.requests.clear()
        c.start()
        c.wait_for("asked")
        time.sleep(6)
        c.quit()
        c.start()
        c.wait_for("] started", count=2)
        time.sleep(4)
        c.quit()
        assert c.log.count("asked") == 1 and not lab.feed.requests, c.log
        passed("without a yes it asks once, and never contacts the update feed")

        c = copy("switched-off")
        c.ask("busy")
        c.start()
        c.wait_for("status Ready 1.0.1")
        c.ask("no")
        c.wait_for("status Idle")
        c.quit()
        time.sleep(3)
        assert run(c.program, "--update-self-check").strip() == "1.0.0"
        passed("turning the switch off throws a waiting update away")

        if not WINDOWS:
            c = copy("read-only")
            c.app.chmod(0o555)
            c.start()
            c.wait_for("cannot update itself here (its folder is read-only)")
            c.quit()
            c.app.chmod(0o755)
            passed("a read-only folder is left alone")
    finally:
        for c in copies:
            c.close()


def wait(condition, c, seconds=60):
    end = time.time() + seconds
    while not condition():
        assert time.time() < end, c.log + c.helper_log
        time.sleep(0.1)


def rehearse_linux_app():
    """The real Linux app's own program, from its command line: check, unpack, try out, swap."""
    lab = DotnetLab(REPO / "linux/src/Benson.Linux/Benson.Linux.csproj")
    old = lab.publish("1.0.0")
    new = lab.archive(lab.publish("1.0.1"), "1.0.1")
    for name, sent in {"real": None, "real-tampered": flipped(new.read_bytes(), 1000)}.items():
        c = Copy(name, old, lab.program)
        before = contents(c.app)
        lab.offer(new, "1.0.1", sent=sent)
        work = c.app / ".update"
        (work / "helper").mkdir(parents=True)
        shutil.copy2(c.program, work / "helper" / lab.program)
        (work / "archive").write_bytes(lab.feed.files[f"/{new.name}"])
        (work / "manifest.json").write_bytes(lab.feed.files["/benson-update.json"])
        gone = subprocess.Popen([sys.executable, "-c", ""])
        gone.wait()
        helper = subprocess.run([str(work / "helper" / lab.program), "--apply-update", str(c.app), str(gone.pid)], capture_output=True, text=True)
        assert helper.returncode == 0, helper.stderr + c.helper_log
        version = run(c.program, "--version").strip()
        if sent is None:
            assert version == "Benson 1.0.1 for Linux", version + c.helper_log
            passed(f"the real app: {c.helper_log.strip().splitlines()[-1]}")
        else:
            assert version == "Benson 1.0.0 for Linux" and contents(c.app) == before, version + c.helper_log
            passed(f"the real app, tampered: {c.helper_log.strip().splitlines()[-1]}")


# ---------------------------------------------------------------- Mac

class MacLab:
    program = "Contents/MacOS/Benson"

    def __init__(self):
        self.feed = Feed()
        self.secret = base64.b64encode(os.urandom(32)).decode()
        self.other = base64.b64encode(os.urandom(32)).decode()
        (ROOT / "public-key.txt").write_text(self.feeds("public-key", self.secret))

    def feeds(self, command, secret, *arguments):
        return run("swift", REPO / "scripts/update_feeds.swift", command, *arguments, cwd=REPO, env={**os.environ, "BENSON_UPDATE_PRIVATE_KEY": secret})

    def build(self, version):
        print(f"  building {version}", flush=True)
        log = run("/bin/zsh", REPO / "scripts/build_app.sh", version, cwd=REPO, env={
            **os.environ, "BENSON_UPDATE_REHEARSAL_DIR": str(ROOT), "BENSON_UPDATE_REHEARSAL_FEED": f"{self.feed.url}/appcast.xml",
            "BENSON_SKIP_LLAMA_SERVER": "1", "BENSON_SIGN_IDENTITY": os.environ.get("BENSON_SIGN_IDENTITY", "-")})
        (ROOT / f"build-{version}.log").write_text(log)
        folder = ROOT / "published" / version
        folder.mkdir(parents=True)
        (ROOT / "build" / "Benson.app").rename(folder / "Benson.app")
        archives = ROOT / "archives" / version
        archives.mkdir(parents=True)
        run("/usr/bin/ditto", "-c", "-k", "--sequesterRsrc", "--keepParent", folder / "Benson.app", archives / f"Benson-v{version}-macos-arm64.zip")
        # The other archives of a release, so that the feeds are made exactly as release.yml makes them.
        for other in ("win-x64.zip", "win-arm64.zip", "linux-x64.tar.gz", "linux-arm64.tar.gz"):
            (archives / f"Benson-v{version}-{other}").write_bytes(b"placeholder")
        return folder / "Benson.app"

    def offer(self, version, secret=None, archive=None, edit=None):
        """Feeds made with the release's own script. `archive` replaces the file, `edit` changes the finished feed."""
        secret = secret or self.secret
        key = ROOT / "feed-key.txt"
        key.write_text(self.feeds("public-key", secret))
        folder = ROOT / "archives" / version
        self.feeds("make", secret, "--version", version, "--archives", folder, "--download-url", self.feed.url, "--out", ROOT / "feeds",
                   "--sign-update", REPO / ".build/artifacts/sparkle/Sparkle/bin/sign_update", "--public-key-file", key, "--bundle-id", MAC_TEST_ID,
                   # The script itself refuses to sign for an app that has another key. Here the app has to notice.
                   *(["--dry-run"] if secret != self.secret else []))
        name = f"Benson-v{version}-macos-arm64.zip"
        feed = (ROOT / "feeds" / "appcast.xml").read_bytes()
        self.feed.files = {"/appcast.xml": edit(feed) if edit else feed, f"/{name}": archive or (folder / name).read_bytes()}

    def sign_feed(self, text):
        """Signs an edited feed again with the right key: what only the owner of the key could do."""
        path = ROOT / "feeds" / "edited.xml"
        path.write_bytes(text)
        run(REPO / ".build/artifacts/sparkle/Sparkle/bin/sign_update", "--ed-key-file", "-", "--disable-signing-warning", path, input=self.secret + "\n")
        return path.read_bytes()

    def forget(self):
        """Removes what Sparkle and macOS keep about the test bundle ID outside the repository."""
        library = pathlib.Path.home() / "Library"
        subprocess.run(["/usr/bin/defaults", "delete", MAC_TEST_ID], capture_output=True)
        (library / "Preferences" / f"{MAC_TEST_ID}.plist").unlink(missing_ok=True)
        for path in ("Caches", "HTTPStorages", "Saved Application State", "Application Support"):
            for name in (MAC_TEST_ID, MAC_TEST_ID + ".savedState"):
                shutil.rmtree(library / path / name, ignore_errors=True)


def rehearse_mac():
    lab = MacLab()
    old = lab.build("1.0.0")
    lab.build("1.0.1")
    lab.build("1.0.2")
    good = (ROOT / "archives/1.0.1/Benson-v1.0.1-macos-arm64.zip").read_bytes()
    copies = []

    def copy(name):
        lab.forget()
        copies.append(Copy(name, old, lab.program))
        return copies[-1]

    def version_of(c):
        return run("/usr/bin/plutil", "-extract", "CFBundleShortVersionString", "raw", c.app / "Contents/Info.plist").strip()

    def unsigned(feed):
        return feed[:feed.index(b"<!-- sparkle-signatures")]

    try:
        print("Refused:")
        for name, offer in {
            "tampered-archive": lambda: lab.offer("1.0.1", archive=flipped(good, len(good) // 2)),
            "other-key": lambda: lab.offer("1.0.1", secret=lab.other),
            "unsigned-feed": lambda: lab.offer("1.0.1", edit=unsigned),
            "edited-feed": lambda: lab.offer("1.0.1", edit=lambda f: f.replace(b"<title>Benson 1.0.1", b"<title>Benson 9.0.1")),
        }.items():
            c = copy(name)
            before = contents(c.app)
            offer()
            c.start()
            c.wait_for("status refused")
            c.quit()
            time.sleep(2)
            assert contents(c.app) == before and not c.running(), c.log
            passed(f"{name}: refused, and no file changed")

        print("An update while Benson runs:")
        c = copy("idle")
        c.ask("busy")
        lab.offer("1.0.1")
        lab.feed.requests.clear()
        c.start()
        c.wait_for('status ready(version: "1.0.1")')
        time.sleep(6)
        assert "] quit" not in c.log and version_of(c) == "1.0.0", c.log
        passed("downloaded, and left alone for as long as Benson was busy")
        c.stop_asking("busy")
        c.wait_for("1.0.1 [")
        assert version_of(c) == "1.0.1"
        run("/usr/bin/codesign", "--verify", "--strict", "--deep", c.app)
        passed("1.0.0 became 1.0.1 once idle, 1.0.1 is running, and its signature is intact")
        assert {agent for _, agent in lab.feed.requests} == {"Benson"} and not any("?" in path for path, _ in lab.feed.requests), lab.feed.requests
        passed(f"all {len(lab.feed.requests)} requests sent only the user agent \"Benson\"")
        c.quit()

        print("A downgrade, signed with the right key:")
        # The feed says 1.0.2, but the archive in it is the genuine, validly signed 1.0.0.
        older = ROOT / "archives" / "older"
        older.mkdir()
        genuine = ROOT / "older.zip"
        run("/usr/bin/ditto", "-c", "-k", "--sequesterRsrc", "--keepParent", old, genuine)
        signed = run(REPO / ".build/artifacts/sparkle/Sparkle/bin/sign_update", "--ed-key-file", "-", genuine, input=lab.secret + "\n").strip()

        def points_to_older(feed):
            start = feed.index(b"<enclosure")
            end = feed.index(b"/>", start) + 2
            enclosure = f'<enclosure url="{lab.feed.url}/older.zip" type="application/octet-stream" {signed}/>'.encode()
            return lab.sign_feed(unsigned(feed[:start] + enclosure + feed[end:]))

        run("/usr/bin/defaults", "delete", MAC_TEST_ID)
        lab.offer("1.0.2", edit=points_to_older)
        lab.feed.files["/older.zip"] = genuine.read_bytes()
        c.start()
        c.wait_for("status refused")
        c.quit()
        time.sleep(2)
        assert version_of(c) == "1.0.1", c.log
        passed("refused, and 1.0.1 stayed")

        print("An update on quit:")
        c = copy("quit")
        c.ask("busy")
        lab.offer("1.0.1")
        c.start()
        c.wait_for('status ready(version: "1.0.1")')
        c.quit()
        wait(lambda: version_of(c) == "1.0.1", c)
        time.sleep(3)
        assert "1.0.1 [" not in c.log and not c.running(), c.log
        passed("installed after the quit, and stayed closed")

        print("The switch:")
        c = copy("no-answer")
        c.ask("no")
        lab.feed.requests.clear()
        c.start()
        c.wait_for("] started")
        time.sleep(6)
        c.quit()
        c.start()
        c.wait_for("] started", count=2)
        time.sleep(6)
        c.quit()
        assert not lab.feed.requests and "updater:" not in c.log and version_of(c) == "1.0.0", (c.log, lab.feed.requests)
        passed("without a yes, Sparkle asks nothing, checks nothing and downloads nothing, on the first and the second start")

        c = copy("switched-off")
        c.ask("busy")
        c.start()
        c.wait_for('status ready(version: "1.0.1")')
        c.ask("no")
        c.wait_for("discarded")
        time.sleep(3)
        c.quit()
        time.sleep(5)
        assert version_of(c) == "1.0.0" and not c.running(), c.log
        passed("turning it off throws a waiting update away, and quitting installs nothing")
        c.start()
        c.wait_for("] started", count=2)
        c.stop_asking("no")
        c.wait_for('status ready(version: "1.0.1")', count=2)
        c.quit()
        wait(lambda: version_of(c) == "1.0.1", c)
        passed("turning it on again brings the update back")
    finally:
        for c in copies:
            c.close()
        lab.forget()


def main():
    modes = {"dotnet": rehearse_dotnet, "linux-app": rehearse_linux_app, "mac": rehearse_mac}
    if len(sys.argv) != 2 or sys.argv[1] not in modes:
        sys.exit(__doc__)
    if ROOT.exists():
        shutil.rmtree(ROOT, onerror=lambda f, p, _: (os.chmod(p, stat.S_IRWXU), f(p)))
    ROOT.mkdir(parents=True)
    modes[sys.argv[1]]()
    print("All of it worked.")


if __name__ == "__main__":
    main()
