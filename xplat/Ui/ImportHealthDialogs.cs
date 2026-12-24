using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Dpm;

/// <summary>The frame the list windows share: a summary on top, buttons at the bottom, the list between.</summary>
abstract class ListDlg : Dlg
{
    protected readonly TextBlock Summary = Ui.Text("", wrap: true, margin: new Thickness(3, 0, 3, 8));
    protected readonly ListBox List = new();

    protected ListDlg(string title, double width, double height, double minWidth, double minHeight) : base(title, width, height, resizable: true)
    {
        MinWidth = minWidth;
        MinHeight = minHeight;
        ScrollViewer.SetHorizontalScrollBarVisibility(List, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
    }

    /// <summary>Puts the window together. extra = something between the list and the buttons (may be null).</summary>
    protected void Build(Control bottom, Control? extra = null)
    {
        var dock = new DockPanel { Margin = new Thickness(12) };
        dock.Children.Add(Summary.Dock(Dock.Top));
        bottom.Margin = new Thickness(0, 8, 0, 0);
        dock.Children.Add(bottom.Dock(Dock.Bottom));
        if (extra != null) dock.Children.Add(extra.Dock(Dock.Bottom));
        dock.Children.Add(Ui.Framed(List));
        Content = dock;
    }

    protected Button CloseButton(string text = "CLOSE")
    {
        Button b = Ui.Button(text, (_, _) => Close(), minWidth: 90);
        b.IsCancel = true;
        return b;
    }

    protected static TextBlock Bound(string path, double size = 0, bool bold = false, bool dim = false, Thickness? margin = null)
    {
        TextBlock t = Ui.Text("", size, bold, dim, margin: margin).Trim();
        t.Bind(TextBlock.TextProperty, new Binding(path));
        return t;
    }

    protected static T? Item<T>(object? sender) where T : class => (sender as Control)?.DataContext as T;
}

/// <summary>Shows what an import file was understood as, before anything is added to the vault.</summary>
sealed class ImportDialog : ListDlg
{
    readonly List<ImportRow> _rows;
    readonly string? _layoutReport;
    readonly string _reportPath;
    readonly Button _ok, _conflicts;
    ImportAction _allConflicts = ImportAction.Add;

    public bool Confirmed { get; private set; }

    public ImportDialog(string fileName, List<ImportRow> rows, int duplicates, List<string> skipped, string? layoutReport, string reportPath)
        : base("DPM // IMPORT PREVIEW", 1080, 660, 860, 420)
    {
        _rows = rows;
        _layoutReport = layoutReport;
        _reportPath = reportPath;
        List.ItemTemplate = new FuncDataTemplate<ImportRow>((row, _) => RowView(row));
        List.ItemsSource = rows;

        int conflicts = rows.Count(r => r.Status == "CONFLICT");
        int twice = rows.Count(r => r.Status == "TWICE IN FILE");
        int guessed = rows.Count(r => r.Status == "GUESSED");
        var parts = new List<string> { $"{rows.Count(r => r.Status == "NEW")} new" };
        if (conflicts > 0) parts.Add($"{conflicts} CONFLICT (same site + username as the vault, different password)");
        if (twice > 0) parts.Add($"{twice} listed more than once in the file with different passwords");
        if (guessed > 0) parts.Add($"{guessed} GUESSED (no labels - please check)");
        Summary.Text = $"> {fileName}: {string.Join(", ", parts)}."
            + (duplicates > 0 ? $" {duplicates} exact duplicate(s) were left out." : "")
            + " Use the button on the right of a line to change what happens to it. Nothing is saved until you press IMPORT.";

        var showPw = new CheckBox { Content = "show passwords", Margin = new Thickness(3, 0) };
        showPw.IsCheckedChanged += (_, _) => { foreach (ImportRow r in _rows) r.Show = showPw.IsChecked == true; };
        _conflicts = Ui.Button("ALL CONFLICTS: ...", (_, _) => AllConflicts(), "Change what happens to every conflict at once");
        _conflicts.Margin = new Thickness(16, 3, 3, 3);
        _conflicts.IsVisible = conflicts > 0;
        Button report = Ui.Button("LAYOUT REPORT", (_, _) => SaveReport(),
            "Save a description of the sheet's layout with every value masked (no passwords)");
        report.IsEnabled = layoutReport != null;
        _ok = Ui.Button("IMPORT", (_, _) => { Confirmed = true; Close(); }, minWidth: 130);
        _ok.IsDefault = true;

        var bottom = new DockPanel();
        bottom.Children.Add(Ui.Row(report, _ok, CloseButton("CANCEL")).Dock(Dock.Right));
        bottom.Children.Add(Ui.Row(showPw, _conflicts));

        StackPanel? skippedPanel = null;
        if (skipped.Count > 0)
            skippedPanel = Ui.Stack(
                Ui.Text($"> {skipped.Count} line(s) NOT understood - these will not be imported; add them by hand with + NEW:", wrap: true, margin: new Thickness(3, 8, 3, 0)),
                new TextBox { IsReadOnly = true, Height = 100, TextWrapping = TextWrapping.Wrap, Text = string.Join(Environment.NewLine, skipped) });
        Build(bottom, skippedPanel);

        foreach (ImportRow r in rows) r.PropertyChanged += (_, _) => UpdateButtons();
        UpdateButtons();
    }

    Control RowView(ImportRow? row)
    {
        TextBlock status = Bound("Status");
        status.Res(TextBlock.ForegroundProperty, row?.Status == "NEW" ? "G" : "Amber");
        status.Bind(ToolTip.TipProperty, new Binding("StatusTip"));
        TextBlock vaultPw = Bound("VaultPassword", 11);
        vaultPw.Res(TextBlock.ForegroundProperty, "Amber");
        TextBlock notes = Bound("Entry.Notes", 11, dim: true);
        notes.MaxHeight = 30;
        Button action = Ui.RowButton("", (s, _) => Item<ImportRow>(s)?.Cycle(), "Click to change what happens to this line");
        action.Bind(ContentControl.ContentProperty, new Binding("ActionText"));
        action.HorizontalContentAlignment = HorizontalAlignment.Center;
        Grid g = Ui.Columns("118,2*,1.8*,1.9*,1.3*,112",
            status,
            new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0), Children = { Bound("Entry.Site", bold: true), Bound("Entry.Url", 11, dim: true) } }.Col(1),
            Bound("Entry.Username", margin: new Thickness(0, 0, 10, 0)).Col(2),
            new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0), Children = { Bound("Entry.PasswordDisplay"), vaultPw } }.Col(3),
            notes.Col(4),
            action.Col(5));
        g.Margin = new Thickness(6, 4);
        return g;
    }

    void UpdateButtons()
    {
        int n = _rows.Count(r => r.Action != ImportAction.Skip);
        _ok.Content = $"IMPORT {n}";
        _ok.IsEnabled = n > 0;
        _conflicts.Content = "ALL CONFLICTS: " + _allConflicts switch
        {
            ImportAction.Add => "ADD AS NEW",
            ImportAction.Update => "UPDATE OLD",
            _ => "SKIP",
        };
    }

    void AllConflicts()
    {
        _allConflicts = _allConflicts switch
        {
            ImportAction.Add => ImportAction.Update,
            ImportAction.Update => ImportAction.Skip,
            _ => ImportAction.Add,
        };
        foreach (ImportRow r in _rows.Where(r => r.Status == "CONFLICT")) r.Action = _allConflicts;
        UpdateButtons();
    }

    async void SaveReport()
    {
        if (_layoutReport == null) return;
        try
        {
            Secure.WriteText(_reportPath, _layoutReport);
            await Msg.Info(this,
                "Saved to:\n" + _reportPath + "\n\nIt describes where things sit in your sheet, with every value replaced by its shape " +
                "([word], [email], [url]...). It contains no passwords, usernames or site names, so it is safe to show " +
                "to whoever is fixing the importer.");
        }
        catch (Exception ex) { await Msg.Info(this, "Could not save the report: " + VaultOps.Describe(ex)); }
    }
}

/// <summary>Weak, reused, duplicate and old passwords, plus the optional online leak check.</summary>
sealed class HealthDialog : ListDlg
{
    /// <summary>Set when the user pressed FIND on a line.</summary>
    public Entry? Find { get; private set; }
    /// <summary>Set when the user asked for the extra copies to be moved to the trash.</summary>
    public bool RemoveDuplicates { get; private set; }

    readonly HealthReport _report;
    readonly List<Entry> _live;
    readonly Button _breach;
    CancellationTokenSource? _cts;
    bool _open = true;

    public HealthDialog(HealthReport report, IEnumerable<Entry> live) : base("DPM // PASSWORD HEALTH CHECK", 1000, 620, 760, 380)
    {
        _report = report;
        _live = live.ToList();
        List.ItemTemplate = new FuncDataTemplate<HealthRow>((_, _) =>
        {
            TextBlock tag = Bound("Tag");
            tag.Res(TextBlock.ForegroundProperty, "Amber");
            TextBlock detail = Bound("Detail", dim: true, margin: new Thickness(0, 0, 10, 0));
            detail.TextTrimming = TextTrimming.None;
            detail.TextWrapping = TextWrapping.Wrap;
            Grid g = Ui.Columns("112,1.6*,1.4*,3*,Auto",
                tag,
                Bound("Entry.Site", bold: true, margin: new Thickness(0, 0, 10, 0)).Col(1),
                Bound("Entry.Username", margin: new Thickness(0, 0, 10, 0)).Col(2),
                detail.Col(3),
                Ui.RowButton("FIND", (s, _) => { Find = Item<HealthRow>(s)?.Entry; Close(); }, "Close this window and show the account in the list").Col(4));
            g.Margin = new Thickness(6, 4);
            return g;
        });
        List.ItemsSource = report.Rows.ToList();
        Closed += (_, _) => { _open = false; _cts?.Cancel(); };

        if (report.Rows.Count == 0)
            Summary.Text = $"> Checked {report.Checked} account(s). No problems found.";
        else
        {
            var counts = report.Rows.GroupBy(r => r.Tag).Select(g => $"{g.Count()} {g.Key}");
            Summary.Text = $"> Checked {report.Checked} account(s): {string.Join(", ", counts)}.\n" +
                "WEAK is an estimate from length and character types. REUSED means one leaked site would expose the others. " +
                "No passwords are shown here and this check sent nothing anywhere.";
        }

        _breach = Ui.Button("CHECK FOR LEAKS (ONLINE)", (_, _) => CheckLeaks(),
            "Looks your passwords up in the public list of leaked passwords without sending them. Uses the internet.");
        _breach.IsVisible = _live.Any(e => e.Password.Length > 0);
        Button dup = Ui.Button($"MOVE {report.ExtraDuplicates.Count} DUPLICATE(S) TO TRASH", (_, _) => { RemoveDuplicates = true; Close(); },
            "Keeps one copy of each, moves the extra copies to the trash");
        dup.IsVisible = report.ExtraDuplicates.Count > 0;
        dup.HorizontalAlignment = HorizontalAlignment.Left;
        Button close = CloseButton();
        close.IsDefault = true;
        var bottom = new DockPanel();
        bottom.Children.Add(close.Dock(Dock.Right));
        bottom.Children.Add(_breach.Dock(Dock.Left));
        bottom.Children.Add(dup);
        Build(bottom);
    }

    /// <summary>The one thing in DPM that uses the internet. It runs only from this button, after a yes.</summary>
    async void CheckLeaks()
    {
        if (_cts != null) { _cts.Cancel(); return; }
        if (!await Msg.YesNo(this,
                "This is the only thing in DPM that uses the internet, and only when you press this button.\n\n" +
                "For each password, DPM sends the first 5 characters of its 40-character SHA-1 fingerprint to " +
                "api.pwnedpasswords.com (Have I Been Pwned). The service sends back all leaked fingerprints that start " +
                "the same way, and the comparison is done on this computer.\n\n" +
                "Never sent: your passwords, their full fingerprints, site names, logins or anything else in the vault.\n\n" +
                "The service does see this computer's internet address and that a password check was made. Go ahead?",
                "DPM // CHECK FOR LEAKS")) return;
        if (!_open || _cts != null) return;

        var cts = _cts = new CancellationTokenSource();
        _breach.Content = "STOP";
        try
        {
            var passwords = _live.Select(x => x.Password).ToList();
            var leaked = await Breach.Check(passwords,
                (done, total) => Dispatcher.UIThread.Post(() => { if (_open && _cts == cts) Summary.Text = $"> Checking for leaks... {done} of {total}"; }),
                cts.Token);
            if (!_open) return;
            _report.Rows.RemoveAll(r => r.Tag == "LEAKED");
            var rows = _live.Where(x => leaked.ContainsKey(x.Password))
                .Select(x => new HealthRow { Tag = "LEAKED", Entry = x, Rank = -1, Detail = $"this password appears {leaked[x.Password]:N0} time(s) in known leaks: change it" })
                .OrderByDescending(r => leaked[r.Entry.Password]).ToList();
            _report.Rows.InsertRange(0, rows);
            List.ItemsSource = _report.Rows.ToList();
            int checkedCount = passwords.Where(p => p.Length > 0).Distinct().Count();
            Summary.Text = rows.Count == 0
                ? $"> Checked {checkedCount} different password(s) against the leak list: none of them is in it."
                : $"> Checked {checkedCount} different password(s) against the leak list: {rows.Count} account(s) use a password that is in it (shown first as LEAKED). " +
                  "LEAKED means the password itself is publicly known, not that this particular account was broken into. Change those passwords.";
        }
        catch (OperationCanceledException) { if (_open) Summary.Text = "> Leak check stopped."; }
        catch (BreachException ex) { if (_open) Summary.Text = "> " + ex.Message; }
        catch (Exception ex) { if (_open) Summary.Text = "> Leak check failed: " + ex.GetType().Name; }
        finally { _cts = null; _breach.Content = "CHECK FOR LEAKS (ONLINE)"; }
    }
}
