using System.Collections.ObjectModel;
using System.Windows;

namespace Dpm;

/// <summary>
/// Deleted accounts wait here (still encrypted in the vault) until restored, deleted forever,
/// or 30 days have passed. The caller saves the vault after the window closes.
/// </summary>
public partial class TrashDialog : Window
{
    readonly ObservableCollection<Entry> _items;

    /// <summary>Entries the user chose to delete for good.</summary>
    public List<Entry> Purged { get; } = new();
    public int Restored { get; private set; }

    public TrashDialog(Window owner, IEnumerable<Entry> deleted)
    {
        InitializeComponent();
        Owner = owner;
        _items = new ObservableCollection<Entry>(deleted.OrderByDescending(e => e.Deleted));
        List.ItemsSource = _items;
        UpdateSummary();
    }

    void UpdateSummary() =>
        Summary.Text = _items.Count == 0
            ? "> The trash is empty."
            : $"> {_items.Count} deleted account(s). They are removed for good 30 days after being deleted.";

    static Entry? EntryOf(object sender) => (sender as FrameworkElement)?.DataContext as Entry;

    void Restore(Entry e)
    {
        e.Deleted = null;
        _items.Remove(e);
        Restored++;
    }

    void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is { } entry) Restore(entry);
        UpdateSummary();
    }

    void RestoreAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (Entry entry in _items.ToList()) Restore(entry);
        UpdateSummary();
    }

    void Forever_Click(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is not { } entry) return;
        if (MessageBox.Show(this, $"Delete {entry.Site} ({entry.Username}) forever?\nThis cannot be undone.", "DPM",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        Purged.Add(entry);
        _items.Remove(entry);
        UpdateSummary();
    }

    void Empty_Click(object sender, RoutedEventArgs e)
    {
        if (_items.Count == 0) return;
        if (MessageBox.Show(this, $"Delete all {_items.Count} account(s) in the trash forever?\nThis cannot be undone.", "DPM",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        Purged.AddRange(_items);
        _items.Clear();
        UpdateSummary();
    }
}
