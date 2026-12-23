using System.IO.Compression;
using System.Text.Json;
using ImagePrinter.Core;
using Xunit;
using Xunit.Abstractions;

namespace ImagePrinter.Tests;

/// <summary>Compares with what the web version did in Chrome (tools/make-golden.mjs).</summary>
public class WebTests(ITestOutputHelper log)
{
    private static readonly JsonElement Web = Load();
    private static readonly Dictionary<string, Raster> Pics = Web.GetProperty("pics").EnumerateObject().ToDictionary(p => p.Name, p => Pixels(p.Value, p.Name == "logo"));

    private static JsonElement Load()
    {
        using var s = new GZipStream(typeof(WebTests).Assembly.GetManifestResourceStream("web.json.gz")!, CompressionMode.Decompress);
        return JsonDocument.Parse(s).RootElement;
    }

    private static Raster Pixels(JsonElement e, bool alpha = false)
    {
        var px = e.GetProperty("rgba").GetBytesFromBase64();
        for (int i = 0; i < px.Length; i += 4) (px[i], px[i + 2]) = (px[i + 2], px[i]);
        return new Raster(I(e, "w"), I(e, "h"), px, alpha);
    }

    private static double D(JsonElement e, string n) => e.GetProperty(n).GetDouble();
    private static int I(JsonElement e, string n) => (int)D(e, n);
    private static bool Bool(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.True;
    private static Box B(JsonElement e) => new(D(e, "x"), D(e, "y"), D(e, "w"), D(e, "h"));

    private static Adjustments Adj(JsonElement e)
    {
        int N(string n) => e.TryGetProperty(n, out var v) ? v.GetInt32() : 0;
        return new() { Brightness = N("brightness"), Contrast = N("contrast"), Saturation = N("saturation"), Sharpness = N("sharpness"), ColorFix = Bool(e, "colorFix"), Trim = Bool(e, "trim") };
    }

    private static PageSettings Settings(JsonElement s) => new()
    {
        Paper = s.GetProperty("paper").GetString()!, Landscape = s.GetProperty("orient").GetString() == "landscape",
        Cols = I(s, "cols"), Rows = I(s, "rows"), Margin = D(s, "margin"), Gap = D(s, "gap"), Fill = s.GetProperty("fit").GetString() == "cover",
        AutoRotate = Bool(s, "autoRotate"), Zoom = I(s, "zoom"), Grayscale = Bool(s, "grayscale"), Enhance = Bool(s, "enhance"),
        CutLines = Bool(s, "cutLines"), Captions = Bool(s, "captions"), PageNumbers = Bool(s, "pageNumbers"), Dpi = I(s, "dpi"),
    };

    private static List<Item> Shapes() => Web.GetProperty("shapes").EnumerateArray().Select(e => new Item
    {
        Name = "x", W = I(e, "w"), H = I(e, "h"), ManualRot = Bool(e, "manualRot"), Rot = I(e, "rot"), Adj = Adj(e.GetProperty("adj")),
        Stats = e.GetProperty("crop").ValueKind == JsonValueKind.Null ? null : new ImageStats(B(e.GetProperty("crop")), false, 0, 0, 0, 0),
    }).ToList();

    private static void Near(Box want, Box got)
    {
        Assert.Equal(want.X, got.X, 9); Assert.Equal(want.Y, got.Y, 9);
        Assert.Equal(want.W, got.W, 9); Assert.Equal(want.H, got.H, 9);
    }

    /// <summary>Average and worst-percentile difference per colour value.</summary>
    private void Compare(string what, Raster want, Raster got, double maxMean, int maxP99)
    {
        Assert.Equal((want.W, want.H), (got.W, got.H));
        var hist = new long[256];
        for (int i = 0; i < want.W * want.H * 4; i++)
            if (i % 4 != 3 && want.Px[i | 3] > 0) hist[Math.Abs(want.Px[i] - got.Px[i])]++;
        long n = hist.Sum(), acc = 0;
        double mean = hist.Select((c, v) => (double)c * v).Sum() / n;
        int p99 = 0;
        while ((acc += hist[p99]) < n * 0.99) p99++;
        log.WriteLine($"{what}: mean difference {mean:0.00}, 99% within {p99} (of 255)");
        Assert.True(mean <= maxMean && p99 <= maxP99, $"{what}: mean {mean:0.00}, 99% within {p99}");
    }

    [Fact]
    public void Cells_and_rotation_match()
    {
        var shapes = Shapes();
        int n = 0;
        foreach (var e in Web.GetProperty("layout").EnumerateArray())
        {
            var s = Settings(e.GetProperty("s"));
            var cells = Layout.Cells(s);
            Near(B(e.GetProperty("first")), cells[0]);
            Near(B(e.GetProperty("last")), cells[^1]);
            var area = Layout.ImageArea(cells[0], s);
            Near(B(e.GetProperty("area")), area);
            Assert.Equal(e.GetProperty("rots").EnumerateArray().Select(r => r.GetInt32()), shapes.Select(i => Layout.EffectiveRot(i, area, s)));
            n++;
        }
        Assert.Equal(120, n);
    }

    [Fact]
    public void All_on_one_page_picks_the_same_grid()
    {
        var shapes = Shapes();
        foreach (var e in Web.GetProperty("autoGrid").EnumerateArray())
        {
            var s = Settings(e.GetProperty("s"));
            Layout.ApplyAutoGrid(s, e.GetProperty("mix").EnumerateArray().Select(i => shapes[i.GetInt32()]).ToList());
            Assert.Equal((e.GetProperty("orient").GetString() == "landscape", I(e, "cols"), I(e, "rows")), (s.Landscape, s.Cols, s.Rows));
        }
    }

    [Fact]
    public void Measuring_and_Auto_match()
    {
        foreach (var (name, pic) in Pics)
        {
            var e = Web.GetProperty("analyze").GetProperty(name);
            var st = Adjust.Analyze(pic);
            log.WriteLine($"{name}: {st}  web: {e}");
            if (e.GetProperty("crop").ValueKind == JsonValueKind.Null) Assert.Null(st.Crop);
            else Near(B(e.GetProperty("crop")), st.Crop!.Value);
            Assert.Equal(Bool(e, "docLike"), st.DocLike);
            Assert.Equal((I(e.GetProperty("raw"), "lo"), I(e.GetProperty("raw"), "hi")), (st.RawLo, st.RawHi));
            // Whitening starts from a small copy, which Chrome scales slightly differently.
            Assert.InRange(st.NormLo - I(e.GetProperty("norm"), "lo"), -4, 4);
            Assert.InRange(st.NormHi - I(e.GetProperty("norm"), "hi"), -4, 4);
            var want = Adj(Web.GetProperty("auto").GetProperty(name));
            var got = Adjust.AutoValues(st);
            Assert.InRange(got.Brightness - want.Brightness, -4, 4);
            Assert.InRange(got.Contrast - want.Contrast, -4, 4);
            Assert.Equal((want.Saturation, want.Sharpness, want.ColorFix), (got.Saturation, got.Sharpness, got.ColorFix));
        }
        // Both kinds of picture must be in the test.
        Assert.False(Adjust.Analyze(Pics["photo"]).DocLike);
        Assert.True(Adjust.Analyze(Pics["document"]).DocLike);
    }

    [Fact]
    public void Adjusted_pixels_match()
    {
        foreach (var e in Web.GetProperty("process").EnumerateArray())
        {
            string pic = e.GetProperty("pic").GetString()!;
            var adj = Adj(e.GetProperty("adj"));
            var got = Adjust.Process(Pics[pic], adj, D(e, "scale"));
            // Chrome keeps colours premultiplied, so see-through pixels lose a little there.
            bool exact = !adj.ColorFix && pic != "logo";
            Compare($"{pic} {adj}", Pixels(e), got, exact ? 0 : 3, exact ? 0 : 12);
        }
    }

    private sealed class Mem(Raster img) : IImageSource { public Raster Load(double scale) => img; }

    [Fact]
    public void Whole_pages_match()
    {
        foreach (var e in Web.GetProperty("pages").EnumerateArray())
        {
            var session = new Session(Settings(e.GetProperty("s")));
            foreach (var i in e.GetProperty("items").EnumerateArray())
            {
                string name = i.GetProperty("name").GetString()!;
                var pic = Pics[name];
                session.Add(new Item
                {
                    Name = name, W = pic.W, H = pic.H, Preview = pic, Stats = Adjust.Analyze(pic), Source = new Mem(pic), Adj = Adj(i.GetProperty("adj")),
                    Rot = I(i, "rot"), ManualRot = Bool(i, "manualRot"), Zoom = D(i, "zoom"), PanX = D(i, "panX"), PanY = D(i, "panY"), Copies = I(i, "copies"),
                });
            }
            var page = new PageRenderer(session, null).Render(0, I(e, "dpi"));
            var want = Pixels(e);
            string label = e.GetProperty("label").GetString()!;
            if (Environment.GetEnvironmentVariable("PAGES_OUT") is { Length: > 0 } dir) { Ppm(Path.Combine(dir, label + "-web.ppm"), want); Ppm(Path.Combine(dir, label + "-windows.ppm"), page); }
            Compare("page " + label, want, page, 2, 48);
        }
    }

    private static void Ppm(string file, Raster r)
    {
        using var f = File.Create(file);
        f.Write(System.Text.Encoding.ASCII.GetBytes($"P6 {r.W} {r.H} 255\n"));
        for (int i = 0; i < r.Px.Length; i += 4) f.Write([r.Px[i + 2], r.Px[i + 1], r.Px[i]]);
    }

    [Fact]
    public void Pdf_is_the_same_byte_for_byte()
    {
        var ms = new MemoryStream();
        var w = new PdfWriter(ms, 2, "prints (1) \\ é");
        w.AddPage(210, 297, 100, 200, [255, 216, 1, 2, 3, 255, 217]);
        w.AddPage(355.6, 215.9, 101, 201, Enumerable.Range(0, 1000).Select(i => (byte)i).ToArray());
        w.Finish();
        Assert.Equal(Web.GetProperty("pdf").GetBytesFromBase64(), ms.ToArray());
    }

    [Fact]
    public void Names_sort_the_same()
    {
        var n = Web.GetProperty("names");
        Assert.Equal(n.GetProperty("sorted").EnumerateArray().Select(x => x.GetString()), Session.SortByName(n.GetProperty("given").EnumerateArray().Select(x => x.GetString()!), x => x));
    }
}
