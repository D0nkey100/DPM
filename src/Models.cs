using System.ComponentModel;
using System.Text.Json.Serialization;

namespace Dpm;

public class Entry : INotifyPropertyChanged
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Site { get; set; } = "";
    public string Url { get; set; } = "";
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public string Notes { get; set; } = "";
    public DateTime Updated { get; set; } = DateTime.UtcNow;

    /// <summary>The website this account is listed under (set by Grouping.Assign, never saved).</summary>
    [JsonIgnore]
    public string Group { get; set; } = "";

    bool _revealed;

    [JsonIgnore]
    public bool Revealed
    {
        get => _revealed;
        set { _revealed = value; Changed(nameof(Revealed)); Changed(nameof(PasswordDisplay)); }
    }

    [JsonIgnore]
    public string PasswordDisplay => _revealed ? Password : "••••••••••";

    /// <summary>When this account was added by an import (all accounts of one import share the value).</summary>
    public DateTime? Imported { get; set; }

    /// <summary>The file that import read.</summary>
    public string ImportSource { get; set; } = "";

    /// <summary>Set when the account is in the trash. It is removed for good 30 days later.</summary>
    public DateTime? Deleted { get; set; }

    [JsonIgnore]
    public string DeletedText => Deleted.HasValue ? $"deleted {Deleted.Value.ToLocalTime():yyyy-MM-dd}" : "";

    /// <summary>Earlier passwords of this account, newest first.</summary>
    public List<OldPassword> History { get; set; } = new();

    /// <summary>When the user last confirmed that this password really logs in.</summary>
    public DateTime? Verified { get; set; }

    [JsonIgnore]
    public string VerifiedMark => Verified.HasValue ? "[OK]" : "[ ?]";

    [JsonIgnore]
    public string VerifiedTip => Verified.HasValue
        ? $"You marked this password as working on {Verified.Value.ToLocalTime():yyyy-MM-dd}. Click to clear."
        : "Not confirmed yet. Click after you have logged in with this password and it worked.";

    public void SetVerified(bool worked)
    {
        Verified = worked ? DateTime.UtcNow : null;
        Changed(nameof(VerifiedMark)); Changed(nameof(VerifiedTip));
    }

    /// <summary>Sets a new password and keeps the old one in History.</summary>
    public void ChangePassword(string password)
    {
        if (password == Password) return;
        if (Password.Length > 0)
        {
            History.Insert(0, new OldPassword { Password = Password, Until = DateTime.UtcNow });
            if (History.Count > 10) History.RemoveRange(10, History.Count - 10);
        }
        Password = password;
        Updated = DateTime.UtcNow;
        SetVerified(false);
        Changed(nameof(PasswordDisplay));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    void Changed(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

/// <summary>The accounts one import added that are still in the vault.</summary>
public class ImportBatch
{
    public DateTime When { get; init; }
    public string Source { get; init; } = "";
    public List<Entry> Entries { get; init; } = new();

    public string WhenText => When.ToLocalTime().ToString("yyyy-MM-dd  HH:mm");
    public string CountText => $"{Entries.Count} account(s)";
    public string Sample => string.Join(", ", Entries.Select(e => e.Site).Distinct().Take(4)) + (Entries.Count > 4 ? ", ..." : "");

    /// <summary>
    /// Finds imports among the given accounts. Tagged imports are exact. Imports made before tagging
    /// existed are recognised because an import creates all its accounts within the same moment:
    /// three or more untouched accounts created within seconds of each other count as one import.
    /// </summary>
    public static List<ImportBatch> Find(IEnumerable<Entry> live)
    {
        var all = live.ToList();
        var result = all.Where(e => e.Imported.HasValue)
            .GroupBy(e => e.Imported!.Value)
            .Select(g => new ImportBatch { When = g.Key, Source = g.First().ImportSource, Entries = g.ToList() })
            .ToList();

        var run = new List<Entry>();
        void Close()
        {
            if (run.Count >= 3)
                result.Add(new ImportBatch { When = run[0].Updated, Source = "earlier import", Entries = run.ToList() });
            run.Clear();
        }
        foreach (Entry e in all.Where(e => !e.Imported.HasValue && e.History.Count == 0).OrderBy(e => e.Updated))
        {
            if (run.Count > 0 && e.Updated - run[^1].Updated > TimeSpan.FromSeconds(10)) Close();
            run.Add(e);
        }
        Close();
        return result.OrderByDescending(b => b.When).ToList();
    }
}

/// <summary>One site that is written in more than one way, with the spelling to rename it to.</summary>
public class TidyRow
{
    public bool Apply { get; set; }
    public string Target { get; set; } = "";
    public string Names { get; init; } = "";
    public string Why { get; init; } = "";
    public List<Entry> Entries { get; init; } = new();
    public string CountText => $"{Entries.Count} account(s)";

    /// <summary>
    /// Finds sites whose accounts carry different names. Names that differ only by dashes, spaces, capitals or
    /// punctuation are certain (ticked). Names one typo apart, or sharing a web address, are guesses (not ticked).
    /// </summary>
    public static List<TidyRow> Find(IEnumerable<Entry> live)
    {
        var all = live.ToList();
        Grouping.Assign(all);
        var groups = all.GroupBy(e => e.Group).Select(g => g.ToList()).ToList();

        // Join groups whose names are one typo apart ("roblox" / "roblux").
        var keys = groups.Select(g => Grouping.NameKey(g[0].Group.Split('.')[0])).ToList();
        var parent = Enumerable.Range(0, groups.Count).ToArray();
        int Root(int i) { while (parent[i] != i) i = parent[i] = parent[parent[i]]; return i; }
        var typo = new HashSet<int>();
        for (int a = 0; a < groups.Count; a++)
            for (int b = a + 1; b < groups.Count; b++)
                if (keys[a].Length >= 5 && keys[b].Length >= 5 && Math.Abs(keys[a].Length - keys[b].Length) <= 1
                    && !keys[a].Any(char.IsDigit) && !keys[b].Any(char.IsDigit) && Importer.Typos(keys[a], keys[b]) == 1)
                {
                    parent[Root(b)] = Root(a);
                    typo.Add(a); typo.Add(b);
                }

        var rows = new List<TidyRow>();
        foreach (var cluster in Enumerable.Range(0, groups.Count).GroupBy(Root))
        {
            var entries = cluster.SelectMany(i => groups[i]).ToList();
            var spellings = entries.GroupBy(e => e.Site.Trim()).OrderByDescending(g => g.Count()).ToList();
            if (spellings.Count < 2) continue;
            bool guess = cluster.Any(typo.Contains) || entries.Select(e => Grouping.NameKey(e.Site)).Distinct().Count() > 1;
            // The name to keep: the most used tidy spelling; a capital first letter and a shorter name break ties.
            string target = entries.Select(e => Grouping.CleanName(e.Site)).Where(n => n.Length > 0 && !n.Contains("://"))
                .GroupBy(n => n).OrderByDescending(g => g.Count())
                .ThenByDescending(g => char.IsUpper(g.Key[0])).ThenBy(g => g.Key.Length).ThenBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => g.Key).FirstOrDefault() ?? "";
            if (target.Length == 0) continue;
            rows.Add(new TidyRow
            {
                Apply = !guess,
                Target = target,
                Names = string.Join("   ", spellings.Select(g => $"{g.Key} ({g.Count()})")),
                Why = guess ? (cluster.Any(typo.Contains) ? "guess: the names are one letter apart" : "guess: same web address, different names")
                            : "same name, written differently",
                Entries = entries,
            });
        }
        return rows.OrderByDescending(r => r.Apply).ThenBy(r => r.Target, StringComparer.OrdinalIgnoreCase).ToList();
    }
}

public class OldPassword
{
    public string Password { get; set; } = "";
    public DateTime Until { get; set; }
}

/// <summary>
/// Puts accounts of one website together: mail.google.com, accounts.google.com and google.com
/// all land in "google.com". Accounts without a URL join a site whose name matches, else stand alone.
/// </summary>
public static class Grouping
{
    static readonly HashSet<string> SecondLevel = new() { "co", "com", "org", "net", "gov", "ac", "edu" };

    public static string Domain(string url)
    {
        url = url.Trim();
        if (url.Length == 0) return "";
        string s = url.Contains("://") ? url : "https://" + url;
        if (!Uri.TryCreate(s, UriKind.Absolute, out Uri? u) || u.Host.Length == 0) return "";
        string host = u.Host.ToLowerInvariant();
        if (u.HostNameType != UriHostNameType.Dns) return host;
        string[] p = host.Split('.');
        if (p.Length <= 2) return host;
        int take = p[^1].Length == 2 && SecondLevel.Contains(p[^2]) ? 3 : 2; // e.g. bbc.co.uk
        return string.Join('.', p[^take..]);
    }

    /// <summary>Two entries are "the same account" when they share a website group and a username.</summary>
    public static string AccountKey(Entry x) =>
        x.Group + "\u0001" + (x.Username.Trim().Length > 0 ? x.Username.Trim().ToLowerInvariant()
                                                           : "\u0002" + x.Site.Trim().ToLowerInvariant());

    /// <summary>A site name without a list marker in front or ":" / "-" hanging off the end: "-facebook" -> "facebook".</summary>
    public static string CleanName(string site) => site.Trim().TrimStart('-', '–', '—', '•', '*', '>', ' ').TrimEnd(' ', ':', '-', '–', '—');

    /// <summary>What a site name boils down to: letters and digits only, lower case. "-Face Book:" -> "facebook".</summary>
    public static string NameKey(string site) => new string(site.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

    public static void Assign(IEnumerable<Entry> entries)
    {
        var list = entries.ToList();
        var byFirstLabel = new Dictionary<string, string>();
        foreach (Entry e in list)
        {
            string d = Domain(e.Url);
            if (d.Length == 0 && e.Site.Contains('.') && !e.Site.Trim().Contains(' ')) d = Domain(e.Site);
            e.Group = d;
            if (d.Length > 0) byFirstLabel.TryAdd(NameKey(d.Split('.')[0]), d);
        }
        // Names without an address: "-facebook", "Facebook" and "face book" are one group.
        var byName = new Dictionary<string, string>();
        foreach (Entry e in list.Where(e => e.Group.Length == 0))
        {
            string key = NameKey(e.Site);
            if (key.Length == 0) { e.Group = e.Site.Trim().Length > 0 ? e.Site.Trim().ToLowerInvariant() : "(unnamed)"; continue; }
            if (byFirstLabel.TryGetValue(key, out string? d)) { e.Group = d; continue; }
            if (!byName.TryGetValue(key, out string? shown)) byName[key] = shown = CleanName(e.Site).ToLowerInvariant();
            e.Group = shown;
        }
    }
}

public class Settings
{
    /// <summary>How solid the panels are unless the user changes it.</summary>
    public const double DefaultPanel = 0xC8 / 255.0;

    public bool FoldGroups { get; set; }
    /// <summary>Optional second folder (another drive) that also receives the daily encrypted backup.</summary>
    public string ExtraBackupDir { get; set; } = "";
    public string KeyPath { get; set; } = @"F:\dpm-key.txt";
    /// <summary>Name of the copy of the background inside the data folder ("" = no copy was made).</summary>
    public string BackgroundFile { get; set; } = "";
    /// <summary>Where the background came from. Used directly when there is no copy (large videos).</summary>
    public string BackgroundSource { get; set; } = "";
    /// <summary>Name of a still frame of a video / GIF background inside the data folder: what the lock screen shows.</summary>
    public string BackgroundStill { get; set; } = "";
    /// <summary>Backgrounds the user moved off-centre, newest last (a picture keeps its framing when it comes round again).</summary>
    public List<BgPosition>? BackgroundPositions { get; set; }
    /// <summary>True = show the whole picture (bands at the sides), false = fill the window (crop).</summary>
    public bool BackgroundWhole { get; set; }
    /// <summary>Frame pictures the user has not moved on the face (or the upper part of tall ones) instead of the centre.</summary>
    public bool AutoFrame { get; set; } = true;
    /// <summary>Seconds between automatic background changes; 0 = slideshow off.</summary>
    public int SlideshowSeconds { get; set; }
    /// <summary>The single folder older versions had. Still read, and written as the first of BackgroundFolders.</summary>
    public string BackgroundFolder { get; set; } = "";
    /// <summary>Folders that "random background" and the background browser use. Null = settings from an older version.</summary>
    public List<string>? BackgroundFolders { get; set; }
    public bool ShuffleBackground { get; set; }
    /// <summary>Keep the app's windows out of screenshots, recordings and screen sharing.</summary>
    public bool HideFromCapture { get; set; } = true;
    /// <summary>The ffmpeg.exe the user confirmed, and its SHA-256. It is only run while the hash still matches.</summary>
    public string FfmpegPath { get; set; } = "";
    public string FfmpegSha256 { get; set; } = "";
    public string Theme { get; set; } = "";
    public double Dim { get; set; } = 0.6;
    /// <summary>How solid the panels over the background picture are: 0 = see-through, 1 = solid.</summary>
    public double PanelOpacity { get; set; } = DefaultPanel;
    public int GenLength { get; set; } = 20;
    public bool GenLower { get; set; } = true;
    public bool GenUpper { get; set; } = true;
    public bool GenDigits { get; set; } = true;
    public bool GenSymbols { get; set; } = true;
}

/// <summary>Where the user moved one background to (0..1 across the part that does not fit; 0.5 = centred).</summary>
public class BgPosition
{
    public string Path { get; set; } = "";
    public double X { get; set; } = 0.5;
    public double Y { get; set; } = 0.5;
    /// <summary>
    /// True = not placed by the user: X and Y are then where a face was found in the picture (0..1 of its
    /// width and height), or -1 when none was found. A placement by hand always replaces such an entry.
    /// </summary>
    public bool Auto { get; set; }
}
