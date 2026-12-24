using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Dpm;

/// <summary>The header line of one website group in the account list.</summary>
sealed class GroupHead : INotifyPropertyChanged
{
    public required string Name { get; init; }
    public required List<Entry> Items { get; init; }
    public string CountText => $"{Items.Count} account(s)";

    bool _expanded;
    public bool Expanded
    {
        get => _expanded;
        set { _expanded = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Mark))); }
    }
    public string Mark => _expanded ? "[-] " : "[+] ";

    public event PropertyChangedEventHandler? PropertyChanged;
}

sealed class MainWindow : Window
{
    static readonly TimeSpan IdleLock = TimeSpan.FromMinutes(10);
    static readonly TimeSpan ClipboardLife = TimeSpan.FromSeconds(20);

    readonly string _dataDir, _vaultPath, _settingsPath, _backupDir;

    Settings _settings;
    byte[]? _secret;                 // only set while unlocked
    Guid _vaultId;
    bool _viaRecovery;
    bool _busy;
    int _session;                    // goes up at every unlock and lock, so work that waited on a dialog can tell
    readonly List<Entry> _all = new();   // everything in the vault, including the trash
    IEnumerable<Entry> Live => _all.Where(x => x.Deleted == null);
    Entry? _lastDeleted;
    bool _dirty;                          // vault changed since the last backup copy
    readonly ObservableCollection<object> _view = new();   // GroupHead and Entry items, in display order
    readonly HashSet<string> _toggledGroups = new(StringComparer.OrdinalIgnoreCase);

    DateTime _lastInput = DateTime.UtcNow, _lastTick = DateTime.UtcNow;
    string? _clipText;
    DateTime _clipClearAt;
    bool _closing;

    readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromSeconds(1.5) };
    readonly DispatcherTimer _rain = new() { Interval = TimeSpan.FromMilliseconds(110) };
    readonly Random _rng = new();
    const string RainChars = "0123456789ABCDEF<>[]{}/\\|=+-*#$%&:;";
    readonly char[] _rainA = new char[420], _rainB = new char[420];

    // controls
    readonly TextBlock _rainTop, _rainBottom, _stateText, _lockTitle, _lockInfo, _lockMsg, _statusText, _passLabel;
    readonly StackPanel _lockView;
    readonly DockPanel _mainView;
    readonly TextBox _keyPathBox = new(), _passBox = Ui.Masked(), _searchBox = new();
    readonly Button _unlockBtn, _recoveryBtn, _createBtn, _browseBtn, _foldBtn;
    readonly ListBox _list = new();
    readonly MenuItem _themeMenu = new() { Header = "Theme" };

    bool Unlocked => _secret != null;

    public MainWindow()
    {
        _dataDir = DataLocation.Find();
        _vaultPath = Path.Combine(_dataDir, "vault.dpm");
        _settingsPath = Path.Combine(_dataDir, "settings.json");
        _backupDir = Path.Combine(_dataDir, "backups");
        _settings = AppSettings.Load(_settingsPath);
        _settings.Theme = App.ApplyTheme(_settings.Theme);

        Title = "DPM";
        Width = 1120;
        Height = 680;
        MinWidth = 940;
        MinHeight = 460;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = App.Icon;
        FontFamily = App.Mono;
        FontSize = 13;
        this.Res(BackgroundProperty, "WinBg").Res(ForegroundProperty, "G");

        // ----- header -----
        _stateText = Ui.Text("[ LOCKED ]").Dock(Dock.Right);
        TextBlock title = Ui.Text("DPM :: PASSWORD VAULT", 16, bold: true).Res(EffectProperty, "Glow");
        var headerRow = new DockPanel();
        headerRow.Children.Add(_stateText);
        headerRow.Children.Add(title);
        var header = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(10, 6), Child = headerRow }
            .Res(Border.BorderBrushProperty, "GDark").Dock(Dock.Top);

        // ----- lock screen -----
        _lockTitle = Ui.Text("> VAULT LOCKED_", 24, margin: new Thickness(3, 0, 3, 12)).Res(EffectProperty, "Glow");
        _lockInfo = Ui.Text("", wrap: true, margin: new Thickness(3, 0, 3, 10));
        _browseBtn = Ui.Button("BROWSE", (_, _) => BrowseKeyFile(), "Point to the key file").Dock(Dock.Right);
        var keyRow = new DockPanel();
        keyRow.Children.Add(_browseBtn);
        keyRow.Children.Add(_keyPathBox);
        _keyPathBox.TextChanged += (_, _) => { if (!Unlocked) { _settings.KeyPath = AppSettings.CleanPath(_keyPathBox.Text); UpdateLockInfo(); } };
        _passLabel = Ui.Text("> PASSPHRASE", margin: new Thickness(3, 6, 3, 0));
        _unlockBtn = Ui.Button("UNLOCK", (_, _) => UnlockClick());
        _unlockBtn.Padding = new Thickness(16, 7);
        _unlockBtn.IsDefault = true;
        _recoveryBtn = Ui.Button("USE RECOVERY KEY", (_, _) => RecoveryClick());
        _recoveryBtn.Padding = new Thickness(16, 7);
        _recoveryBtn.Classes.Add("dimBorder");
        _createBtn = Ui.Button("CREATE NEW VAULT", (_, _) => CreateClick());
        _createBtn.Padding = new Thickness(16, 7);
        StackPanel lockButtons = Ui.Row(_unlockBtn, _recoveryBtn, _createBtn);
        lockButtons.Margin = new Thickness(0, 7, 0, 0);
        _lockMsg = Ui.Text("", wrap: true, margin: new Thickness(3, 12, 3, 0));
        _lockMsg.MinHeight = 40;
        _lockView = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Width = 620,
            Children =
            {
                _lockTitle, _lockInfo,
                Ui.Text("> KEY FILE (on your USB drive)", margin: new Thickness(3, 0)), keyRow,
                _passLabel, _passBox, lockButtons, _lockMsg,
            },
        };

        // ----- unlocked view -----
        _foldBtn = Ui.Button("FOLD", (_, _) => FoldClick(), "Collapse or expand all website groups");
        Button export = Ui.Button("EXPORT", tip: "Quick export");
        export.Flyout = Menu(
            Item("Fancy text document (.txt) - full readable list", () => QuickExport("txt", "Text document")),
            Item("Browser CSV (.csv) - import into Chrome / Edge / Firefox", () => QuickExport("csv", "Browser CSV")),
            Item("JSON (.json) - can be imported back into DPM", () => QuickExport("json", "JSON")));
        Button menu = Ui.Button("MENU", tip: "Trash, backups, sync, theme, key");
        menu.Flyout = Menu(
            Item("Tidy site names...", TidyClick),
            Item("LAN sync with another computer...", SyncClick),
            Item("Undo an import...", UndoImportClick),
            Item("Trash...", TrashClick),
            new Separator(),
            Item("Restore a backup...", RestoreBackupClick),
            Item("Open backups folder", OpenBackupsClick),
            Item("Also back up to another folder...", ExtraBackupClick),
            new Separator(),
            _themeMenu,
            new Separator(),
            Item("Show recovery key...", () => ShowRecoveryKey(firstTime: false)),
            Item("Change key file passphrase...", ChangePassphraseClick),
            Item("Make a new key file...", NewKeyFileClick));
        RebuildThemeMenu();

        string cmd = Ui.CommandKeyName;
        var top = new DockPanel { Margin = new Thickness(6, 6, 6, 2) };
        top.Children.Add(Ui.Row(
            Ui.Button("+ NEW", (_, _) => NewClick(), $"Add an account ({cmd}+N)"),
            Ui.Button("GEN", (_, _) => QuickGenClick(), "Generate a new password and copy it"),
            Ui.Button("IMPORT", (_, _) => ImportClick(), "Import an Excel sheet, CSV or browser export"),
            export,
            _foldBtn,
            Ui.Button("CHECK", (_, _) => CheckClick(), "Password health check: weak, reused and duplicate passwords"),
            menu,
            Ui.Button("LOCK", (_, _) => Lock(""), $"Lock now ({cmd}+L)")).Dock(Dock.Right));
        top.Children.Add(Ui.Text("search>", margin: new Thickness(3, 0, 2, 0)).Dock(Dock.Left));
        top.Children.Add(_searchBox);
        _searchBox.TextChanged += (_, _) => { if (Unlocked) RefreshView(); };

        _statusText = Ui.Text("").Trim();
        var statusBar = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(10, 4), Child = _statusText }
            .Res(Border.BorderBrushProperty, "GDark");

        _list.Margin = new Thickness(6, 2);
        _list.ItemsSource = _view;
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.DataTemplates.Add(new FuncDataTemplate<GroupHead>((_, _) => HeadView()));
        _list.DataTemplates.Add(new FuncDataTemplate<Entry>((_, _) => EntryView()));
        _list.DoubleTapped += ListDoubleTapped;

        _mainView = new DockPanel { IsVisible = false };
        _mainView.Children.Add(top.Dock(Dock.Top));
        _mainView.Children.Add(statusBar.Dock(Dock.Bottom));
        _mainView.Children.Add(_list);

        // ----- frame -----
        var body = new DockPanel();
        body.Children.Add(header);
        body.Children.Add(new Grid { Children = { _lockView, _mainView } });
        var framed = new Grid
        {
            Children =
            {
                // Glowing outline (an empty border, so only the line glows, not the text)
                new Border { BorderThickness = new Thickness(1), IsHitTestVisible = false }
                    .Res(Border.BorderBrushProperty, "G").Res(EffectProperty, "Glow"),
                new Border { Margin = new Thickness(1), Child = body }.Res(Border.BackgroundProperty, "Panel"),
            },
        };
        _rainTop = RainLine(new Thickness(0, 0, 0, 4)).Dock(Dock.Top);
        _rainBottom = RainLine(new Thickness(0, 4, 0, 0)).Dock(Dock.Bottom);
        var outer = new DockPanel { Margin = new Thickness(10, 4) };
        outer.Children.Add(_rainTop);
        outer.Children.Add(_rainBottom);
        outer.Children.Add(framed);
        Content = outer;

        // ----- behaviour -----
        _keyPathBox.Text = _settings.KeyPath;
        for (int i = 0; i < _rainA.Length; i++) { _rainA[i] = RainChar(); _rainB[i] = RainChar(); }
        _rain.Tick += (_, _) => RainTick();
        _rain.Start();
        _watch.Tick += (_, _) => WatchTick();
        _watch.Start();

        // Only a mouse that really moved counts as activity.
        Point lastMouse = default;
        AddHandler(PointerMovedEvent, (_, e) =>
        {
            Point at = e.GetPosition(this);
            if (at == lastMouse) return;
            lastMouse = at;
            _lastInput = DateTime.UtcNow;
        }, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        Dlg.Activity = () => _lastInput = DateTime.UtcNow;
        Closing += OnClosing;
        ShowLockScreen("");
    }

    static TextBlock RainLine(Thickness margin)
    {
        var t = new TextBlock { FontSize = 10, Opacity = 0.8, TextWrapping = TextWrapping.NoWrap, Margin = margin, ClipToBounds = true };
        return t.Res(TextBlock.ForegroundProperty, "GDim");
    }

    char RainChar() => _rng.Next(5) == 0 ? ' ' : RainChars[_rng.Next(RainChars.Length)];

    void RainTick()
    {
        if (WindowState == WindowState.Minimized) return;
        for (int i = 0; i < 14; i++)
        {
            _rainA[_rng.Next(_rainA.Length)] = RainChar();
            _rainB[_rng.Next(_rainB.Length)] = RainChar();
        }
        _rainTop.Text = new string(_rainA);
        _rainBottom.Text = new string(_rainB);
    }

    // ---------- menus / settings ----------

    static MenuFlyout Menu(params Control[] items)
    {
        var m = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        foreach (Control c in items) m.Items.Add(c);
        return m;
    }

    static MenuItem Item(string header, Action click)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => click();
        return item;
    }

    void RebuildThemeMenu()
    {
        _themeMenu.Items.Clear();
        foreach (var t in App.Themes)
        {
            string name = t.Name;
            _themeMenu.Items.Add(Item((name == _settings.Theme ? "[x] " : "[ ] ") + name, () =>
            {
                _settings.Theme = App.ApplyTheme(name);
                RebuildThemeMenu();
                SaveSettings();
                Status("Theme: " + _settings.Theme);
            }));
        }
    }

    void SaveSettings() => AppSettings.Save(_settingsPath, _settings);

    // ---------- lock screen ----------

    void ShowLockScreen(string message)
    {
        _mainView.IsVisible = false;
        _lockView.IsVisible = true;
        _stateText.Text = "[ LOCKED ]";
        _lockMsg.Text = message;
        bool hasVault = File.Exists(_vaultPath);
        _passLabel.IsVisible = _passBox.IsVisible = _unlockBtn.IsVisible = _recoveryBtn.IsVisible = hasVault;
        _createBtn.IsVisible = !hasVault;
        _lockTitle.Text = hasVault ? "> VAULT LOCKED_" : "> NO VAULT YET_";
        _passBox.Text = "";
        UpdateLockInfo();
        if (hasVault && _settings.KeyPath.Length > 0) _passBox.Focus();
    }

    void UpdateLockInfo()
    {
        if (File.Exists(_vaultPath))
        {
            string key = _settings.KeyPath.Length == 0 ? "(not chosen yet - type the path below or press BROWSE)"
                : _settings.KeyPath + "   " + (File.Exists(_settings.KeyPath) ? "[ FOUND ]" : "[ NOT FOUND - insert the key drive ]");
            _lockInfo.Text = $"vault    : {_vaultPath}\nkey file : {key}\nsign-in  : key file + its passphrase";
        }
        else
        {
            _lockInfo.Text =
                "Creating a vault makes a random 256-bit key and stores it in a text file, best kept on a USB drive. " +
                "That file is itself locked with a passphrase you choose, so opening the vault needs the key file " +
                "AND the passphrase.\n\n" +
                "To use a vault you already have on another computer instead: close DPM, copy its vault.dpm into\n" +
                _dataDir + "\nand start DPM again.";
        }
    }

    void SetBusy(bool busy)
    {
        _busy = busy;
        _unlockBtn.IsEnabled = _createBtn.IsEnabled = _recoveryBtn.IsEnabled = _browseBtn.IsEnabled = !busy;
        _keyPathBox.IsEnabled = _passBox.IsEnabled = !busy;
    }

    async void BrowseKeyFile()
    {
        if (_busy || Unlocked) return;
        string? start = null;
        try { if (_settings.KeyPath.Length > 0) start = Path.GetDirectoryName(_settings.KeyPath); } catch { }
        string? path = File.Exists(_vaultPath)
            ? await Ui.OpenFile(this, "Choose your DPM key file", start, ("DPM key file (*.txt)", new[] { "*.txt" }), ("All files", new[] { "*" }))
            : await Ui.SaveFile(this, "Where should the new key file be written? (best: a USB drive)", "dpm-key", "txt", start, "DPM key file");
        if (path == null || Unlocked) return;
        _keyPathBox.Text = path;
        if (File.Exists(_vaultPath)) { SaveSettings(); _passBox.Focus(); }
    }

    async void CreateClick()
    {
        if (_busy || Unlocked || File.Exists(_vaultPath)) return;
        string keyPath = AppSettings.CleanPath(_keyPathBox.Text);
        if (keyPath.Length == 0)
        {
            _lockMsg.Text = "First say where the key file goes: type a full path (for example a file named dpm-key.txt on your USB drive) or press BROWSE.";
            return;
        }
        if (File.Exists(keyPath) && !await Msg.YesNo(this,
                $"{keyPath} already exists.\nReplace it? Any vault that used the old key file will no longer open with it."))
            return;
        string? passphrase = await PassphraseDialog.Ask(this, "DPM // NEW VAULT",
            "Choose the passphrase for the key file. You type it every time you unlock the vault, so it must be one you can " +
            "remember; a few random words work well. Whoever has the key file, the vault and this passphrase can open the vault.");
        if (passphrase == null || _busy || Unlocked) return;

        SetBusy(true);
        try
        {
            _lockMsg.Text = "Creating the key file and the vault...";
            UnlockResult made = await Task.Run(() => VaultOps.Create(_vaultPath, keyPath, passphrase));
            if (!made.Ok) { _lockMsg.Text = made.Error; return; }
            _settings.KeyPath = keyPath;
            SaveSettings();
            EnterUnlocked(made, viaRecovery: false);
            ShowRecoveryKey(firstTime: true);
        }
        finally { SetBusy(false); }
    }

    async void UnlockClick()
    {
        if (_busy || Unlocked) return;
        SetBusy(true);
        try
        {
            string keyPath = _settings.KeyPath, passphrase = _passBox.Text ?? "";
            _lockMsg.Text = "Checking the passphrase...";
            UnlockResult got = await Task.Run(() => VaultOps.Unlock(_vaultPath, keyPath, passphrase));
            if (!got.Ok)
            {
                _lockMsg.Text = got.Error;
                _passBox.SelectAll();
                return;
            }
            SaveSettings(); // remembers the key file that worked
            EnterUnlocked(got, viaRecovery: false);
        }
        finally
        {
            SetBusy(false);
            if (!Unlocked) _passBox.Focus();
        }
    }

    async void RecoveryClick()
    {
        if (_busy || Unlocked) return;
        string? text = await Msg.Input(this, "DPM // RECOVERY KEY",
            "Type the recovery key you wrote down when the vault was created (64 letters and digits).", "", false);
        if (text == null || _busy || Unlocked) return;
        UnlockResult got = VaultOps.UnlockWithRecoveryKey(_vaultPath, text);
        if (!got.Ok) { _lockMsg.Text = got.Error; return; }
        EnterUnlocked(got, viaRecovery: true);
        Status("Unlocked with the recovery key. Use MENU > Make a new key file to set up a drive again.");
    }

    void EnterUnlocked(UnlockResult opened, bool viaRecovery)
    {
        ++_session;
        _secret = opened.Secret;
        _vaultId = opened.VaultId;
        _viaRecovery = viaRecovery;
        _all.Clear();
        _all.AddRange(opened.Entries);
        _toggledGroups.Clear();
        Backup(overwrite: false); // today's copy, taken before anything is changed
        if (VaultOps.PurgeTrash(_all, DateTime.UtcNow) > 0) SaveVault();
        _lastInput = _lastTick = DateTime.UtcNow;
        _passBox.Text = "";
        _lockMsg.Text = "";
        _lockView.IsVisible = false;
        _mainView.IsVisible = true;
        _stateText.Text = "[ UNLOCKED ]";
        _searchBox.Text = "";
        RefreshView();
        Status($"{Live.Count()} account(s) loaded.");
        _searchBox.Focus();
    }

    void WipeSecret()
    {
        if (_secret != null) CryptographicOperations.ZeroMemory(_secret);
        _secret = null;
    }

    void Lock(string message)
    {
        ++_session;
        Dlg.CloseAll();
        if (Unlocked) Backup(_dirty);
        _lastDeleted = null;
        WipeSecret();
        _all.Clear();
        _view.Clear();
        _searchBox.Text = "";
        _statusText.Text = "";
        _ = ClearClipboardIfOurs();
        ShowLockScreen(message);
    }

    /// <summary>For the emergency exit: forget the key and everything decrypted, without touching the disk or the screen.</summary>
    public void Panic()
    {
        ++_session;
        WipeSecret();
        _all.Clear();
        _lastDeleted = null;
        _clipText = null;
    }

    void WatchTick()
    {
        DateTime now = DateTime.UtcNow;
        TimeSpan gap = now - _lastTick;
        _lastTick = now;
        if (_clipText != null && now >= _clipClearAt) _ = ClearClipboardIfOurs();
        if (!Unlocked) { if (!_busy) UpdateLockInfo(); return; }
        // This timer fires every 1.5 seconds. A much longer pause means the computer was suspended.
        if (gap > TimeSpan.FromSeconds(45))
            Lock("Locked because the computer was asleep.");
        else if (!_viaRecovery && !File.Exists(_settings.KeyPath))
            Lock("Key drive removed - vault locked.");
        else if (now - _lastInput > IdleLock)
            Lock("Locked after 10 minutes without activity.");
    }

    void OnKey(object? sender, KeyEventArgs e)
    {
        _lastInput = DateTime.UtcNow;
        if (!Unlocked || e.KeyModifiers != Ui.CommandKey || Dlg.OpenNow.Count > 0) return;
        if (e.Key == Key.L) { Lock(""); e.Handled = true; }
        else if (e.Key == Key.N) { NewClick(); e.Handled = true; }
        else if (e.Key == Key.F) { _searchBox.Focus(); _searchBox.SelectAll(); e.Handled = true; }
        else if (e.Key == Key.Z && FocusManager?.GetFocusedElement() is not TextBox
                 && _lastDeleted is { Deleted: not null } gone && _all.Contains(gone))
        {
            gone.Deleted = null;
            _lastDeleted = null;
            if (SaveVault()) Status($"Restored {gone.Site}.");
            RefreshView();
            e.Handled = true;
        }
    }

    async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closing) return;
        _closing = true;
        _watch.Stop();
        _rain.Stop();
        Dlg.CloseAll();
        if (Unlocked) Backup(_dirty);
        WipeSecret();
        _all.Clear();
        if (_clipText == null) return;
        // A copied password must not outlive the app. Clearing the clipboard takes a moment, so the window
        // stays for that moment and is then closed for good.
        e.Cancel = true;
        try { await ClearClipboardIfOurs().WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
        Close();
    }

    // ---------- list ----------

    void Status(string text) => _statusText.Text = text;

    Control HeadView()
    {
        TextBlock mark = Ui.Text();
        mark.Bind(TextBlock.TextProperty, new Binding(nameof(GroupHead.Mark)));
        TextBlock name = Ui.Text(bold: true).Trim();
        name.Bind(TextBlock.TextProperty, new Binding(nameof(GroupHead.Name)));
        TextBlock count = Ui.Text(dim: true).Dock(Dock.Right);
        count.Bind(TextBlock.TextProperty, new Binding(nameof(GroupHead.CountText)));
        var row = new DockPanel();
        row.Children.Add(count);
        row.Children.Add(mark.Dock(Dock.Left));
        row.Children.Add(name);
        var b = new Button { Content = row };
        b.Classes.Add("head");
        b.Click += (s, _) => { if ((s as Control)?.DataContext is GroupHead head) ToggleGroup(head); };
        return b;
    }

    Control EntryView()
    {
        TextBlock Bound(string path, double size = 0, bool bold = false, bool dim = false)
        {
            TextBlock t = Ui.Text("", size, bold, dim).Trim();
            t.Bind(TextBlock.TextProperty, new Binding(path));
            return t;
        }
        TextBlock site = Bound(nameof(Entry.Site), 14, bold: true);
        TextBlock user = Bound(nameof(Entry.Username));
        user.Margin = new Thickness(0, 0, 10, 0);

        Button verify = Ui.RowButton("", (s, _) => VerifyClick(EntryOf(s)));
        verify.Classes.Add("dimBorder");
        verify.Padding = new Thickness(3, 2);
        verify.Margin = new Thickness(0, 2, 8, 2);
        verify.Bind(ContentControl.ContentProperty, new Binding(nameof(Entry.VerifiedMark)));
        verify.Bind(ToolTip.TipProperty, new Binding(nameof(Entry.VerifiedTip)));
        var password = new DockPanel();
        password.Children.Add(verify.Dock(Dock.Left));
        password.Children.Add(Bound(nameof(Entry.PasswordDisplay)));

        Grid g = Ui.Columns("2.2*,2*,1.8*,Auto",
            new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0), Children = { site, Bound(nameof(Entry.Url), 11, dim: true) } },
            user.Col(1),
            password.Col(2),
            Ui.Row(
                Ui.RowButton("GO", (s, _) => GoClick(EntryOf(s)), "Open the site in your browser and copy the password"),
                Ui.RowButton("USER", (s, _) => CopyUserClick(EntryOf(s)), "Copy username"),
                Ui.RowButton("PASS", (s, _) => CopyPassClick(EntryOf(s)), "Copy password"),
                Ui.RowButton("SHOW", (s, _) => { if (EntryOf(s) is { } x) x.Revealed = !x.Revealed; }, "Show or hide password"),
                Ui.RowButton("EDIT", (s, _) => { if (EntryOf(s) is { } x) Edit(x); }),
                Ui.RowButton("DEL", (s, _) => DeleteClick(EntryOf(s)))).Col(3));
        g.Margin = new Thickness(22, 5, 6, 5); // indented under the group header
        return g;
    }

    static Entry? EntryOf(object? sender) => (sender as Control)?.DataContext as Entry;

    bool GroupExpanded(string name) =>
        (_searchBox.Text ?? "").Trim().Length > 0 || (_settings.FoldGroups ? _toggledGroups.Contains(name) : !_toggledGroups.Contains(name));

    void RefreshView()
    {
        string q = (_searchBox.Text ?? "").Trim();
        IEnumerable<Entry> items = Live;
        if (q.Length > 0)
            items = items.Where(x => x.Site.Contains(q, StringComparison.OrdinalIgnoreCase)
                                  || x.Url.Contains(q, StringComparison.OrdinalIgnoreCase)
                                  || x.Username.Contains(q, StringComparison.OrdinalIgnoreCase)
                                  || x.Notes.Contains(q, StringComparison.OrdinalIgnoreCase));
        Grouping.Assign(Live);
        if (q.Length > 0)
            items = items.Concat(Live.Where(x => x.Group.Contains(q, StringComparison.OrdinalIgnoreCase))).Distinct();
        _view.Clear();
        foreach (var group in items.OrderBy(x => x.Group, StringComparer.OrdinalIgnoreCase)
                                   .ThenBy(x => x.Site, StringComparer.OrdinalIgnoreCase)
                                   .ThenBy(x => x.Username, StringComparer.OrdinalIgnoreCase)
                                   .GroupBy(x => x.Group))
        {
            var head = new GroupHead { Name = group.Key, Items = group.ToList() };
            head.Expanded = GroupExpanded(head.Name);
            _view.Add(head);
            if (head.Expanded)
                foreach (Entry x in head.Items) _view.Add(x);
        }
        _foldBtn.Content = _settings.FoldGroups ? "UNFOLD" : "FOLD";
    }

    /// <summary>Opens or closes one group in place, so the list does not jump back to the top.</summary>
    void ToggleGroup(GroupHead head)
    {
        int at = _view.IndexOf(head);
        if (at < 0) return;
        head.Expanded = !head.Expanded;
        if (head.Expanded)
            for (int i = 0; i < head.Items.Count; i++) _view.Insert(at + 1 + i, head.Items[i]);
        else
            while (at + 1 < _view.Count && _view[at + 1] is Entry) _view.RemoveAt(at + 1);
        if (head.Expanded == !_settings.FoldGroups) _toggledGroups.Remove(head.Name); else _toggledGroups.Add(head.Name);
    }

    void FoldClick()
    {
        _settings.FoldGroups = !_settings.FoldGroups;
        _toggledGroups.Clear();
        SaveSettings();
        RefreshView();
    }

    bool SaveVault()
    {
        if (_secret == null) return false;
        try { VaultOps.Save(_vaultPath, _vaultId, _secret, _all); _dirty = true; return true; }
        catch (Exception ex)
        {
            _ = Msg.Info(this, "Could not save the vault: " + VaultOps.Describe(ex));
            return false;
        }
    }

    void Backup(bool overwrite)
    {
        VaultOps.Backup(_vaultPath, new[] { _backupDir, _settings.ExtraBackupDir }, overwrite, DateTime.Now);
        _dirty = false;
    }

    async void NewClick()
    {
        if (!Unlocked) return;
        int session = _session;
        var dlg = new EntryDialog(_settings, null);
        await dlg.ShowDialog(this);
        if (!dlg.Saved || session != _session) return;
        _all.Add(new Entry
        {
            Site = dlg.Site.Length > 0 ? dlg.Site : Csv.HostOf(dlg.Url),
            Url = dlg.Url, Username = dlg.Username, Password = dlg.Password, Notes = dlg.Notes,
        });
        SaveSettings();
        if (SaveVault()) Status("Account added.");
        RefreshView();
    }

    async void Edit(Entry entry)
    {
        if (!Unlocked) return;
        int session = _session;
        var dlg = new EntryDialog(_settings, entry);
        await dlg.ShowDialog(this);
        if (!dlg.Saved || session != _session) return;
        entry.Site = dlg.Site.Length > 0 ? dlg.Site : Csv.HostOf(dlg.Url);
        entry.Url = dlg.Url;
        entry.Username = dlg.Username;
        entry.ChangePassword(dlg.Password); // keeps the old one in the history
        entry.Notes = dlg.Notes;
        entry.Updated = DateTime.UtcNow;
        SaveSettings();
        if (SaveVault()) Status("Account updated.");
        RefreshView();
    }

    void ListDoubleTapped(object? sender, TappedEventArgs e)
    {
        // Ignore double-clicks that land on the row buttons or on a group header.
        for (Visual? v = e.Source as Visual; v != null && v is not ListBoxItem; v = v.GetVisualParent())
            if (v is Button) return;
        if (_list.SelectedItem is Entry entry) Edit(entry);
    }

    void DeleteClick(Entry? entry)
    {
        if (entry == null || !Unlocked) return;
        entry.Deleted = DateTime.UtcNow; // goes to the trash, not gone yet
        entry.Revealed = false;
        _lastDeleted = entry;
        if (SaveVault()) Status($"Moved {entry.Site} to the trash. {Ui.CommandKeyName}+Z to undo, or MENU > Trash.");
        RefreshView();
    }

    void VerifyClick(Entry? entry)
    {
        if (entry == null || !Unlocked) return;
        entry.SetVerified(!entry.Verified.HasValue);
        if (SaveVault())
            Status(entry.Verified.HasValue ? $"Marked the {entry.Site} password as working." : "Mark cleared.");
    }

    /// <summary>Opens the site in the default browser and copies the password, to try it out.</summary>
    async void GoClick(Entry? entry)
    {
        if (entry == null || !Unlocked) return;
        string url = entry.Url.Trim();
        if (url.Length > 0 && !url.Contains("://")) url = "https://" + url;
        // Only real web addresses are handed to the system - never files or programs.
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            Status("This account has no web address. Add one with EDIT.");
            return;
        }
        try
        {
            Opener.Web(uri);
            if (await CopySecret(entry.Password))
                Status($"Opened {uri.Host} in your browser, password copied. If it logs in, click [ ?] to mark it as working.");
        }
        catch (Exception ex) { Status("Could not open the browser: " + Opener.Describe(ex)); }
    }

    async void CopyUserClick(Entry? entry)
    {
        if (entry == null || !Unlocked) return;
        try
        {
            if (Clipboard is not { } clip) throw new InvalidOperationException();
            await clip.SetTextAsync(entry.Username);
            Status("Username copied.");
        }
        catch { Status("Clipboard is busy, try again."); }
    }

    async void CopyPassClick(Entry? entry)
    {
        if (entry != null && Unlocked && await CopySecret(entry.Password))
            Status($"Password for {entry.Site} copied. Clipboard clears in 20 seconds.");
    }

    async void QuickGenClick()
    {
        if (!Unlocked) return;
        string p = PasswordGen.Generate(_settings.GenLength, _settings.GenLower, _settings.GenUpper,
            _settings.GenDigits, _settings.GenSymbols);
        if (await CopySecret(p))
            Status($"New {p.Length}-character password copied. Clipboard clears in 20 seconds.");
    }

    // ---------- clipboard ----------

    /// <summary>
    /// Copies a password. Besides the text, the clipboard gets the marker each system's clipboard tools look
    /// for to leave an entry out of their history: the Windows history/cloud flags, the nspasteboard.org
    /// "concealed" type on macOS, and the KDE password-manager hint on Linux. If the system refuses the
    /// extra formats, the plain text is copied without them.
    /// </summary>
    async Task<bool> CopySecret(string text)
    {
        try
        {
            if (Clipboard is not { } clip) throw new InvalidOperationException();
            bool done = false;
            try
            {
                var item = new DataTransferItem();
                item.SetText(text);
                if (OperatingSystem.IsWindows())
                {
                    foreach (string flag in new[] { "ExcludeClipboardContentFromMonitorProcessing", "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" })
                        item.Set(DataFormat.CreateBytesPlatformFormat(flag), new byte[4]);
                }
                else if (OperatingSystem.IsMacOS())
                    item.Set(DataFormat.CreateStringPlatformFormat("org.nspasteboard.ConcealedType"), "");
                else
                    item.Set(DataFormat.CreateBytesPlatformFormat("x-kde-passwordManagerHint"), "secret"u8.ToArray());
                var data = new DataTransfer();
                data.Add(item);
                await clip.SetDataAsync(data);
                done = true;
            }
            catch { /* plain text below */ }
            if (!done) await clip.SetTextAsync(text);
            _clipText = text;
            _clipClearAt = DateTime.UtcNow + ClipboardLife;
            return true;
        }
        catch { Status("Clipboard is busy, try again."); return false; }
    }

    /// <summary>Empties the clipboard if it still holds the password we put there.</summary>
    async Task ClearClipboardIfOurs()
    {
        string? ours = _clipText;
        if (ours == null) return;
        _clipText = null;
        try
        {
            if (Clipboard is { } clip && await clip.TryGetTextAsync() == ours) await clip.ClearAsync();
        }
        catch { }
    }

    // ---------- import / export ----------

    async void ImportClick()
    {
        if (!Unlocked) return;
        int session = _session;
        string? file = await Ui.OpenFile(this, "Import passwords", null,
            ("Spreadsheets and exports (*.xlsx;*.csv;*.tsv;*.txt;*.json)", new[] { "*.xlsx", "*.xlsm", "*.csv", "*.tsv", "*.txt", "*.json" }),
            ("All files", new[] { "*" }));
        if (file == null || session != _session) return;
        ImportResult found;
        try { found = await Task.Run(() => Importer.FromFile(file)); }
        catch (Exception ex)
        {
            await Msg.Info(this, "Could not read that file:\n" + VaultOps.Describe(ex));
            return;
        }
        if (session != _session) return;

        var (rows, dupes) = ImportPlan.Build(Live, found);
        // Nothing is added until the preview is confirmed.
        string? report = found.Grid != null ? Importer.LayoutReport(found.Grid) : null;
        string name = Path.GetFileName(file);
        var preview = new ImportDialog(name, rows, dupes, found.Skipped, report, Path.Combine(_dataDir, "import-layout.txt"));
        await preview.ShowDialog(this);
        if (!preview.Confirmed || session != _session) return;

        var (added, updated) = ImportPlan.Apply(_all, rows, name, DateTime.UtcNow);
        if (added + updated == 0) return;
        bool saved = SaveVault();
        RefreshView();
        if (!saved) return;
        Status($"Imported {added} new account(s), updated {updated} password(s).");

        if (await Msg.YesNo(this,
                $"Imported {added} new account(s), updated {updated}.\n\n{file} still holds these passwords as plain text.\nDelete that file now?"))
        {
            try { File.Delete(file); if (session == _session) Status(_statusText.Text + " Import file deleted."); }
            catch (Exception ex) { Status("Could not delete the import file: " + VaultOps.Describe(ex)); }
        }
    }

    async void QuickExport(string kind, string typeName)
    {
        if (!Unlocked) return;
        if (!Live.Any()) { Status("Nothing to export."); return; }
        int session = _session;
        string? file = await Ui.SaveFile(this, "Export passwords (the file will be readable plain text)",
            $"dpm-passwords-{DateTime.Now:yyyy-MM-dd}", kind, Environment.GetFolderPath(Environment.SpecialFolder.Desktop), typeName);
        if (file == null || session != _session) return;
        try
        {
            Grouping.Assign(Live);
            var ordered = Live.OrderBy(x => x.Group, StringComparer.OrdinalIgnoreCase)
                              .ThenBy(x => x.Site, StringComparer.OrdinalIgnoreCase)
                              .ThenBy(x => x.Username, StringComparer.OrdinalIgnoreCase).ToList();
            string note = "";
            switch (kind)
            {
                case "txt":
                    Secure.WriteText(file, Csv.FancyText(ordered, DateTime.Now), new System.Text.UTF8Encoding(true));
                    break;
                case "csv":
                    Secure.WriteText(file, Csv.Export(ordered));
                    int noUrl = ordered.Count(x => x.Url.Length == 0);
                    if (noUrl > 0) note = $" {noUrl} have no URL, and browsers skip those.";
                    break;
                default:
                    Secure.WriteText(file, JsonSerializer.Serialize(ordered, new JsonSerializerOptions { WriteIndented = true }));
                    break;
            }
            Status($"Exported {ordered.Count} account(s) as plain text to {file}.{note}");
        }
        catch (Exception ex) { Status("Export failed: " + VaultOps.Describe(ex)); }
    }

    // ---------- health check / tidy / trash ----------

    async void CheckClick()
    {
        if (!Unlocked) return;
        int session = _session;
        var live = Live.ToList();
        Grouping.Assign(live);
        HealthReport report = Health.Check(live, DateTime.UtcNow);
        var dlg = new HealthDialog(report, live);
        await dlg.ShowDialog(this);
        if (session != _session) return;
        if (dlg.RemoveDuplicates)
        {
            foreach (Entry x in report.ExtraDuplicates) x.Deleted = DateTime.UtcNow;
            if (SaveVault()) Status($"Moved {report.ExtraDuplicates.Count} duplicate(s) to the trash. MENU > Trash brings them back.");
            RefreshView();
        }
        else if (dlg.Find is { } target)
        {
            _searchBox.Text = target.Site;
            RefreshView();
            if (_view.Contains(target))
            {
                _list.SelectedItem = target;
                _list.ScrollIntoView(target);
            }
        }
    }

    async void TidyClick()
    {
        if (!Unlocked) return;
        int session = _session;
        var dlg = new TidyDialog(TidyRow.Find(Live));
        await dlg.ShowDialog(this);
        if (session != _session || dlg.Chosen is not { Count: > 0 } rows) return;
        Backup(false); // today's backup, if there is none yet, before names change
        int changed = 0;
        foreach (TidyRow row in rows)
            foreach (Entry x in row.Entries.Where(x => x.Site != row.Target.Trim())) { x.Site = row.Target.Trim(); changed++; }
        if (SaveVault()) Status($"Renamed {changed} account(s) across {rows.Count} site(s).");
        RefreshView();
    }

    async void UndoImportClick()
    {
        if (!Unlocked) return;
        int session = _session;
        var dlg = new BatchDialog(ImportBatch.Find(Live));
        await dlg.ShowDialog(this);
        if (session != _session || dlg.Chosen is not { } batch) return;
        foreach (Entry x in batch.Entries) x.Deleted = DateTime.UtcNow;
        if (SaveVault()) Status($"Moved {batch.Entries.Count} imported account(s) to the trash. MENU > Trash brings them back.");
        RefreshView();
    }

    async void TrashClick()
    {
        if (!Unlocked) return;
        int session = _session;
        var dlg = new TrashDialog(_all.Where(x => x.Deleted != null));
        await dlg.ShowDialog(this);
        if (session != _session || (dlg.Purged.Count == 0 && dlg.Restored == 0)) return;
        foreach (Entry x in dlg.Purged) _all.Remove(x);
        if (SaveVault()) Status($"Trash: restored {dlg.Restored}, deleted {dlg.Purged.Count} forever.");
        RefreshView();
    }

    // ---------- backups ----------

    async void RestoreBackupClick()
    {
        if (_secret == null) return;
        int session = _session;
        try { Secure.Dir(_backupDir); } catch { }
        string? file = await Ui.OpenFile(this, "Restore a backup", _backupDir, ("DPM vault backups (*.dpm)", new[] { "*.dpm" }));
        if (file == null || session != _session || _secret == null) return;
        List<Entry> loaded;
        try
        {
            if (Vault.ReadVaultId(file) != _vaultId) throw new InvalidDataException("That backup belongs to a different vault.");
            loaded = Importer.Clean(Vault.Load(file, _secret), trusted: true);
        }
        catch (CryptographicException) { Status("That backup cannot be opened with this vault's key."); return; }
        catch (Exception ex) { Status("Could not read the backup: " + VaultOps.Describe(ex)); return; }

        if (!await Msg.YesNo(this,
                $"Replace the current {Live.Count()} account(s) with the {loaded.Count(x => x.Deleted == null)} account(s) from\n" +
                $"{Path.GetFileName(file)}?\n\nThe current vault is kept as a backup first, so this can be reversed.")) return;
        if (session != _session) return; // locked while the question was open: the decrypted backup must not be loaded now
        try { VaultOps.KeepBeforeRestore(_vaultPath, _backupDir, DateTime.Now); }
        catch (Exception ex) { Status("Restore cancelled, could not keep the current vault: " + VaultOps.Describe(ex)); return; }
        _all.Clear();
        _all.AddRange(loaded);
        _lastDeleted = null;
        if (SaveVault()) Status($"Restored {Path.GetFileName(file)}.");
        RefreshView();
    }

    void OpenBackupsClick()
    {
        try
        {
            Secure.Dir(_backupDir);
            Opener.Folder(_backupDir);
        }
        catch (Exception ex) { Status("Could not open the folder: " + Opener.Describe(ex) + "  It is " + _backupDir); }
    }

    async void ExtraBackupClick()
    {
        if (!Unlocked) return;
        int session = _session;
        if (_settings.ExtraBackupDir.Length > 0)
        {
            int answer = await Msg.Ask(this, "DPM", $"Backups are also copied to:\n{_settings.ExtraBackupDir}", 2,
                "CHOOSE A DIFFERENT FOLDER", "STOP COPYING THERE", "CANCEL");
            if (session != _session || answer is not (0 or 1)) return;
            if (answer == 1)
            {
                _settings.ExtraBackupDir = "";
                SaveSettings();
                Status("Extra backup folder turned off.");
                return;
            }
        }
        string? dir = await Ui.OpenFolder(this, "Choose a second folder for encrypted backups (ideally on another drive)");
        dir = AppSettings.CleanPath(dir);
        if (dir.Length == 0 || session != _session) return;
        _settings.ExtraBackupDir = dir;
        SaveSettings();
        Backup(overwrite: true);
        Status("Encrypted backups are now also copied to " + dir);
    }

    // ---------- sync ----------

    async void SyncClick()
    {
        if (_secret == null) return;
        int session = _session;
        // The window gets its own copy of the key: an auto-lock wipes ours while it may still be open.
        byte[] secret = (byte[])_secret.Clone();
        List<Entry> remote;
        try
        {
            var dlg = new SyncDialog(secret, _vaultId, () => _all.ToList());
            await dlg.ShowDialog(this);
            if (session != _session || dlg.Remote is not { } got) return;
            remote = got;
        }
        finally { CryptographicOperations.ZeroMemory(secret); }
        Backup(overwrite: true); // the state just before the merge, in case it has to be undone
        MergeResult r = Sync.Merge(_all, remote);
        if (SaveVault()) Status($"Sync done: {r.Added} new, {r.Updated} updated, {r.Unchanged} already the same. Today's backup holds the vault as it was before.");
        RefreshView();
    }

    // ---------- key menu ----------

    async void ShowRecoveryKey(bool firstTime)
    {
        if (_secret == null) return;
        string intro = firstTime
            ? "Vault created. This is your RECOVERY KEY.\n\n"
            : "This is your RECOVERY KEY.\n\n";
        await Msg.Input(this, "DPM // RECOVERY KEY", intro +
            "It opens the vault WITHOUT the key file or its passphrase, so it is the only way back in if the drive dies " +
            "or the passphrase is forgotten. Write it on paper and keep it somewhere safe. Never save it on this computer.\n\n" +
            "If you would rather have no way in besides the key file + passphrase, just do not write it down " +
            "(you can see it again under MENU while the vault is unlocked).",
            RecoveryKey.Format(_secret), true);
    }

    async void ChangePassphraseClick()
    {
        if (_secret == null || _busy) return;
        int session = _session;
        string path = _settings.KeyPath;
        if (path.Length == 0 || !File.Exists(path))
        {
            Status("The key file is not there. Use MENU > Make a new key file instead.");
            return;
        }
        string? passphrase = await PassphraseDialog.Ask(this, "DPM // KEY FILE PASSPHRASE",
            $"Choose the new passphrase for the key file at\n{path}\n\n" +
            "The passphrase it has now stops working. Nothing else in the file changes: if the same file is also used on a " +
            "Windows PC, Windows Hello keeps opening it there, and this new passphrase works there too.");
        if (passphrase == null || session != _session || _secret == null || _busy) return;
        await WriteKey(path, passphrase, replaceForeign: false, "The key file has a new passphrase.");
    }

    async void NewKeyFileClick()
    {
        if (_secret == null || _busy) return;
        int session = _session;
        string? start = null;
        try { if (_settings.KeyPath.Length > 0) start = Path.GetDirectoryName(_settings.KeyPath); } catch { }
        string? path = await Ui.SaveFile(this, "Where should the new key file be written? (best: a USB drive)", "dpm-key", "txt", start, "DPM key file");
        path = AppSettings.CleanPath(path);
        if (path.Length == 0 || session != _session) return;
        bool foreign = false;
        if (File.Exists(path))
        {
            try { foreign = KeyFile.Read(path).VaultId != _vaultId; } catch { foreign = true; }
            if (foreign && !await Msg.YesNo(this, $"{path} already exists and is not a key file of this vault.\nReplace it?")) return;
        }
        string? passphrase = await PassphraseDialog.Ask(this, "DPM // NEW KEY FILE",
            $"Choose the passphrase for the key file at\n{path}\n\n" +
            "A key file of this vault that is already at that place keeps its other parts and only gets this passphrase. " +
            "Other copies of the key file are not changed and keep working with their old passphrase.");
        if (passphrase == null || session != _session || _secret == null || _busy) return;
        if (await WriteKey(path, passphrase, replaceForeign: foreign, "New key file written to " + path))
        {
            _settings.KeyPath = path;
            SaveSettings();
            _viaRecovery = false;
        }
    }

    async Task<bool> WriteKey(string path, string passphrase, bool replaceForeign, string done)
    {
        if (_secret == null) return false;
        _busy = true;
        // Copy the secret: the vault may auto-lock (and wipe it) while the passphrase is being stretched.
        byte[] secret = (byte[])_secret.Clone();
        Guid vaultId = _vaultId;
        try
        {
            Status("Writing the key file...");
            string? err = await Task.Run(() => VaultOps.WriteKeyFile(path, secret, vaultId, passphrase, replaceForeign));
            if (Unlocked) Status(err ?? done);
            return err == null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
            _busy = false;
        }
    }
}

/// <summary>Hands a web address or a folder to the system. Only ever a checked http/https address or one of DPM's own folders.</summary>
static class Opener
{
    public static void Web(Uri uri)
    {
        if (!uri.IsAbsoluteUri || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            throw new ArgumentException("not a web address");
        if (OperatingSystem.IsWindows())
            using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })) { }
        else Run(Tool(), uri.AbsoluteUri);
    }

    public static void Folder(string dir)
    {
        if (!Path.IsPathFullyQualified(dir) || !Directory.Exists(dir)) throw new DirectoryNotFoundException();
        // Full paths: a program with the same name placed somewhere else must never be what runs here.
        if (OperatingSystem.IsWindows())
            Run(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), dir);
        else Run(Tool(), dir);
    }

    static string Tool()
    {
        if (OperatingSystem.IsMacOS()) return "/usr/bin/open";
        foreach (string p in new[] { "/usr/bin/xdg-open", "/bin/xdg-open", "/usr/local/bin/xdg-open" })
            if (File.Exists(p)) return p;
        throw new FileNotFoundException("xdg-open is not installed");
    }

    static void Run(string program, string argument)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(program) { UseShellExecute = false };
        psi.ArgumentList.Add(argument); // passed as one argument, never through a shell
        using (System.Diagnostics.Process.Start(psi)) { }
    }

    public static string Describe(Exception ex) => ex is FileNotFoundException ? "xdg-open is not installed." : ex.GetType().Name;
}
