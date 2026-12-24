using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Dpm;

/// <summary>
/// The built-in background browser: the background folders on the left, small pictures of their files on the
/// right. A click tries a file out as the background of the main window; KEEP makes it stay, closing the
/// window any other way puts the previous background back.
/// </summary>
public partial class BgBrowser : Window
{
    const int CellWidth = 176 + 8;   // the cell in the XAML plus its margins
    const int ThumbW = 176, ThumbH = 112;

    readonly MainWindow _main;
    readonly ThumbLoader _loader;
    List<BgCell> _cells = new();
    BgCell? _picked;
    bool _previewed, _kept;
    int _columns;
    int _fill;

    public BgBrowser(MainWindow owner)
    {
        InitializeComponent();
        Owner = owner;
        _main = owner;
        double scale = VisualTreeHelper.GetDpi(owner).PixelsPerDip;
        _loader = new ThumbLoader(Dispatcher, (int)(ThumbW * scale), (int)(ThumbH * scale));
        ShowFfmpegState();
        ShowFolders(null);
        Closed += (_, _) =>
        {
            _loader.Dispose(); // also lets go of every thumbnail
            if (_previewed && !_kept) _main.EndPreview();
        };
        Loaded += async (_, _) =>
        {
            // The first time, this asks whether the ffmpeg that was found may be used.
            if (Ffmpeg.Exe != null || !_main.BgLib.All().Any(f => f.Kind != BgKind.Still)) return;
            await _main.EnsureFfmpeg();
            if (Ffmpeg.Exe == null) return;
            ShowFfmpegState();
            Fill();
        };
    }

    void ShowFfmpegState()
    {
        bool have = Ffmpeg.Exe != null;
        FfmpegBtn.Visibility = have ? Visibility.Collapsed : Visibility.Visible;
        Summary.Text = "> Click a file to try it as the background. KEEP THIS BACKGROUND makes it stay; CLOSE puts the old one back. " +
                       (have ? "Videos and GIFs play looped and without sound."
                             : "No FFmpeg is in use, so videos cannot be shown and GIFs do not move: " +
                               "point DPM to ffmpeg.exe with LOCATE FFMPEG.");
    }

    // ---------- folders ----------

    void ShowFolders(string? select)
    {
        var items = new List<BgFolderItem> { new(null, "ALL FOLDERS", Count(_main.BgLib.All().Count)) };
        foreach (string folder in _main.BgFolderList)
        {
            string name = Path.GetFileName(folder.TrimEnd('\\', '/'));
            // What the last scan saw; the disk is not asked from the UI thread.
            string detail = _main.BgLib.Present(folder) ? Count(_main.BgLib.In(folder).Count) : "not found (drive not plugged in?)";
            items.Add(new(folder, name.Length > 0 ? name : folder, $"{folder}  -  {detail}"));
        }
        Folders.ItemsSource = items;
        Folders.SelectedItem = items.FirstOrDefault(i => i.Path == select) ?? items[0]; // fills the right side
    }

    static string Count(int n) => n == 1 ? "1 file" : $"{n} files";

    void Folders_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        RemoveBtn.IsEnabled = (Folders.SelectedItem as BgFolderItem)?.Path != null;
        Fill();
    }

    void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_main.AddBgFolders(this)) ShowFolders(_main.BgFolderList[^1]);
    }

    void RemoveFolder_Click(object sender, RoutedEventArgs e)
    {
        if ((Folders.SelectedItem as BgFolderItem)?.Path is not { } folder) return;
        _main.RemoveBgFolder(folder);
        ShowFolders(null);
    }

    void Rescan_Click(object sender, RoutedEventArgs e)
    {
        _ = _main.BgRescan();
        Fill();
    }

    async void Ffmpeg_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "Where is ffmpeg.exe?", Filter = "ffmpeg.exe|ffmpeg.exe" };
        if (dlg.ShowDialog(this) != true) return;
        Info.Text = "Checking " + dlg.FileName + " ...";
        if (!await _main.LocateFfmpeg(dlg.FileName))
        {
            Info.Text = "That cannot be used: it must be a file named ffmpeg.exe on a disk inside this PC.";
            return;
        }
        Info.Text = "FFmpeg: " + dlg.FileName;
        ShowFfmpegState();
        foreach (BgCell c in _cells) c.Retry();
        Fill(); // video thumbnails can be made now
    }

    // ---------- thumbnails ----------

    /// <summary>Lists the files of the selected folder. Waits (without blocking the window) while the folders are being read.</summary>
    async void Fill()
    {
        int run = ++_fill;
        Task scan = _main.BgLib.Ready;
        if (!scan.IsCompleted)
        {
            Rows.ItemsSource = null;
            Empty.Text = "Reading the folders...";
            try { await scan; } catch { }
            if (run != _fill) return;
            // The counts in the folder list were made before the scan finished.
            ShowFolders((Folders.SelectedItem as BgFolderItem)?.Path);
            return;
        }
        var folder = Folders.SelectedItem as BgFolderItem;
        List<BgFile> files = folder?.Path == null ? _main.BgLib.All() : _main.BgLib.In(folder.Path);
        var old = _cells.ToDictionary(c => c.File, c => c);
        _cells = files.Select(f => old.TryGetValue(f, out BgCell? c) ? c : new BgCell(f, _loader)).ToList();
        if (_picked == null)
        {
            // Mark the background that is in use now.
            _picked = _cells.FirstOrDefault(c => c.File.Path.Equals(_main.BgSource, StringComparison.OrdinalIgnoreCase));
            if (_picked != null) _picked.Picked = true;
        }
        Empty.Text = _cells.Count > 0 ? ""
            : _main.BgFolderList.Count == 0 ? "No folders yet.\nAdd one with + FOLDER."
            : "No pictures, GIFs or videos here.";
        _columns = 0;
        BuildRows();
    }

    int Columns() => Math.Max(1, (int)((Rows.ActualWidth - 30) / CellWidth));

    void BuildRows()
    {
        int columns = Columns();
        if (columns == _columns) return;
        _columns = columns;
        var rows = new List<BgRow>();
        for (int i = 0; i < _cells.Count; i += columns)
            rows.Add(new BgRow(_cells.GetRange(i, Math.Min(columns, _cells.Count - i))));
        Rows.ItemsSource = rows;
    }

    void Rows_SizeChanged(object sender, SizeChangedEventArgs e) => BuildRows();

    async void Cell_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not BgCell cell) return;
        if (_picked != null) _picked.Picked = false;
        _picked = cell;
        cell.Picked = true;
        KeepBtn.IsEnabled = false;
        Info.Text = $"Loading {cell.File.Name} ...";
        // Set before the wait: if the window is closed while the file loads, the preview is still taken back.
        _previewed = true;
        bool? shown = await _main.PreviewBackground(cell.File.Path);
        if (_picked != cell || shown == null) return; // another file was clicked meanwhile
        ShowFfmpegState(); // the first video may just have had FFmpeg confirmed
        if (shown == true)
        {
            KeepBtn.IsEnabled = true;
            Info.Text = cell.Tip.Replace("\n", "   ");
        }
        else
        {
            Info.Text = cell.File.Kind == BgKind.Video && Ffmpeg.Exe == null
                ? "Videos need FFmpeg, and no ffmpeg.exe is in use."
                : $"{cell.File.Name} could not be shown.";
        }
    }

    void Keep_Click(object sender, RoutedEventArgs e)
    {
        if (_picked == null) return;
        _main.KeepPreview(_picked.File.Path);
        _kept = true;
        Close();
    }
}

public sealed record BgFolderItem(string? Path, string Title, string Detail);

/// <summary>One line of the thumbnail grid.</summary>
public sealed record BgRow(List<BgCell> Cells);

/// <summary>One file in the thumbnail grid. Its picture is only asked for when the cell is first shown.</summary>
public sealed class BgCell : INotifyPropertyChanged
{
    readonly ThumbLoader _loader;
    BitmapSource? _thumb;
    bool _asked, _failed, _picked;

    public BgCell(BgFile file, ThumbLoader loader)
    {
        File = file;
        _loader = loader;
    }

    public BgFile File { get; }
    public string Name => File.Name;
    public string Mark => File.Kind switch { BgKind.Video => "VIDEO", BgKind.Gif => "GIF", _ => "" };
    public string Tip => $"{File.Path}\n{(File.Size >= 1 << 20 ? $"{File.Size / 1048576.0:0.0} MB" : $"{Math.Max(1, File.Size / 1024)} KB")}";
    public string Waiting => _thumb != null ? "" : _failed ? "[ no preview ]" : "...";

    /// <summary>Read by the picture in the cell, which only exists while its row is on screen: this is what makes loading lazy.</summary>
    public BitmapSource? Thumb
    {
        get
        {
            if (_thumb == null && !_asked)
            {
                _asked = true;
                _thumb = _loader.Cached(File);
                if (_thumb == null) _loader.Request(this);
            }
            return _thumb;
        }
    }

    public bool Picked
    {
        get => _picked;
        set { _picked = value; Changed(nameof(Picked)); }
    }

    public void SetThumb(BitmapSource? thumb)
    {
        _thumb = thumb;
        _failed = thumb == null;
        Changed(nameof(Thumb));
        Changed(nameof(Waiting));
    }

    /// <summary>The request was dropped from a full queue; ask again when the cell is shown the next time.</summary>
    public void Forget() => _asked = false;

    /// <summary>Try again for a cell that got no picture (FFmpeg has become available).</summary>
    public void Retry()
    {
        if (_thumb != null || !_failed) return;
        _failed = false;
        _asked = false;
        Changed(nameof(Thumb));
        Changed(nameof(Waiting));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    void Changed(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

/// <summary>
/// Makes thumbnails on a few background threads. The most recently requested one is made first, so after
/// scrolling the rows now on screen are served before the ones that scrolled past. Finished thumbnails are
/// kept in memory (never on disk) only while the browser window is open, and only up to a fixed amount.
/// </summary>
public sealed class ThumbLoader : IDisposable
{
    const int Workers = 3, MaxQueue = 400;
    const long MaxCacheBytes = 160L * 1024 * 1024;
    readonly Dictionary<string, BitmapSource> _cache = new(StringComparer.OrdinalIgnoreCase);
    long _cacheBytes;

    readonly LinkedList<BgCell> _todo = new();
    readonly SemaphoreSlim _more = new(0);
    readonly CancellationTokenSource _cts = new();
    readonly Dispatcher _ui;
    readonly int _w, _h;

    public ThumbLoader(Dispatcher ui, int w, int h)
    {
        _ui = ui;
        _w = w;
        _h = h;
        for (int i = 0; i < Workers; i++)
            new Thread(Work) { IsBackground = true, Name = "dpm-bg-thumbs", Priority = ThreadPriority.BelowNormal }.Start();
    }

    // Size and date are part of the key, so a file that was replaced gets a new thumbnail.
    string Key(BgFile f) => $"{f.Path}|{f.Size}|{f.Modified}|{_w}x{_h}";

    public BitmapSource? Cached(BgFile file)
    {
        lock (_cache) return _cache.TryGetValue(Key(file), out BitmapSource? t) ? t : null;
    }

    public void Request(BgCell cell)
    {
        BgCell? dropped = null;
        lock (_todo)
        {
            _todo.AddFirst(cell);
            if (_todo.Count > MaxQueue)
            {
                dropped = _todo.Last!.Value;
                _todo.RemoveLast();
            }
        }
        dropped?.Forget();
        _more.Release();
    }

    void Work()
    {
        try
        {
            while (true)
            {
                _more.Wait(_cts.Token);
                BgCell? cell;
                lock (_todo)
                {
                    cell = _todo.First?.Value;
                    if (cell != null) _todo.RemoveFirst();
                }
                if (cell == null) continue;
                BitmapSource? thumb = BgMedia.Thumbnail(cell.File, _w, _h, _cts.Token);
                if (_cts.IsCancellationRequested) return;
                if (thumb != null)
                    lock (_cache)
                    {
                        // Cells that are on screen hold their own picture; dropping the cache only costs a reload later.
                        if (_cacheBytes > MaxCacheBytes) { _cache.Clear(); _cacheBytes = 0; }
                        _cache[Key(cell.File)] = thumb;
                        _cacheBytes += (long)thumb.PixelWidth * thumb.PixelHeight * 4;
                    }
                _ui.BeginInvoke(DispatcherPriority.Background, () => cell.SetThumb(thumb));
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Stops the workers (a thumbnail ffmpeg that is running is killed) and drops the thumbnails.</summary>
    public void Dispose()
    {
        _cts.Cancel();
        lock (_todo) _todo.Clear();
        lock (_cache) { _cache.Clear(); _cacheBytes = 0; }
    }
}
