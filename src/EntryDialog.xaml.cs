using System.Windows;

namespace Dpm;

public partial class EntryDialog : Window
{
    readonly Settings _settings;
    bool _ready, _genActive, _settingPass;

    /// <summary>Pass null to create a new entry (starts with a generated password).</summary>
    public EntryDialog(Window owner, Settings settings, Entry? existing)
    {
        InitializeComponent();
        Owner = owner;
        _settings = settings;
        LenSlider.Value = Math.Clamp(settings.GenLength, 8, 64);
        CkLower.IsChecked = settings.GenLower;
        CkUpper.IsChecked = settings.GenUpper;
        CkDigits.IsChecked = settings.GenDigits;
        CkSymbols.IsChecked = settings.GenSymbols;
        LenLabel.Text = "LENGTH " + (int)LenSlider.Value;
        _ready = true;

        if (existing != null)
        {
            SiteBox.Text = existing.Site;
            UrlBox.Text = existing.Url;
            UserBox.Text = existing.Username;
            PassBox.Text = existing.Password;
            NotesBox.Text = existing.Notes;
            if (existing.History.Count > 0)
            {
                HistoryPanel.Visibility = Visibility.Visible;
                HistoryBox.Text = string.Join(Environment.NewLine,
                    existing.History.Select(h => $"until {h.Until.ToLocalTime():yyyy-MM-dd}   {h.Password}"));
            }
            _genActive = false;
        }
        else Generate();
        SiteBox.Focus();
    }

    public string Site => SiteBox.Text.Trim();
    public string Url => UrlBox.Text.Trim();
    public string Username => UserBox.Text.Trim();
    public string Password => PassBox.Text;
    public string Notes => NotesBox.Text;

    void Generate()
    {
        _settingPass = true;
        PassBox.Text = PasswordGen.Generate((int)LenSlider.Value, CkLower.IsChecked == true,
            CkUpper.IsChecked == true, CkDigits.IsChecked == true, CkSymbols.IsChecked == true);
        _settingPass = false;
        _genActive = true;
    }

    void Gen_Click(object sender, RoutedEventArgs e) => Generate();

    void PassBox_TextChanged(object sender, RoutedEventArgs e)
    {
        if (!_settingPass) _genActive = false; // typed by hand: stop overwriting it
    }

    void Opt_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        LenLabel.Text = "LENGTH " + (int)LenSlider.Value;
        _settings.GenLength = (int)LenSlider.Value;
        _settings.GenLower = CkLower.IsChecked == true;
        _settings.GenUpper = CkUpper.IsChecked == true;
        _settings.GenDigits = CkDigits.IsChecked == true;
        _settings.GenSymbols = CkSymbols.IsChecked == true;
        if (_genActive) Generate();
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        if (Site.Length == 0 && Url.Length == 0)
        {
            MessageBox.Show(this, "Enter a site name or URL.", "DPM");
            return;
        }
        DialogResult = true;
    }
}
