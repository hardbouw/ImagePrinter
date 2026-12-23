using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ImagePrinter.Core;

namespace ImagePrinter;

/// <summary>
/// The pictures the preview shows: the small copies with their adjustments applied. They are made in
/// the background; until one is ready the previous one stays on screen.
/// </summary>
public sealed class PreviewPictures(Action redraw)
{
    private sealed class Entry { public object? Key, Wanted; public BitmapSource? Bitmap; }
    private readonly Dictionary<int, Entry> _all = [];

    public BitmapSource? Get(Item it, PageSettings s)
    {
        if (it.Preview == null) return null;
        if (!_all.TryGetValue(it.Id, out var e)) _all[it.Id] = e = new Entry();
        var key = (it.Adj.PixelPart(), s.Grayscale && !s.Enhance, s.Enhance);
        if (key.Equals(e.Key)) return e.Bitmap;
        if (!it.Adj.HasPixelChanges && !s.Grayscale && !s.Enhance)
        {
            e.Key = e.Wanted = key;
            return e.Bitmap = ImageFiles.ToBitmap(it.Preview);
        }
        if (e.Wanted == null || e.Wanted.Equals(e.Key)) Make(it, e, key, s with { }); // else one is being made; it is checked again after
        return e.Bitmap ??= ImageFiles.ToBitmap(it.Preview);
    }

    private async void Make(Item it, Entry e, object key, PageSettings s)
    {
        e.Wanted = key;
        var (raster, adj) = (it.Preview!, it.Adj);
        try
        {
            e.Bitmap = await Task.Run(() =>
            {
                var r = adj.HasPixelChanges ? Adjust.Process(raster, adj) : new Raster(raster.W, raster.H, (byte[])raster.Px.Clone(), raster.HasAlpha);
                Adjust.PrintFilter(r, s);
                return ImageFiles.ToBitmap(r);
            });
        }
        catch (OutOfMemoryException) { /* keep the previous picture */ }
        e.Key = key;
        redraw();
    }

    /// <summary>Forgets the pictures of everything that is not on screen.</summary>
    public void Keep(HashSet<int> visible)
    {
        if (_all.Count < 40) return;
        foreach (int id in _all.Keys.Where(k => !visible.Contains(k)).ToList()) _all.Remove(id);
    }
}

/// <summary>One page of the preview.</summary>
public sealed class PageView : FrameworkElement
{
    private static readonly Brush Blue = Frozen("#2563eb"), Empty = Frozen("#f7f8fa"), EmptyLine = Frozen("#dde1e7"),
        CutLine = Frozen("#8a8f98"), CaptionInk = Frozen("#333333"), FooterInk = Frozen("#555555"), Edge = Frozen("#40808080");

    private readonly Session _session;
    private readonly PreviewPictures _pictures;
    public int Index { get; }
    /// <summary>All images as placed; shared by the pages.</summary>
    public List<Item> Slots { get; set; } = [];
    public bool OnScreen { get; set; }

    public PageView(int index, Session session, PreviewPictures pictures)
    {
        (Index, _session, _pictures) = (index, session, pictures);
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        SnapsToDevicePixels = true;
        Cursor = System.Windows.Input.Cursors.Hand;
    }

    private static SolidColorBrush Frozen(string c)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(c));
        b.Freeze();
        return b;
    }

    public double PxPerMm => ActualWidth / Layout.PageSize(_session.Settings).W;

    public Item? ItemAt(Point p, out Box area)
    {
        var s = _session.Settings;
        var cells = Layout.Cells(s);
        int i = Array.FindIndex(cells, c => c.Contains(p.X / PxPerMm, p.Y / PxPerMm));
        area = i < 0 ? default : Layout.ImageArea(cells[i], s);
        int slot = Index * cells.Length + i;
        return i >= 0 && slot < Slots.Count ? Slots[slot] : null;
    }

    public IEnumerable<Item> ItemsHere() => Slots.Skip(Index * _session.Settings.PerPage).Take(_session.Settings.PerPage);

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.White, new Pen(Edge, 1), new Rect(0, 0, ActualWidth, ActualHeight));
        if (!OnScreen) return;
        var s = _session.Settings;
        double k = PxPerMm;
        var page = Layout.PageSize(s);
        Rect R(Box b) => new(b.X * k, b.Y * k, b.W * k, b.H * k);
        Pen Dashed(Brush ink, double mm, double on, double off)
        {
            double t = Math.Max(1, mm * k);
            return new Pen(ink, t) { DashStyle = new DashStyle([on * k / t, off * k / t], 0), DashCap = PenLineCap.Flat };
        }

        var cells = Layout.Cells(s);
        for (int i = 0; i < cells.Length; i++)
        {
            int slot = Index * cells.Length + i;
            var it = slot < Slots.Count ? Slots[slot] : null;
            if (it == null) dc.DrawRectangle(Empty, Dashed(EmptyLine, 0.3, 1.5, 1.5), R(cells[i]));
            if (s.CutLines) dc.DrawRectangle(null, Dashed(CutLine, 0.2, 2, 1.5), R(cells[i]));
            if (it == null) continue;

            var area = Layout.ImageArea(cells[i], s);
            if (_pictures.Get(it, s) is { } bmp)
            {
                var p = Layout.Place(it, area, s);
                double w = p.W * k, h = p.H * k, fullW = w / p.Source.W, fullH = h / p.Source.H;
                dc.PushClip(new RectangleGeometry(R(area)));
                dc.PushTransform(new TranslateTransform(p.Cx * k, p.Cy * k));
                dc.PushTransform(new RotateTransform(p.Rot));
                bool trimmed = p.Source != new Box(0, 0, 1, 1);
                if (trimmed) dc.PushClip(new RectangleGeometry(new Rect(-w / 2, -h / 2, w, h)));
                dc.DrawImage(bmp, new Rect(-w / 2 - p.Source.X * fullW, -h / 2 - p.Source.Y * fullH, fullW, fullH));
                if (trimmed) dc.Pop();
                dc.Pop();
                dc.Pop();
                dc.Pop();
            }
            if (s.Captions) Centred(it.Name, 2.8, (cells[i].W - 2) * k, cells[i].X + cells[i].W / 2, cells[i].Y + cells[i].H - Layout.CaptionMm / 2, CaptionInk);
            if (_session.Selected.Contains(it.Id))
            {
                bool primary = it.Id == _session.Primary;
                double t = Math.Max(2, (primary ? 0.8 : 0.5) * k);
                dc.DrawRectangle(null, primary ? new Pen(Blue, t) : new Pen(Blue, t) { DashStyle = new DashStyle([2 * k / t, k / t], 0), DashCap = PenLineCap.Flat }, R(area));
            }
        }
        if (s.PageNumbers)
            Centred($"Page {Index + 1} of {(Slots.Count + cells.Length - 1) / cells.Length}", 3, ActualWidth, page.W / 2, page.H - s.Margin - Layout.FooterMm / 2, FooterInk);

        void Centred(string text, double mm, double maxPx, double x, double y, Brush ink)
        {
            var t = TextPainter.Format(text, mm * k, maxPx, ink);
            dc.DrawText(t, new Point(x * k - t.Width / 2, y * k - t.Height / 2));
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(PageView v) : FrameworkElementAutomationPeer(v)
    {
        protected override string GetNameCore() => $"Page {v.Index + 1}: " + string.Join(", ", v.ItemsHere().Select(i => i.Name));
        protected override string GetClassNameCore() => nameof(PageView);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image;
        protected override bool IsControlElementCore() => true;
        protected override bool IsContentElementCore() => true;
    }
}
