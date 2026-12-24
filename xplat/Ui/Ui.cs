using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace Dpm;

/// <summary>Short-hands for building the windows in code.</summary>
static class Ui
{
    /// <summary>Ties a property to one of the theme's named colours, so it follows a theme change.</summary>
    public static T Res<T>(this T c, AvaloniaProperty p, string key) where T : Control
    {
        c.Bind(p, c.GetResourceObservable(key));
        return c;
    }

    public static T Dock<T>(this T c, Avalonia.Controls.Dock side) where T : Control { DockPanel.SetDock(c, side); return c; }
    public static T Col<T>(this T c, int column) where T : Control { Grid.SetColumn(c, column); return c; }
    public static T Tip<T>(this T c, string tip) where T : Control { ToolTip.SetTip(c, tip); return c; }

    public static TextBlock Text(string text = "", double size = 0, bool bold = false, bool dim = false, bool wrap = false, Thickness? margin = null)
    {
        var t = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };
        if (size > 0) t.FontSize = size;
        if (bold) t.FontWeight = FontWeight.Bold;
        if (dim) t.Res(TextBlock.ForegroundProperty, "GDim");
        if (wrap) { t.TextWrapping = TextWrapping.Wrap; t.VerticalAlignment = VerticalAlignment.Top; }
        if (margin is { } m) t.Margin = m;
        return t;
    }

    public static TextBlock Trim(this TextBlock t) { t.TextTrimming = TextTrimming.CharacterEllipsis; return t; }

    public static Button Button(string text, EventHandler<RoutedEventArgs>? click = null, string? tip = null, double minWidth = 0)
    {
        var b = new Button { Content = text };
        if (click != null) b.Click += click;
        if (tip != null) ToolTip.SetTip(b, tip);
        if (minWidth > 0) { b.MinWidth = minWidth; b.HorizontalContentAlignment = HorizontalAlignment.Center; }
        return b;
    }

    public static Button RowButton(string text, EventHandler<RoutedEventArgs> click, string? tip = null)
    {
        Button b = Button(text, click, tip);
        b.Classes.Add("row");
        return b;
    }

    /// <summary>A text box that shows dots instead of what is typed.</summary>
    public static TextBox Masked(double width = double.NaN) => new() { PasswordChar = '•', Width = width };

    public static StackPanel Row(params Control[] children)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        p.Children.AddRange(children);
        return p;
    }

    public static StackPanel Stack(params Control[] children)
    {
        var p = new StackPanel();
        p.Children.AddRange(children);
        return p;
    }

    public static Grid Columns(string definitions, params Control[] children)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions(definitions) };
        g.Children.AddRange(children);
        return g;
    }

    public static Border Framed(Control child, string brush = "GDark", Thickness? padding = null, Thickness? margin = null)
    {
        var b = new Border { BorderThickness = new Thickness(1), Child = child, Margin = margin ?? new Thickness(3, 0) };
        if (padding is { } p) b.Padding = p;
        return b.Res(Border.BorderBrushProperty, brush);
    }

    /// <summary>The key that means "command" here: Cmd on a Mac, Ctrl elsewhere.</summary>
    public static KeyModifiers CommandKey => OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
    public static string CommandKeyName => OperatingSystem.IsMacOS() ? "Cmd" : "Ctrl";

    // ---------- file choosers ----------

    static async Task<IStorageFolder?> StartIn(Window owner, string? dir)
    {
        try { return string.IsNullOrEmpty(dir) || !Directory.Exists(dir) ? null : await owner.StorageProvider.TryGetFolderFromPathAsync(dir); }
        catch { return null; }
    }

    /// <summary>
    /// Asks for a file to open. When the system offers no file chooser (or it fails), the path can be typed
    /// instead, so nothing in DPM depends on a desktop portal being installed.
    /// </summary>
    public static async Task<string?> OpenFile(Window owner, string title, string? startDir, params (string Name, string[] Patterns)[] types)
    {
        try
        {
            if (owner.StorageProvider.CanOpen)
            {
                var got = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = title, AllowMultiple = false, SuggestedStartLocation = await StartIn(owner, startDir),
                    FileTypeFilter = types.Select(t => new FilePickerFileType(t.Name) { Patterns = t.Patterns }).ToList(),
                });
                return got.Count == 0 ? null : got[0].TryGetLocalPath();
            }
        }
        catch { /* fall through to typing the path */ }
        return await TypedPath(owner, title, "");
    }

    public static async Task<string?> SaveFile(Window owner, string title, string suggestedName, string extension, string? startDir, string typeName)
    {
        try
        {
            if (owner.StorageProvider.CanSave)
            {
                var got = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = title, SuggestedFileName = suggestedName, DefaultExtension = extension, ShowOverwritePrompt = true,
                    SuggestedStartLocation = await StartIn(owner, startDir),
                    FileTypeChoices = new[] { new FilePickerFileType(typeName) { Patterns = new[] { "*." + extension } } },
                });
                return got?.TryGetLocalPath();
            }
        }
        catch { }
        return await TypedPath(owner, title, startDir is { Length: > 0 } ? Path.Combine(startDir, suggestedName + "." + extension) : "");
    }

    public static async Task<string?> OpenFolder(Window owner, string title)
    {
        try
        {
            if (owner.StorageProvider.CanPickFolder)
            {
                var got = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
                return got.Count == 0 ? null : got[0].TryGetLocalPath();
            }
        }
        catch { }
        return await TypedPath(owner, title, "");
    }

    static async Task<string?> TypedPath(Window owner, string title, string start)
    {
        string? typed = await Msg.Input(owner, "DPM", title + "\n\nNo file chooser is available on this system. Type the full path:", start, readOnly: false);
        typed = typed?.Trim();
        return string.IsNullOrEmpty(typed) || !Path.IsPathFullyQualified(typed) ? null : typed;
    }
}

/// <summary>What every DPM window shares: the dark look, and telling the main window that the user is still there.</summary>
class Dlg : Window
{
    /// <summary>The dialogs that are open now. The main window closes them when the vault locks.</summary>
    public static readonly List<Dlg> OpenNow = new();
    /// <summary>Called on every key press and real mouse movement in any dialog.</summary>
    public static Action? Activity;

    protected Dlg(string title, double width, double height = 0, bool resizable = false)
    {
        Title = title;
        Width = width;
        if (height > 0) Height = height;
        else SizeToContent = SizeToContent.Height;
        CanResize = resizable;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        this.Res(BackgroundProperty, "WinBg").Res(ForegroundProperty, "G");
        FontFamily = App.Mono;
        FontSize = 13;
        Icon = App.Icon;
        Point last = default;
        AddHandler(KeyDownEvent, (_, _) => Activity?.Invoke(), RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, (_, e) =>
        {
            Point at = e.GetPosition(this);
            if (at == last) return;
            last = at;
            Activity?.Invoke();
        }, RoutingStrategies.Tunnel);
        Opened += (_, _) => OpenNow.Add(this);
        Closed += (_, _) => OpenNow.Remove(this);
    }

    /// <summary>Esc closes, like a CANCEL button.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.Escape) { e.Handled = true; Close(); }
    }

    public static void CloseAll()
    {
        foreach (Dlg d in OpenNow.ToList())
            try { d.Close(); } catch { }
    }
}

/// <summary>The one small themed dialog used for every message, question and single-line input.</summary>
sealed class Msg : Dlg
{
    int _answer = -1;
    string? _text;

    Msg(string title, string message, string? boxText, bool readOnly, bool masked, string[] buttons, int focus)
        : base(title, 600)
    {
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(Ui.Text(message, wrap: true, margin: new Thickness(3, 0, 3, 10)));
        TextBox? box = null;
        if (boxText != null)
        {
            box = new TextBox { Text = boxText, IsReadOnly = readOnly, TextWrapping = masked ? TextWrapping.NoWrap : TextWrapping.Wrap, FontSize = 15 };
            if (masked) box.PasswordChar = '•';
            panel.Children.Add(box);
        }
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        Button? first = null;
        for (int i = 0; i < buttons.Length; i++)
        {
            int index = i;
            Button b = Ui.Button(buttons[i], (_, _) => { _answer = index; _text = box?.Text ?? ""; Close(); }, minWidth: 90);
            if (i == focus) { b.IsDefault = true; first = b; }
            row.Children.Add(b);
        }
        panel.Children.Add(row);
        Content = panel;
        Opened += (_, _) => { if (box != null && !readOnly) box.Focus(); else first?.Focus(); };
    }

    static async Task<Msg> Run(Window owner, Msg m)
    {
        if (owner.IsVisible) await m.ShowDialog(owner);
        return m;
    }

    /// <summary>Shows a message with the given buttons. Returns the index of the one pressed, or -1 when the window was closed.</summary>
    public static async Task<int> Ask(Window owner, string title, string message, int focus, params string[] buttons) =>
        (await Run(owner, new Msg(title, message, null, true, false, buttons, focus)))._answer;

    public static Task Info(Window owner, string message, string title = "DPM") => Ask(owner, title, message, 0, "OK");

    /// <summary>A yes/no question. NO is the button under Enter, so a stray key press never confirms.</summary>
    public static async Task<bool> YesNo(Window owner, string message, string title = "DPM") =>
        await Ask(owner, title, message, 1, "YES", "NO") == 0;

    /// <summary>A message with one text field: read-only (OK only) or for input (OK / CANCEL). Null = cancelled.</summary>
    public static async Task<string?> Input(Window owner, string title, string message, string text, bool readOnly, bool masked = false)
    {
        Msg m = await Run(owner, new Msg(title, message, text, readOnly, masked, readOnly ? new[] { "OK" } : new[] { "OK", "CANCEL" }, 0));
        return m._answer == 0 ? m._text : null;
    }
}

/// <summary>Asks for a new passphrase, typed twice.</summary>
sealed class PassphraseDialog : Dlg
{
    string? _result;

    PassphraseDialog(string title, string message) : base(title, 600)
    {
        TextBox first = Ui.Masked(), second = Ui.Masked();
        TextBlock problem = Ui.Text("", wrap: true, margin: new Thickness(3, 8, 3, 0));
        problem.MinHeight = 18;
        var show = new CheckBox { Content = "show what I type", Margin = new Thickness(3, 6, 3, 0) };
        show.IsCheckedChanged += (_, _) => first.PasswordChar = second.PasswordChar = show.IsChecked == true ? '\0' : '•';
        Button ok = Ui.Button("OK", (_, _) =>
        {
            string? err = VaultOps.CheckNewPassphrase(first.Text ?? "", second.Text ?? "");
            if (err != null) { problem.Text = err; return; }
            _result = first.Text;
            Close();
        }, minWidth: 90);
        ok.IsDefault = true;
        Content = new StackPanel
        {
            Margin = new Thickness(16),
            Children =
            {
                Ui.Text(message, wrap: true, margin: new Thickness(3, 0, 3, 10)),
                Ui.Text($"> NEW PASSPHRASE (at least {VaultOps.MinPassphrase} characters)", margin: new Thickness(3, 0)),
                first,
                Ui.Text("> THE SAME AGAIN", margin: new Thickness(3, 6, 3, 0)),
                second,
                show,
                problem,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0),
                    Children = { ok, Ui.Button("CANCEL", (_, _) => Close(), minWidth: 90) },
                },
            },
        };
        Opened += (_, _) => first.Focus();
    }

    /// <summary>The passphrase, or null when cancelled.</summary>
    public static async Task<string?> Ask(Window owner, string title, string message)
    {
        var d = new PassphraseDialog(title, message);
        await d.ShowDialog(owner);
        return d._result;
    }
}
