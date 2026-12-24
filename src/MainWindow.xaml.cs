using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Dpm;

public partial class MainWindow : Window
{
    static readonly string DataDir = Path.Combine(AppContext.BaseDirectory, "data");
    static readonly string VaultPath = Path.Combine(DataDir, "vault.dpm");
    static readonly string SettingsPath = Path.Combine(DataDir, "settings.json");
    static readonly TimeSpan IdleLock = TimeSpan.FromMinutes(10);
    static readonly TimeSpan ClipboardLife = TimeSpan.FromSeconds(20);

    Settings _settings = new();
    byte[]? _secret;                 // only set while unlocked
    Guid _vaultId;
    bool _viaRecovery;
    bool _busy;
    readonly List<Entry> _all = new();   // everything in the vault, including the trash
    IEnumerable<Entry> Live => _all.Where(x => x.Deleted == null);
    Entry? _lastDeleted;
    bool _dirty;                          // vault changed since the last backup copy
    static readonly string BackupDir = Path.Combine(DataDir, "backups");
    readonly ObservableCollection<Entry> _view = new();

    DateTime _lastInput = DateTime.UtcNow;
    string? _clipText;
    DateTime _clipClearAt;

    readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromSeconds(1.5) };
    readonly DispatcherTimer _rain = new() { Interval = TimeSpan.FromMilliseconds(110) };
    readonly Random _rng = new();
    const string RainChars = "0123456789ABCDEF<>[]{}/\\|=+-*#$%&:;";
    readonly char[] _rainA = new char[420], _rainB = new char[420];

    bool Unlocked => _secret != null;

    public MainWindow()
    {
        InitializeComponent();
        List.ItemsSource = _view;
        CollectionViewSource.GetDefaultView(_view).GroupDescriptions.Add(new PropertyGroupDescription(nameof(Entry.Group)));
        LoadSettings();
        KeyPathBox.Text = _settings.KeyPath;
        DimSlider.Value = _settings.Dim;
        PanelSlider.Value = _settings.PanelOpacity;
        _settings.Theme = App.ApplyTheme(_settings.Theme);
        PanelBody.Effect = App.ApplyPanel(_settings.PanelOpacity);
        WholeItem.IsChecked = _settings.BackgroundWhole;
        AutoFrameItem.IsChecked = _settings.AutoFrame;
        ApplyBackground();
        RescanBackgrounds();
        RebuildFoldersMenu();
        RebuildSlideMenu();
        _slide.Tick += (_, _) => SlideTick();
        StateChanged += (_, _) =>
        {
            // Minimised: nothing is decoded and the slideshow waits.
            if (_player != null) _player.Paused = WindowState == WindowState.Minimized;
            RestartSlideshow();
        };
        SizeChanged += (_, _) => { _resized.Stop(); _resized.Start(); };
        _resized.Tick += (_, _) => { _resized.Stop(); RefitVideo(); };
        ShuffleItem.IsChecked = _settings.ShuffleBackground;
        CaptureItem.IsChecked = _settings.HideFromCapture;
        ScreenGuard.Set(_settings.HideFromCapture);
        foreach (var t in App.Themes)
        {
            var item = new MenuItem { Header = t.Name, IsCheckable = true, IsChecked = t.Name == _settings.Theme };
            item.Click += Theme_Click;
            ThemeMenu.Items.Add(item);
        }

        for (int i = 0; i < _rainA.Length; i++) { _rainA[i] = RainChar(); _rainB[i] = RainChar(); }
        _rain.Tick += (_, _) => RainTick();
        _rain.Start();
        _watch.Tick += (_, _) => WatchTick();
        _watch.Start();

        // Only a mouse that really moved counts as activity: WPF also reports a "move" when the picture under a
        // resting cursor changes, and a slideshow must not keep the vault from locking itself.
        Point lastMouse = default;
        PreviewMouseMove += (_, e) =>
        {
            Point at = e.GetPosition(this);
            if (at == lastMouse) return;
            lastMouse = at;
            _lastInput = DateTime.UtcNow;
        };
        PreviewKeyDown += OnKey;
        Closing += (_, _) => { ClearClipboardIfOurs(); if (Unlocked) BackupVault(_dirty); WipeSecret(); };
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerMode;
        Closed += (_, _) =>
        {
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            SystemEvents.PowerModeChanged -= OnPowerMode;
            ++_bgGen;
            DropStarting();
            StopPlayer(); // no ffmpeg is left behind
            Ffmpeg.Allowed = false;
        };
        ShowLockScreen("");
    }

    // ---------- window chrome / decoration ----------

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ScreenGuard.Apply(this); // before the window is first drawn
        int on = 1; // dark title bar
        DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref on, sizeof(int));
    }

    char RainChar() => _rng.Next(5) == 0 ? ' ' : RainChars[_rng.Next(RainChars.Length)];

    void RainTick()
    {
        for (int i = 0; i < 14; i++)
        {
            _rainA[_rng.Next(_rainA.Length)] = RainChar();
            _rainB[_rng.Next(_rainB.Length)] = RainChar();
        }
        RainTop.Text = new string(_rainA);
        RainBottom.Text = new string(_rainB);
    }

    // ---------- settings ----------

    void LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsPath))
                _settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsPath)) ?? new();
        }
        catch { _settings = new(); }
        // settings.json sits unencrypted beside the vault, so anything in it may have been edited by someone else.
        Settings fresh = new();
        _settings.KeyPath = string.IsNullOrWhiteSpace(_settings.KeyPath) || !BgMedia.IsLocalSyntax(_settings.KeyPath) ? fresh.KeyPath : _settings.KeyPath;
        _settings.ExtraBackupDir = BgMedia.IsLocalSyntax(_settings.ExtraBackupDir) ? _settings.ExtraBackupDir! : "";
        _settings.Theme ??= "";
        _settings.GenLength = Math.Clamp(_settings.GenLength, 8, 64);
        if (double.IsNaN(_settings.Dim)) _settings.Dim = fresh.Dim;
        _settings.Dim = Math.Clamp(_settings.Dim, 0, 0.95);
        _settings.BackgroundFile ??= "";
        _settings.BackgroundSource ??= "";
        _settings.FfmpegPath ??= "";
        // Settings written before there could be several folders only have the single one.
        _settings.BackgroundFolders ??= string.IsNullOrWhiteSpace(_settings.BackgroundFolder) ? new() : new() { _settings.BackgroundFolder };
        _settings.BackgroundStill ??= "";
        _settings.FfmpegSha256 ??= "";
        // Background settings may only name plain paths on this PC's own drives ("X:\..."). Anything else,
        // such as a \\server\share path, is dropped so that no setting can make DPM contact another computer.
        _settings.BackgroundFolders.RemoveAll(f => !BgMedia.IsLocalSyntax(f));
        if (!BgMedia.IsLocalSyntax(_settings.BackgroundSource)) _settings.BackgroundSource = "";
        if (!BgMedia.IsLocalSyntax(_settings.FfmpegPath)) { _settings.FfmpegPath = ""; _settings.FfmpegSha256 = ""; }
        _settings.BackgroundPositions ??= new();
        _settings.BackgroundPositions.RemoveAll(p => p == null || string.IsNullOrEmpty(p.Path));
        if (double.IsNaN(_settings.PanelOpacity)) _settings.PanelOpacity = App.DefaultPanel;
    }

    void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            _settings.BackgroundFolder = BgFolders.FirstOrDefault() ?? ""; // what older versions read
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(_settings, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* settings are cosmetic; never block on them */ }
    }

    void Menu_Click(object sender, RoutedEventArgs e)
    {
        var b = (Button)sender;
        b.ContextMenu.PlacementTarget = b;
        b.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        b.ContextMenu.IsOpen = true;
    }

    void Theme_Click(object sender, RoutedEventArgs e)
    {
        _settings.Theme = App.ApplyTheme((string)((MenuItem)sender).Header);
        foreach (MenuItem m in ThemeMenu.Items) m.IsChecked = (string)m.Header == _settings.Theme;
        SaveSettings();
        Status("Theme: " + _settings.Theme);
    }

    // ---------- background ----------

    /// <summary>
    /// Pictures and GIFs are always copied beside the vault (so the lock screen shows them when their drive is
    /// unplugged), and so are videos up to this size. Larger videos are played from where they are; the lock
    /// screen then shows a still frame that is saved beside the vault instead.
    /// </summary>
    const long CopyLimit = 64L * 1024 * 1024;
    const string FfmpegDeclined = "declined";
    const int MaxPositions = 400;

    readonly BgLibrary _bgLib = new();
    BgPlayer? _player;                              // the video or GIF that is playing
    BgPlayer? _starting;                            // one that has not shown its first frame yet
    TaskCompletionSource<string?>? _startingDone;
    int _bgGen;                                     // goes up with every change, so a slow load that was overtaken is dropped
    int _keepGen;                                   // the same for the copy into the data folder
    int _fadeId;
    string _bgShown = "";                           // the file on screen right now
    string _bgKey = "";                             // the file its position is remembered under (the original, not our copy)
    bool _bgKept = true;                            // false while something is only being tried out (browser preview)
    string _lastRandom = "";
    readonly List<string> _bag = new();             // the rest of the current random round: every file once before any repeats
    (BgFile File, Task<BgLoaded?>? Load)? _next;    // the next random pick, decoded ahead so Ctrl+B only has to swap
    bool _sourceSeen, _watching;
    bool _ffBusy, _ffAsked;
    (double X, double Y) _align = (0.5, 0.5);       // where the picture sits now
    bool _dragging;
    Point _dragFrom;
    (double X, double Y) _dragStart;
    readonly DispatcherTimer _resized = new() { Interval = TimeSpan.FromMilliseconds(700) };
    readonly DispatcherTimer _slide = new();

    static readonly (string Name, int Seconds)[] SlideChoices =
    {
        ("Off", 0), ("Every 30 seconds", 30), ("Every minute", 60), ("Every 5 minutes", 300),
        ("Every 15 minutes", 900), ("Every hour", 3600),
    };

    List<string> BgFolders => _settings.BackgroundFolders ??= new();
    List<BgPosition> BgPositions => _settings.BackgroundPositions ??= new();
    bool Moving => MoveLayer.Visibility == Visibility.Visible;

    /// <summary>The size in pixels a background has to cover: the window, or for stills the whole screen so maximising stays sharp.</summary>
    (int W, int H) BgBox(bool wholeScreen)
    {
        double scale = System.Windows.Media.VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double w = ActualWidth > 0 ? ActualWidth : Width, h = ActualHeight > 0 ? ActualHeight : Height;
        if (wholeScreen)
        {
            w = Math.Max(w, SystemParameters.PrimaryScreenWidth);
            h = Math.Max(h, SystemParameters.PrimaryScreenHeight);
            return ((int)Math.Clamp(w * scale, 320, 3840), (int)Math.Clamp(h * scale, 200, 2160));
        }
        // Video frames cross a pipe 30 times a second: keep them at window size, and at most full HD.
        return ((int)Math.Clamp(w * scale, 320, 1920), (int)Math.Clamp(h * scale, 200, 1080));
    }

    /// <summary>
    /// Finds the kept background on disk: its copy beside the vault, else the original file; and the still frame
    /// saved for a video. Runs on a background thread, so a sleeping or slow drive never holds up the window.
    /// </summary>
    static (string? Path, string? Still) FindSaved(string file, string source, string still)
    {
        string? path = null, stillPath = null;
        try
        {
            // GetFileName: a hand-edited setting cannot point outside the data folder.
            if (still.Length > 0 && Path.Combine(DataDir, Path.GetFileName(still)) is { } s && File.Exists(s)) stillPath = s;
            if (file.Length > 0 && Path.Combine(DataDir, Path.GetFileName(file)) is { } f && File.Exists(f)) path = f;
            if (path == null && BgMedia.IsLocalPath(source) && File.Exists(source)) path = source;
        }
        catch { /* odd characters in a hand-edited setting */ }
        return (path, stillPath);
    }

    /// <summary>Shows the kept background again (start-up, end of a preview, after its drive came or went).</summary>
    async void ApplyBackground()
    {
        BgDim.Opacity = _settings.Dim;
        int gen = ++_bgGen;
        DropStarting();
        string file = _settings.BackgroundFile, source = _settings.BackgroundSource, still = _settings.BackgroundStill;
        var (path, stillPath) = await Task.Run(() => FindSaved(file, source, still));
        if (gen != _bgGen) return;
        string key = source.Length > 0 ? source : file;
        bool? shown = false;
        if (path != null) shown = await ShowBackground(path, null, key, stillPath, kept: true);
        else if (stillPath != null) shown = await ShowBackground(stillPath, null, key, null, kept: true); // the video's drive is away
        else ++_bgGen;
        if (shown == false) ClearBackground();
    }

    void ClearBackground()
    {
        DropStarting();
        StopPlayer();
        SetPicture(null, "");
        _bgShown = "";
        _bgKept = true;
    }

    void StopPlayer()
    {
        _player?.Dispose(); // kills its ffmpeg
        _player = null;
    }

    void DropStarting()
    {
        _starting?.Dispose();
        _starting = null;
        _startingDone?.TrySetResult("cancelled");
        _startingDone = null;
    }

    static string BgNote(string path) =>
        BgMedia.KindOf(path) == BgKind.Gif && Ffmpeg.Exe == null ? "  (first frame only: animation needs FFmpeg)" : "";

    /// <summary>
    /// Makes the confirmed ffmpeg.exe usable for this session, or asks about one that was found. DPM never
    /// runs an ffmpeg the user has not confirmed by its full path, and asks again when the file has changed
    /// (its SHA-256 is compared). Does nothing while the vault is locked.
    /// </summary>
    internal async Task EnsureFfmpeg()
    {
        if (Ffmpeg.Exe != null || !Unlocked || _ffBusy || _ffAsked) return;
        _ffBusy = true;
        try
        {
            string path = _settings.FfmpegPath, known = _settings.FfmpegSha256;
            bool confirmed = path.Length > 0 && known.Length == 64;
            if (!confirmed)
            {
                string? found = await Task.Run(Ffmpeg.FindCandidate);
                if (found == null) return; // none today; look again the next time
                if (known == FfmpegDeclined && found.Equals(path, StringComparison.OrdinalIgnoreCase)) { _ffAsked = true; return; }
                path = found;
            }
            string? hash = await Task.Run(() => Ffmpeg.Inspect(path)); // ~100 MB to hash: not on the UI thread
            _ffAsked = true;
            if (hash == null)
            {
                if (confirmed) Status($"The FFmpeg that was confirmed ({path}) is no longer there. MENU > Browse backgrounds > LOCATE FFMPEG.");
                return;
            }
            if (confirmed && hash == known) { Ffmpeg.Accept(); _ffAsked = false; return; }
            if (!Unlocked) { Ffmpeg.Reject(); return; }
            string text = confirmed
                ? $"The FFmpeg program DPM was allowed to use has CHANGED since you confirmed it:\n\n{path}\n\nSHA-256 now:\n{hash}\n\n" +
                  "If you updated FFmpeg yourself this is expected. If not, choose No.\n\nLet DPM run this program for video and GIF backgrounds?"
                : $"Video and animated GIF backgrounds are decoded by FFmpeg. DPM found this one:\n\n{path}\n\nSHA-256:\n{hash}\n\n" +
                  "Let DPM run this program for backgrounds? It is only started while the vault is unlocked, only reads the " +
                  "background file, and cannot use the network. DPM remembers your answer and asks again if the file ever changes.";
            bool yes = MessageBox.Show(this, text, "DPM", MessageBoxButton.YesNo,
                confirmed ? MessageBoxImage.Warning : MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
            if (yes && Unlocked)
            {
                Ffmpeg.Accept();
                _settings.FfmpegPath = path;
                _settings.FfmpegSha256 = hash;
            }
            else
            {
                Ffmpeg.Reject();
                // A changed file that was refused keeps its old hash, so the question comes back next time.
                if (!confirmed) { _settings.FfmpegPath = path; _settings.FfmpegSha256 = FfmpegDeclined; }
            }
            SaveSettings();
        }
        finally { _ffBusy = false; }
    }

    /// <summary>The user pointed to an ffmpeg.exe themselves (background browser). False when it cannot be used.</summary>
    internal async Task<bool> LocateFfmpeg(string path)
    {
        if (!Unlocked) return false;
        string? hash = await Task.Run(() => Ffmpeg.Inspect(path));
        if (hash == null || !Unlocked) { Ffmpeg.Reject(); return false; }
        Ffmpeg.Accept();
        _settings.FfmpegPath = path;
        _settings.FfmpegSha256 = hash;
        SaveSettings();
        return true;
    }

    /// <summary>
    /// Puts a picture, GIF or video on screen without ever making the window wait: reading and decoding happen
    /// on other threads and the old background stays until the new one is ready. True = shown, false = it could
    /// not be loaded (the reason is in the status line), null = a newer change overtook this one.
    /// key = the file the position is remembered under; still = picture to show for a video while ffmpeg may not run.
    /// </summary>
    async Task<bool?> ShowBackground(string path, Task<BgLoaded?>? loaded = null, string? key = null, string? still = null, bool kept = false)
    {
        int gen = ++_bgGen;
        DropStarting();
        key ??= path;
        string name = Path.GetFileName(key);
        BgKind? kind = BgMedia.KindOf(path);
        if (kind == null) { Status($"{name} is not a picture, GIF or video DPM can show."); return false; }
        if (!BgMedia.IsLocalPath(path)) { Status($"{name} is not on a disk of this PC. Network locations are never opened."); return false; }
        bool moving = kind != BgKind.Still;
        if (moving && Unlocked && Ffmpeg.Exe == null)
        {
            await EnsureFfmpeg();
            if (gen != _bgGen) return null;
        }

        if (moving && Unlocked && Ffmpeg.Exe != null)
        {
            var (w, h) = BgBox(false);
            var player = new BgPlayer(path, w, h, Dispatcher);
            var done = new TaskCompletionSource<string?>();
            player.FirstFrame += _ => done.TrySetResult(null);
            player.Failed += (_, why) => done.TrySetResult(why);
            player.Ended += PlayerEnded;
            _starting = player;
            _startingDone = done;
            player.Start();
            string? error = await done.Task;
            if (_starting == player) { _starting = null; _startingDone = null; }
            if (gen != _bgGen) { player.Dispose(); return null; }
            if (error != null)
            {
                player.Dispose();
                Status($"Could not play {name}: {error}");
                return false;
            }
            StopPlayer();
            _player = player;
            player.Paused = WindowState == WindowState.Minimized;
            SetPicture(player.Bitmap, key);
            FrameVideoLater(player, key);
        }
        else
        {
            // Stills. A video or GIF is also shown as a still while the vault is locked (no ffmpeg runs then)
            // or when there is no ffmpeg: its saved frame, or for a GIF the first frame Windows can read itself.
            string? file = !moving ? path : still ?? (kind == BgKind.Gif ? path : null);
            if (file == null)
            {
                if (Unlocked) Status(Ffmpeg.MissingText);
                return false;
            }
            var (w, h) = BgBox(true);
            bool look = WantFaces(key);
            BgLoaded? got = await (loaded != null && file == path ? loaded : Task.Run(() => BgMedia.Load(file, w, h, look)));
            if (gen != _bgGen) return null;
            if (got == null) { Status($"{name} could not be loaded as a picture."); return false; }
            StopPlayer();
            if (got.Looked) RememberFace(key, got.Face);
            SetPicture(got.Image, key);
        }
        _bgShown = path;
        _bgKept = kept;
        return true;
    }

    /// <summary>Playback stopped by itself. If the file is gone (drive unplugged) fall back to the copy or the saved still.</summary>
    void PlayerEnded(BgPlayer player, bool gone)
    {
        if (_player != player) return;
        StopPlayer(); // the last frame stays
        if (gone) ApplyBackground();
    }

    /// <summary>Swaps the picture. The old one fades out over the new one, which is cheap (one extra image for 300 ms).</summary>
    void SetPicture(System.Windows.Media.ImageSource? picture, string key)
    {
        int id = ++_fadeId;
        if (picture != null && BgImage.Source != null && !ReferenceEquals(picture, BgImage.Source))
        {
            BgFade.Source = BgImage.Source;
            BgFade.Width = BgImage.Width;
            BgFade.Height = BgImage.Height;
            Canvas.SetLeft(BgFade, Canvas.GetLeft(BgImage));
            Canvas.SetTop(BgFade, Canvas.GetTop(BgImage));
            BgFade.Opacity = 0; // where it rests once the animation is over
            var fade = new System.Windows.Media.Animation.DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(300))
            { FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop };
            fade.Completed += (_, _) => { if (id == _fadeId) BgFade.Source = null; };
            BgFade.BeginAnimation(OpacityProperty, fade);
        }
        else
        {
            BgFade.BeginAnimation(OpacityProperty, null);
            BgFade.Source = null;
        }
        BgImage.Source = picture;
        _bgKey = key;
        LayoutBackground();
    }

    // ---------- position of the picture ----------

    BgPosition? PositionOf(string key) =>
        key.Length == 0 ? null : BgPositions.FindLast(p => p.Path.Equals(key, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether to look for a face in this file: only when the user has not placed it and it was not looked at before.</summary>
    bool WantFaces(string key) => _settings.AutoFrame && PositionOf(key) == null;

    void AddPosition(BgPosition p)
    {
        BgPositions.Add(p);
        // Automatic entries go first when the list is full; what the user placed by hand stays longest.
        while (BgPositions.Count > MaxPositions)
        {
            int drop = BgPositions.FindIndex(x => x.Auto);
            BgPositions.RemoveAt(drop >= 0 ? drop : 0);
        }
    }

    /// <summary>Notes where the face is in a picture (or that there is none), unless the file already has an entry.</summary>
    void RememberFace(string key, (double X, double Y)? face)
    {
        if (key.Length == 0 || PositionOf(key) != null) return;
        AddPosition(new BgPosition { Path = key, Auto = true, X = face?.X ?? -1, Y = face?.Y ?? -1 });
    }

    /// <summary>A video has no decoded still to look at beforehand: look at its first frame once it plays.</summary>
    void FrameVideoLater(BgPlayer player, string key)
    {
        if (!WantFaces(key) || player.Bitmap == null) return;
        BitmapSource frame = player.Bitmap.Clone();
        frame.Freeze();
        Task.Run(() => FaceFrame.Find(frame)).ContinueWith(t => Dispatcher.BeginInvoke(() =>
        {
            RememberFace(key, t.Status == TaskStatus.RanToCompletion ? t.Result : null);
            if (_bgKey == key) LayoutBackground();
        }));
    }

    /// <summary>
    /// Where the picture goes, as fractions of the part that does not fit (0.5 = centred): the user's own
    /// placement first; else, with auto-framing, on the face, or the upper part of a tall picture.
    /// It is worked out again whenever the window changes size.
    /// </summary>
    (double X, double Y) Alignment(double imageW, double imageH, double hostW, double hostH)
    {
        BgPosition? pos = PositionOf(_bgKey);
        if (pos is { Auto: false }) return (Math.Clamp(pos.X, 0, 1), Math.Clamp(pos.Y, 0, 1));
        if (!_settings.AutoFrame) return (0.5, 0.5);
        var a = pos is { X: >= 0, Y: >= 0 }
            ? FaceFrame.Align(pos.X, pos.Y, imageW, imageH, hostW, hostH)
            : FaceFrame.Fallback(imageW, imageH, hostW, hostH);
        return (Math.Clamp(a.X, 0, 1), Math.Clamp(a.Y, 0, 1));
    }

    /// <summary>
    /// Sizes and places the picture: it fills the window (or, in "whole picture" mode, fits inside it) and is
    /// shifted only within the part that hangs over, so no empty band can appear.
    /// </summary>
    void LayoutBackground()
    {
        if (BgImage.Source is not BitmapSource s) return;
        double hostW = BgHost.ActualWidth, hostH = BgHost.ActualHeight;
        if (hostW <= 0 || hostH <= 0 || s.PixelWidth < 1 || s.PixelHeight < 1) return;
        bool whole = _settings.BackgroundWhole;
        double k = whole ? Math.Min(hostW / s.PixelWidth, hostH / s.PixelHeight) : Math.Max(hostW / s.PixelWidth, hostH / s.PixelHeight);
        double w = s.PixelWidth * k, h = s.PixelHeight * k;
        _align = whole ? (0.5, 0.5) : Alignment(s.PixelWidth, s.PixelHeight, hostW, hostH);
        BgImage.Width = w;
        BgImage.Height = h;
        Canvas.SetLeft(BgImage, (hostW - w) * _align.X);
        Canvas.SetTop(BgImage, (hostH - h) * _align.Y);
    }

    void BgHost_SizeChanged(object sender, SizeChangedEventArgs e) => LayoutBackground();

    void PlaceBackground(double x, double y)
    {
        if (_bgKey.Length == 0) return;
        BgPositions.RemoveAll(p => p.Path.Equals(_bgKey, StringComparison.OrdinalIgnoreCase));
        AddPosition(new BgPosition { Path = _bgKey, X = Math.Clamp(x, 0, 1), Y = Math.Clamp(y, 0, 1) });
        LayoutBackground();
    }

    void BgMove_Click(object sender, RoutedEventArgs e) => StartMove();

    void StartMove()
    {
        if (!Unlocked || Moving) return;
        if (BgImage.Source == null) { Status("There is no background to move."); return; }
        if (_settings.BackgroundWhole) { Status("The whole picture is shown, so there is nothing to move. Untick MENU > Show the whole picture first."); return; }
        MoveHint.Text = "MOVE BACKGROUND\ndrag the picture, or use the arrow keys\nC = centre     A = automatic     Esc / Enter / right-click = done";
        MoveLayer.Visibility = Visibility.Visible;
    }

    void EndMove()
    {
        if (!Moving) return;
        _dragging = false;
        MoveLayer.ReleaseMouseCapture();
        MoveLayer.Visibility = Visibility.Collapsed;
        SaveSettings();
    }

    void Move_Down(object sender, MouseButtonEventArgs e)
    {
        _dragging = true;
        _dragFrom = e.GetPosition(this);
        _dragStart = _align;
        MoveLayer.CaptureMouse();
    }

    void Move_Drag(object sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        Vector d = e.GetPosition(this) - _dragFrom;
        // The picture follows the mouse; a direction in which nothing hangs over does not move.
        double overX = BgImage.Width - BgHost.ActualWidth, overY = BgImage.Height - BgHost.ActualHeight;
        PlaceBackground(overX > 0.5 ? _dragStart.X - d.X / overX : _dragStart.X,
                        overY > 0.5 ? _dragStart.Y - d.Y / overY : _dragStart.Y);
    }

    void Move_Up(object sender, MouseButtonEventArgs e)
    {
        _dragging = false;
        MoveLayer.ReleaseMouseCapture();
    }

    void Move_Done(object sender, MouseButtonEventArgs e) => EndMove();

    /// <summary>Keys while "move background" is on. Everything is swallowed so nothing is typed into the search box.</summary>
    void MoveKey(KeyEventArgs e)
    {
        e.Handled = true;
        // A direction in which nothing hangs over does not move.
        double sx = BgImage.Width - BgHost.ActualWidth > 0.5 ? 0.03 : 0, sy = BgImage.Height - BgHost.ActualHeight > 0.5 ? 0.03 : 0;
        switch (e.Key)
        {
            case Key.Left: PlaceBackground(_align.X + sx, _align.Y); break;   // the picture moves left: more of its right side shows
            case Key.Right: PlaceBackground(_align.X - sx, _align.Y); break;
            case Key.Up: PlaceBackground(_align.X, _align.Y + sy); break;
            case Key.Down: PlaceBackground(_align.X, _align.Y - sy); break;
            case Key.C or Key.Home: PlaceBackground(0.5, 0.5); break;
            case Key.A:
                // Forget the manual placement: back to automatic framing.
                BgPositions.RemoveAll(p => !p.Auto && p.Path.Equals(_bgKey, StringComparison.OrdinalIgnoreCase));
                LayoutBackground();
                break;
            case Key.Escape or Key.Enter: EndMove(); break;
        }
    }

    void BgWhole_Click(object sender, RoutedEventArgs e)
    {
        _settings.BackgroundWhole = WholeItem.IsChecked;
        SaveSettings();
        LayoutBackground();
        Status(_settings.BackgroundWhole ? "The whole picture is shown." : "The picture fills the window.");
    }

    void BgAutoFrame_Click(object sender, RoutedEventArgs e)
    {
        _settings.AutoFrame = AutoFrameItem.IsChecked;
        SaveSettings();
        LayoutBackground();
        Status(_settings.AutoFrame
            ? "Pictures you have not moved yourself are framed on the face, or on their upper part when no face is found."
            : "Pictures are centred unless you move them.");
    }

    // ---------- keeping a background ----------

    /// <summary>
    /// Remembers the file as the background and copies it beside the vault in the background. Until the copy is
    /// complete (and for videos too large to copy) the original file is what the settings point to. For a video
    /// or GIF the frame on screen is saved too: that is what the lock screen shows, where no ffmpeg may run.
    /// </summary>
    void KeepBackground(string path, bool copyVideo = true)
    {
        int id = ++_keepGen;
        if (_settings.Dim > 0.8) { _settings.Dim = 0.6; DimSlider.Value = 0.6; }
        BitmapSource? frame = null;
        if (_player is { Bitmap: { } playing } p && p.File == path)
        {
            frame = playing.Clone();
            frame.Freeze();
        }
        _settings.BackgroundSource = path;
        _settings.BackgroundFile = "";
        _settings.BackgroundStill = "";
        _bgKept = true;
        _sourceSeen = true;
        SaveSettings();
        // A new name every time: the old copy may still be open in an ffmpeg that is just being stopped.
        string stem = $"background.{DateTime.UtcNow.Ticks:x}";
        string ext = Path.GetExtension(path).ToLowerInvariant();
        bool video = BgMedia.KindOf(path) == BgKind.Video;
        Task.Run(() =>
        {
            string copyName = "", stillName = "";
            try
            {
                Directory.CreateDirectory(DataDir);
                if (frame != null)
                {
                    string still = Path.Combine(DataDir, stem + ".still.jpg");
                    var enc = new JpegBitmapEncoder { QualityLevel = 90 };
                    enc.Frames.Add(BitmapFrame.Create(frame));
                    using (var f = File.Create(still + ".part")) enc.Save(f);
                    File.Move(still + ".part", still, true);
                    stillName = Path.GetFileName(still);
                }
                if (BgMedia.IsLocalPath(path) && (!video || (copyVideo && new FileInfo(path).Length <= CopyLimit)))
                {
                    string target = Path.Combine(DataDir, stem + ext);
                    File.Copy(path, target + ".part", true);
                    if (id == Volatile.Read(ref _keepGen))
                    {
                        File.Move(target + ".part", target, true);
                        copyName = Path.GetFileName(target);
                    }
                }
            }
            catch { /* no copy: the original stays in use */ }
            Dispatcher.BeginInvoke(() =>
            {
                if (id != _keepGen)
                {
                    // Overtaken by a newer choice: take our files away again, keep the newer ones.
                    Task.Run(() => CleanCopies(stem, deleteThese: true));
                    return;
                }
                _settings.BackgroundFile = copyName;
                _settings.BackgroundStill = stillName;
                SaveSettings();
                Task.Run(() => CleanCopies(stem, deleteThese: false));
            });
        });
    }

    /// <summary>
    /// Deletes background copies in the data folder: either every one except those of the given name stem, or
    /// only those of that stem. A file that is still open is left for the next time.
    /// </summary>
    static void CleanCopies(string stem, bool deleteThese)
    {
        try
        {
            foreach (string old in Directory.GetFiles(DataDir, "background.*"))
            {
                bool ours = stem.Length > 0 && Path.GetFileName(old).StartsWith(stem + ".", StringComparison.OrdinalIgnoreCase);
                if (ours == deleteThese)
                    try { File.Delete(old); } catch { }
            }
        }
        catch { /* no data folder yet */ }
    }

    async Task SetBackground(string file)
    {
        if (await ShowBackground(file) != true) return;
        _lastRandom = file;
        KeepBackground(file);
        RestartSlideshow();
        Status("Background changed." + BgNote(file));
    }

    async void BgChoose_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "Choose a background picture, GIF or video", Filter = BgMedia.DialogFilter };
        if (BgFolders.FirstOrDefault(_bgLib.Present) is { } dir) dlg.InitialDirectory = dir;
        if (dlg.ShowDialog(this) != true) return;
        await SetBackground(dlg.FileName);
    }

    // ---------- random background / slideshow ----------

    /// <summary>The files a random pick chooses from. Without ffmpeg, videos are left out.</summary>
    List<BgFile> BgPool()
    {
        List<BgFile> files = _bgLib.All();
        if (Ffmpeg.Exe == null) files.RemoveAll(f => f.Kind == BgKind.Video);
        return files;
    }

    /// <summary>Reads the folder lists again in the background and gets the first random pick ready.</summary>
    Task RescanBackgrounds()
    {
        _next = null;
        _bag.Clear();
        Task scan = _bgLib.Refresh(BgFolders);
        scan.ContinueWith(_ => Dispatcher.BeginInvoke(() => { if (_next == null && _bgLib.Ready == scan) QueueNext(BgPool()); }));
        return scan;
    }

    /// <summary>
    /// The next file of the current round. A round is all files in random order, so nothing repeats until
    /// everything has been shown; then a new round is shuffled.
    /// </summary>
    BgFile? NextFromBag(List<BgFile> files)
    {
        if (files.Count == 0) return null;
        var byPath = new Dictionary<string, BgFile>(StringComparer.OrdinalIgnoreCase);
        foreach (BgFile f in files) byPath[f.Path] = f;
        while (true)
        {
            if (_bag.Count == 0)
            {
                _bag.AddRange(byPath.Keys);
                for (int i = _bag.Count - 1; i > 0; i--)
                {
                    int j = RandomNumberGenerator.GetInt32(i + 1);
                    (_bag[i], _bag[j]) = (_bag[j], _bag[i]);
                }
                // Do not start the new round with the picture that ended the old one.
                if (_bag.Count > 1 && _bag[^1].Equals(_lastRandom, StringComparison.OrdinalIgnoreCase))
                    (_bag[0], _bag[^1]) = (_bag[^1], _bag[0]);
            }
            string path = _bag[^1];
            _bag.RemoveAt(_bag.Count - 1);
            if (byPath.TryGetValue(path, out BgFile? file)) return file; // files that have gone since are skipped
        }
    }

    /// <summary>Chooses the random background after this one and, if it is a still, decodes it right away.</summary>
    void QueueNext(List<BgFile> files)
    {
        _next = null;
        if (NextFromBag(files) is not { } pick) return;
        var (w, h) = BgBox(true);
        bool still = pick.Kind == BgKind.Still || (pick.Kind == BgKind.Gif && Ffmpeg.Exe == null);
        bool look = WantFaces(pick.Path);
        _next = (pick, still ? Task.Run(() => BgMedia.Load(pick.Path, w, h, look)) : null);
    }

    /// <summary>
    /// Shows the next random file from the background folders. Quiet = say nothing (unlock, slideshow).
    /// slideshow = an automatic change: videos are then not copied beside the vault every time.
    /// </summary>
    async void RandomBackground(bool quiet, bool slideshow = false)
    {
        try
        {
            if (BgFolders.Count == 0)
            {
                if (!quiet) Status("There is no background folder yet. MENU > Background folders > Add folder.");
                return;
            }
            Task scan = _bgLib.Ready;
            if (!scan.IsCompleted)
            {
                if (!quiet) Status("Reading the background folders...");
                await scan;
            }
            if (_bgLib.All().Count == 0) await RescanBackgrounds(); // perhaps the drive was plugged in after the last look
            if (Ffmpeg.Exe == null && Unlocked && _bgLib.All().Any(f => f.Kind != BgKind.Still)) await EnsureFfmpeg();
            List<BgFile> files = BgPool();
            if (files.Count == 0)
            {
                if (!quiet)
                    Status(_bgLib.AnyPresent
                        ? "No pictures or videos were found in the background folders."
                        : "None of the background folders was found (drive not plugged in?). See MENU > Background folders.");
                return;
            }
            // A file that cannot be loaded is skipped, a few times over if need be.
            for (int attempt = 0; attempt < 6; attempt++)
            {
                BgFile? file;
                Task<BgLoaded?>? load = null;
                if (_next is { } ready && files.Any(f => f.Path == ready.File.Path)) (file, load) = ready;
                else file = NextFromBag(files);
                _next = null;
                if (file == null) break;
                bool? shown = await ShowBackground(file.Path, load);
                if (shown == null) return; // a newer change took over
                if (shown == true)
                {
                    _lastRandom = file.Path;
                    KeepBackground(file.Path, copyVideo: !slideshow);
                    if (!quiet)
                        Status($"Background: {file.Name}  ({files.Count} files in {BgFolders.Count} folder(s)){BgNote(file.Path)}");
                    break;
                }
            }
            QueueNext(files);
            if (!slideshow) RestartSlideshow(); // a change by hand: the next automatic one is a full interval away
            if (_bgLib.Stale) _ = _bgLib.Refresh(BgFolders); // pick up new files for the next time, without waiting
        }
        catch (Exception ex) { if (!quiet) Status("Could not change the background: " + ex.Message); }
    }

    void BgRandom_Click(object sender, RoutedEventArgs e) => RandomBackground(false);

    void BgShuffle_Click(object sender, RoutedEventArgs e)
    {
        _settings.ShuffleBackground = ShuffleItem.IsChecked;
        SaveSettings();
        Status(_settings.ShuffleBackground ? "A new random background will be shown at every unlock." : "Background stays the same.");
    }

    void RebuildSlideMenu()
    {
        SlideMenu.Items.Clear();
        foreach (var (name, seconds) in SlideChoices)
        {
            var item = new MenuItem { Header = name, IsCheckable = true, IsChecked = seconds == _settings.SlideshowSeconds };
            item.Click += (_, _) =>
            {
                _settings.SlideshowSeconds = seconds;
                SaveSettings();
                RebuildSlideMenu();
                RestartSlideshow();
                Status(seconds == 0 ? "Slideshow off." : $"Slideshow: a new background {name.ToLowerInvariant()}. Ctrl+B skips to the next one.");
            };
            SlideMenu.Items.Add(item);
        }
    }

    /// <summary>The slideshow only runs while the vault is open and the window can be seen.</summary>
    void RestartSlideshow()
    {
        _slide.Stop();
        if (_settings.SlideshowSeconds <= 0 || !Unlocked || WindowState == WindowState.Minimized) return;
        _slide.Interval = TimeSpan.FromSeconds(Math.Max(5, _settings.SlideshowSeconds));
        _slide.Start();
    }

    /// <summary>
    /// Slideshow timer. It does not count as activity (_lastInput is not touched), so the vault still locks
    /// itself after 10 idle minutes.
    /// </summary>
    void SlideTick()
    {
        if (!Unlocked || WindowState == WindowState.Minimized || Moving || OwnedWindows.OfType<BgBrowser>().Any()) return;
        RandomBackground(quiet: true, slideshow: true);
    }

    // ---------- background folders / browser ----------

    void RebuildFoldersMenu()
    {
        FoldersMenu.Items.Clear();
        var add = new MenuItem { Header = "Add folder..." };
        add.Click += (_, _) => AddBgFolders(this);
        FoldersMenu.Items.Add(add);
        if (BgFolders.Count > 0) FoldersMenu.Items.Add(new Separator());
        foreach (string folder in BgFolders)
        {
            // "_" would otherwise be read as a keyboard shortcut marker.
            var item = new MenuItem { Header = "Remove  " + folder.Replace("_", "__") };
            item.Click += (_, _) => RemoveBgFolder(folder);
            FoldersMenu.Items.Add(item);
        }
    }

    /// <summary>Asks for one or more folders and adds them. False when nothing was added.</summary>
    internal bool AddBgFolders(Window owner)
    {
        var dlg = new OpenFolderDialog { Title = "Add folders of backgrounds (subfolders are included)", Multiselect = true };
        if (dlg.ShowDialog(owner) != true) return false;
        int added = 0, refused = 0;
        foreach (string folder in dlg.FolderNames)
        {
            if (!BgMedia.IsLocalPath(folder)) refused++;
            else if (!BgFolders.Contains(folder, StringComparer.OrdinalIgnoreCase)) { BgFolders.Add(folder); added++; }
        }
        if (added == 0)
        {
            Status(refused > 0 ? "Only folders on a disk of this PC can be used (no network locations)." : "That folder is already in the list.");
            return false;
        }
        SaveSettings();
        RebuildFoldersMenu();
        RescanBackgrounds();
        Status($"Added {added} background folder(s). {BgFolders.Count} in the list.");
        return true;
    }

    internal void RemoveBgFolder(string folder)
    {
        if (!BgFolders.Remove(folder)) return;
        SaveSettings();
        RebuildFoldersMenu();
        RescanBackgrounds();
        Status($"{folder} is no longer a background folder. The files in it were not touched.");
    }

    void BgBrowse_Click(object sender, RoutedEventArgs e)
    {
        if (!Unlocked) return;
        new BgBrowser(this).ShowDialog();
    }

    // What the background browser needs from this window.
    internal BgLibrary BgLib => _bgLib;
    internal IReadOnlyList<string> BgFolderList => BgFolders;
    internal string BgSource => _settings.BackgroundSource;
    internal Task BgRescan() => RescanBackgrounds();
    internal Task<bool?> PreviewBackground(string path) => ShowBackground(path);
    internal void EndPreview() => ApplyBackground();

    internal void KeepPreview(string path)
    {
        _lastRandom = path;
        KeepBackground(path);
        RestartSlideshow();
        Status($"Background: {Path.GetFileName(path)}{BgNote(path)}");
    }

    void BgRemove_Click(object sender, RoutedEventArgs e)
    {
        ++_keepGen;
        _settings.BackgroundFile = "";
        _settings.BackgroundSource = "";
        _settings.BackgroundStill = "";
        ++_bgGen;
        ClearBackground();
        SaveSettings();
        Task.Run(() => CleanCopies("", deleteThese: false));
        Status("Background removed.");
    }

    /// <summary>
    /// A background that is played from its own drive comes back when that drive does. The look at the disk
    /// happens on a background thread.
    /// </summary>
    async void WatchBackground()
    {
        string source = _settings.BackgroundSource;
        if (_watching || source.Length == 0 || _settings.BackgroundFile.Length > 0 || !BgMedia.IsLocalSyntax(source)) return;
        _watching = true;
        bool there = false;
        try { there = await Task.Run(() => BgMedia.IsLocalPath(source) && File.Exists(source)); }
        catch { }
        finally { _watching = false; }
        if (source != _settings.BackgroundSource) return;
        if (there && !_sourceSeen && _starting == null && _player == null && _bgShown != source) ApplyBackground();
        _sourceSeen = there;
    }

    /// <summary>After the window grew a lot (maximised), the video is decoded again at the new size.</summary>
    void RefitVideo()
    {
        if (_player is not { } p || !Unlocked || WindowState == WindowState.Minimized) return;
        var (w, h) = BgBox(false);
        if (w > p.BoxW * 1.25 || h > p.BoxH * 1.25 || (w < p.BoxW * 0.5 && h < p.BoxH * 0.5))
            _ = ShowBackground(p.File, null, _bgKey, null, _bgKept);
    }

    /// <summary>Starts the kept video or GIF again after an unlock (it is only a still picture while locked).</summary>
    void ResumePlayback()
    {
        if (_player != null || !_bgKept) return;
        string name = _settings.BackgroundSource.Length > 0 ? _settings.BackgroundSource : _settings.BackgroundFile;
        if (name.Length > 0 && BgMedia.KindOf(name) is BgKind.Gif or BgKind.Video) ApplyBackground();
    }

    void Dim_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsInitialized || BgDim == null) return;
        _settings.Dim = DimSlider.Value;
        BgDim.Opacity = _settings.Dim;
        if (IsLoaded) SaveSettings();
    }

    void Panel_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsInitialized || PanelBody == null) return;
        _settings.PanelOpacity = PanelSlider.Value;
        PanelBody.Effect = App.ApplyPanel(_settings.PanelOpacity);
        if (IsLoaded) SaveSettings();
    }

    // ---------- lock screen ----------

    void ShowLockScreen(string message)
    {
        MainView.Visibility = Visibility.Collapsed;
        LockView.Visibility = Visibility.Visible;
        StateText.Text = "[ LOCKED ]";
        LockMsg.Text = message;
        bool hasVault = File.Exists(VaultPath);
        SetupPanel.Visibility = hasVault ? Visibility.Collapsed : Visibility.Visible;
        UnlockPanel.Visibility = hasVault ? Visibility.Visible : Visibility.Collapsed;
        LockTitle.Text = hasVault ? "> VAULT LOCKED_" : "> NO VAULT YET_";
        UpdateLockInfo();
    }

    void UpdateLockInfo()
    {
        if (File.Exists(VaultPath))
        {
            bool found = File.Exists(_settings.KeyPath);
            LockInfo.Text = $"key file : {_settings.KeyPath}   {(found ? "[ FOUND ]" : "[ NOT FOUND - insert the key drive ]")}\n" +
                            "sign-in  : Windows Hello on this PC";
        }
        else
        {
            LockInfo.Text =
                "Creating a vault makes a random 256-bit key and stores it in a text file on your USB drive. " +
                "That file is itself locked with Windows Hello on this PC, so opening the vault needs the drive " +
                "AND your Hello sign-in. Windows will ask you to sign in 3 times during setup.";
        }
    }

    void SetBusy(bool busy)
    {
        _busy = busy;
        UnlockBtn.IsEnabled = CreateBtn.IsEnabled = !busy;
    }

    async void Create_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        string keyPath = KeyPathBox.Text.Trim();
        string? root = null;
        try { root = Path.GetPathRoot(Path.GetFullPath(keyPath)); } catch { }
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
        {
            LockMsg.Text = "That drive is not available. Insert the USB drive or fix the path.";
            return;
        }
        if (File.Exists(keyPath) && MessageBox.Show(this,
                $"{keyPath} already exists.\nReplace it? Any vault that used the old key file will no longer open with it.",
                "DPM", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        SetBusy(true);
        try
        {
            var vaultId = Guid.NewGuid();
            byte[] secret = RandomNumberGenerator.GetBytes(32);
            string? err = await WriteKeyFile(secret, vaultId, keyPath, m => LockMsg.Text = m);
            if (err != null) { LockMsg.Text = err; return; }

            Directory.CreateDirectory(DataDir);
            Vault.Save(VaultPath, vaultId, secret, new());
            _settings.KeyPath = keyPath;
            SaveSettings();
            EnterUnlocked(secret, vaultId, new(), viaRecovery: false);
            ShowRecoveryKey(firstTime: true);
        }
        catch (Exception ex) { LockMsg.Text = "Setup failed: " + ex.Message; }
        finally { SetBusy(false); }
    }

    /// <summary>Creates this PC's Hello key for the vault and writes the wrapped secret to the key drive.</summary>
    async Task<string?> WriteKeyFile(byte[] secret, Guid vaultId, string keyPath, Action<string> progress)
    {
        if (!await Hello.IsSupported())
            return "Windows Hello is not set up on this PC. Open Settings > Accounts > Sign-in options, add a PIN, then try again.";

        // A brand-new Windows Hello key under its own name. The key behind the existing key file is not
        // touched until the new file has been written and read back, so cancelling a prompt, a failed
        // write or a pulled drive leaves the old key file working.
        string? oldCred = null;
        try { if (File.Exists(keyPath)) { KeyFile old = KeyFile.Read(keyPath); if (old.VaultId == vaultId) oldCred = old.CredentialToUse(); } }
        catch { /* unreadable old file: nothing to clean up */ }
        string cred = KeyFile.NewCredentialName(vaultId);
        progress("Windows Hello 1/3: creating this PC's key...");
        string? err = await Hello.Create(cred);
        if (err != null) return err;

        byte[] challenge = KeyFile.NewChallenge();
        progress("Windows Hello 2/3: sign in...");
        var (sig1, e1) = await Hello.Sign(cred, challenge);
        if (sig1 == null) { await Hello.Delete(cred); return e1; }
        progress("Windows Hello 3/3: sign in once more to double-check the key...");
        var (sig2, e2) = await Hello.Sign(cred, challenge);
        try
        {
            if (sig2 == null) { await Hello.Delete(cred); return e2; }
            // The key file can only be reopened if Hello gives the same signature every time.
            if (!CryptographicOperations.FixedTimeEquals(sig1, sig2))
            {
                await Hello.Delete(cred);
                return "This PC's Windows Hello cannot be used for a key file (its signatures are not repeatable). Nothing was created.";
            }
            KeyFile kf = KeyFile.Wrap(secret, vaultId, challenge, sig1);
            kf.Credential = cred;
            try
            {
                kf.Write(keyPath); // written beside the old file, read back, then swapped in
                byte[] check = KeyFile.Read(keyPath).Unwrap(sig1);
                bool same = CryptographicOperations.FixedTimeEquals(check, secret);
                CryptographicOperations.ZeroMemory(check);
                if (!same) throw new IOException("the new key file did not open the vault");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or CryptographicException)
            {
                await Hello.Delete(cred);
                return "The key file could not be written (" + ex.Message + "). The previous key file, if there was one, still works.";
            }
            if (oldCred != null && oldCred != cred) await Hello.Delete(oldCred); // the replaced file's key is now useless
            progress("");
            return null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(sig1);
            if (sig2 != null) CryptographicOperations.ZeroMemory(sig2);
        }
    }

    async void Unlock_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || Unlocked) return;
        SetBusy(true);
        try
        {
            if (!File.Exists(_settings.KeyPath))
            {
                LockMsg.Text = $"Key file not found at {_settings.KeyPath}. Insert the key drive.";
                return;
            }
            KeyFile kf;
            try { kf = KeyFile.Read(_settings.KeyPath); }
            catch { LockMsg.Text = "The key file is damaged or is not a DPM key file."; return; }

            Guid vaultId = Vault.ReadVaultId(VaultPath);
            if (kf.VaultId != vaultId) { LockMsg.Text = "This key file belongs to a different vault."; return; }

            LockMsg.Text = "Waiting for Windows Hello...";
            var (sig, err) = await Hello.Sign(kf.CredentialToUse(), kf.ChallengeBytes());
            if (sig == null) { LockMsg.Text = err; return; }

            byte[] secret;
            try { secret = kf.Unwrap(sig); }
            catch (Exception ex) when (ex is CryptographicException or FormatException or InvalidDataException or ArgumentException)
            {
                LockMsg.Text = "This PC's Windows Hello key does not open this key file.";
                return;
            }
            finally { CryptographicOperations.ZeroMemory(sig); }
            List<Entry> loaded;
            try { loaded = Vault.Load(VaultPath, secret); }
            catch { CryptographicOperations.ZeroMemory(secret); throw; } // never leave the key lying in memory after a failure
            EnterUnlocked(secret, vaultId, loaded, viaRecovery: false);
        }
        catch (CryptographicException) { LockMsg.Text = "The vault could not be decrypted (wrong key or damaged vault file)."; }
        catch (Exception ex) { LockMsg.Text = "Unlock failed: " + ex.Message; }
        finally { SetBusy(false); }
    }

    void Recovery_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || Unlocked) return;
        string? text = TextDialog.Show(this, "DPM // RECOVERY KEY",
            "Type the recovery key you wrote down when the vault was created (64 letters and digits).", "", false);
        if (text == null) return;
        byte[]? secret = RecoveryKey.Parse(text);
        if (secret == null) { LockMsg.Text = "A recovery key has 64 characters (0-9, A-F)."; return; }
        try
        {
            EnterUnlocked(secret, Vault.ReadVaultId(VaultPath), Vault.Load(VaultPath, secret), viaRecovery: true);
            Status("Unlocked with the recovery key. Use MENU > Make a new key file to set up a drive again.");
        }
        catch (CryptographicException) { LockMsg.Text = "That recovery key does not open this vault."; }
        catch (Exception ex) { LockMsg.Text = "Unlock failed: " + ex.Message; }
    }

    /// <summary>Opens the key file with its passphrase: the way in that also works on Linux and macOS.</summary>
    async void Passphrase_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || Unlocked) return;
        _settings.KeyPath = KeyPathBox.Text.Trim();
        KeyFile kf;
        try
        {
            if (!BgMedia.IsLocalSyntax(_settings.KeyPath) || !File.Exists(_settings.KeyPath)) { LockMsg.Text = "Key file not found at " + _settings.KeyPath; return; }
            kf = KeyFile.Read(_settings.KeyPath);
        }
        catch { LockMsg.Text = "The key file is damaged or is not a DPM key file."; return; }
        if (!kf.HasPassphrase) { LockMsg.Text = "This key file has no passphrase. Unlock with Windows Hello, then use MENU > Set key file passphrase."; return; }
        string? pass = TextDialog.Show(this, "DPM // PASSPHRASE", "Type the passphrase of this key file.", "", false);
        if (string.IsNullOrEmpty(pass)) return;
        SetBusy(true);
        try
        {
            Guid vaultId = Vault.ReadVaultId(VaultPath);
            if (kf.VaultId != vaultId) { LockMsg.Text = "This key file belongs to a different vault."; return; }
            LockMsg.Text = "Checking the passphrase...";
            byte[]? secret = await Task.Run(() => kf.UnwrapWithPassphrase(pass)); // slow on purpose, so off the window's thread
            if (secret == null) { LockMsg.Text = "That passphrase does not open this key file."; return; }
            List<Entry> loaded;
            try { loaded = Vault.Load(VaultPath, secret); }
            catch { CryptographicOperations.ZeroMemory(secret); throw; }
            SaveSettings();
            EnterUnlocked(secret, vaultId, loaded, viaRecovery: false);
        }
        catch (CryptographicException) { LockMsg.Text = "The vault could not be decrypted (wrong key or damaged vault file)."; }
        catch (Exception ex) { LockMsg.Text = "Unlock failed: " + ex.GetType().Name; }
        finally { SetBusy(false); }
    }

    async void SetPassphrase_Click(object sender, RoutedEventArgs e)
    {
        if (_secret == null || _busy) return;
        KeyFile kf;
        try { kf = KeyFile.Read(_settings.KeyPath); }
        catch { Status("The key file at " + _settings.KeyPath + " could not be read. Plug in the key drive first."); return; }
        if (kf.VaultId != _vaultId) { Status("The key file at " + _settings.KeyPath + " belongs to a different vault."); return; }
        string? pass = TextDialog.Show(this, "DPM // KEY FILE PASSPHRASE",
            "A passphrase lets this key file open the vault on Linux and macOS, where Windows Hello does not exist. " +
            "It also works on any Windows PC.\n\n" +
            "Be aware what this changes: until now the key file was useless without THIS PC's Windows Hello. With a passphrase, " +
            "anyone who gets the key file, a copy of the vault and the passphrase can open the vault on any computer. " +
            "So make it long: at least 16 characters, best four or more unrelated words. " +
            (kf.HasPassphrase ? "This key file already has a passphrase; a new one replaces it. " : "") +
            "Leave the box empty and press OK to remove the passphrase.", "", false);
        if (pass == null) return;
        if (_secret == null) return; // locked while the box was open
        if (pass.Length == 0)
        {
            if (!kf.HasPassphrase) return;
            if (!kf.HasHello) { Status("This key file only opens with its passphrase, so the passphrase cannot be removed."); return; }
            kf.RemovePassphrase();
        }
        else
        {
            if (pass.Length < 16) { Status("That passphrase is too short: use at least 16 characters."); return; }
            string? again = TextDialog.Show(this, "DPM // KEY FILE PASSPHRASE", "Type the same passphrase once more.", "", false);
            if (again == null) return;
            if (again != pass) { Status("The two passphrases were not the same. Nothing was changed."); return; }
            if (_secret == null) return;
            byte[] secret = (byte[])_secret.Clone();
            _busy = true;
            try { await Task.Run(() => kf.SetPassphrase(secret, pass)); }
            finally { CryptographicOperations.ZeroMemory(secret); _busy = false; }
        }
        try
        {
            kf.Write(_settings.KeyPath);
            Status(pass.Length == 0 ? "Passphrase removed from the key file." : "Passphrase set. The key file now also opens on Linux and macOS.");
        }
        catch (Exception ex) { Status("Could not write the key file: " + ex.Message); }
    }

    void EnterUnlocked(byte[] secret, Guid vaultId, List<Entry> entries, bool viaRecovery)
    {
        _secret = secret;
        _vaultId = vaultId;
        _viaRecovery = viaRecovery;
        _all.Clear();
        _all.AddRange(entries);
        BackupVault(overwrite: false); // today's copy, taken before anything is changed
        // Accounts that have sat in the trash for 30 days are removed for good.
        if (_all.RemoveAll(x => x.Deleted is { } d && DateTime.UtcNow - d > TimeSpan.FromDays(30)) > 0) SaveVault();
        _lastInput = DateTime.UtcNow;
        LockView.Visibility = Visibility.Collapsed;
        MainView.Visibility = Visibility.Visible;
        StateText.Text = "[ UNLOCKED ]";
        SearchBox.Text = "";
        RefreshView();
        Status($"{Live.Count()} account(s) loaded.");
        Ffmpeg.Allowed = true; // from here until the next lock, video backgrounds may be decoded
        if (_settings.ShuffleBackground) RandomBackground(quiet: true);
        else ResumePlayback();
        RestartSlideshow();
        SearchBox.Focus();
    }

    void WipeSecret()
    {
        if (_secret != null) CryptographicOperations.ZeroMemory(_secret);
        _secret = null;
    }

    void Lock(string message)
    {
        foreach (Window w in OwnedWindows) w.Close();
        if (Unlocked) BackupVault(_dirty);
        _lastDeleted = null;
        WipeSecret();
        _all.Clear();
        _view.Clear();
        SearchBox.Text = "";
        ClearClipboardIfOurs();
        // Nothing is decoded while locked: ffmpeg is stopped (and may not be started) and the last frame
        // stays as the picture. A preview from the background browser that was not kept goes back to the
        // kept background. The generation goes up first, so a video that was just starting ends silently.
        ++_bgGen;
        DropStarting();
        StopPlayer();
        Ffmpeg.Allowed = false;
        _slide.Stop();
        EndMove();
        if (!_bgKept) ApplyBackground();
        ShowLockScreen(message);
    }

    void Lock_Click(object sender, RoutedEventArgs e) => Lock("");

    void WatchTick()
    {
        if (_clipText != null && DateTime.UtcNow >= _clipClearAt) ClearClipboardIfOurs();
        WatchBackground();
        if (!Unlocked) { if (!_busy) UpdateLockInfo(); return; }
        if (!_viaRecovery && !File.Exists(_settings.KeyPath))
            Lock("Key drive removed - vault locked.");
        else if (DateTime.UtcNow - _lastInput > IdleLock)
            Lock("Locked after 10 minutes without activity.");
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        _lastInput = DateTime.UtcNow;
        if (Unlocked && Moving && Keyboard.Modifiers != ModifierKeys.Control) { MoveKey(e); return; }
        if (!Unlocked || Keyboard.Modifiers != ModifierKeys.Control) return;
        if (e.Key == Key.L) { Lock(""); e.Handled = true; }
        else if (e.Key == Key.M) { if (Moving) EndMove(); else StartMove(); e.Handled = true; }
        else if (e.Key == Key.B) { RandomBackground(false); e.Handled = true; }
        else if (e.Key == Key.N) { New_Click(this, new RoutedEventArgs()); e.Handled = true; }
        else if (e.Key == Key.F) { SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; }
        else if (e.Key == Key.Z && Keyboard.FocusedElement is not TextBox
                 && _lastDeleted is { Deleted: not null } gone && _all.Contains(gone))
        {
            gone.Deleted = null;
            _lastDeleted = null;
            if (SaveVault()) Status($"Restored {gone.Site}.");
            RefreshView();
            e.Handled = true;
        }
    }

    // ---------- list ----------

    void Status(string text) => StatusText.Text = text;

    void RefreshView()
    {
        string q = SearchBox.Text.Trim();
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
        foreach (var x in items.OrderBy(x => x.Group, StringComparer.OrdinalIgnoreCase)
                               .ThenBy(x => x.Site, StringComparer.OrdinalIgnoreCase)
                               .ThenBy(x => x.Username, StringComparer.OrdinalIgnoreCase))
            _view.Add(x);
        FoldBtn.Content = _settings.FoldGroups ? "UNFOLD" : "FOLD";
    }

    void Search_Changed(object sender, TextChangedEventArgs e)
    {
        if (Unlocked) RefreshView();
    }

    bool SaveVault()
    {
        if (_secret == null) return false;
        try { Vault.Save(VaultPath, _vaultId, _secret, _all); _dirty = true; return true; }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Could not save the vault: " + ex.Message, "DPM", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    static Entry? EntryOf(object sender) => (sender as FrameworkElement)?.DataContext as Entry;

    void New_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new EntryDialog(this, _settings, null);
        if (dlg.ShowDialog() != true || !Unlocked) return;
        _all.Add(new Entry
        {
            Site = dlg.Site.Length > 0 ? dlg.Site : Csv.HostOf(dlg.Url),
            Url = dlg.Url, Username = dlg.Username, Password = dlg.Password, Notes = dlg.Notes,
        });
        SaveSettings();
        if (SaveVault()) Status("Account added.");
        RefreshView();
    }

    void Edit(Entry entry)
    {
        var dlg = new EntryDialog(this, _settings, entry);
        if (dlg.ShowDialog() != true || !Unlocked) return;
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

    void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is { } entry) Edit(entry);
    }

    void List_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        // Ignore double-clicks that land on the row buttons.
        for (var d = e.OriginalSource as DependencyObject; d != null && d is not ListBoxItem;
             d = d is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(d) : null)
            if (d is Button) return;
        if (List.SelectedItem is Entry entry) Edit(entry);
    }

    void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is not { } entry) return;
        entry.Deleted = DateTime.UtcNow; // goes to the trash, not gone yet
        entry.Revealed = false;
        _lastDeleted = entry;
        if (SaveVault()) Status($"Moved {entry.Site} to the trash. Ctrl+Z to undo, or MENU > Trash.");
        RefreshView();
    }

    void Show_Click(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is { } entry) entry.Revealed = !entry.Revealed;
    }

    void Verify_Click(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is not { } entry) return;
        entry.SetVerified(!entry.Verified.HasValue);
        if (SaveVault())
            Status(entry.Verified.HasValue ? $"Marked the {entry.Site} password as working." : "Mark cleared.");
    }

    /// <summary>Opens the site in the default browser and copies the password, to try it out.</summary>
    void Go_Click(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is not { } entry) return;
        string url = entry.Url.Trim();
        if (url.Length > 0 && !url.Contains("://")) url = "https://" + url;
        // Only real web addresses are handed to Windows - never files or programs.
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            Status("This account has no web address. Add one with EDIT.");
            return;
        }
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            if (CopySecret(entry.Password))
                Status($"Opened {uri.Host} in your browser, password copied. If it logs in, click [ ?] to mark it as working.");
        }
        catch (Exception ex) { Status("Could not open the browser: " + ex.Message); }
    }

    void CopyUser_Click(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is not { } entry) return;
        try { Clipboard.SetDataObject(entry.Username, false); Status("Username copied."); } // not kept after DPM exits
        catch { Status("Clipboard is busy, try again."); }
    }

    void CopyPass_Click(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is { } entry && CopySecret(entry.Password))
            Status($"Password for {entry.Site} copied. Clipboard clears in 20 seconds.");
    }

    void QuickGen_Click(object sender, RoutedEventArgs e)
    {
        string p = PasswordGen.Generate(_settings.GenLength, _settings.GenLower, _settings.GenUpper,
            _settings.GenDigits, _settings.GenSymbols);
        if (CopySecret(p))
            Status($"New {p.Length}-character password copied. Clipboard clears in 20 seconds.");
    }

    // ---------- clipboard ----------

    bool CopySecret(string text)
    {
        try
        {
            var data = new DataObject();
            data.SetText(text);
            // Keep it out of Win+V clipboard history and cloud clipboard sync.
            data.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(new byte[4]));
            data.SetData("CanIncludeInClipboardHistory", new MemoryStream(new byte[4]));
            data.SetData("CanUploadToCloudClipboard", new MemoryStream(new byte[4]));
            Clipboard.SetDataObject(data, true);
            _clipText = text;
            _clipClearAt = DateTime.UtcNow + ClipboardLife;
            return true;
        }
        catch { Status("Clipboard is busy, try again."); return false; }
    }

    void ClearClipboardIfOurs()
    {
        if (_clipText == null) return;
        try { if (Clipboard.ContainsText() && Clipboard.GetText() == _clipText) Clipboard.Clear(); }
        catch { }
        _clipText = null;
    }

    // ---------- import / export ----------

    static string AccountKey(Entry x) => Grouping.AccountKey(x);

    void Import_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Import passwords",
            Filter = "Spreadsheets and exports (*.xlsx;*.csv;*.tsv;*.txt;*.json)|*.xlsx;*.xlsm;*.csv;*.tsv;*.txt;*.json|All files|*.*",
        };
        if (dlg.ShowDialog(this) != true || !Unlocked) return;
        ImportResult found;
        try { found = Importer.FromFile(dlg.FileName); }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Could not read that file:\n" + ex.Message, "DPM", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        foreach (Entry x in found.Entries)
        {
            x.Id = Guid.NewGuid().ToString("N");
            x.Site ??= ""; x.Url ??= ""; x.Username ??= ""; x.Password ??= ""; x.Notes ??= "";
            x.History ??= new();
        }
        // Group vault and file together so "same website" means the same thing on both sides.
        Grouping.Assign(Live.Concat(found.Entries));
        var vault = Live.ToLookup(AccountKey);
        var inFile = new Dictionary<string, HashSet<string>>();
        var rows = new List<ImportRow>();
        int dupes = 0;
        foreach (Entry x in found.Entries)
        {
            string key = AccountKey(x);
            bool seenBefore = inFile.TryGetValue(key, out var passwords);
            passwords ??= inFile[key] = new HashSet<string>();
            // Exact duplicate: same account and same password, in the vault or earlier in this file.
            if (vault[key].Any(v => v.Password == x.Password) || !passwords.Add(x.Password)) { dupes++; continue; }
            Entry? existing = vault[key].FirstOrDefault();
            rows.Add(new ImportRow
            {
                Entry = x,
                Existing = existing,
                Status = existing != null ? "CONFLICT" : seenBefore ? "TWICE IN FILE"
                       : found.Guessed.Contains(x) ? "GUESSED" : "NEW",
            });
        }

        // Nothing is added until the preview is confirmed.
        string? report = found.Grid != null ? Importer.LayoutReport(found.Grid) : null;
        var preview = new ImportDialog(this, Path.GetFileName(dlg.FileName), rows, dupes, found.Skipped, report);
        if (preview.ShowDialog() != true || !Unlocked) return;

        int added = 0, updated = 0;
        DateTime stamp = DateTime.UtcNow; // marks everything this import adds, so it can be undone as one
        foreach (ImportRow row in rows)
        {
            row.Entry.Revealed = false;
            if (row.Action == ImportAction.Add)
            {
                row.Entry.Imported = stamp;
                row.Entry.ImportSource = Path.GetFileName(dlg.FileName);
                _all.Add(row.Entry);
                added++;
            }
            else if (row.Action == ImportAction.Update && row.Existing is { } old)
            {
                old.ChangePassword(row.Entry.Password); // the old password moves into its history
                if (old.Url.Length == 0) old.Url = row.Entry.Url;
                if (old.Notes.Length == 0) old.Notes = row.Entry.Notes;
                updated++;
            }
        }
        if (added + updated == 0) return;
        bool saved = SaveVault();
        RefreshView();
        if (!saved) return;
        Status($"Imported {added} new account(s), updated {updated} password(s).");

        if (MessageBox.Show(this,
                $"Imported {added} new account(s), updated {updated}.\n\n{dlg.FileName} still holds these passwords as plain text.\nDelete that file now?",
                "DPM", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
        {
            try { File.Delete(dlg.FileName); Status(StatusText.Text + " Import file deleted."); }
            catch (Exception ex) { Status("Could not delete the import file: " + ex.Message); }
        }
    }

    void ExportTxt_Click(object sender, RoutedEventArgs e) => QuickExport("txt", "Text document|*.txt");
    void ExportCsv_Click(object sender, RoutedEventArgs e) => QuickExport("csv", "Browser CSV|*.csv");
    void ExportJson_Click(object sender, RoutedEventArgs e) => QuickExport("json", "JSON|*.json");

    void QuickExport(string kind, string filter)
    {
        if (!Unlocked) return;
        if (!Live.Any()) { Status("Nothing to export."); return; }
        var dlg = new SaveFileDialog
        {
            Title = "Export passwords (the file will be readable plain text)",
            FileName = $"dpm-passwords-{DateTime.Now:yyyy-MM-dd}",
            DefaultExt = "." + kind, AddExtension = true, Filter = filter,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
        };
        if (dlg.ShowDialog(this) != true || !Unlocked) return;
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
                    File.WriteAllText(dlg.FileName, Csv.FancyText(ordered, DateTime.Now), new System.Text.UTF8Encoding(true));
                    break;
                case "csv":
                    File.WriteAllText(dlg.FileName, Csv.Export(ordered));
                    int noUrl = ordered.Count(x => x.Url.Length == 0);
                    if (noUrl > 0) note = $" {noUrl} have no URL, and browsers skip those.";
                    break;
                default:
                    File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(ordered, new JsonSerializerOptions { WriteIndented = true }));
                    break;
            }
            Status($"Exported {ordered.Count} account(s) as plain text to {dlg.FileName}.{note}");
        }
        catch (Exception ex) { Status("Export failed: " + ex.Message); }
    }

    // ---------- health check / trash ----------

    void Check_Click(object sender, RoutedEventArgs e)
    {
        if (!Unlocked) return;
        var live = Live.ToList();
        Grouping.Assign(live);
        HealthReport report = Health.Check(live, DateTime.UtcNow);
        var dlg = new HealthDialog(this, report, Live);
        dlg.ShowDialog();
        if (!Unlocked) return;
        if (dlg.RemoveDuplicates)
        {
            foreach (Entry x in report.ExtraDuplicates) x.Deleted = DateTime.UtcNow;
            if (SaveVault()) Status($"Moved {report.ExtraDuplicates.Count} duplicate(s) to the trash. MENU > Trash brings them back.");
            RefreshView();
        }
        else if (dlg.Find is { } target)
        {
            SearchBox.Text = target.Site;
            RefreshView();
            List.SelectedItem = target;
            List.ScrollIntoView(target);
        }
    }

    void Tidy_Click(object sender, RoutedEventArgs e)
    {
        if (!Unlocked) return;
        var dlg = new TidyDialog(this, TidyRow.Find(Live));
        dlg.ShowDialog();
        if (!Unlocked || dlg.Chosen is not { Count: > 0 } rows) return;
        BackupVault(false); // today's backup, if there is none yet, before names change
        int changed = 0;
        foreach (TidyRow row in rows)
            foreach (Entry x in row.Entries.Where(x => x.Site != row.Target.Trim())) { x.Site = row.Target.Trim(); changed++; }
        if (SaveVault()) Status($"Renamed {changed} account(s) across {rows.Count} site(s).");
        RefreshView();
    }

    void UndoImport_Click(object sender, RoutedEventArgs e)
    {
        if (!Unlocked) return;
        var dlg = new BatchDialog(this, ImportBatch.Find(Live));
        dlg.ShowDialog();
        if (!Unlocked || dlg.Chosen is not { } batch) return;
        foreach (Entry x in batch.Entries) x.Deleted = DateTime.UtcNow;
        if (SaveVault()) Status($"Moved {batch.Entries.Count} imported account(s) to the trash. MENU > Trash brings them back.");
        RefreshView();
    }

    void Trash_Click(object sender, RoutedEventArgs e)
    {
        if (!Unlocked) return;
        var dlg = new TrashDialog(this, _all.Where(x => x.Deleted != null));
        dlg.ShowDialog();
        if (!Unlocked || (dlg.Purged.Count == 0 && dlg.Restored == 0)) return;
        foreach (Entry x in dlg.Purged) _all.Remove(x);
        if (SaveVault()) Status($"Trash: restored {dlg.Restored}, deleted {dlg.Purged.Count} forever.");
        RefreshView();
    }

    // ---------- backups ----------

    /// <summary>
    /// Keeps one copy of the (encrypted) vault file per day, 30 days back, in the data\backups folder and in the
    /// optional extra folder. The copies need the same key as the vault, so they are safe to store anywhere.
    /// </summary>
    void BackupVault(bool overwrite)
    {
        if (!File.Exists(VaultPath)) return;
        string name = $"vault-{DateTime.Now:yyyy-MM-dd}.dpm";
        foreach (string dir in new[] { BackupDir, _settings.ExtraBackupDir }.Where(d => !string.IsNullOrWhiteSpace(d)))
        {
            try
            {
                Directory.CreateDirectory(dir);
                string target = Path.Combine(dir, name);
                if (overwrite || !File.Exists(target)) File.Copy(VaultPath, target, true);
                foreach (string old in Directory.GetFiles(dir, "vault-????-??-??.dpm").OrderByDescending(f => f).Skip(30))
                    File.Delete(old);
            }
            catch { /* a missing drive must never stop the app from locking or closing */ }
        }
        _dirty = false;
    }

    void RestoreBackup_Click(object sender, RoutedEventArgs e)
    {
        if (_secret == null) return;
        Directory.CreateDirectory(BackupDir);
        var dlg = new OpenFileDialog { Title = "Restore a backup", InitialDirectory = BackupDir, Filter = "DPM vault backups (*.dpm)|*.dpm" };
        if (dlg.ShowDialog(this) != true || _secret == null) return;
        List<Entry> loaded;
        try
        {
            if (Vault.ReadVaultId(dlg.FileName) != _vaultId) throw new InvalidDataException("That backup belongs to a different vault.");
            loaded = Vault.Load(dlg.FileName, _secret);
        }
        catch (CryptographicException) { Status("That backup cannot be opened with this vault's key."); return; }
        catch (Exception ex) { Status("Could not read the backup: " + ex.Message); return; }

        if (MessageBox.Show(this,
                $"Replace the current {Live.Count()} account(s) with the {loaded.Count(x => x.Deleted == null)} account(s) from\n" +
                $"{Path.GetFileName(dlg.FileName)}?\n\nThe current vault is kept as a backup first, so this can be reversed.",
                "DPM", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (!Unlocked) return; // locked while the question was open: the decrypted backup must not be loaded now
        try
        {
            // Keep only the five newest "before restore" copies.
            foreach (string old in Directory.GetFiles(BackupDir, "vault-before-restore-*.dpm").OrderByDescending(f => f).Skip(4)) File.Delete(old);
            File.Copy(VaultPath, Path.Combine(BackupDir, $"vault-before-restore-{DateTime.Now:yyyy-MM-dd-HHmmss}.dpm"), true);
        }
        catch (Exception ex) { Status("Restore cancelled, could not keep the current vault: " + ex.Message); return; }
        _all.Clear();
        _all.AddRange(loaded);
        if (SaveVault()) Status($"Restored {Path.GetFileName(dlg.FileName)}.");
        RefreshView();
    }

    void OpenBackups_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(BackupDir);
            // Full path: a file named explorer.exe placed next to DPM must never be what runs here.
            var psi = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { UseShellExecute = false };
            psi.ArgumentList.Add(BackupDir);
            System.Diagnostics.Process.Start(psi);
        }
        catch (Exception ex) { Status("Could not open the folder: " + ex.Message); }
    }

    void ExtraBackup_Click(object sender, RoutedEventArgs e)
    {
        if (_settings.ExtraBackupDir.Length > 0)
        {
            var answer = MessageBox.Show(this,
                $"Backups are also copied to:\n{_settings.ExtraBackupDir}\n\nYes = choose a different folder\nNo = stop copying there",
                "DPM", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Cancel) return;
            if (answer == MessageBoxResult.No)
            {
                _settings.ExtraBackupDir = "";
                SaveSettings();
                Status("Extra backup folder turned off.");
                return;
            }
        }
        var dlg = new OpenFolderDialog { Title = "Choose a second folder for encrypted backups (ideally on another drive)" };
        if (dlg.ShowDialog(this) != true) return;
        _settings.ExtraBackupDir = dlg.FolderName;
        SaveSettings();
        BackupVault(overwrite: true);
        Status("Encrypted backups are now also copied to " + dlg.FolderName);
    }

    // ---------- lock with Windows ----------

    void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionLogoff or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect)
            Dispatcher.BeginInvoke(() => { if (Unlocked) Lock("Locked because Windows was locked."); });
    }

    void OnPowerMode(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend)
            Dispatcher.Invoke(() => { if (Unlocked) Lock("Locked because the PC went to sleep."); });
    }

    // ---------- website groups ----------

    readonly HashSet<string> _toggledGroups = new(StringComparer.OrdinalIgnoreCase);

    bool GroupExpanded(string name) =>
        SearchBox.Text.Trim().Length > 0 || (_settings.FoldGroups ? _toggledGroups.Contains(name) : !_toggledGroups.Contains(name));

    static string GroupName(object sender) =>
        ((sender as FrameworkElement)?.DataContext as CollectionViewGroup)?.Name as string ?? "";

    void Group_Loaded(object sender, RoutedEventArgs e) =>
        ((System.Windows.Controls.Primitives.ToggleButton)sender).IsChecked = GroupExpanded(GroupName(sender));

    void Group_Click(object sender, RoutedEventArgs e)
    {
        bool expanded = ((System.Windows.Controls.Primitives.ToggleButton)sender).IsChecked == true;
        string name = GroupName(sender);
        if (expanded == !_settings.FoldGroups) _toggledGroups.Remove(name); else _toggledGroups.Add(name);
    }

    void Fold_Click(object sender, RoutedEventArgs e)
    {
        _settings.FoldGroups = !_settings.FoldGroups;
        _toggledGroups.Clear();
        SaveSettings();
        RefreshView();
    }

    // ---------- key menu ----------

    void ShowRecovery_Click(object sender, RoutedEventArgs e) => ShowRecoveryKey(firstTime: false);

    void Sync_Click(object sender, RoutedEventArgs e)
    {
        if (_secret == null) return;
        // The window gets its own copy of the key: an auto-lock wipes ours while it may still be open.
        byte[] secret = (byte[])_secret.Clone();
        List<Entry> remote;
        try
        {
            var dlg = new SyncDialog(this, secret, _vaultId, () => _all.ToList());
            dlg.ShowDialog();
            if (!Unlocked || dlg.Remote is not { } got) return;
            remote = got;
        }
        finally { CryptographicOperations.ZeroMemory(secret); }
        BackupVault(overwrite: true); // the state just before the merge, in case it has to be undone
        MergeResult r = Sync.Merge(_all, remote);
        if (SaveVault()) Status($"Sync done: {r.Added} new, {r.Updated} updated, {r.Unchanged} already the same. Today's backup holds the vault as it was before.");
        RefreshView();
    }

    void EmergencySheet_Click(object sender, RoutedEventArgs e)
    {
        if (_secret == null) return;
        if (MessageBox.Show(this,
                "This prints one page with your RECOVERY KEY and the steps to get back into the vault.\n\n" +
                "Whoever holds that page and a copy of the vault can read every password. Print it on a real printer " +
                "and keep it somewhere safe. Do not choose \"Print to PDF\": that would save the key as a file.\n\nPrint it now?",
                "DPM // EMERGENCY SHEET", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (_secret == null) return;
        try
        {
            bool printed = EmergencySheet.Print(RecoveryKey.Format(_secret), _vaultId, _settings.KeyPath, Live.Count());
            Status(printed ? "Emergency sheet sent to the printer." : "Printing cancelled.");
        }
        catch (Exception ex) { Status("Could not print: " + ex.Message); }
    }

    void Capture_Click(object sender, RoutedEventArgs e)
    {
        _settings.HideFromCapture = CaptureItem.IsChecked;
        ScreenGuard.Set(_settings.HideFromCapture);
        SaveSettings();
        Status(_settings.HideFromCapture
            ? "DPM is hidden from screenshots, recordings and screen sharing."
            : "DPM is now VISIBLE to screenshots, recordings and screen sharing. Switch this back on when you are done.");
    }

    void ShowRecoveryKey(bool firstTime)
    {
        if (_secret == null) return;
        string intro = firstTime
            ? "Vault created. This is your RECOVERY KEY.\n\n"
            : "This is your RECOVERY KEY.\n\n";
        TextDialog.Show(this, "DPM // RECOVERY KEY", intro +
            "It opens the vault WITHOUT the USB drive or Windows Hello, so it is the only way back in if the drive dies " +
            "or Windows is reset. Write it on paper and keep it somewhere safe. Never save it on this PC.\n\n" +
            "If you would rather have no way in besides the drive + Windows Hello, just do not write it down " +
            "(you can see it again under MENU while the vault is unlocked).",
            RecoveryKey.Format(_secret), true);
    }

    async void NewKeyFile_Click(object sender, RoutedEventArgs e)
    {
        if (_secret == null || _busy) return;
        string? path = TextDialog.Show(this, "DPM // NEW KEY FILE",
            "Where should the new key file be written? A key file already at that place is replaced, but only after the new one " +
            "has been written and checked. Windows will ask you to sign in 3 times.",
            _settings.KeyPath, false);
        if (string.IsNullOrWhiteSpace(path)) return;
        path = path.Trim();
        _busy = true;
        try
        {
            // Copy the secret: the vault may auto-lock (and wipe it) while Hello prompts are open.
            byte[] secret = (byte[])_secret.Clone();
            string? err = await WriteKeyFile(secret, _vaultId, path, Status);
            CryptographicOperations.ZeroMemory(secret);
            if (err != null) { Status(err); return; }
            _settings.KeyPath = path;
            SaveSettings();
            _viaRecovery = false;
            Status("New key file written to " + path);
        }
        catch (Exception ex) { Status("Could not write the key file: " + ex.Message); }
        finally { _busy = false; }
    }
}
