using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ImagePrinter.Core;

namespace ImagePrinter;

/// <summary>Reads pictures (with Windows' own codecs) and PDF pages.</summary>
public static class ImageFiles
{
    public const int PreviewSide = 1200;
    private const int PdfDpi = 200; // the size a PDF page counts as
    private const double MaxPdfPixels = 120_000_000;

    private static readonly string[] Extensions =
        [".jpg", ".jpeg", ".jfif", ".jpe", ".png", ".gif", ".webp", ".bmp", ".dib", ".avif", ".heic", ".heif", ".ico", ".tif", ".tiff", ".jxr", ".wdp"];

    public const string DialogFilter =
        "Images and PDFs|*.jpg;*.jpeg;*.jfif;*.jpe;*.png;*.gif;*.webp;*.bmp;*.dib;*.avif;*.heic;*.heif;*.ico;*.tif;*.tiff;*.jxr;*.wdp;*.pdf|All files|*.*";

    public static bool IsPdf(string name) => name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);
    public static bool IsSupported(string name) => IsPdf(name) || Extensions.Contains(Path.GetExtension(name).ToLowerInvariant());

    /// <summary>
    /// Reads one file into as many items as it has pages. <paramref name="data"/>: the content, when it
    /// is not (or not for long) a file on disk. Throws with a short reason when it can't be read.
    /// </summary>
    public static List<Item> Load(string path, byte[]? data, Func<string, Adjustments> recall, Action<int, int>? onPage, CancellationToken stop)
    {
        // Files in the temporary folder (dragged out of a zip or a mail) can vanish: keep a copy.
        if (data == null && Path.GetFullPath(path).StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase)) data = File.ReadAllBytes(path);
        string name = Path.GetFileName(path);
        var res = new List<Item>();
        void Add(string n, int w, int h, Raster preview, IImageSource source)
        {
            ImageStats? stats = Adjust.Analyze(preview);
            res.Add(new Item { Name = n, W = w, H = h, Preview = preview, Stats = stats, Source = source, Adj = recall($"{n}|{w}x{h}") });
        }

        if (IsPdf(name))
        {
            var pdf = new PdfFile(data ?? File.ReadAllBytes(path));
            string stem = Path.GetFileNameWithoutExtension(name);
            for (int i = 0; i < pdf.PageCount; i++)
            {
                stop.ThrowIfCancellationRequested();
                onPage?.Invoke(i + 1, pdf.PageCount);
                var (wPt, hPt) = pdf.PageSize(i);
                int w = Math.Max(1, Js.Round(wPt * PdfDpi / 72)), h = Math.Max(1, Js.Round(hPt * PdfDpi / 72));
                double fit = Math.Min(1, (double)PreviewSide / Math.Max(w, h));
                var preview = pdf.Render(i, Math.Max(1, Js.Round(w * fit)), Math.Max(1, Js.Round(h * fit)));
                string no = (i + 1).ToString().PadLeft(pdf.PageCount.ToString().Length, '0');
                Add($"{stem} - page {no}", w, h, preview, new PdfPage(pdf, i, w, h));
            }
            return res;
        }

        var file = new Picture(path, data);
        var frames = file.Frames();
        for (int i = 0; i < frames.Count; i++)
        {
            stop.ThrowIfCancellationRequested();
            var f = frames[i];
            string n = frames.Count == 1 ? name : $"{Path.GetFileNameWithoutExtension(name)} - page {(i + 1).ToString().PadLeft(frames.Count.ToString().Length, '0')}{Path.GetExtension(name)}";
            Add(n, f.W, f.H, f.Preview(), f);
        }
        return res;
    }

    private sealed class PdfPage(PdfFile pdf, int index, int w, int h) : IImageSource
    {
        // Text and drawings are drawn at the size they are printed. Not below 200 DPI: scans inside
        // the page look best when scaled down from there.
        public Raster Load(double scale)
        {
            double k = Math.Clamp(scale, 1, Math.Max(1, Math.Sqrt(MaxPdfPixels / ((double)w * h))));
            return pdf.Render(index, Js.Round(w * k), Js.Round(h * k));
        }
    }

    /// <summary>A picture file, on disk or in memory.</summary>
    private sealed class Picture(string path, byte[]? data)
    {
        public Stream Open()
        {
            if (data != null) return new MemoryStream(data, false);
            try { return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new IOException($"{Path.GetFileName(path)} can no longer be opened. Was it moved, renamed or deleted?", e);
            }
        }

        public List<Frame> Frames()
        {
            using var s = Open();
            BitmapDecoder dec;
            try { dec = BitmapDecoder.Create(s, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None); }
            catch (Exception e) when (e is not OutOfMemoryException) { throw Unreadable(e); }
            bool tiff = dec is TiffBitmapDecoder, jpeg = dec is JpegBitmapDecoder;
            // Only TIFF files hold several pages; an icon holds the same picture in several sizes, a GIF is a film.
            IEnumerable<int> use = tiff ? Enumerable.Range(0, dec.Frames.Count)
                : dec is IconBitmapDecoder ? [Enumerable.Range(0, dec.Frames.Count).MaxBy(i => dec.Frames[i].PixelWidth)] : [0];
            return use.Select(i =>
            {
                var f = dec.Frames[i];
                return new Frame(this, i, f.PixelWidth, f.PixelHeight, jpeg, Orientation(f), Profile(f));
            }).ToList();
        }

        /// <summary>A short reason. Some types need a (free) part of Windows that may be missing.</summary>
        public InvalidDataException Unreadable(Exception e) => new(Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".avif" => "Windows needs its AV1 Video Extension for this, free in the Microsoft Store",
            ".heic" or ".heif" => "Windows needs its HEIF Image Extensions for this, and for iPhone photos also HEVC, from the Microsoft Store",
            ".webp" => "Windows needs its Webp Image Extensions for this, free in the Microsoft Store",
            _ => "not a picture Windows can read",
        }, e);

        /// <summary>How the camera was held (EXIF, 1..8). HEIC and AVIF files are turned by Windows already.</summary>
        private static int Orientation(BitmapFrame f)
        {
            try
            {
                if (f.Metadata is BitmapMetadata m && m.Format is "jpg" or "tiff" or "png" or "webp" or "exif"
                    && ((BitmapMetadata)f.Metadata).GetQuery("System.Photo.Orientation") is ushort o and >= 1 and <= 8) return o;
            }
            catch (Exception e) when (e is NotSupportedException or InvalidOperationException or COMException or ArgumentException or IOException) { /* no such note in the file */ }
            return 1;
        }

        /// <summary>The colour profile, when it is not plain sRGB (phones often use Display P3).</summary>
        private static byte[]? Profile(BitmapFrame f)
        {
            try
            {
                if (f.ColorContexts is not { Count: > 0 } list) return null;
                using var s = list[0].OpenProfileStream();
                var ms = new MemoryStream();
                s.CopyTo(ms);
                var b = ms.ToArray();
                return Has("sRGB"u8) || Has("s\0R\0G\0B"u8) ? null : b;
                bool Has(ReadOnlySpan<byte> t) => b.AsSpan().IndexOf(t) >= 0;
            }
            catch (Exception) { return null; } // a damaged profile: use the colours as they are
        }
    }

    private sealed class Frame(Picture file, int index, int rawW, int rawH, bool jpeg, int orientation, byte[]? profile) : IImageSource
    {
        private bool Turned => orientation >= 5;
        public int W => Turned ? rawH : rawW;
        public int H => Turned ? rawW : rawH;

        public Raster Preview()
        {
            double fit = Math.Min(1, (double)PreviewSide / Math.Max(rawW, rawH));
            int w = Math.Max(1, Js.Round(W * fit)), h = Math.Max(1, Js.Round(H * fit));
            return Resample.ToSize(Read(fit), w, h);
        }

        // Making a big photo small takes far less time when the JPEG reader does the first part.
        public Raster Load(double scale) => Read(Math.Min(1, scale * 2));

        private Raster Read(double scale)
        {
            try { return ReadNow(scale); }
            catch (Exception e) when (e is NotSupportedException or FileFormatException or COMException or ArgumentException) { throw file.Unreadable(e); }
        }

        private Raster ReadNow(double scale)
        {
            using var s = file.Open();
            const BitmapCreateOptions plain = BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.PreservePixelFormat;
            BitmapSource src;
            if (jpeg && scale < 0.6)
            {
                var b = new BitmapImage();
                b.BeginInit();
                b.CreateOptions = plain;
                b.CacheOption = BitmapCacheOption.OnLoad;
                b.DecodePixelWidth = Math.Max(1, (int)Math.Ceiling(rawW * scale));
                b.StreamSource = s;
                b.EndInit();
                src = b;
            }
            else src = BitmapDecoder.Create(s, plain, BitmapCacheOption.OnLoad).Frames[index];
            return Turn(Pixels(src), orientation);
        }

        private Raster Pixels(BitmapSource src)
        {
            int w = src.PixelWidth, h = src.PixelHeight;
            var px = new byte[checked(w * h * 4)];
            bool done = false;
            if (profile != null)
            {
                try
                {
                    string tmp = Path.GetTempFileName(); // ColorContext only takes files
                    try
                    {
                        File.WriteAllBytes(tmp, profile);
                        new ColorConvertedBitmap(src, new ColorContext(new Uri(tmp)), new ColorContext(PixelFormats.Bgra32), PixelFormats.Bgra32).CopyPixels(px, w * 4, 0);
                        done = true;
                    }
                    finally { File.Delete(tmp); }
                }
                catch (Exception e) when (e is NotSupportedException or FileFormatException or COMException or ArgumentException or IOException or OverflowException or InvalidOperationException) { }
            }
            if (!done) (src.Format == PixelFormats.Bgra32 ? src : new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0)).CopyPixels(px, w * 4, 0);
            bool alpha = false;
            for (int i = 3; i < px.Length; i += 4)
            {
                if (px[i] == 255) continue;
                alpha = true;
                if (px[i] == 0) px[i - 1] = px[i - 2] = px[i - 3] = 0; // nothing hides in see-through pixels
            }
            return new Raster(w, h, px, alpha);
        }
    }

    /// <summary>Puts a photo upright, following its EXIF orientation.</summary>
    internal static Raster Turn(Raster src, int orientation)
    {
        if (orientation <= 1) return src;
        int w = src.W, h = src.H;
        bool turned = orientation >= 5;
        var dst = new Raster(turned ? h : w, turned ? w : h, hasAlpha: src.HasAlpha);
        Parallel.For(0, dst.H, y =>
        {
            var from = MemoryMarshal.Cast<byte, int>(src.Px.AsSpan());
            var to = MemoryMarshal.Cast<byte, int>(dst.Px.AsSpan());
            for (int x = 0; x < dst.W; x++)
            {
                var (sx, sy) = orientation switch
                {
                    2 => (w - 1 - x, y),
                    3 => (w - 1 - x, h - 1 - y),
                    4 => (x, h - 1 - y),
                    5 => (y, x),
                    6 => (y, h - 1 - x),
                    7 => (w - 1 - y, h - 1 - x),
                    _ => (w - 1 - y, x),
                };
                to[y * dst.W + x] = from[sy * w + sx];
            }
        });
        return dst;
    }

    public static BitmapSource ToBitmap(Raster r, double dpi = 96)
    {
        var b = BitmapSource.Create(r.W, r.H, dpi, dpi, r.HasAlpha ? PixelFormats.Bgra32 : PixelFormats.Bgr32, null, r.Px, r.Stride);
        b.Freeze();
        return b;
    }
}
