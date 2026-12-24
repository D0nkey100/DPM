namespace Dpm;

public class HealthRow
{
    public required string Tag { get; init; }
    public required Entry Entry { get; init; }
    public string Detail { get; init; } = "";
    public int Rank { get; init; }
}

public class HealthReport
{
    public List<HealthRow> Rows { get; } = new();
    /// <summary>Entries that are exact copies of another one and can go to the trash.</summary>
    public List<Entry> ExtraDuplicates { get; } = new();
    public int Checked { get; set; }
}

/// <summary>Looks through the vault for weak, reused, duplicated and stale passwords. Entries need Group set.</summary>
public static class Health
{
    static readonly HashSet<string> Common = new(StringComparer.OrdinalIgnoreCase)
    {
        "password", "passwort", "123456", "12345678", "123456789", "1234567890", "qwerty", "qwertyuiop", "abc123",
        "111111", "000000", "letmein", "iloveyou", "admin", "welcome", "monkey", "dragon", "football", "baseball",
        "sunshine", "princess", "master", "login", "starwars", "trustno1", "shadow", "superman", "michael", "hunter",
        "asdfgh", "asdfghjkl", "zxcvbnm", "1q2w3e4r", "1qaz2wsx", "qazwsx", "passw0rd", "p@ssw0rd", "changeme",
        "secret", "test", "guest", "root", "pokemon", "minecraft", "computer", "internet", "killer", "batman",
    };

    static readonly char[] Tail = "0123456789!?.@#$*_-".ToCharArray();

    /// <summary>Why a password is easy to guess, or null if it looks fine. This is an estimate, not a guarantee.</summary>
    public static string? Weakness(Entry e)
    {
        string p = e.Password;
        if (p.Length == 0) return null;
        if (p.Length < 8) return $"only {p.Length} characters long";
        if (Common.Contains(p) || Common.Contains(p.TrimEnd(Tail))) return "a very common password";
        if (p.Distinct().Count() <= 2) return "the same character repeated";
        string user = e.Username.Split('@')[0];
        if (user.Length >= 4 && p.Contains(user, StringComparison.OrdinalIgnoreCase)) return "contains the username";
        string site = e.Group.Split('.')[0];
        if (site.Length >= 4 && p.Contains(site, StringComparison.OrdinalIgnoreCase)) return "contains the site name";
        int pool = (p.Any(char.IsLower) ? 26 : 0) + (p.Any(char.IsUpper) ? 26 : 0) + (p.Any(char.IsDigit) ? 10 : 0)
                 + (p.Any(c => !char.IsLetterOrDigit(c)) ? 33 : 0);
        if (p.Length * Math.Log2(Math.Max(pool, 2)) < 45) return "short and simple - quick to brute-force";
        return null;
    }

    public static HealthReport Check(IReadOnlyCollection<Entry> live, DateTime nowUtc)
    {
        var report = new HealthReport { Checked = live.Count };
        var rows = report.Rows;

        foreach (Entry e in live)
        {
            if (e.Password.Length == 0)
                rows.Add(new HealthRow { Tag = "NO PASSWORD", Entry = e, Rank = 0, Detail = "nothing saved for this account" });
            else if (Weakness(e) is { } why)
                rows.Add(new HealthRow { Tag = "WEAK", Entry = e, Rank = 1, Detail = why });
        }

        // Exact copies: same website + username + password. Keep the most useful one.
        foreach (var g in live.GroupBy(e => Grouping.AccountKey(e) + "\u0001" + e.Password).Where(g => g.Count() > 1))
        {
            Entry keep = g.OrderByDescending(e => e.Verified.HasValue)
                          .ThenByDescending(e => e.Notes.Length + e.Url.Length)
                          .ThenByDescending(e => e.Updated).First();
            foreach (Entry extra in g.Where(e => e != keep))
            {
                report.ExtraDuplicates.Add(extra);
                rows.Add(new HealthRow { Tag = "DUPLICATE", Entry = extra, Rank = 3, Detail = "exact copy of another entry" });
            }
        }

        var unique = live.Except(report.ExtraDuplicates).ToList();

        foreach (var g in unique.GroupBy(Grouping.AccountKey))
        {
            int n = g.Select(e => e.Password).Distinct().Count();
            if (n < 2) continue;
            foreach (Entry e in g)
                rows.Add(new HealthRow
                {
                    Tag = "2+ PASSWORDS", Entry = e, Rank = 2,
                    Detail = $"this login is saved with {n} different passwords - use GO to find the one that works",
                });
        }

        foreach (var g in unique.Where(e => e.Password.Length > 0).GroupBy(e => e.Password))
        {
            if (g.Select(Grouping.AccountKey).Distinct().Count() < 2) continue;
            foreach (Entry e in g)
            {
                var others = g.Where(o => o != e && Grouping.AccountKey(o) != Grouping.AccountKey(e))
                              .Select(o => o.Site).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                string list = string.Join(", ", others.Take(3)) + (others.Count > 3 ? $" (+{others.Count - 3} more)" : "");
                rows.Add(new HealthRow { Tag = "REUSED", Entry = e, Rank = 2, Detail = "same password as: " + list });
            }
        }

        foreach (Entry e in unique.Where(e => e.Password.Length > 0 && nowUtc - e.Updated > TimeSpan.FromDays(365)))
            rows.Add(new HealthRow { Tag = "OLD", Entry = e, Rank = 4, Detail = $"not changed since {e.Updated.ToLocalTime():yyyy-MM-dd}" });

        var sorted = rows.OrderBy(r => r.Rank).ThenBy(r => r.Tag).ThenBy(r => r.Entry.Site, StringComparer.OrdinalIgnoreCase).ToList();
        rows.Clear();
        rows.AddRange(sorted);
        return report;
    }
}
