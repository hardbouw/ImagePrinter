namespace ImagePrinter.Core;

/// <summary>How much of each pixel some text covers (0..255).</summary>
public sealed record TextMask(int W, int H, byte[] Cover);

/// <summary>Draws text; the app does this with Windows' own fonts.</summary>
public interface ITextPainter
{
    /// <summary>One line of text this many pixels high, shortened with … when wider than maxWidth. Null: nothing to draw.</summary>
    TextMask? Render(string text, double fontPx, double maxWidth);
}

/// <summary>Draws finished pages for the printer and for PDF, PNG and JPG files.</summary>
public sealed class PageRenderer(Session session, ITextPainter? text)
{
    // Colours as in the web version.
    private static readonly byte[] CutLine = [0x98, 0x8f, 0x8a], CaptionInk = [0x33, 0x33, 0x33], FooterInk = [0x55, 0x55, 0x55];

    private readonly PageSettings _s = session.Settings with { };
    private readonly List<Item> _slots = session.Slots();

    public int PageCount => (_slots.Count + _s.PerPage - 1) / _s.PerPage;
    public SizeMm PageSize => Layout.PageSize(_s);

    public static (int W, int H) PixelSize(SizeMm page, int dpi) => (Js.Round(page.W * dpi / 25.4), Js.Round(page.H * dpi / 25.4));

    public Raster Render(int pageIndex, int dpi, CancellationToken stop = default)
    {
        var (w, h) = PixelSize(PageSize, dpi);
        double k = dpi / 25.4; // pixels per mm
        var page = new Raster(w, h);
        page.Px.AsSpan().Fill(255);
        var cells = Layout.Cells(_s);

        if (_s.CutLines) foreach (var c in cells) DashedBox(page, c, k);

        // An image that is on the page more than once is loaded once.
        var jobs = Enumerable.Range(0, cells.Length)
            .Where(i => pageIndex * cells.Length + i < _slots.Count)
            .GroupBy(i => _slots[pageIndex * cells.Length + i])
            .ToList();
        // Several at a time, but not several huge ones: 4 bytes per pixel, and adjusting needs copies.
        long biggest = jobs.Count == 0 ? 0 : jobs.Max(j => (long)j.Key.W * j.Key.H);
        int workers = biggest > 60_000_000 ? 1 : biggest > 30_000_000 ? 2 : Math.Clamp(Environment.ProcessorCount, 1, 4);
        var draw = new object();
        try
        {
            Parallel.ForEach(jobs, new ParallelOptions { MaxDegreeOfParallelism = workers, CancellationToken = stop }, job =>
            {
                var it = job.Key;
                var places = job.Select(i => Layout.Place(it, Layout.ImageArea(cells[i], _s), _s)).ToList();
                double scale = places.Max(p => p.W * k / it.VisibleSize.W);
                var img = FullImage(it, scale);
                lock (draw)
                {
                    foreach (var p in places)
                    {
                        stop.ThrowIfCancellationRequested();
                        Resample.Draw(page, img, p.Source, Scale(p.Outline, k), p.Rot, Scale(p.Area, k), _s.Grayscale, _s.Enhance);
                    }
                }
            });
        }
        catch (AggregateException e) { throw e.InnerExceptions.OfType<OperationCanceledException>().FirstOrDefault() ?? e.InnerExceptions[0]; }

        if (_s.Captions && text != null)
        {
            foreach (int i in jobs.SelectMany(j => j))
            {
                var c = cells[i];
                Ink(page, text.Render(_slots[pageIndex * cells.Length + i].Name, 2.8 * k, c.W * k - 2 * k),
                    (c.X + c.W / 2) * k, (c.Y + c.H - Layout.CaptionMm / 2) * k, CaptionInk);
            }
        }
        if (_s.PageNumbers && text != null)
            Ink(page, text.Render($"Page {pageIndex + 1} of {PageCount}", 3 * k, w), PageSize.W / 2 * k, (PageSize.H - _s.Margin - Layout.FooterMm / 2) * k, FooterInk);
        return page;
    }

    private static Raster FullImage(Item it, double scale)
    {
        if (it.Source == null) throw new InvalidOperationException($"{it.Name} has no image.");
        var img = it.Source.Load(scale);
        if (!it.Adj.HasPixelChanges) return img;
        return Adjust.Process(img, it.Adj, it.Preview == null ? 1 : (double)img.W / it.Preview.W);
    }

    private static Box Scale(Box b, double k) => new(b.X * k, b.Y * k, b.W * k, b.H * k);

    // ---------------------------------------------------------------- lines and text

    private static void DashedBox(Raster page, Box cell, double k)
    {
        double t = Math.Max(1, 0.2 * k), on = 2 * k, period = 3.5 * k;
        double x0 = cell.X * k, y0 = cell.Y * k, w = cell.W * k, h = cell.H * k;
        // The dashes run around the box in one go, from the top left corner.
        void Side(double start, double length, Func<double, double, Box> box)
        {
            for (double p = Math.Floor(start / period) * period; p < start + length; p += period)
            {
                double a = Math.Max(p, start) - start, b = Math.Min(p + on, start + length) - start;
                if (b > a) FillBox(page, box(a, b), CutLine);
            }
        }
        Side(0, w, (a, b) => new Box(x0 + a, y0 - t / 2, b - a, t));
        Side(w, h, (a, b) => new Box(x0 + w - t / 2, y0 + a, t, b - a));
        Side(w + h, w, (a, b) => new Box(x0 + w - b, y0 + h - t / 2, b - a, t));
        Side(2 * w + h, h, (a, b) => new Box(x0 - t / 2, y0 + h - b, t, b - a));
    }

    private static void FillBox(Raster page, Box r, byte[] bgr)
    {
        for (int y = Math.Max(0, (int)r.Y); y < Math.Min(page.H, r.Y + r.H); y++)
            for (int x = Math.Max(0, (int)r.X); x < Math.Min(page.W, r.X + r.W); x++)
            {
                double cover = (Math.Min(x + 1, r.X + r.W) - Math.Max(x, r.X)) * (Math.Min(y + 1, r.Y + r.H) - Math.Max(y, r.Y));
                Blend(page, x, y, bgr, cover);
            }
    }

    private static void Ink(Raster page, TextMask? m, double cx, double cy, byte[] bgr)
    {
        if (m == null) return;
        int x0 = Js.Round(cx - m.W / 2.0), y0 = Js.Round(cy - m.H / 2.0);
        for (int y = Math.Max(0, -y0); y < m.H && y + y0 < page.H; y++)
            for (int x = Math.Max(0, -x0); x < m.W && x + x0 < page.W; x++)
                if (m.Cover[y * m.W + x] is > 0 and var c) Blend(page, x + x0, y + y0, bgr, c / 255.0);
    }

    private static void Blend(Raster page, int x, int y, byte[] bgr, double cover)
    {
        int i = (y * page.W + x) * 4;
        for (int c = 0; c < 3; c++) page.Px[i + c] = Js.Byte(bgr[c] * cover + page.Px[i + c] * (1 - cover));
    }
}
