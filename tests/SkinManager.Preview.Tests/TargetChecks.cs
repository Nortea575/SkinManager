using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using SkinManager.Core;
using SkinManager.Desktop;
using SkinManager.Extensions;
using SkinManager.Market;

namespace SkinManager.Preview.Tests;

internal static class TargetChecks
{
    internal static async Task RunAsync(string root)
    {
        const string id = "sample-target";
        var directory = Directory.CreateDirectory(Path.Combine(root, "targets")).FullName;
        WindowMotion.AnimationEnabledOverrideForTests = false;
        AppThemeService.Initialize(Path.Combine(directory, "theme.json"));
        var library = new SkinStore(Path.Combine(directory, "library"));
        library.Initialize();
        var first = DesktopShellChecks.ReadV2Fixture("Ayanami");
        var second = DesktopShellChecks.ReadV2Fixture("Saya");
        library.Save(first, false);
        library.Save(second, false);
        var path = Path.Combine(directory, "startup-preferences.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            ApplyLastSelectedSkin = true, SkipWallpaperWarning = true, UseHarness = true,
            LastSelectedSkinId = first.Id, HarnessSkinId = second.Id, HarnessTransparency = 71,
            SkinAppearances = new Dictionary<string, string> { [first.Id.ToLowerInvariant()] = "light" },
            HarnessAppearances = new Dictionary<string, string> { [second.Id.ToLowerInvariant()] = "dark" },
            VideoSound = new VideoSound(14, false), HarnessSound = new VideoSound(55, false)
        }));
        var preferences = StartupPreferencesService.CreatePreview(directory);
        Check(preferences.Read().TargetId == "harness", "读取 3.3.x 的应用目标");
        preferences.SelectTarget(id);
        preferences.RecordLastSelectedSkin(second.Id, id);
        preferences.SetSkinAppearance(second.Id, SkinAppearance.Light, id);
        preferences.SetTransparency(id, 43);
        preferences.SetVideoSound(new VideoSound(37, false), id);
        var migrated = preferences.Read();
        Check(migrated.ApplyLastSelectedSkin && migrated.SkipWallpaperWarning && migrated.LastSelectedSkinId == first.Id &&
              migrated.ForTarget("harness") is { Transparency: 71, Sound.Volume: 55 } &&
              migrated.ForTarget("harness").SkinId == second.Id &&
              preferences.ReadSkinAppearance(second.Id, "harness") == SkinAppearance.Dark &&
              preferences.ReadSkinAppearance(first.Id) == SkinAppearance.Light && preferences.ReadVideoSound().EffectiveVolume == 14,
            "保存新目标后保留 Codex、Harness 的皮肤、明暗、透明度、音量及全局选项");

        var feed = new SampleFeed();
        using var http = new HttpClient(feed);
        var extensions = Path.Combine(directory, "extensions");
        var installed = Directory.CreateDirectory(Path.Combine(extensions, "installed"));
        File.WriteAllText(Path.Combine(installed.FullName, "broken.json"), "invalid");
        using var store = new ExtensionStore(extensions, http);
        await store.RefreshAsync(default);
        await store.InstallAsync(store.Catalog.Single(item => item.Id == id), null, default);
        var sample = store.Installed.Single(item => item.Descriptor.Id == id);
        var home = Path.Combine(directory, "harness");
        var manager = new MainWindow(library, App.ReadEmbeddedBasePackage(), Path.Combine(directory, "preview"),
            readRuntimeStatusOnLoad: false, startupPreferencesService: preferences, extensionStore: store,
            harnessInstallation: new HarnessInstallation(home, () => (null, null, false),
                _ => throw new InvalidOperationException("Unexpected Harness command"), http),
            harnessBridge: new HarnessBridge(home), skinMarketClientFactory: () => new SkinMarketClient(new SampleFeed()))
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -5000, Top = -5000,
            ShowInTaskbar = false, ShowActivated = false
        };
        manager.Show();
        try
        {
            const string sampleView = "!!document.getElementById('sample-view')";
            const string codexView = "!!document.documentElement.dataset.fixturePage && !window.__SKIN_MANAGER_PREVIEW__";
            Task WaitForPreview(string script, string label) => Program.WaitUntilAsync(async () =>
                manager.PreviewBrowser.CoreWebView2 != null && manager.PreviewStatus.Visibility == Visibility.Collapsed &&
                await Program.GetWindowRenderer(manager).ExecuteScriptAsync(script) == "true", label);
            static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            async Task OpenMarketAsync(Func<ExtensionMarketWindow, Task> action)
            {
                var task = manager.Dispatcher.InvokeAsync(async () =>
                {
                    var market = manager.OwnedWindows.OfType<ExtensionMarketWindow>().Single();
                    try
                    {
                        await Program.WaitUntilAsync(() => Task.FromResult(market.RefreshCatalogButton.IsEnabled),
                            "拓展市场目录已就绪");
                        await action(market);
                    }
                    finally
                    {
                        if (market.IsVisible) market.Close();
                    }
                }, DispatcherPriority.Background).Task.Unwrap();
                Click(manager.ExtensionMarketButton);
                await task;
            }

            await WaitForPreview(sampleView, "启动时加载外部拓展提供的预览");
            Check(manager.ApplyTargetBox.SelectedItem is ComboBoxItem { Tag: id } &&
                  manager.SelectedName.Text == second.Name && manager.SkinAppearanceBox.SelectedIndex == 1 &&
                  manager.PreviewTransparencyInput.Text == "43" && manager.PreviewHeading.Text.Contains(sample.Descriptor.Name) &&
                  manager.PreviewBaseVersion.Text.Contains("1.0.0") && manager.CodexStatusRow.Visibility == Visibility.Collapsed,
                "启动时按拓展标识恢复皮肤与参数");
            Check(manager.ApplyTargetBox.Items.Cast<ComboBoxItem>().Any(item =>
                item is { Tag: "broken", IsEnabled: false, ToolTip: string { Length: > 0 } }),
                "损坏的拓展保留诊断信息，不妨碍其他目标");
            Click(manager.ApplyRuntimeButton);
            await Program.WaitUntilAsync(() => Task.FromResult(manager.ApplyRuntimeButton.IsEnabled &&
                manager.HarnessStatusText.Text == AppLocalization.Get("已应用")), "通用应用命令和回执");
            var applied = sample.Adapter!.ReadState();
            Check(applied.SkinId == second.Id && applied is { Appearance: SkinAppearance.Light, Transparency: 43, Volume: .37 } &&
                  applied.Revision != null && applied.Revision == applied.AppliedRevision, "传递选中目标的独立应用参数");
            await manager.SetSelectedAppearanceAsync(SkinAppearance.Dark);
            Check(await manager.SetVideoSoundAsync(new VideoSound(19, false)) == null &&
                  sample.Adapter.ReadState() is { Appearance: SkinAppearance.Dark, Transparency: 43, Volume: .19 } &&
                  preferences.ReadVideoSound("harness").EffectiveVolume == 55 && preferences.ReadVideoSound().EffectiveVolume == 14,
                "托盘音量和明暗切换仅作用于当前目标");
            var marker = Path.Combine(extensions, "data", id, "installed.txt");
            var revision = sample.Adapter.ReadState().Revision;
            File.Delete(marker);
            Click(manager.RemoveRuntimeButton);
            Check(await manager.SetVideoSoundAsync(new VideoSound(66, false)) != null &&
                  manager.HarnessStatusText.Text == AppLocalization.Get("操作未完成") &&
                  sample.Adapter.ReadState().Revision == revision && preferences.ReadVideoSound(id).EffectiveVolume == 19,
                "外部停用后不发送恢复和音量请求");
            File.WriteAllText(marker, sample.Descriptor.Version);

            manager.ApplyTargetBox.SelectedItem = manager.CodexTargetItem;
            await WaitForPreview(codexView, "原生预览移除外部拓展脚本");
            Check(manager.SelectedName.Text == first.Name && manager.PreviewTransparencyFollowCheckBox.IsChecked == true &&
                  manager.SkinAppearanceBox.SelectedIndex == 1, "恢复 Codex 偏好并默认跟随皮肤透明度");
            manager.PreviewTransparencyFollowCheckBox.IsChecked = false;
            var input = manager.PreviewTransparencyInput;
            input.Text = "26";
            input.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, Environment.TickCount, input, manager)
                { RoutedEvent = Keyboard.LostKeyboardFocusEvent });
            await OpenMarketAsync(market =>
            {
                market.UpdateLayout();
                Click(Program.FindVisualChildren<Button>(market.ExtensionList)
                    .Single(button => button.Name == "AdapterSelectButton" && (string)button.Tag == id));
                return Task.CompletedTask;
            });
            await WaitForPreview(sampleView, "市场返回新目标并重新加载预览");
            Check(manager.SkinAppearanceBox.SelectedIndex == 2 && preferences.Read().TargetId == id,
                "从市场选回外部目标恢复独立明暗");
            feed.Updated = true;
            await OpenMarketAsync(market => market.RunAdapterAsync(id, remove: false));
            await WaitForPreview(sampleView, "原位更新后加载新版预览");
            var updated = store.Installed.Single(item => item.Descriptor.Id == id);
            Check(!ReferenceEquals(sample.Adapter, updated.Adapter) && manager.PreviewBaseVersion.Text.Contains("1.1.0") &&
                  manager.ApplyTargetBox.SelectedItem is ComboBoxItem { DataContext: ISkinExtension { Version: "1.1.0" } },
                "市场关闭后重新绑定同标识的新拓展实例");
            Click(manager.RemoveRuntimeButton);
            await Program.WaitUntilAsync(() => Task.FromResult(manager.ApplyRuntimeButton.IsEnabled &&
                manager.HarnessStatusText.Text == AppLocalization.Get("已恢复")), "新版拓展恢复原生外观并确认回执");
            await OpenMarketAsync(market => market.RunAdapterAsync(id, remove: true));
            await WaitForPreview(codexView, "卸载当前拓展后恢复原生预览");
            Check(manager.ApplyTargetBox.SelectedItem == manager.CodexTargetItem && preferences.Read().TargetId == "codex" &&
                  manager.SelectedName.Text == first.Name && manager.PreviewTransparencyInput.Text == "26" &&
                  manager.ApplyTargetBox.Items.Cast<ComboBoxItem>().All(item => (string)item.Tag != id),
                "卸载当前目标后自动回到 Codex，清除旧目标入口");
        }
        finally
        {
            manager.Close();
        }
    }

    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
        Console.WriteLine($"通过 {label}");
    }
}
