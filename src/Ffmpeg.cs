using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;

namespace Dpm;

/// <summary>
/// Runs ffmpeg.exe as a child process for video / GIF backgrounds and their thumbnails.
///
/// A password manager must not run whatever program happens to be called ffmpeg.exe, so:
/// - only a file named ffmpeg.exe on a fixed local disk is considered (never a network path);
/// - it is used only after the user has confirmed its full path, and its SHA-256 is remembered; DPM
///   checks the hash and then keeps the file open so that it cannot be replaced while DPM runs;
/// - it is never started while the vault is locked (Allowed is false then);
/// - arguments are passed as a list (no command line string, no shell), ffmpeg may only open local
///   files, and every process is put into a job object so Windows kills it if DPM ends in any way.
/// </summary>
public static class Ffmpeg
{
    /// <summary>Where the usual Windows builds are unpacked; searched after PATH.</summary>
    const string KnownDir = @"C:\ffmpeg";

    public const string MissingText =
        "Video and animated GIF backgrounds need FFmpeg: no confirmed ffmpeg.exe is available (DPM looks on PATH and in " +
        "C:\\ffmpeg, or use LOCATE FFMPEG in MENU > Browse backgrounds). Still pictures work without it.";

    static readonly object Gate = new();
    static string? _exe;
    static FileStream? _hold;                         // keeps the confirmed ffmpeg.exe open: no one can swap it meanwhile
    static (string Path, string Hash, FileStream Hold)? _pending;

    /// <summary>False while the vault is locked: nothing is started then, whoever asks.</summary>
    public static volatile bool Allowed;

    /// <summary>The confirmed and hash-checked ffmpeg.exe, or null.</summary>
    public static string? Exe { get { lock (Gate) return _exe; } }

    /// <summary>Only a file literally called ffmpeg.exe on a fixed disk of this PC can be used.</summary>
    static bool IsAcceptable(string path)
    {
        try
        {
            return BgMedia.IsLocalSyntax(path)
                && Path.GetFileName(path).Equals("ffmpeg.exe", StringComparison.OrdinalIgnoreCase)
                && new DriveInfo(path[..3]).DriveType == DriveType.Fixed
                && File.Exists(path);
        }
        catch { return false; }
    }

    /// <summary>
    /// Looks for an ffmpeg.exe that could be used: PATH, then C:\ffmpeg. The folder DPM runs in and the
    /// current folder are deliberately not searched. Finding one does not make DPM use it.
    /// </summary>
    public static string? FindCandidate()
    {
        var places = new List<string>();
        foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string d = dir.Trim().Trim('"');
            if (d.Length > 0 && d.IndexOfAny(Path.GetInvalidPathChars()) < 0) places.Add(Path.Combine(d, "ffmpeg.exe"));
        }
        places.Add(Path.Combine(KnownDir, "bin", "ffmpeg.exe"));
        try
        {
            if (Directory.Exists(KnownDir))
                foreach (string b in Directory.GetDirectories(KnownDir).OrderByDescending(b => b, StringComparer.OrdinalIgnoreCase))
                    places.Add(Path.Combine(b, "bin", "ffmpeg.exe")); // newest version name first
        }
        catch { }
        return places.FirstOrDefault(IsAcceptable);
    }

    /// <summary>
    /// Opens the file (so it cannot be changed from now on) and returns its SHA-256, or null when it is not
    /// an acceptable ffmpeg.exe. Follow with Accept() to start using it or Reject() to let go of it.
    /// </summary>
    public static string? Inspect(string path)
    {
        Reject();
        if (!IsAcceptable(path)) return null;
        try
        {
            // FileShare.Read: others may read and run it, but not write, rename or delete it while we hold it.
            var hold = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            string hash = Convert.ToHexString(SHA256.HashData(hold));
            lock (Gate) _pending = (path, hash, hold);
            return hash;
        }
        catch { return null; }
    }

    public static void Accept()
    {
        lock (Gate)
        {
            if (_pending is not { } p) return;
            _hold?.Dispose();
            _hold = p.Hold;
            _exe = p.Path;
            _pending = null;
        }
    }

    public static void Reject()
    {
        lock (Gate)
        {
            _pending?.Hold.Dispose();
            _pending = null;
        }
    }

    // ---------- job object: no ffmpeg outlives DPM, even after a crash ----------

    [StructLayout(LayoutKind.Sequential)]
    struct BasicLimits
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ExtendedLimits
    {
        public BasicLimits Basic;
        public ulong Io1, Io2, Io3, Io4, Io5, Io6;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll")]
    static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref ExtendedLimits info, int size);

    [DllImport("kernel32.dll")]
    static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr handle);

    // DPM holds the only handle to this job. When DPM exits or is killed the handle closes, and
    // "kill on job close" makes Windows end every ffmpeg that was put into it.
    // Zero when the job could not be set up; then nothing is started at all.
    static readonly IntPtr Job = MakeJob();

    static IntPtr MakeJob()
    {
        try
        {
            IntPtr job = CreateJobObject(IntPtr.Zero, null);
            if (job == IntPtr.Zero) return IntPtr.Zero;
            var info = new ExtendedLimits();
            info.Basic.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            if (SetInformationJobObject(job, 9 /* JobObjectExtendedLimitInformation */, ref info, Marshal.SizeOf<ExtendedLimits>()))
                return job;
            CloseHandle(job);
        }
        catch { }
        return IntPtr.Zero;
    }

    // ---------- running it ----------

    /// <summary>Options that go in front of every input: no keyboard, and local files only (no network protocols).</summary>
    static void AddInput(List<string> args, string file, string loglevel, params string[] before)
    {
        args.AddRange(new[] { "-hide_banner", "-loglevel", loglevel, "-nostdin", "-protocol_whitelist", "file,pipe" });
        args.AddRange(before);
        // Naming the container stops ffmpeg from treating a renamed playlist as a list of other things to open.
        if (BgMedia.Demuxer(file) is { } format) { args.Add("-f"); args.Add(format); }
        args.Add("-i");
        args.Add("file:" + file); // "file:" so nothing in a name can be read as another protocol
    }

    /// <summary>Scales down (never up) so the picture still covers a box of the given size, keeping its shape.</summary>
    static string CoverScale(int boxW, int boxH) =>
        $"scale=w='max(2,min(8192,trunc(iw*min(1,max({boxW}/iw,{boxH}/ih))/2)*2))':h=-2:flags=bilinear";

    /// <summary>
    /// Starts the confirmed ffmpeg with redirected output and no window. Null when the vault is locked, no
    /// ffmpeg is confirmed, the file is not a local one, or the process cannot be tied to DPM's lifetime.
    /// </summary>
    static Process? Start(string file, List<string> args)
    {
        if (!Allowed || Job == IntPtr.Zero || Exe is not { } exe || !BgMedia.IsLocalPath(file)) return null;
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string a in args) psi.ArgumentList.Add(a);
        Process? p;
        try { p = Process.Start(psi); }
        catch { return null; }
        if (p == null) return null;
        try
        {
            if (!AssignProcessToJobObject(Job, p.Handle)) throw new InvalidOperationException();
            p.PriorityClass = ProcessPriorityClass.BelowNormal; // a background picture must never slow the PC down
        }
        catch
        {
            // Not in the job = it could outlive DPM. Do not let it run.
            Kill(p);
            p.Dispose();
            return null;
        }
        return p;
    }

    public static void Kill(Process? p)
    {
        try { if (p != null && !p.HasExited) p.Kill(); }
        catch { /* already gone */ }
    }

    /// <summary>Starts the endless, silent playback of a video or GIF as a stream of BMP pictures on stdout.</summary>
    public static Process? StartPlayback(string file, string rate, int boxW, int boxH)
    {
        var args = new List<string>();
        AddInput(args, file, "error", "-stream_loop", "-1");
        args.AddRange(new[]
        {
            "-map", "0:v:0", "-an", "-sn", "-dn",
            "-vf", $"fps={rate},{CoverScale(boxW, boxH)}",
            // Each frame is raw BGRA behind a small BMP header, so the reader learns the frame size from the stream itself.
            "-c:v", "bmp", "-pix_fmt", "bgra", "-f", "image2pipe", "pipe:1",
        });
        return Start(file, args);
    }

    /// <summary>The first frame of a video or GIF, scaled to cover the box. Null when ffmpeg is not available or fails.</summary>
    public static BitmapSource? GrabFrame(string file, int boxW, int boxH, CancellationToken cancel = default)
    {
        var args = new List<string>();
        AddInput(args, file, "error");
        args.AddRange(new[]
        {
            "-map", "0:v:0", "-an", "-sn", "-dn", "-frames:v", "1",
            "-vf", CoverScale(boxW, boxH),
            "-c:v", "bmp", "-pix_fmt", "bgra", "-f", "image2pipe", "pipe:1",
        });
        byte[]? data = Run(file, args, 15000, cancel, null);
        if (data == null || data.Length < 54) return null;
        try
        {
            var frame = new BmpBitmapDecoder(new MemoryStream(data), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
            return BgMedia.Detach(frame);
        }
        catch { return null; }
    }

    /// <summary>
    /// The frame rate to play at, as text for ffmpeg and as a number: the file's own rate, at most 30.
    /// It is read from what ffmpeg itself reports about the file (no second program is involved); 30 if that fails.
    /// </summary>
    public static (string Arg, double Fps) PlaybackRate(string file, CancellationToken cancel)
    {
        const double Cap = 30;
        var args = new List<string>();
        AddInput(args, file, "info"); // no output file: ffmpeg lists the streams and stops
        var said = new StringBuilder();
        Run(file, args, 8000, cancel, said);
        foreach (string line in said.ToString().Split('\n'))
        {
            if (!line.Contains("Video:")) continue;
            Match m = Regex.Match(line, @"(\d+(?:\.\d+)?) fps");
            if (!m.Success) m = Regex.Match(line, @"(\d+(?:\.\d+)?) tbr");
            if (m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double fps) && fps >= 0.1)
            {
                fps = Math.Min(fps, Cap);
                return (fps.ToString("0.###", CultureInfo.InvariantCulture), fps);
            }
            break;
        }
        return ("30", Cap);
    }

    /// <summary>
    /// Runs to the end and returns what was written to stdout (at most 64 MB). The process is killed on
    /// timeout, on cancel and when it writes more than that.
    /// </summary>
    static byte[]? Run(string file, List<string> args, int timeoutMs, CancellationToken cancel, StringBuilder? stderr)
    {
        const int MaxOutput = 64 * 1024 * 1024;
        if (cancel.IsCancellationRequested) return null;
        Process? p = Start(file, args);
        if (p == null) return null;
        using var timer = new Timer(_ => Kill(p), null, timeoutMs, Timeout.Infinite);
        using var onCancel = cancel.Register(() => Kill(p));
        try
        {
            // Always drain stderr so a chatty ffmpeg can never block on it.
            p.ErrorDataReceived += (_, e) =>
            {
                if (stderr != null && e.Data != null && stderr.Length < 65536) lock (stderr) stderr.Append(e.Data).Append('\n');
            };
            p.BeginErrorReadLine();
            var ms = new MemoryStream();
            var buffer = new byte[81920];
            Stream s = p.StandardOutput.BaseStream;
            for (int n; (n = s.Read(buffer, 0, buffer.Length)) > 0;)
            {
                if (ms.Length + n > MaxOutput) return null;
                ms.Write(buffer, 0, n);
            }
            if (p.WaitForExit(3000)) p.WaitForExit(); // the second call waits for the last stderr lines
            return cancel.IsCancellationRequested ? null : ms.ToArray();
        }
        catch { return null; }
        finally
        {
            Kill(p);
            try { p.WaitForExit(2000); } catch { }
            p.Dispose();
        }
    }
}
