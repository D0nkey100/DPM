using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Dpm;

/// <summary>Small themed dialog that shows a message with one text field (read-only or for input).</summary>
public static class TextDialog
{
    public static string? Show(Window owner, string title, string message, string text, bool readOnly)
    {
        var res = Application.Current.Resources;
        var w = new Window
        {
            Title = title, Owner = owner, Width = 600, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false, Background = (Brush)res["WinBg"], Foreground = (Brush)res["G"],
            FontFamily = (FontFamily)res["Mono"], FontSize = 13,
        };
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(3, 0, 3, 10) });
        var box = new TextBox { Text = text, IsReadOnly = readOnly, TextWrapping = TextWrapping.Wrap, FontSize = 15 };
        panel.Children.Add(box);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 90 };
        buttons.Children.Add(ok);
        if (!readOnly) buttons.Children.Add(new Button { Content = "CANCEL", IsCancel = true, MinWidth = 90 });
        panel.Children.Add(buttons);
        w.Content = panel;

        string? result = null;
        ok.Click += (_, _) => { result = box.Text; w.DialogResult = true; };
        if (!readOnly) box.Focus();
        w.ShowDialog();
        return result;
    }
}
