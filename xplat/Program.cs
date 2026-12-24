using Avalonia;

namespace Dpm;

static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // Command-line arguments are deliberately ignored: nothing given at start-up can change what DPM does.
        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(Array.Empty<string>());
            return 0;
        }
        catch (Exception ex)
        {
            App.Fatal(ex); // ends the process
            return 1;
        }
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect()
        .With(new X11PlatformOptions { WmClass = "dpm" }); // the name dpm.desktop refers to (StartupWMClass)
}
