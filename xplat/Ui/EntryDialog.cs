using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Dpm;

/// <summary>Add or edit one account, with the password generator.</summary>
sealed class EntryDialog : Dlg
{
    readonly Settings _settings;
    readonly TextBox _site = new(), _url = new(), _user = new(), _pass = new(), _notes;
    readonly Slider _len;
    readonly CheckBox _lower = new() { Content = "a-z" }, _upper = new() { Content = "A-Z" },
                      _digits = new() { Content = "0-9" }, _symbols = new() { Content = "#$%" };
    readonly TextBlock _lenLabel = Ui.Text();
    readonly bool _ready;
    bool _genActive, _settingPass;

    public bool Saved { get; private set; }
    public string Site => (_site.Text ?? "").Trim();
    public string Url => (_url.Text ?? "").Trim();
    public string Username => (_user.Text ?? "").Trim();
    public string Password => _pass.Text ?? "";
    public string Notes => _notes.Text ?? "";

    /// <summary>Pass null to create a new entry (starts with a generated password).</summary>
    public EntryDialog(Settings settings, Entry? existing) : base("DPM // ENTRY", 560)
    {
        _settings = settings;
        _notes = new TextBox { AcceptsReturn = true, Height = 64, TextWrapping = TextWrapping.Wrap };
        _len = new Slider
        {
            Minimum = 8, Maximum = 64, Width = 150, TickFrequency = 1, IsSnapToTickEnabled = true,
            VerticalAlignment = VerticalAlignment.Center, Value = Math.Clamp(settings.GenLength, 8, 64),
        };
        _lower.IsChecked = settings.GenLower;
        _upper.IsChecked = settings.GenUpper;
        _digits.IsChecked = settings.GenDigits;
        _symbols.IsChecked = settings.GenSymbols;
        _lenLabel.Width = 80;
        _lenLabel.Text = "LENGTH " + (int)_len.Value;
        _len.ValueChanged += (_, _) => OptionsChanged();
        foreach (CheckBox c in new[] { _lower, _upper, _digits, _symbols }) c.IsCheckedChanged += (_, _) => OptionsChanged();
        _pass.TextChanged += (_, _) => { if (!_settingPass) _genActive = false; }; // typed by hand: stop overwriting it

        var passRow = new DockPanel();
        passRow.Children.Add(Ui.Button("GENERATE", (_, _) => Generate()).Dock(Dock.Right));
        passRow.Children.Add(_pass);

        var panel = Ui.Stack(
            Ui.Text("> SITE NAME", margin: new Thickness(3, 0)), _site,
            Ui.Text("> URL", margin: new Thickness(3, 6, 3, 0)), _url,
            Ui.Text("> USERNAME / EMAIL", margin: new Thickness(3, 6, 3, 0)), _user,
            Ui.Text("> PASSWORD", margin: new Thickness(3, 6, 3, 0)), passRow,
            new StackPanel
            {
                Orientation = Orientation.Horizontal, Margin = new Thickness(3, 2, 3, 0),
                Children = { _lenLabel, _len, _lower, _upper, _digits, _symbols },
            },
            Ui.Text("> NOTES", margin: new Thickness(3, 8, 3, 0)), _notes);

        if (existing != null)
        {
            _site.Text = existing.Site;
            _url.Text = existing.Url;
            _user.Text = existing.Username;
            _settingPass = true;
            _pass.Text = existing.Password;
            _settingPass = false;
            _notes.Text = existing.Notes;
            if (existing.History.Count > 0)
            {
                var history = new TextBox
                {
                    IsReadOnly = true, MaxHeight = 84, TextWrapping = TextWrapping.NoWrap,
                    Text = string.Join(Environment.NewLine, existing.History.Select(h => $"until {h.Until.ToLocalTime():yyyy-MM-dd}   {h.Password}")),
                };
                history.Classes.Add("dim");
                panel.Children.Add(Ui.Text("> OLD PASSWORDS (newest first)", margin: new Thickness(3, 8, 3, 0)));
                panel.Children.Add(history);
            }
        }
        else Generate();

        Button save = Ui.Button("SAVE", async (_, _) =>
        {
            if (Site.Length == 0 && Url.Length == 0) { await Msg.Info(this, "Enter a site name or URL."); return; }
            Saved = true;
            Close();
        }, minWidth: 90);
        save.IsDefault = true;
        panel.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0),
            Children = { save, Ui.Button("CANCEL", (_, _) => Close(), minWidth: 90) },
        });
        Content = new Border { BorderThickness = new Thickness(1), Margin = new Thickness(8), Padding = new Thickness(12), Child = panel }
            .Res(Border.BorderBrushProperty, "GDim");
        _ready = true;
        Opened += (_, _) => _site.Focus();
    }

    void Generate()
    {
        _settingPass = true;
        _pass.Text = PasswordGen.Generate((int)_len.Value, _lower.IsChecked == true, _upper.IsChecked == true,
            _digits.IsChecked == true, _symbols.IsChecked == true);
        _settingPass = false;
        _genActive = true;
    }

    void OptionsChanged()
    {
        if (!_ready) return;
        _lenLabel.Text = "LENGTH " + (int)_len.Value;
        _settings.GenLength = (int)_len.Value;
        _settings.GenLower = _lower.IsChecked == true;
        _settings.GenUpper = _upper.IsChecked == true;
        _settings.GenDigits = _digits.IsChecked == true;
        _settings.GenSymbols = _symbols.IsChecked == true;
        if (_genActive) Generate();
    }
}
