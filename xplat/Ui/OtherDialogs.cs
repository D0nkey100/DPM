using System.Collections.ObjectModel;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Dpm;

/// <summary>
/// Deleted accounts wait here (still encrypted in the vault) until restored, deleted forever,
/// or 30 days have passed. The caller saves the vault after the window closes.
/// </summary>
sealed class TrashDialog : ListDlg
{
    readonly ObservableCollection<Entry> _items;

    /// <summary>Entries the user chose to delete for good.</summary>
    public List<Entry> Purged { get; } = new();
    public int Restored { get; private set; }

    public TrashDialog(IEnumerable<Entry> deleted) : base("DPM // TRASH", 860, 520, 700, 320)
    {
        _items = new ObservableCollection<Entry>(deleted.OrderByDescending(e => e.Deleted));
        List.ItemTemplate = new FuncDataTemplate<Entry>((_, _) =>
        {
            Grid g = Ui.Columns("2*,2*,150,Auto",
                new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0), Children = { Bound("Site", bold: true), Bound("Url", 11, dim: true) } },
                Bound("Username", margin: new Thickness(0, 0, 10, 0)).Col(1),
                Bound("DeletedText", dim: true).Col(2),
                Ui.Row(Ui.RowButton("RESTORE", (s, _) => { if (Item<Entry>(s) is { } e) Restore(e); UpdateSummary(); }),
                       Ui.RowButton("DELETE FOREVER", (s, _) => Forever(Item<Entry>(s)))).Col(3));
            g.Margin = new Thickness(6, 4);
            return g;
        });
        List.ItemsSource = _items;
        Button close = CloseButton();
        close.IsDefault = true;
        var bottom = new DockPanel();
        bottom.Children.Add(close.Dock(Dock.Right));
        bottom.Children.Add(Ui.Row(
            Ui.Button("RESTORE ALL", (_, _) => { foreach (Entry e in _items.ToList()) Restore(e); UpdateSummary(); }),
            Ui.Button("EMPTY TRASH", (_, _) => Empty())));
        Build(bottom);
        UpdateSummary();
    }

    void UpdateSummary() =>
        Summary.Text = _items.Count == 0
            ? "> The trash is empty."
            : $"> {_items.Count} deleted account(s). They are removed for good 30 days after being deleted.";

    void Restore(Entry e)
    {
        e.Deleted = null;
        _items.Remove(e);
        Restored++;
    }

    async void Forever(Entry? entry)
    {
        if (entry == null) return;
        if (!await Msg.YesNo(this, $"Delete {entry.Site} ({entry.Username}) forever?\nThis cannot be undone.")) return;
        if (!_items.Remove(entry)) return;
        Purged.Add(entry);
        UpdateSummary();
    }

    async void Empty()
    {
        if (_items.Count == 0) return;
        if (!await Msg.YesNo(this, $"Delete all {_items.Count} account(s) in the trash forever?\nThis cannot be undone.")) return;
        Purged.AddRange(_items);
        _items.Clear();
        UpdateSummary();
    }
}

/// <summary>Lists past imports so one of them can be taken back out (its accounts go to the trash).</summary>
sealed class BatchDialog : ListDlg
{
    /// <summary>The import the user chose to undo, if any.</summary>
    public ImportBatch? Chosen { get; private set; }

    public BatchDialog(List<ImportBatch> batches) : base("DPM // UNDO AN IMPORT", 820, 460, 680, 300)
    {
        List.ItemTemplate = new FuncDataTemplate<ImportBatch>((_, _) =>
        {
            Button undo = Ui.RowButton("MOVE TO TRASH", (s, _) => Undo(Item<ImportBatch>(s)));
            undo.Padding = new Thickness(8, 2);
            Grid g = Ui.Columns("170,*,130,Auto",
                Bound("WhenText"),
                new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0), Children = { Bound("Source", bold: true), Bound("Sample", 11, dim: true) } }.Col(1),
                Bound("CountText").Col(2),
                undo.Col(3));
            g.Margin = new Thickness(6, 5);
            return g;
        });
        List.ItemsSource = batches;
        Summary.Text = batches.Count == 0
            ? "> No imports found in the vault."
            : "> Imports still in the vault, newest first. MOVE TO TRASH takes out every account that import added " +
              "and that you have not edited since. They stay in the trash for 30 days, so this can be reversed. " +
              "Imports made before this feature existed are recognised by their time and shown as \"earlier import\".";
        Button close = CloseButton();
        close.IsDefault = true;
        close.HorizontalAlignment = HorizontalAlignment.Right;
        Build(close);
    }

    async void Undo(ImportBatch? batch)
    {
        if (batch == null) return;
        if (!await Msg.YesNo(this, $"Move the {batch.Entries.Count} account(s) from this import to the trash?")) return;
        Chosen = batch;
        Close();
    }
}

/// <summary>Shows sites written in more than one way and lets the user rename them to one spelling.</summary>
sealed class TidyDialog : ListDlg
{
    /// <summary>The rows the user ticked, set when RENAME TICKED is pressed.</summary>
    public List<TidyRow>? Chosen { get; private set; }

    public TidyDialog(List<TidyRow> rows) : base("DPM // TIDY SITE NAMES", 860, 520, 700, 320)
    {
        List.ItemTemplate = new FuncDataTemplate<TidyRow>((_, _) =>
        {
            var tick = new CheckBox { Margin = new Thickness(0) };
            tick.Bind(CheckBox.IsCheckedProperty, new Binding("Apply") { Mode = BindingMode.TwoWay });
            TextBlock names = Bound("Names");
            names.TextTrimming = TextTrimming.None;
            names.TextWrapping = TextWrapping.Wrap;
            var target = new TextBox { VerticalAlignment = VerticalAlignment.Center };
            target.Bind(TextBox.TextProperty, new Binding("Target") { Mode = BindingMode.TwoWay });
            Grid g = Ui.Columns("40,*,30,220,110",
                tick,
                new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { names, Bound("Why", 11, dim: true) } }.Col(1),
                Ui.Text("->").Col(2),
                target.Col(3),
                Bound("CountText", margin: new Thickness(10, 0, 0, 0)).Col(4));
            g.Margin = new Thickness(6, 5);
            return g;
        });
        List.ItemsSource = rows;
        Summary.Text = rows.Count == 0
            ? "> Every site is written one way. Nothing to tidy."
            : "> These sites are written in more than one way. Tick a line to rename all its accounts to the name on the right " +
              "(you can type a different one). Lines that are only a guess start unticked. Only the site name changes: " +
              "logins, passwords, notes and addresses are left alone.";
        Button apply = Ui.Button("RENAME TICKED", (_, _) =>
        {
            Chosen = rows.Where(r => r.Apply && (r.Target ?? "").Trim().Length > 0).ToList();
            Close();
        }, minWidth: 130);
        apply.IsEnabled = rows.Count > 0;
        apply.Margin = new Thickness(3, 3, 11, 3);
        StackPanel bottom = Ui.Row(apply, CloseButton());
        bottom.HorizontalAlignment = HorizontalAlignment.Right;
        Build(bottom);
    }
}

/// <summary>
/// The LAN sync window. It only talks to the network while the user has pressed WAIT or CONNECT here,
/// and stops when the window closes. It hands back the other computer's accounts; the main window merges them.
/// </summary>
sealed class SyncDialog : Dlg
{
    readonly byte[] _secret;
    readonly Guid _vaultId;
    readonly Func<List<Entry>> _snapshot;
    readonly TextBox _pass = Ui.Masked(300), _port = new() { Width = 70, MaxLength = 5 }, _address = new() { Width = 190, MaxLength = 45 };
    readonly Button _host, _connect, _close;
    readonly TextBlock _log = Ui.Text("", wrap: true, margin: new Thickness(8, 6));
    CancellationTokenSource? _cts;
    bool _open = true;

    /// <summary>The other computer's accounts, set when a sync succeeded.</summary>
    public List<Entry>? Remote { get; private set; }

    public SyncDialog(byte[] secret, Guid vaultId, Func<List<Entry>> snapshot) : base("DPM // LAN SYNC", 720, 480, resizable: true)
    {
        MinWidth = 620;
        MinHeight = 430;
        _secret = secret;
        _vaultId = vaultId;
        _snapshot = snapshot;
        _port.Text = Sync.DefaultPort.ToString();
        var mine = Sync.LocalAddresses();
        TextBlock addresses = Ui.Text(mine.Count > 0
            ? "This computer's address: " + string.Join("  or  ", mine) + "   (type it on the second computer)"
            : "No local network connection was found on this computer.", dim: true, wrap: true, margin: new Thickness(0, 4, 0, 6));
        _host = Ui.Button("WAIT FOR THE OTHER COMPUTER", async (_, _) => await Run(host: true));
        _host.HorizontalAlignment = HorizontalAlignment.Left;
        _host.Margin = new Thickness(0);
        _connect = Ui.Button("CONNECT", async (_, _) => await Run(host: false));
        _connect.Margin = new Thickness(8, 0, 0, 0);
        _close = Ui.Button("CLOSE", (_, _) => Close(), minWidth: 90);
        _close.HorizontalAlignment = HorizontalAlignment.Right;
        _close.Margin = new Thickness(3, 8, 3, 3);
        TextBlock passLabel = Ui.Text("sync password>");
        passLabel.Width = 150;

        var dock = new DockPanel { Margin = new Thickness(14) };
        dock.Children.Add(Ui.Text("> Syncs this vault with the same vault on another of your computers, over your own network only. " +
            "Both computers must be unlocked with the same dpm-key, and you type the same sync password on both. One computer waits, " +
            "the other connects. Afterwards both hold every account; when the same account differs, the newer change wins.",
            wrap: true, margin: new Thickness(3, 0, 3, 10)).Dock(Dock.Top));
        dock.Children.Add(_close.Dock(Dock.Bottom));
        StackPanel passRow = Ui.Row(passLabel, _pass, Ui.Text("  port>"), _port);
        passRow.Margin = new Thickness(3, 0, 3, 10);
        StackPanel addressRow = Ui.Row(Ui.Text("address of the first>", margin: new Thickness(0, 0, 6, 0)), _address, _connect);
        addressRow.Margin = new Thickness(0, 6, 0, 0);
        dock.Children.Add(Ui.Stack(
            passRow,
            Ui.Framed(Ui.Stack(Ui.Text("ON THE FIRST COMPUTER", bold: true), addresses, _host), padding: new Thickness(8), margin: new Thickness(3, 0, 3, 8)),
            Ui.Framed(Ui.Stack(Ui.Text("ON THE SECOND COMPUTER", bold: true), addressRow), padding: new Thickness(8), margin: new Thickness(3, 0, 3, 8))
        ).Dock(Dock.Top));
        dock.Children.Add(Ui.Framed(new ScrollViewer { Content = _log }));
        Content = dock;
        Closed += (_, _) => { _open = false; _cts?.Cancel(); };
        Opened += (_, _) => _pass.Focus();
    }

    /// <summary>Adds a line to the log. Also called from the network thread.</summary>
    void Say(string line) => Dispatcher.UIThread.Post(() =>
    {
        if (_open) _log.Text += ((_log.Text ?? "").Length > 0 ? "\n" : "") + "> " + line;
    });

    bool Ready(out int port)
    {
        port = 0;
        if ((_pass.Text ?? "").Length < 6) { Say("Type a sync password of at least 6 characters (the same on both computers)."); return false; }
        if (!int.TryParse((_port.Text ?? "").Trim(), out port) || port < 1024 || port > 65535) { Say("The port must be a number from 1024 to 65535 (the same on both computers)."); return false; }
        return true;
    }

    void Enable(bool on)
    {
        _host.IsEnabled = _connect.IsEnabled = _pass.IsEnabled = _port.IsEnabled = _address.IsEnabled = on;
        _close.Content = on ? "CLOSE" : "CANCEL";
    }

    async Task Run(bool host)
    {
        if (_cts != null || !Ready(out int port)) return;
        string address = _address.Text ?? "";
        Enable(false);
        var cts = _cts = new CancellationTokenSource();
        byte[]? key = null;
        try
        {
            string password = _pass.Text ?? "";
            key = await Task.Run(() => Sync.AuthKey(_secret, _vaultId, password));
            List<Entry> mine = _snapshot();
            if (host)
            {
                Say($"Waiting on port {port}. If a firewall asks, allow DPM on private (home) networks only. Now press CONNECT on the other computer.");
                // With one network address, listen on that one only.
                var local = Sync.LocalAddresses();
                System.Net.IPAddress? bind = local.Count == 1 ? System.Net.IPAddress.Parse(local[0]) : null;
                Remote = await Task.Run(() => Sync.Host(key, _vaultId, port, mine, Say, cts.Token, bind));
            }
            else
            {
                Say($"Connecting to {address.Trim()}...");
                Remote = await Task.Run(() => Sync.Connect(address, port, key, _vaultId, mine, cts.Token));
            }
            Close();
        }
        catch (OperationCanceledException) { Say("Stopped."); }
        catch (SyncException ex) { Say(ex.Message); }
        catch (Exception ex) { Say("Sync failed: " + ex.GetType().Name); } // no details: they could describe vault data
        finally
        {
            if (key != null) CryptographicOperations.ZeroMemory(key);
            _cts = null;
            if (_open) Enable(true);
        }
    }
}
