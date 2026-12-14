using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace SkinManager.Desktop;

internal partial class QuickColorWindow : Window
{
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(90) };
    private readonly CssRgba _original;
    private readonly CssRgba? _reference;
    private readonly bool _surface;
    private readonly bool _readOnly;
    private readonly Func<string, Task> _preview;
    private bool _syncing;

    internal string ColorValue => ColorPickerMath.ToCssHex(Picker.SelectedColor);

    internal QuickColorWindow(string key, string name, string scope, ResolvedSkin resolved, bool readOnly,
        Func<string, Task> preview)
    {
        InitializeComponent();
        Icon = App.ReadApplicationIcon();
        WindowMotion.Attach(this, animateWindow: true, animateClose: false, animateButtonPress: true);
        _preview = preview;
        _readOnly = readOnly;
        _surface = key.StartsWith("color.surface.", StringComparison.Ordinal);
        var referenceKey = _surface ? "color.text.primary" : "color.surface.window";
        if (CssColorParser.TryParse(resolved.Colors.GetValueOrDefault(referenceKey), out var reference))
            _reference = reference;
        CssColorParser.TryParse(resolved.Colors[key], out _original);
        ColorName.Text = name;
        ScopeHint.Text = scope;
        OriginalColor.Background = new SolidColorBrush(ColorPickerMath.ToMediaColor(_original));
        Picker.SetColor(_original);
        _debounce.Tick += Preview_Tick;
        Closed += (_, _) => _debounce.Stop();
        Picker_ColorChanged(Picker, EventArgs.Empty);
    }

    private void Picker_ColorChanged(object? sender, EventArgs e)
    {
        _syncing = true;
        HexInput.Text = ColorValue;
        _syncing = false;
        UpdateChoice();
    }

    private void HexInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncing) return;
        var text = HexInput.Text.Trim();
        if (!CssColorParser.TryParse(text.StartsWith('#') ? text : "#" + text, out var value))
        {
            _debounce.Stop();
            SaveColor.IsEnabled = false;
            Feedback.SetResourceReference(TextBlock.ForegroundProperty, "WarningText");
            Feedback.Text = AppLocalization.Get("请输入有效的十六进制颜色。");
            return;
        }
        Picker.SetColor(value);
        UpdateChoice();
    }

    private void UpdateChoice()
    {
        var next = Picker.SelectedColor;
        NewColor.Background = new SolidColorBrush(ColorPickerMath.ToMediaColor(next));
        SaveColor.IsEnabled = !_readOnly && next != _original;
        Feedback.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryText");
        if (_readOnly)
            Feedback.Text = AppLocalization.Get("此皮肤为只读，请先创建副本。");
        else if (_reference is { Alpha: 255 } reference && next.Alpha == 255)
        {
            var ratio = ColorPickerMath.Contrast(next, reference);
            Feedback.Text = AppLocalization.Format(_surface ? "与主要文字的对比度 {0:0.00}∶1" : "与窗口底色的对比度 {0:0.00}∶1", ratio);
            if (ratio < 4.5) Feedback.SetResourceReference(TextBlock.ForegroundProperty, "WarningText");
        }
        else
            Feedback.Text = AppLocalization.Get("保存后可重新应用到客户端。");
        _debounce.Stop();
        if (IsVisible) _debounce.Start();
    }

    private async void Preview_Tick(object? sender, EventArgs e)
    {
        _debounce.Stop();
        try { await _preview(ColorValue); }
        catch (Exception error) when (error is InvalidDataException or IOException or InvalidOperationException or OperationCanceledException)
        {
            Feedback.Text = AppLocalization.Get(error.Message);
            Feedback.SetResourceReference(TextBlock.ForegroundProperty, "WarningText");
        }
    }

    private void SaveColor_Click(object sender, RoutedEventArgs e)
    {
        if (SaveColor.IsEnabled) DialogResult = true;
    }
}
