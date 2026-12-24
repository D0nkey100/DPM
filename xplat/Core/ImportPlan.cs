using System.ComponentModel;

namespace Dpm;

public enum ImportAction { Add, Update, Skip }

/// <summary>One line of the import preview: an account from the file and what will be done with it.</summary>
public class ImportRow : INotifyPropertyChanged
{
    public required Entry Entry { get; init; }
    /// <summary>The vault account with the same site and username but a different password, if any.</summary>
    public Entry? Existing { get; init; }
    public string Status { get; init; } = "NEW";

    public string StatusTip => Status switch
    {
        "CONFLICT" => "The vault already has this site + username with a DIFFERENT password.",
        "TWICE IN FILE" => "This site + username appears more than once in the file with different passwords.",
        "GUESSED" => "No labels or header here, so the columns were guessed. Check that it looks right.",
        _ => "Not in the vault yet.",
    };

    ImportAction _action;
    public ImportAction Action
    {
        get => _action;
        set { _action = value; Changed(nameof(Action)); Changed(nameof(ActionText)); }
    }

    public string ActionText => _action switch
    {
        ImportAction.Add => Status == "NEW" ? "ADD" : "ADD AS NEW",
        ImportAction.Update => "UPDATE OLD",
        _ => "SKIP",
    };

    bool _show;
    public bool Show
    {
        set { _show = value; Entry.Revealed = value; Changed(nameof(VaultPassword)); }
    }

    public string VaultPassword =>
        Existing == null ? "" : "vault has: " + (_show ? Existing.Password : "••••••••");

    /// <summary>ADD -> UPDATE OLD (only when the vault has this account) -> SKIP -> ADD.</summary>
    public void Cycle() => Action = _action switch
    {
        ImportAction.Add => Existing != null ? ImportAction.Update : ImportAction.Skip,
        ImportAction.Update => ImportAction.Skip,
        _ => ImportAction.Add,
    };

    public event PropertyChangedEventHandler? PropertyChanged;
    void Changed(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

/// <summary>Works out what an import file would do to the vault, and does it once the preview is confirmed.</summary>
public static class ImportPlan
{
    /// <summary>Compares the accounts read from a file with the vault. Returns the preview rows and how many exact duplicates were left out.</summary>
    public static (List<ImportRow> Rows, int Duplicates) Build(IEnumerable<Entry> liveAccounts, ImportResult found)
    {
        var live = liveAccounts.ToList();
        foreach (Entry x in found.Entries)
        {
            x.Id = Guid.NewGuid().ToString("N");
            x.Site ??= ""; x.Url ??= ""; x.Username ??= ""; x.Password ??= ""; x.Notes ??= "";
            x.History ??= new();
        }
        // Group vault and file together so "same website" means the same thing on both sides.
        Grouping.Assign(live.Concat(found.Entries));
        var vault = live.ToLookup(Grouping.AccountKey);
        var inFile = new Dictionary<string, HashSet<string>>();
        var rows = new List<ImportRow>();
        int dupes = 0;
        foreach (Entry x in found.Entries)
        {
            string key = Grouping.AccountKey(x);
            bool seenBefore = inFile.TryGetValue(key, out var passwords);
            passwords ??= inFile[key] = new HashSet<string>();
            // Exact duplicate: same account and same password, in the vault or earlier in this file.
            if (vault[key].Any(v => v.Password == x.Password) || !passwords.Add(x.Password)) { dupes++; continue; }
            Entry? existing = vault[key].FirstOrDefault();
            rows.Add(new ImportRow
            {
                Entry = x,
                Existing = existing,
                Status = existing != null ? "CONFLICT" : seenBefore ? "TWICE IN FILE"
                       : found.Guessed.Contains(x) ? "GUESSED" : "NEW",
            });
        }
        return (rows, dupes);
    }

    /// <summary>Carries out the confirmed rows. Everything added carries one time stamp, so the import can be undone as one.</summary>
    public static (int Added, int Updated) Apply(List<Entry> all, List<ImportRow> rows, string sourceName, DateTime stampUtc)
    {
        int added = 0, updated = 0;
        foreach (ImportRow row in rows)
        {
            row.Entry.Revealed = false;
            if (row.Action == ImportAction.Add)
            {
                row.Entry.Imported = stampUtc;
                row.Entry.ImportSource = sourceName;
                all.Add(row.Entry);
                added++;
            }
            else if (row.Action == ImportAction.Update && row.Existing is { } old)
            {
                old.ChangePassword(row.Entry.Password); // the old password moves into its history
                if (old.Url.Length == 0) old.Url = row.Entry.Url;
                if (old.Notes.Length == 0) old.Notes = row.Entry.Notes;
                updated++;
            }
        }
        return (added, updated);
    }
}
