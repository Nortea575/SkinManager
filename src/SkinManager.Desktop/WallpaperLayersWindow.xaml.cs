using System.Windows;
using System.Windows.Controls;

namespace SkinManager.Desktop;

internal partial class WallpaperLayersWindow : Window
{
    private sealed class Choice(WallpaperSceneLayer layer, bool hidden)
    {
        public WallpaperSceneLayer Layer { get; } = layer;
        public bool Hidden { get; set; } = hidden;
        public string Title { get; } = string.Join("  ·  ", new[] { layer.Name, layer.Kind,
            layer.Clock ? AppLocalization.Get("可能是时钟") : null,
            !layer.Visible ? AppLocalization.Get("原本隐藏") : null }.OfType<string>());
    }

    private readonly Choice[] _choices;
    internal string? Selection { get; private set; }

    internal WallpaperLayersWindow(IReadOnlyList<WallpaperSceneLayer> layers, string? selection)
    {
        InitializeComponent();
        var hidden = selection?.Split(',').ToHashSet(StringComparer.Ordinal);
        _choices = layers.Select(layer => new Choice(layer, layer.Visible && hidden?.Contains(layer.Key) == true)).ToArray();
        Layers.ItemsSource = _choices;
        SelectClocks.IsEnabled = _choices.Any(choice => choice.Layer is { Clock: true, Visible: true });
        UpdateCount();
    }

    private void Filter_Changed(object sender, TextChangedEventArgs e)
    {
        var text = Search.Text.Trim();
        Hint.Visibility = text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Layers.Items.Filter = item => ((Choice)item).Title.Contains(text, StringComparison.CurrentCultureIgnoreCase);
    }

    private void Selection_Click(object sender, RoutedEventArgs e) => UpdateCount();

    private void SelectClocks_Click(object sender, RoutedEventArgs e)
    {
        foreach (var choice in _choices.Where(item => item.Layer is { Clock: true, Visible: true })) choice.Hidden = true;
        Layers.Items.Refresh();
        UpdateCount();
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        foreach (var choice in _choices) choice.Hidden = false;
        Layers.Items.Refresh();
        UpdateCount();
    }

    private void UpdateCount() => LocalizedUiText.SetText(Count, "隐藏 {0} / {1}", _choices.Count(item => item.Hidden), _choices.Length);

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        var keys = _choices.Where(item => item.Hidden).Select(item => item.Layer.Key).ToArray();
        Selection = keys.Length == 0 ? null : string.Join(',', keys);
        DialogResult = true;
    }
}
