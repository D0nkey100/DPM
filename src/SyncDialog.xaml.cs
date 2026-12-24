using System.Security.Cryptography;
using System.Windows;

namespace Dpm;

/// <summary>
/// The LAN sync window. It only talks to the network while the user has pressed WAIT or CONNECT here,
/// and stops when the window closes. It hands back the other computer's accounts; the main window merges them.
/// </summary>
public partial class SyncDialog : Window
{
    readonly byte[] _secret;
    readonly Guid _vaultId;
    readonly Func<List<Entry>> _snapshot;
    CancellationTokenSource? _cts;

    /// <summary>The other computer's accounts, set when a sync succeeded.</summary>
    public List<Entry>? Remote { get; private set; }

    public SyncDialog(Window owner, byte[] secret, Guid vaultId, Func<List<Entry>> snapshot)
    {
        InitializeComponent();
        Owner = owner;
        _secret = secret;
        _vaultId = vaultId;
        _snapshot = snapshot;
        PortBox.Text = Sync.DefaultPort.ToString();
        var mine = Sync.LocalAddresses();
        Addresses.Text = mine.Count > 0
            ? "This computer's address: " + string.Join("  or  ", mine) + "   (type it on the second computer)"
            : "No local network connection was found on this computer.";
        Closed += (_, _) => _cts?.Cancel();
        Loaded += (_, _) => Pass.Focus();
    }

    void Say(string line) => Dispatcher.Invoke(() => Log.Text += (Log.Text.Length > 0 ? "\n" : "") + "> " + line);

    bool Ready(out int port)
    {
        port = 0;
        if (Pass.Password.Length < 6) { Say("Type a sync password of at least 6 characters (the same on both computers)."); return false; }
        if (!int.TryParse(PortBox.Text.Trim(), out port) || port < 1024 || port > 65535) { Say("The port must be a number from 1024 to 65535 (the same on both computers)."); return false; }
        return true;
    }

    async Task Run(bool host)
    {
        if (!Ready(out int port)) return;
        string address = AddressBox.Text;
        HostBtn.IsEnabled = ConnectBtn.IsEnabled = Pass.IsEnabled = PortBox.IsEnabled = AddressBox.IsEnabled = false;
        CloseBtn.Content = "CANCEL";
        _cts = new CancellationTokenSource();
        byte[]? key = null;
        try
        {
            string password = Pass.Password;
            key = await Task.Run(() => Sync.AuthKey(_secret, _vaultId, password));
            List<Entry> mine = _snapshot();
            if (host)
            {
                Say($"Waiting on port {port}. If Windows asks, allow DPM on private networks only. Now press CONNECT on the other computer.");
                // With one network address, listen on that one only.
                var local = Sync.LocalAddresses();
                System.Net.IPAddress? bind = local.Count == 1 ? System.Net.IPAddress.Parse(local[0]) : null;
                Remote = await Task.Run(() => Sync.Host(key, _vaultId, port, mine, Say, _cts.Token, bind));
            }
            else
            {
                Say($"Connecting to {address.Trim()}...");
                Remote = await Task.Run(() => Sync.Connect(address, port, key, _vaultId, mine, _cts.Token));
            }
            Close();
        }
        catch (OperationCanceledException) { if (IsLoaded) Say("Stopped."); }
        catch (SyncException ex) { Say(ex.Message); }
        catch (Exception ex) { Say("Sync failed: " + ex.GetType().Name); } // no details: they could describe vault data
        finally
        {
            if (key != null) CryptographicOperations.ZeroMemory(key);
            _cts = null;
            HostBtn.IsEnabled = ConnectBtn.IsEnabled = Pass.IsEnabled = PortBox.IsEnabled = AddressBox.IsEnabled = true;
            CloseBtn.Content = "CLOSE";
        }
    }

    async void Host_Click(object sender, RoutedEventArgs e) => await Run(host: true);

    async void Connect_Click(object sender, RoutedEventArgs e) => await Run(host: false);
}
