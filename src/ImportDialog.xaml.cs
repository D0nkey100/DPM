using System.ComponentModel;
using System.Windows;
using System.Windows.Media;

namespace Dpm;

public enum ImportAction { Add, Update, Skip }

/// <summary>One line of the import preview: an account from the file and what will be done with it.</summary>
public class ImportRow : INotifyPropertyChanged
{
    static readonly Brush Amber = new SolidColorBrush(Color.FromRgb(0xFF, 0xB0, 0x00));
    static Brush Green => (Brush)Application.Current.Resources["G"];

    public required Entry Entry { get; init; }
    /// <summary>The vault account with the same site and username but a different password, if any.</summary>
    public Entry? Existing { get; init; }
    public string Status { get; init; } = "NEW";

    public Brush StatusBrush => Status == "NEW" ? Green : Amber;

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

/// <summary>Shows what an import file was understood as, before anything is added to the vault.</summary>
public partial class ImportDialog : Window
{
    readonly List<ImportRow> _rows;
    readonly string? _layoutReport;
    ImportAction _allConflicts = ImportAction.Add;

    public ImportDialog(Window owner, string fileName, List<ImportRow> rows, int duplicates,
                        List<string> skipped, string? layoutReport)
    {
        InitializeComponent();
        Owner = owner;
        _rows = rows;
        _layoutReport = layoutReport;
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

        if (conflicts > 0) ConflictBtn.Visibility = Visibility.Visible;
        ReportBtn.IsEnabled = layoutReport != null;

        if (skipped.Count > 0)
        {
            SkippedPanel.Visibility = Visibility.Visible;
            SkippedTitle.Text = $"> {skipped.Count} line(s) NOT understood - these will not be imported; add them by hand with + NEW:";
            SkippedBox.Text = string.Join(Environment.NewLine, skipped);
        }
        foreach (ImportRow r in rows) r.PropertyChanged += (_, _) => UpdateButtons();
        UpdateButtons();
    }

    void UpdateButtons()
    {
        int n = _rows.Count(r => r.Action != ImportAction.Skip);
        OkBtn.Content = $"IMPORT {n}";
        OkBtn.IsEnabled = n > 0;
        ConflictBtn.Content = "ALL CONFLICTS: " + _allConflicts switch
        {
            ImportAction.Add => "ADD AS NEW",
            ImportAction.Update => "UPDATE OLD",
            _ => "SKIP",
        };
    }

    void Action_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ImportRow row) row.Cycle();
    }

    void AllConflicts_Click(object sender, RoutedEventArgs e)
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

    void ShowPw_Click(object sender, RoutedEventArgs e)
    {
        foreach (ImportRow r in _rows) r.Show = ShowPw.IsChecked == true;
    }

    void Report_Click(object sender, RoutedEventArgs e)
    {
        if (_layoutReport == null) return;
        string path = Path.Combine(AppContext.BaseDirectory, "import-layout.txt");
        try
        {
            File.WriteAllText(path, _layoutReport);
            MessageBox.Show(this,
                "Saved to:\n" + path + "\n\nIt describes where things sit in your sheet, with every value replaced by its shape " +
                "([word], [email], [url]...). It contains no passwords, usernames or site names, so it is safe to show " +
                "to whoever is fixing the importer.", "DPM");
        }
        catch (Exception ex) { MessageBox.Show(this, "Could not save the report: " + ex.Message, "DPM"); }
    }

    void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
