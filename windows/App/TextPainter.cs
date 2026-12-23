using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ImagePrinter.Core;

namespace ImagePrinter;

/// <summary>Draws file names and page numbers with Windows' own font, for the preview and for finished pages.</summary>
public sealed class TextPainter : ITextPainter
{
    private static readonly Typeface Face = new("Segoe UI");

    public static FormattedText Format(string text, double size, double maxWidth, Brush ink) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, size, ink, 1)
        {
            MaxTextWidth = Math.Max(1, maxWidth), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis,
        };

    public TextMask? Render(string text, double fontPx, double maxWidth)
    {
        var t = Format(text, fontPx, maxWidth, Brushes.Black);
        int w = (int)Math.Ceiling(t.WidthIncludingTrailingWhitespace) + 2, h = (int)Math.Ceiling(t.Height);
        if (w < 1 || h < 1) return null;
        var v = new DrawingVisual();
        using (var dc = v.RenderOpen()) dc.DrawText(t, new Point(1, 0));
        var b = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        b.Render(v);
        var px = new byte[w * h * 4];
        b.CopyPixels(px, w * 4, 0);
        var cover = new byte[w * h];
        for (int i = 0; i < cover.Length; i++) cover[i] = px[i * 4 + 3];
        return new TextMask(w, h, cover);
    }
}
