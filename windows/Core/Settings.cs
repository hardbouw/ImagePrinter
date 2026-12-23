using System.Text.Json.Serialization;

namespace ImagePrinter.Core;

public sealed record Paper(string Id, string Label, double W, double H);

/// <summary>A layout preset. Auto = "All on 1 page".</summary>
public sealed record Preset(string Id, string Label, int Cols, int Rows, bool Landscape, bool Auto = false);

/// <summary>Everything about the page. Remembered between runs.</summary>
public sealed record PageSettings
{
    public string Paper { get; set; } = "A4";
    public bool Landscape { get; set; }
    public int Cols { get; set; } = 2;
    public int Rows { get; set; } = 2;
    public bool AutoGrid { get; set; }
    public double Margin { get; set; } = 10;
    public double Gap { get; set; } = 5;
    /// <summary>Fill the cell and crop, instead of showing the whole image.</summary>
    public bool Fill { get; set; }
    public bool AutoRotate { get; set; } = true;
    public int Zoom { get; set; } = 100;
    public bool Grayscale { get; set; }
    public bool Enhance { get; set; }
    public bool CutLines { get; set; }
    public bool Captions { get; set; }
    public bool PageNumbers { get; set; }
    public int Dpi { get; set; } = 300;

    public static readonly Paper[] Papers =
    [
        new("A4", "A4 (210 × 297 mm)", 210, 297),
        new("A3", "A3 (297 × 420 mm)", 297, 420),
        new("A5", "A5 (148 × 210 mm)", 148, 210),
        new("Letter", "US Letter (8.5 × 11 in)", 215.9, 279.4),
        new("Legal", "US Legal (8.5 × 14 in)", 215.9, 355.6),
    ];

    public static readonly Preset[] Presets =
    [
        new("1", "1 per page", 1, 1, false),
        new("1L", "1 landscape", 1, 1, true),
        new("2v", "2 stacked", 1, 2, false),
        new("2h", "2 side by side", 2, 1, true),
        new("4", "4 per page", 2, 2, false),
        new("4L", "4 landscape", 2, 2, true),
        new("6", "6 per page", 2, 3, false),
        new("8", "8 per page", 2, 4, false),
        new("9", "9 per page", 3, 3, false),
        new("12", "12 per page", 3, 4, false),
        new("16", "16 per page", 4, 4, false),
        new("auto", "All on 1 page", 0, 0, false, Auto: true),
    ];

    public static readonly int[] Zooms = [50, 75, 90, 100, 110, 125, 150];
    public static readonly int[] Dpis = [150, 200, 300, 600];

    [JsonIgnore] public Paper PaperInfo => Papers.FirstOrDefault(p => p.Id == Paper) ?? Papers[0];
    [JsonIgnore] public int PerPage => Math.Max(1, Cols) * Math.Max(1, Rows);

    [JsonIgnore] public Preset? ActivePreset => AutoGrid
        ? Presets[^1]
        : Presets.FirstOrDefault(p => !p.Auto && p.Cols == Cols && p.Rows == Rows && p.Landscape == Landscape);

    /// <summary>Brings every value into its allowed range (a settings file can hold anything).</summary>
    public PageSettings Normalise()
    {
        static double Num(double v, double lo, double hi, double fallback) => double.IsFinite(v) ? Math.Clamp(v, lo, hi) : fallback;
        Paper = PaperInfo.Id;
        Cols = Math.Clamp(Cols, 1, 10);
        Rows = Math.Clamp(Rows, 1, 12);
        Margin = Num(Margin, 0, 50, 10);
        Gap = Num(Gap, 0, 50, 5);
        Zoom = Math.Clamp(Zoom, 10, 400);
        if (!Dpis.Contains(Dpi)) Dpi = 300;
        return this;
    }
}
