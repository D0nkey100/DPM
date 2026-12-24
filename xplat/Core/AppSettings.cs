using System.Text.Json;

namespace Dpm;

/// <summary>Reading and writing settings.json (the same file and fields as the Windows version).</summary>
public static class AppSettings
{
    /// <summary>
    /// settings.json sits unencrypted beside the vault, so anything in it may have been edited by someone
    /// else, or written by the Windows version with Windows paths. Everything is checked before use.
    /// </summary>
    public static Settings Load(string path)
    {
        Settings s;
        try
        {
            s = File.Exists(path) && new FileInfo(path).Length < 4 * 1024 * 1024
                ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(path)) ?? new()
                : new();
        }
        catch { s = new(); }
        return Validate(s);
    }

    public static Settings Validate(Settings s)
    {
        Settings fresh = new();
        // No key file is assumed: the Windows default (a drive letter) means nothing here, and no drive is
        // touched before the user has pointed at a file.
        s.KeyPath = s.KeyPath == fresh.KeyPath ? "" : CleanPath(s.KeyPath);
        s.ExtraBackupDir = CleanPath(s.ExtraBackupDir);
        s.Theme = s.Theme is { Length: <= 64 } t ? t : "";
        s.GenLength = Math.Clamp(s.GenLength, 8, 64);
        if (double.IsNaN(s.Dim) || double.IsInfinity(s.Dim)) s.Dim = fresh.Dim;
        s.Dim = Math.Clamp(s.Dim, 0, 0.95);
        if (double.IsNaN(s.PanelOpacity) || double.IsInfinity(s.PanelOpacity)) s.PanelOpacity = Settings.DefaultPanel;
        s.PanelOpacity = Math.Clamp(s.PanelOpacity, 0, 1);
        // Fields only the Windows version uses are kept as they are (so a shared data folder keeps working there),
        // but never left null.
        s.BackgroundFile ??= "";
        s.BackgroundSource ??= "";
        s.BackgroundStill ??= "";
        s.BackgroundFolder ??= "";
        s.FfmpegPath ??= "";
        s.FfmpegSha256 ??= "";
        s.BackgroundPositions?.RemoveAll(p => p == null || string.IsNullOrEmpty(p.Path));
        s.BackgroundFolders?.RemoveAll(f => f == null);
        return s;
    }

    /// <summary>A full local path of this system, or "" for anything else (null, relative, control characters, far too long).</summary>
    public static string CleanPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 1024 || path.Any(char.IsControl)) return "";
        path = path.Trim();
        try
        {
            if (!Path.IsPathFullyQualified(path)) return "";
            if (OperatingSystem.IsWindows() && (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal)))
                return ""; // no network shares: a setting must not make DPM contact another computer
            return path;
        }
        catch { return ""; }
    }

    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static void Save(string path, Settings s)
    {
        try
        {
            if (Path.GetDirectoryName(path) is { Length: > 0 } dir) Secure.Dir(dir);
            Secure.WriteText(path, JsonSerializer.Serialize(s, Indented));
        }
        catch { /* settings are cosmetic; never block on them */ }
    }
}
