using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Dpm;

public class ImportResult
{
    public List<Entry> Entries { get; } = new();
    /// <summary>Lines that held text but could not be turned into an account.</summary>
    public List<string> Skipped { get; } = new();
    /// <summary>Accounts built by guessing (no labels or header to go by). Worth a second look.</summary>
    public HashSet<Entry> Guessed { get; } = new();
    /// <summary>The raw cells, kept only so a masked layout report can be made.</summary>
    public List<string[]>? Grid { get; set; }
}

/// <summary>
/// Reads password lists that are not tidy. It understands, mixed in one file and side by side:
///  - tables with a header row anywhere (name / url / username / password / note, in any order)
///  - "card" blocks: a title, then lines like "Username | bob", "Password: 123", "Email - a@b.c"
///  - title / username / password stacked with no labels at all (guessed, and flagged)
///  - rows with no header at all (guessed as name, url, username, password, and flagged)
/// </summary>
public static class Importer
{
    enum F { Name, Url, User, Email, Pass, Notes }

    static readonly Dictionary<string, F> Labels = BuildLabels();

    // Inside a card, "Account: bob" means the login, not the site name.
    static readonly Dictionary<string, F> CardLabels = new()
    {
        ["account"] = F.User, ["acct"] = F.User, ["acc"] = F.User, ["account name"] = F.User,
    };

    static Dictionary<string, F> BuildLabels()
    {
        var d = new Dictionary<string, F>();
        void Add(F f, params string[] names) { foreach (string n in names) d[n] = f; }
        Add(F.Pass, "password", "login_password", "pass", "pw", "pwd", "pswd", "psw", "passwort", "passcode", "pass word");
        Add(F.Name, "name", "title", "site", "account", "service", "site name", "website name", "app");
        Add(F.Url, "url", "login_uri", "uri", "website", "web site", "origin", "login_url", "hostname", "link", "address");
        Add(F.User, "username", "login_username", "user", "user name", "login name", "login", "userid", "user id", "id",
            "email/username", "username/email", "user/email", "email/user", "login/email", "email/login", "email or username",
            "usr", "uname", "user-name", "gamertag", "gamer tag", "nickname", "nick", "ign", "handle", "screen name",
            "display name", "acc name");
        Add(F.Email, "email", "e-mail", "e mail", "email address", "mail");
        Add(F.Notes, "note", "notes", "comments", "comment", "extra", "info");
        return d;
    }

    // Label words safe to recognise even when glued to the value ("username-dragon123", "pass abc").
    const string Strong = "e-?mail ?/ ?user(?:name)?|user(?:name)? ?/ ?e-?mail|password|passwort|passcode|pass|pswd|psw|pwd|pw|username|user-name|user name|userid|user id|uname|user|usr|gamertag|nickname|login|e-?mail|e mail|url|website|web site|link";

    // No cell may keep a pattern busy for long, whatever it contains.
    static readonly TimeSpan RxTime = TimeSpan.FromMilliseconds(250);

    static readonly Regex Colon = new(
        @"^\s*(?<k>[A-Za-z][A-Za-z /_\-]{0,20}?)\s*[:=]\s*(?<v>.+?)\s*$", RegexOptions.Compiled, RxTime);
    static readonly Regex Dash = new(
        @"^\s*(?<k>[A-Za-z][A-Za-z /_]{0,20}?)(?:\s*[-–—>]+\s+|\s+[-–—>]+\s*)(?<v>\S.*?)\s*$", RegexOptions.Compiled, RxTime);
    static readonly Regex Hyphen = new(
        @"^\s*(?<k>" + Strong + @")\s*[-–—>]+\s*(?<v>\S.*?)\s*$", RegexOptions.Compiled | RegexOptions.IgnoreCase, RxTime);
    static readonly Regex Spaced = new(
        @"^\s*(?<k>" + Strong + @")\s+(?<v>\S+)\s*$", RegexOptions.Compiled | RegexOptions.IgnoreCase, RxTime);
    // A misspelt label glued to its value: "passwrod-abc", "usernmae abc".
    static readonly Regex Typo = new(
        @"^\s*(?<k>[A-Za-z]{6,10})\s*(?:[-–—:=]+\s*|\s+)(?<v>\S+)\s*$", RegexOptions.Compiled, RxTime);
    static readonly Regex TableFiller = new(@"^Column\d+$", RegexOptions.Compiled | RegexOptions.IgnoreCase, RxTime);
    static readonly Regex WebAddress = new(
        @"^(https?://|www\.)\S+$|^[\w\-.]+\.(com|net|org|io|gg|tv|co|uk|de|us|edu|gov|app|dev|me|info|xyz|to|fm|ly|ca|au|eu|fr|nl|ru|jp|online|site|store|tech|live|games)(/\S*)?$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, RxTime);

    static string Norm(string s) =>
        s.Trim().TrimEnd(':').Trim().ToLowerInvariant().Replace(" /", "/").Replace("/ ", "/").Replace("e-mail", "email");

    static readonly Regex LeadMark = new(@"^\s*[-–—•*>]+\s*(?=\S)", RegexOptions.Compiled, RxTime);

    /// <summary>Removes a list marker in front of a line: "-steam" -> "steam", "- Password: x" -> "Password: x".</summary>
    static string Unbullet(string t) => LeadMark.Replace(t.Trim(), "");

    static bool Marked(string t) => LeadMark.IsMatch(t);

    /// <summary>A heading as the site name: no list marker in front, no ":" or "-" hanging off the end.</summary>
    static string CleanTitle(string t) => Unbullet(t).TrimEnd(' ', ':', '-', '–', '—');

    /// <summary>Number of typos (missing, extra, wrong or swapped letters) between two words.</summary>
    internal static int Typos(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (int j = 0; j <= b.Length; j++) d[0, j] = j;
        for (int i = 1; i <= a.Length; i++)
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                    d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
            }
        return d[a.Length, b.Length];
    }

    /// <summary>"pasword", "passwrod", "usernmae": one typo away from the two labels that matter most.</summary>
    static bool Misspelt(string key, out F f)
    {
        f = default;
        string k = Norm(key);
        if (k.Length < 6 || k.Length > 10) return false;
        if (k.EndsWith('s') && (k == "passwords" || k == "usernames")) return false; // a section heading
        if (k[0] == 'p' && Typos(k, "password") == 1) { f = F.Pass; return true; }
        if (k[0] == 'u' && Typos(k, "username") == 1) { f = F.User; return true; }
        return false;
    }

    static bool Lookup(string key, out F f) =>
        CardLabels.TryGetValue(Norm(key), out f) || Labels.TryGetValue(Norm(key), out f) || Misspelt(key, out f);

    static (F Field, string Value, string Key)? Inline(string t)
    {
        if (t.Length > 400) return null; // a label line is short; long text is a note
        try { return InlineCore(t); }
        catch (RegexMatchTimeoutException) { return null; }
    }

    static (F Field, string Value, string Key)? InlineCore(string t)
    {
        foreach (Regex rx in new[] { Colon, Dash, Hyphen, Spaced })
        {
            Match m = rx.Match(t);
            if (m.Success && Lookup(m.Groups["k"].Value, out F f)) return (f, m.Groups["v"].Value, m.Groups["k"].Value);
        }
        Match typo = Typo.Match(t);
        if (typo.Success && Misspelt(typo.Groups["k"].Value, out F tf)) return (tf, typo.Groups["v"].Value, typo.Groups["k"].Value);
        return null;
    }

    static readonly Regex OrdPrefix = new(
        @"^\s*(?<o>2nd|second|secondary|3rd|third|alt|alternate|alternative|other|another|backup|old|1st|first|main|primary)\b\s*[-:]?\s*(?<rest>\S.*)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, RxTime);
    static readonly Regex OrdSuffix = new(
        @"^\s*(?<k>[A-Za-z][A-Za-z /-]*?)\s*#?(?<n>[1-9])\s*(?:(?:[-–—:=>]+\s*|\s+)(?<v>\S.*?))?\s*:?\s*$", RegexOptions.Compiled, RxTime);

    /// <summary>
    /// A numbered label: "2nd email x", "alt password: y", "email2 x", "password #2 - y".
    /// Ord is 1 for the main one, 2 or more for a further login. Value is empty when it sits in the next cell.
    /// </summary>
    static (F Field, string Value, string Key, int Ord, string Word)? Numbered(string t)
    {
        if (t.Length > 400) return null;
        try { return NumberedCore(t); }
        catch (RegexMatchTimeoutException) { return null; }
    }

    static (F Field, string Value, string Key, int Ord, string Word)? NumberedCore(string t)
    {
        Match m = OrdPrefix.Match(t);
        if (m.Success)
        {
            string w = m.Groups["o"].Value, rest = m.Groups["rest"].Value;
            int ord = w.ToLowerInvariant() switch { "1st" or "first" or "main" or "primary" => 1, "3rd" or "third" => 3, _ => 2 };
            if (Lookup(rest, out F f)) return (f, "", w + " " + rest.Trim(), ord, w);
            if (Inline(rest) is { } il) return (il.Field, il.Value, w + " " + il.Key, ord, w);
            return null;
        }
        m = OrdSuffix.Match(t);
        if (m.Success && Lookup(m.Groups["k"].Value, out F f2))
        {
            int n = m.Groups["n"].Value[0] - '0';
            string word = n switch { 1 => "1st", 2 => "2nd", 3 => "3rd", _ => n + "th" };
            return (f2, m.Groups["v"].Value, m.Groups["k"].Value.Trim() + " " + n, n, word);
        }
        return null;
    }

    static bool IsEmail(string t) => !t.Contains(' ') && t.Contains('@') && t.Contains('.');

    // ---------- files ----------

    public static ImportResult FromFile(string path)
    {
        switch (Path.GetExtension(path).ToLowerInvariant())
        {
            case ".json":
                var res = new ImportResult();
                List<Entry> fromFile;
                try { fromFile = JsonSerializer.Deserialize<List<Entry>>(ReadShared(path)) ?? new(); }
                catch (JsonException) { throw new InvalidDataException("That is not a DPM .json export."); }
                res.Entries.AddRange(Clean(fromFile, trusted: false));
                return res;
            case ".xlsx":
            case ".xlsm":
                return FromGrid(Xlsx.Read(path));
            case ".xls":
                throw new InvalidDataException("Old .xls files are not supported. In Excel choose File > Save As and pick .xlsx.");
            default:
                return FromText(ReadShared(path));
        }
    }

    /// <summary>
    /// Makes accounts read from outside safe to use: drops empty items and fills missing text, so a
    /// hand-edited or hostile file cannot crash the app later. Untrusted = an import file, which also
    /// may not decide that an account is verified, deleted, or has a history; trusted = our own vault
    /// arriving through the authenticated sync.
    /// </summary>
    public static List<Entry> Clean(List<Entry>? entries, bool trusted)
    {
        var list = (entries ?? new()).Where(e => e != null).ToList();
        foreach (Entry e in list)
        {
            e.Site ??= ""; e.Url ??= ""; e.Username ??= ""; e.Password ??= ""; e.Notes ??= ""; e.ImportSource ??= "";
            e.History = (e.History ?? new()).Where(h => h != null).Take(10).ToList();
            foreach (OldPassword h in e.History) h.Password ??= "";
            if (!trusted || string.IsNullOrWhiteSpace(e.Id) || e.Id.Length > 64) e.Id = Guid.NewGuid().ToString("N");
            if (!trusted)
            {
                e.History.Clear();
                e.Deleted = null; e.Verified = null; e.Imported = null; e.ImportSource = "";
                e.Updated = DateTime.UtcNow;
            }
            e.Revealed = false;
        }
        return list;
    }

    static string ReadShared(string path)
    {
        // FileShare.ReadWrite lets us read a file that is still open in Excel.
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (fs.Length > 64L * 1024 * 1024) throw new InvalidDataException("That file is too large to import (over 64 MB).");
        using var reader = new StreamReader(fs);
        return reader.ReadToEnd();
    }

    public static ImportResult FromText(string text)
    {
        text = text.TrimStart('﻿');
        string head = string.Join("\n", text.Split('\n').Take(5));
        char delim = ',';
        int best = head.Count(c => c == ',');
        foreach (char c in new[] { '\t', ';' })
        {
            int n = head.Count(x => x == c);
            if (n > best) { best = n; delim = c; }
        }
        return FromGrid(Csv.Parse(text, delim));
    }

    // ---------- the layout detective ----------

    sealed class Card
    {
        public string? Title;
        public int Row;
        readonly Dictionary<F, string> _f = new();
        public bool Has(F f) => _f.ContainsKey(f);
        public bool Any => _f.Count > 0;
        public int Count => _f.Count;
        public bool HasLogin => Has(F.Pass) || Has(F.User) || Has(F.Email);
        string Get(F f) => _f.TryGetValue(f, out string? v) ? v : "";
        public string Take(F f) { string v = Get(f); _f.Remove(f); return v; }

        public void Set(F f, string value)
        {
            if (f == F.Name) Title = value;
            else if (f == F.Notes && Has(F.Notes)) _f[f] += "\n" + value;
            else _f[f] = value;
        }

        public Entry ToEntry() => Make(Title ?? "", Get(F.Url), Get(F.User), Get(F.Email), Get(F.Pass), Get(F.Notes));

        public string Describe() =>
            string.Join(" | ", new[] { Title ?? "" }.Concat(_f.Select(p => p.Key + ": " + p.Value)).Where(s => s.Length > 0));
    }

    static Entry Make(string name, string url, string user, string email, string pass, string notes)
    {
        if (user.Length == 0) user = email;
        else if (email.Length > 0 && !email.Equals(user, StringComparison.OrdinalIgnoreCase))
            notes = notes.Length > 0 ? notes + "\nEmail: " + email : "Email: " + email;
        return new Entry
        {
            Site = name.Length > 0 ? name : Csv.HostOf(url),
            Url = url, Username = user, Password = pass, Notes = notes,
        };
    }

    static Dictionary<F, int>? HeaderMap(string[] row)
    {
        var map = new Dictionary<F, int>();
        var kinds = new List<bool>(); // per non-empty cell: is it a column name?
        for (int i = 0; i < row.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(row[i])) continue;
            bool isLabel = Labels.TryGetValue(Norm(row[i]), out F f);
            if (isLabel) map.TryAdd(f, i);
            kinds.Add(isLabel);
        }
        if (!map.ContainsKey(F.Pass) || map.Count < 2) return null;
        // "Password | abc | Username | bob" is two cards side by side, not a header row.
        bool alternating = kinds.Count % 2 == 0 && kinds.Select((k, i) => k == (i % 2 == 0)).All(x => x);
        return alternating ? null : map;
    }

    /// <summary>Apple writes titles as "site.com (username)"; the login is already in its own column.</summary>
    static string AppleTitle(string title, string user)
    {
        int open = title.LastIndexOf(" (", StringComparison.Ordinal);
        if (open < 0 || !title.EndsWith(')')) return title;
        string inner = title[(open + 2)..^1].Trim();
        return inner.Length == 0 || inner.Equals(user, StringComparison.OrdinalIgnoreCase) ? title[..open].Trim() : title;
    }

    static bool UrlLike(string s) => !s.Contains(' ') && s.Contains('.') && !s.Contains('@');

    static Entry Positional(List<string> cells)
    {
        var v = cells.Select(c => c.Trim()).ToList();
        if (v.Count >= 4 && UrlLike(v[1])) return Make(v[0], v[1], v[2], "", cells[3], string.Join(" ", v.Skip(4)));
        if (UrlLike(v[0])) return Make("", v[0], v[1], "", cells[2], string.Join(" ", v.Skip(3)));
        return Make(v[0], "", v[1], "", cells[2], string.Join(" ", v.Skip(3)));
    }

    public static ImportResult FromGrid(IEnumerable<string[]> grid)
    {
        var g = grid.Select(r => r.Select(c => c ?? "").ToArray()).ToList();
        int rows = g.Count, cols = g.Count == 0 ? 0 : g.Max(r => r.Length);
        if (rows > 200_000 || cols > 16_384 || (long)rows * cols > 20_000_000)
            throw new InvalidDataException("That sheet is too large to import.");
        var used = new bool[rows + 1, cols + 1];
        var res = new ImportResult { Grid = g };
        var found = new List<(int Row, int Col, Entry E)>();

        string Cell(int r, int c) => r >= 0 && r < rows && c >= 0 && c < g[r].Length ? g[r][c] : "";
        bool Blank(int r, int c) => string.IsNullOrWhiteSpace(Cell(r, c));
        bool Free(int r, int c) => !Blank(r, c) && !used[r, c];
        List<int> FreeCols(int r) => Enumerable.Range(0, g[r].Length).Where(c => Free(r, c)).ToList();

        // Kind: 0 = ordinary text, 1 = a labelled value, 2 = a label with nothing next to it.
        (int Kind, F Field, string Value, int ValueCol) Classify(int r, int c)
        {
            string t = Unbullet(Cell(r, c)); // "-username-x" and "- Password: x" are labels too
            if (Lookup(t, out F f))
            {
                // The value sits in the next cell, or one further if that one is empty (merged cells).
                for (int k = c + 1; k <= c + 2; k++)
                {
                    if (Blank(r, k)) continue;
                    if (used[r, k] || Lookup(Cell(r, k), out _)) break;
                    return (1, f, Cell(r, k), k);
                }
                return (2, f, "", -1);
            }
            return Inline(t) is { } il ? (1, il.Field, il.Value, -1) : (0, default, "", -1);
        }

        // A line made of "label + value" pairs (one pair, or several side by side).
        bool CardLine(int r)
        {
            var fc = FreeCols(r);
            int labelled = fc.Count(c => Classify(r, c).Kind != 0);
            return labelled >= 2 || (labelled == 1 && fc.Count <= 2);
        }

        // --- 1. tables under a header row ---
        Dictionary<F, int>? map = null;
        int spanA = 0, spanB = 0, firstHeader = -1;
        int otpCol = -1; // the "OTPAuth" column of an Apple Passwords export (Mac / iPhone)
        for (int r = 0; r < rows; r++)
        {
            var fc = FreeCols(r);
            if (fc.Count == 0) { map = null; continue; } // an empty row ends the table
            if (fc.All(c => TableFiller.IsMatch(g[r][c].Trim()))) { foreach (int c in fc) used[r, c] = true; continue; }

            var header = HeaderMap(g[r]);
            if (header != null)
            {
                map = header; spanA = fc[0]; spanB = fc[^1];
                otpCol = Array.FindIndex(g[r], c => Norm(c) is "otpauth" or "otp auth");
                if (firstHeader < 0) firstHeader = r;
                foreach (int c in fc) used[r, c] = true;
                continue;
            }
            if (map == null) continue;

            if (CardLine(r)) continue;                                        // card lines, not a table row
            if (r + 1 < rows && CardLine(r + 1) && fc.Any(c => Classify(r + 1, c).Kind != 0))
                continue;                                                     // titles of the cards right below

            string G(F f) => map.TryGetValue(f, out int i) ? Cell(r, i) : "";
            string pass = G(F.Pass), user = G(F.User).Trim(), email = G(F.Email).Trim();
            if (string.IsNullOrWhiteSpace(pass) && user.Length == 0 && email.Length == 0) continue;
            string name = G(F.Name).Trim(), notes = G(F.Notes).Trim();
            if (otpCol >= 0)
            {
                name = AppleTitle(name, user.Length > 0 ? user : email);
                string otp = Cell(r, otpCol).Trim(); // the two-factor setup key: kept, so it is not lost
                if (otp.Length > 0) notes = notes.Length > 0 ? notes + "\nOTPAuth: " + otp : "OTPAuth: " + otp;
            }
            found.Add((r, spanA, Make(name, G(F.Url).Trim(), user, email, pass, notes)));
            foreach (int c in fc.Where(c => c >= spanA && c <= spanB)) used[r, c] = true;
        }

        // --- 2. everything else, block by block (a block = rows with no empty row between them) ---
        (string Text, int End)? orphan = null; // a line standing alone, maybe the title of the next block
        void DropOrphan() { if (orphan != null) res.Skipped.Add(orphan.Value.Text); orphan = null; }

        for (int r0 = 0; r0 < rows;)
        {
            if (FreeCols(r0).Count == 0) { r0++; continue; }
            int r1 = r0;
            while (true)
            {
                while (r1 < rows && FreeCols(r1).Count > 0) r1++;
                // "Username: x", empty row, "Password: y" is still one account.
                if (r1 + 1 < rows && StartsLabelled(r1 + 1)) { r1++; continue; }
                break;
            }
            // Two labelled values on one row means blocks sitting side by side: read those by column.
            bool sideBySide = Enumerable.Range(r0, r1 - r0).Any(r => FreeCols(r).Count(c => Classify(r, c).Kind == 1) >= 2);
            if (sideBySide) { DropOrphan(); ScanColumns(r0, r1); }
            else Linear(r0, r1);
            r0 = r1;
        }
        DropOrphan();

        bool StartsLabelled(int r)
        {
            var fc = FreeCols(r);
            if (fc.Count is not (1 or 2)) return false;
            var k = Classify(r, fc[0]);
            return k.Kind == 1 && k.Field is F.User or F.Email or F.Pass;
        }

        // Reads one block top to bottom. Labelled lines say what they are; unlabelled ones are
        // judged by shape: first line = title, an e-mail or first word = login, next word = password.
        void Linear(int r0, int r1)
        {
            var items = new List<(bool Labelled, F Field, string Text, int Row, bool Note)>();
            var ordAt = new Dictionary<(int Row, F Field), (int Ord, string Word)>(); // "2nd email", "alt password"...
            for (int r = r0; r < r1; r++)
            {
                var fc = FreeCols(r);
                if (fc.Count is 1 or 2 && Numbered(Unbullet(Cell(r, fc[0]))) is { } nb && nb.Field is F.User or F.Email or F.Pass)
                {
                    string val = nb.Value;
                    if (val.Length == 0 && fc.Count == 2) val = Cell(r, fc[1]);
                    if (val.Trim().Length > 0 && (nb.Value.Length == 0 || fc.Count == 1))
                    {
                        foreach (int c in fc) used[r, c] = true;
                        items.Add((true, nb.Field, val, r, false));
                        if (nb.Ord >= 2) ordAt[(r, nb.Field)] = (nb.Ord, nb.Word);
                        continue;
                    }
                }
                if (fc.Count >= 3 && fc.All(c => Classify(r, c).Kind == 0))
                {
                    Entry e = Positional(fc.Select(c => g[r][c]).ToList()); // a row with no header: usual order
                    found.Add((r, fc[0], e));
                    res.Guessed.Add(e);
                    foreach (int c in fc) used[r, c] = true;
                    continue;
                }
                if (fc.Count == 2 && r > r0 && fc.All(c => Classify(r, c).Kind == 0))
                {
                    // Two plain cells on one row inside a block: decided below ("PIN | 1234" or "user | pass").
                    items.Add((false, default, g[r][fc[0]].Trim().TrimEnd(':') + "\u0001" + g[r][fc[1]].Trim(), r, true));
                    foreach (int c in fc) used[r, c] = true;
                    continue;
                }
                foreach (int c in fc)
                {
                    if (used[r, c]) continue; // already taken as the value of the label to its left
                    var k = Classify(r, c);
                    used[r, c] = true;
                    if (k.ValueCol >= 0) used[r, k.ValueCol] = true;
                    // A label word with nothing after it is a heading if it opens the block ("Origin"), else noise.
                    bool plain = k.Kind == 0 || (k.Kind == 2 && items.Count == 0);
                    items.Add(plain ? (false, default, Cell(r, c).Trim(), r, false)
                                    : (true, k.Field, k.Kind == 1 ? k.Value : "", r, false));
                }
            }
            if (items.Count == 0) return;
            if (items.Count == 1 && !items[0].Labelled)
            {
                DropOrphan();
                orphan = (CleanTitle(items[0].Text), r1);
                return;
            }
            // When every unlabelled line of the block starts with a dash, the dash is a list marker, not content.
            var plainLines = items.Where(x => !x.Labelled && !x.Note).ToList();
            bool allDashed = plainLines.Count >= 2 && plainLines.All(x => Marked(x.Text));
            // A plain line sitting directly on top of a "-title" line is a section heading ("Passwords"), not a site.
            if (!allDashed && items.Count >= 3 && !items[0].Labelled && !Marked(items[0].Text)
                && !items[1].Labelled && !items[1].Note && Marked(items[1].Text))
            {
                res.Skipped.Add(items[0].Text);
                items.RemoveAt(0);
            }
            if (allDashed)
                for (int n = 0; n < items.Count; n++)
                    if (!items[n].Labelled && !items[n].Note) items[n] = items[n] with { Text = Unbullet(items[n].Text) };

            int i = 0;
            string title = "", startUrl = "";
            var first = items[0];
            bool hasHead = !first.Labelled && !first.Note && !IsEmail(first.Text);
            if (hasHead)
            {
                string head = CleanTitle(first.Text);
                if (WebAddress.IsMatch(head)) startUrl = head; // the site name comes from the address
                else title = head;
                i = 1;
                DropOrphan();
            }
            else if (orphan != null && orphan.Value.End == r0 - 1) { title = orphan.Value.Text; orphan = null; }
            else DropOrphan();

            bool guessed = false, emitted = false, loneWord = false;
            Card card = NewCard(items[0].Row);
            var extra = new Dictionary<string, (Card Card, string Word)>(); // further logins of the current site

            bool PlainWord((bool Labelled, F Field, string Text, int Row, bool Note) x) =>
                !x.Labelled && !x.Note && !x.Text.Contains(' ') && !IsEmail(x.Text) && !WebAddress.IsMatch(x.Text);

            Card NewCard(int row)
            {
                var c = new Card { Title = title, Row = row };
                if (startUrl.Length > 0) c.Set(F.Url, startUrl);
                return c;
            }
            void Emit()
            {
                // "2nd email" + "2nd password" make a second account; one of them alone is kept as a note.
                var whole = new List<Card>();
                foreach (var x in extra.Values)
                {
                    if (x.Card.Has(F.Pass) && (x.Card.Has(F.User) || x.Card.Has(F.Email))) { whole.Add(x.Card); continue; }
                    foreach (var (f, name) in new[] { (F.Email, "email"), (F.User, "username"), (F.Pass, "password") })
                        if (x.Card.Has(f)) card.Set(F.Notes, $"{x.Word} {name}: {x.Card.Take(f)}");
                }
                extra.Clear();
                foreach (Card ec in whole)
                {
                    ec.Title = title;
                    if (startUrl.Length > 0) ec.Set(F.Url, startUrl);
                }
                EmitMain();
                foreach (Card ec in whole) { found.Add((ec.Row, 0, ec.ToEntry())); emitted = true; }
            }
            void EmitMain()
            {
                // A login that is only one guessed word is not enough to call it an account.
                if (card.Has(F.Pass) || card.Has(F.Email) || (card.Has(F.User) && !loneWord))
                {
                    Entry e = card.ToEntry();
                    found.Add((card.Row, 0, e));
                    if (guessed) res.Guessed.Add(e);
                    emitted = true;
                }
                else if (card.Count > (startUrl.Length > 0 ? 1 : 0)) res.Skipped.Add(card.Describe());
                else if (!emitted && (title + startUrl).Length > 0) res.Skipped.Add(title.Length > 0 ? title : startUrl);
            }
            void Next(int row)
            {
                Emit();
                card = NewCard(row);
                guessed = false; loneWord = false;
            }

            for (; i < items.Count; i++)
            {
                var it = items[i];
                string t = it.Text;
                if (it.Note)
                {
                    string[] pair = t.Split('\u0001');
                    bool shortCaps = pair[0].Length <= 4 && pair[0].All(char.IsUpper); // PIN, CVV...
                    if (card.Has(F.Pass) || pair[0].Contains(' ') || shortCaps)
                    {
                        card.Set(F.Notes, pair[0] + ": " + pair[1]); // a named extra such as "PIN | 1234"
                        continue;
                    }
                    // Otherwise read the two cells as two separate lines (login, then password).
                    items.Insert(i + 1, (false, default, pair[0], it.Row, false));
                    items.Insert(i + 2, (false, default, pair[1], it.Row, false));
                    continue;
                }
                if (!it.Labelled)
                {
                    bool nextStartsLogin = i + 1 < items.Count && (items[i + 1].Labelled
                        ? !ordAt.ContainsKey((items[i + 1].Row, items[i + 1].Field)) && items[i + 1].Field is F.User or F.Email or F.Pass && items[i + 1].Text.Trim().Length > 0
                        : IsEmail(items[i + 1].Text));
                    // Several sites in one block: a "-title" line, or a single word right before the next login.
                    if ((card.Has(F.Pass) && !allDashed && Marked(t))
                        || (card.Has(F.Pass) && nextStartsLogin && !t.Contains(' ') && !IsEmail(t)))
                    {
                        Emit();
                        string head = CleanTitle(t);
                        bool web = WebAddress.IsMatch(head);
                        title = web ? "" : head;
                        startUrl = web ? head : "";
                        card = NewCard(it.Row);
                        guessed = false; loneWord = false; emitted = false;
                        continue;
                    }
                    // A sentence right before the next login describes that login, not the one above.
                    if (card.Has(F.Pass) && nextStartsLogin && t.Contains(' '))
                    {
                        Next(it.Row);
                        card.Set(F.Notes, t);
                        continue;
                    }
                }
                if (it.Labelled)
                {
                    if (t.Trim().Length == 0) continue;
                    if (ordAt.TryGetValue((it.Row, it.Field), out var o))
                    {
                        // "old password" and "alt email" are different things; "2nd email" and "second password" go together.
                        string key = o.Word.ToLowerInvariant() switch { "second" or "secondary" => "2nd", "third" => "3rd", var w => w };
                        while (extra.TryGetValue(key, out var taken) && taken.Card.Has(it.Field)) key += "+";
                        if (!extra.ContainsKey(key)) extra[key] = (new Card { Title = title, Row = it.Row }, o.Word);
                        extra[key].Card.Set(it.Field, it.Field == F.Pass ? t : t.Trim());
                        continue;
                    }
                    if (it.Field == F.Name && hasHead)
                    {
                        // Under a heading, "Name: dragon" is the login; "Name: John Smith" is just a note.
                        if (!t.Trim().Contains(' ') && !card.Has(F.User) && !card.Has(F.Email)) it.Field = F.User;
                        else { card.Set(F.Notes, "Name: " + t.Trim()); continue; }
                    }
                    if (it.Field == F.Name)
                    {
                        if (card.HasLogin) Next(it.Row); // "Site: X" starts the next account
                        title = t.Trim(); card.Title = title;
                        continue;
                    }
                    if (it.Field != F.Notes && it.Field != F.Url && card.Has(it.Field)) Next(it.Row);
                    card.Set(it.Field, it.Field == F.Pass ? t : t.Trim());
                    if (it.Field == F.User) loneWord = false;
                }
                else if (t.Contains(' ')) card.Set(F.Notes, t);
                else if (IsEmail(t))
                {
                    if (card.Has(F.Pass)) Next(it.Row);          // a new e-mail after a password: next account
                    if (card.Has(F.Email)) card.Set(F.Notes, t);
                    else { card.Set(F.Email, t); guessed = true; }
                }
                else if (WebAddress.IsMatch(t)) card.Set(card.Has(F.Url) ? F.Notes : F.Url, t);
                else if (!card.Has(F.User) && !card.Has(F.Email)) { card.Set(F.User, t); guessed = true; loneWord = true; }
                else if (!card.Has(F.User) && !card.Has(F.Pass) && i + 1 < items.Count && PlainWord(items[i + 1]))
                {
                    // e-mail, then two more words: the first is the username, the second the password.
                    card.Set(F.User, t); guessed = true;
                }
                else if (!card.Has(F.Pass)) { card.Set(F.Pass, t); guessed = true; loneWord = false; }
                else card.Set(F.Notes, t);
            }
            // A heading with a single word under it (and maybe some notes): the word is taken as the password.
            if (loneWord && !card.Has(F.Pass) && !card.Has(F.Email))
            {
                card.Set(F.Pass, card.Take(F.User));
                loneWord = false;
            }
            Emit();
        }

        // Reads blocks column by column, for blocks that sit side by side.
        void ScanColumns(int r0, int r1)
        {
            for (int c = 0; c < cols; c++)
            {
                Card? card = null;
                string? cardTitle = null;
                (int R, string T)? title = null;

                void Flush()
                {
                    if (card == null) return;
                    if (card.HasLogin) found.Add((card.Row, c, card.ToEntry()));
                    else if (card.Any) res.Skipped.Add(card.Describe());
                    card = null;
                }

                for (int r = r0; r < r1; r++)
                {
                    if (!Free(r, c))
                    {
                        if (card?.Has(F.Pass) == true) { Flush(); title = null; }
                        continue;
                    }
                    string t = Cell(r, c).Trim();
                    var k = Classify(r, c);

                    if (k.Kind == 1)
                    {
                        if (k.Field == F.Name && card != null && card.Any) Flush();
                        if (card == null)
                        {
                            cardTitle = title?.T;
                            if (title != null) used[title.Value.R, c] = true;
                            else if (Free(r, c - 1) && Classify(r, c - 1).Kind == 0)
                            {
                                cardTitle = Cell(r, c - 1).Trim(); // title sitting to the left of the first line
                                used[r, c - 1] = true;
                            }
                            title = null;
                            card = new Card { Title = cardTitle, Row = r };
                        }
                        used[r, c] = true;
                        if (k.ValueCol >= 0) used[r, k.ValueCol] = true;
                        string v = k.Field == F.Pass ? k.Value : k.Value.Trim();
                        if (v.Trim().Length > 0)
                        {
                            if (card.Has(k.Field) && k.Field != F.Notes) { Flush(); card = new Card { Title = cardTitle, Row = r }; }
                            card.Set(k.Field, v);
                            if (k.Field == F.Name) cardTitle = v;
                        }
                    }
                    else if (k.Kind == 2 && card != null) used[r, c] = true;
                    else if (k.Kind == 0 && card != null && (Free(r, c + 1) || Colon.IsMatch(t))
                             && !(card.Has(F.Pass) && Free(r + 1, c) && Classify(r + 1, c).Kind == 1))
                    {
                        if (Free(r, c + 1)) { card.Set(F.Notes, t.TrimEnd(':') + ": " + Cell(r, c + 1).Trim()); used[r, c + 1] = true; }
                        else card.Set(F.Notes, t);
                        used[r, c] = true;
                    }
                    else { Flush(); title = (r, t); }
                }
                Flush();
            }
            for (int r = r0; r < r1; r++)
            {
                var left = FreeCols(r);
                if (left.Count > 0) res.Skipped.Add(string.Join(" | ", left.Select(c => g[r][c].Trim())));
                foreach (int c in left) used[r, c] = true;
            }
        }

        res.Entries.AddRange(found.OrderBy(f => f.Row).ThenBy(f => f.Col).Select(f => f.E));
        return res;
    }

    // ---------- masked layout report ----------

    static string Shape(string t)
    {
        t = t.Trim();
        string kind = t.Contains('@') && t.Contains('.') && !t.Contains(' ') ? "email"
                    : UrlLike(t) ? "url"
                    : t.All(char.IsDigit) ? "number"
                    : t.Contains(' ') ? $"text, {t.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length} words"
                    : "word";
        string extra = (t.Contains(':') && kind != "url" ? ", has ':'" : "") + (t.Contains(" - ") ? ", has ' - '" : "")
                     + (t.Contains('\n') ? ", several lines" : "")
                     + (t.StartsWith('-') ? ", starts with '-'" : "") + (t.EndsWith('-') ? ", ends with '-'" : "");
        return $"[{kind}{extra}]";
    }

    /// <summary>
    /// Describes where things sit in the sheet without revealing any value: every cell is replaced by
    /// its shape ([word], [email], [url]...). Only recognised label words such as "Password" are kept.
    /// </summary>
    public static string LayoutReport(List<string[]> grid)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("DPM import layout report");
        sb.AppendLine("This file contains NO passwords, usernames, site names or addresses.");
        sb.AppendLine("Every cell is replaced by its shape; only label words (Password, Email...) are shown.");
        sb.AppendLine();
        int shown = 0;
        for (int r = 0; r < grid.Count && shown < 600; r++)
        {
            var parts = new List<string>();
            for (int c = 0; c < grid[r].Length; c++)
            {
                string t = grid[r][c] ?? "";
                if (string.IsNullOrWhiteSpace(t)) continue;
                string col = "";
                for (int n = c + 1; n > 0; n = (n - 1) / 26) col = (char)('A' + (n - 1) % 26) + col;
                string text = Lookup(t, out _) || TableFiller.IsMatch(t.Trim()) ? "\"" + t.Trim() + "\""
                            : (Numbered(Unbullet(t)) is { Value.Length: > 0 } nu ? (nu.Field, nu.Value, nu.Key) : Inline(Unbullet(t))) is { } il ? $"\"{il.Key.Trim()}\" + {Shape(il.Value)} in one cell"
                            : Shape(t);
                parts.Add($"{col}={text}");
            }
            if (parts.Count == 0) continue;
            sb.AppendLine($"row {r + 1,4}:  " + string.Join("   ", parts));
            shown++;
        }
        if (shown == 600) sb.AppendLine("(stopped after 600 rows)");
        return sb.ToString();
    }
}

/// <summary>Minimal .xlsx reader (an .xlsx is a zip of XML files). All sheets are read, top to bottom.</summary>
public static class Xlsx
{
    static readonly XNamespace Ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    static string Text(XElement e) =>
        string.Concat(e.Descendants(Ns + "t").Where(t => t.Parent?.Name.LocalName != "rPh").Select(t => t.Value));

    static int? Column(string? cellRef)
    {
        if (string.IsNullOrEmpty(cellRef)) return null;
        int col = 0;
        foreach (char c in cellRef)
        {
            if (!char.IsAsciiLetter(c) || col > MaxCol) break;
            col = col * 26 + (char.ToUpperInvariant(c) - 'A' + 1);
        }
        return col > 0 ? col - 1 : null;
    }

    static string Number(string v)
    {
        // Excel stores big numbers as 1.2E+15; turn them back into plain digits.
        if (v.Contains('E') && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
        {
            try { return ((decimal)d).ToString(CultureInfo.InvariantCulture); } catch (OverflowException) { }
        }
        return v;
    }

    const long MaxPart = 64L * 1024 * 1024;   // one unpacked part of the workbook
    const int MaxCol = 16383;                 // Excel's own last column (XFD)
    const int MaxRows = 200_000;

    // Hostile files: no DTDs or external entities, and no part larger than MaxPart once unpacked (zip bombs).
    static XDocument LoadXml(ZipArchiveEntry entry)
    {
        if (entry.Length > MaxPart) throw new InvalidDataException("That workbook is too large to import.");
        using Stream raw = entry.Open();
        var buffer = new MemoryStream();
        byte[] chunk = new byte[81920];
        int n;
        while ((n = raw.Read(chunk, 0, chunk.Length)) > 0)
        {
            buffer.Write(chunk, 0, n);
            if (buffer.Length > MaxPart) throw new InvalidDataException("That workbook is too large to import."); // the header lied
        }
        buffer.Position = 0;
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
        try
        {
            using XmlReader reader = XmlReader.Create(buffer, settings);
            return XDocument.Load(reader);
        }
        catch (XmlException) { throw new InvalidDataException("That is not a readable .xlsx file."); }
    }

    public static List<string[]> Read(string path)
    {
        ZipArchive zip;
        var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        try { zip = new ZipArchive(fs, ZipArchiveMode.Read); }
        catch (InvalidDataException)
        {
            fs.Dispose();
            throw new InvalidDataException("That is not a readable .xlsx file. If the workbook has a password, remove it in Excel first.");
        }

        using (zip)
        {
            var shared = new List<string>();
            if (zip.GetEntry("xl/sharedStrings.xml") is { } ss)
            {
                shared.AddRange(LoadXml(ss).Root!.Elements(Ns + "si").Select(Text));
            }

            var rows = new List<string[]>();
            var sheets = zip.Entries
                .Where(e => e.FullName.StartsWith("xl/worksheets/sheet", StringComparison.OrdinalIgnoreCase)
                         && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                .OrderBy(e => e.FullName.Length).ThenBy(e => e.FullName, StringComparer.OrdinalIgnoreCase);
            foreach (var sheet in sheets)
            {
                int lastRow = 0;
                foreach (XElement row in LoadXml(sheet).Descendants(Ns + "row"))
                {
                    if (rows.Count > MaxRows) throw new InvalidDataException("That workbook has too many rows to import.");
                    int r = (int?)row.Attribute("r") ?? lastRow + 1;
                    if (r > lastRow + 1) rows.Add(Array.Empty<string>()); // keep gaps: they separate blocks
                    lastRow = r;

                    var cells = new List<string>();
                    foreach (XElement c in row.Elements(Ns + "c"))
                    {
                        int col = Column((string?)c.Attribute("r")) ?? cells.Count;
                        if (col > MaxCol) continue; // not a real Excel column: a made-up reference meant to eat memory
                        while (cells.Count <= col) cells.Add("");
                        string v = (string?)c.Element(Ns + "v") ?? "";
                        cells[col] = ((string?)c.Attribute("t") ?? "") switch
                        {
                            "s" => int.TryParse(v, out int i) && i >= 0 && i < shared.Count ? shared[i] : "",
                            "inlineStr" => c.Element(Ns + "is") is { } inline ? Text(inline) : "",
                            "b" => v == "1" ? "TRUE" : "FALSE",
                            "str" or "e" => v,
                            _ => Number(v),
                        };
                    }
                    rows.Add(cells.ToArray());
                }
                rows.Add(Array.Empty<string>()); // sheet break
            }
            return rows;
        }
    }
}
