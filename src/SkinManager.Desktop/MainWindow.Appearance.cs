using System.IO;
using System.Windows;
using System.Windows.Controls;
using SkinManager.Core;
using SkinManager.Runtime;

namespace SkinManager.Desktop;

public partial class MainWindow
{
    private string? _appearanceSkinId;
    private SkinAppearance _skinAppearance = SkinAppearance.System;
    private bool _updatingSkinAppearance;

    private SkinAppearance PreferredSkinAppearance(SkinPackage package)
    {
        if (package.Definition.FormatVersion == 1)
        {
            return package.Appearance;
        }

        if (!package.IsDualAppearance)
        {
            return package.ResolveAppearance(SkinAppearance.System);
        }

        if (!string.Equals(_appearanceSkinId, package.Id, StringComparison.OrdinalIgnoreCase))
        {
            _appearanceSkinId = package.Id;
            try
            {
                _skinAppearance = _startupPreferencesService.ReadSkinAppearance(package.Id, TargetId);
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                _skinAppearance = SkinAppearance.System;
                SetStartupStatus(AppLocalization.Format("无法读取皮肤外观选择：{0}", exception.Message));
            }
        }

        return _skinAppearance;
    }

    private static string PackageAppearanceLabel(SkinPackage package)
    {
        if (package.Definition.FormatVersion == 1)
        {
            return TranslateAppearance(package.Appearance);
        }

        return AppLocalization.Get(package.ResolveAppearance(SkinAppearance.System) switch
        {
            SkinAppearance.Light => "仅浅色",
            SkinAppearance.Dark => "仅深色",
            _ => "深浅双模式"
        });
    }

    private (SkinAppearance Appearance, bool CanSwitch) GetTraySkinAppearance() => _selectedPackage is { } package
        ? (PreferredSkinAppearance(package), package.IsDualAppearance && !_runtimeOperationInProgress && !_isBusy && !_isEditing)
        : (SkinAppearance.System, false);

    private Task SetTraySkinAppearanceAsync(SkinAppearance appearance) => SetSelectedAppearanceAsync(appearance);

    private void UpdateSkinAppearanceControls()
    {
        var package = _selectedPackage;
        var (appearance, canSwitch) = GetTraySkinAppearance();
        _updatingSkinAppearance = true;
        try
        {
            SkinAppearanceBox.Visibility = package?.IsDualAppearance == true && !_isEditing
                ? Visibility.Visible : Visibility.Collapsed;
            SkinAppearanceBox.IsEnabled = canSwitch;
            SkinAppearanceBox.SelectedIndex = appearance switch
            {
                SkinAppearance.Light => 1,
                SkinAppearance.Dark => 2,
                _ => 0
            };
            var single = !_isEditing && package is { Definition.FormatVersion: 2, IsDualAppearance: false };
            PreviewLightAppearanceItem.IsEnabled = !single || appearance == SkinAppearance.Light;
            PreviewDarkAppearanceItem.IsEnabled = !single || appearance == SkinAppearance.Dark;
            if (PreviewAppearanceBox.SelectedItem is ComboBoxItem { IsEnabled: false })
            {
                PreviewAppearanceBox.SelectedIndex = 0;
            }
        }
        finally
        {
            _updatingSkinAppearance = false;
        }
    }

    private async void SkinAppearanceBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updatingSkinAppearance && SkinAppearanceBox.SelectedItem is ComboBoxItem { Tag: string mode })
        {
            var appearance = mode switch
            {
                "light" => SkinAppearance.Light,
                "dark" => SkinAppearance.Dark,
                _ => SkinAppearance.System
            };
            await SetSelectedAppearanceAsync(appearance);
        }
    }

    internal async Task SetSelectedAppearanceAsync(SkinAppearance appearance)
    {
        if (_selectedPackage is not { IsDualAppearance: true } package ||
            _runtimeOperationInProgress || _isBusy || _isEditing ||
            PreferredSkinAppearance(package) == appearance)
        {
            return;
        }

        try
        {
            _startupPreferencesService.SetSkinAppearance(package.Id, appearance, TargetId);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            if (UsingExtension)
                ShowExtensionError(exception.Message);
            else
                SetRuntimeError(exception.Message, AppLocalization.Get("无法保存皮肤外观选择。"));
            UpdateSkinAppearanceControls();
            return;
        }

        _skinAppearance = appearance;
        UpdateSkinAppearanceControls();
        if (UsingExtension)
        {
            await ApplyExtensionAsync(restore: false, appearanceOnly: true);
        }
        else if (_lastRuntimeStatus is { State: RuntimeStatusState.Connected } applied &&
            string.Equals(applied.SkinId, package.Id, StringComparison.OrdinalIgnoreCase))
        {
            await ApplySelectedSkinAsync(fromAutostart: false, appearanceTarget: applied);
        }

        await UpdatePreviewFromOptionsAsync();
    }
}
