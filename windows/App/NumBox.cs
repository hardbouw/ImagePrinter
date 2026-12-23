using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace ImagePrinter;

/// <summary>A whole number to type or step up and down.</summary>
public sealed class NumBox : DockPanel
{
    private readonly TextBox _text = new() { Width = 58, MinHeight = 0, Padding = new Thickness(8, 4, 4, 4), VerticalContentAlignment = VerticalAlignment.Center };
    private bool _setting;

    public int Min { get; set; } = 1;
    public int Max { get; set; } = 999;
    /// <summary>Report only after Enter, a step button or leaving the box.</summary>
    public bool OnEnter { get; set; }
    public string Label { set => AutomationProperties.SetName(_text, value); }

    /// <summary>The person entered another number.</summary>
    public event Action<int>? Changed;

    public NumBox()
    {
        LastChildFill = false;
        foreach (var (sign, step) in new[] { ("−", -1), ("+", 1) })
        {
            var b = new RepeatButton { Content = sign, Width = 28, Padding = new Thickness(0, 3, 0, 4), Focusable = false, Delay = 400, Interval = 80 };
            AutomationProperties.SetName(b, step < 0 ? "Less" : "More");
            b.Click += (_, _) => Step(step);
            if (step > 0) { Children.Add(_text); _text.Margin = new Thickness(4, 0, 4, 0); }
            Children.Add(b);
        }
        _text.TextChanged += (_, _) => { if (!_setting && !OnEnter) Report(); };
        _text.LostKeyboardFocus += (_, _) => { if (OnEnter) Report(); Show(_value); };
        _text.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Report(); Show(_value); _text.SelectAll(); e.Handled = true; }
            else if (e.Key is Key.Up or Key.Down && Keyboard.Modifiers == ModifierKeys.None) { Step(e.Key == Key.Up ? 1 : -1); e.Handled = true; }
        };
        _text.GotKeyboardFocus += (_, _) => _text.SelectAll();
        Show(_value);
    }

    private int _value = 1;
    public int Value
    {
        get => _value;
        set
        {
            _value = value;
            if (!_text.IsKeyboardFocused) Show(value); // don't change the text under someone's fingers
        }
    }

    private void Show(int v)
    {
        _setting = true;
        _text.Text = v.ToString();
        _setting = false;
    }

    private void Step(int by)
    {
        int v = Math.Clamp(_value + by, Min, Max);
        if (v == _value) return;
        _value = v;
        Show(v);
        Changed?.Invoke(v);
    }

    private void Report()
    {
        if (!int.TryParse(_text.Text, out int v)) return;
        v = Math.Clamp(v, Min, Max);
        if (v == _value) return;
        _value = v;
        Changed?.Invoke(v);
    }
}
