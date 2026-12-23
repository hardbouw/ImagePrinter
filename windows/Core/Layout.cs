namespace ImagePrinter.Core;

/// <summary>A rectangle: millimetres on the page, or pixels, or fractions of an image.</summary>
public readonly record struct Box(double X, double Y, double W, double H)
{
    public bool Contains(double x, double y) => x >= X && x <= X + W && y >= Y && y <= Y + H;
}

public readonly record struct SizeMm(double W, double H);

/// <summary>Where one image goes: its centre and size before rotation (mm), clipped to Area.</summary>
public readonly record struct Placement(Box Area, double Cx, double Cy, double W, double H, int Rot, Box Source)
{
    /// <summary>The image's outline on the page, after rotation.</summary>
    public Box Outline => Rot % 180 == 0
        ? new Box(Cx - W / 2, Cy - H / 2, W, H)
        : new Box(Cx - H / 2, Cy - W / 2, H, W);
}

/// <summary>The page geometry, in millimetres. The preview, the printer and every export use this.</summary>
public static class Layout
{
    public const double FooterMm = 7;   // kept free for page numbers
    public const double CaptionMm = 5;  // kept free for file names

    public static SizeMm PageSize(PageSettings s)
    {
        var p = s.PaperInfo;
        return s.Landscape ? new SizeMm(p.H, p.W) : new SizeMm(p.W, p.H);
    }

    public static Box[] Cells(PageSettings s)
    {
        var (w, h) = PageSize(s);
        int cols = Math.Max(1, s.Cols), rows = Math.Max(1, s.Rows);
        double m = s.Margin, g = s.Gap;
        double bottom = m + (s.PageNumbers ? FooterMm : 0);
        double cw = Math.Max(1, (w - 2 * m - (cols - 1) * g) / cols);
        double ch = Math.Max(1, (h - m - bottom - (rows - 1) * g) / rows);
        var cells = new Box[cols * rows];
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++)
                cells[r * cols + c] = new Box(m + c * (cw + g), m + r * (ch + g), cw, ch);
        return cells;
    }

    /// <summary>The part of a cell the image may use.</summary>
    public static Box ImageArea(Box cell, PageSettings s) =>
        s.Captions ? cell with { H = Math.Max(1, cell.H - CaptionMm) } : cell;

    /// <summary>
    /// The rotation used: the one set by hand, or a quarter turn when image and cell differ in shape.
    /// 270° puts the top of the image on the left, as printers rotate landscape pages.
    /// </summary>
    public static int EffectiveRot(Item it, Box area, PageSettings s)
    {
        if (it.ManualRot || !s.AutoRotate) return it.Rot;
        var (w, h) = it.VisibleSize;
        bool imgLand = w > h * 1.02, imgPort = h > w * 1.02;
        bool cellLand = area.W > area.H * 1.02, cellPort = area.H > area.W * 1.02;
        return (imgLand && cellPort) || (imgPort && cellLand) ? 270 : 0;
    }

    public static Placement Place(Item it, Box area, PageSettings s)
    {
        var (w, h) = it.VisibleSize;
        int rot = EffectiveRot(it, area, s);
        double sw = rot % 180 != 0 ? h : w, sh = rot % 180 != 0 ? w : h;
        double sc = s.Fill ? Math.Max(area.W / sw, area.H / sh) : Math.Min(area.W / sw, area.H / sh);
        sc *= s.Zoom / 100.0 * it.Zoom;
        return new Placement(area,
            area.X + area.W / 2 + it.PanX * area.W,
            area.Y + area.H / 2 + it.PanY * area.H,
            w * sc, h * sc, rot, it.VisiblePart);
    }

    /// <summary>
    /// "All on 1 page": tries every grid both ways up and keeps the one that shows the most image.
    /// </summary>
    public static void ApplyAutoGrid(PageSettings s, IReadOnlyList<Item> slots)
    {
        int n = slots.Count;
        if (n == 0) return;
        double best = -1;
        var pick = (s.Landscape, s.Cols, s.Rows);
        foreach (bool landscape in new[] { false, true })
        {
            for (int cols = 1; cols <= Math.Min(n, 12); cols++)
            {
                int rows = (n + cols - 1) / cols;
                var t = s with { Landscape = landscape, Cols = cols, Rows = rows };
                var area = ImageArea(Cells(t)[0], t);
                double total = 0;
                foreach (var it in slots)
                {
                    var (w, h) = it.VisibleSize;
                    int rot = EffectiveRot(it, area, t);
                    double iw = rot % 180 != 0 ? h : w, ih = rot % 180 != 0 ? w : h;
                    double sc = Math.Min(area.W / iw, area.H / ih);
                    total += iw * ih * sc * sc;
                }
                if (best < 0 || total > best * 1.0001)
                {
                    best = total;
                    pick = (landscape, cols, rows);
                }
            }
        }
        (s.Landscape, s.Cols, s.Rows) = pick;
    }
}
