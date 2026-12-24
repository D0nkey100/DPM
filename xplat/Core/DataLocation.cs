namespace Dpm;

public enum OsKind { Windows, MacOS, Linux }

/// <summary>Decides where vault.dpm, settings.json and the backups live.</summary>
public static class DataLocation
{
    /// <summary>
    /// The rule, without touching the disk (so it can be tested with made-up inputs):
    /// a "data" folder beside the program is always used; a program folder that can be written to is used
    /// too (portable, like the Windows version) unless DPM_PORTABLE is "0". Otherwise the per-user place of
    /// the system: ~/Library/Application Support/DPM on macOS, $XDG_DATA_HOME/dpm (default ~/.local/share/dpm)
    /// on Linux, %APPDATA%\DPM on Windows. Two cases are never portable: a program inside a macOS .app bundle,
    /// and a copy put in place by install.sh (which leaves a file named ".dpm-installed" beside the program).
    /// </summary>
    public static string Choose(OsKind os, string exeDir, bool dataFolderExists, bool exeDirWritable,
                                string? portableEnv, string? home, string? xdgDataHome, string? appData, bool installed = false)
    {
        char sep = os == OsKind.Windows ? '\\' : '/';
        string Join(string a, params string[] rest) => rest.Aggregate(a.TrimEnd('/', '\\'), (p, r) => p + sep + r);

        bool inBundle = os == OsKind.MacOS && (exeDir.TrimEnd('/') + "/").Contains(".app/Contents/", StringComparison.Ordinal);
        bool portable = !inBundle && !installed && (dataFolderExists || (exeDirWritable && portableEnv != "0"));
        if (portable) return Join(exeDir, "data");

        switch (os)
        {
            case OsKind.MacOS when !string.IsNullOrEmpty(home):
                return Join(home, "Library", "Application Support", "DPM");
            case OsKind.Linux:
                // The XDG rule: a value that is not an absolute path is ignored.
                if (!string.IsNullOrEmpty(xdgDataHome) && xdgDataHome.StartsWith('/')) return Join(xdgDataHome, "dpm");
                if (!string.IsNullOrEmpty(home)) return Join(home, ".local", "share", "dpm");
                break;
            case OsKind.Windows when !string.IsNullOrEmpty(appData):
                return Join(appData, "DPM");
        }
        return Join(exeDir, "data"); // no home folder known: nothing better than beside the program
    }

    public static OsKind CurrentOs =>
        OperatingSystem.IsWindows() ? OsKind.Windows : OperatingSystem.IsMacOS() ? OsKind.MacOS : OsKind.Linux;

    /// <summary>The data folder for this run.</summary>
    public static string Find()
    {
        string exeDir = AppContext.BaseDirectory;
        bool exists = false, writable = false, installed = false;
        try { exists = Directory.Exists(Path.Combine(exeDir, "data")); } catch { }
        try { installed = System.IO.File.Exists(Path.Combine(exeDir, InstalledMarker)); } catch { }
        if (!exists) writable = CanWrite(exeDir);
        return Choose(CurrentOs, exeDir, exists, writable,
            Environment.GetEnvironmentVariable("DPM_PORTABLE"),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetEnvironmentVariable("XDG_DATA_HOME"),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), installed);
    }

    /// <summary>install.sh writes this file beside the program: an installed copy keeps its data in the per-user place.</summary>
    public const string InstalledMarker = ".dpm-installed";

    static bool CanWrite(string dir)
    {
        try
        {
            string probe = Path.Combine(dir, ".dpm-write-test-" + Guid.NewGuid().ToString("N"));
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
            return true;
        }
        catch { return false; }
    }
}

/// <summary>Keeps DPM's files readable by their owner only on Linux and macOS (no effect on Windows).</summary>
public static class Secure
{
    const UnixFileMode OwnerOnlyFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    const UnixFileMode OwnerOnlyDir = OwnerOnlyFile | UnixFileMode.UserExecute;

    /// <summary>Creates the folder if needed and sets it to 0700. Errors creating it are thrown; a refused chmod is not.</summary>
    public static void Dir(string path)
    {
        if (OperatingSystem.IsWindows()) { Directory.CreateDirectory(path); return; }
        if (!Directory.Exists(path)) Directory.CreateDirectory(path, OwnerOnlyDir);
        try { System.IO.File.SetUnixFileMode(path, OwnerOnlyDir); } catch { /* e.g. a FAT drive: no permissions to set */ }
    }

    /// <summary>Sets an existing file to 0600.</summary>
    public static void File(string path)
    {
        if (OperatingSystem.IsWindows()) return;
        try { if (System.IO.File.Exists(path)) System.IO.File.SetUnixFileMode(path, OwnerOnlyFile); } catch { }
    }

    /// <summary>Writes a text file that is 0600 from the moment it exists.</summary>
    public static void WriteText(string path, string text, System.Text.Encoding? encoding = null)
    {
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = OwnerOnlyFile;
        using var fs = new FileStream(path, options);
        using var w = new StreamWriter(fs, encoding ?? new System.Text.UTF8Encoding(false));
        w.Write(text);
        w.Flush();
        if (!OperatingSystem.IsWindows()) File(path); // an existing file keeps its old mode otherwise
    }
}
