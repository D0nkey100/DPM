using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Media.FaceAnalysis;
using Windows.Security.Cryptography;

namespace Dpm;

/// <summary>
/// Works out where to hold a background picture so the interesting part is visible when it does not
/// fit the window. Uses the face detector built into Windows (offline, nothing is sent anywhere).
/// That detector is made for photographs; for drawings it usually finds nothing, and then tall
/// pictures are held near their top, where heads normally are.
/// </summary>
public static class FaceFrame
{
    const int Longest = 640; // the detector does not need more, and small is fast

    /// <summary>
    /// Centre of the largest face as fractions of the picture (0..1 from the left / top), or null when
    /// there is none or the detector is unavailable. Safe to call from any thread with a frozen bitmap.
    /// Never throws.
    /// </summary>
    public static async Task<(double X, double Y)?> Find(BitmapSource picture)
    {
        try
        {
            if (!picture.IsFrozen || !FaceDetector.IsSupported || picture.PixelWidth < 32 || picture.PixelHeight < 32) return null;
            if (!FaceDetector.IsBitmapPixelFormatSupported(BitmapPixelFormat.Gray8)) return null;

            // Shrink to a grey copy whose width is a multiple of 8, so rows have no padding in either API.
            double scale = Math.Min(1.0, (double)Longest / Math.Max(picture.PixelWidth, picture.PixelHeight));
            int w = Math.Max(32, (int)(picture.PixelWidth * scale) / 8 * 8);
            int h = Math.Max(32, (int)(picture.PixelHeight * scale));
            BitmapSource small = new TransformedBitmap(picture,
                new ScaleTransform((double)w / picture.PixelWidth, (double)h / picture.PixelHeight));
            var grey = new FormatConvertedBitmap(small, PixelFormats.Gray8, null, 0);
            w = grey.PixelWidth; h = grey.PixelHeight;
            if (w % 4 != 0) return null; // would need padded rows; not worth guessing
            byte[] pixels = new byte[w * h];
            grey.CopyPixels(pixels, w, 0);

            using var bitmap = new SoftwareBitmap(BitmapPixelFormat.Gray8, w, h);
            bitmap.CopyFromBuffer(CryptographicBuffer.CreateFromByteArray(pixels));
            FaceDetector detector = await FaceDetector.CreateAsync();
            var faces = await detector.DetectFacesAsync(bitmap);
            if (faces == null || faces.Count == 0) return null;
            var box = faces.Select(f => f.FaceBox).OrderByDescending(b => (long)b.Width * b.Height).First();
            return (Math.Clamp((box.X + box.Width / 2.0) / w, 0, 1), Math.Clamp((box.Y + box.Height / 2.0) / h, 0, 1));
        }
        catch { return null; } // a picture the detector cannot take is simply "no face"
    }

    /// <summary>
    /// Turns a point of interest in the picture (fractions 0..1) into the position values used for
    /// backgrounds: 0..1 across the part of the picture that does not fit (0.5 = centred), for a picture
    /// scaled to fill the view. The point ends up as near the middle of the view as the picture allows.
    /// </summary>
    public static (double X, double Y) Align(double pointX, double pointY, double imageW, double imageH, double viewW, double viewH)
    {
        if (imageW <= 0 || imageH <= 0 || viewW <= 0 || viewH <= 0) return (0.5, 0.5);
        double scale = Math.Max(viewW / imageW, viewH / imageH);
        return (One(pointX, imageW * scale, viewW), One(pointY, imageH * scale, viewH));

        static double One(double point, double shown, double view)
        {
            double overflow = shown - view;
            if (overflow < 1) return 0.5; // fits on this axis: nothing to move
            return Math.Clamp((point * shown - view / 2) / overflow, 0, 1);
        }
    }

    /// <summary>Where to hold a picture when no face was found: tall pictures near the top, the rest centred.</summary>
    public static (double X, double Y) Fallback(double imageW, double imageH, double viewW, double viewH)
    {
        if (imageW <= 0 || imageH <= 0 || viewW <= 0 || viewH <= 0) return (0.5, 0.5);
        // Only when a good part of the height is cut off; a picture that nearly fits stays centred.
        double shownH = imageH * Math.Max(viewW / imageW, viewH / imageH);
        return shownH > viewH * 1.25 ? Align(0.5, 0.3, imageW, imageH, viewW, viewH) : (0.5, 0.5);
    }
}
