using ImagePrinter.Core;
using Xunit;

namespace ImagePrinter.Tests;

public class SessionTests
{
    private static Session Make(int n)
    {
        var s = new Session();
        for (int i = 1; i <= n; i++) s.Add(new Item { Name = $"p{i}", W = 100, H = 200 });
        return s;
    }

    private static string Order(Session s) => string.Join(' ', s.Items.Select(i => i.Id));
    private static string Sel(Session s) => string.Join(' ', s.SelectedItems.Select(i => i.Id)) + $"/{s.Primary}";

    [Fact]
    public void Clicking_selects()
    {
        var s = Make(6);
        s.Click(2, false, false); Assert.Equal("2/2", Sel(s));
        s.Click(5, true, false); Assert.Equal("2 5/5", Sel(s));
        s.Click(3, false, true); Assert.Equal("3 4 5/5", Sel(s));
        s.Click(1, false, true); Assert.Equal("1 2 3 4 5/5", Sel(s));
        s.Click(5, true, false); Assert.Equal("1 2 3 4/4", Sel(s));
        s.SelectAll(); Assert.Equal("1 2 3 4 5 6/4", Sel(s));
        s.SelectNone(); Assert.Equal("/0", Sel(s));
        s.Click(3, false, true); Assert.Equal("3/3", Sel(s)); // Shift with nothing selected
    }

    [Fact]
    public void Moving_keeps_the_selection_together()
    {
        var s = Make(6);
        s.Select([2, 4]);
        s.MoveUp(); Assert.Equal("2 1 4 3 5 6", Order(s));
        s.MoveUp(); Assert.Equal("2 4 1 3 5 6", Order(s));
        s.MoveUp(); Assert.Equal("2 4 1 3 5 6", Order(s));
        s.MoveDown(); Assert.Equal("1 2 4 3 5 6", Order(s));
        s.MoveLast(); Assert.Equal("1 3 5 6 2 4", Order(s));
        s.MoveFirst(); Assert.Equal("2 4 1 3 5 6", Order(s));
        s.MoveTo(3); Assert.Equal("1 3 2 4 5 6", Order(s));
        s.MoveTo(99); Assert.Equal("1 3 5 6 2 4", Order(s));
        s.Reverse(); Assert.Equal("4 2 6 5 3 1", Order(s));
        s.Sort(); Assert.Equal("1 2 3 4 5 6", Order(s));
    }

    [Fact]
    public void Dragging_in_the_list()
    {
        var s = Make(5);
        s.Drop(1, 3, true); Assert.Equal("2 3 1 4 5", Order(s));
        s.Drop(5, 2, false); Assert.Equal("5 2 3 1 4", Order(s));
        s.Drop(5, 0, true); Assert.Equal("2 3 1 4 5", Order(s));
        s.Select([2, 4]);
        s.Drop(2, 5, true); Assert.Equal("3 1 5 2 4", Order(s));
        s.Drop(2, 4, true); Assert.Equal("3 1 5 2 4", Order(s)); // onto itself
    }

    [Fact]
    public void Removing_selects_the_next()
    {
        var s = Make(4);
        s.Select([2]);
        s.Remove([2]); Assert.Equal("3/3", Sel(s));
        s.Select([3, 4]);
        s.Remove([3, 4]); Assert.Equal("1/1", Sel(s));
        s.Remove([1]); Assert.Equal("/0", Sel(s));
        Assert.Equal(0, s.PageCount);
    }

    [Fact]
    public void Adjusting_together_makes_a_group()
    {
        var s = Make(5);
        s.Select([1, 2, 3]);
        Assert.True(s.EnsureGroup(s.SelectedItems));
        Assert.False(s.EnsureGroup(s.SelectedItems));
        s.Select([3, 4]);
        Assert.True(s.EnsureGroup(s.SelectedItems));
        Assert.Equal([1, 2], s.Members(1).Select(i => i.Id));
        s.Remove([4]);  // one image left is no group
        Assert.Equal("Group 1", Assert.Single(s.Groups).Name);
        s.Ungroup(1);
        Assert.Empty(s.Groups);
        Assert.All(s.Items, i => Assert.Equal(0, i.GroupId));
    }

    [Fact]
    public void Copies_and_pages()
    {
        var s = Make(3); // 2 x 2
        Assert.Equal(1, s.PageCount);
        s.Select([1]);
        s.SetCopies(4); Assert.Equal((6, 2), (s.SlotCount, s.PageCount));
        s.SetCopies(5000); Assert.Equal(999, s.Items[0].Copies);
        s.SetCopies(-1); Assert.Equal(1, s.Items[0].Copies);
        s.Settings.AutoGrid = true;
        s.SelectAll(); s.SetCopies(7); s.Refresh();
        Assert.Equal(1, s.PageCount);
    }

    [Fact]
    public void Rotating_starts_from_what_is_shown()
    {
        var s = Make(1);
        s.Settings.Landscape = true; // a tall image in a wide cell shows at 270
        s.Select([1]);
        s.Rotate(90); Assert.Equal((0, true), (s.Items[0].Rot, s.Items[0].ManualRot));
        s.Rotate(-90); Assert.Equal(270, s.Items[0].Rot);
        s.RotateAuto(); Assert.False(s.Items[0].ManualRot);
    }

    [Fact]
    public void Settings_and_adjustments_come_back()
    {
        string dir = Directory.CreateTempSubdirectory("ip-test").FullName;
        try
        {
            var a = new Store(dir);
            Assert.Equal(new PageSettings(), a.LoadSettings());
            var want = new PageSettings { Paper = "A3", Cols = 3, Fill = true, Margin = 4, Dpi = 600, AutoGrid = true };
            a.SaveSettings(want);
            var it = new Item { Name = "scan é.jpg", W = 10, H = 20, Adj = new Adjustments { Brightness = 5, ColorFix = true, Trim = true } };
            a.Remember([it]);
            a.SaveAdjustments();
            var b = new Store(dir);
            Assert.Equal(want, b.LoadSettings());
            Assert.Equal(it.Adj, b.Recall("scan é.jpg|10x20"));
            Assert.True(b.Recall("other|1x1").IsDefault);
            it.Adj = Adjustments.Default;
            b.Remember([it]);
            b.SaveAdjustments();
            Assert.True(new Store(dir).Recall(it.Key).IsDefault);
            File.WriteAllText(Path.Combine(dir, "settings.json"), """{"Paper":"Z9","Cols":-4,"Rows":900,"Margin":1e9,"Dpi":7}""");
            File.WriteAllText(Path.Combine(dir, "adjustments.json"), "{ broken");
            var c = new Store(dir);
            Assert.Equal(new PageSettings { Cols = 1, Rows = 12, Margin = 50 }, c.LoadSettings());
            Assert.True(c.Recall(it.Key).IsDefault);
        }
        finally { Directory.Delete(dir, true); }
    }
}

public class DrawingTests
{
    private sealed class Asked(Func<double, Raster> f) : IImageSource { public Raster Load(double scale) => f(scale); }

    /// <summary>Four coloured corners: red, green / blue, white.</summary>
    private static Raster Corners(int n)
    {
        var r = new Raster(n, n);
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                byte[] c = (x < n / 2, y < n / 2) switch { (true, true) => [0, 0, 255, 255], (false, true) => [0, 255, 0, 255], (true, false) => [255, 0, 0, 255], _ => [250, 250, 250, 255] };
                c.CopyTo(r.Px, (y * n + x) * 4);
            }
        return r;
    }

    [Theory]
    [InlineData(0, "RGBW")]
    [InlineData(90, "BRWG")]
    [InlineData(180, "WBGR")]
    [InlineData(270, "GWRB")]
    public void Quarter_turns_are_clockwise(int rot, string want)
    {
        var page = new Raster(40, 40);
        page.Px.AsSpan().Fill(255);
        Resample.Draw(page, Corners(100), new Box(0, 0, 1, 1), new Box(0, 0, 40, 40), rot, new Box(0, 0, 40, 40), false, false);
        char At(int x, int y)
        {
            int i = (y * 40 + x) * 4;
            return (page.Px[i], page.Px[i + 1], page.Px[i + 2]) switch { (< 5, < 5, > 250) => 'R', (< 5, > 250, < 5) => 'G', (> 250, < 5, < 5) => 'B', (> 245, > 245, > 245) => 'W', _ => '?' };
        }
        Assert.Equal(want, $"{At(8, 8)}{At(32, 8)}{At(8, 32)}{At(32, 32)}");
    }

    [Fact]
    public void Images_stay_inside_their_cell_at_the_right_place()
    {
        var s = new Session(new PageSettings { Cols = 1, Rows = 2, Margin = 20, Gap = 10, Fill = true, Dpi = 300 });
        var black = new Raster(300, 200);
        for (int i = 3; i < black.Px.Length; i += 4) black.Px[i] = 255;
        s.Add(new Item { Name = "x", W = 300, H = 200, Zoom = 3, Source = new Asked(_ => black) });
        var page = new PageRenderer(s, null).Render(0, 254); // 10 pixels per mm
        Assert.Equal((2100, 2970), (page.W, page.H));
        int X(int x, int y) => page.Px[(y * page.W + x) * 4];
        // the first cell: 20..190 mm across, 20..143.5 mm down
        Assert.Equal((255, 0, 0, 255), (X(199, 700), X(200, 700), X(1899, 700), X(1900, 700)));
        Assert.Equal((255, 0, 0, 255), (X(1000, 199), X(1000, 200), X(1000, 1434), X(1000, 1435)));
    }

    [Fact]
    public void Copies_load_an_image_once_at_the_needed_size()
    {
        var asked = new List<double>();
        var s = new Session(new PageSettings { Margin = 0, Gap = 0 }); // cells of 105 x 148.5 mm
        s.Add(new Item { Name = "x", W = 1050, H = 1485, Copies = 4, Source = new Asked(k => { asked.Add(k); return new Raster(105, 148); }) });
        new PageRenderer(s, null).Render(0, 127);
        Assert.Equal(0.5, Assert.Single(asked), 2);
    }

    [Fact]
    public void Scaling_keeps_the_average_and_flat_colour()
    {
        var img = new Raster(1000, 700);
        for (int i = 0; i < img.Px.Length; i += 4) { img.Px[i] = 90; img.Px[i + 1] = 160; img.Px[i + 2] = (byte)(i / 4 % 2 * 200); img.Px[i + 3] = 255; }
        foreach (var (w, h) in new[] { (333, 200), (1, 1), (1700, 900) })
        {
            var r = Resample.ToSize(img, w, h);
            Assert.DoesNotContain(Enumerable.Range(0, w * h), i => Math.Abs(r.Px[i * 4] - 90) > 1 || Math.Abs(r.Px[i * 4 + 1] - 160) > 1);
            Assert.InRange(Enumerable.Range(0, w * h).Average(i => r.Px[i * 4 + 2]), 96, 104);
        }
    }

    [Fact]
    public void An_unreadable_image_stops_the_page_with_its_reason()
    {
        var s = new Session();
        s.Add(new Item { Name = "x", W = 10, H = 10, Source = new Asked(_ => throw new IOException("x is gone")) });
        Assert.Equal("x is gone", Assert.Throws<IOException>(() => new PageRenderer(s, null).Render(0, 72)).Message);
    }
}

public class PageRangeTests
{
    [Theory]
    [InlineData("", "0 1 2 3 4")]
    [InlineData("2", "1")]
    [InlineData("4-9, 1 – 2,2", "0 1 3 4")]
    [InlineData("0", null)]
    [InlineData("6", null)]
    [InlineData("3-1", null)]
    [InlineData("1-2-3", null)]
    [InlineData("-2", null)]
    [InlineData("a", null)]
    [InlineData(",", null)]
    public void Parses(string text, string? want) => Assert.Equal(want, PageRange.Parse(text, 5) is { } r ? string.Join(' ', r) : null);
}
