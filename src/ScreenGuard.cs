using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Dpm;

/// <summary>
/// Keeps every DPM window out of screenshots, screen recordings and screen sharing (OBS, Discord,
/// Teams, Snipping Tool...): Windows leaves the window out of what those programs receive, while it
/// stays normal on the real screen. On by default; the user can switch it off to take a screenshot.
/// It does not stop a camera pointed at the monitor, or malware that reads the app's memory.
/// </summary>
public static class ScreenGuard
{
    const uint None = 0x00, ExcludeFromCapture = 0x11; // WDA_EXCLUDEFROMCAPTURE needs Windows 10 2004 or later
    const uint Monitor = 0x01;                         // older Windows: the window is captured as a black box

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);

    static bool _hooked;

    public static bool On { get; private set; }

    /// <summary>Switches the protection for all open windows and every window opened later.</summary>
    public static void Set(bool on)
    {
        On = on;
        if (!_hooked)
        {
            // Dialogs are windows too: each one is covered as soon as it gets its handle.
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
                new RoutedEventHandler((s, _) => { if (s is Window w) Apply(w); }));
            _hooked = true;
        }
        foreach (Window w in Application.Current.Windows) Apply(w);
    }

    /// <summary>For a window that needs it before it is shown (the main window, from SourceInitialized).</summary>
    public static bool Apply(Window w)
    {
        IntPtr hwnd = new WindowInteropHelper(w).Handle;
        if (hwnd == IntPtr.Zero) return false;
        if (!On) return SetWindowDisplayAffinity(hwnd, None);
        return SetWindowDisplayAffinity(hwnd, ExcludeFromCapture) || SetWindowDisplayAffinity(hwnd, Monitor);
    }
}
