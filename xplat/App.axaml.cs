using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;

namespace Dpm;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        PickMonoFont();
        ApplyTheme("");
        // Last line of defence: an unexpected error must not leave a copied password on the clipboard
        // or a half-working window open over an unlocked vault. Close cleanly instead.
        Dispatcher.UIThread.UnhandledException += (_, e) => { e.Handled = true; Emergency(e.Exception); };
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            desktop.MainWindow = new MainWindow();
        }
        base.OnFrameworkInitializationCompleted();
    }

    static bool _failing;

    static MainWindow? Main
    {
        get
        {
            try { return (Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow as MainWindow; }
            catch { return null; }
        }
    }

    /// <summary>
    /// An error inside the running app: wipes the key, clears the clipboard, says that something went wrong
    /// (never what: a message could quote vault data) and ends. A watchdog on another thread ends the process
    /// even if the window can no longer answer.
    /// </summary>
    public static async void Emergency(Exception ex)
    {
        if (_failing) Environment.Exit(1);
        _failing = true;
        string kind = ex.GetType().Name;
        var watchdog = new Thread(() => { Thread.Sleep(TimeSpan.FromSeconds(45)); Environment.Exit(1); }) { IsBackground = true };
        watchdog.Start();
        MainWindow? main = Main;
        try { main?.Panic(); } catch { }
        try
        {
            if (main?.Clipboard is { } clip) await clip.ClearAsync().WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch { }
        try
        {
            if (main is { IsVisible: true })
                await Msg.Info(main, "DPM hit an unexpected error and will close. Your vault file is safe; changes are saved as you make them.\n\n" + kind);
            else Console.Error.WriteLine("DPM hit an unexpected error and closed: " + kind);
        }
        catch { }
        Environment.Exit(1);
    }

    /// <summary>
    /// An error that ended the app's message loop (or happened before there was one). Nothing on screen can
    /// work any more, so nothing is waited for: wipe the key and end the process at once.
    /// </summary>
    public static void Fatal(Exception ex)
    {
        try { Main?.Panic(); } catch { }
        try { Console.Error.WriteLine("DPM hit an unexpected error and closed: " + ex.GetType().Name); } catch { }
        Environment.Exit(1);
    }

    // ---------- look ----------

    /// <summary>Colour themes: name -> the bright text colour. Every other shade is worked out from it.</summary>
    public static readonly (string Name, string Hex)[] Themes =
    {
        ("Matrix green", "#00FF41"),
        ("Amber terminal", "#FFB000"),
        ("Ice blue", "#35D6FF"),
        ("Synthwave pink", "#FF4FD8"),
        ("Violet", "#B388FF"),
        ("Blood red", "#FF3B3B"),
        ("Ghost white", "#E6E6E6"),
    };

    /// <summary>Recolours the whole app. Unknown names fall back to the first theme.</summary>
    public static string ApplyTheme(string name)
    {
        var theme = Themes.FirstOrDefault(t => t.Name == name);
        if (theme.Name == null) theme = Themes[0];
        Color c = Color.Parse(theme.Hex);
        Color Shade(double f, byte a = 255) => Color.FromArgb(a, (byte)(c.R * f), (byte)(c.G * f), (byte)(c.B * f));
        var res = Current!.Resources;
        void Set(string key, Color col) => res[key] = new SolidColorBrush(col).ToImmutable();
        Set("G", c);
        Set("GDim", Shade(0.66));
        Set("GDark", Shade(0.35));
        Set("WinBg", Shade(0.04));
        Color panel = Shade(0.04);
        Set("Panel", Color.FromArgb((byte)Math.Round(Settings.DefaultPanel * 255), panel.R, panel.G, panel.B));
        Set("BtnBg", Color.FromArgb(0xA0, 0, 0, 0));
        Set("BoxBg", Color.FromArgb(0xB0, 0, 0, 0));
        Set("Hover", Shade(1, 0x40));
        Set("RowHover", Shade(1, 0x20));
        Set("RowPick", Shade(1, 0x38));
        Set("HeadBg", Shade(0.35, 0x40));
        Set("HeadHover", Shade(1, 0x50));
        res["Glow"] = new DropShadowEffect { Color = c, BlurRadius = 12, OffsetX = 0, OffsetY = 0, Opacity = 1 };

        // The stock controls that keep their own template (slider, scroll bars, menus) take their colours from
        // these names of the Fluent theme.
        res["SystemAccentColor"] = c;
        res["SystemAccentColorLight1"] = c;
        res["SystemAccentColorLight2"] = c;
        res["SystemAccentColorLight3"] = c;
        res["SystemAccentColorDark1"] = Shade(0.66);
        res["SystemAccentColorDark2"] = Shade(0.5);
        res["SystemAccentColorDark3"] = Shade(0.35);
        foreach (string key in new[] { "SliderThumbBackground", "SliderThumbBackgroundPointerOver", "SliderThumbBackgroundPressed",
                                       "SliderTrackValueFill", "SliderTrackValueFillPointerOver", "SliderTrackValueFillPressed",
                                       "MenuFlyoutItemForeground", "MenuFlyoutItemForegroundPointerOver", "MenuFlyoutItemForegroundPressed",
                                       "MenuFlyoutSubItemChevron", "MenuFlyoutSubItemChevronPointerOver", "MenuFlyoutSubItemChevronSubMenuOpened",
                                       "TextControlForeground", "TextControlForegroundPointerOver", "TextControlForegroundFocused",
                                       "TextControlSelectionHighlightColor" })
            Set(key, c);
        foreach (string key in new[] { "SliderTrackFill", "SliderTrackFillPointerOver", "SliderTrackFillPressed",
                                       "ScrollBarThumbFillPointerOver", "ScrollBarThumbFillPressed", "ScrollBarPanningThumbBackground",
                                       "ScrollBarThumbBackgroundColor", "TextControlPlaceholderForeground",
                                       "TextControlPlaceholderForegroundPointerOver", "TextControlPlaceholderForegroundFocused" })
            Set(key, Shade(0.66));
        foreach (string key in new[] { "MenuFlyoutItemBackgroundPointerOver", "MenuFlyoutItemBackgroundPressed", "MenuFlyoutItemBackgroundSubMenuOpened" })
            Set(key, Shade(1, 0x40));
        foreach (string key in new[] { "MenuFlyoutPresenterBackground", "ToolTipBackground" })
            Set(key, Shade(0.04));
        foreach (string key in new[] { "MenuFlyoutPresenterBorderBrush", "ToolTipBorderBrush", "MenuFlyoutSeparatorThemeBrush" })
            Set(key, Shade(0.35));
        return theme.Name;
    }

    /// <summary>The monospaced font in use. Chosen once at start from what this computer has installed.</summary>
    public static FontFamily Mono { get; private set; } = new("monospace");

    /// <summary>
    /// Consolas only exists on Windows, so the font is picked from the installed ones: the first of a list of
    /// well-known monospaced families, else any family with "Mono" in its name, else the system's generic one.
    /// </summary>
    static void PickMonoFont()
    {
        string[] wanted =
        {
            "Consolas", "Menlo", "DejaVu Sans Mono", "Liberation Mono", "Ubuntu Mono", "Noto Sans Mono", "Cascadia Mono",
            "SF Mono", "Monaco", "Hack", "Source Code Pro", "Nimbus Mono PS", "FreeMono", "Lucida Console", "Courier New",
        };
        try
        {
            var installed = FontManager.Current.SystemFonts.Select(f => f.Name).ToList();
            string? pick = wanted.FirstOrDefault(w => installed.Contains(w, StringComparer.OrdinalIgnoreCase))
                        ?? installed.Where(n => n.Contains("Mono", StringComparison.OrdinalIgnoreCase)).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
            if (pick != null) Mono = new FontFamily(pick);
        }
        catch { /* no font list: the generic family stays */ }
        Current!.Resources["Mono"] = Mono;
    }

    static WindowIcon? _icon;
    static bool _iconTried;

    public static WindowIcon? Icon
    {
        get
        {
            if (_iconTried) return _icon;
            _iconTried = true;
            try
            {
                using var s = AssetLoader.Open(new Uri("avares://dpm/Assets/key-icon.png"));
                _icon = new WindowIcon(s);
            }
            catch { /* no icon is not worth failing over */ }
            return _icon;
        }
    }
}
