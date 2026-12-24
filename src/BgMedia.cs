using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Dpm;

public enum BgKind { Still, Gif, Video }

/// <summary>One file that can be a background.</summary>
public sealed record BgFile(string Path, long Size, long Modified, BgKind Kind)
{
    public string Name => System.IO.Path.GetFileName(Path);
}

/// <summary>A decoded still, and where a face is in it (0..1 of width and height) if one was looked for and found.</summary>
public sealed record BgLoaded(BitmapSource Image, bool Looked, (double X, double Y)? Face);

/// <summary>What counts as a background file, and decoding of still pictures away from the UI thread.</summary>
public static class BgMedia
{
    static readonly string[] Stills = { ".png", ".jpg", ".jpeg", ".jfif", ".bmp", ".tif", ".tiff", ".webp" };
    static readonly string[] Videos = { ".mp4", ".m4v", ".mov", ".webm", ".mkv" };

    /// <summary>Largest picture that is decoded at all (width x height), so a crafted file cannot eat the memory.</summary>
    const long MaxPixels = 100_000_000;
    public const long MaxStillBytes = 128L * 1024 * 1024;
    public const long MaxThumbBytes = 48L * 1024 * 1024;

    public const string DialogFilter =
        "Pictures and videos|*.png;*.jpg;*.jpeg;*.jfif;*.bmp;*.tif;*.tiff;*.webp;*.gif;*.mp4;*.m4v;*.mov;*.webm;*.mkv|All files|*.*";

    /// <summary>Null when the file type is not one DPM shows.</summary>
    public static BgKind? KindOf(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".gif") return BgKind.Gif;
        if (Stills.Contains(ext)) return BgKind.Still;
        if (Videos.Contains(ext)) return BgKind.Video;
        return null;
    }

    /// <summary>The ffmpeg container format that belongs to the file name.</summary>
    public static string? Demuxer(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".mp4" or ".m4v" or ".mov" => "mov",
        ".webm" or ".mkv" => "matroska",
        ".gif" => "gif",
        _ => null,
    };

    /// <summary>
    /// True for a plain "X:\..." path. Everything else - \\server\share, \\?\, \\.\, relative paths - is refused,
    /// so no background setting can ever make DPM reach out to another computer.
    /// </summary>
    public static bool IsLocalSyntax(string? path)
    {
        if (path == null || path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || (path[2] != '\\' && path[2] != '/'))
            return false;
        if (path.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || path.IndexOf(':', 2) >= 0) return false;
        try { return Path.IsPathFullyQualified(path); }
        catch { return false; }
    }

    /// <summary>
    /// True when the path is on a disk inside or plugged into this PC right now. A drive letter that is mapped
    /// to a network share is refused (asking Windows for the drive type does not touch the network).
    /// </summary>
    public static bool IsLocalPath(string? path)
    {
        if (!IsLocalSyntax(path)) return false;
        try { return new DriveInfo(path![..3]).DriveType is DriveType.Fixed or DriveType.Removable; }
        catch { return false; }
    }

    /// <summary>
    /// Reads and decodes a still picture, scaled down while decoding so it just covers the box. Meant for a
    /// background thread; the result is frozen and can be shown by the UI thread. Null when it is not a picture.
    /// </summary>
    public static BitmapSource? LoadStill(string path, int boxW, int boxH, long maxBytes = MaxStillBytes)
    {
        try
        {
            if (!IsLocalPath(path) || new FileInfo(path).Length > maxBytes) return null;
            // One sequential read; decoding then never waits for a slow drive.
            return Decode(File.ReadAllBytes(path), boxW, boxH);
        }
        catch { return null; }
    }

    /// <summary>LoadStill, plus (when asked) a look for a face in the decoded picture, all on the calling background thread.</summary>
    public static BgLoaded? Load(string path, int boxW, int boxH, bool lookForFace)
    {
        if (LoadStill(path, boxW, boxH) is not { } image) return null;
        if (!lookForFace) return new BgLoaded(image, false, null);
        (double X, double Y)? face = null;
        try { face = FaceFrame.Find(image).GetAwaiter().GetResult(); } catch { }
        return new BgLoaded(image, true, face);
    }

    /// <summary>Decodes picture bytes at a reduced size that still covers the box (never enlarged).</summary>
    public static BitmapSource? Decode(byte[] data, int boxW, int boxH)
    {
        try
        {
            // First only the header: the size, and which way up the camera held it.
            int w, h, turn = 0;
            using (var peek = new MemoryStream(data))
            {
                BitmapFrame f = BitmapDecoder.Create(peek, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile,
                    BitmapCacheOption.None).Frames[0];
                w = f.PixelWidth;
                h = f.PixelHeight;
                try
                {
                    if (f.Metadata is BitmapMetadata m && m.GetQuery("/app1/ifd/{ushort=274}") is ushort o)
                        turn = o switch { 3 => 180, 6 => 90, 8 => 270, _ => 0 };
                }
                catch { /* no orientation tag */ }
            }
            if (w < 1 || h < 1 || (long)w * h > MaxPixels) return null;
            if (turn is 90 or 270) (boxW, boxH) = (boxH, boxW);

            BitmapSource result;
            using (var ms = new MemoryStream(data))
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bmp.StreamSource = ms;
                double scale = Math.Max(boxW / (double)w, boxH / (double)h);
                if (scale < 1) bmp.DecodePixelWidth = Math.Max(1, (int)Math.Round(w * scale));
                bmp.EndInit();
                result = turn == 0 ? bmp : new TransformedBitmap(bmp, new RotateTransform(turn));
                result = Detach(result);
            }
            return result;
        }
        catch { return null; }
    }

    /// <summary>
    /// A frozen copy that holds nothing but its own pixels. A BitmapImage keeps the stream it was read from,
    /// which would keep every original file in memory for as long as its small picture is shown.
    /// </summary>
    public static BitmapSource Detach(BitmapSource source)
    {
        var copy = new WriteableBitmap(source);
        copy.Freeze();
        return copy;
    }

    /// <summary>A small picture of the file for the browser: stills and GIFs by Windows' own decoders, videos by ffmpeg.</summary>
    public static BitmapSource? Thumbnail(BgFile file, int boxW, int boxH, CancellationToken cancel)
    {
        if (file.Kind != BgKind.Video && LoadStill(file.Path, boxW, boxH, MaxThumbBytes) is { } image) return image;
        return file.Kind == BgKind.Still ? null : Ffmpeg.GrabFrame(file.Path, boxW, boxH, cancel);
    }
}

/// <summary>
/// The list of background files in the chosen folders, read on a background thread and kept in memory, so
/// picking a random one never has to walk a (possibly slow, removable) drive first.
/// </summary>
public sealed class BgLibrary
{
    /// <summary>More files than this are not listed (somebody added a whole disk as a folder).</summary>
    const int MaxFiles = 20000;

    readonly object _lock = new();
    List<string> _folders = new();
    Dictionary<string, List<BgFile>> _files = new(StringComparer.OrdinalIgnoreCase);
    HashSet<string> _present = new(StringComparer.OrdinalIgnoreCase);
    Task _scan = Task.CompletedTask;
    CancellationTokenSource _cancel = new();
    DateTime _scanned = DateTime.MinValue;

    /// <summary>Completes when the scan that is running now (if any) has finished.</summary>
    public Task Ready { get { lock (_lock) return _scan; } }

    /// <summary>True when the lists are old enough that a quiet re-read is due.</summary>
    public bool Stale { get { lock (_lock) return _scan.IsCompleted && DateTime.UtcNow - _scanned > TimeSpan.FromSeconds(60); } }

    /// <summary>True when the list was cut off at the limit.</summary>
    public bool Full { get; private set; }

    /// <summary>
    /// Reads the given folders again in the background. The old lists stay in use until the new ones are
    /// complete. A scan that is still running is told to stop: its result is no longer wanted.
    /// </summary>
    public Task Refresh(IEnumerable<string> folders)
    {
        lock (_lock)
        {
            _cancel.Cancel();
            var cancel = _cancel = new CancellationTokenSource();
            _folders = folders.ToList();
            var todo = _folders.ToList();
            return _scan = Task.Run(() =>
            {
                var found = new Dictionary<string, List<BgFile>>(StringComparer.OrdinalIgnoreCase);
                var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int left = MaxFiles;
                foreach (string folder in todo)
                {
                    found[folder] = Scan(folder, ref left, present, cancel.Token);
                    if (cancel.IsCancellationRequested) return;
                }
                lock (_lock)
                {
                    if (cancel.IsCancellationRequested) return; // a newer scan was started meanwhile
                    _files = found;
                    _present = present;
                    Full = left <= 0;
                    _scanned = DateTime.UtcNow;
                }
            });
        }
    }

    static List<BgFile> Scan(string folder, ref int left, HashSet<string> present, CancellationToken cancel)
    {
        var list = new List<BgFile>();
        try
        {
            // Only disks of this PC; a folder on a network share is never opened.
            if (!BgMedia.IsLocalPath(folder) || !Directory.Exists(folder)) return list;
            present.Add(folder);
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                // Links and junctions are not followed: they can point anywhere, also in circles or onto a network share.
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System,
            };
            // FileInfo from the directory listing already carries size and date: no extra disk access per file.
            foreach (FileInfo f in new DirectoryInfo(folder).EnumerateFiles("*", options))
            {
                if (cancel.IsCancellationRequested || left <= 0) break;
                if (BgMedia.KindOf(f.Name) is not { } kind) continue;
                list.Add(new BgFile(f.FullName, f.Length, f.LastWriteTimeUtc.Ticks, kind));
                left--;
            }
        }
        catch { /* drive pulled while reading: keep what was found */ }
        list.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path));
        return list;
    }

    /// <summary>Whether the folder was there at the last scan (asked instead of probing the disk from the UI thread).</summary>
    public bool Present(string folder) { lock (_lock) return _present.Contains(folder); }

    public bool AnyPresent { get { lock (_lock) return _present.Count > 0; } }

    /// <summary>The files of one folder (with its subfolders).</summary>
    public List<BgFile> In(string folder)
    {
        lock (_lock) return _files.TryGetValue(folder, out var list) ? list.ToList() : new List<BgFile>();
    }

    /// <summary>The files of all folders, each file once.</summary>
    public List<BgFile> All()
    {
        lock (_lock)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return _folders.SelectMany(f => _files.TryGetValue(f, out var list) ? list : Enumerable.Empty<BgFile>())
                           .Where(f => seen.Add(f.Path)).ToList();
        }
    }
}
