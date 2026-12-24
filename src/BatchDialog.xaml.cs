using System.Windows;

namespace Dpm;

/// <summary>Lists past imports so one of them can be taken back out (its accounts go to the trash).</summary>
public partial class BatchDialog : Window
{
    /// <summary>The import the user chose to undo, if any.</summary>
    public ImportBatch? Chosen { get; private set; }

    public BatchDialog(Window owner, List<ImportBatch> batches)
    {
        InitializeComponent();
        Owner = owner;
        List.ItemsSource = batches;
        Summary.Text = batches.Count == 0
            ? "> No imports found in the vault."
            : "> Imports still in the vault, newest first. MOVE TO TRASH takes out every account that import added " +
              "and that you have not edited since. They stay in the trash for 30 days, so this can be reversed. " +
              "Imports made before this feature existed are recognised by their time and shown as \"earlier import\".";
    }

    void Undo_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ImportBatch batch) return;
        if (MessageBox.Show(this, $"Move the {batch.Entries.Count} account(s) from this import to the trash?", "DPM",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        Chosen = batch;
        Close();
    }
}
