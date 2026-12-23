using System.Windows;
using System.Windows.Interop;
using ImagePrinter.Core;

namespace ImagePrinter;

public partial class PrintWindow : Window
{
    // Remembered while the app is open.
    private static string? _last;
    private static readonly Dictionary<string, byte[]> Tickets = [];

    private readonly PageSettings _s;
    private readonly SizeMm _page;
    private readonly int _count;
    private int _ask;
    public PrintJob? Job { get; private set; }

    public PrintWindow(PageSettings s, int pageCount)
    {
        InitializeComponent();
        (_s, _page, _count) = (s, Layout.PageSize(s), pageCount);
        Paper.Text = $"{pageCount} page{(pageCount == 1 ? "" : "s")} · {s.PaperInfo.Label}, {(s.Landscape ? "landscape" : "portrait")} · {s.Dpi} DPI";
        PagesHint.Text = pageCount == 1 ? "empty = all" : $"empty = all, or for example 1-{Math.Min(pageCount, 3)}";
        Note.Text = "Looking for printers…";
        OkBtn.IsEnabled = PropsBtn.IsEnabled = false;
        PrinterBox.SelectionChanged += (_, _) => Check();
        PagesBox.TextChanged += (_, _) => OkBtn.IsEnabled = Printer != null && PageRange.Parse(PagesBox.Text, _count) != null;
        PropsBtn.Click += (_, _) => Properties();
        OkBtn.Click += (_, _) =>
        {
            if (Printer is not { } p || PageRange.Parse(PagesBox.Text, _count) is not { } pages) return;
            _last = p;
            Job = new PrintJob(p, pages, CopiesBox.Value, FitBox.IsChecked == true, Tickets.GetValueOrDefault(p));
            DialogResult = true;
        };
        Loaded += async (_, _) =>
        {
            try
            {
                var (def, all) = await Output.OnOwnThread(Printers.List);
                PrinterBox.ItemsSource = all;
                if (all.Count == 0) { Note.Text = "No printer is set up in Windows. You can save a PDF instead."; return; }
                PrinterBox.SelectedItem = _last != null && all.Contains(_last) ? _last : def != null && all.Contains(def) ? def : all[0];
            }
            catch (Exception e) { Note.Text = $"Windows' list of printers can't be read: {e.Message}"; }
        };
    }

    private string? Printer => PrinterBox.SelectedItem as string;

    private async void Check()
    {
        if (Printer is not { } p) return;
        OkBtn.IsEnabled = PageRange.Parse(PagesBox.Text, _count) != null;
        PropsBtn.IsEnabled = true;
        FitBox.IsEnabled = true;
        Note.Text = "Asking the printer about its margins…";
        int ask = ++_ask;
        try
        {
            var ticket = Tickets.GetValueOrDefault(p);
            var i = await Output.OnOwnThread(() => Printers.Info(p, ticket, _page, _s.Paper));
            if (ask != _ask) return;
            double free = _s.CutLines ? Math.Max(0, _s.Margin - 0.1) : _s.Margin;
            if (!i.PaperOk)
            {
                Note.Text = $"This printer has no {_s.PaperInfo.Id} paper. It will use {i.Sheet}, and the page is shrunk to fit if needed.";
                FitBox.IsChecked = true;
                FitBox.IsEnabled = false;
            }
            else if (i.Largest <= 0.05) Note.Text = "This printer can print right up to the edges.";
            else
            {
                string edges = $"This printer can't print on the outer {i.Largest:0.#} mm of the paper.";
                Note.Text = i.Largest > free + 0.05 ? $"{edges} Your margin is {_s.Margin:0} mm, so the edges may be cut off: shrink the page, or set a wider margin." : $"{edges} Your {_s.Margin:0} mm margin is wide enough.";
            }
        }
        catch (Exception e) { if (ask == _ask) Note.Text = $"This printer gives no details ({e.Message}). Printing may still work."; }
    }

    private void Properties()
    {
        if (Printer is not { } p) return;
        try
        {
            if (Printers.Properties(new WindowInteropHelper(this).Handle, p, Tickets.GetValueOrDefault(p), _page, _s.Paper) is { } t)
            {
                Tickets[p] = t;
                Check();
            }
        }
        catch (Exception e) { MessageBox.Show(this, e.Message, "Printer settings", MessageBoxButton.OK, MessageBoxImage.Information); }
    }
}
