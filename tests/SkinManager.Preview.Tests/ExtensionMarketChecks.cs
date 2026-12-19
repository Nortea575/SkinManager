using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using SkinManager.Core;
using SkinManager.Desktop;
using SkinManager.Extensions;
using SkinManager.Market;
using SkinManager.Runtime;

namespace SkinManager.Preview.Tests;

internal static class ExtensionMarketChecks
{
    internal static async Task RunAsync(string root)
    {
        WindowMotion.AnimationEnabledOverrideForTests = false;
        AppThemeService.Initialize(Path.Combine(root, "theme.json"));
        var home = Path.Combine(root, "dsh");
        var application = Path.Combine(root, "app");
        var profile = Path.Combine(home, "profiles", "desktop");
        var packages = Path.Combine(profile, "node_modules", HarnessInstallation.PackageName);
        Directory.CreateDirectory(packages);
        var manifest = Path.Combine(profile, "package.json");
        foreach (var relative in new[] { "resources/app.asar", "resources/runtime/cli/bin/dsh.cmd",
                     "resources/runtime/primary-runtime/dependencies/pnpm/bin/pnpm.mjs" })
        {
            var path = Path.Combine(application, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, []);
        }

        var running = true;
        var found = false;
        var clientVersion = "0.3.0-rc.2";
        var commands = 0;
        var cacheMissing = false;
        var cli = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var uninstall = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releases = new FakeReleases();
        using var http = new HttpClient(releases);
        var bridge = new HarnessBridge(home);
        var install = new HarnessInstallation(home,
            () => (found ? Path.Combine(application, "DeepSeek Harness.exe") : null, clientVersion, running),
            start =>
            {
                if (start.ArgumentList.Contains("remove"))
                {
                    File.WriteAllText(manifest, """{"dsh":{"profile":{"bundles":[]}}}""");
                    File.Delete(Path.Combine(packages, "package.json"));
                    return uninstall.Task;
                }
                Require(!running && start.ArgumentList.Contains("add"), "安装只在模拟的 Harness 完全退出后进行");
                commands++;
                if (cacheMissing && start.ArgumentList.Contains("--offline"))
                    throw HarnessCliException.Create(1, "[ERR_PNPM_NO_OFFLINE_META] Failed to resolve example-plugin in package mirror", "");
                if (cacheMissing)
                    Require(start.ArgumentList.Contains("--prefer-offline") && start.ArgumentList.Contains("--ignore-scripts"),
                        "允许联网后仍优先使用本地缓存，禁用安装脚本");
                File.WriteAllText(manifest, """{"dsh":{"profile":{"bundles":["@ancimen/skinmanager-harness"]}}}""");
                File.WriteAllText(Path.Combine(packages, "package.json"),
                    JsonSerializer.Serialize(new { name = HarnessInstallation.PackageName, version = HarnessInstallation.BundledVersion }));
                File.WriteAllBytes(Path.Combine(packages, "client.js"),
                    ExtensionRelease.VerifyPackage(ExtensionRelease.ReadBundled(), HarnessInstallation.BundledVersion)!);
                return cli.Task;
            }, http);

        var output = Program.FindTestOutputDirectory();
        Directory.CreateDirectory(output);
        using var extensions = new ExtensionStore(Path.Combine(root, "extensions"), http);
        string? copied = null;
        var market = new ExtensionMarketWindow(install, bridge, extensions, path => copied = path);
        ShowOffline(market);
        try
        {
            Require(market.DownloadButton.IsVisible && !market.InstallButton.IsVisible,
                "未找到客户端提供官方下载入口");
            await WaitUntilAsync(() => market.ExtensionList.Items.Count == 2);
            market.UpdateLayout();
            var offers = Program.FindVisualChildren<Button>(market.ExtensionList)
                .Where(button => button.Name == "AdapterInstallButton").ToArray();
            Require(offers.Length == 2 && offers[0].IsEnabled && !offers[1].IsEnabled && !extensions.Installed.Any(),
                "打开市场自动列出新拓展，不自动安装，不兼容版本不可安装");
            Require(Program.FindVisualChildren<TextBlock>(market.ExtensionList)
                    .Where(text => text.Name == "ExtensionVersion").All(text => !text.Text.Contains("Ancimen")),
                "第三方拓展不会冒用内置拓展的作者");
            market.MarketScroll.ScrollToEnd();
            await Program.SaveWindowScreenshotAsync(market, Path.Combine(output, "extension-market-catalog.png"));
            var downloading = market.RunAdapterAsync("sample", remove: false);
            await WaitUntilAsync(() => market.InstallProgress.IsVisible && Math.Abs(market.InstallProgress.Value - .43) < .005);
            Require(!market.InstallProgress.IsIndeterminate && market.CancelButton.IsVisible &&
                    !market.DetectButton.IsEnabled && !market.RefreshCatalogButton.IsEnabled && !market.HarnessCard.IsEnabled,
                "确认外部拓展后按下载字节显示进度，禁止并发操作");
            await Program.SaveWindowScreenshotAsync(market, Path.Combine(output, "extension-market-catalog-install.png"));
            Click(market.CancelButton);
            await downloading;
            Require(market.ResultText.Text == "操作已取消。" && !market.InstallProgress.IsVisible && !extensions.Installed.Any(),
                "取消外部拓展下载后保留原目录");
            releases.CatalogOffline = true;
            Click(market.RefreshCatalogButton);
            await WaitUntilAsync(() => market.RefreshCatalogButton.IsEnabled);
            Require(extensions.CatalogError != null && market.CatalogStatus.Text == extensions.CatalogError &&
                    market.ExtensionList.Items.Count == 2 && market.DetectButton.IsEnabled,
                "刷新目录失败时显示原因，保留缓存和本地检测功能");
            releases.CatalogOffline = false;
            releases.PauseCatalog = true;
            var records = Directory.CreateDirectory(Path.Combine(root, "extensions", "installed"));
            File.WriteAllText(Path.Combine(records.FullName, "broken.json"), "invalid");
            using var cachedStore = new ExtensionStore(Path.Combine(root, "extensions"), http);
            var cached = new ExtensionMarketWindow(install, bridge, cachedStore);
            ShowOffline(cached);
            await WaitUntilAsync(() => !cached.RefreshCatalogButton.IsEnabled);
            Require(cached.ExtensionList.Items.Count == 3 && cached.DetectButton.IsEnabled,
                "目录请求尚未返回时可查看缓存、管理已下架的本地拓展并检测客户端");
            cached.UpdateLayout();
            Require(Program.FindVisualChildren<Button>(cached.ExtensionList)
                    .Any(b => b.Name == "AdapterUninstallButton" && (string)b.Tag == "broken" && b.IsVisible) &&
                    !Program.FindVisualChildren<TextBlock>(cached.ExtensionList).Any(t => t.IsVisible && t.Text.Contains("0.0.0")),
                "损坏的安装记录可卸载，界面不显示占位版本");
            await cached.RunAdapterAsync("broken", remove: true);
            var pending = cached.RunAdapterAsync("sample", remove: false);
            await WaitUntilAsync(() => cached.InstallProgress.Value > 0);
            cached.Close();
            await pending;
            Require(releases.CatalogToken.IsCancellationRequested && !cached.IsVisible && !cachedStore.Installed.Any(),
                "关闭窗口取消尚未完成的目录刷新和下载");
            releases.PauseCatalog = false;
            releases.OfferSamples = false;
            Click(market.RefreshCatalogButton);
            await WaitUntilAsync(() => market.RefreshCatalogButton.IsEnabled);
            Require(market.ExtensionList.Items.Count == 0 && extensions.CatalogError == null,
                "目录恢复后移除已下架且未安装的拓展");
            releases.OfferClaude = true;
            Click(market.RefreshCatalogButton);
            await WaitUntilAsync(() => market.RefreshCatalogButton.IsEnabled);
            market.UpdateLayout();
            var claudeCard = Program.FindVisualChildren<ContentControl>(market.ExtensionList)
                .Single(card => card.Template == market.HarnessCard.Template);
            Require(CardLabel(claudeCard, "PlatformName") == "Claude Desktop" &&
                    CardLabel(claudeCard, "ExtensionVersion") == "Ancimen · v1.5.1" &&
                    CardLabel(claudeCard, "InfoValue") == "未安装" &&
                    CardLabel(claudeCard, "ClientStatus").Length > 0,
                "统一卡片模板显示短名称和客户端检测结果，未安装时不误报已启用预加载");
            var guidance = Program.FindVisualChildren<TextBlock>(claudeCard).Single(x => x.Name == "AdapterGuidance");
            Require(guidance.IsVisible && guidance.Foreground == market.Guidance.Foreground, "常规使用提示采用统一中性色");
            var check = Program.FindVisualChildren<Button>(claudeCard).Single(x => x.Name == "AdapterCheckButton");
            Require(check.IsEnabled, "在线拓展可单独检查更新");
            Click(check);
            await WaitUntilAsync(() => market.RefreshCatalogButton.IsEnabled && market.ResultText.Text.Contains("v1.5.1"));
            Require(extensions.Installed.Count == 0, "检查目录返回版本且不自动安装");
            await Program.SaveWindowScreenshotAsync(market, Path.Combine(output, "extension-market-claude.png"));
            releases.OfferClaude = false;
            Click(market.RefreshCatalogButton);
            await WaitUntilAsync(() => market.RefreshCatalogButton.IsEnabled);
            market.MarketScroll.ScrollToTop();
            found = true;
            Click(market.DetectButton);
            Require(!market.InstallButton.IsEnabled, "尚未初始化的客户端无法安装");
            File.WriteAllText(manifest, """{"dsh":{"profile":{"bundles":[]}}}""");
            clientVersion = "0.3.0-rc.1";
            Click(market.DetectButton);
            Require(!market.InstallButton.IsEnabled, "不兼容的客户端无法安装");
            clientVersion = "0.3.0-rc.2";
            Click(market.DetectButton);
            Require(market.InstallButton.IsEnabled, "初始化后可安装");
            await Program.SaveWindowScreenshotAsync(market, Path.Combine(output, "extension-market.png"));
            Require(market.CopyPathButton.IsVisible && market.ManualInstructions.Text.Contains("插件 → 添加插件") &&
                    market.ManualInstructions.Text.Contains("安装 → 立即启用"), "提供 Harness 手动安装步骤和路径复制入口");
            AppThemeService.SetMode(AppThemeMode.Day);
            AppLocalization.SetLanguage(AppLanguage.English);
            Click(market.DetectButton);
            await Program.SaveWindowScreenshotAsync(market, Path.Combine(output, "extension-market-manual-en.png"));
            AppLocalization.SetLanguage(AppLanguage.SimplifiedChinese);
            AppThemeService.SetMode(AppThemeMode.Night);
            Click(market.DetectButton);
            var beforeManual = File.ReadAllText(manifest);
            Click(market.CopyPathButton);
            await WaitUntilAsync(() => market.DetectButton.IsEnabled);
            Require(copied != null && Path.IsPathFullyQualified(copied) &&
                    File.ReadAllBytes(copied).SequenceEqual(ExtensionRelease.ReadBundled()) &&
                    commands == 0 && File.ReadAllText(manifest) == beforeManual && market.ResultText.Text.Contains("已复制"),
                "Harness 运行时即可复制校验过的安装包绝对路径，无需调用插件命令或修改配置");
            Click(market.InstallButton);
            Require(market.InstallProgress.IsVisible && market.InstallProgress.IsIndeterminate,
                "点击安装时立即显示进度");
            await WaitUntilAsync(() => market.ProgressStage.Text == "等待 Harness 退出");
            market.UpdateLayout();
            var marker = (Border)market.InstallProgress.Template.FindName("ActivityMarker", market.InstallProgress);
            Require(marker.IsVisible && marker.ActualWidth > 0 && !marker.RenderTransform.HasAnimatedProperties &&
                market.CancelButton.IsVisible && commands == 0, "减少动画时等待标记始终可见并允许取消");
            await Program.SaveWindowScreenshotAsync(market, Path.Combine(output, "extension-market-wait.png"));
            Click(market.CancelButton);
            await WaitUntilAsync(() => market.DetectButton.IsEnabled);
            Require(commands == 0 && !market.InstallProgress.IsVisible && market.ResultText.Text == "操作已取消。",
                "取消等待后收起进度，不调用安装命令");
            WindowMotion.AnimationEnabledOverrideForTests = true;
            Click(market.InstallButton);
            await WaitUntilAsync(() => market.ProgressStage.Text == "等待 Harness 退出");
            running = false;
            await WaitUntilAsync(() => commands == 1 && market.ProgressStage.Text == "正在通过 Harness 安装拓展…");
            Require(CardLabel(market.HarnessCard, "ClientStatus") == "0.3.0-rc.2 · 已退出" && market.InstallProgress.IsIndeterminate &&
                marker.IsVisible && marker.RenderTransform.HasAnimatedProperties && market.DownloadPercentage.Text == "",
                "命令行安装时客户端显示已退出，动态指示持续显示且不虚构百分比");
            await Program.SaveWindowScreenshotAsync(market, Path.Combine(output, "extension-market-install.png"));
            market.Close();
            Require(market.IsVisible && !market.CancelButton.IsVisible && !market.DetectButton.IsEnabled,
                "命令行写入期间阻止取消和关闭");
            cli.SetResult();
            await WaitUntilAsync(() => market.DetectButton.IsEnabled);
            Require(commands == 1 && market.SelectTargetButton.IsVisible && market.UninstallButton.IsVisible &&
                !market.ManualInstallPanel.IsVisible && !market.InstallProgress.IsVisible && !marker.RenderTransform.HasAnimatedProperties &&
                market.ResultText.Text.StartsWith("安装完成"), "退出后续装，完成时停止动画并提供目标切换与卸载");
            Click(market.CheckButton);
            Require(market.InstallProgress.IsVisible && market.InstallProgress.IsIndeterminate &&
                market.ProgressStage.Text.Contains("GitHub"), "检查更新时显示当前步骤与进度");
            await WaitUntilAsync(() => market.DetectButton.IsEnabled);
            Require(market.ResultText.Text.Contains("没有更新") && !market.InstallProgress.IsVisible,
                "本地模拟 GitHub 返回空列表时收起进度并显示无更新");
            AppThemeService.SetMode(AppThemeMode.Day);
            AppLocalization.SetLanguage(AppLanguage.English);
            Click(market.DetectButton);
            await Program.SaveWindowScreenshotAsync(market, Path.Combine(output, "extension-market-en.png"));
            Require(CardLabel(market.HarnessCard, "InstalledStatus") == "Installed · Enabled" && market.Title == "Extensions", "明亮模式英文拓展市场");
            releases.HasUpdate = true;
            Click(market.CheckButton);
            await WaitUntilAsync(() => market.DetectButton.IsEnabled);
            Require(CardLabel(market.HarnessCard, "ExtensionVersion").Contains(FakeReleases.UpdateVersion) && market.InstallButton.IsVisible, "显示新版拓展");
            Click(market.InstallButton);
            await WaitUntilAsync(() => market.DownloadPercentage.Text == "43%");
            market.UpdateLayout();
            var fill = (Border)market.InstallProgress.Template.FindName("PART_Indicator", market.InstallProgress);
            Require(market.CancelButton.IsVisible && !market.InstallProgress.IsIndeterminate && !marker.IsVisible &&
                market.ProgressStage.Text == "Downloading the extension…" && fill.IsVisible &&
                Math.Abs(fill.ActualWidth / market.InstallProgress.ActualWidth - .43) < .005,
                "模拟收到 43/100 字节时显示 43% 和等比例进度，可取消下载");
            await Program.SaveWindowScreenshotAsync(market, Path.Combine(output, "extension-market-download-en.png"));
            Click(market.CancelButton);
            await WaitUntilAsync(() => market.DetectButton.IsEnabled);
            Require(commands == 1 && install.Inspect().InstalledVersion == HarnessInstallation.BundledVersion && !market.InstallProgress.IsVisible &&
                market.ResultText.Text == "Action canceled.", "取消下载后收起进度并保留原版本");
            Click(market.InstallButton);
            Require(market.InstallProgress.IsIndeterminate && market.InstallProgress.Value == 0 &&
                market.DownloadPercentage.Text == "" && !market.ResultText.IsVisible, "再次安装时清除上次进度与结果");
            await WaitUntilAsync(() => market.DownloadPercentage.Text == "43%");
            releases.CompleteDownload.SetResult();
            await WaitUntilAsync(() => market.DetectButton.IsEnabled);
            Require(!market.InstallProgress.IsVisible && market.ResultText.IsVisible && market.ResultText.Text.Length > 0 &&
                commands == 1, "下载校验失败时收起进度并保留错误，不调用安装命令");
            File.WriteAllText(manifest, """{"dsh":{"profile":{"bundles":[]}}}""");
            Click(market.DetectButton);
            Require(!market.SelectTargetButton.IsVisible && CardLabel(market.HarnessCard, "InstalledStatus") == "Installed · Disabled" &&
                market.Guidance.Text.Contains("Enable the extension"), "已停用的拓展不可选作目标，并指引用户启用");
            File.WriteAllText(manifest, """{"dsh":{"profile":{"bundles":["@ancimen/skinmanager-harness"]}}}""");
        }
        finally
        {
            WindowMotion.AnimationEnabledOverrideForTests = false;
            cli.TrySetResult();
            market.Close();
        }

        var store = new SkinStore(Path.Combine(root, "library"));
        store.Initialize();
        var first = DesktopShellChecks.ReadV2Fixture("Ayanami");
        var second = DesktopShellChecks.ReadV2Fixture("Saya");
        store.Save(first, false);
        store.Save(second, false);
        var preferences = StartupPreferencesService.CreatePreview(Path.Combine(root, "preferences"));
        preferences.RecordLastSelectedSkin(first.Id);
        preferences.SetSkinAppearance(first.Id, SkinAppearance.Light);
        preferences.SetVideoSound(new VideoSound(27, false));
        preferences.RecordLastSelectedSkin(second.Id, targetId: "harness");
        preferences.SetSkinAppearance(second.Id, SkinAppearance.Dark, targetId: "harness");
        preferences.SetVideoSound(new VideoSound(46, false), targetId: "harness");
        preferences.SelectTarget("harness");

        var receipt = Path.Combine(home, "skinmanager", "status.json");
        Directory.CreateDirectory(Path.GetDirectoryName(receipt)!);
        void Acknowledge(string? revision) => File.WriteAllText(receipt,
            JsonSerializer.Serialize(new { revision, timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }));
        Acknowledge(null);
        var codexReads = 0;
        var manager = new MainWindow(store, App.ReadEmbeddedBasePackage(), Path.Combine(root, "preview"),
            startupPreferencesService: preferences, harnessInstallation: install, harnessBridge: bridge, extensionStore: extensions,
            skinMarketClientFactory: () => new SkinMarketClient(new FakeReleases()),
            runtimeStatusReader: _ =>
            {
                codexReads++;
                return Task.FromResult(new RuntimeStatus(RuntimeStatusState.Stopped, null, null, "Test", null));
            });
        ShowOffline(manager);
        try
        {
            await WaitUntilAsync(() => manager.SkinList.SelectedItem is not null);
            Require(manager.ApplyTargetBox.SelectedIndex == 1 && manager.SelectedName.Text == second.Name &&
                manager.SkinAppearanceBox.SelectedIndex == 2 && manager.PreviewTransparencyFollowCheckBox.IsChecked == true &&
                manager.AdvancedSettingsExpander.Visibility == Visibility.Collapsed &&
                manager.CodexStatusRow.Visibility == Visibility.Collapsed && manager.PreviewHeading.Text.Contains("DeepSeek Harness") &&
                manager.PreviewBaseVersion.Text.Contains(HarnessInstallation.BundledVersion),
                "恢复 Harness 目标，隐藏 Codex 连接设置并标示预览");
            Require(manager.HarnessStatusText.Text == "Connected, not applied", "拓展已连接时不会误报已应用");
            await WaitUntilAsync(() => manager.PreviewBrowser.CoreWebView2 is not null);
            var renderer = Program.GetWindowRenderer(manager);
            Task WaitForCanvas(string condition, string label) => Program.WaitUntilAsync(async () =>
                manager.PreviewStatus.Visibility == Visibility.Collapsed &&
                await renderer.ExecuteScriptAsync(condition) == "true", label);
            Task WaitForComposerFill(string opacity) => WaitForCanvas($$"""
                (() => {
                  const composer = document.querySelector('[data-skin-part="composer"]');
                  const probe = document.createElement('div');
                  probe.style.backgroundColor = 'rgb(from #1b2c36 r g b / {{opacity}})';
                  if (!composer || !probe.style.backgroundColor) return false;
                  document.body.append(probe);
                  const matches = getComputedStyle(composer).backgroundColor === getComputedStyle(probe).backgroundColor;
                  probe.remove();
                  return matches;
                })()
                """, "Harness 输入面板实际透明度 " + opacity);
            const string homeCanvas = """
                document.querySelector('#root')?.dataset.scene === 'home' &&
                !!document.querySelector('[data-skin-part="home.hero"]') &&
                !!document.querySelector('[data-skin-part="sidebar"]')
                """;
            await WaitForCanvas(homeCanvas, "恢复后实际加载 Harness 首页和侧栏");
            await WaitForComposerFill("0.4");
            var accent = Program.FindVisualChildren<Button>(manager.ColorItems)
                .Single(button => AutomationProperties.GetHelpText(button) == "color.accent");
            const string changed = """
                getComputedStyle(document.documentElement).getPropertyValue('--dsw-alias-state-business-primary').trim().toLowerCase() === '#a455cc'
                """;
            var edit = manager.Dispatcher.InvokeAsync(async () =>
            {
                var picker = manager.OwnedWindows.OfType<QuickColorWindow>().Single();
                try
                {
                    picker.HexInput.Text = "#A455CC";
                    await WaitForCanvas(changed, "打开配色窗口后实时改变 Harness 画布强调色");
                }
                finally { picker.DialogResult = false; }
            }).Task.Unwrap();
            Click(accent);
            await edit;
            await WaitForCanvas($"!({changed})", "取消颜色调整后恢复 Harness 原有配色");
            Require(!File.Exists(Path.Combine(home, "skinmanager", "current.json")) &&
                renderer.BlockedExternalRequests == 0 && renderer.BlockedExternalNavigationRequests == 0,
                "离线预览不连接客户端或写入应用配置");
            File.Delete(receipt);
            manager.RuntimePortInput.Text = "bad";
            manager.PreviewTransparencyFollowCheckBox.IsChecked = false;
            var input = manager.PreviewTransparencyInput;
            input.Text = "71";
            input.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, Environment.TickCount, input, manager)
                { RoutedEvent = Keyboard.LostKeyboardFocusEvent });
            await WaitForComposerFill("0.29");
            Click(manager.ApplyRuntimeButton);
            await WaitUntilAsync(() => manager.ApplyRuntimeButton.IsEnabled);
            var state = bridge.Inspect();
            Require(state.SkinId == second.Id && state.Transparency == 71 && state.Volume == .46 &&
                state.Appearance == SkinAppearance.Dark && manager.HarnessStatusText.Text == "Pending sync" && codexReads == 0,
                "Harness 应用不使用 Codex 端口和状态，无回执时显示待同步");
            Acknowledge("previous-revision");
            await WaitUntilAsync(() => manager.HarnessStatusText.Text == "Connected, waiting for sync");
            Acknowledge(state.Revision);
            await WaitUntilAsync(() => manager.HarnessStatusText.Text == "Applied" &&
                manager.PreviewBrowser.CoreWebView2 is not null && manager.PreviewStatus.Visibility == Visibility.Collapsed);
            await Program.SaveManagerWindowScreenshotAsync(manager, manager.PreviewBrowser, Path.Combine(output, "extension-target-en.png"));
            manager.Width = manager.MinWidth;
            manager.Height = manager.MinHeight;
            manager.UpdateLayout();
            await Task.Delay(300);
            await Program.SaveManagerWindowScreenshotAsync(manager, manager.PreviewBrowser, Path.Combine(output, "extension-target-min-en.png"));
            AppLocalization.SetLanguage(AppLanguage.SimplifiedChinese);
            AppThemeService.SetMode(AppThemeMode.Night);
            manager.UpdateLayout();
            await Task.Delay(300);
            await Program.SaveManagerWindowScreenshotAsync(manager, manager.PreviewBrowser, Path.Combine(output, "extension-target-min.png"));
            manager.Width = 1240;
            manager.Height = 900;
            manager.UpdateLayout();
            await WaitForCanvas("document.documentElement.lang === 'zh'", "语言切换后刷新示例");
            await Task.Delay(300);
            await Program.SaveManagerWindowScreenshotAsync(manager, manager.PreviewBrowser, Path.Combine(output, "extension-target.png"));
            manager.PreviewSceneBox.SelectedIndex = 1;
            manager.PreviewSidebarCheckBox.IsChecked = false;
            await WaitForCanvas("""
                document.querySelector('#root')?.dataset.scene === 'conversation' &&
                !!document.querySelector('[data-skin-part="message.assistant"]') &&
                !document.querySelector('[data-skin-part="sidebar"]') &&
                document.documentElement.lang === 'zh'
                """, "切换为中文 Harness 对话并收起侧栏");
            await Program.SaveManagerWindowScreenshotAsync(manager, manager.PreviewBrowser, Path.Combine(output, "extension-conversation.png"));
            manager.PreviewOriginalBaseCheckBox.IsChecked = true;
            await WaitForCanvas("""
                document.documentElement.dataset.skinPreviewMode === 'base' &&
                document.querySelector('#root')?.dataset.scene === 'conversation'
                """, "对照原版使用 Harness 窗口");
            manager.PreviewOriginalBaseCheckBox.IsChecked = false;
            manager.PreviewSceneBox.SelectedIndex = 0;
            manager.PreviewSidebarCheckBox.IsChecked = true;
            await WaitForCanvas(homeCanvas, "返回 Harness 皮肤首页");
            await manager.SetSelectedAppearanceAsync(SkinAppearance.Light);
            Require(bridge.Inspect() is { Appearance: SkinAppearance.Light, Transparency: 71 },
                "外观切换只重用该目标已经应用的透明度");
            Click(manager.RemoveRuntimeButton);
            await WaitUntilAsync(() => manager.ApplyRuntimeButton.IsEnabled);
            Require(bridge.Inspect().SkinId is null && codexReads == 0, "恢复仅清除 Harness 的样式");
            Acknowledge(bridge.Inspect().Revision);
            await WaitUntilAsync(() => manager.HarnessStatusText.Text == "已恢复");
            manager.SearchBox.Text = second.Name;
            manager.ApplyTargetBox.SelectedIndex = 0;
            await WaitUntilAsync(() => codexReads > 0);
            await WaitForCanvas("!!document.documentElement.dataset.fixturePage && !window.__SKIN_MANAGER_PREVIEW__",
                "返回 Codex 后卸载 Harness 画布");
            Require(manager.AdvancedSettingsExpander.Visibility == Visibility.Visible &&
                    manager.SelectedName.Text == first.Name && manager.PreviewTransparencyFollowCheckBox.IsChecked == true &&
                    manager.SearchBox.Text == "" && manager.SkinAppearanceBox.SelectedIndex == 1,
                "返回 Codex 后恢复独立的皮肤、透明度、外观与连接控件");
            manager.PreviewTransparencyFollowCheckBox.IsChecked = false;
            input.Text = "33";
            input.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, Environment.TickCount, input, manager)
                { RoutedEvent = Keyboard.LostKeyboardFocusEvent });
            manager.ApplyTargetBox.SelectedIndex = 1;
            await WaitForCanvas(homeCanvas, "再次切换到 Harness 后重新加载拓展预览");
            Require(manager.SelectedName.Text == second.Name && input.Text == "71" &&
                    preferences.Read().TargetId == "harness" && preferences.Read().ForTarget("harness").Transparency == 71 &&
                    preferences.Read().LastSelectedSkinId == first.Id && preferences.ReadVideoSound().EffectiveVolume == 27 &&
                    preferences.ReadSkinAppearance(second.Id) == SkinAppearance.System,
                "Harness 设置不覆盖 Codex 的开机选择、音量与外观");
            File.WriteAllText(Path.Combine(packages, "package.json"),
                """{"name":"@ancimen/skinmanager-harness","version":"1.0.0"}""");
            var closeMarket = manager.Dispatcher.InvokeAsync(() => manager.OwnedWindows.OfType<ExtensionMarketWindow>().Single().Close());
            Click(manager.ExtensionMarketButton);
            await closeMarket;
            await WaitForCanvas("!!document.documentElement.dataset.fixturePage", "旧拓展保持可用并标明预览限制");
            Require(manager.ApplyTargetBox.SelectedIndex == 1 && manager.PreviewHeading.Text.Contains("Codex") &&
                manager.PreviewBaseVersion.Text.Contains("更新"), "1.0.0 显示更新引导");
            var upgrade = manager.Dispatcher.InvokeAsync(async () =>
            {
                var update = manager.OwnedWindows.OfType<ExtensionMarketWindow>().Single();
                try
                {
                    Require(update.InstallButton.IsVisible, "可直接更新到内置拓展");
                    await update.RunAsync(ExtensionMarketWindow.Operation.Install);
                }
                finally { update.Close(); }
            }).Task.Unwrap();
            Click(manager.ExtensionMarketButton);
            await upgrade;
            await WaitForCanvas(homeCanvas, "不切换应用目标，在拓展市场更新后立即刷新 Harness 预览");
            manager.ApplyTargetBox.SelectedIndex = 0;
            Require(input.Text == "33", "会话中切换应用目标时保留 Codex 的透明度");
        }
        finally
        {
            manager.Close();
        }

        var keep = Path.Combine(home, "skinmanager", "unrelated.txt");
        File.WriteAllText(keep, "keep");
        var removal = new ExtensionMarketWindow(install, bridge);
        ShowOffline(removal);
        try
        {
            var removing = removal.RunAsync(ExtensionMarketWindow.Operation.Uninstall);
            await WaitUntilAsync(() => removal.ProgressStage.Text.StartsWith("正在卸载"));
            Require(removal.InstallProgress.IsVisible && removal.InstallProgress.IsIndeterminate &&
                !removal.CancelButton.IsVisible, "卸载时显示进度并保护命令行写入");
            await Program.SaveWindowScreenshotAsync(removal, Path.Combine(output, "extension-market-uninstall.png"));
            uninstall.SetResult();
            await removing;
            Require(install.Inspect().InstalledVersion is null && bridge.Inspect().Revision is null &&
                File.ReadAllText(keep) == "keep" && store.GetCatalog().Count == 2 && removal.InstallButton.IsVisible &&
                !removal.InstallProgress.IsVisible && removal.ResultText.Text.StartsWith("已卸载"),
                "卸载后清理拓展配置，保留无关文件和皮肤库");

            cacheMissing = true;
            var before = commands;
            var decline = Program.ClickDialogButtonWhenVisibleAsync("联网补齐依赖", 2);
            await removal.RunAsync(ExtensionMarketWindow.Operation.Install);
            await decline;
            Require(commands == before + 1, "取消联网后不再运行安装命令");
            Require(removal.ResultText.Text.Contains("ERR_PNPM_NO_OFFLINE_META"), "取消联网后保留离线缓存错误码");
            Require(removal.ResultText.IsVisible && !removal.InstallProgress.IsVisible, "取消联网后显示错误并收起进度");
            Require(removal.InstallButton.IsVisible && removal.InstallButton.IsEnabled && removal.CopyPathButton.IsVisible,
                "取消联网后保留手动安装及重试入口");

            cli = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var accept = Program.ClickDialogButtonWhenVisibleAsync("联网补齐依赖", 1);
            var retry = removal.RunAsync(ExtensionMarketWindow.Operation.Install);
            await accept;
            await WaitUntilAsync(() => commands == before + 3);
            Require(removal.InstallProgress.IsVisible && removal.InstallProgress.IsIndeterminate && !removal.CancelButton.IsVisible &&
                removal.ProgressStage.Text.Contains("补齐依赖") && !removal.ResultText.IsVisible,
                "确认联网后清除旧错误并显示重试进度（" + removal.ProgressStage.Text + "）");
            cli.SetResult();
            await retry;
            Require(removal.ResultText.Text.StartsWith("安装完成") && removal.SelectTargetButton.IsVisible &&
                !removal.InstallProgress.IsVisible, "联网重试成功后可选择应用目标");

            uninstall = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var blocked = removal.RunAsync(ExtensionMarketWindow.Operation.Uninstall);
            await WaitUntilAsync(() => !File.Exists(Path.Combine(packages, "package.json")));
            using var locked = File.Open(manifest, FileMode.Open, FileAccess.Read, FileShare.None);
            uninstall.SetException(HarnessCliException.Create(1, "", "Error: EBUSY: resource busy or locked"));
            await blocked;
            Require(removal.ResultText.Text.Contains("EBUSY") && removal.ResultText.Text.Contains("重新检测") &&
                !removal.ResultText.Text.Contains(manifest) && CardLabel(removal.HarnessCard, "InstalledStatus") == "检测失败",
                "重检配置也失败时保留命令错误，不显示文件路径");
        }
        finally
        {
            cli.TrySetResult();
            uninstall.TrySetResult();
            removal.Close();
        }
    }

    private static string CardLabel(ContentControl card, string name) =>
        ((TextBlock)card.Template.FindName(name, card)).Text;

    private static void ShowOffline(Window window)
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = window.Top = -5000;
        window.ShowInTaskbar = window.ShowActivated = false;
        window.Show();
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (!condition()) await Task.Delay(30, timeout.Token);
    }

    private static void Require(bool passed, string message)
    {
        if (!passed) throw new InvalidOperationException(message);
        Console.WriteLine($"通过 {message}");
    }

    private sealed class FakeReleases : HttpMessageHandler
    {
        private static readonly Version Bundled = Version.Parse(HarnessInstallation.BundledVersion);
        internal static readonly string UpdateVersion = new Version(Bundled.Major, Bundled.Minor, Bundled.Build + 1).ToString();

        internal bool CatalogOffline { get; set; }
        internal bool OfferSamples { get; set; } = true;
        internal bool OfferClaude { get; set; }
        internal bool PauseCatalog { get; set; }
        internal CancellationToken CatalogToken { get; private set; }
        internal bool HasUpdate { get; set; }
        internal TaskCompletionSource CompleteDownload { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.Host == "raw.githubusercontent.com")
            {
                if (CatalogOffline) throw new HttpRequestException("Offline");
                CatalogToken = token;
                if (PauseCatalog) await Task.Delay(Timeout.InfiniteTimeSpan, token);
                ExtensionDescriptor[] entries = OfferClaude ?
                [
                    new("claude", "Claude Desktop（自动启动）", "为 Claude Desktop 应用皮肤。", "1.5.1",
                        1, "3.4.0", new string('a', 64), "Apply skins to Claude Desktop.")
                ] : OfferSamples ? new[]
                {
                    new ExtensionDescriptor("sample", "Sample", "测试拓展", "1.0.0", 1, "3.4.0", new string('a', 64), "Test extension"),
                    new ExtensionDescriptor("future", "Future", "需要新版接口的拓展", "1.0.0", 2, "3.5.0", new string('b', 64), "Future extension")
                } : [];
                return new HttpResponseMessage(HttpStatusCode.OK)
                    { Content = new StringContent(JsonSerializer.Serialize(new { schema = 1, extensions = entries })) };
            }
            if (request.RequestUri.Host == "github.com")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                    { Content = new StreamContent(new PausedDownload(CompleteDownload.Task)) };
            }
            var release = $$"""
              [{"tag_name":"harness-v{{UpdateVersion}}","draft":false,"prerelease":false,"assets":[{
                "name":"ancimen-skinmanager-harness-{{UpdateVersion}}.tgz","state":"uploaded","size":100,
                "digest":"sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                "browser_download_url":"https://github.com/Nortea575/SkinManager/releases/download/harness-v{{UpdateVersion}}/ancimen-skinmanager-harness-{{UpdateVersion}}.tgz"
              }]}]
              """;
            return new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(HasUpdate ? release : "[]") };
        }
    }

    private sealed class PausedDownload(Task resume) : MemoryStream(new byte[100])
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position == 0) return await base.ReadAsync(buffer[..43], cancellationToken);
            await resume.WaitAsync(cancellationToken);
            return await base.ReadAsync(buffer, cancellationToken);
        }
    }
}
