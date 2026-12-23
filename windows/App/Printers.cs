using System.IO;
using System.Printing;
using System.Printing.Interop;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Xps;
using ImagePrinter.Core;

namespace ImagePrinter;

/// <summary>What a printer says about the wanted paper. Margins in mm: the edges it can't print on.</summary>
public sealed record PrinterInfo(bool PaperOk, string Sheet, double Left, double Top, double Right, double Bottom)
{
    public double Largest => Math.Max(Math.Max(Left, Right), Math.Max(Top, Bottom));
}

public sealed record PrintJob(string Printer, int[] Pages, int Copies, bool FitPrintable, byte[]? Ticket);

/// <summary>Printing without a browser in between: exact paper size, position and resolution.</summary>
public static class Printers
{
    private const double Dip = 96 / 25.4; // WPF units per mm

    /// <summary>The printers' names, the default one first in the tuple.</summary>
    public static (string? Default, List<string> All) List()
    {
        using var server = new LocalPrintServer();
        var all = server.GetPrintQueues([EnumeratedPrintQueueTypes.Local, EnumeratedPrintQueueTypes.Connections]).Select(q => q.FullName).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        string? def = null;
        try { def = LocalPrintServer.GetDefaultPrintQueue()?.FullName; }
        catch (PrintSystemException) { /* no default printer */ }
        return (def, all);
    }

    private static PrintQueue Open(string name)
    {
        var server = new LocalPrintServer();
        return server.GetPrintQueues([EnumeratedPrintQueueTypes.Local, EnumeratedPrintQueueTypes.Connections]).FirstOrDefault(q => q.FullName == name)
            ?? throw new InvalidOperationException($"The printer {name} is no longer there.");
    }

    /// <summary>The printer's own settings (tray, two-sided, colour) with this page's paper and orientation.</summary>
    private static PrintTicket Ticket(PrintQueue q, byte[]? chosen, SizeMm page, string paper)
    {
        var start = chosen != null ? new PrintTicket(new MemoryStream(chosen)) : q.UserPrintTicket ?? q.DefaultPrintTicket;
        bool land = page.W > page.H;
        double w = Math.Min(page.W, page.H) * Dip, h = Math.Max(page.W, page.H) * Dip;
        var name = paper switch
        {
            "A3" => PageMediaSizeName.ISOA3, "A5" => PageMediaSizeName.ISOA5, "Letter" => PageMediaSizeName.NorthAmericaLetter,
            "Legal" => PageMediaSizeName.NorthAmericaLegal, _ => PageMediaSizeName.ISOA4,
        };
        var want = new PrintTicket { PageMediaSize = new PageMediaSize(name, w, h), PageOrientation = land ? PageOrientation.Landscape : PageOrientation.Portrait };
        return q.MergeAndValidatePrintTicket(start, want).ValidatedPrintTicket;
    }

    private sealed record Sheet(double W, double H, Rect Printable);

    private static (Sheet Sheet, bool PaperOk) Measure(PrintQueue q, PrintTicket t, SizeMm page)
    {
        var caps = q.GetPrintCapabilities(t);
        double w = caps.OrientedPageMediaWidth ?? page.W * Dip, h = caps.OrientedPageMediaHeight ?? page.H * Dip;
        var a = caps.PageImageableArea;
        var printable = a == null ? new Rect(0, 0, w, h) : new Rect(a.OriginWidth, a.OriginHeight, a.ExtentWidth, a.ExtentHeight);
        bool ok = Math.Abs(w - page.W * Dip) < 1.5 * Dip && Math.Abs(h - page.H * Dip) < 1.5 * Dip;
        return (new Sheet(w, h, printable), ok);
    }

    public static PrinterInfo Info(string printer, byte[]? ticket, SizeMm page, string paper)
    {
        using var q = Open(printer);
        var (s, ok) = Measure(q, Ticket(q, ticket, page, paper), page);
        static double Mm(double dip) => Math.Max(0, Math.Round(dip / Dip, 1));
        return new PrinterInfo(ok, $"{Mm(s.W):0} × {Mm(s.H):0} mm", Mm(s.Printable.Left), Mm(s.Printable.Top), Mm(s.W - s.Printable.Right), Mm(s.H - s.Printable.Bottom));
    }

    public static void Print(PageRenderer r, PageSettings s, PrintJob job, string title, Action<int, int> onPage, CancellationToken stop)
    {
        using var q = Open(job.Printer);
        var ticket = Ticket(q, job.Ticket, r.PageSize, s.Paper);
        var (sheet, ok) = Measure(q, ticket, r.PageSize);
        var pages = job.Pages;
        if (job.Copies > 1)
        {
            // Printers that can't count make the copies here.
            if ((q.GetPrintCapabilities(ticket).MaxCopyCount ?? 1) >= job.Copies)
            {
                ticket.CopyCount = job.Copies;
                ticket.Collation = Collation.Collated;
                ticket = q.MergeAndValidatePrintTicket(ticket, ticket).ValidatedPrintTicket;
            }
            if ((ticket.CopyCount ?? 1) != job.Copies)
            {
                ticket.CopyCount = 1;
                pages = Enumerable.Repeat(job.Pages, job.Copies).SelectMany(p => p).ToArray();
            }
        }
        q.CurrentJobSettings.Description = title;
        var writer = PrintQueue.CreateXpsDocumentWriter(q);
        var temp = Directory.CreateTempSubdirectory("ImagePrinter-");
        try { writer.Write(new Paginator(r, s.Dpi, pages, sheet, job.FitPrintable || !ok, temp.FullName, onPage, stop), ticket); }
        catch (Exception e) when (e is not OperationCanceledException && stop.IsCancellationRequested) { throw new OperationCanceledException(stop); }
        finally
        {
            try { temp.Delete(true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Windows clears its temporary folder */ }
        }
    }

    /// <summary>Hands the printer one page at a time, so a long job never fills the memory.</summary>
    private sealed class Paginator(PageRenderer r, int dpi, int[] pages, Sheet sheet, bool fit, string temp, Action<int, int> onPage, CancellationToken stop) : DocumentPaginator
    {
        public override bool IsPageCountValid => true;
        public override int PageCount => pages.Length;
        public override Size PageSize { get => new(sheet.W, sheet.H); set { } }
        public override IDocumentPaginatorSource? Source => null;

        public override DocumentPage GetPage(int i)
        {
            stop.ThrowIfCancellationRequested();
            onPage(i, pages.Length);
            var page = r.Render(pages[i], dpi, stop);
            // As a JPEG it stays small in the print queue, at the same quality as the web version.
            // Each page needs its own file: WPF tells pictures apart by address, and prints the first
            // one again and again when they all come from memory.
            var file = Path.Combine(temp, $"{i}.jpg");
            File.WriteAllBytes(file, Output.Jpeg(page, dpi, 95));
            var img = BitmapFrame.Create(new Uri(file), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            double w = r.PageSize.W * Dip, h = r.PageSize.H * Dip;
            var at = new Rect(0, 0, w, h);
            if (fit)
            {
                double k = Math.Min(1, Math.Min(sheet.Printable.Width / w, sheet.Printable.Height / h));
                at = new Rect(sheet.Printable.X + (sheet.Printable.Width - w * k) / 2, sheet.Printable.Y + (sheet.Printable.Height - h * k) / 2, w * k, h * k);
            }
            var v = new DrawingVisual();
            using (var dc = v.RenderOpen()) dc.DrawImage(img, at);
            var size = PageSize;
            return new DocumentPage(v, size, new Rect(size), new Rect(size));
        }
    }

    // ---------------------------------------------------------------- the printer's own settings window

    /// <summary>Shows the driver's settings window. Returns the new settings, or null when cancelled.</summary>
    public static byte[]? Properties(nint owner, string printer, byte[]? current, SizeMm page, string paper)
    {
        using var q = Open(printer);
        using var conv = new PrintTicketConverter(q.FullName, q.ClientPrintSchemaVersion);
        var mode = conv.ConvertPrintTicketToDevMode(Ticket(q, current, page, paper), BaseDevModeType.UserDefault);
        if (!OpenPrinter(q.FullName, out nint h, 0)) throw new InvalidOperationException("The printer doesn't answer.");
        nint input = Marshal.AllocHGlobal(mode.Length), output = 0;
        try
        {
            Marshal.Copy(mode, 0, input, mode.Length);
            int size = DocumentProperties(owner, h, q.FullName, 0, 0, 0);
            if (size <= 0) throw new InvalidOperationException("This printer has no settings window.");
            output = Marshal.AllocHGlobal(size);
            const int inBuffer = 8, prompt = 4, outBuffer = 2;
            if (DocumentProperties(owner, h, q.FullName, output, input, inBuffer | prompt | outBuffer) != 1) return null;
            var res = new byte[size];
            Marshal.Copy(output, res, 0, size);
            var ms = new MemoryStream();
            conv.ConvertDevModeToPrintTicket(res).SaveTo(ms);
            return ms.ToArray();
        }
        finally
        {
            Marshal.FreeHGlobal(input);
            if (output != 0) Marshal.FreeHGlobal(output);
            ClosePrinter(h);
        }
    }

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool OpenPrinter(string name, out nint printer, nint defaults);
    [DllImport("winspool.drv")] private static extern bool ClosePrinter(nint printer);
    [DllImport("winspool.drv", CharSet = CharSet.Unicode, EntryPoint = "DocumentPropertiesW")] private static extern int DocumentProperties(nint owner, nint printer, string name, nint output, nint input, int mode);
}
