using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using Benson.Core.Updates;
using Org.BouncyCastle.Math.EC.Rfc8032;

// The real updater, helper, swap and start-up code of the Windows and Linux apps, in a program that does nothing else.
// scripts/update_rehearsal.py publishes it in several versions and watches an old one become a new one.
//
// It keeps its files in "data" next to its own folder. log.txt says what happened. A file named "busy" stands for
// Benson working, "no" for automatic updates being off, and "quit" asks for a normal quit. With --serve it stands for the
// MCP server that an editor keeps open, until there is a file named "served".

string version = typeof(Program).Assembly.GetName().Version!.ToString(3);
string fault = typeof(Program).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RehearsalFault").Value ?? "";
bool windows = OperatingSystem.IsWindows();

if (args is ["--new-key", var keyFolder]) return NewKey(keyFolder);
if (args is ["--sign", var keyPath, var manifestPath, var outputPath]) return Sign(keyPath, manifestPath, outputPath);

if (UpdateHelper.TryRun(args, version, windows, selfCheck: () => fault != "unusable") is { } exit) return exit;

string data = Path.Combine(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory))!, "data");
Directory.CreateDirectory(data);
void Log(string line)
{
    // The old and the new copy may write at the same moment.
    for (int attempt = 0; attempt < 20; attempt++)
    {
        try
        {
            File.AppendAllText(Path.Combine(data, "log.txt"), $"{version} [{Environment.ProcessId}] {line}\n");
            return;
        }
        catch (IOException) { Thread.Sleep(20); }
    }
}
bool Has(string name) => File.Exists(Path.Combine(data, name));

if (args is ["--serve"])
{
    Log("serving");
    while (!Has("served")) Thread.Sleep(100);
    // Needs a library it has not used before, which it reads from its own program file.
    Log($"served {new System.Text.RegularExpressions.Regex("a+").Match("baa").Length} {new System.Xml.Linq.XElement("ok")}");
    return 0;
}
if (AutoUpdater.ShouldExitAtStart(version, windows))
{
    Log("left at start");
    return 0;
}
Log("started");
if (fault == "crash") return 134;
if (fault == "hang") Thread.Sleep(Timeout.Infinite);

var state = new AppState(new InMemorySecretStore(), settingsPath: Path.Combine(data, "settings.json"), eventsLogPath: Path.Combine(data, "events.log"))
{
    UpdatesAutomatically = !Has("no"),
    HasCompletedOnboarding = true
};
state.PropertyChanged += (_, e) =>
{
    if (e.PropertyName == nameof(AppState.UpdateStatus)) Log($"status {state.UpdateStatus.State} {state.UpdateStatus.Version}".TrimEnd());
    if (e.PropertyName == nameof(AppState.AvailableUpdateTag) && state.AvailableUpdateTag is { } tag) Log($"link {tag}");
};
bool quitting = false;
using var updater = new AutoUpdater(
    state,
    new AutoUpdaterOptions
    {
        CurrentVersion = version,
        Windows = windows,
        QuietTime = TimeSpan.FromSeconds(3),
        ConfirmAfter = TimeSpan.FromSeconds(1),
        FirstCheckAfter = TimeSpan.Zero,
        LastCheckPath = Path.Combine(data, "last-check.txt")
    },
    () => new UpdateActivity(new KeyboardAbortActivity(Has("busy") ? JarvisPhase.Acting : JarvisPhase.Sleeping)),
    () => quitting = true,
    () => Log("asked"),
    Log);
while (!quitting)
{
    updater.Tick();
    state.UpdatesAutomatically = !Has("no");
    if (Has("quit"))
    {
        File.Delete(Path.Combine(data, "quit"));
        updater.OnQuit();
        quitting = true;
    }
    Thread.Sleep(100);
}
Log("quit");
return 0;

static int NewKey(string folder)
{
    byte[] seed = RandomNumberGenerator.GetBytes(32), key = new byte[32];
    Ed25519.GeneratePublicKey(seed, 0, key, 0);
    Directory.CreateDirectory(folder);
    File.WriteAllText(Path.Combine(folder, "private-key.txt"), Convert.ToBase64String(seed));
    File.WriteAllText(Path.Combine(folder, "public-key.txt"), Convert.ToBase64String(key));
    return 0;
}

static int Sign(string keyPath, string manifestPath, string outputPath)
{
    byte[] seed = Convert.FromBase64String(File.ReadAllText(keyPath).Trim());
    byte[] manifest = Encoding.UTF8.GetBytes(File.ReadAllText(manifestPath)), signature = new byte[64];
    Ed25519.Sign(seed, 0, manifest, 0, manifest.Length, signature, 0);
    File.WriteAllBytes(outputPath, JsonSerializer.SerializeToUtf8Bytes(new { manifest, signature }));
    return 0;
}
