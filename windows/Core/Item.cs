namespace ImagePrinter.Core;

/// <summary>One image or PDF page in the layout.</summary>
public sealed class Item
{
    public int Id { get; internal set; }
    public required string Name { get; init; }
    /// <summary>Full size in pixels. PDF pages count as 200 DPI images.</summary>
    public required int W { get; init; }
    public required int H { get; init; }
    /// <summary>A copy of at most 1200 pixels, for the preview and for measuring.</summary>
    public Raster? Preview { get; init; }
    public ImageStats? Stats { get; init; }
    /// <summary>Gives the full image for printing.</summary>
    public IImageSource? Source { get; init; }

    public Adjustments Adj { get; set; } = Adjustments.Default;
    public int GroupId { get; set; }          // 0 = none
    public int Rot { get; set; }              // used when ManualRot, else automatic
    public bool ManualRot { get; set; }
    public double Zoom { get; set; } = 1;
    public double PanX { get; set; }          // fractions of the cell
    public double PanY { get; set; }
    public int Copies { get; set; } = 1;

    public Box? Crop => Stats?.Crop;
    public bool IsTrimmed => Adj.Trim && Crop != null;
    /// <summary>The visible part, in fractions.</summary>
    public Box VisiblePart => IsTrimmed ? Crop!.Value : new Box(0, 0, 1, 1);
    /// <summary>The visible size in pixels.</summary>
    public SizeMm VisibleSize
    {
        get
        {
            var p = VisiblePart;
            return new SizeMm(W * p.W, H * p.H);
        }
    }

    /// <summary>Remembered adjustments are found again by file name and size.</summary>
    public string Key => $"{Name}|{W}x{H}";

    public void ResetPosition() => (Zoom, PanX, PanY) = (1, 0, 0);
}

public interface IImageSource
{
    /// <summary>
    /// Loads the image. <paramref name="scale"/> = printed pixels per image pixel (of W × H): below 1 a
    /// smaller copy will do, above 1 a PDF page can be drawn sharper.
    /// </summary>
    Raster Load(double scale);
}
