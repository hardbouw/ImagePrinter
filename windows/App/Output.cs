using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ImagePrinter.Core;

namespace ImagePrinter;

/// <summary>Saves pages as PDF, PNG or JPG.</summary>
public static class Output
{
    /// <summary>Drawing text and printing need a thread of their own kind; the window stays usable meanwhile.</summary>
    public static Task<T> OnOwnThread<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var t = new Thread(() =>
        {
            try { done.SetResult(work()); }
            catch (OperationCanceledException) { done.SetCanceled(); }
            catch (Exception e) { done.SetException(e); }
            finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true, Name = "output" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return done.Task;
    }

    public static byte[] Encode(Raster page, int dpi, BitmapEncoder encoder, PixelFormat? format = null)
    {
        BitmapSource b = BitmapSource.Create(page.W, page.H, dpi, dpi, PixelFormats.Bgr32, null, page.Px, page.Stride);
        if (format is { } f) b = new FormatConvertedBitmap(b, f, null, 0);
        encoder.Frames.Add(BitmapFrame.Create(b));
        var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    public static byte[] Jpeg(Raster page, int dpi, int quality) => Encode(page, dpi, new JpegBitmapEncoder { QualityLevel = quality });

    public static void Pdf(PageRenderer r, int dpi, string file, Action<int> onPage, CancellationToken stop) => Safely(file, tmp =>
    {
        using var f = File.Create(tmp);
        var pdf = new PdfWriter(f, r.PageCount, Path.GetFileNameWithoutExtension(file));
        for (int p = 0; p < r.PageCount; p++)
        {
            stop.ThrowIfCancellationRequested();
            onPage(p);
            var page = r.Render(p, dpi, stop);
            pdf.AddPage(r.PageSize.W, r.PageSize.H, page.W, page.H, Jpeg(page, dpi, 92));
        }
        pdf.Finish();
    });

    /// <summary>The files a PNG or JPG export will write.</summary>
    public static string[] ImageNames(string file, int pages) => pages == 1 ? [file]
        : Enumerable.Range(1, pages).Select(p => Path.Combine(Path.GetDirectoryName(file)!, $"{Path.GetFileNameWithoutExtension(file)}-page-{p:00}{Path.GetExtension(file)}")).ToArray();

    public static void Images(PageRenderer r, int dpi, string[] files, bool png, bool gray, Action<int> onPage, CancellationToken stop)
    {
        for (int p = 0; p < files.Length; p++)
        {
            stop.ThrowIfCancellationRequested();
            onPage(p);
            var page = r.Render(p, dpi, stop);
            var bytes = png ? Encode(page, dpi, new PngBitmapEncoder(), gray ? PixelFormats.Gray8 : PixelFormats.Bgr24) : Jpeg(page, dpi, 93);
            Safely(files[p], tmp => File.WriteAllBytes(tmp, bytes));
        }
    }

    /// <summary>Writes beside the file first, so stopping or a full disk never leaves half a file.</summary>
    private static void Safely(string file, Action<string> write)
    {
        string tmp = file + ".part";
        try
        {
            write(tmp);
            File.Move(tmp, file, overwrite: true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
}
