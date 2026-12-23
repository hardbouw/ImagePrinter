using System.Globalization;
using System.Text;

namespace ImagePrinter.Core;

/// <summary>
/// A small PDF writer: every page is one full-page JPEG, so the PDF looks exactly like the preview.
/// Writes the same bytes as pdfwriter.js, but page by page, so long documents don't fill the memory.
/// </summary>
public sealed class PdfWriter
{
    private const int FirstPage = 4; // 1 catalog, 2 page tree, 3 info, then 3 objects per page
    private readonly Stream _out;
    private readonly long[] _offsets;
    private readonly int _pages;
    private long _pos;
    private int _written;

    public PdfWriter(Stream output, int pages, string title = "ImagePrinter")
    {
        _out = output;
        _pages = pages;
        _offsets = new long[FirstPage + pages * 3];
        Put("%PDF-1.4\n");
        Put([0x25, 0xe2, 0xe3, 0xcf, 0xd3, 0x0a]); // marks the file as binary
        Obj(1, "<< /Type /Catalog /Pages 2 0 R >>");
        Obj(2, $"<< /Type /Pages /Kids [{string.Join(' ', Enumerable.Range(0, pages).Select(i => $"{FirstPage + i * 3} 0 R"))}] /Count {pages} >>");
        var t = new StringBuilder();
        foreach (char c in title)
        {
            if (c is '\\' or '(' or ')') t.Append('\\');
            if (c is >= ' ' and <= '~') t.Append(c);
        }
        Obj(3, $"<< /Producer (ImagePrinter) /Title ({t}) >>");
    }

    public void AddPage(double wMm, double hMm, int pxW, int pxH, byte[] jpeg)
    {
        if (_written == _pages) throw new InvalidOperationException("Too many pages.");
        int page = FirstPage + _written++ * 3, content = page + 1, image = page + 2;
        string w = Num(wMm * 72 / 25.4), h = Num(hMm * 72 / 25.4);
        Obj(page, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {w} {h}] /Resources << /XObject << /Im0 {image} 0 R >> >> /Contents {content} 0 R >>");
        string draw = $"q {w} 0 0 {h} 0 0 cm /Im0 Do Q";
        Obj(content, $"<< /Length {draw.Length} >>\nstream\n{draw}\nendstream");
        _offsets[image] = _pos;
        Put($"{image} 0 obj\n<< /Type /XObject /Subtype /Image /Width {pxW} /Height {pxH} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {jpeg.Length} >>\nstream\n");
        Put(jpeg);
        Put("\nendstream\nendobj\n");
    }

    /// <summary>Writes the index at the end. The file is not a PDF without it.</summary>
    public void Finish()
    {
        if (_written != _pages) throw new InvalidOperationException("Pages are missing.");
        long xref = _pos;
        var sb = new StringBuilder($"xref\n0 {_offsets.Length}\n0000000000 65535 f \n");
        for (int id = 1; id < _offsets.Length; id++) sb.Append(CultureInfo.InvariantCulture, $"{_offsets[id]:D10} 00000 n \n");
        sb.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {_offsets.Length} /Root 1 0 R /Info 3 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        Put(sb.ToString());
        _out.Flush();
    }

    private static string Num(double n) => (Math.Floor(n * 1000 + 0.5) / 1000).ToString(CultureInfo.InvariantCulture);

    private void Obj(int id, string body)
    {
        _offsets[id] = _pos;
        Put($"{id} 0 obj\n{body}\nendobj\n");
    }

    private void Put(string s) => Put(Encoding.Latin1.GetBytes(s));
    private void Put(byte[] b) { _out.Write(b); _pos += b.Length; }
}
