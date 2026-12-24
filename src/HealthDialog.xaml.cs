using System.Windows;

namespace Dpm;

public partial class HealthDialog : Window
{
    /// <summary>Set when the user pressed FIND on a line.</summary>
    public Entry? Find { get; private set; }
    /// <summary>Set when the user asked for the extra copies to be moved to the trash.</summary>
    public bool RemoveDuplicates { get; private set; }

    readonly HealthReport _report;
    readonly List<Entry> _live;
    CancellationTokenSource? _cts;

    public HealthDialog(Window owner, HealthReport report, IEnumerable<Entry>? live = null)
    {
        InitializeComponent();
        Owner = owner;
        _report = report;
        _live = live?.ToList() ?? new();
        List.ItemsSource = report.Rows;
        if (_live.Any(e => e.Password.Length > 0)) BreachBtn.Visibility = Visibility.Visible;
        Closed += (_, _) => _cts?.Cancel();

        if (report.Rows.Count == 0)
            Summary.Text = $"> Checked {report.Checked} account(s). No problems found.";
        else
        {
            var counts = report.Rows.GroupBy(r => r.Tag).Select(g => $"{g.Count()} {g.Key}");
            Summary.Text = $"> Checked {report.Checked} account(s): {string.Join(", ", counts)}.\n" +
                "WEAK is an estimate from length and character types. REUSED means one leaked site would expose the others. " +
                "No passwords are shown here and this check sent nothing anywhere.";
        }
        if (report.ExtraDuplicates.Count > 0)
        {
            DupBtn.Visibility = Visibility.Visible;
            DupBtn.Content = $"MOVE {report.ExtraDuplicates.Count} DUPLICATE(S) TO TRASH";
        }
    }

    /// <summary>The one thing in DPM that uses the internet. It runs only from this button, after a yes.</summary>
    async void Breach_Click(object sender, RoutedEventArgs e)
    {
        if (_cts != null) { _cts.Cancel(); return; }
        if (MessageBox.Show(this,
                "This is the only thing in DPM that uses the internet, and only when you press this button.\n\n" +
                "For each password, DPM sends the first 5 characters of its 40-character SHA-1 fingerprint to " +
                "api.pwnedpasswords.com (Have I Been Pwned). The service sends back all leaked fingerprints that start " +
                "the same way, and the comparison is done on this computer.\n\n" +
                "Never sent: your passwords, their full fingerprints, site names, logins or anything else in the vault.\n\n" +
                "The service does see this computer's internet address and that a password check was made. Go ahead?",
                "DPM // CHECK FOR LEAKS", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;

        _cts = new CancellationTokenSource();
        BreachBtn.Content = "STOP";
        try
        {
            var passwords = _live.Select(x => x.Password).ToList();
            var leaked = await Breach.Check(passwords, (done, total) => Dispatcher.Invoke(() => Summary.Text = $"> Checking for leaks... {done} of {total}"), _cts.Token);
            _report.Rows.RemoveAll(r => r.Tag == "LEAKED");
            var rows = _live.Where(x => leaked.ContainsKey(x.Password))
                .Select(x => new HealthRow { Tag = "LEAKED", Entry = x, Rank = -1, Detail = $"this password appears {leaked[x.Password]:N0} time(s) in known leaks: change it" })
                .OrderByDescending(r => leaked[r.Entry.Password]).ToList();
            _report.Rows.InsertRange(0, rows);
            List.ItemsSource = null;
            List.ItemsSource = _report.Rows;
            int checkedCount = passwords.Where(p => p.Length > 0).Distinct().Count();
            Summary.Text = rows.Count == 0
                ? $"> Checked {checkedCount} different password(s) against the leak list: none of them is in it."
                : $"> Checked {checkedCount} different password(s) against the leak list: {rows.Count} account(s) use a password that is in it (shown first as LEAKED). " +
                  "LEAKED means the password itself is publicly known, not that this particular account was broken into. Change those passwords.";
        }
        catch (OperationCanceledException) { if (IsLoaded) Summary.Text = "> Leak check stopped."; }
        catch (BreachException ex) { Summary.Text = "> " + ex.Message; }
        catch (Exception ex) { Summary.Text = "> Leak check failed: " + ex.GetType().Name; }
        finally { _cts = null; BreachBtn.Content = "CHECK FOR LEAKS (ONLINE)"; }
    }

    void Find_Click(object sender, RoutedEventArgs e)
    {
        Find = ((sender as FrameworkElement)?.DataContext as HealthRow)?.Entry;
        Close();
    }

    void Dup_Click(object sender, RoutedEventArgs e)
    {
        RemoveDuplicates = true;
        Close();
    }
}
