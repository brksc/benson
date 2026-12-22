using System.ComponentModel;
using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Benson.Core.Networking;

namespace Benson.Core.Updates;

/// <summary>What the app has to do about an earlier update when it starts.</summary>
public enum UpdateStartAction
{
    Continue,
    /// <summary>The old version has to come back: exit, and let the helper call <see cref="UpdateInstaller.TakeBack"/>.</summary>
    TakeBack,
    /// <summary>An update is being installed right now. It starts Benson when it is done.</summary>
    ExitAndWait
}

/// <summary>
/// The files of an update: a downloaded release waiting to be installed, the swap, and the way back.
///
/// Everything lives in ".update" inside the install folder, so files only ever move within one disk, and a folder that
/// Benson may not write to is found out before anything is downloaded. Files are swapped one at a time (never whole
/// folders) because Windows lets a program that is running be renamed, but not a folder it runs from. The program file
/// goes last, and a journal is written first, so a crash or a power cut at any point can be undone at the next start.
/// </summary>
public sealed class UpdateInstaller
{
    public const string WorkFolderName = ".update";
    /// <summary>Starts of a new version that may end without it reporting itself healthy before the old one comes back.</summary>
    public const int MaxUnconfirmedStarts = 2;
    private const string OldPrefix = "old-";
    private const long MaxUnpackedBytes = 4L * 1024 * 1024 * 1024;

    private readonly string _install;
    private readonly bool _windows;

    public UpdateInstaller(string installFolder, bool windows)
    {
        _install = Path.GetFullPath(installFolder).TrimEnd(Path.DirectorySeparatorChar);
        _windows = windows;
        WorkFolder = Path.Combine(_install, WorkFolderName);
    }

    public string InstallFolder => _install;
    public string WorkFolder { get; }
    public string ExecutablePath => Path.Combine(_install, ExecutableName);
    /// <summary>A copy of the installed program that does the swap while the real one is closed.</summary>
    public string HelperPath => Path.Combine(WorkFolder, "helper", ExecutableName);
    public string DownloadPath => Path.Combine(WorkFolder, "download.part");
    private string ExecutableName => InstallLocation.ExecutableName(_windows);
    private string ArchivePath => Path.Combine(WorkFolder, "archive");
    private string ManifestPath => Path.Combine(WorkFolder, "manifest.json");
    private string NewFolder => Path.Combine(WorkFolder, "new");
    private string TrashFolder => Path.Combine(WorkFolder, "trash");
    private string JournalPath => Path.Combine(WorkFolder, "journal.json");
    private string FailedPath => Path.Combine(WorkFolder, "failed-version");
    private string LockPath => Path.Combine(WorkFolder, "lock");
    private string RelaunchPath => Path.Combine(WorkFolder, "relaunch");

    // ---------------- the download ----------------

    /// <summary>Creates the folder everything waits in.</summary>
    public void CreateWorkFolder()
    {
        var folder = Directory.CreateDirectory(WorkFolder);
        if (_windows && OperatingSystem.IsWindows()) folder.Attributes |= FileAttributes.Hidden;
    }

    /// <summary>
    /// Keeps a finished download with its signed manifest, and a copy of the running program to install it with. The
    /// manifest goes last: without it there is no update waiting.
    /// </summary>
    public void Stage(byte[] manifestFile, string runningExecutable)
    {
        TryDelete(ManifestPath);
        File.Move(DownloadPath, ArchivePath, overwrite: true);
        Directory.CreateDirectory(Path.GetDirectoryName(HelperPath)!);
        File.Copy(runningExecutable, HelperPath, overwrite: true);
        WriteDurably(ManifestPath, manifestFile);
    }

    /// <summary>The version waiting to be installed, or null. A file that does not verify is thrown away.</summary>
    public UpdateManifest? Waiting(byte[] publicKey, string currentVersion)
    {
        if (!File.Exists(ManifestPath)) return null;
        try
        {
            var manifest = UpdateManifest.Verify(File.ReadAllBytes(ManifestPath), publicKey);
            if (UpdateChecker.IsNewerVersion(manifest.Version, currentVersion) && File.Exists(ArchivePath) && File.Exists(HelperPath)
                && !IsFailedVersion(manifest.Version))
                return manifest;
        }
        catch (Exception ex) when (ex is UpdateRefusedException or IOException or UnauthorizedAccessException)
        {
        }
        Discard();
        return null;
    }

    /// <summary>Throws the waiting download away.</summary>
    public void Discard()
    {
        TryDelete(ManifestPath);
        TryDelete(ArchivePath);
        TryDelete(DownloadPath);
        TryDeleteFolder(NewFolder);
    }

    // ---------------- checking and unpacking ----------------

    /// <summary>
    /// Checks the waiting update from the beginning (signature, version, size, hash) and unpacks it. This runs right
    /// before every swap, so nothing that happened to the files since the download can get past it.
    /// </summary>
    /// <returns>The version that is ready to be swapped in.</returns>
    /// <exception cref="UpdateRefusedException">It failed a check. Nothing was unpacked.</exception>
    public string Prepare(byte[] publicKey, string currentVersion, string platform)
    {
        if (!File.Exists(ManifestPath) || !File.Exists(ArchivePath)) throw new UpdateRefusedException("No update is waiting.");
        var manifest = UpdateManifest.Verify(File.ReadAllBytes(ManifestPath), publicKey);
        if (!UpdateChecker.IsNewerVersion(manifest.Version, currentVersion))
            throw new UpdateRefusedException($"{manifest.Version} is not newer than {currentVersion}.");
        var file = manifest.FileFor(platform) ?? throw new UpdateRefusedException($"The update has no file for {platform}.");

        TryDeleteFolder(NewFolder);
        Directory.CreateDirectory(NewFolder);
        // Open once, without letting anyone else write, so the bytes that are hashed are the bytes that are unpacked.
        using (var archive = new FileStream(ArchivePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (archive.Length != file.Size) throw new UpdateRefusedException("The download has the wrong size.");
            if (!IsHash(SHA256.HashData(archive), file.Sha256)) throw new UpdateRefusedException("The download has the wrong hash.");
            archive.Position = 0;
            if (file.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) UnpackZip(archive);
            else UnpackTarGz(archive);
        }
        DropWrapperFolder();
        if (!File.Exists(Path.Combine(NewFolder, ExecutableName))) throw new UpdateRefusedException($"The download has no {ExecutableName}.");
        return manifest.Version;
    }

    /// <summary>The unpacked new program, for trying it out before anything is swapped.</summary>
    public string PreparedExecutable => Path.Combine(NewFolder, ExecutableName);

    public static bool IsHash(byte[] hash, string expectedHex) =>
        string.Equals(Convert.ToHexString(hash), expectedHex, StringComparison.OrdinalIgnoreCase);

    private void UnpackZip(Stream archive)
    {
        using var zip = new ZipArchive(archive, ZipArchiveMode.Read, leaveOpen: true);
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            string name = entry.FullName.Replace('\\', '/');
            if (name.EndsWith('/')) continue;
            total += entry.Length;
            using var from = entry.Open();
            WriteUnpacked(name, from, total, mode: null);
        }
    }

    private void UnpackTarGz(Stream archive)
    {
        using var gzip = new GZipStream(archive, CompressionMode.Decompress, leaveOpen: true);
        using var tar = new TarReader(gzip);
        long total = 0;
        while (tar.GetNextEntry() is { } entry)
        {
            switch (entry.EntryType)
            {
                case TarEntryType.Directory or TarEntryType.GlobalExtendedAttributes:
                    continue;
                case TarEntryType.RegularFile or TarEntryType.V7RegularFile:
                    total += entry.Length;
                    WriteUnpacked(entry.Name, entry.DataStream ?? Stream.Null, total, entry.Mode);
                    break;
                default:
                    throw new UpdateRefusedException($"The download holds something other than files ({entry.EntryType}).");
            }
        }
    }

    private void WriteUnpacked(string name, Stream from, long total, UnixFileMode? mode)
    {
        if (total > MaxUnpackedBytes) throw new UpdateRefusedException("The download unpacks to too much.");
        string target = Path.GetFullPath(Path.Combine(NewFolder, name));
        if (!target.StartsWith(NewFolder + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new UpdateRefusedException("The download holds a file outside its folder.");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        using (var to = new FileStream(target, FileMode.CreateNew, FileAccess.Write))
        {
            from.CopyTo(to);
            // The swap only renames this file, so its contents have to be on the disk before that.
            to.Flush(flushToDisk: true);
        }
        if (mode is { } m && !OperatingSystem.IsWindows())
            File.SetUnixFileMode(target, m & (UnixFileMode)0b111_111_111);
    }

    /// <summary>The Linux archive holds one folder with everything in it; the Windows one has no such folder.</summary>
    private void DropWrapperFolder()
    {
        if (Directory.GetFiles(NewFolder).Length > 0 || Directory.GetDirectories(NewFolder) is not [var only]) return;
        string aside = Path.Combine(WorkFolder, "unwrapped");
        TryDeleteFolder(aside);
        Directory.Move(only, aside);
        Directory.Delete(NewFolder);
        Directory.Move(aside, NewFolder);
    }

    // ---------------- the swap ----------------

    /// <summary>
    /// Puts the unpacked version in place and keeps the files it replaces. If anything goes wrong the old version is
    /// back before this throws. Files that Benson did not ship are never touched.
    /// </summary>
    public void Swap(string from, string to)
    {
        var journal = new Journal { From = from, To = to, Phase = Journal.Swapping };
        foreach (string path in Directory.EnumerateFiles(NewFolder, "*", SearchOption.AllDirectories))
        {
            string name = Path.GetRelativePath(NewFolder, path);
            bool replaces = File.Exists(Path.Combine(_install, name));
            // The installed copy on Linux does not keep the archive's install script.
            if (name == "install.sh" && !replaces) continue;
            (replaces ? journal.Replaced : journal.Added).Add(name);
        }
        // Only the first path part matters: nothing may land in the folder the swap itself works from.
        if (journal.Replaced.Concat(journal.Added).Any(n => n.Split(Path.DirectorySeparatorChar)[0] == WorkFolderName))
            throw new UpdateRefusedException("The download holds a file that is not part of the app.");

        CleanUp();
        string old = Path.Combine(WorkFolder, journal.Kept);
        Directory.CreateDirectory(old);
        Save(journal);
        try
        {
            foreach (string name in journal.Added.Concat(journal.Replaced).OrderBy(n => n == ExecutableName))
            {
                string target = Path.Combine(_install, name);
                if (journal.Replaced.Contains(name)) Keep(target, Path.Combine(old, name));
                Replace(Path.Combine(NewFolder, name), target);
            }
            journal.Phase = Journal.AwaitingStart;
            Save(journal);
        }
        catch
        {
            Rollback();
            throw;
        }
    }

    /// <summary>Puts the replaced files back. Safe to repeat, and safe after a swap that stopped anywhere.</summary>
    /// <returns>False when no swap was under way.</returns>
    public bool Rollback()
    {
        if (Load() is not { } journal) return false;
        if (journal.Phase != Journal.Swapping)
        {
            journal.Phase = Journal.Swapping;
            Save(journal);
        }
        foreach (string name in journal.Added) MoveAside(Path.Combine(_install, name));
        foreach (string name in journal.Replaced.OrderBy(n => n == ExecutableName))
        {
            string kept = Path.Combine(WorkFolder, journal.Kept, name);
            if (!File.Exists(kept)) continue;
            Replace(kept, Path.Combine(_install, name));
        }
        TryDelete(JournalPath);
        CleanUp();
        return true;
    }

    /// <summary>Does what <see cref="UpdateStartAction.TakeBack"/> asked for.</summary>
    public bool TakeBack() => Load() is { Phase: Journal.AwaitingStart } ? RollbackFailedVersion() : Rollback();

    /// <summary>Rolls back a version that did not start, and never tries that version again.</summary>
    public bool RollbackFailedVersion()
    {
        if (Load() is not { } journal) return false;
        MarkFailed(journal.To);
        Discard();
        return Rollback();
    }

    /// <summary>The new version runs well: the old files can go.</summary>
    public void Confirm()
    {
        if (Load() is not { Phase: Journal.AwaitingStart }) return;
        TryDelete(JournalPath);
        TryDelete(FailedPath);
        Discard();
        CleanUp();
    }

    /// <summary>True once the new version has called <see cref="Confirm"/>, or nothing was swapped.</summary>
    public bool IsConfirmed => !File.Exists(JournalPath);

    /// <summary>
    /// Deals with an update that was cut short. Called first thing when the app starts, before it opens anything.
    /// </summary>
    public UpdateStartAction OnStart(string runningVersion)
    {
        if (!Directory.Exists(WorkFolder)) return UpdateStartAction.Continue;
        if (IsLockedByAnother())
        {
            try { File.WriteAllBytes(RelaunchPath, []); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return UpdateStartAction.ExitAndWait;
        }
        TryDelete(RelaunchPath);
        if (Load() is not { } journal)
        {
            // A journal that cannot be read may still need the old files.
            if (!File.Exists(JournalPath)) CleanUp();
            return UpdateStartAction.Continue;
        }
        if (journal.Phase == Journal.Swapping)
        {
            // A program can put other files back, but not its own: it still reads itself while it runs.
            if (!IsSameVersion(runningVersion, journal.From)) return UpdateStartAction.TakeBack;
            Rollback();
            return UpdateStartAction.Continue;
        }
        if (!IsSameVersion(runningVersion, journal.To))
        {
            // Someone replaced the app by hand since. Their copy stays.
            TryDelete(JournalPath);
            Discard();
            CleanUp();
            return UpdateStartAction.Continue;
        }
        if (journal.Starts >= MaxUnconfirmedStarts) return UpdateStartAction.TakeBack;
        journal.Starts++;
        Save(journal);
        return UpdateStartAction.Continue;
    }

    // ---------------- small things ----------------

    /// <summary>
    /// Whether another process runs from this install, such as the MCP server that an editor started and keeps open. A
    /// Benson that runs keeps reading its own program file, so replacing it would break that process.
    /// </summary>
    /// <param name="except">Benson itself, for the helper that waits for it to quit.</param>
    public bool IsUsedByAnother(int except = 0)
    {
        var comparison = _windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ExecutableName)))
        {
            using (process)
            {
                if (process.Id == Environment.ProcessId || process.Id == except) continue;
                try
                {
                    if (string.Equals(process.MainModule?.FileName, ExecutablePath, comparison)) return true;
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    // It just ended, or it belongs to someone else.
                }
            }
        }
        return false;
    }

    public void MarkFailed(string version)
    {
        try { File.WriteAllText(FailedPath, version); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>A version that was tried here and did not start. A later one is tried again.</summary>
    public bool IsFailedVersion(string version)
    {
        try { return File.Exists(FailedPath) && IsSameVersion(File.ReadAllText(FailedPath).Trim(), version); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Held for as long as files are being swapped. Null when another process holds it.</summary>
    public IDisposable? TryLock()
    {
        try { return new FileStream(LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Only a lock that is really held counts: in a folder that became read-only, Benson still has to start.</summary>
    private bool IsLockedByAnother()
    {
        try
        {
            using var file = new FileStream(LockPath, FileMode.Open, FileAccess.Read, FileShare.None);
            return false;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException) { return false; }
        catch (IOException) { return true; }
    }

    /// <summary>Whether the user started Benson during the swap. Asking clears it.</summary>
    public bool TakeRelaunchRequest()
    {
        if (!File.Exists(RelaunchPath)) return false;
        TryDelete(RelaunchPath);
        return true;
    }

    public static bool IsSameVersion(string a, string b) =>
        UpdateChecker.ParseVersion(a, allowSuffix: true) is not null
        && UpdateChecker.ParseVersion(b, allowSuffix: true) is not null
        && !UpdateChecker.IsNewerVersion(WithoutSuffix(a), b)
        && !UpdateChecker.IsNewerVersion(WithoutSuffix(b), a);

    private static string WithoutSuffix(string version) => version.Split('-', '+')[0];

    private void CleanUp()
    {
        foreach (string old in Directory.GetDirectories(WorkFolder, OldPrefix + "*")) TryDeleteFolder(old);
        TryDeleteFolder(TrashFolder);
        // The helper still reads its own file while it runs. The next start of Benson deletes it.
        if (!File.Exists(ManifestPath) && Environment.ProcessPath != HelperPath) TryDeleteFolder(Path.GetDirectoryName(HelperPath)!);
    }

    private void Move(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        Retry(() => File.Move(from, to, overwrite: true));
    }

    /// <summary>
    /// Keeps the file that is about to be replaced. As a second name for the same file where the disk can do that, so that
    /// the app is never without its program file, not even if the computer stops right here.
    /// </summary>
    private void Keep(string path, string kept)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(kept)!);
        if (!HardLink.TryCreate(path, kept)) Move(path, kept);
    }

    /// <summary>Puts a file in place of another in one step, or in two on Windows when a running program uses the old one.</summary>
    private void Replace(string from, string to)
    {
        if (!OperatingSystem.IsWindows())
        {
            Move(from, to);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        for (int attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                File.Move(from, to, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && ex is not FileNotFoundException)
            {
                Thread.Sleep(250);
            }
        }
        MoveAside(to);
        Move(from, to);
    }

    /// <summary>Gets a file out of the way. One that is in use cannot be deleted on Windows, but it can be moved.</summary>
    private void MoveAside(string path)
    {
        if (!File.Exists(path)) return;
        Directory.CreateDirectory(TrashFolder);
        Retry(() => File.Move(path, Path.Combine(TrashFolder, Guid.NewGuid().ToString("N"))));
    }

    /// <summary>Virus scanners hold new files open for a moment on Windows.</summary>
    private static void Retry(Action action)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception ex) when (attempt < 20 && OperatingSystem.IsWindows() && ex is IOException or UnauthorizedAccessException && ex is not FileNotFoundException)
            {
                Thread.Sleep(250);
            }
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void TryDeleteFolder(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private sealed class Journal
    {
        public const string Swapping = "swapping";
        public const string AwaitingStart = "awaiting-start";

        public string Phase { get; set; } = Swapping;
        public string From { get; set; } = string.Empty;
        public string To { get; set; } = string.Empty;
        public int Starts { get; set; }
        /// <summary>
        /// The folder with the replaced files. Every swap has its own: on Windows a program that still runs from an
        /// earlier one (an MCP server, say) keeps that folder from being deleted, and its files must never come back.
        /// </summary>
        public string Kept { get; set; } = OldPrefix + Guid.NewGuid().ToString("N");
        public List<string> Replaced { get; set; } = [];
        public List<string> Added { get; set; } = [];
    }

    private void Save(Journal journal) => WriteDurably(JournalPath, JsonSerializer.SerializeToUtf8Bytes(journal));

    private Journal? Load()
    {
        try { return File.Exists(JournalPath) ? JsonSerializer.Deserialize<Journal>(File.ReadAllBytes(JournalPath)) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private static void WriteDurably(string path, byte[] bytes)
    {
        string temp = path + ".tmp";
        using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write))
        {
            file.Write(bytes);
            file.Flush(flushToDisk: true);
        }
        Retry(() => File.Move(temp, path, overwrite: true));
    }
}

/// <summary>A second name for a file. .NET has no call for it.</summary>
public static class HardLink
{
    public static bool TryCreate(string path, string link)
    {
        try { return OperatingSystem.IsWindows() ? CreateHardLinkW(link, path, IntPtr.Zero) : LinkFile(path, link) == 0; }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string link, string path, IntPtr security);

    [DllImport("libc", EntryPoint = "link", SetLastError = true)]
    private static extern int LinkFile([MarshalAs(UnmanagedType.LPUTF8Str)] string path, [MarshalAs(UnmanagedType.LPUTF8Str)] string link);
}
