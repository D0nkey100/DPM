using System.Text;

namespace Dpm;

public static class Csv
{
    /// <summary>Splits delimited text into rows of cells. Blank lines are kept as empty rows.</summary>
    public static List<string[]> Parse(string text, char delimiter = ',')
    {
        var rows = new List<string[]>();
        var row = new List<string>();
        var cell = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (quoted)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                    else quoted = false;
                }
                else cell.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == delimiter) { row.Add(cell.ToString()); cell.Clear(); }
            else if (c == '\n' || c == '\r')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(cell.ToString()); cell.Clear();
                rows.Add(row.ToArray());
                row.Clear();
            }
            else cell.Append(c);
        }
        row.Add(cell.ToString());
        if (row.Count > 1 || row[0].Length > 0) rows.Add(row.ToArray());
        return rows;
    }

    public static string HostOf(string url)
    {
        if (url.Length == 0) return "(unnamed)";
        string s = url.Contains("://") ? url : "https://" + url;
        if (Uri.TryCreate(s, UriKind.Absolute, out var uri) && uri.Host.Length > 0)
            return uri.Host.StartsWith("www.") ? uri.Host[4..] : uri.Host;
        return url;
    }

    static string Esc(string s) =>
        s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    /// <summary>
    /// A cell that a spreadsheet would run as a formula ("=HYPERLINK(...)") gets a leading apostrophe.
    /// Used for names, addresses, logins and notes; never for passwords, which must stay exact.
    /// </summary>
    static string Safe(string s)
    {
        string t = s.TrimStart();
        bool formula = t.Length > 1 && (t[0] is '=' or '@' or '\t' or '\r' || (t[0] is '+' or '-' && t.Contains('(')));
        return formula ? "'" + s : s;
    }

    /// <summary>The column layout Chrome, Edge and Firefox import.</summary>
    public static string Export(IEnumerable<Entry> entries)
    {
        var sb = new StringBuilder("name,url,username,password,note\r\n");
        foreach (var e in entries)
            sb.Append(Esc(Safe(e.Site))).Append(',').Append(Esc(Safe(e.Url))).Append(',').Append(Esc(Safe(e.Username))).Append(',')
              .Append(Esc(e.Password)).Append(',').Append(Esc(Safe(e.Notes))).Append("\r\n");
        return sb.ToString();
    }

    /// <summary>A readable text document of every account, grouped by website. Entries need Group set.</summary>
    public static string FancyText(IReadOnlyCollection<Entry> entries, DateTime now)
    {
        const int W = 78;
        var groups = entries.GroupBy(e => e.Group, StringComparer.OrdinalIgnoreCase)
                            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToList();
        var sb = new StringBuilder();
        string Center(string s) => s.PadLeft((W - 2 + s.Length) / 2).PadRight(W - 2);

        sb.Append('╔').Append('═', W - 2).Append("╗\r\n");
        sb.Append('║').Append(Center("D P M   : :   P A S S W O R D   I N D E X")).Append("║\r\n");
        sb.Append('║').Append(Center($"{entries.Count} accounts  |  {groups.Count} sites  |  {now:yyyy-MM-dd HH:mm}")).Append("║\r\n");
        sb.Append('║').Append(Center("PLAIN TEXT - keep private, delete when you are done")).Append("║\r\n");
        sb.Append('╚').Append('═', W - 2).Append("╝\r\n");

        foreach (var g in groups)
        {
            var list = g.OrderBy(e => e.Site, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(e => e.Username, StringComparer.OrdinalIgnoreCase).ToList();
            string left = "┌── " + g.Key.ToUpperInvariant() + " ";
            string right = $" {list.Count} account{(list.Count == 1 ? "" : "s")} ──┐";
            sb.Append("\r\n").Append(left).Append('─', Math.Max(2, W - left.Length - right.Length)).Append(right).Append("\r\n");
            int n = 1;
            foreach (var e in list)
            {
                sb.Append($"│  [{n++}] {e.Site}\r\n");
                void Line(string label, string value)
                {
                    if (value.Length == 0) return;
                    string[] lines = value.Replace("\r", "").Split('\n');
                    sb.Append($"│      {label,-8} : {lines[0]}\r\n");
                    foreach (string extra in lines.Skip(1)) sb.Append("│                 ").Append(extra).Append("\r\n");
                }
                Line("url", e.Url);
                Line("username", e.Username);
                sb.Append($"│      {"password",-8} : {e.Password}\r\n");
                Line("notes", e.Notes);
                if (n <= list.Count) sb.Append("│\r\n");
            }
            sb.Append('└').Append('─', W - 2).Append("┘\r\n");
        }
        return sb.ToString();
    }
}
