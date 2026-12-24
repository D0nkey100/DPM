using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Dpm;

/// <summary>
/// Plays one video or animated GIF, looped and silent, into a WriteableBitmap. An ffmpeg child process does
/// the decoding and scaling; a background thread reads its frames and hands each one to the UI thread at the
/// right moment. ffmpeg is never told to hurry or wait: it simply blocks on its full output pipe until the
/// next frame is read, so pausing costs no CPU at all.
/// </summary>
public sealed class BgPlayer : IDisposable
{
    /// <summary>ffmpeg gets this long to deliver the first frame before the attempt is given up.</summary>
    const int FirstFrameTimeoutMs = 12000;

    readonly Dispatcher _ui;
    readonly CancellationTokenSource _cts = new();
    readonly ManualResetEventSlim _run = new(true);   // unset while paused
    readonly AutoResetEvent _shown = new(false);      // the UI thread has copied the frame
    readonly object _gate = new();
    Process? _proc;
    volatile bool _stop;
    volatile bool _dropped;
    byte[] _frame = Array.Empty<byte>();
    int _w, _h;
    bool _bottomUp;
    string _lastError = "";

    public string File { get; }
    /// <summary>The size the frames were scaled to cover, in pixels.</summary>
    public int BoxW { get; }
    public int BoxH { get; }
    /// <summary>The picture the frames are drawn into. Set from the first frame on.</summary>
    public WriteableBitmap? Bitmap { get; private set; }
    /// <summary>How many frames have been drawn so far.</summary>
    public long FramesShown { get; private set; }

    /// <summary>Raised on the UI thread when the first frame is in Bitmap.</summary>
    public event Action<BgPlayer>? FirstFrame;
    /// <summary>Raised on the UI thread when nothing could be played.</summary>
    public event Action<BgPlayer, string>? Failed;
    /// <summary>
    /// Raised on the UI thread when playback stopped by itself after it had been running.
    /// The flag says whether the file is gone (its drive was unplugged).
    /// </summary>
    public event Action<BgPlayer, bool>? Ended;

    public BgPlayer(string file, int boxW, int boxH, Dispatcher ui)
    {
        File = file;
        BoxW = boxW;
        BoxH = boxH;
        _ui = ui;
    }

    public void Start() => new Thread(Run) { IsBackground = true, Name = "dpm-bg-video" }.Start();

    /// <summary>While paused no frames are read, which stops ffmpeg too.</summary>
    public bool Paused
    {
        get => _paused;
        set
        {
            _paused = value;
            try { if (value) _run.Reset(); else _run.Set(); }
            catch (ObjectDisposedException) { /* playback already over */ }
        }
    }
    volatile bool _paused;

    /// <summary>Stops playback and kills ffmpeg right away. The last frame stays in Bitmap.</summary>
    public void Dispose()
    {
        _dropped = true; // whoever disposes does not want to hear from this player again
        if (_stop) return;
        _stop = true;
        try { _cts.Cancel(); } catch (ObjectDisposedException) { }
        lock (_gate) Ffmpeg.Kill(_proc);
    }

    void Run()
    {
        long total = 0;
        bool timedOut = false;
        // A stalled ffmpeg (it started but never delivers a picture) is killed, which ends the read below.
        using var firstFrame = new Timer(_ =>
        {
            if (FramesShown > 0 || _stop || _paused) return;
            timedOut = true;
            lock (_gate) Ffmpeg.Kill(_proc);
        }, null, FirstFrameTimeoutMs, Timeout.Infinite);
        try
        {
            var (rate, fps) = Ffmpeg.PlaybackRate(File, _cts.Token);
            double interval = 1000.0 / fps;
            while (!_stop)
            {
                Process? p = Ffmpeg.StartPlayback(File, rate, BoxW, BoxH);
                if (p == null) { _lastError = "ffmpeg.exe could not be started."; break; }
                lock (_gate) _proc = p;
                if (_stop) Ffmpeg.Kill(p);   // Dispose ran before _proc was set
                long frames = 0;
                var clock = Stopwatch.StartNew();
                try
                {
                    p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) _lastError = e.Data.Trim(); };
                    p.BeginErrorReadLine();
                    Stream s = p.StandardOutput.BaseStream;
                    double due = 0;
                    while (!_stop)
                    {
                        _run.Wait(_cts.Token);
                        if (!ReadFrame(s)) break;
                        // Show each frame at its own time. After a pause or a hiccup, carry on from now instead of racing to catch up.
                        double now = clock.Elapsed.TotalMilliseconds;
                        if (now - due > 250) due = now;
                        if (due - now > 1) _cts.Token.WaitHandle.WaitOne((int)(due - now));
                        due += interval;
                        if (_stop) break;
                        _ui.BeginInvoke(DispatcherPriority.Render, Present);
                        WaitHandle.WaitAny(new[] { _shown, _cts.Token.WaitHandle });
                        frames++;
                    }
                }
                catch (OperationCanceledException) { }
                catch (IOException) { }
                finally
                {
                    lock (_gate) _proc = null;
                    Ffmpeg.Kill(p);
                    try { p.WaitForExit(3000); } catch { }
                    p.Dispose();
                }
                total += frames;
                // ffmpeg only ends by itself when the file went away (drive unplugged) or cannot be looped.
                // Start again only if it really played, so a broken file cannot cause a restart storm.
                if (_stop || timedOut || frames < 2 || clock.ElapsedMilliseconds < 1000 || !System.IO.File.Exists(File)) break;
                _cts.Token.WaitHandle.WaitOne(250);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _lastError = ex.Message; }
        // Whoever started this player always hears how it ended, unless they stopped it themselves.
        if (!_stop)
        {
            if (total == 0)
            {
                string why = timedOut ? "ffmpeg did not deliver a picture in time."
                           : _lastError.Length > 0 ? _lastError : "ffmpeg produced no picture.";
                _ui.BeginInvoke(() => { if (!_dropped) Failed?.Invoke(this, why); });
            }
            else
            {
                bool gone = true;
                try { gone = !System.IO.File.Exists(File); } catch { }
                _ui.BeginInvoke(() => { if (!_dropped) Ended?.Invoke(this, gone); });
            }
        }
        _stop = true;
        _cts.Dispose();
        _run.Dispose();
        _shown.Dispose();
    }

    /// <summary>Reads one BMP from the pipe into _frame. False at the end of the stream or on anything unexpected.</summary>
    bool ReadFrame(Stream s)
    {
        Span<byte> head = stackalloc byte[54];
        if (!ReadFully(s, head)) return false;
        if (head[0] != 'B' || head[1] != 'M') return false;
        int offset = BitConverter.ToInt32(head[10..14]);
        int w = BitConverter.ToInt32(head[18..22]);
        int h = BitConverter.ToInt32(head[22..26]);
        int bits = BitConverter.ToInt16(head[28..30]);
        bool bottomUp = h > 0;
        h = Math.Abs(h);
        if (bits != 32 || w < 1 || h < 1 || w > 8192 || h > 8192 || offset < 54 || offset > 4096) return false;
        Span<byte> skip = stackalloc byte[offset - 54];
        if (!ReadFully(s, skip)) return false;
        int size = w * h * 4;
        if (_frame.Length != size) _frame = new byte[size];
        if (!ReadFully(s, _frame)) return false;
        _w = w; _h = h; _bottomUp = bottomUp;
        return true;
    }

    static bool ReadFully(Stream s, Span<byte> buffer)
    {
        while (buffer.Length > 0)
        {
            int n = s.Read(buffer);
            if (n <= 0) return false;
            buffer = buffer[n..];
        }
        return true;
    }

    /// <summary>UI thread: copies the frame the reader is holding into the bitmap. The reader waits until this is done.</summary>
    void Present()
    {
        try
        {
            if (_stop) return;
            bool first = Bitmap == null;
            if (Bitmap == null || Bitmap.PixelWidth != _w || Bitmap.PixelHeight != _h)
                Bitmap = new WriteableBitmap(_w, _h, 96, 96, PixelFormats.Bgr32, null);
            WriteableBitmap bmp = Bitmap;
            bmp.Lock();
            try
            {
                int row = _w * 4, stride = bmp.BackBufferStride;
                IntPtr dst = bmp.BackBuffer;
                // BMP rows run bottom to top.
                for (int y = 0; y < _h; y++)
                    Marshal.Copy(_frame, (_bottomUp ? _h - 1 - y : y) * row, dst + y * stride, row);
                bmp.AddDirtyRect(new Int32Rect(0, 0, _w, _h));
            }
            finally { bmp.Unlock(); }
            FramesShown++;
            if (first) FirstFrame?.Invoke(this);
        }
        catch { /* one lost frame is not worth an error */ }
        finally
        {
            try { _shown.Set(); } catch (ObjectDisposedException) { }
        }
    }
}
