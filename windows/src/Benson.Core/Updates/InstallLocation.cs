namespace Benson.Core.Updates;

/// <summary>Whether this copy of Benson sits in a folder that it may replace itself in.</summary>
public static class InstallLocation
{
    private static readonly string[] LinuxPackageRoots = ["/usr/", "/nix/", "/gnu/", "/snap/", "/app/", "/var/lib/"];
    private static readonly string[] WindowsPackageFolders = ["\\windowsapps\\", "\\scoop\\apps\\", "\\winget\\packages\\", "\\chocolatey\\"];

    public static string ExecutableName(bool windows) => windows ? "Benson.exe" : "Benson";

    /// <summary>
    /// Why this copy cannot update itself, or null when it can. Copies that a package manager looks after are left
    /// to it: replacing their files would break its records.
    /// </summary>
    public static string? WhyNot(string? executable, bool windows, bool isSingleFile, Func<string, string?> environment, Func<string, bool> canWrite)
    {
        if (string.IsNullOrEmpty(executable) || !isSingleFile) return "it is a development build";
        string name = executable[(executable.LastIndexOfAny(windows ? ['\\', '/'] : ['/']) + 1)..];
        if (!string.Equals(name, ExecutableName(windows), windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            return "its program file was renamed";

        if (windows)
        {
            string path = executable.Replace('/', '\\').ToLowerInvariant();
            if (WindowsPackageFolders.Any(path.Contains)) return "a package manager installed it";
        }
        else
        {
            if (new[] { "APPIMAGE", "FLATPAK_ID", "SNAP" }.Any(v => !string.IsNullOrEmpty(environment(v)))) return "a package manager installed it";
            if (LinuxPackageRoots.Any(r => executable.StartsWith(r, StringComparison.Ordinal)) && !executable.StartsWith("/usr/local/", StringComparison.Ordinal))
                return "a package manager installed it";
        }

        string folder = executable[..^(name.Length + 1)];
        return canWrite(folder) ? null : "its folder is read-only";
    }

    /// <summary>Whether files can be created in a folder, by creating one.</summary>
    public static bool CanWrite(string folder)
    {
        try
        {
            string work = Path.Combine(folder, UpdateInstaller.WorkFolderName);
            Directory.CreateDirectory(work);
            string probe = Path.Combine(folder, $".update-probe-{Guid.NewGuid():N}");
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
