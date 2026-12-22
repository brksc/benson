using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.State;
using Benson.Core.Updates;
using NUnit.Framework;
using Org.BouncyCastle.Math.EC.Rfc8032;

namespace Benson.Tests;

/// <summary>A throwaway key, a folder with an installed Benson, and releases signed for it.</summary>
internal sealed class UpdateLab : IDisposable
{
    public const string Platform = "linux-x64";
    public const string BaseUrl = "https://example.test/";
    public static readonly bool Windows = OperatingSystem.IsWindows();
    /// <summary>The program file, named as on the system the tests run on.</summary>
    public static readonly string Program = InstallLocation.ExecutableName(Windows);
    private readonly byte[] _seed = RandomNumberGenerator.GetBytes(32);
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "benson-update-" + Guid.NewGuid().ToString("N"));
    public string Install => Path.Combine(Root, "app");
    public string Executable => Path.Combine(Install, Program);
    public byte[] PublicKey { get; } = new byte[32];

    public UpdateLab()
    {
        Ed25519.GeneratePublicKey(_seed, 0, PublicKey, 0);
        Write(Program, "old program");
        Write("Resources/words.json", "old words");
        Write("notes.txt", "the user's own file");
    }

    public void Write(string name, string text)
    {
        string path = Path.Combine(Install, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    public string Read(string name) => File.ReadAllText(Path.Combine(Install, name));
    public bool Exists(string name) => File.Exists(Path.Combine(Install, name));
    public UpdateInstaller Installer() => new(Install, Windows);

    public byte[] Sign(string manifest)
    {
        byte[] message = Encoding.UTF8.GetBytes(manifest), signature = new byte[64];
        Ed25519.Sign(_seed, 0, message, 0, message.Length, signature, 0);
        return JsonSerializer.SerializeToUtf8Bytes(new { manifest = message, signature });
    }

    public static string ManifestText(string version, byte[] archive, string name = "Benson.tar.gz", string platform = Platform, string? sha256 = null, long? size = null, string baseUrl = BaseUrl, string product = "Benson") =>
        JsonSerializer.Serialize(new
        {
            format = 1,
            product,
            version,
            files = new[] { new { platform, name, url = baseUrl + name, size = size ?? archive.Length, sha256 = sha256 ?? Convert.ToHexString(SHA256.HashData(archive)).ToLowerInvariant() } }
        });

    public byte[] Manifest(string version, byte[] archive) => Sign(ManifestText(version, archive));

    /// <summary>A release the way release.yml packs the Linux one: a folder around everything.</summary>
    public static byte[] TarGz(params (string Name, string Text)[] files) => TarGz("Benson-v9/", files);

    public static byte[] TarGz(string folder, (string Name, string Text)[] files, Action<TarWriter>? more = null)
    {
        using var bytes = new MemoryStream();
        using (var gzip = new GZipStream(bytes, CompressionLevel.Fastest, leaveOpen: true))
        using (var tar = new TarWriter(gzip))
        {
            foreach (var (name, text) in files)
                tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, folder + name)
                {
                    DataStream = new MemoryStream(Encoding.UTF8.GetBytes(text)),
                    Mode = name == Program ? (UnixFileMode)0b111_101_101 : (UnixFileMode)0b110_100_100
                });
            more?.Invoke(tar);
        }
        return bytes.ToArray();
    }

    public static byte[] Zip(params (string Name, string Text)[] files)
    {
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, text) in files)
            {
                using var entry = zip.CreateEntry(name).Open();
                entry.Write(Encoding.UTF8.GetBytes(text));
            }
        return bytes.ToArray();
    }

    public static (string, string)[] NewFiles => [(Program, "new program"), ("Resources/words.json", "new words"), ("Resources/extra.json", "extra"), ("install.sh", "script")];

    public UpdateInstaller Staged(string version, byte[] archive, byte[]? manifest = null)
    {
        var installer = Installer();
        installer.CreateWorkFolder();
        File.WriteAllBytes(installer.DownloadPath, archive);
        installer.Stage(manifest ?? Manifest(version, archive), Executable);
        return installer;
    }

    /// <summary>An install that has just been swapped from 0.5.12 to 0.6.0.</summary>
    public UpdateInstaller Swapped()
    {
        var installer = Staged("0.6.0", TarGz(NewFiles));
        installer.Prepare(PublicKey, "0.5.12", Platform);
        installer.Swap("0.5.12", "0.6.0");
        return installer;
    }

    public void AssertOld()
    {
        Assert.That(Read(Program), Is.EqualTo("old program"));
        Assert.That(Read("Resources/words.json"), Is.EqualTo("old words"));
        Assert.That(Exists("Resources/extra.json"), Is.False);
        Assert.That(Read("notes.txt"), Is.EqualTo("the user's own file"));
    }

    public void AssertNew()
    {
        Assert.That(Read(Program), Is.EqualTo("new program"));
        Assert.That(Read("Resources/words.json"), Is.EqualTo("new words"));
        Assert.That(Read("Resources/extra.json"), Is.EqualTo("extra"));
        Assert.That(Read("notes.txt"), Is.EqualTo("the user's own file"));
    }

    public void Dispose()
    {
        try { Directory.Delete(Root, recursive: true); } catch { }
    }
}

[TestFixture]
public class UpdateManifestTests
{
    private UpdateLab _lab = null!;
    [SetUp] public void SetUp() => _lab = new UpdateLab();
    [TearDown] public void TearDown() => _lab.Dispose();

    [Test]
    public void AcceptsASignatureMadeBySparkle()
    {
        // Made with Sparkle's sign_update and a throwaway key: one key has to work for all three apps.
        byte[] key = UpdateTrust.ParseKey("# comment\n\n  C2x63NEYhb2yuNv9SzbdamNFebWX1Gwla5cT9TAxM44=  \n")!;
        byte[] signature = Convert.FromBase64String("plSsD5CF3DDnRG4FsPIjeBKg6oWPBIpv+4pkOgmdvDIvVx9RUPigNp0EEUmbKTqqwqXXDqyk8AnlkiKz/p7bBA==");
        byte[] message = "{\"product\":\"Benson\"}"u8.ToArray();
        Assert.That(UpdateManifest.IsSigned(message, signature, key), Is.True);
        message[3] ^= 1;
        Assert.That(UpdateManifest.IsSigned(message, signature, key), Is.False);
    }

    [TestCase("# only comments\n")]
    [TestCase("")]
    [TestCase("not base64!")]
    [TestCase("c2hvcnQ=")]
    public void AKeyFileWithoutAKeyGivesNone(string text) => Assert.That(UpdateTrust.ParseKey(text), Is.Null);

    [Test]
    public void ReadsASignedManifest()
    {
        var manifest = UpdateManifest.Verify(_lab.Manifest("0.6.0", [1, 2, 3]), _lab.PublicKey);
        Assert.That(manifest.Version, Is.EqualTo("0.6.0"));
        Assert.That(manifest.FileFor("linux-x64")!.Size, Is.EqualTo(3));
        Assert.That(manifest.FileFor("win-x64"), Is.Null);
    }

    [Test]
    public void RefusesAnythingNotSignedWithTheKey()
    {
        string text = UpdateLab.ManifestText("0.6.0", [1, 2, 3]);
        using var stranger = new UpdateLab();
        void Refused(byte[] file) => Assert.Throws<UpdateRefusedException>(() => UpdateManifest.Verify(file, _lab.PublicKey));

        Refused(stranger.Sign(text));
        Refused(Encoding.UTF8.GetBytes(text));
        Refused(JsonSerializer.SerializeToUtf8Bytes(new { manifest = Encoding.UTF8.GetBytes(text) }));
        Refused(JsonSerializer.SerializeToUtf8Bytes(new { manifest = Encoding.UTF8.GetBytes(text), signature = Array.Empty<byte>() }));
        Refused(JsonSerializer.SerializeToUtf8Bytes(new { manifest = Encoding.UTF8.GetBytes(text), signature = new byte[64] }));
        Refused([]);
        Refused("<html>".Select(c => (byte)c).ToArray());

        // The right signature over other contents.
        using var signed = JsonDocument.Parse(_lab.Sign(text));
        Refused(JsonSerializer.SerializeToUtf8Bytes(new
        {
            manifest = Encoding.UTF8.GetBytes(text.Replace("0.6.0", "0.7.0")),
            signature = signed.RootElement.GetProperty("signature").GetBytesFromBase64()
        }));
    }

    [Test]
    public void RefusesSignedManifestsThatMakeNoSense()
    {
        void Refused(string text) => Assert.Throws<UpdateRefusedException>(() => UpdateManifest.Verify(_lab.Sign(text), _lab.PublicKey));
        Refused(UpdateLab.ManifestText("0.6.0", [1], product: "Other"));
        Refused(UpdateLab.ManifestText("latest", [1]));
        Refused(UpdateLab.ManifestText("0.6.0-beta.1", [1]));
        Refused(UpdateLab.ManifestText("0.6.0", [1], baseUrl: "http://example.test/"));
        Refused(UpdateLab.ManifestText("0.6.0", [1], name: "../Benson.tar.gz"));
        Refused(UpdateLab.ManifestText("0.6.0", [1], size: 0));
        Refused("{}");
        Refused("[]");
    }
}

[TestFixture]
public class UpdateInstallerTests
{
    private UpdateLab _lab = null!;
    [SetUp] public void SetUp() => _lab = new UpdateLab();
    [TearDown] public void TearDown() => _lab.Dispose();

    private void Refused(UpdateInstaller installer, string current = "0.5.12", string platform = UpdateLab.Platform)
    {
        Assert.Throws<UpdateRefusedException>(() => installer.Prepare(_lab.PublicKey, current, platform));
        _lab.AssertOld();
    }

    [Test]
    public void SwapsInANewVersionAndLeavesOtherFilesAlone()
    {
        var installer = _lab.Swapped();
        _lab.AssertNew();
        Assert.That(_lab.Exists("install.sh"), Is.False, "the installed copy has no install script to replace");
        if (!OperatingSystem.IsWindows())
            Assert.That(File.GetUnixFileMode(_lab.Executable).HasFlag(UnixFileMode.UserExecute), Is.True);

        Assert.That(installer.IsConfirmed, Is.False);
        installer.Confirm();
        Assert.That(installer.IsConfirmed, Is.True);
        _lab.AssertNew();
        Assert.That(Directory.GetDirectories(installer.WorkFolder), Is.Empty, "the old files and the helper are gone");
        Assert.That(installer.Waiting(_lab.PublicKey, "0.5.12"), Is.Null);
    }

    [Test]
    public void UnpacksTheWindowsZip()
    {
        var archive = UpdateLab.Zip(("Benson.exe", "new program"), ("Resources\\words.json", "new words"));
        File.WriteAllText(Path.Combine(_lab.Install, "Benson.exe"), "old program");
        var installer = new UpdateInstaller(_lab.Install, windows: true);
        installer.CreateWorkFolder();
        File.WriteAllBytes(installer.DownloadPath, archive);
        installer.Stage(_lab.Sign(UpdateLab.ManifestText("0.6.0", archive, "Benson.zip", "win-x64")), installer.ExecutablePath);
        Assert.That(installer.Prepare(_lab.PublicKey, "0.5.12", "win-x64"), Is.EqualTo("0.6.0"));
        installer.Swap("0.5.12", "0.6.0");
        Assert.That(_lab.Read("Benson.exe"), Is.EqualTo("new program"));
        Assert.That(_lab.Read("Resources/words.json"), Is.EqualTo("new words"));
    }

    [Test]
    public void RefusesTheWrongHashSizeVersionAndPlatform()
    {
        var archive = UpdateLab.TarGz(UpdateLab.NewFiles);
        Refused(_lab.Staged("0.6.0", archive, _lab.Sign(UpdateLab.ManifestText("0.6.0", archive, sha256: new string('0', 64)))));
        Refused(_lab.Staged("0.6.0", archive, _lab.Sign(UpdateLab.ManifestText("0.6.0", archive, size: archive.Length + 1))));
        Refused(_lab.Staged("0.5.11", archive));
        Refused(_lab.Staged("0.5.12", archive));
        Refused(_lab.Staged("0.6.0", archive), current: "0.6.1");
        Refused(_lab.Staged("0.6.0", archive), platform: "linux-arm64");
    }

    [Test]
    public void ChecksAgainRightBeforeTheSwap()
    {
        // Changed on disk after the download was checked.
        var installer = _lab.Staged("0.6.0", UpdateLab.TarGz(UpdateLab.NewFiles));
        Assert.That(installer.Waiting(_lab.PublicKey, "0.5.12")!.Version, Is.EqualTo("0.6.0"));
        string archive = Path.Combine(installer.WorkFolder, "archive");
        byte[] bytes = File.ReadAllBytes(archive);
        bytes[^20] ^= 1;
        File.WriteAllBytes(archive, bytes);
        Refused(installer);

        using var stranger = new UpdateLab();
        var other = UpdateLab.TarGz((UpdateLab.Program, "evil"));
        Refused(_lab.Staged("0.6.0", other, stranger.Manifest("0.6.0", other)));
        Assert.That(_lab.Installer().Waiting(_lab.PublicKey, "0.5.12"), Is.Null, "and it is not offered again");
    }

    [Test]
    public void RefusesArchivesThatReachOutsideTheirFolder()
    {
        Refused(_lab.Staged("0.6.0", UpdateLab.TarGz((UpdateLab.Program, "new"), ("../../escaped.txt", "x"))));
        Refused(_lab.Staged("0.6.0", UpdateLab.TarGz("B/", UpdateLab.NewFiles, tar =>
            tar.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "B/link") { LinkName = "/etc/passwd" }))));
        Refused(_lab.Staged("0.6.0", UpdateLab.TarGz(("readme.txt", "no program in here"))));
        Assert.That(File.Exists(Path.Combine(_lab.Install, "escaped.txt")), Is.False);

        var installer = _lab.Staged("0.6.0", UpdateLab.TarGz((UpdateLab.Program, "new"), (".update/failed-version", "9.9.9")));
        installer.Prepare(_lab.PublicKey, "0.5.12", UpdateLab.Platform);
        Assert.Throws<UpdateRefusedException>(() => installer.Swap("0.5.12", "0.6.0"));
        _lab.AssertOld();
    }

    [Test]
    public void ASwapThatFailsHalfwayPutsEverythingBack()
    {
        // Files that an earlier update could not delete, because something still ran from them.
        string stale = Path.Combine(_lab.Install, ".update", "old-stale");
        Directory.CreateDirectory(stale);
        File.WriteAllText(Path.Combine(stale, UpdateLab.Program), "much older program");
        // A folder where the new version has a file: moving it there fails after other files have been swapped.
        Directory.CreateDirectory(Path.Combine(_lab.Install, "zz-blocked", "inside"));
        var installer = _lab.Staged("0.6.0", UpdateLab.TarGz([.. UpdateLab.NewFiles, ("zz-blocked", "x")]));
        installer.Prepare(_lab.PublicKey, "0.5.12", UpdateLab.Platform);
        Assert.That(() => installer.Swap("0.5.12", "0.6.0"), Throws.InstanceOf<IOException>().Or.InstanceOf<UnauthorizedAccessException>());
        _lab.AssertOld();
        Assert.That(installer.IsConfirmed, Is.True);
    }

    [Test]
    public void AVersionThatDoesNotStartIsRolledBackAndNotTriedAgain()
    {
        var installer = _lab.Swapped();
        Assert.That(installer.RollbackFailedVersion(), Is.True);
        _lab.AssertOld();
        Assert.That(installer.IsFailedVersion("0.6"), Is.True);
        Assert.That(installer.IsFailedVersion("0.6.1"), Is.False);
        Assert.That(_lab.Staged("0.6.0", UpdateLab.TarGz(UpdateLab.NewFiles)).Waiting(_lab.PublicKey, "0.5.12"), Is.Null);
        Assert.That(_lab.Staged("0.6.1", UpdateLab.TarGz(UpdateLab.NewFiles)).Waiting(_lab.PublicKey, "0.5.12"), Is.Not.Null);
        Assert.That(installer.RollbackFailedVersion(), Is.False, "there is nothing left to undo");
        _lab.AssertOld();
    }

    [Test]
    public void ComesBackAfterTwoStartsThatNeverReportedHealthy()
    {
        _lab.Swapped();
        Assert.That(_lab.Installer().OnStart("0.6.0"), Is.EqualTo(UpdateStartAction.Continue));
        Assert.That(_lab.Installer().OnStart("0.6.0"), Is.EqualTo(UpdateStartAction.Continue));
        _lab.AssertNew();
        Assert.That(_lab.Installer().OnStart("0.6.0"), Is.EqualTo(UpdateStartAction.TakeBack));
        _lab.AssertNew();
        Assert.That(File.Exists(_lab.Installer().HelperPath), Is.True, "a program cannot replace its own file and go on, so the helper does it");
        Assert.That(_lab.Installer().TakeBack(), Is.True);
        _lab.AssertOld();
        Assert.That(_lab.Installer().IsFailedVersion("0.6.0"), Is.True);
        Assert.That(_lab.Installer().OnStart("0.5.12"), Is.EqualTo(UpdateStartAction.Continue));
    }

    [Test]
    public void APowerCutDuringTheSwapIsUndoneAtTheNextStart([Range(1, 5)] int steps, [Values] bool linked)
    {
        // The same steps the swap takes, stopped after some of them, with the journal still saying "swapping". A disk
        // without hard links keeps the old files by moving them.
        var installer = _lab.Staged("0.6.0", UpdateLab.TarGz(UpdateLab.NewFiles));
        installer.Prepare(_lab.PublicKey, "0.5.12", UpdateLab.Platform);
        string work = installer.WorkFolder;
        File.WriteAllText(Path.Combine(work, "journal.json"), JsonSerializer.Serialize(new
        {
            Phase = "swapping", From = "0.5.12", To = "0.6.0", Starts = 0, Kept = "old-1",
            Replaced = new[] { "Resources/words.json", UpdateLab.Program }, Added = new[] { "Resources/extra.json" }
        }));
        Directory.CreateDirectory(Path.Combine(work, "old-1", "Resources"));
        void Keep(string name)
        {
            string path = Path.Combine(_lab.Install, name), kept = Path.Combine(work, "old-1", name);
            if (linked) Assert.That(HardLink.TryCreate(path, kept), Is.True);
            else File.Move(path, kept);
        }
        void Place(string name) => File.Move(Path.Combine(work, "new", name), Path.Combine(_lab.Install, name), overwrite: true);
        Action[] all =
        [
            () => Place("Resources/extra.json"),
            () => Keep("Resources/words.json"), () => Place("Resources/words.json"),
            () => Keep(UpdateLab.Program), () => Place(UpdateLab.Program)
        ];
        foreach (var step in all.Take(steps)) step();

        if (linked) Assert.That(_lab.Exists(UpdateLab.Program), Is.True, "there is always a Benson to start");
        if (steps == all.Length)
        {
            Assert.That(_lab.Installer().OnStart("0.6.0"), Is.EqualTo(UpdateStartAction.TakeBack));
            Assert.That(_lab.Installer().TakeBack(), Is.True);
            Assert.That(_lab.Installer().IsFailedVersion("0.6.0"), Is.False, "it never had a chance to start");
        }
        else
        {
            Assert.That(_lab.Installer().OnStart("0.5.12"), Is.EqualTo(UpdateStartAction.Continue));
        }
        _lab.AssertOld();
        Assert.That(Directory.GetDirectories(work, "old-*"), Is.Empty);
    }

    [Test]
    public void TheSwapKeepsTheOldProgramAsASecondNameForTheSameFile()
    {
        // Written into through a handle opened before the swap: only the very same file shows it.
        UpdateInstaller installer;
        using (var running = new FileStream(_lab.Executable, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
        {
            installer = _lab.Swapped();
            running.Write("OLD"u8);
        }
        string kept = Directory.GetDirectories(installer.WorkFolder, "old-*").Single();
        Assert.That(File.ReadAllText(Path.Combine(kept, UpdateLab.Program)), Is.EqualTo("OLD program"));
        _lab.AssertNew();
    }

    [Test]
    public void StartingDuringTheSwapWaitsForIt()
    {
        var installer = _lab.Staged("0.6.0", UpdateLab.TarGz(UpdateLab.NewFiles));
        using (installer.TryLock())
        {
            Assert.That(_lab.Installer().TryLock(), Is.Null);
            Assert.That(installer.Waiting(_lab.PublicKey, "0.5.12"), Is.Not.Null);
            Assert.That(_lab.Installer().OnStart("0.5.12"), Is.EqualTo(UpdateStartAction.ExitAndWait));
            installer.Prepare(_lab.PublicKey, "0.5.12", UpdateLab.Platform);
            installer.Swap("0.5.12", "0.6.0");
        }
        Assert.That(installer.TakeRelaunchRequest(), Is.True, "the helper starts Benson for the user after the swap");
        Assert.That(installer.TakeRelaunchRequest(), Is.False);
        Assert.That(_lab.Installer().OnStart("0.6.0"), Is.EqualTo(UpdateStartAction.Continue));
        _lab.AssertNew();
    }

    [Test]
    public void AWaitingDownloadSurvivesAStart()
    {
        _lab.Staged("0.6.0", UpdateLab.TarGz(UpdateLab.NewFiles));
        Assert.That(_lab.Installer().OnStart("0.5.12"), Is.EqualTo(UpdateStartAction.Continue));
        Assert.That(_lab.Installer().Waiting(_lab.PublicKey, "0.5.12"), Is.Not.Null);
    }

    [Test]
    public void AnAppReplacedByHandKeepsItsFiles()
    {
        _lab.Swapped();
        _lab.Write(UpdateLab.Program, "installed by hand");
        Assert.That(_lab.Installer().OnStart("0.7.0"), Is.EqualTo(UpdateStartAction.Continue));
        Assert.That(_lab.Read(UpdateLab.Program), Is.EqualTo("installed by hand"));
        Assert.That(_lab.Installer().IsConfirmed, Is.True);
    }

    [Test]
    public void KnowsWhichFoldersItMayReplaceItselfIn()
    {
        string? WhyNot(string? path, bool windows = false, bool single = true, bool writable = true, string? variable = null) =>
            InstallLocation.WhyNot(path, windows, single, v => v == variable ? "set" : null, _ => writable);

        Assert.That(WhyNot("/home/u/.local/lib/benson/Benson"), Is.Null);
        Assert.That(WhyNot("/usr/local/lib/benson/Benson"), Is.Null);
        Assert.That(WhyNot("/usr/lib/benson/Benson"), Does.Contain("package manager"));
        Assert.That(WhyNot("/nix/store/abc-benson/Benson"), Does.Contain("package manager"));
        Assert.That(WhyNot("/tmp/.mount_x/Benson", variable: "APPIMAGE"), Does.Contain("package manager"));
        Assert.That(WhyNot("/opt/benson/Benson", writable: false), Does.Contain("read-only"));
        Assert.That(WhyNot("/home/u/benson/benson-old"), Does.Contain("renamed"));
        Assert.That(WhyNot("/usr/bin/dotnet", single: false), Does.Contain("development"));
        Assert.That(WhyNot(null), Does.Contain("development"));
        Assert.That(WhyNot(@"C:\Tools\Benson\Benson.exe", windows: true), Is.Null);
        Assert.That(WhyNot(@"C:\Program Files\WindowsApps\Benson_1\Benson.exe", windows: true), Does.Contain("package manager"));
        Assert.That(WhyNot(@"C:\Users\u\scoop\apps\benson\current\Benson.exe", windows: true), Does.Contain("package manager"));
        Assert.That(WhyNot(@"C:\Program Files\Benson\Benson.exe", windows: true, writable: false), Does.Contain("read-only"));

        Assert.That(InstallLocation.CanWrite(_lab.Install), Is.True);
        Assert.That(InstallLocation.CanWrite(Path.Combine(_lab.Executable, "not-a-folder")), Is.False);
    }
}

[TestFixture]
public class UpdatePolicyTests
{
    private static readonly KeyboardAbortActivity Asleep = new(JarvisPhase.Sleeping);

    [Test]
    public void NeverInstallsWhileBensonIsDoingAnything()
    {
        Assert.That(UpdateInstallPolicy.IsIdle(new UpdateActivity(Asleep)), Is.True);
        foreach (var phase in new[] { JarvisPhase.Listening, JarvisPhase.Thinking, JarvisPhase.Acting, JarvisPhase.Confirming, JarvisPhase.Paused })
            Assert.That(UpdateInstallPolicy.IsIdle(new UpdateActivity(new KeyboardAbortActivity(phase))), Is.False, phase.ToString());
        UpdateActivity[] busy =
        [
            new(Asleep with { HasRunningTask = true }), new(Asleep with { HasPendingConfirmation = true }), new(Asleep with { IsSpeaking = true }),
            new(Asleep with { IsCommandBarVisible = true }), new(Asleep with { IsGuideActive = true }), new(Asleep with { IsRecording = true }),
            new(Asleep with { IsReplyStreaming = true }), new(Asleep with { IsPausedByUserTakeover = true }),
            new(Asleep, IsSessionAwake: true), new(Asleep, IsWatching: true), new(Asleep, IsDownloading: true),
            new(Asleep, IsWindowOpen: true), new(Asleep, IsLocked: true)
        ];
        foreach (var activity in busy) Assert.That(UpdateInstallPolicy.IsIdle(activity), Is.False, activity.ToString());
    }

    [Test]
    public void TheIdleTimeStartsAgainAfterAnyActivity()
    {
        var clock = new UpdateQuietClock();
        var t = DateTimeOffset.UnixEpoch.AddDays(1);
        var ten = TimeSpan.FromMinutes(10);
        Assert.That(clock.IsQuiet(true, t, ten), Is.False);
        Assert.That(clock.IsQuiet(true, t.AddMinutes(9), ten), Is.False);
        Assert.That(clock.IsQuiet(false, t.AddMinutes(9.5), ten), Is.False);
        Assert.That(clock.IsQuiet(true, t.AddMinutes(11), ten), Is.False);
        clock.NoteActivity();
        Assert.That(clock.IsQuiet(true, t.AddMinutes(22), ten), Is.False);
        Assert.That(clock.IsQuiet(true, t.AddMinutes(32), ten), Is.True);
        Assert.That(clock.IsQuiet(true, t.AddMinutes(-60), ten), Is.False, "a clock set back starts the count again");
        Assert.That(clock.IsQuiet(true, t.AddMinutes(-50), ten), Is.True);
    }
}

[TestFixture]
public class AutoUpdaterTests
{
    private UpdateLab _lab = null!;
    private AppState _state = null!;
    private readonly List<HttpRequestMessage> _requests = [];
    private readonly List<bool> _helpers = [];
    private readonly List<string> _log = [];
    private readonly Dictionary<string, byte[]> _web = [];
    private DateTimeOffset _now;
    private UpdateActivity _activity = null!;
    private int _quits;
    private int _questions;
    private bool _usedByAnother;

    [SetUp]
    public void SetUp()
    {
        _lab = new UpdateLab();
        _state = new AppState(new InMemorySecretStore(), settingsPath: Path.Combine(_lab.Root, "settings.json"), eventsLogPath: Path.Combine(_lab.Root, "events.log"));
        _requests.Clear();
        _helpers.Clear();
        _log.Clear();
        _web.Clear();
        _quits = 0;
        _questions = 0;
        _usedByAnother = false;
        // Most of these tests are about someone who said yes.
        _state.UpdatesAutomatically = true;
        _now = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
        _activity = new UpdateActivity(new KeyboardAbortActivity(JarvisPhase.Sleeping));
        _web["https://api.github.com/repos/kenveroworks/benson/releases/latest"] = "{\"tag_name\":\"v0.6.0\"}"u8.ToArray();
    }

    [TearDown] public void TearDown() => _lab.Dispose();

    private sealed class FakeWeb(AutoUpdaterTests test) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            test._requests.Add(request);
            if (!test._web.TryGetValue(request.RequestUri!.ToString(), out var body)) throw new HttpRequestException("offline");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
        }
    }

    private void Publish(string version, byte[]? archive = null, byte[]? manifest = null)
    {
        archive ??= UpdateLab.TarGz(UpdateLab.NewFiles);
        _web[UpdateLab.BaseUrl + "Benson.tar.gz"] = archive;
        _web[UpdateLab.BaseUrl + "manifest"] = manifest ?? _lab.Manifest(version, archive);
    }

    private AutoUpdater NewUpdater(string current = "0.5.12", bool singleFile = true, bool installsWhenIdle = true) => new(
        _state,
        new AutoUpdaterOptions
        {
            CurrentVersion = current,
            Windows = UpdateLab.Windows,
            PublicKey = _lab.PublicKey,
            ManifestUrl = UpdateLab.BaseUrl + "manifest",
            Platform = UpdateLab.Platform,
            Executable = _lab.Executable,
            IsSingleFile = singleFile,
            InstallsWhenIdle = installsWhenIdle,
            LastCheckPath = Path.Combine(_lab.Root, "last-check.txt"),
            Http = new HttpClient(new FakeWeb(this)),
            Now = () => _now,
            IsUsedByAnother = _ => _usedByAnother,
            StartHelper = (_, relaunch) => _helpers.Add(relaunch)
        },
        () => _activity, () => _quits++, () => _questions++, _log.Add);

    /// <summary>Ticks every half minute, as the apps do, and lets the check it may start finish.</summary>
    private async Task Run(AutoUpdater updater, TimeSpan time)
    {
        for (var end = _now + time; _now < end; _now += TimeSpan.FromSeconds(30))
        {
            updater.Tick();
            for (int i = 0; i < 200 && updater.IsChecking; i++) await Task.Delay(5);
        }
    }

    [Test]
    public async Task DownloadsInTheBackgroundAndInstallsOnceIdleForTenMinutes()
    {
        Publish("0.6.0");
        using var updater = NewUpdater();
        await Run(updater, TimeSpan.FromMinutes(2));
        Assert.That(_state.UpdateStatus, Is.EqualTo(new UpdateStatus(UpdateState.Ready, "0.6.0")));
        Assert.That(_state.AvailableUpdateTag, Is.Null, "nothing for the user to do");
        Assert.That(_helpers, Is.Empty);
        _lab.AssertOld();

        // Busy for an hour, then a command every nine minutes: never long enough.
        _activity = _activity with { Work = new KeyboardAbortActivity(JarvisPhase.Acting, HasRunningTask: true) };
        await Run(updater, TimeSpan.FromHours(1));
        _activity = new UpdateActivity(new KeyboardAbortActivity(JarvisPhase.Sleeping));
        for (int i = 0; i < 4; i++)
        {
            await Run(updater, TimeSpan.FromMinutes(9));
            _state.Phase = JarvisPhase.Thinking;
            _state.Phase = JarvisPhase.Sleeping;
        }
        Assert.That(_helpers, Is.Empty);

        await Run(updater, TimeSpan.FromMinutes(11));
        Assert.That(_helpers, Is.EqualTo(new[] { true }));
        Assert.That(_quits, Is.EqualTo(1));
        updater.OnQuit();
        Assert.That(_helpers, Has.Count.EqualTo(1), "the quit it asked for starts no second helper");
    }

    [Test]
    public async Task DownloadsNothingBeforeAYes()
    {
        _state.UpdatesAutomatically = false;
        Publish("0.6.0");
        using var updater = NewUpdater();
        await Run(updater, TimeSpan.FromHours(30));
        Assert.That(_requests.Select(r => r.RequestUri!.Host).Distinct(), Is.EqualTo(new[] { "api.github.com" }), "only the plain check of today");
        Assert.That(_state.AvailableUpdateTag, Is.EqualTo("v0.6.0"));
        updater.OnQuit();
        Assert.That(_helpers, Is.Empty);
        Assert.That(File.Exists(_lab.Installer().DownloadPath), Is.False);

        _state.UpdatesAutomatically = true;
        await Run(updater, TimeSpan.FromMinutes(1));
        Assert.That(_state.UpdateStatus.State, Is.EqualTo(UpdateState.Ready), "a yes starts at once");
    }

    [Test]
    public void AutomaticUpdatesAreOffUntilSomeoneSaysYes()
    {
        var fresh = new AppState(new InMemorySecretStore(), settingsPath: Path.Combine(_lab.Root, "fresh.json"), eventsLogPath: Path.Combine(_lab.Root, "fresh.log"));
        Assert.That(fresh.UpdatesAutomatically, Is.False);
        Assert.That(fresh.UpdateQuestionAsked, Is.False);
        // What a version before the question saved.
        File.WriteAllText(Path.Combine(_lab.Root, "older.json"), "{\"HasCompletedOnboarding\": true, \"EnableChimes\": false}");
        var older = new AppState(new InMemorySecretStore(), settingsPath: Path.Combine(_lab.Root, "older.json"), eventsLogPath: Path.Combine(_lab.Root, "older.log"));
        Assert.That(older.UpdatesAutomatically, Is.False);
        Assert.That(older.EnableChimes, Is.False);
    }

    private void NobodyHasAnsweredYet()
    {
        File.Delete(Path.Combine(_lab.Root, "settings.json"));
        _state = new AppState(new InMemorySecretStore(), settingsPath: Path.Combine(_lab.Root, "settings.json"), eventsLogPath: Path.Combine(_lab.Root, "events.log"));
    }

    [Test]
    public async Task AsksSomeoneWhoAlreadyDidSetupOnceAndNeverDuringATask()
    {
        NobodyHasAnsweredYet();
        using (var updater = NewUpdater())
        {
            await Run(updater, TimeSpan.FromMinutes(2));
            Assert.That(_questions, Is.Zero, "setup asks new users");
            _state.HasCompletedOnboarding = true;
            var idle = _activity;
            _activity = new UpdateActivity(new KeyboardAbortActivity(JarvisPhase.Acting, HasRunningTask: true));
            await Run(updater, TimeSpan.FromMinutes(2));
            Assert.That(_questions, Is.Zero, "not during a task");
            _activity = idle;
            _state.ShowReply("An answer the user is reading.", speak: false);
            await Run(updater, TimeSpan.FromMinutes(1));
            Assert.That(_questions, Is.Zero, "not over an answer");
            _state.DismissReply();
            await Run(updater, TimeSpan.FromHours(3));
            Assert.That(_questions, Is.EqualTo(1));
        }

        // Closed without an answer: a no, and not asked again after a restart.
        _state = new AppState(new InMemorySecretStore(), settingsPath: Path.Combine(_lab.Root, "settings.json"), eventsLogPath: Path.Combine(_lab.Root, "events.log"));
        Assert.That(_state.UpdatesAutomatically, Is.False);
        using var next = NewUpdater();
        await Run(next, TimeSpan.FromHours(3));
        Assert.That(_questions, Is.EqualTo(1));
    }

    [Test]
    public async Task DoesNotAskWhereItMakesNoSense()
    {
        NobodyHasAnsweredYet();
        _state.HasCompletedOnboarding = true;
        using (var updater = NewUpdater(singleFile: false))
        {
            Assert.That(_state.ShouldAskAboutUpdates, Is.False);
            await Run(updater, TimeSpan.FromMinutes(5));
            Assert.That(_questions, Is.Zero, "this copy cannot update itself");
        }
        using var second = NewUpdater();
        Assert.That(_state.ShouldAskAboutUpdates, Is.True);
        _state.UpdatesAutomatically = true;
        _state.UpdatesAutomatically = false;
        await Run(second, TimeSpan.FromMinutes(5));
        Assert.That(_questions, Is.Zero, "whoever moved the switch has already chosen");
    }

    [Test]
    public async Task InstallsOnQuitWithoutComingBack()
    {
        Publish("0.6.0");
        using var updater = NewUpdater(installsWhenIdle: false);
        await Run(updater, TimeSpan.FromHours(3));
        Assert.That(_helpers, Is.Empty, "never while running, when a relaunch could ask the user something");
        updater.OnQuit();
        Assert.That(_helpers, Is.EqualTo(new[] { false }));
        Assert.That(_quits, Is.Zero);
    }

    [Test]
    public async Task WaitsWhileAnotherAppUsesBenson()
    {
        // An editor that keeps Benson's MCP server open: that process still reads the program file.
        Publish("0.6.0");
        _usedByAnother = true;
        using var updater = NewUpdater();
        await Run(updater, TimeSpan.FromHours(1));
        Assert.That(_state.UpdateStatus.State, Is.EqualTo(UpdateState.Ready));
        Assert.That(_helpers, Is.Empty);
        Assert.That(_quits, Is.Zero);

        _usedByAnother = false;
        await Run(updater, TimeSpan.FromMinutes(1));
        Assert.That(_helpers, Is.EqualTo(new[] { true }));
    }

    [Test]
    public async Task SendsNothingAboutTheUser()
    {
        Publish("0.6.0");
        using var updater = NewUpdater();
        await Run(updater, TimeSpan.FromMinutes(2));
        _state.UpdatesAutomatically = false;
        await Run(updater, TimeSpan.FromMinutes(2));
        Assert.That(_requests, Has.Count.EqualTo(3));
        foreach (var request in _requests)
        {
            Assert.That(request.Headers.GetValues("User-Agent"), Is.EqualTo(new[] { "Benson" }));
            Assert.That(request.RequestUri!.Query, Is.Empty);
            Assert.That(request.ToString(), Does.Not.Contain("0.5.12"));
        }
    }

    [Test]
    public async Task RefusesATamperedUpdateAndShowsNoLinkForIt()
    {
        var archive = UpdateLab.TarGz(UpdateLab.NewFiles);
        var tampered = (byte[])archive.Clone();
        tampered[^20] ^= 1;
        using var stranger = new UpdateLab();
        foreach (var (sent, manifest) in new[]
        {
            (tampered, _lab.Manifest("0.6.0", archive)),
            (archive[..^1], _lab.Manifest("0.6.0", archive)),
            ([.. archive, 0], _lab.Manifest("0.6.0", archive)),
            (archive, stranger.Manifest("0.6.0", archive)),
            (archive, Encoding.UTF8.GetBytes(UpdateLab.ManifestText("0.6.0", archive)))
        })
        {
            Publish("0.6.0", sent, manifest);
            File.Delete(Path.Combine(_lab.Root, "last-check.txt"));
            using var updater = NewUpdater();
            await Run(updater, TimeSpan.FromHours(1));
            Assert.That(_state.UpdateStatus.State, Is.EqualTo(UpdateState.Refused));
            Assert.That(_state.AvailableUpdateTag, Is.Null);
            updater.OnQuit();
        }
        Assert.That(_helpers, Is.Empty);
        _lab.AssertOld();
    }

    [TestCase("0.5.12")]
    [TestCase("0.5.11")]
    [TestCase("0.4.99")]
    public async Task IgnoresTheSameAndOlderVersions(string version)
    {
        Publish(version);
        using var updater = NewUpdater();
        await Run(updater, TimeSpan.FromHours(1));
        updater.OnQuit();
        Assert.That(_state.UpdateStatus.State, Is.EqualTo(UpdateState.Idle));
        Assert.That(_requests, Has.Count.EqualTo(1), "the archive is not even downloaded");
        Assert.That(_helpers, Is.Empty);
    }

    [Test]
    public async Task TheSwitchKeepsTheNoticeAndThrowsAWaitingUpdateAway()
    {
        Publish("0.6.0");
        using var updater = NewUpdater();
        await Run(updater, TimeSpan.FromMinutes(2));
        Assert.That(_state.UpdateStatus.State, Is.EqualTo(UpdateState.Ready));

        _state.UpdatesAutomatically = false;
        await Run(updater, TimeSpan.FromHours(1));
        Assert.That(_state.AvailableUpdateTag, Is.EqualTo("v0.6.0"));
        updater.OnQuit();
        Assert.That(_helpers, Is.Empty);
        Assert.That(_lab.Installer().Waiting(_lab.PublicKey, "0.5.12"), Is.Null);

        _state.UpdatesAutomatically = true;
        Assert.That(_state.AvailableUpdateTag, Is.Null);
        await Run(updater, TimeSpan.FromMinutes(1));
        Assert.That(_state.UpdateStatus.State, Is.EqualTo(UpdateState.Ready));
    }

    [Test]
    public async Task ShowsTheLinkWhereItCannotUpdateItself()
    {
        Publish("0.6.0");
        using (var updater = NewUpdater(singleFile: false))
        {
            await Run(updater, TimeSpan.FromMinutes(1));
            Assert.That(_state.UpdateStatus.State, Is.EqualTo(UpdateState.Manual));
            Assert.That(_state.AvailableUpdateTag, Is.EqualTo("v0.6.0"));
            Assert.That(_requests, Has.Count.EqualTo(1), "the manifest is not asked for");
        }

        // A version that was tried here and did not start.
        _state.AvailableUpdateTag = null;
        _lab.Swapped().RollbackFailedVersion();
        File.Delete(Path.Combine(_lab.Root, "last-check.txt"));
        using var second = NewUpdater();
        await Run(second, TimeSpan.FromMinutes(1));
        Assert.That(_state.UpdateStatus.State, Is.EqualTo(UpdateState.Manual));
        Assert.That(_state.AvailableUpdateTag, Is.EqualTo("v0.6.0"));
        second.OnQuit();
        Assert.That(_helpers, Is.Empty);
    }

    [Test]
    public async Task TriesAgainAfterAnHourWithoutANetworkAndThenDaily()
    {
        _activity = _activity with { IsWindowOpen = true };
        using var updater = NewUpdater();
        await Run(updater, TimeSpan.FromMinutes(30));
        Assert.That(_requests, Has.Count.EqualTo(1));
        Publish("0.6.0");
        await Run(updater, TimeSpan.FromMinutes(45));
        Assert.That(_state.UpdateStatus.State, Is.EqualTo(UpdateState.Ready));
        int before = _requests.Count;
        await Run(updater, TimeSpan.FromHours(23));
        Assert.That(_requests, Has.Count.EqualTo(before));
        await Run(updater, TimeSpan.FromHours(2));
        Assert.That(_requests, Has.Count.EqualTo(before + 1));

        // A newer release replaces the one that waits.
        Publish("0.6.1");
        await Run(updater, TimeSpan.FromHours(25));
        Assert.That(_state.UpdateStatus.Version, Is.EqualTo("0.6.1"));
    }

    [Test]
    public async Task ANewVersionConfirmsItselfBeforeAnythingElse()
    {
        _lab.Swapped();
        Publish("0.7.0");
        using var updater = NewUpdater("0.6.0");
        updater.Tick();
        Assert.That(_lab.Installer().IsConfirmed, Is.False);
        Assert.That(_requests, Is.Empty);
        await Run(updater, TimeSpan.FromMinutes(1));
        Assert.That(_lab.Installer().IsConfirmed, Is.True);
        Assert.That(_state.UpdateStatus.Version, Is.EqualTo("0.7.0"));
        _lab.AssertNew();
    }

    [Test]
    public void QuittingRightAfterAnUpdateCountsAsHealthy()
    {
        _lab.Swapped();
        using var updater = NewUpdater("0.6.0");
        updater.OnQuit();
        Assert.That(_lab.Installer().IsConfirmed, Is.True);
        _lab.AssertNew();
    }
}
