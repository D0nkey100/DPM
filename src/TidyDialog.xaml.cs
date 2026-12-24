using System.Windows;

namespace Dpm;

/// <summary>Shows sites written in more than one way and lets the user rename them to one spelling.</summary>
public partial class TidyDialog : Window
{
    readonly List<TidyRow> _rows;

    /// <summary>The rows the user ticked, set when RENAME TICKED is pressed.</summary>
    public List<TidyRow>? Chosen { get; private set; }

    public TidyDialog(Window owner, List<TidyRow> rows)
    {
        InitializeComponent();
        Owner = owner;
        _rows = rows;
        List.ItemsSource = rows;
        ApplyBtn.IsEnabled = rows.Count > 0;
        Summary.Text = rows.Count == 0
            ? "> Every site is written one way. Nothing to tidy."
            : "> These sites are written in more than one way. Tick a line to rename all its accounts to the name on the right " +
              "(you can type a different one). Lines that are only a guess start unticked. Only the site name changes: " +
              "logins, passwords, notes and addresses are left alone.";
    }

    void Apply_Click(object sender, RoutedEventArgs e)
    {
        Chosen = _rows.Where(r => r.Apply && r.Target.Trim().Length > 0).ToList();
        Close();
    }
}
