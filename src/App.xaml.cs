using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace Dpm;

public partial class App : Application
{
    public App()
    {
        // Last line of defence: an unexpected error must not leave a copied password on the clipboard
        // or a half-working window open over an unlocked vault. Close cleanly instead.
        DispatcherUnhandledException += (_, e) =>
        {
            e.Handled = true;
            try { Clipboard.Clear(); } catch { }
            try
            {
                MessageBox.Show("DPM hit an unexpected error and will close. Your vault file is safe; changes are saved as you make them.\n\n" +
                    e.Exception.GetType().Name, "DPM", MessageBoxButton.OK, MessageBoxImage.Error); // type only: a message could quote vault data
            }
            catch { }
            Shutdown(1);
        };
    }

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
        Color c = (Color)ColorConverter.ConvertFromString(theme.Hex);
        Color Shade(double f, byte a = 255) => Color.FromArgb(a, (byte)(c.R * f), (byte)(c.G * f), (byte)(c.B * f));
        void Set(string key, Color col)
        {
            var b = new SolidColorBrush(col);
            b.Freeze();
            Current.Resources[key] = b;
        }
        Set("G", c);
        Set("GDim", Shade(0.66));
        Set("GDark", Shade(0.35));
        Set("WinBg", Shade(0.04));
        _panelBase = Shade(0.04);
        ApplyPanel(_panelOpacity);
        Set("Hover", Shade(1, 0x40));
        Set("RowHover", Shade(1, 0x20));
        Set("RowPick", Shade(1, 0x38));
        Set("HeadBg", Shade(0.35, 0x40));
        Set("HeadHover", Shade(1, 0x50));
        var glow = new DropShadowEffect { Color = c, BlurRadius = 12, ShadowDepth = 0, Opacity = 1 };
        glow.Freeze();
        Current.Resources["Glow"] = glow;
        return theme.Name;
    }

    /// <summary>How solid the panels are when nothing was chosen (the alpha the Panel brush always had).</summary>
    public const double DefaultPanel = Settings.DefaultPanel;

    static Color _panelBase = Color.FromRgb(0x02, 0x0A, 0x04);
    static double _panelOpacity = DefaultPanel;
    static Effect? _halo;

    /// <summary>
    /// Sets how solid everything that lies over the background picture is (0 = see-through, 1 = solid): the
    /// main panel and the dark backing of buttons and text boxes. Returns the effect to put on the panel's
    /// content: a black halo around text and lines once the panel is too thin to keep them readable by itself.
    /// </summary>
    public static Effect? ApplyPanel(double opacity)
    {
        if (double.IsNaN(opacity)) opacity = DefaultPanel;
        _panelOpacity = opacity = Math.Clamp(opacity, 0, 1);
        void Set(string key, Color col)
        {
            var b = new SolidColorBrush(col);
            b.Freeze();
            Current.Resources[key] = b;
        }
        Set("Panel", Color.FromArgb((byte)Math.Round(opacity * 255), _panelBase.R, _panelBase.G, _panelBase.B));
        double f = opacity / DefaultPanel; // 1 = the classic look
        Set("BtnBg", Color.FromArgb((byte)Math.Min(0xD8, 0xA0 * f), 0, 0, 0));
        Set("BoxBg", Color.FromArgb((byte)Math.Min(0xE0, 0xB0 * f), 0, 0, 0));
        if (opacity >= 0.5) return null;
        if (_halo == null)
        {
            _halo = new DropShadowEffect { Color = Colors.Black, BlurRadius = 5, ShadowDepth = 0, Opacity = 1 };
            _halo.Freeze();
        }
        return _halo;
    }
}
