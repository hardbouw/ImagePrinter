using System.Text.Json.Serialization;

namespace ImagePrinter.Core;

/// <summary>The adjustments of one image.</summary>
public sealed record Adjustments
{
    public int Brightness { get; init; }  // -100..100
    public int Contrast { get; init; }    // -100..100
    public int Saturation { get; init; }  // -100 (grey)..100
    public int Sharpness { get; init; }   // 0..100
    public bool ColorFix { get; init; }   // whiten paper
    public bool Trim { get; init; }       // crop away plain borders

    public static readonly Adjustments Default = new();

    [JsonIgnore] public bool HasPixelChanges => Brightness != 0 || Contrast != 0 || Saturation != 0 || Sharpness != 0 || ColorFix;
    [JsonIgnore] public bool IsDefault => this == Default;
    /// <summary>The same adjustments without Trim, which changes no pixels.</summary>
    public Adjustments PixelPart() => Trim ? this with { Trim = false } : this;

    public Adjustments Normalise() => this with
    {
        Brightness = Math.Clamp(Brightness, -100, 100),
        Contrast = Math.Clamp(Contrast, -100, 100),
        Saturation = Math.Clamp(Saturation, -100, 100),
        Sharpness = Math.Clamp(Sharpness, 0, 100),
    };
}

/// <summary>What was measured in an image when it was added.</summary>
public sealed record ImageStats(Box? Crop, bool DocLike, int RawLo, int RawHi, int NormLo, int NormHi);

/// <summary>
/// Brightness, contrast, saturation, sharpness, paper whitening, border detection and Auto.
/// A port of adjust.js: same steps, same numbers.
/// </summary>
public static class Adjust
{
    /// <summary>Measures a preview-sized image.</summary>
    public static ImageStats Analyze(Raster src)
    {
        var (raw, rawN) = LumHistogram(src);
        var norm = new Raster(src.W, src.H, (byte[])src.Px.Clone(), src.HasAlpha);
        WhitenPaper(norm, PaperGrid(src));
        var (nh, nhN) = LumHistogram(norm);
        // It looks like a document if most of it is near white once the paper is whitened.
        long bright = 0;
        for (int v = 200; v < 256; v++) bright += nh[v];
        return new ImageStats(FindCrop(src), (double)bright / nhN > 0.55,
            Percentile(raw, rawN, 0.005), Percentile(raw, rawN, 0.995),
            Percentile(nh, nhN, 0.005), Percentile(nh, nhN, 0.6));
    }

    /// <summary>Suggested settings for one image. Documents: white paper, gentle stretch. Photos: mild levels.</summary>
    public static Adjustments AutoValues(ImageStats? st, bool keepTrim = false)
    {
        if (st == null) return new Adjustments { Trim = keepTrim };
        double lo, hi, c, b;
        if (st.DocLike)
        {
            (lo, hi) = (st.NormLo, st.NormHi); // hi = the paper after whitening, lo = the darkest text
            c = Math.Clamp(245 / Math.Max(40, hi - lo), 1, 1.8);
            b = 255 - (hi - 128) * c - 128;    // the paper stays white; text gets darker from there
        }
        else
        {
            (lo, hi) = (st.RawLo, st.RawHi);
            c = Math.Clamp(250 / Math.Max(40, hi - lo), 1, 1.5);
            b = (3 - (lo - 128) * c - 128 + (252 - (hi - 128) * c - 128)) / 2;
        }
        return new Adjustments
        {
            Brightness = Math.Clamp(Js.Round(b / 1.5), -100, 100),
            Contrast = Math.Clamp(Js.Round((c - 1) * 50), -100, 100),
            Saturation = st.DocLike ? 0 : 10,
            Sharpness = st.DocLike ? 30 : 20,
            ColorFix = st.DocLike,
            Trim = keepTrim,
        };
    }

    /// <summary>
    /// A new image with the adjustments applied. <paramref name="scale"/> is how many of its pixels
    /// make one preview pixel, so sharpening looks the same at every size.
    /// </summary>
    public static Raster Process(Raster src, Adjustments adj, double scale = 1)
    {
        var img = new Raster(src.W, src.H, (byte[])src.Px.Clone(), src.HasAlpha);
        var d = img.Px;
        int w = src.W, h = src.H;
        if (adj.ColorFix) WhitenPaper(img, PaperGrid(src));

        double c = adj.Contrast >= 0 ? 1 + adj.Contrast / 50.0 : 1 + adj.Contrast / 100.0;
        double b = adj.Brightness * 1.5;
        var lut = new byte[256];
        for (int v = 0; v < 256; v++) lut[v] = Js.Byte((v - 128) * c + 128 + b);
        double s = 1 + adj.Saturation / 100.0;
        Parallel.For(0, h, y =>
        {
            int end = (y + 1) * w * 4;
            for (int i = y * w * 4; i < end; i += 4)
            {
                double bl = lut[d[i]], g = lut[d[i + 1]], r = lut[d[i + 2]];
                if (s != 1)
                {
                    double l = 0.299 * r + 0.587 * g + 0.114 * bl;
                    d[i] = Js.Byte(l + (bl - l) * s);
                    d[i + 1] = Js.Byte(l + (g - l) * s);
                    d[i + 2] = Js.Byte(l + (r - l) * s);
                }
                else
                {
                    d[i] = (byte)bl;
                    d[i + 1] = (byte)g;
                    d[i + 2] = (byte)r;
                }
            }
        });

        if (adj.Sharpness > 0)
        {
            double amount = adj.Sharpness / 100.0 * 1.5;
            var blur = BoxBlur(d, w, h, Math.Max(1, Js.Round(scale)));
            Parallel.For(0, h, y =>
            {
                int end = (y + 1) * w * 4;
                for (int i = y * w * 4; i < end; i += 4)
                    for (int k = i; k < i + 3; k++) d[k] = Js.Byte(d[k] + amount * (d[k] - blur[k]));
            });
        }
        return img;
    }

    /// <summary>The CSS filter the web version draws with: black and white, or the stronger "Enhance scans". In place.</summary>
    public static void PrintFilter(Raster img, PageSettings s)
    {
        if (!s.Grayscale && !s.Enhance) return;
        var d = img.Px;
        Parallel.For(0, img.H, y =>
        {
            int end = (y + 1) * img.Stride;
            for (int i = y * img.Stride; i < end; i += 4)
                d[i] = d[i + 1] = d[i + 2] = PrintGrey(d[i + 2], d[i + 1], d[i], s.Enhance);
        });
    }

    internal static byte PrintGrey(double r, double g, double b, bool enhance)
    {
        double v = 0.2126 * r + 0.7152 * g + 0.0722 * b;
        if (enhance) v = Math.Clamp((v - 127.5) * 1.35 + 127.5, 0, 255) * 1.06;
        return Js.Byte(v);
    }

    // ---------------------------------------------------------------- measuring

    private static int Percentile(int[] hist, int total, double p)
    {
        double target = total * p, acc = 0;
        for (int i = 0; i < 256; i++)
        {
            acc += hist[i];
            if (acc >= target) return i;
        }
        return 255;
    }

    private static (int[] Hist, int N) LumHistogram(Raster img)
    {
        var d = img.Px;
        int step = Math.Max(1, (int)Math.Sqrt((double)img.W * img.H / 300000));
        var hist = new int[256];
        int n = 0;
        for (int y = 0; y < img.H; y += step)
        {
            for (int x = 0; x < img.W; x += step)
            {
                int i = (y * img.W + x) * 4;
                if (d[i + 3] < 10) continue;
                hist[Math.Min(255, (int)(0.299 * d[i + 2] + 0.587 * d[i + 1] + 0.114 * d[i]))]++;
                n++;
            }
        }
        return (hist, Math.Max(1, n));
    }

    /// <summary>The box around everything that differs from the border's colour, in fractions; null if there is no border.</summary>
    public static Box? FindCrop(Raster img)
    {
        int w = img.W, h = img.H;
        var d = img.Px;
        var ch = new List<byte>[] { [], [], [] };
        void Take(int x, int y)
        {
            int i = (y * w + x) * 4;
            for (int k = 0; k < 3; k++) ch[k].Add(d[i + k]);
        }
        int stepX = Math.Max(1, w / 200), stepY = Math.Max(1, h / 200);
        for (int x = 0; x < w; x += stepX) { Take(x, 0); Take(x, h - 1); }
        for (int y = 0; y < h; y += stepY) { Take(0, y); Take(w - 1, y); }
        foreach (var l in ch) l.Sort();
        int b0 = ch[0][ch[0].Count >> 1], b1 = ch[1][ch[1].Count >> 1], b2 = ch[2][ch[2].Count >> 1];

        const int threshold = 48;
        var rows = new int[h];
        var cols = new int[w];
        for (int y = 0; y < h; y++)
        {
            int i = y * w * 4;
            for (int x = 0; x < w; x++, i += 4)
            {
                if (Math.Abs(d[i] - b0) > threshold || Math.Abs(d[i + 1] - b1) > threshold || Math.Abs(d[i + 2] - b2) > threshold)
                {
                    rows[y]++;
                    cols[x]++;
                }
            }
        }
        // Dust and specks don't count: a row or column needs a minimum amount of content.
        int minRow = Math.Max(3, Js.Round(w * 0.006)), minCol = Math.Max(3, Js.Round(h * 0.006));
        int top = 0, bottom = h - 1, left = 0, right = w - 1;
        while (top < h && rows[top] < minRow) top++;
        while (bottom > top && rows[bottom] < minRow) bottom--;
        while (left < w && cols[left] < minCol) left++;
        while (right > left && cols[right] < minCol) right--;
        if (top >= bottom || left >= right) return null;

        int pad = Js.Round(Math.Max(w, h) * 0.015);
        double x0 = Math.Max(0, left - pad), y0 = Math.Max(0, top - pad);
        double x1 = Math.Min(w, right + 1 + pad), y1 = Math.Min(h, bottom + 1 + pad);
        double cw = (x1 - x0) / w, chh = (y1 - y0) / h;
        if (cw > 0.97 && chh > 0.97) return null; // nothing worth trimming
        return new Box(x0 / w, y0 / h, cw, chh);
    }

    // ---------------------------------------------------------------- whitening

    /// <summary>
    /// The paper's colour (lighting, shadows, colour cast) on a coarse grid: the image made small,
    /// text removed with a maximum filter, then smoothed.
    /// </summary>
    private static Raster PaperGrid(Raster src)
    {
        int cell = Math.Max(2, Js.Round(Math.Max(src.W, src.H) / 160.0));
        int gw = Math.Max(1, Js.Round((double)src.W / cell)), gh = Math.Max(1, Js.Round((double)src.H / cell));
        var small = Resample.ToSize(src, gw, gh, plain: true);
        int r = Math.Max(2, Js.Round(Math.Max(gw, gh) / 40.0));
        return new Raster(gw, gh, BoxBlur(MaxFilter(small.Px, gw, gh, r), gw, gh, r));
    }

    /// <summary>Divides the paper's colour out, so paper turns white and shading disappears. In place.</summary>
    private static void WhitenPaper(Raster img, Raster grid)
    {
        var d = img.Px;
        var g = grid.Px;
        int w = img.W, h = img.H;
        // Where each column falls on the grid: the grid is stretched smoothly over the image.
        var xi = new int[w];
        var xf = new float[w];
        for (int x = 0; x < w; x++) (xi[x], xf[x]) = GridPos(x, w, grid.W);
        Parallel.For(0, h, () => new float[grid.W * 3], (y, _, row) =>
        {
            var (y0, fy) = GridPos(y, h, grid.H);
            int o0 = y0 * grid.W * 4, o1 = Math.Min(y0 + 1, grid.H - 1) * grid.W * 4;
            for (int x = 0; x < grid.W; x++)
                for (int k = 0; k < 3; k++)
                    row[x * 3 + k] = g[o0 + x * 4 + k] * (1 - fy) + g[o1 + x * 4 + k] * fy;
            int i = y * w * 4;
            for (int x = 0; x < w; x++, i += 4)
            {
                int a = xi[x] * 3, b = Math.Min(xi[x] + 1, grid.W - 1) * 3;
                float f = xf[x];
                for (int k = 0; k < 3; k++)
                {
                    double bg = Math.Round(row[a + k] * (1 - f) + row[b + k] * f);
                    d[i + k] = Js.Byte(d[i + k] * 255.0 / Math.Max(bg, 24));
                }
            }
            return row;
        }, _ => { });
    }

    private static (int I, float F) GridPos(int p, int size, int grid)
    {
        double g = Math.Clamp((p + 0.5) * grid / size - 0.5, 0, grid - 1);
        int i = (int)g;
        return (i, (float)(g - i));
    }

    private static byte[] MaxFilter(byte[] d, int w, int h, int r)
    {
        var tmp = new byte[d.Length];
        var res = new byte[d.Length];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                for (int c = 0; c < 3; c++)
                {
                    byte m = 0;
                    for (int k = Math.Max(0, x - r); k <= Math.Min(w - 1, x + r); k++) m = Math.Max(m, d[(y * w + k) * 4 + c]);
                    tmp[(y * w + x) * 4 + c] = m;
                }
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                for (int c = 0; c < 3; c++)
                {
                    byte m = 0;
                    for (int k = Math.Max(0, y - r); k <= Math.Min(h - 1, y + r); k++) m = Math.Max(m, tmp[(k * w + x) * 4 + c]);
                    res[(y * w + x) * 4 + c] = m;
                }
        return res;
    }

    /// <summary>The average of a square around each pixel (edges repeat). Alpha is left at 0.</summary>
    internal static byte[] BoxBlur(byte[] src, int w, int h, int r)
    {
        var tmp = new byte[src.Length];
        var res = new byte[src.Length];
        int win = 2 * r + 1;
        // Every possible sum's rounded average, instead of a division per pixel.
        var avg = new byte[255 * win + 1];
        for (int i = 0; i < avg.Length; i++) avg[i] = Js.Byte((double)i / win);
        Parallel.For(0, h, y =>
        {
            int row = y * w;
            for (int c = 0; c < 3; c++)
            {
                int sum = 0;
                for (int k = -r; k <= r; k++) sum += src[(row + Math.Clamp(k, 0, w - 1)) * 4 + c];
                for (int x = 0; x < w; x++)
                {
                    tmp[(row + x) * 4 + c] = avg[sum];
                    sum += src[(row + Math.Min(w - 1, x + r + 1)) * 4 + c] - src[(row + Math.Max(0, x - r)) * 4 + c];
                }
            }
        });
        // Down the columns, in strips, row by row: much kinder to the memory cache.
        const int strip = 256;
        Parallel.For(0, (w + strip - 1) / strip, s =>
        {
            int x0 = s * strip, n = (Math.Min(w, x0 + strip) - x0) * 4;
            var sums = new int[n];
            for (int k = -r; k <= r; k++)
            {
                int o = (Math.Clamp(k, 0, h - 1) * w + x0) * 4;
                for (int i = 0; i < n; i++) sums[i] += tmp[o + i];
            }
            for (int y = 0; y < h; y++)
            {
                int o = (y * w + x0) * 4;
                int add = (Math.Min(h - 1, y + r + 1) * w + x0) * 4, sub = (Math.Max(0, y - r) * w + x0) * 4;
                for (int i = 0; i < n; i++)
                {
                    res[o + i] = avg[sums[i]];
                    sums[i] += tmp[add + i] - tmp[sub + i];
                }
            }
        });
        return res;
    }
}
