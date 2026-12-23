using System.Numerics;

namespace ImagePrinter.Core;

/// <summary>
/// High-quality scaling: every source pixel that falls under a target pixel counts (cubic filter,
/// widened when making smaller), so small text stays readable. Quarter turns are done on the way.
/// </summary>
public static class Resample
{
    private const int Fix = 64; // pass 1 keeps 6 extra bits (and may go below 0) in a short

    /// <summary>For a run of target pixels: which source pixels count, and how much.</summary>
    private sealed class Weights
    {
        public required int[] First;
        public required float[] W; // Taps per target pixel
        public required int Taps;

        /// <param name="count">Target pixels.</param>
        /// <param name="pos0">The source position under the first target pixel's centre.</param>
        /// <param name="step">Source pixels per target pixel; negative when mirrored.</param>
        /// <param name="lo">First usable source pixel.</param>
        /// <param name="hi">Last usable source pixel.</param>
        /// <param name="plain">The plain average of what is under the target pixel: never brighter or darker than the source.</param>
        public static Weights Make(int count, double pos0, double step, int lo, int hi, bool plain)
        {
            double scale = Math.Max(1, Math.Abs(step)), support = plain ? scale / 2 + 0.5 : 2 * scale;
            int taps = Math.Min(hi - lo + 1, (int)Math.Ceiling(support * 2) + 1);
            var first = new int[count];
            var w = new float[count * taps];
            Span<double> t = taps <= 256 ? stackalloc double[taps] : new double[taps];
            for (int i = 0; i < count; i++)
            {
                double c = pos0 + i * step; // centre of source pixel p is p + 0.5
                int f = Math.Clamp((int)Math.Ceiling(c - support - 0.5), lo, hi - taps + 1);
                double sum = 0;
                for (int k = 0; k < taps; k++) sum += t[k] = plain ? Math.Max(0, Math.Min(f + k + 1, c + scale / 2) - Math.Max(f + k, c - scale / 2)) : Cubic((f + k + 0.5 - c) / scale);
                first[i] = f;
                if (Math.Abs(sum) < 1e-6) { t.Clear(); t[Math.Clamp((int)Math.Floor(c) - f, 0, taps - 1)] = sum = 1; }
                for (int k = 0; k < taps; k++) w[i * taps + k] = (float)(t[k] / sum);
            }
            return new Weights { First = first, W = w, Taps = taps };
        }

        private static double Cubic(double x) // Catmull-Rom
        {
            x = Math.Abs(x);
            return x < 1 ? (1.5 * x - 2.5) * x * x + 1 : x < 2 ? ((-0.5 * x + 2.5) * x - 4) * x + 2 : 0;
        }
    }

    public static Raster ToSize(Raster src, int w, int h, bool plain = false)
    {
        if (w == src.W && h == src.H) return src;
        var dst = new Raster(w, h, hasAlpha: src.HasAlpha);
        Run(src, new Box(0, 0, 1, 1), new Box(0, 0, w, h), 0, 0, 0, w, h, (x, y, r, g, b, a) =>
        {
            int i = (y * w + x) * 4;
            var d = dst.Px;
            if (a >= 254.5f) { d[i] = B(b); d[i + 1] = B(g); d[i + 2] = B(r); d[i + 3] = 255; }
            else if (a > 0.5f)
            {
                float k = 255 / a;
                d[i] = B(b * k); d[i + 1] = B(g * k); d[i + 2] = B(r * k); d[i + 3] = B(a);
            }
        }, plain);
        return dst;
    }

    /// <summary>
    /// Draws the part <paramref name="part"/> (fractions) of an image onto a page, turned by
    /// <paramref name="rot"/> (0, 90, 180 or 270 clockwise), filling <paramref name="outline"/>
    /// and cut off at <paramref name="clip"/> (both in page pixels). Edges are smooth.
    /// </summary>
    public static void Draw(Raster page, Raster src, Box part, Box outline, int rot, Box clip, bool gray, bool enhance)
    {
        double left = Math.Max(outline.X, clip.X), top = Math.Max(outline.Y, clip.Y);
        double right = Math.Min(outline.X + outline.W, clip.X + clip.W), bottom = Math.Min(outline.Y + outline.H, clip.Y + clip.H);
        left = Math.Max(0, left); top = Math.Max(0, top);
        right = Math.Min(page.W, right); bottom = Math.Min(page.H, bottom);
        if (right - left < 1e-6 || bottom - top < 1e-6) return;
        int x0 = (int)Math.Floor(left), y0 = (int)Math.Floor(top);
        int x1 = (int)Math.Ceiling(right - 1e-9), y1 = (int)Math.Ceiling(bottom - 1e-9);
        // How much of each edge pixel is covered.
        float Cover(int p, double lo, double hi) => (float)Math.Clamp(Math.Min(p + 1, hi) - Math.Max(p, lo), 0, 1);
        var cx = new float[x1 - x0];
        var cy = new float[y1 - y0];
        for (int x = x0; x < x1; x++) cx[x - x0] = Cover(x, left, right);
        for (int y = y0; y < y1; y++) cy[y - y0] = Cover(y, top, bottom);
        var d = page.Px;
        Run(src, part, outline, rot, x0, y0, x1 - x0, y1 - y0, (x, y, r, g, b, a) =>
        {
            float cover = cx[x] * cy[y], alpha = Math.Clamp(a, 0, 255) / 255 * cover;
            if (alpha <= 0) return;
            if (gray || enhance)
            {
                float k = a >= 254.5f ? 1 : 255 / a;
                r = g = b = Adjust.PrintGrey(B(r * k), B(g * k), B(b * k), enhance) / k;
            }
            int i = ((y + y0) * page.W + x + x0) * 4;
            d[i] = B(b * cover + d[i] * (1 - alpha));
            d[i + 1] = B(g * cover + d[i + 1] * (1 - alpha));
            d[i + 2] = B(r * cover + d[i + 2] * (1 - alpha));
        });
    }

    private static byte B(float v) => v <= 0 ? (byte)0 : v >= 255 ? (byte)255 : (byte)(v + 0.5f);

    /// <summary>Receives one target pixel; colours are premultiplied, 0..255.</summary>
    private delegate void Put(int x, int y, float r, float g, float b, float a);

    private static unsafe void Run(Raster src, Box part, Box outline, int rot, int x0, int y0, int w, int h, Put put, bool plain = false)
    {
        double sx = part.X * src.W, sy = part.Y * src.H, sw = part.W * src.W, sh = part.H * src.H;
        int loX = Math.Clamp((int)Math.Floor(sx + 1e-6), 0, src.W - 1), hiX = Math.Clamp((int)Math.Ceiling(sx + sw - 1e-6) - 1, loX, src.W - 1);
        int loY = Math.Clamp((int)Math.Floor(sy + 1e-6), 0, src.H - 1), hiY = Math.Clamp((int)Math.Ceiling(sy + sh - 1e-6) - 1, loY, src.H - 1);
        rot = (rot % 360 + 360) % 360;
        bool turned = rot % 180 != 0;

        // Along a target axis: the source position under target pixel p0's centre, and the step per pixel.
        static (double Pos, double Step) Axis(int p0, double from, double size, double srcFrom, double srcSize, bool mirrored)
        {
            double t = (p0 + 0.5 - from) / size, k = srcSize / size;
            return mirrored ? (srcFrom + srcSize - t * srcSize, -k) : (srcFrom + t * srcSize, k);
        }
        Weights alongX, alongY; // alongX: weights over source columns, alongY: over source rows
        if (!turned)
        {
            var ax = Axis(x0, outline.X, outline.W, sx, sw, rot == 180);
            var ay = Axis(y0, outline.Y, outline.H, sy, sh, rot == 180);
            alongX = Weights.Make(w, ax.Pos, ax.Step, loX, hiX, plain);
            alongY = Weights.Make(h, ay.Pos, ay.Step, loY, hiY, plain);
        }
        else
        {
            // 90° clockwise: the source's x runs down the page and its y runs from right to left.
            var ax = Axis(y0, outline.Y, outline.H, sx, sw, rot == 270);
            var ay = Axis(x0, outline.X, outline.W, sy, sh, rot == 90);
            alongX = Weights.Make(h, ax.Pos, ax.Step, loX, hiX, plain);
            alongY = Weights.Make(w, ay.Pos, ay.Step, loY, hiY, plain);
        }

        int nA = alongX.First.Length, nB = alongY.First.Length;
        int rowLo = alongY.First.Min(), rowHi = alongY.First.Max() + alongY.Taps - 1;
        bool alpha = src.HasAlpha;

        // Pass 1: every needed source row, scaled along its length. Pass 2: rows combined.
        // In bands, so a huge photo needs little memory.
        int band = Math.Max(16, Math.Min(nB, (int)(48_000_000L / Math.Max(1, (long)nA * 8 * Math.Max(1, (rowHi - rowLo + 1) / nB + 1)))));
        for (int b0 = 0; b0 < nB; b0 += band)
        {
            int b1 = Math.Min(nB, b0 + band);
            int r0 = int.MaxValue, r1 = 0;
            for (int i = b0; i < b1; i++)
            {
                r0 = Math.Min(r0, alongY.First[i]);
                r1 = Math.Max(r1, alongY.First[i] + alongY.Taps);
            }
            var tmp = new short[(long)(r1 - r0) * nA * 4];
            Parallel.For(r0, r1, y =>
            {
                fixed (byte* p0 = &src.Px[(long)y * src.W * 4])
                fixed (short* t0 = &tmp[(long)(y - r0) * nA * 4])
                fixed (float* w0 = alongX.W)
                {
                    int taps = alongX.Taps;
                    short* t = t0;
                    for (int i = 0; i < nA; i++, t += 4)
                    {
                        byte* p = p0 + alongX.First[i] * 4;
                        float* q = w0 + i * taps;
                        float b = 0, g = 0, r = 0, a = 255;
                        if (!alpha)
                        {
                            for (int k = 0; k < taps; k++, p += 4)
                            {
                                float f = q[k];
                                b += p[0] * f; g += p[1] * f; r += p[2] * f;
                            }
                        }
                        else
                        {
                            a = 0;
                            for (int k = 0; k < taps; k++, p += 4)
                            {
                                float f = q[k], m = f * p[3] / 255f;
                                b += p[0] * m; g += p[1] * m; r += p[2] * m; a += p[3] * f;
                            }
                        }
                        t[0] = (short)(b * Fix); t[1] = (short)(g * Fix); t[2] = (short)(r * Fix); t[3] = (short)(a * Fix);
                    }
                }
            });
            Parallel.For(b0, b1, () => new float[nA * 4], (j, _, acc) =>
            {
                Array.Clear(acc);
                int taps = alongY.Taps, first = alongY.First[j] - r0;
                for (int k = 0; k < taps; k++)
                {
                    float f = alongY.W[j * taps + k] / Fix;
                    if (f == 0) continue;
                    var row = tmp.AsSpan((first + k) * nA * 4, nA * 4);
                    var dst = acc.AsSpan(0, row.Length);
                    int i = 0, n = Vector<short>.Count;
                    for (; i <= dst.Length - n; i += n)
                    {
                        Vector.Widen(new Vector<short>(row[i..]), out var lo, out var hi);
                        (new Vector<float>(dst[i..]) + Vector.ConvertToSingle(lo) * f).CopyTo(dst[i..]);
                        (new Vector<float>(dst[(i + n / 2)..]) + Vector.ConvertToSingle(hi) * f).CopyTo(dst[(i + n / 2)..]);
                    }
                    for (; i < dst.Length; i++) dst[i] += row[i] * f;
                }
                for (int i = 0; i < nA; i++)
                {
                    int o = i * 4;
                    if (turned) put(j, i, acc[o + 2], acc[o + 1], acc[o], acc[o + 3]);
                    else put(i, j, acc[o + 2], acc[o + 1], acc[o], acc[o + 3]);
                }
                return acc;
            }, _ => { });
        }
    }
}
