using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;
using SkinManager.Extensions;

namespace SkinManager.Desktop;

public partial class MainWindow
{
    private readonly HarnessInstallation _harnessInstallation;
    private readonly HarnessBridge _harnessBridge;
    private HarnessPreview? _harnessPreview;
    private string? _harnessPreviewError;
    private bool _useHarness;
    private bool _switchingTarget;
    private bool _harnessError;
    private int? _codexTransparency;

    private async void ExtensionMarketButton_Click(object sender, RoutedEventArgs e)
    {
        var market = new ExtensionMarketWindow(_harnessInstallation, _harnessBridge) { Owner = this };
        var selectHarness = market.ShowDialog() == true;
        var installedVersion = DetectHarness();
        if (_useHarness)
        {
            if (installedVersion is null)
            {
                ApplyTargetBox.SelectedIndex = 0;
                return;
            }

            // An upgrade can replace the current template without changing the selected target.
            var changed = LoadTargetPreview(installedVersion);
            _harnessError = false;
            RefreshHarnessStatus();
            if (changed) await UpdatePreviewFromOptionsAsync();
        }
        else if (selectHarness && installedVersion is not null)
            ApplyTargetBox.SelectedItem = HarnessTargetItem;
    }

    private void ApplyTargetBox_DropDownOpened(object sender, EventArgs e) => DetectHarness();

    private string? DetectHarness()
    {
        try
        {
            var status = _harnessInstallation.Inspect();
            HarnessTargetItem.IsEnabled = status.Compatible && status.Enabled && status.InstalledVersion is not null;
            HarnessTargetItem.ToolTip = HarnessTargetItem.IsEnabled ? null
                : AppLocalization.Get("请先在拓展市场安装并启用 DeepSeek Harness 拓展。");
            return HarnessTargetItem.IsEnabled ? status.InstalledVersion : null;
        }
        catch (Exception ex)
        {
            HarnessTargetItem.IsEnabled = false;
            HarnessTargetItem.ToolTip = ex.Message;
            return null;
        }
    }

    private async void ApplyTargetBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_hasLoaded || _switchingTarget) return;
        var harness = ApplyTargetBox.SelectedItem == HarnessTargetItem;
        if (harness == _useHarness) return;
        var installedVersion = harness ? DetectHarness() : null;
        if (harness && installedVersion is null)
        {
            ApplyTargetBox.SelectedIndex = 0;
            SetStartupStatus((string)HarnessTargetItem.ToolTip);
            return;
        }
        try
        {
            var preferences = _startupPreferencesService.Read();
            _startupPreferencesService.SelectTarget(harness);
            PresentTarget(installedVersion, preferences);
            _isMissingStartupSkin = false;
            _startupStatusMessage = null;
            var skinId = harness ? preferences.HarnessSkinId : preferences.LastSelectedSkinId;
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
                await UpdatePreviewFromOptionsAsync();
            }
            if (harness && skinId is null && _selectedPackage is { } initial)
                RememberLastSelectedSkin(initial.Id);
            if (!harness)
                await RefreshRuntimeStatusAsync();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            ApplyTargetBox.SelectedIndex = _useHarness ? 1 : 0;
            SetStartupStatus(AppLocalization.Format("无法切换应用目标。{0}", ex.Message));
        }
    }

    private void PresentTarget(string? installedVersion, StartupPreferencesState preferences)
    {
        var harness = installedVersion is not null;
        Interlocked.Increment(ref _runtimeStatusSequence);
        _switchingTarget = true;
        try
        {
            _useHarness = harness;
            _harnessError = false;
            _appearanceSkinId = null;
            ApplyTargetBox.SelectedIndex = harness ? 1 : 0;
            var codex = harness ? Visibility.Collapsed : Visibility.Visible;
            CodexTargetRow.Visibility = CodexStatusRow.Visibility = codex;
            SelectRuntimeTargetButton.Visibility = AdvancedSettingsExpander.Visibility = codex;
            HarnessStatusRow.Visibility = harness ? Visibility.Visible : Visibility.Collapsed;
            var transparency = harness ? preferences.HarnessTransparency : _codexTransparency;
            _previewTransparency = transparency ?? 30;
            PreviewTransparencyFollowCheckBox.IsChecked = transparency is null;
            RestoreTransparencyInput();
            UpdateTransparencyControls();
            LoadTargetPreview(installedVersion);
            if (harness) RefreshHarnessStatus();
            UpdateRuntimeControls();
        }
        finally
        {
            _switchingTarget = false;
        }
    }

    private bool LoadTargetPreview(string? installedVersion)
    {
        var previous = _harnessPreview;
        _harnessPreviewError = null;
        try
        {
            _harnessPreview = installedVersion is null ? null : _harnessInstallation.LoadPreview(installedVersion);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            _harnessPreview = null;
            _harnessPreviewError = ex.Message;
        }

        UpdatePreviewHeading();
        UpdatePreviewBaseLabels();
        if (_harnessPreview == previous) return false;

        _previewNeedsRefresh = true;
        if (!_showingOriginal && !_previewClosed) PreviewBrowser.Visibility = Visibility.Collapsed;
        return true;
    }

    private void UpdatePreviewHeading() =>
        PreviewHeading.Text = AppLocalization.Get(_useHarness && _harnessPreview is null ? "Codex 示意预览" :
            _isEditing ? "草稿预览" : _useHarness ? "DeepSeek Harness 预览" : "预览");

    private void SaveTargetTransparency()
    {
        int? transparency = PreviewTransparencyFollowCheckBox.IsChecked == true ? null : _previewTransparency;
        if (!_useHarness)
        {
            _codexTransparency = transparency;
            return;
        }
        try
        {
            _startupPreferencesService.SetHarnessTransparency(transparency);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            SetStartupStatus(AppLocalization.Format("无法保存应用透明度。{0}", ex.Message));
        }
    }

    private async Task ApplyHarnessAsync(bool restore, bool appearanceOnly = false)
    {
        var package = _selectedPackage;
        if (_runtimeOperationInProgress || (!restore && package is null)) return;
        SetRuntimeOperationInProgress(true);
        _harnessError = false;
        try
        {
            if (DetectHarness() is null)
            {
                ShowHarnessError((string)HarnessTargetItem.ToolTip);
                return;
            }

            if (restore)
            {
                ShowHarnessStatus("正在恢复", AppLocalization.Get("正在恢复原生外观…"), "Accent");
                await _harnessBridge.RestoreAsync(CancellationToken.None);
            }
            else
            {
                double? transparency = PreviewTransparencyFollowCheckBox.IsChecked == true ? null : _previewTransparency;
                if (appearanceOnly)
                {
                    var state = _harnessBridge.Inspect();
                    if (!string.Equals(state.SkinId, package!.Id, StringComparison.OrdinalIgnoreCase)) return;
                    transparency = state.Transparency;
                }
                else
                {
                    RememberLastSelectedSkin(package!.Id);
                }
                ShowHarnessStatus("正在应用", package.Name, "Accent");
                await _harnessBridge.ApplyAsync(package, PreferredSkinAppearance(package),
                    transparency, ReadVideoSound().EffectiveVolume / 100d, CancellationToken.None);
            }
            RefreshHarnessStatus();
        }
        catch (Exception ex)
        {
            ShowHarnessError(ex.Message);
        }
        finally
        {
            SetRuntimeOperationInProgress(false);
        }
    }

    private void RefreshHarnessStatus()
    {
        if (_harnessError) return;
        try
        {
            var state = _harnessBridge.Inspect();
            if (string.IsNullOrEmpty(state.Revision))
            {
                ShowHarnessStatus(state.Connected ? "已连接，尚未应用" : "已就绪",
                    AppLocalization.Get("选择皮肤后即可应用到 DeepSeek Harness 主工作区。"), "Accent");
                return;
            }

            var synced = state.Connected && state.AppliedRevision == state.Revision;
            var name = _skins.FirstOrDefault(card =>
                string.Equals(card.Entry.Id, state.SkinId, StringComparison.OrdinalIgnoreCase))?.Entry.Name ?? state.SkinId;
            if (synced)
            {
                if (name is null)
                    ShowHarnessStatus("已恢复", AppLocalization.Get("已恢复 DeepSeek Harness 原生外观。"), "SuccessText");
                else
                    ShowHarnessStatus("已应用", AppLocalization.Format("DeepSeek Harness 当前皮肤为“{0}”。", name), "SuccessText");
            }
            else if (state.Connected)
            {
                ShowHarnessStatus("已连接，等待同步", name is null
                    ? AppLocalization.Get("正在恢复原生外观…") : AppLocalization.Format("正在同步“{0}”。", name), "Accent");
            }
            else
            {
                ShowHarnessStatus("待同步", name is null
                    ? AppLocalization.Get("已保存恢复请求。拓展连接后将恢复原生外观。")
                    : AppLocalization.Format("已保存“{0}”。打开 DeepSeek Harness 后将自动同步。", name), "WarningText");
            }
        }
        catch (Exception ex)
        {
            ShowHarnessError(ex.Message);
        }
    }

    private void ShowHarnessError(string message)
    {
        _harnessError = true;
        ShowHarnessStatus("操作未完成", message, "ErrorText");
    }

    private void ShowHarnessStatus(string label, string message, string color)
    {
        HarnessStatusIndicator.SetResourceReference(Ellipse.FillProperty, color);
        HarnessStatusText.SetResourceReference(TextBlock.ForegroundProperty, color);
        HarnessStatusText.Text = AppLocalization.Get(label);
        HarnessStatusMessage.Text = message;
    }
}
