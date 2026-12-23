using System.IO;
using System.Runtime.InteropServices;
using ImagePrinter.Core;

namespace ImagePrinter;

/// <summary>A PDF that is kept open, so its pages can be drawn again at print quality.</summary>
public sealed unsafe class PdfFile
{
    // PDFium does one thing at a time.
    private static readonly Lock Gate = new();
    private static bool _ready;

    private readonly nint _doc;
    private readonly nint _form, _formInfo; // only for a PDF with form fields
    private GCHandle _bytes; // PDFium reads from this memory as long as the PDF is open
    public int PageCount { get; }

    public PdfFile(byte[] data)
    {
        _bytes = GCHandle.Alloc(data, GCHandleType.Pinned);
        lock (Gate)
        {
            if (!_ready) { FPDF_InitLibrary(); _ready = true; }
            _doc = FPDF_LoadMemDocument64(_bytes.AddrOfPinnedObject(), (nuint)data.Length, 0);
            if (_doc == 0)
            {
                uint why = FPDF_GetLastError();
                throw new InvalidDataException(why switch { 4 or 5 => "password-protected", 3 => "not a valid PDF", _ => "unreadable" });
            }
            PageCount = FPDF_GetPageCount(_doc);
            if (FPDF_GetFormType(_doc) == 0) return;
            // FPDF_FORMFILLINFO: its version, then callbacks for typing in the form. Nothing is typed here, so all stay empty.
            _formInfo = (nint)NativeMemory.AllocZeroed(1024);
            *(int*)_formInfo = 1;
            _form = FPDFDOC_InitFormFillEnvironment(_doc, _formInfo);
            if (_form != 0) FPDF_SetFormFieldHighlightAlpha(_form, 0);
        }
    }

    ~PdfFile()
    {
        if (_doc != 0)
            lock (Gate)
            {
                if (_form != 0) FPDFDOC_ExitFormFillEnvironment(_form);
                FPDF_CloseDocument(_doc);
            }
        NativeMemory.Free((void*)_formInfo);
        if (_bytes.IsAllocated) _bytes.Free();
    }

    /// <summary>The page's size in points, as it is shown.</summary>
    public (double W, double H) PageSize(int index)
    {
        lock (Gate)
        {
            nint page = Open(index);
            try { return (FPDF_GetPageWidthF(page), FPDF_GetPageHeightF(page)); }
            finally { FPDF_ClosePage(page); }
        }
    }

    public Raster Render(int index, int w, int h)
    {
        var img = new Raster(w, h);
        lock (Gate)
        {
            nint page = Open(index);
            try
            {
                fixed (byte* p = img.Px)
                {
                    nint bmp = FPDFBitmap_CreateEx(w, h, 3 /* BGRx */, p, img.Stride);
                    if (bmp == 0) throw new InvalidDataException("the page is too large");
                    FPDFBitmap_FillRect(bmp, 0, 0, w, h, 0xFFFFFFFF);
                    FPDF_RenderPageBitmap(bmp, page, 0, 0, w, h, 0, AsPrinted);
                    if (_form != 0)
                    {
                        FORM_OnAfterLoadPage(page, _form);
                        FPDF_FFLDraw(_form, bmp, page, 0, 0, w, h, 0, AsPrinted); // what is filled in
                        FORM_OnBeforeClosePage(page, _form);
                    }
                    FPDFBitmap_Destroy(bmp);
                }
            }
            finally { FPDF_ClosePage(page); }
        }
        GC.KeepAlive(this);
        for (int i = 3; i < img.Px.Length; i += 4) img.Px[i] = 255;
        return img;
    }

    private nint Open(int index)
    {
        nint page = FPDF_LoadPage(_doc, index);
        return page != 0 ? page : throw new InvalidDataException($"page {index + 1} is damaged");
    }

    private const int AsPrinted = 0x01 | 0x800; // with notes, as on paper

    private const string Dll = "pdfium";
    [DllImport(Dll)] private static extern void FPDF_InitLibrary();
    [DllImport(Dll)] private static extern nint FPDF_LoadMemDocument64(nint data, nuint size, nint password);
    [DllImport(Dll)] private static extern uint FPDF_GetLastError();
    [DllImport(Dll)] private static extern void FPDF_CloseDocument(nint doc);
    [DllImport(Dll)] private static extern int FPDF_GetPageCount(nint doc);
    [DllImport(Dll)] private static extern nint FPDF_LoadPage(nint doc, int index);
    [DllImport(Dll)] private static extern void FPDF_ClosePage(nint page);
    [DllImport(Dll)] private static extern float FPDF_GetPageWidthF(nint page);
    [DllImport(Dll)] private static extern float FPDF_GetPageHeightF(nint page);
    [DllImport(Dll)] private static extern nint FPDFBitmap_CreateEx(int w, int h, int format, byte* first, int stride);
    [DllImport(Dll)] private static extern int FPDFBitmap_FillRect(nint bmp, int x, int y, int w, int h, uint argb);
    [DllImport(Dll)] private static extern void FPDFBitmap_Destroy(nint bmp);
    [DllImport(Dll)] private static extern int FPDF_GetFormType(nint doc);
    [DllImport(Dll)] private static extern nint FPDFDOC_InitFormFillEnvironment(nint doc, nint info);
    [DllImport(Dll)] private static extern void FPDFDOC_ExitFormFillEnvironment(nint form);
    [DllImport(Dll)] private static extern void FPDF_SetFormFieldHighlightAlpha(nint form, byte alpha);
    [DllImport(Dll)] private static extern void FORM_OnAfterLoadPage(nint page, nint form);
    [DllImport(Dll)] private static extern void FORM_OnBeforeClosePage(nint page, nint form);
    [DllImport(Dll)] private static extern void FPDF_FFLDraw(nint form, nint bmp, nint page, int x, int y, int w, int h, int rotate, int flags);
    [DllImport(Dll)] private static extern void FPDF_RenderPageBitmap(nint bmp, nint page, int x, int y, int w, int h, int rotate, int flags);
}
