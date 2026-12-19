using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using SkinManager.Extensions;

namespace SkinManager.Desktop;

public partial class MainWindow
{
    private readonly HarnessInstallation _harnessInstallation;
    private readonly HarnessBridge _harnessBridge;
    private readonly ExtensionStore _extensionStore;
    private ISkinExtension? _extension;
    private ExtensionPreview? _extensionPreview;
    private string? _extensionPreviewError;
    private bool _switchingTarget;
    private bool _extensionError;
    private int? _codexTransparency;
    private bool UsingExtension => _extension is not null;
    private string TargetId { get; set; } = "codex";
    private string TargetName { get; set; } = "Codex";

    public static readonly DependencyProperty TargetIconProperty =
        DependencyProperty.RegisterAttached("TargetIcon", typeof(ImageSource), typeof(MainWindow));
    public static ImageSource? GetTargetIcon(DependencyObject owner) => (ImageSource?)owner.GetValue(TargetIconProperty);
    public static void SetTargetIcon(DependencyObject owner, ImageSource? icon) => owner.SetValue(TargetIconProperty, icon);

    private int _targetIconRequest;

    private async void RefreshTargetIcons()
    {
        var request = ++_targetIconRequest;
        var items = ApplyTargetBox.Items.Cast<ComboBoxItem>().ToArray();
        var ids = items.Select(item => (string)item.Tag).ToArray();
        var icons = await Task.Run(() => ids.Select(PlatformIdentity.Icon).ToArray());
        if (request != _targetIconRequest) return;
        for (var i = 0; i < items.Length; i++) SetTargetIcon(items[i], icons[i]);
    }

    private async void ExtensionMarketButton_Click(object sender, RoutedEventArgs e)
    {
        var market = new ExtensionMarketWindow(_harnessInstallation, _harnessBridge, _extensionStore) { Owner = this };
        string requested;
        _switchingTarget = true;
        try
        {
            requested = market.ShowDialog() == true ? market.SelectedTargetId! : TargetId;
        }
        finally
        {
            _switchingTarget = false;
        }

        var item = RefreshTargetItems(requested, afterMarket: true);
        if ((string)item.Tag != TargetId)
            await SwitchTargetAsync(item);
        else if (UsingExtension)
        {
            // An update may replace both the adapter and its preview under the same ID.
            var sameAdapter = ReferenceEquals(_extension, item.DataContext);
            _extension = (ISkinExtension)item.DataContext;
            TargetName = (string)item.Content;
            _extensionError = false;
            var changed = LoadTargetPreview(sameAdapter);
            RefreshExtensionStatus();
            if (changed) await UpdatePreviewFromOptionsAsync();
        }
    }

    private ComboBoxItem RefreshTargetItems(string requested, bool afterMarket = false)
    {
        _switchingTarget = true;
        try
        {
            while (ApplyTargetBox.Items.Count > 2)
                ApplyTargetBox.Items.RemoveAt(ApplyTargetBox.Items.Count - 1);
            if (afterMarket || requested == (string)HarnessTargetItem.Tag) InspectTarget(HarnessTargetItem);
            foreach (var installed in _extensionStore.Installed)
            {
                var item = new ComboBoxItem
                {
                    Tag = installed.Descriptor.Id,
                    Content = PlatformIdentity.DisplayName(installed.Descriptor.Id, installed.Descriptor.Name),
                    ContentTemplate = (DataTemplate)FindResource("ApplyTargetTemplate"),
                    DataContext = installed.Adapter,
                    ToolTip = installed.Error,
                    IsEnabled = installed.Adapter is not null
                };
                ToolTipService.SetShowOnDisabled(item, true);
                InspectTarget(item);
                ApplyTargetBox.Items.Add(item);
            }

            var selected = ApplyTargetBox.Items.Cast<ComboBoxItem>()
                .FirstOrDefault(item => (string)item.Tag == requested && item.IsEnabled) ?? CodexTargetItem;
            ApplyTargetBox.SelectedItem = selected;
            RefreshTargetIcons();
            return selected;
        }
        finally
        {
            _switchingTarget = false;
        }
    }

    private void ApplyTargetBox_DropDownOpened(object sender, EventArgs e)
    {
        RefreshTargetIcons();
        foreach (ComboBoxItem item in ApplyTargetBox.Items)
            InspectTarget(item);
    }

    private static void InspectTarget(ComboBoxItem item)
    {
        if (item.DataContext is not ISkinExtension adapter) return;
        var unavailable = UnavailableReason(adapter);
        item.IsEnabled = unavailable is null;
        item.ToolTip = unavailable ?? item.Content;
    }

    private static string? UnavailableReason(ISkinExtension adapter)
    {
        try
        {
            var status = adapter.Inspect();
            return status.Enabled ? null : status.Detail ?? AppLocalization.Get("拓展暂不可用");
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    private async void ApplyTargetBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_hasLoaded || _switchingTarget || ApplyTargetBox.SelectedItem is not ComboBoxItem item ||
            (string)item.Tag == TargetId) return;

        InspectTarget(item);
        if (!item.IsEnabled)
        {
            ApplyTargetBox.SelectedItem = ApplyTargetBox.Items.Cast<ComboBoxItem>().First(t => (string)t.Tag == TargetId);
            SetStartupStatus((string)item.ToolTip);
            return;
        }
        await SwitchTargetAsync(item);
    }

    private async Task SwitchTargetAsync(ComboBoxItem item)
    {
        StartupPreferencesState preferences;
        try
        {
            preferences = _startupPreferencesService.Read();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            PresentTarget(item, new(false, false, (string)item.Tag, new()));
            SetStartupStatus(AppLocalization.Format("无法切换应用目标。{0}", ex.Message));
            await UpdatePreviewFromOptionsAsync();
            return;
        }

        PresentTarget(item, preferences);
        _isMissingStartupSkin = false;
        _startupStatusMessage = null;
        try
        {
            _startupPreferencesService.SelectTarget(TargetId);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            SetStartupStatus(AppLocalization.Format("无法保存应用目标。{0}", ex.Message));
        }

        var skinId = preferences.ForTarget(TargetId).SkinId;
        var selected = _skins.FirstOrDefault(card =>
            string.Equals(card.Entry.Id, skinId, StringComparison.OrdinalIgnoreCase));
        if (selected is not null && selected != SkinList.SelectedItem)
        {
            RevealLibraryCard(selected);
            SetSkinSelectionSilently(selected);
            SkinList.ScrollIntoView(selected);
        }
        else if (skinId is not null && selected is null)
        {
            SetSkinSelectionSilently(null);
            _isMissingStartupSkin = true;
            SetStartupStatus(AppLocalization.Format("上次选择的皮肤“{0}”已删除或不可用。请在管理器中选择其他皮肤。", skinId));
        }
        else
        {
            if (UsingExtension && skinId is null && _selectedPackage is { } initial)
                RememberLastSelectedSkin(initial.Id);
            await UpdatePreviewFromOptionsAsync();
        }
        if (!UsingExtension) await RefreshRuntimeStatusAsync();
    }

    private void PresentTarget(ComboBoxItem item, StartupPreferencesState preferences)
    {
        Interlocked.Increment(ref _runtimeStatusSequence);
        _switchingTarget = true;
        try
        {
            _extension = item.DataContext as ISkinExtension;
            TargetId = (string)item.Tag;
            TargetName = (string)item.Content;
            _extensionError = false;
            _appearanceSkinId = null;
            var codex = UsingExtension ? Visibility.Collapsed : Visibility.Visible;
            CodexTargetRow.Visibility = CodexStatusRow.Visibility = codex;
            SelectRuntimeTargetButton.Visibility = AdvancedSettingsExpander.Visibility = codex;
            HarnessStatusRow.Visibility = UsingExtension ? Visibility.Visible : Visibility.Collapsed;
            var transparency = UsingExtension ? preferences.ForTarget(TargetId).Transparency : _codexTransparency;
            _previewTransparency = transparency ?? 30;
            PreviewTransparencyFollowCheckBox.IsChecked = transparency is null;
            RestoreTransparencyInput();
            UpdateTransparencyControls();
            LoadTargetPreview();
            if (UsingExtension) RefreshExtensionStatus();
            UpdateRuntimeControls();
        }
        finally
        {
            _switchingTarget = false;
        }
    }

    private bool LoadTargetPreview(bool sameAdapter = false)
    {
        var previous = _extensionPreview;
        _extensionPreviewError = null;
        try
        {
            var preview = _extension?.LoadPreview();
            // Reuse a frame only for the same adapter. Different targets can ship identical scripts.
            if (!sameAdapter || preview != previous) _extensionPreview = preview;
        }
        catch (Exception ex)
        {
            _extensionPreview = null;
            _extensionPreviewError = ex.Message;
        }

        UpdatePreviewHeading();
        UpdatePreviewBaseLabels();
        if (ReferenceEquals(_extensionPreview, previous)) return false;

        _previewNeedsRefresh = true;
        if (!_showingOriginal && !_previewClosed) PreviewBrowser.Visibility = Visibility.Collapsed;
        return true;
    }

    private void UpdatePreviewHeading() =>
        PreviewHeading.Text = UsingExtension && _extensionPreview is null ? AppLocalization.Get("Codex 示意预览") :
            _isEditing ? AppLocalization.Get("草稿预览") : UsingExtension
                ? AppLocalization.Format("{0} 预览", TargetName) : AppLocalization.Get("预览");

    private void SaveTargetTransparency()
    {
        int? transparency = PreviewTransparencyFollowCheckBox.IsChecked == true ? null : _previewTransparency;
        if (!UsingExtension)
        {
            _codexTransparency = transparency;
            return;
        }

        try
        {
            _startupPreferencesService.SetTransparency(TargetId, transparency);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            SetStartupStatus(AppLocalization.Format("无法保存应用透明度。{0}", ex.Message));
        }
    }

    private async Task ApplyExtensionAsync(bool restore, bool appearanceOnly = false)
    {
        var package = _selectedPackage;
        if (_runtimeOperationInProgress || _extension is not { } adapter || (!restore && package is null)) return;
        SetRuntimeOperationInProgress(true);
        _extensionError = false;
        try
        {
            if (UnavailableReason(adapter) is { } reason)
            {
                ShowExtensionError(reason);
                return;
            }

            if (restore)
            {
                ShowExtensionStatus("正在恢复", AppLocalization.Get("正在恢复原生外观…"), "Accent");
                await adapter.RestoreAsync(CancellationToken.None);
            }
            else
            {
                double? transparency = PreviewTransparencyFollowCheckBox.IsChecked == true ? null : _previewTransparency;
                if (appearanceOnly)
                {
                    var state = adapter.ReadState();
                    if (!string.Equals(state.SkinId, package!.Id, StringComparison.OrdinalIgnoreCase)) return;
                    transparency = state.Transparency;
                }
                else
                {
                    RememberLastSelectedSkin(package!.Id);
                }
                ShowExtensionStatus("正在应用", package.Name, "Accent");
                await adapter.ApplyAsync(package, PreferredSkinAppearance(package),
                    transparency, ReadVideoSound().EffectiveVolume / 100d, CancellationToken.None);
            }
            RefreshExtensionStatus();
        }
        catch (Exception ex)
        {
            ShowExtensionError(ex.Message);
        }
        finally
        {
            SetRuntimeOperationInProgress(false);
        }
    }

    private void RefreshExtensionStatus()
    {
        if (_extensionError || _extension is null) return;
        if (UnavailableReason(_extension) is { } reason)
        {
            ShowExtensionStatus("操作未完成", reason, "ErrorText");
            return;
        }
        try
        {
            var state = _extension.ReadState();
            if (string.IsNullOrEmpty(state.Revision))
            {
                ShowExtensionStatus(state.Connected ? "已连接，尚未应用" : "已就绪",
                    AppLocalization.Format("选择皮肤后即可应用到 {0}。", TargetName), "Accent");
                return;
            }

            var synced = state.Connected && state.AppliedRevision == state.Revision;
            var name = _skins.FirstOrDefault(card =>
                string.Equals(card.Entry.Id, state.SkinId, StringComparison.OrdinalIgnoreCase))?.Entry.Name ?? state.SkinId;
            if (synced)
            {
                if (name is null)
                    ShowExtensionStatus("已恢复", AppLocalization.Format("已恢复 {0} 原生外观。", TargetName), "SuccessText");
                else
                    ShowExtensionStatus("已应用", AppLocalization.Format("{0} 当前皮肤为“{1}”。", TargetName, name), "SuccessText");
            }
            else if (state.Connected)
            {
                ShowExtensionStatus("已连接，等待同步", name is null
                    ? AppLocalization.Get("正在恢复原生外观…") : AppLocalization.Format("正在同步“{0}”。", name), "Accent");
            }
            else
            {
                ShowExtensionStatus("待同步", name is null
                    ? AppLocalization.Get("已保存恢复请求。拓展连接后将恢复原生外观。")
                    : AppLocalization.Format("已保存“{0}”。打开 {1} 后将自动同步。", name, TargetName), "WarningText");
            }
        }
        catch (Exception ex)
        {
            ShowExtensionError(ex.Message);
        }
    }

    private void ShowExtensionError(string message)
    {
        _extensionError = true;
        ShowExtensionStatus("操作未完成", message, "ErrorText");
    }

    private void ShowExtensionStatus(string label, string message, string color)
    {
        HarnessStatusIndicator.SetResourceReference(Ellipse.FillProperty, color);
        HarnessStatusText.SetResourceReference(TextBlock.ForegroundProperty, color);
        HarnessStatusText.Text = AppLocalization.Get(label);
        HarnessStatusMessage.Text = message;
    }
}
