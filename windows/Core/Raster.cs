namespace ImagePrinter.Core;

/// <summary>Pixels in memory: 8-bit B, G, R, A, not premultiplied, no padding between rows.</summary>
public sealed class Raster
{
    public int W { get; }
    public int H { get; }
    public byte[] Px { get; }
    /// <summary>True when some pixels may be see-through.</summary>
    public bool HasAlpha { get; }
    public int Stride => W * 4;

    public Raster(int w, int h, byte[]? px = null, bool hasAlpha = false)
    {
        if (w < 1 || h < 1) throw new ArgumentException("An image needs a size.");
        W = w;
        H = h;
        HasAlpha = hasAlpha;
        Px = px ?? new byte[checked(w * h * 4)];
        if (Px.Length < checked(w * h * 4)) throw new ArgumentException("Too few pixels.");
    }
}

/// <summary>Rounding as in JavaScript, so both versions of the app give the same numbers.</summary>
public static class Js
{
    public static int Round(double v) => (int)Math.Floor(v + 0.5);

    /// <summary>A number stored in a Uint8ClampedArray: clamped, halves go to the even number.</summary>
    public static byte Byte(double v) => v <= 0 ? (byte)0 : v >= 255 ? (byte)255 : (byte)Math.Round(v, MidpointRounding.ToEven);
}
