using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ImagePrinter.Core;
using Microsoft.Win32;

namespace ImagePrinter;

/// <summary>
/// The one window. All state is in <see cref="Session"/>; every change goes through
/// <see cref="Changed"/>, which brings the whole window up to date.
/// </summary>
public partial class MainWindow : Window
{
    private const double PxPerMm = 2.4; // the preview at 100%
    private const string RowFormat = "ImagePrinter.Row";

    private readonly Store _store = new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ImagePrinter"));
    private readonly Session _session;
    private readonly PreviewPictures _pictures;
    private readonly ObservableCollection<Row> _rows = [];
    private readonly Dictionary<int, Row> _rowOf = [];
    private readonly List<(TextBlock Label, PageView View)> _pages = [];
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private CancellationTokenSource? _work;
    private double _view = 1;
    private bool _autoFit = true, _syncing;

    private PageSettings S => _session.Settings;

    public MainWindow()
    {
        InitializeComponent();
        _session = new Session(_store.LoadSettings());
        _pictures = new PreviewPictures(Redraw);
        List.ItemsSource = _rows;
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 20);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width - 20);

        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); _store.SaveSettings(S); _store.SaveAdjustments(); };
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); Toast.Visibility = Visibility.Collapsed; };
        Closing += (_, _) => { _work?.Cancel(); _store.SaveSettings(S); _store.SaveAdjustments(); };

        BuildPagePanel();
        BindTopBar();
        BindSelection();
        BindAdjustments();
        BindList();
        BindPreview();
        BindFiles();
        PreviewKeyDown += OnKey;
        Loaded += (_, _) => { Changed(); FitView(); };
    }

    // ---------------------------------------------------------------- keeping the window up to date

    private void Changed()
    {
        _session.Refresh();
        _saveTimer.Stop();
        _saveTimer.Start();
        _syncing = true;
        try
        {
            SyncPagePanel();
            SyncList();
            SyncSelection();
            SyncPages();
        }
        finally { _syncing = false; }
        int n = _session.Items.Count, prints = _session.SlotCount, pages = _session.PageCount;
        Status.Text = n == 0 ? "" : $"{n} image{(n == 1 ? "" : "s")}{(prints != n ? $" ({prints} prints)" : "")} · {pages} page{(pages == 1 ? "" : "s")} · {S.PerPage} per page";
        PrintBtn.IsEnabled = PdfBtn.IsEnabled = PngBtn.IsEnabled = JpgBtn.IsEnabled = SortBtn.IsEnabled = ClearBtn.IsEnabled = n > 0;
    }

    /// <summary>Only the selection changed.</summary>
    private void SelectionChanged(bool scroll = true)
    {
        _syncing = true;
        try { SyncList(); SyncSelection(); }
        finally { _syncing = false; }
        if (scroll && _rowOf.TryGetValue(_session.Primary, out var row)) List.ScrollIntoView(row);
        Redraw();
    }

    private void Redraw()
    {
        foreach (var (_, v) in _pages) if (v.OnScreen) v.InvalidateVisual();
    }

    // ---------------------------------------------------------------- left: the page

    private void Set(Action change, bool shapeChosen = false)
    {
        if (_syncing) return;
        change();
        if (shapeChosen) S.AutoGrid = false;
        Changed();
    }

    /// <summary>Reacts to a switch however it is worked: mouse, keyboard or a screen reader.</summary>
    private void OnToggle(ToggleButton b, Action act)
    {
        void Do(object sender, RoutedEventArgs e) { if (!_syncing) act(); }
        b.Checked += Do;
        b.Unchecked += Do;
    }

    private static void OnSlide(Slider s, Action<int> act, int? reset = null)
    {
        s.IsMoveToPointEnabled = true;
        s.SmallChange = 1;
        s.LargeChange = Math.Max(1, (s.Maximum - s.Minimum) / 20);
        s.TickFrequency = 1;
        s.IsSnapToTickEnabled = true;
        s.ValueChanged += (_, _) => act(Js.Round(s.Value));
        if (reset is int r) s.PreviewMouseDoubleClick += (_, e) => { e.Handled = true; s.ReleaseMouseCapture(); s.Value = r; act(r); };
    }

    private void BuildPagePanel()
    {
        foreach (var p in PageSettings.Presets)
        {
            var b = new ToggleButton { Content = PresetPicture(p), Margin = new Thickness(2), Padding = new Thickness(2, 6, 2, 5), HorizontalAlignment = HorizontalAlignment.Stretch, Tag = p,
                ToolTip = p.Auto ? "Fit every image on a single page, choosing the best grid automatically" : $"{p.Cols} × {p.Rows}, {(p.Landscape ? "landscape" : "portrait")}" };
            AutomationProperties.SetName(b, p.Label);
            OnToggle(b, () => Set(() =>
            {
                S.AutoGrid = p.Auto;
                if (!p.Auto) (S.Cols, S.Rows, S.Landscape) = (p.Cols, p.Rows, p.Landscape);
            }));
            PresetGrid.Children.Add(b);
        }
        foreach (int z in PageSettings.Zooms)
        {
            var b = new ToggleButton { Content = $"{z}%", Margin = new Thickness(2), HorizontalAlignment = HorizontalAlignment.Stretch, Tag = z };
            Ui.SetSmall(b, true);
            OnToggle(b, () => Set(() => S.Zoom = z));
            ZoomGrid.Children.Add(b);
        }
        PaperBox.ItemsSource = PageSettings.Papers.Select(p => p.Label);
        PaperBox.SelectionChanged += (_, _) => { if (PaperBox.SelectedIndex >= 0) Set(() => S.Paper = PageSettings.Papers[PaperBox.SelectedIndex].Id); };
        DpiBox.ItemsSource = PageSettings.Dpis.Select(d => d switch { 150 => "150 DPI (draft)", 300 => "300 DPI (print)", 600 => "600 DPI (max)", _ => $"{d} DPI" });
        DpiBox.SelectionChanged += (_, _) => { if (DpiBox.SelectedIndex >= 0) Set(() => S.Dpi = PageSettings.Dpis[DpiBox.SelectedIndex]); };
        ColsBox.Changed += v => Set(() => S.Cols = v, true);
        RowsBox.Changed += v => Set(() => S.Rows = v, true);
        OnToggle(PortraitBtn, () => Set(() => S.Landscape = false, true));
        OnToggle(LandscapeBtn, () => Set(() => S.Landscape = true, true));
        OnSlide(MarginSlider, v => Set(() => S.Margin = v), 10);
        OnSlide(GapSlider, v => Set(() => S.Gap = v), 5);
        OnToggle(FitBtn, () => Set(() => S.Fill = false));
        OnToggle(FillBtn, () => Set(() => S.Fill = true));
        OnSlide(ZoomSlider, v => Set(() => S.Zoom = v), 100);
        void Check(CheckBox b, Action<bool> set) => OnToggle(b, () => Set(() => set(b.IsChecked == true)));
        Check(AutoRotateBox, v => S.AutoRotate = v);
        Check(GrayBox, v => S.Grayscale = v);
        Check(EnhanceBox, v => S.Enhance = v);
        Check(CutBox, v => S.CutLines = v);
        Check(CaptionBox, v => S.Captions = v);
        Check(NumberBox, v => S.PageNumbers = v);
    }

    /// <summary>A little page with the preset's grid, above its name.</summary>
    private static StackPanel PresetPicture(Preset p)
    {
        double w = p.Landscape ? 30 : 22, h = p.Landscape ? 22 : 30;
        FrameworkElement inside;
        if (p.Auto) inside = new TextBlock { Text = "✦", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.Gray };
        else
        {
            var g = new UniformGrid { Columns = p.Cols, Rows = p.Rows, Margin = new Thickness(1) };
            for (int i = 0; i < p.Cols * p.Rows; i++) g.Children.Add(new Border { Background = new SolidColorBrush(Color.FromRgb(0x9D, 0xB8, 0xF0)), Margin = new Thickness(0.8) });
            inside = g;
        }
        var s = new StackPanel();
        s.Children.Add(new Border { Width = w, Height = h, Background = Brushes.White, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Child = inside, Margin = new Thickness(0, (30 - h) / 2, 0, (30 - h) / 2) });
        var name = new TextBlock { Text = p.Label, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
        // White on the accent colour when chosen, like the button's own text.
        name.SetBinding(TextBlock.ForegroundProperty, new Binding { Path = new PropertyPath(TextElement.ForegroundProperty), RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(ContentPresenter), 1) });
        s.Children.Add(name);
        return s;
    }

    private void SyncPagePanel()
    {
        var active = S.ActivePreset;
        foreach (ToggleButton b in PresetGrid.Children) b.IsChecked = ReferenceEquals(b.Tag, active);
        foreach (ToggleButton b in ZoomGrid.Children) b.IsChecked = (int)b.Tag == S.Zoom;
        PaperBox.SelectedIndex = Array.IndexOf(PageSettings.Papers, S.PaperInfo);
        DpiBox.SelectedIndex = Array.IndexOf(PageSettings.Dpis, S.Dpi);
        (ColsBox.Value, RowsBox.Value) = (S.Cols, S.Rows);
        (PortraitBtn.IsChecked, LandscapeBtn.IsChecked) = (!S.Landscape, S.Landscape);
        (FitBtn.IsChecked, FillBtn.IsChecked) = (!S.Fill, S.Fill);
        (MarginSlider.Value, GapSlider.Value, ZoomSlider.Value) = (S.Margin, S.Gap, S.Zoom);
        (MarginVal.Text, GapVal.Text, ZoomVal.Text) = ($"{S.Margin:0} mm", $"{S.Gap:0} mm", $"{S.Zoom}%");
        AutoRotateBox.IsChecked = S.AutoRotate;
        EnhanceBox.IsChecked = S.Enhance;
        GrayBox.IsChecked = S.Grayscale || S.Enhance; // enhanced scans are always black and white
        GrayBox.IsEnabled = !S.Enhance;
        CutBox.IsChecked = S.CutLines;
        CaptionBox.IsChecked = S.Captions;
        NumberBox.IsChecked = S.PageNumbers;
    }

    // ---------------------------------------------------------------- right: the selected images

    private void BindSelection()
    {
        void On(Button b, Action act) => b.Click += (_, _) => { act(); Changed(); ScrollToPrimary(); };
        On(MoveFirst, _session.MoveFirst);
        On(MoveUp, _session.MoveUp);
        On(MoveDown, _session.MoveDown);
        On(MoveLast, _session.MoveLast);
        PosBox.Changed += v => { _session.MoveTo(v); Changed(); ScrollToPrimary(); };
        On(RotL, () => _session.Rotate(-90));
        On(RotR, () => _session.Rotate(90));
        On(RotAuto, _session.RotateAuto);
        On(SelZoomIn, () => Session.ZoomBy(_session.SelectedItems, 1.1));
        On(SelZoomOut, () => Session.ZoomBy(_session.SelectedItems, 1 / 1.1));
        OnSlide(SelZoom, v =>
        {
            if (_syncing) return;
            _session.SelectedItems.ForEach(i => i.Zoom = v / 100.0);
            SelZoomVal.Text = $"{v}%";
            Redraw();
        }, 100);
        CopiesBox.Changed += v => { _session.SetCopies(v); Changed(); };
        On(FillPage, () => _session.SetCopies(S.PerPage));
        On(ResetPos, () => _session.SelectedItems.ForEach(i => i.ResetPosition()));
        On(ApplyAll, () =>
        {
            _session.ApplyPositionToAll();
            if (_session.PrimaryItem is { } p) Say($"Applied {Js.Round(p.Zoom * 100)}% zoom and position to all {_session.Items.Count} images.");
        });
        RemoveBtn.Click += (_, _) => RemoveSelected();
    }

    private void RemoveSelected()
    {
        _session.Remove([.. _session.Selected]);
        Changed();
    }

    private void SyncSelection()
    {
        var items = _session.SelectedItems;
        var it = _session.PrimaryItem;
        SelPanel.Visibility = it == null ? Visibility.Collapsed : Visibility.Visible;
        if (it != null)
        {
            bool multi = items.Count > 1;
            SelTitle.Text = multi ? $"{items.Count} images selected" : "Selected image";
            SelThumb.Source = _rowOf.GetValueOrDefault(it.Id)?.Thumb;
            SelName.Text = multi ? $"{it.Name} + {items.Count - 1} more" : it.Name;
            SelName.ToolTip = string.Join("\n", items.Take(40).Select(i => i.Name));
            var d = it.VisibleSize;
            SelDims.Text = $"{it.W} × {it.H} px{(it.IsTrimmed ? $" · trimmed to {Js.Round(d.W)} × {Js.Round(d.H)}" : "")}{(it.ManualRot ? $" · rotated {it.Rot}°" : "")}";
            SelZoom.Value = it.Zoom * 100;
            SelZoomVal.Text = $"{Js.Round(it.Zoom * 100)}%";
            CopiesBox.Value = it.Copies;
            PosBox.Max = _session.Items.Count;
            PosBox.Value = _session.Items.IndexOf(items[0]) + 1;
            PosOf.Text = $"of {_session.Items.Count}";

            AdjScope.Text = multi ? $"{items.Count} images" : "1 image";
            void Show(Slider s, TextBlock t, Func<Adjustments, int> get, bool sign = true)
            {
                int v = get(it.Adj);
                s.Value = v;
                t.Text = items.Any(i => get(i.Adj) != v) ? "mixed" : (sign && v > 0 ? "+" : "") + v;
            }
            Show(BrightnessSlider, BrightnessVal, a => a.Brightness);
            Show(ContrastSlider, ContrastVal, a => a.Contrast);
            Show(SaturationSlider, SaturationVal, a => a.Saturation);
            Show(SharpnessSlider, SharpnessVal, a => a.Sharpness, false);
            WhitenBox.IsChecked = items.All(i => i.Adj.ColorFix) ? true : items.Any(i => i.Adj.ColorFix) ? null : false;
            TrimBox.IsChecked = items.All(i => i.Adj.Trim) ? true : items.Any(i => i.Adj.Trim) ? null : false;
            TrimBox.ToolTip = items.Any(i => i.Crop != null) ? "Crop away plain borders around the content" : "No plain border was found on the selected images";
        }

        GroupPanel.Children.Clear();
        foreach (var g in _session.Groups)
        {
            var members = _session.Members(g.Id);
            var chip = new ToggleButton { Content = $"● {g.Name} ({members.Count})", IsChecked = members.Count == _session.Selected.Count && members.All(i => _session.Selected.Contains(i.Id)),
                Margin = new Thickness(2, 2, 0, 2), ToolTip = $"Select the {members.Count} images in {g.Name}" };
            if (chip.IsChecked != true) chip.Foreground = (Brush)new BrushConverter().ConvertFromString(g.Color)!;
            var x = new Button { Content = "✕", Margin = new Thickness(1, 2, 4, 2), ToolTip = "Ungroup (keeps each image's adjustments)" };
            AutomationProperties.SetName(x, $"Ungroup {g.Name}");
            Ui.SetSmall(chip, true);
            Ui.SetSmall(x, true);
            OnToggle(chip, () => { _session.Select(members.Select(i => i.Id), members[0].Id); SelectionChanged(); });
            x.Click += (_, _) => { _session.Ungroup(g.Id); Changed(); };
            GroupPanel.Children.Add(chip);
            GroupPanel.Children.Add(x);
        }
    }

    // ---------------------------------------------------------------- adjustments

    private void BindAdjustments()
    {
        void Slide(Slider s, Func<Adjustments, int, Adjustments> with) => OnSlide(s, v => { if (!_syncing) AdjustSelected(i => with(i.Adj, v)); }, 0);
        Slide(BrightnessSlider, (a, v) => a with { Brightness = v });
        Slide(ContrastSlider, (a, v) => a with { Contrast = v });
        Slide(SaturationSlider, (a, v) => a with { Saturation = v });
        Slide(SharpnessSlider, (a, v) => a with { Sharpness = v });
        OnToggle(WhitenBox, () => { bool v = WhitenBox.IsChecked == true; AdjustSelected(i => i.Adj with { ColorFix = v }); });
        OnToggle(TrimBox, () => { bool v = TrimBox.IsChecked == true; AdjustSelected(i => i.Adj with { Trim = v }); });
        AdjAuto.Click += (_, _) =>
        {
            int n = _session.Selected.Count;
            AdjustSelected(i => Adjust.AutoValues(i.Stats, i.Adj.Trim));
            Say(n > 1 ? $"Auto-adjusted {n} images (each tuned individually)." : "Auto-adjusted.");
        };
        AdjReset.Click += (_, _) => AdjustSelected(_ => Adjustments.Default);
    }

    private void AdjustSelected(Func<Item, Adjustments> make)
    {
        var items = _session.SelectedItems;
        if (items.Count == 0) return;
        foreach (var it in items) it.Adj = make(it);
        _session.EnsureGroup(items);
        _store.Remember(items);
        Changed();
    }

    // ---------------------------------------------------------------- the list

    private void SyncList()
    {
        CountText.Text = _session.Items.Count.ToString();
        var alive = _session.Items.Select(i => i.Id).ToHashSet();
        foreach (int id in _rowOf.Keys.Where(k => !alive.Contains(k)).ToList()) _rowOf.Remove(id);
        for (int i = 0; i < _session.Items.Count; i++)
        {
            var it = _session.Items[i];
            if (!_rowOf.TryGetValue(it.Id, out var row)) _rowOf[it.Id] = row = new Row(it);
            row.Update(i + 1, _session.GroupById(it.GroupId), it.Id == _session.Primary);
            if (i >= _rows.Count) _rows.Add(row);
            else if (_rows[i] != row)
            {
                int old = _rows.IndexOf(row);
                if (old >= 0) _rows.Move(old, i); else _rows.Insert(i, row);
            }
        }
        while (_rows.Count > _session.Items.Count) _rows.RemoveAt(_rows.Count - 1);

        // The list's own selection follows the session's.
        var want = _rows.Where(r => _session.Selected.Contains(r.Item.Id)).ToList();
        if (List.SelectedItems.Count == want.Count && want.All(List.SelectedItems.Contains)) return;
        if (want.Count == _rows.Count && want.Count > 0) { List.SelectAll(); return; }
        List.UnselectAll();
        foreach (var r in want) List.SelectedItems.Add(r);
    }

    private static T? Above<T>(object? from) where T : DependencyObject
    {
        for (var d = from as DependencyObject; d != null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is T t) return t;
        return null;
    }

    private Row? _pressed, _marked;
    private Point _pressedAt;
    private bool _narrow;

    private void BindList()
    {
        AllBtn.Click += (_, _) => { _session.SelectAll(); SelectionChanged(false); };
        NoneBtn.Click += (_, _) => { _session.SelectNone(); SelectionChanged(); };
        ReverseBtn.Click += (_, _) => { _session.Reverse(); Changed(); };

        List.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((_, e) =>
        {
            if (e.OriginalSource is not Button { Tag: "remove", DataContext: Row row }) return;
            if (_session.Selected.Contains(row.Item.Id) && _session.Selected.Count > 1) RemoveSelected();
            else { _session.Remove([row.Item.Id]); Changed(); }
        }));
        // Screen readers and other tools select through the list itself.
        List.SelectionChanged += (_, _) =>
        {
            if (_syncing) return;
            _session.Select(List.SelectedItems.Cast<Row>().Select(r => r.Item.Id).ToList());
            SelectionChanged(false);
        };
        List.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (Above<ButtonBase>(e.OriginalSource) != null || Above<ScrollBar>(e.OriginalSource) != null) return;
            List.Focus();
            e.Handled = true;
            if (Above<ListBoxItem>(e.OriginalSource)?.DataContext is not Row row) return;
            (_pressed, _pressedAt) = (row, e.GetPosition(List));
            var m = Keyboard.Modifiers;
            bool ctrl = m.HasFlag(ModifierKeys.Control), shift = m.HasFlag(ModifierKeys.Shift);
            // Pressing on one of several selected images may start a drag of all of them.
            _narrow = !ctrl && !shift && _session.Selected.Count > 1 && _session.Selected.Contains(row.Item.Id);
            if (!_narrow) ListClick(row, ctrl, shift);
        };
        List.PreviewMouseLeftButtonUp += (_, _) =>
        {
            if (_narrow && _pressed != null) ListClick(_pressed, false, false);
            (_pressed, _narrow) = (null, false);
        };
        List.PreviewMouseMove += (_, e) =>
        {
            if (_pressed == null || e.LeftButton != MouseButtonState.Pressed) return;
            var d = e.GetPosition(List) - _pressedAt;
            if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            var row = _pressed;
            (_pressed, _narrow) = (null, false);
            DragDrop.DoDragDrop(List, new DataObject(RowFormat, row.Item.Id), DragDropEffects.Move);
            Mark(null, false);
        };
        List.DragOver += (_, e) =>
        {
            if (!e.Data.GetDataPresent(RowFormat)) return;
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
            var (row, after) = RowUnder(e);
            Mark(row, after);
            double y = e.GetPosition(List).Y;
            if (Below<ScrollViewer>(List) is { } sv)
            {
                if (y < 24) sv.ScrollToVerticalOffset(sv.VerticalOffset - 12);
                else if (y > List.ActualHeight - 24) sv.ScrollToVerticalOffset(sv.VerticalOffset + 12);
            }
        };
        List.DragLeave += (_, _) => Mark(null, false);
        List.Drop += (_, e) =>
        {
            if (e.Data.GetData(RowFormat) is not int id) return;
            e.Handled = true;
            var (row, after) = RowUnder(e);
            Mark(null, false);
            _session.Drop(id, row?.Item.Id ?? 0, after);
            Changed();
        };
    }

    private void ListClick(Row row, bool ctrl, bool shift)
    {
        _session.Click(row.Item.Id, ctrl, shift);
        SelectionChanged(false);
        if (!ctrl && !shift) ScrollToPrimary();
    }

    private static (Row? Row, bool After) RowUnder(DragEventArgs e)
    {
        var item = Above<ListBoxItem>(e.OriginalSource);
        return item?.DataContext is Row r ? (r, e.GetPosition(item).Y > item.ActualHeight / 2) : (null, false);
    }

    private void Mark(Row? row, bool after)
    {
        if (_marked != row) _marked?.Line(false, false);
        _marked = row;
        row?.Line(!after, after);
    }

    private static T? Below<T>(DependencyObject d) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            if (c is T t || (t = Below<T>(c)!) != null) return t;
        }
        return null;
    }

    // ---------------------------------------------------------------- the preview

    private Item? _dragItem;
    private PageView? _dragOn;
    private Box _dragArea;
    private Point _dragFrom;
    private (double X, double Y) _panFrom;
    private bool _dragMoved;

    private void BindPreview()
    {
        EmptyBtn.Click += (_, _) => Browse();
        ViewIn.Click += (_, _) => SetView(_view * 1.15);
        ViewOut.Click += (_, _) => SetView(_view / 1.15);
        ViewFit.Click += (_, _) => { _autoFit = true; FitView(); };
        Workspace.SizeChanged += (_, _) => { if (_autoFit) FitView(); };
        Workspace.ScrollChanged += (_, _) => FindVisible();
        Workspace.PreviewMouseWheel += (_, e) =>
        {
            if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == 0) return;
            e.Handled = true;
            double f = e.Delta > 0 ? 1.08 : 1 / 1.08;
            if (Above<PageView>(e.OriginalSource) is { } v && v.ItemAt(e.GetPosition(v), out Box _) is { } it)
            {
                Session.ZoomBy([it], f);
                if (!_session.Selected.Contains(it.Id)) _session.Click(it.Id, false, false);
                SelectionChanged();
            }
            else SetView(_view * f);
        };
        Workspace.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (Above<ScrollBar>(e.OriginalSource) != null || Above<ButtonBase>(e.OriginalSource) != null) return;
            Root.Focusable = true;
            Root.Focus(); // so the arrow keys and Delete work on images, not on the last used box
            bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control), shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
            var v = Above<PageView>(e.OriginalSource);
            Box area = default;
            var it = v == null ? null : v.ItemAt(e.GetPosition(v), out area);
            if (it == null)
            {
                if (!ctrl && !shift) { _session.SelectNone(); SelectionChanged(); }
                return;
            }
            if (e.ClickCount == 2 && !ctrl && !shift)
            {
                it.ResetPosition();
                SelectionChanged();
                return;
            }
            // A plain press on one of several selected images keeps them selected, so it can be moved.
            if (ctrl || shift || !_session.Selected.Contains(it.Id)) _session.Click(it.Id, ctrl, shift);
            else _session.Primary = it.Id;
            SelectionChanged();
            if (ctrl || shift) return;
            (_dragItem, _dragOn, _dragArea, _dragFrom, _panFrom, _dragMoved) = (it, v, area, e.GetPosition(v), (it.PanX, it.PanY), false);
            Workspace.CaptureMouse();
        };
        Workspace.PreviewMouseMove += (_, e) =>
        {
            if (_dragItem == null || _dragOn == null) return;
            var d = e.GetPosition(_dragOn) - _dragFrom;
            if (!_dragMoved && d.Length < 3) return;
            _dragMoved = true;
            Workspace.Cursor = Cursors.SizeAll;
            _dragItem.PanX = _panFrom.X + d.X / (_dragArea.W * _dragOn.PxPerMm);
            _dragItem.PanY = _panFrom.Y + d.Y / (_dragArea.H * _dragOn.PxPerMm);
            Redraw();
        };
        Workspace.PreviewMouseLeftButtonUp += (_, _) =>
        {
            if (_dragItem == null) return;
            if (!_dragMoved && _session.Selected.Count > 1) { _session.Click(_dragItem.Id, false, false); SelectionChanged(); }
            EndDrag();
        };
        Workspace.LostMouseCapture += (_, _) => EndDrag();
    }

    private void EndDrag()
    {
        if (_dragItem == null) return;
        (_dragItem, _dragOn) = (null, null);
        Workspace.Cursor = null;
        Workspace.ReleaseMouseCapture();
    }

    private void SyncPages()
    {
        int n = _session.PageCount;
        EmptyBtn.Visibility = n == 0 ? Visibility.Visible : Visibility.Collapsed;
        while (_pages.Count > n)
        {
            var (label, view) = _pages[^1];
            Pages.Children.Remove(label);
            Pages.Children.Remove(view);
            _pages.RemoveAt(_pages.Count - 1);
        }
        while (_pages.Count < n)
        {
            var label = new TextBlock { Style = (Style)FindResource("Hint"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 4) };
            var view = new PageView(_pages.Count, _session, _pictures) { HorizontalAlignment = HorizontalAlignment.Center };
            Pages.Children.Add(label);
            Pages.Children.Add(view);
            _pages.Add((label, view));
        }
        var slots = _session.Slots();
        for (int i = 0; i < n; i++)
        {
            _pages[i].Label.Text = $"Page {i + 1} of {n}";
            _pages[i].View.Slots = slots;
        }
        SizePages();
        Dispatcher.BeginInvoke(FindVisible, DispatcherPriority.Loaded);
        Redraw();
    }

    private void SizePages()
    {
        if (_autoFit && Workspace.ActualHeight > 0) _view = FitScale();
        var page = Layout.PageSize(S);
        foreach (var (_, v) in _pages)
        {
            v.Width = Math.Round(page.W * PxPerMm * _view);
            v.Height = Math.Round(page.H * PxPerMm * _view);
        }
        ViewVal.Text = $"{_view * 100:0}%";
    }

    /// <summary>Only pages on or near the screen are drawn.</summary>
    private void FindVisible()
    {
        double top = Workspace.VerticalOffset - 400, bottom = Workspace.VerticalOffset + Workspace.ViewportHeight + 400, y = Pages.Margin.Top;
        var seen = new HashSet<int>();
        foreach (var (label, v) in _pages)
        {
            y += label.ActualHeight + label.Margin.Top + label.Margin.Bottom;
            bool on = y + v.Height > top && y < bottom;
            y += v.Height;
            if (on) foreach (var it in v.ItemsHere()) seen.Add(it.Id);
            if (on == v.OnScreen) continue;
            v.OnScreen = on;
            v.InvalidateVisual();
        }
        _pictures.Keep(seen);
    }

    private double FitScale()
    {
        var p = Layout.PageSize(S);
        return Math.Clamp(Math.Min((Workspace.ActualWidth - 80) / (p.W * PxPerMm), (Workspace.ActualHeight - 100) / (p.H * PxPerMm)), 0.3, 4);
    }

    private void FitView() { SizePages(); Dispatcher.BeginInvoke(FindVisible, DispatcherPriority.Loaded); }

    private void SetView(double v)
    {
        _autoFit = false;
        _view = Math.Clamp(v, 0.3, 4);
        FitView();
    }

    private void ScrollToPrimary()
    {
        int slot = _session.Slots().FindIndex(i => i.Id == _session.Primary);
        if (slot < 0 || slot / S.PerPage >= _pages.Count) return;
        var v = _pages[slot / S.PerPage].View;
        Dispatcher.BeginInvoke(() => v.BringIntoView(), DispatcherPriority.Loaded);
    }

    // ---------------------------------------------------------------- adding files

    private void BindFiles()
    {
        AddBtn.Click += (_, _) => Browse();
        DragEnter += (_, e) => ShowDrop(e);
        DragOver += (_, e) => ShowDrop(e);
        DragLeave += (_, e) =>
        {
            var p = e.GetPosition(Root);
            if (p.X <= 0 || p.Y <= 0 || p.X >= Root.ActualWidth || p.Y >= Root.ActualHeight || e.OriginalSource == this) DropOverlay.Visibility = Visibility.Collapsed;
        };
        Drop += (_, e) =>
        {
            DropOverlay.Visibility = Visibility.Collapsed;
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files) { e.Handled = true; Activate(); AddFiles(files); }
        };
    }

    private void ShowDrop(DragEventArgs e)
    {
        bool files = e.Data.GetDataPresent(DataFormats.FileDrop) && _work == null;
        if (!files && e.Data.GetDataPresent(RowFormat)) { e.Effects = DragDropEffects.None; return; }
        e.Effects = files ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
        DropOverlay.Visibility = files ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Browse()
    {
        var d = new OpenFileDialog { Filter = ImageFiles.DialogFilter, Multiselect = true, Title = "Add images or PDFs" };
        if (d.ShowDialog(this) == true) AddFiles(d.FileNames);
    }

    private void Paste()
    {
        try
        {
            if (Clipboard.ContainsFileDropList()) { AddFiles(Clipboard.GetFileDropList().Cast<string>().ToArray()); return; }
            byte[]? png = Clipboard.GetData("PNG") is MemoryStream s ? s.ToArray() : null; // keeps see-through parts
            if (png == null && Clipboard.GetImage() is { } b)
            {
                var ms = new MemoryStream();
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(b, PixelFormats.Bgr24, null, 0)));
                enc.Save(ms);
                png = ms.ToArray();
            }
            if (png == null) { Say("There is no picture or file to paste."); return; }
            _ = AddFiles([($"pasted-{DateTime.Now:yyyy-MM-dd-HH-mm-ss}.png", png)], 0);
        }
        catch (System.Runtime.InteropServices.ExternalException) { Say("Another program is using the clipboard. Try again."); }
    }

    public void AddFiles(string[] paths)
    {
        var all = paths.SelectMany(p =>
        {
            if (!Directory.Exists(p)) return [p];
            try { return Directory.GetFiles(p).Where(ImageFiles.IsSupported); } // a folder: the pictures in it
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
        }).ToList();
        var good = all.Where(ImageFiles.IsSupported).ToList();
        if (good.Count == 0) { Say(all.Count > 0 ? "Those files are not images or PDFs." : "No images or PDFs found."); return; }
        _ = AddFiles(Session.SortByName(good, p => Path.GetFileName(p)).Select(p => (p, (byte[]?)null)).ToList(), all.Count - good.Count);
    }

    private async Task AddFiles(IReadOnlyList<(string Path, byte[]? Data)> files, int skipped)
    {
        if (_work != null) return;
        var res = new List<Item>?[files.Count];
        var failed = new List<string>();
        bool cancelled = false;
        using var work = Begin(files.Count == 1 ? $"Opening {Path.GetFileName(files[0].Path)}…" : $"Loading images… 0 / {files.Count}", delay: true);
        try
        {
            int done = 0;
            await Parallel.ForEachAsync(Enumerable.Range(0, files.Count), new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount - 1, 1, 6), CancellationToken = work.Token }, (i, stop) =>
            {
                string name = Path.GetFileName(files[i].Path);
                try
                {
                    res[i] = ImageFiles.Load(files[i].Path, files[i].Data, Recall, (n, of) =>
                    {
                        if (of > 2) Progress($"Reading {name}, page {n} of {of}…", (done + (double)n / of) / files.Count);
                    }, stop);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception e) { lock (failed) failed.Add($"{name} ({(e is OutOfMemoryException or OverflowException ? "too large" : e.Message.TrimEnd('.'))})"); }
                int d = Interlocked.Increment(ref done);
                if (files.Count > 1) Progress($"Loading images… {d} / {files.Count}", (double)d / files.Count);
                return ValueTask.CompletedTask;
            });
        }
        catch (OperationCanceledException) { cancelled = true; }
        finally { End(); }

        var added = res.Where(r => r != null).SelectMany(r => r!).ToList();
        added.ForEach(_session.Add);
        var say = new List<string>();
        if (cancelled) say.Add("Stopped.");
        if (added.Count > 0) say.Add($"Added {added.Count} image{(added.Count == 1 ? "" : "s")}{(files.Any(f => ImageFiles.IsPdf(f.Path)) ? " / PDF pages" : "")}.");
        int restored = added.Count(i => !i.Adj.IsDefault);
        if (restored > 0) say.Add($"Restored saved adjustments for {restored}.");
        if (failed.Count > 0) say.Add($"Could not read {failed.Count}: {string.Join(", ", failed.Take(3))}{(failed.Count > 3 ? "…" : "")}");
        if (skipped > 0) say.Add($"Skipped {skipped} other file{(skipped == 1 ? "" : "s")}.");
        if (say.Count > 0) Say(string.Join(" ", say), failed.Count > 0 ? 9 : 4);
        Changed();
    }

    private Adjustments Recall(string key) { lock (_store) return _store.Recall(key); }

    // ---------------------------------------------------------------- printing and saving

    private void BindTopBar()
    {
        SortBtn.Click += (_, _) => { _session.Sort(); Changed(); };
        ClearBtn.Click += (_, _) =>
        {
            int n = _session.Items.Count;
            if (n == 0 || MessageBox.Show(this, $"Remove all {n} images from the layout? (Your files are not touched.)", "Clear all", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
            _session.Clear();
            Changed();
        };
        PrintBtn.Click += (_, _) => Print();
        PdfBtn.Click += (_, _) => Save("pdf");
        PngBtn.Click += (_, _) => Save("png");
        JpgBtn.Click += (_, _) => Save("jpg");
        AboutBtn.Click += (_, _) => About();
        BusyCancel.Click += (_, _) => { _work?.Cancel(); BusyCancel.IsEnabled = false; BusyText.Text = "Stopping…"; };
    }

    private void About() => HBit.AboutKit.AboutWindow.Show(this, Assembly.GetExecutingAssembly().GetName().Version!.ToString(2));

    private bool Ready()
    {
        if (_work != null) return false;
        if (_session.Items.Count > 0) return true;
        Say("Add some images first.");
        return false;
    }

    private async void Print()
    {
        if (!Ready()) return;
        var w = new PrintWindow(S, _session.PageCount) { Owner = this };
        if (w.ShowDialog() != true || w.Job is not { } job) return;
        int n = _session.Items.Count;
        await Make("Printing", (r, s, stop) =>
        {
            Printers.Print(r, s, job, $"ImagePrinter - {(n == 1 ? _session.Items[0].Name : $"{n} images")}", (i, of) => Progress($"Printing page {i + 1} of {of}…", (double)i / of), stop);
            int sheets = job.Pages.Length * job.Copies;
            return $"Sent {sheets} page{(sheets == 1 ? "" : "s")} to {job.Printer}.";
        });
    }

    private async void Save(string type)
    {
        if (!Ready()) return;
        var d = new SaveFileDialog { FileName = $"prints-{DateTime.Now:yyyyMMdd-HHmm}.{type}", DefaultExt = type, AddExtension = true, Filter = $"{type.ToUpperInvariant()}|*.{type}", OverwritePrompt = type == "pdf" || _session.PageCount == 1 };
        if (d.ShowDialog(this) != true) return;
        int n = _session.PageCount;
        string[] files = type == "pdf" ? [d.FileName] : Output.ImageNames(d.FileName, n);
        int there = files.Count(File.Exists);
        if (files.Length > 1 && there > 0 && MessageBox.Show(this, $"{there} of these files already exist. Replace them?", "Save", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        await Make("Saving", (r, s, stop) =>
        {
            void OnPage(int p) => Progress($"Saving page {p + 1} of {n}…", (double)p / n);
            if (type == "pdf") Output.Pdf(r, s.Dpi, d.FileName, OnPage, stop);
            else Output.Images(r, s.Dpi, files, type == "png", s.Grayscale || s.Enhance, OnPage, stop);
            return type == "pdf" ? $"Saved a PDF with {n} page{(n == 1 ? "" : "s")}." : n == 1 ? $"Saved {Path.GetFileName(files[0])}." : $"Saved {n} {type.ToUpperInvariant()} files.";
        });
    }

    private async Task Make(string what, Func<PageRenderer, PageSettings, CancellationToken, string> job)
    {
        var (r, s) = (new PageRenderer(_session, new TextPainter()), S with { });
        using var work = Begin($"{what}…");
        try { Say(await Output.OnOwnThread(() => job(r, s, work.Token))); }
        catch (OperationCanceledException) { Say("Stopped."); }
        catch (Exception e)
        {
            string why = e is OutOfMemoryException ? "there is not enough memory. Close other programs or choose a lower quality." : (e.InnerException is IOException inner && e is not IOException ? inner : e).Message;
            MessageBox.Show(this, $"{what} failed: {why}", "ImagePrinter", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { End(); GC.Collect(); }
    }

    // ---------------------------------------------------------------- busy and messages

    private CancellationTokenSource Begin(string text, bool delay = false)
    {
        _work = new CancellationTokenSource();
        var mine = _work;
        BusyText.Text = text;
        BusyBar.Value = 0;
        BusyBar.IsIndeterminate = true;
        BusyCancel.IsEnabled = true;
        if (!delay) Busy.Visibility = Visibility.Visible;
        // Short work would only make the screen flash.
        else _ = Task.Delay(300).ContinueWith(_ => { if (_work == mine) Busy.Visibility = Visibility.Visible; }, TaskScheduler.FromCurrentSynchronizationContext());
        return _work;
    }

    private void End()
    {
        _work = null;
        Busy.Visibility = Visibility.Collapsed;
    }

    private void Progress(string text, double part) => Dispatcher.BeginInvoke(() =>
    {
        if (_work == null || _work.IsCancellationRequested) return;
        BusyText.Text = text;
        BusyBar.IsIndeterminate = false;
        BusyBar.Value = part;
    });

    private void Say(string text, double seconds = 4)
    {
        ToastText.Text = text;
        Toast.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Interval = TimeSpan.FromSeconds(seconds);
        _toastTimer.Start();
    }

    // ---------------------------------------------------------------- keys

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (_work != null) { if (e.Key == Key.Escape) BusyCancel.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); return; }
        var mods = Keyboard.Modifiers;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        bool typing = Keyboard.FocusedElement is TextBoxBase;
        bool ctrl = mods == ModifierKeys.Control;
        Action? act = null;
        if (ctrl && key == Key.P) act = Print;
        else if (ctrl && key == Key.O) act = Browse;
        else if (key == Key.F1) act = About;
        else if (typing) return;
        else if (ctrl && key == Key.V) act = Paste;
        else if (ctrl && key == Key.A) act = () => { _session.SelectAll(); SelectionChanged(false); };
        else if (mods == ModifierKeys.Alt && _session.Selected.Count > 0 && key is Key.Up or Key.Down or Key.Home or Key.End && mods == ModifierKeys.Alt)
            act = () =>
            {
                switch (key)
                {
                    case Key.Up: _session.MoveUp(); break;
                    case Key.Down: _session.MoveDown(); break;
                    case Key.Home: _session.MoveFirst(); break;
                    default: _session.MoveLast(); break;
                }
                Changed();
                ScrollToPrimary();
            };
        else if (key is Key.Delete or Key.Back && mods == ModifierKeys.None && _session.Selected.Count > 0) act = RemoveSelected;
        else if (key == Key.Escape) act = () => { _session.SelectNone(); SelectionChanged(); };
        else if (key is Key.Up or Key.Down or Key.Left or Key.Right && mods is ModifierKeys.None or ModifierKeys.Shift && _session.Items.Count > 0
                 && Keyboard.FocusedElement is not (Slider or ComboBox or ComboBoxItem))
            act = () =>
            {
                int i = _session.Items.FindIndex(x => x.Id == _session.Primary);
                if (mods == ModifierKeys.Shift && _session.Selected.Count > 1)
                {
                    // Shift grows the range from the image it started at.
                    var sel = _session.SelectedItems.Select(x => _session.Items.IndexOf(x)).ToList();
                    i = sel[0] < i ? sel[0] : sel[^1];
                }
                i = Math.Clamp(i + (key is Key.Down or Key.Right ? 1 : -1), 0, _session.Items.Count - 1);
                _session.Click(_session.Items[i].Id, false, mods == ModifierKeys.Shift);
                SelectionChanged();
                if (_rowOf.TryGetValue(_session.Items[i].Id, out var row)) List.ScrollIntoView(row);
                ScrollToPrimary();
            };
        if (act == null) return;
        e.Handled = true;
        act();
    }
}
