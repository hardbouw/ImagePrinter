using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ImagePrinter.Core;

namespace ImagePrinter;

/// <summary>Small helpers for the windows' XAML.</summary>
public static class Ui
{
    /// <summary>A compact button for the side panels.</summary>
    public static readonly DependencyProperty SmallProperty = DependencyProperty.RegisterAttached("Small", typeof(bool), typeof(Ui), new PropertyMetadata(false, (d, _) =>
    {
        if (d is not ButtonBase b) return;
        b.Padding = new Thickness(8, 3, 8, 4);
        b.FontSize = 12;
        b.MinHeight = 0;
    }));
    public static bool GetSmall(DependencyObject d) => (bool)d.GetValue(SmallProperty);
    public static void SetSmall(DependencyObject d, bool v) => d.SetValue(SmallProperty, v);

    /// <summary>Keeps room for the list of images under the side panel.</summary>
    public static readonly IValueConverter MostOf = new Most();
    private sealed class Most : IValueConverter
    {
        public object Convert(object v, Type t, object p, CultureInfo c) => v is double d ? Math.Max(160, d - 230) : double.PositiveInfinity;
        public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }
}

/// <summary>One line in the list of images.</summary>
public sealed class Row(Item item) : INotifyPropertyChanged
{
    public Item Item { get; } = item;
    public string Name => Item.Name;
    public BitmapSource? Thumb { get; } = MakeThumb(item);
    public int Number { get; private set; }
    public string Sub { get; private set; } = "";
    public Brush? GroupBrush { get; private set; }
    public FontWeight Weight { get; private set; } = FontWeights.Normal;
    public Visibility LineAbove { get; private set; } = Visibility.Collapsed;
    public Visibility LineBelow { get; private set; } = Visibility.Collapsed;

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Tell(string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private static BitmapSource? MakeThumb(Item it)
    {
        if (it.Preview is not { } p) return null;
        double k = Math.Min(1, 112.0 / Math.Max(p.W, p.H));
        return ImageFiles.ToBitmap(Resample.ToSize(p, Math.Max(1, Js.Round(p.W * k)), Math.Max(1, Js.Round(p.H * k))));
    }

    public void Update(int number, Group? g, bool primary)
    {
        var bits = new List<string> { $"{Item.W} × {Item.H} px" };
        if (Item.Copies > 1) bits.Add($"{Item.Copies} copies");
        if (!Item.Adj.IsDefault) bits.Add("adjusted");
        if (g != null) bits.Add(g.Name);
        string sub = string.Join(" · ", bits);
        var weight = primary ? FontWeights.SemiBold : FontWeights.Normal;
        var brush = g == null ? null : (Brush)new BrushConverter().ConvertFromString(g.Color)!;
        if (number == Number && sub == Sub && weight == Weight && brush?.ToString() == GroupBrush?.ToString()) return;
        (Number, Sub, Weight, GroupBrush) = (number, sub, weight, brush);
        Tell();
    }

    public void Line(bool above, bool below)
    {
        var (a, b) = (above ? Visibility.Visible : Visibility.Collapsed, below ? Visibility.Visible : Visibility.Collapsed);
        if (a == LineAbove && b == LineBelow) return;
        (LineAbove, LineBelow) = (a, b);
        Tell();
    }

    public override string ToString() => $"{Number}. {Name}"; // what a screen reader says
}
