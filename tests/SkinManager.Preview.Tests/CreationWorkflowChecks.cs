using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Web.WebView2.Wpf;
using SkinManager.Core;
using SkinManager.Desktop;

namespace SkinManager.Preview.Tests;

internal static class CreationWorkflowChecks
{
    public static async Task RunAsync(
        string testRoot,
        BasePackage basePackage,
        byte[] ayanamiBytes,
        byte[] sayaBytes,
        string screenshotDirectory)
    {
        Directory.CreateDirectory(testRoot);
        Directory.CreateDirectory(screenshotDirectory);
        AppLocalization.Initialize(Path.Combine(testRoot, "editor-language.json"));
        AppLocalization.SetLanguage(AppLanguage.SimplifiedChinese);
        await VerifyVideoWorkflowAsync(testRoot, basePackage, screenshotDirectory);
        await VerifyCreationWorkflowAsync(testRoot, basePackage, ayanamiBytes, screenshotDirectory);
        await VerifyCopyWorkflowAsync(testRoot, basePackage, ayanamiBytes, sayaBytes, screenshotDirectory);
    }

    private static async Task VerifyVideoWorkflowAsync(string testRoot, BasePackage basePackage, string screenshotDirectory)
    {
        var videos = Path.Combine(AppContext.BaseDirectory, "fixtures", "videos");
        var store = new SkinStore(Path.Combine(testRoot, "video-library"));
        store.Initialize();
        var window = CreateWindow(store, basePackage, Path.Combine(testRoot, "video-preview"));
        window.Show();
        try
        {
            var webm = SkinCreation.Create("webm-import", "WebM");
            webm.SetBackgroundImage(File.ReadAllBytes(Path.Combine(videos, "loop.webm")), "loop.webm");
            var import = typeof(MainWindow).GetMethod("SaveImportedPackageAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
            Check(await (Task<bool>)import.Invoke(window, [webm.BuildPackage(), null])!, "桌面端直接导入 WebM 皮肤");
            var renderer = await WaitForRendererAsync(window, "导入后加载 WebM 预览");
            var original = Find<Button>(window, "OriginalButton");
            await WaitUntilAsync(async () => original.IsEnabled && original.Content?.ToString() == "查看原视频" &&
                await renderer.ExecuteScriptAsync("document.querySelector('#skin-manager-background video')?.videoWidth === 160") == "true",
                "WebM 皮肤启用原视频入口");
            Check(Find<TextBlock>(window, "SelectedImageDimensions").Text == "视频 160 × 90 px" &&
                !Find<Border>(window, "LibraryWarning").IsVisible, "视频尺寸正确且皮肤库不报图片解码错误");
            original.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitUntilAsync(async () => renderer.IsShowingOriginalImage &&
                await renderer.ExecuteScriptAsync("document.querySelector('video#skin-manager-original-image')?.videoWidth === 160") == "true",
                "原视频使用已有浏览器播放");
            original.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitUntilAsync(async () => !renderer.IsShowingOriginalImage && renderer.CurrentResolvedSkin is not null &&
                await renderer.ExecuteScriptAsync("document.querySelector('#skin-manager-background video')?.videoWidth === 160") == "true",
                "从原视频返回聊天预览");

            Find<MenuItem>(window, "NewSkinButton").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var editor = Find<SkinEditorView>(window, "SkinEditor");
            await WaitUntilAsync(() => Task.FromResult(editor.IsVisible && editor.IsNew), "创建视频皮肤草稿");
            var invalidPath = Path.Combine(testRoot, "invalid.mp4");
            File.WriteAllText(invalidPath, "not an MP4");
            editor.SetBackgroundImageFromFile(invalidPath);
            Check(Find<TextBlock>(editor, "ValidationErrorText").Visibility == Visibility.Visible &&
                !Find<Button>(editor, "UndoButton").IsEnabled && editor.Draft.BuildPackage().ImageBytes is null,
                "错误视频在写入草稿和撤销历史前被拒绝");
            editor.SetBackgroundImageFromFile(Path.Combine(videos, "loop.mp4"));
            var status = Find<TextBlock>(editor, "CreationBackgroundPathText");
            await WaitUntilAsync(async () => renderer.CurrentResolvedSkin?.Background?.ImagePath?.EndsWith(".mp4") == true &&
                await renderer.ExecuteScriptAsync("document.querySelector('#skin-manager-background video')?.videoWidth === 160") == "true",
                "MP4 草稿播放");
            Check(status.Text.Contains("预览静音循环") && status.Text.Contains("托盘") && Find<CheckBox>(editor, "BackgroundFocusModeCheckBox").IsEnabled,
                "创作面板说明静音循环并提供焦点工具");
            AppLocalization.SetLanguage(AppLanguage.English);
            Check(status.Text.Contains("without sound") && status.Text.Contains("system tray") && Find<Button>(editor, "CreationChooseBackgroundButton").Content?.ToString() == "Choose image or video",
                "视频创作入口与说明跟随语言切换");
            AppLocalization.SetLanguage(AppLanguage.SimplifiedChinese);
            Find<Button>(editor, "CreationUseColorButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(editor.Draft.BuildPackage().ImageBytes is null, "纯色背景移除视频");
            Find<Button>(editor, "UndoButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var package = editor.Draft.BuildPackage();
            Check(package.ImageBytes.AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(videos, "loop.mp4"))), "撤销后恢复 MP4 原始字节");
            Find<TextBox>(editor, "NameInput").Text = "MP4";
            Find<Button>(editor, "SaveButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitUntilAsync(() => Task.FromResult(!editor.IsVisible && original.IsEnabled && store.ContainsId(package.Id) &&
                Find<TextBlock>(window, "PreviewStatus").Visibility == Visibility.Collapsed), "MP4 保存并恢复聊天预览");
            var row = Find<ListBox>(window, "SkinList").SelectedItem!;
            Check(row.GetType().GetProperty("ThumbnailPlaceholder")!.GetValue(row)?.ToString() == "MP4" &&
                !Find<Border>(window, "LibraryWarning").IsVisible, "皮肤库显示视频格式徽标");
            Check(Find<MenuItem>(window, "ExportMenuItem").IsEnabled && Find<MenuItem>(window, "SubmitSkinMenuItem").IsEnabled &&
                Find<Button>(window, "SubmitSavedSkinButton").IsEnabled &&
                !Find<TextBlock>(window, "SavedSkinMarketHint").IsVisible, "视频皮肤保存后可导出，菜单和保存页均允许投稿");
            VerifySavedZip(store, package.Id, Path.Combine(testRoot, "video.zip"));
            await CaptureAsync(window, Find<WebView2>(window, "PreviewBrowser"), Path.Combine(screenshotDirectory, "视频皮肤.png"));
            await renderer.ExecuteScriptAsync("document.querySelector('#skin-manager-background video').dispatchEvent(new Event('error'))");
            await WaitUntilAsync(() => Task.FromResult(Find<TextBlock>(window, "PreviewStatus").Text.Contains("视频无法播放")),
                "浏览器播放失败时主窗提示检查编码");
            SelectSkin(window, "webm-import");
            await WaitUntilAsync(() => Task.FromResult(renderer.CurrentResolvedSkin?.Background?.ImagePath?.EndsWith(".webm") == true &&
                !renderer.HasVideoPlaybackError && Find<TextBlock>(window, "PreviewStatus").Visibility == Visibility.Collapsed),
                "切换视频后恢复预览并清除旧错误");
        }
        finally
        {
            AppLocalization.SetLanguage(AppLanguage.SimplifiedChinese);
            CloseTestWindow(window);
        }
    }

    private static async Task VerifyCreationWorkflowAsync(
        string testRoot,
        BasePackage basePackage,
        byte[] ayanamiBytes,
        string screenshotDirectory)
    {
        var store = new SkinStore(Path.Combine(testRoot, "creation-library"));
        store.Initialize();
        Check(store.GetCatalog().Count == 0, "创作专项从空库启动");
        var window = CreateWindow(store, basePackage, Path.Combine(testRoot, "creation-preview"));
        window.Show();
        var editor = Find<SkinEditorView>(window, "SkinEditor");

        // Exercise the real startup race: open the editor before WebView2 initialization completes.
        Find<MenuItem>(window, "NewSkinButton").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(editor.IsNew && editor.IsCreationMode, "空库中新建直接进入创作页");
        await WaitUntilAsync(() => Task.FromResult(Find<TextBox>(editor, "NameInput").IsVisible),
            "进入新建皮肤后名称输入在保存区保持可见");
        Check(Find<Button>(editor, "CancelButton").IsVisible && Find<Button>(editor, "SaveButton").IsVisible,
            "新建草稿的创建与取消操作可见");
        Check(!Find<Button>(editor, "SaveAsButton").IsVisible &&
              Find<Grid>(editor, "SaveActionsGrid").ColumnDefinitions[4].Width.Value == 0,
            "新建保存区隐藏另存为并回收空列宽");

        var followTransparency = Find<CheckBox>(window, "PreviewTransparencyFollowCheckBox");
        var transparencyInput = Find<TextBox>(window, "PreviewTransparencyInput");
        followTransparency.IsChecked = false;
        transparencyInput.Text = "83";
        await CommitTransparencyAsync(window);

        var browser = Find<WebView2>(window, "PreviewBrowser");
        var renderer = await WaitForRendererAsync(window, "WebView2初始化后恢复首个草稿预览");
        Check(Find<TextBlock>(window, "PreviewTransparencyValue").Text.Contains("草稿默认值", StringComparison.Ordinal),
            "创作预览显示草稿默认透明度");
        Check(!followTransparency.IsEnabled && !transparencyInput.IsEnabled && transparencyInput.Text == "83",
            "创作时禁用应用透明度覆盖并保留用户设置");
        var initialDraft = editor.Draft.BuildPackage();
        Check(GetPreviewOptions(window, initialDraft).UserTransparency is null,
            "手动应用透明度不覆盖未保存草稿预览");
        Check(renderer.CurrentResolvedSkin?.PanelOpacityOverride is null,
            "草稿解析使用皮肤自身面板透明度");

        await CaptureAsync(window, browser, Path.Combine(screenshotDirectory, "创作-常规-1240x840.png"));
        window.Width = 960;
        window.Height = 640;
        await window.Dispatcher.InvokeAsync(window.UpdateLayout);
        await CaptureAsync(window, browser, Path.Combine(screenshotDirectory, "创作-最小-960x640-浅色.png"));

        var creationAppearance = Find<ComboBox>(editor, "CreationAppearanceInput");
        SelectByTag(creationAppearance, "dark");
        await WaitUntilAsync(() => Task.FromResult(
            renderer.CurrentResolvedSkin?.Appearance == SkinAppearance.Dark), "创作明暗切到深色");
        Check(ReadString(editor.Draft.Manifest["appearance"]) == "dark" &&
              ReadString(editor.Draft.Manifest["tokens"] as System.Text.Json.Nodes.JsonObject, "color.surface.window") == "#202735",
            "深色切换更新默认外观与内置基础色");
        await CaptureAsync(window, browser, Path.Combine(screenshotDirectory, "创作-最小-960x640-深色.png"));

        var modeTabs = Find<TabControl>(editor, "EditorModeTabs");
        modeTabs.SelectedIndex = 1;
        await WaitUntilAsync(() => Task.FromResult(Find<ComboBox>(editor, "ScopeInput").IsVisible), "切入精细编辑并显示写入范围");
        var scope = Find<ComboBox>(editor, "ScopeInput");
        SelectByTag(scope, "dark");
        await WaitUntilAsync(() => Task.FromResult(renderer.CurrentResolvedSkin?.Appearance == SkinAppearance.Dark),
            "精细编辑范围同步到深色预览");
        var lightScope = scope.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, "light"));
        var canvasLightScope = Find<ComboBox>(editor, "CanvasScopeInput").Items.OfType<ComboBoxItem>()
            .Single(item => Equals(item.Tag, "light"));
        var addAppearance = Find<Button>(editor, "AddAppearanceButton");
        Check(!lightScope.IsEnabled && !canvasLightScope.IsEnabled && addAppearance.IsVisible &&
              addAppearance.Content?.ToString() == "添加浅色外观" && !editor.Draft.BuildPackage().IsDualAppearance,
            "未创作的浅色外观在精细编辑和画布中均不可写");
        addAppearance.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(lightScope.IsEnabled && canvasLightScope.IsEnabled && editor.SelectedScope == "light" &&
              editor.Draft.BuildPackage().IsDualAppearance && !addAppearance.IsVisible,
            "显式添加浅色后启用两个写入范围并进入浅色精细编辑");
        Find<Button>(editor, "UndoButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!lightScope.IsEnabled && editor.SelectedScope == "dark" && addAppearance.IsVisible,
            "撤销新增恢复单外观和原写入范围");
        Find<Button>(editor, "RedoButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(lightScope.IsEnabled && editor.SelectedScope == "light" && editor.Draft.BuildPackage().IsDualAppearance,
            "重做恢复双外观和新增写入范围");
        SelectByTag(scope, "dark");
        await VerifyEditorCatalogLocalizationAsync(window, editor, scope);
        await CaptureAsync(window, browser, Path.Combine(screenshotDirectory, "精细编辑-最小-960x640-深色.png"));

        // A preview-only appearance switch must leave the explicit dark write scope in place.
        SelectByTag(Find<ComboBox>(window, "PreviewAppearanceBox"), "light");
        await WaitUntilAsync(() => Task.FromResult(renderer.CurrentResolvedSkin?.Appearance == SkinAppearance.Light),
            "右侧预览可以独立切换浅色查看");
        Check(Find<ComboBox>(editor, "ScopeInput").SelectedItem is ComboBoxItem { Tag: "dark" },
            "右侧预览切换不会改变精细编辑范围");
        var tokenFields = Find<ItemsControl>(editor, "TokenFields");
        var accentOverride = tokenFields.Items.Cast<SkinEditorView.SkinEditorField>()
            .Single(field => field.Path.SequenceEqual(new[] { "variants", "dark", "tokens", "color.accent" }));
        Check(accentOverride.Value.Length == 0, "深色变体强调色初始跟随基础范围");
        accentOverride.Value = "#2CA38E";
        Check(ReadString(editor.Draft.Manifest["variants"]?["dark"]?["tokens"] as System.Text.Json.Nodes.JsonObject,
                  "color.accent") == "#2CA38E",
            "主动编辑后只写入 variants.dark 覆盖");
        accentOverride.Value = string.Empty;
        Check(editor.Draft.Manifest["variants"]?["dark"] is System.Text.Json.Nodes.JsonObject { Count: 0 } &&
              editor.Draft.BuildPackage().SupportsAppearance(SkinAppearance.Dark),
            "清空最后一项覆盖后保留明确启用的空变体并继承整体样式");

        // Switching back to the creator restores the draft's overall appearance preview.
        modeTabs.SelectedIndex = 0;
        await WaitUntilAsync(() => Task.FromResult(renderer.CurrentResolvedSkin?.Appearance == SkinAppearance.Dark),
            "返回创作页后预览回到草稿整体明暗");

        Find<Button>(editor, "CreationAccentPickerButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var palettePopup = Find<Popup>(editor, "ColorPalettePopup");
        Check(palettePopup.IsOpen && Find<ColorPickerControl>(editor, "ColorPicker").IsVisible,
            "主色按钮打开可自由调节的应用内色盘");
        Find<ColorPickerControl>(editor, "ColorPicker").SetColor(new CssRgba(20, 184, 166, 255), notify: true);
        Check(Find<TextBox>(editor, "CreationAccentHexInput").Text == "#14B8A6" &&
              ReadString(editor.Draft.Manifest["tokens"] as System.Text.Json.Nodes.JsonObject, "color.accent") == "#14B8A6",
            "自由色盘即时同步主色HEX与草稿");
        Find<Button>(editor, "PaletteConfirmButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!palettePopup.IsOpen, "色盘确认关闭弹层");
        Find<Button>(editor, "UndoButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        var imagePackage = SkinPackageReader.ReadZipBytes(ayanamiBytes);
        var imageBytes = imagePackage.ImageBytes ?? throw new InvalidDataException("Ayanami 缺少测试背景图。");
        var imagePath = Path.Combine(testRoot, "drop-ayanami.png");
        await File.WriteAllBytesAsync(imagePath, imageBytes);
        var dropZone = Find<Border>(editor, "BackgroundDropZone");
        Check(dropZone.AllowDrop, "背景素材区域允许拖放文件");
        editor.SetBackgroundImageFromFile(imagePath);
        await WaitUntilAsync(() => Task.FromResult(
            ReadString(editor.Draft.Manifest["background"] as System.Text.Json.Nodes.JsonObject, "image") is not null),
            "拖放图片写入草稿背景资源");
        var imageStatus = Find<TextBlock>(editor, "CreationBackgroundPathText");
        Check(imageStatus.Text == "已选择背景图片" &&
              !(imageStatus.ToolTip?.ToString() ?? string.Empty).Contains("assets/", StringComparison.OrdinalIgnoreCase),
            "创作页以简短状态显示图片，不暴露资源路径与哈希");
        var imageDraft = editor.Draft.BuildPackage();
        var draftImagePath = imageDraft.Definition.Background?.Properties.TryGetValue("image", out var imagePathValue) == true
            ? imagePathValue.Text!
            : throw new InvalidDataException("草稿背景图片路径未写入 SkinPackage。");
        Check(imageDraft.Files.TryGetValue(draftImagePath, out var storedImage) && storedImage.AsSpan().SequenceEqual(imageBytes),
            "拖入的Ayanami图片字节进入草稿资源");
        window.Width = 1240;
        window.Height = 840;
        await window.Dispatcher.InvokeAsync(window.UpdateLayout);
        await WaitUntilAsync(() => Task.FromResult(
            renderer.CurrentResolvedSkin?.Background?.ImageBytes is { Length: > 0 }), "选入Ayanami后预览显示背景图片");
        await CaptureAsync(window, browser, Path.Combine(screenshotDirectory, "创作-选入Ayanami.png"));
        window.Width = 960;
        window.Height = 640;
        await window.Dispatcher.InvokeAsync(window.UpdateLayout);

        var darkness = Find<Slider>(editor, "BackgroundDarknessSlider");
        darkness.Value = 37;
        Near(0.37, ReadNumber(editor.Draft.Manifest["background"]?["overlayOpacity"], double.NaN), 0.001,
            "背景明暗滑块映射到遮罩透明度");

        var accentInput = Find<TextBox>(editor, "CreationAccentHexInput");
        var accentBefore = ReadString(editor.Draft.Manifest["tokens"] as System.Text.Json.Nodes.JsonObject, "color.accent");
        accentInput.Text = "#A0B7DF";
        Check(ReadString(editor.Draft.Manifest["tokens"] as System.Text.Json.Nodes.JsonObject, "color.accent") == "#A0B7DF",
            "主色HEX写入基础令牌");
        Find<Button>(editor, "UndoButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(ReadString(editor.Draft.Manifest["tokens"] as System.Text.Json.Nodes.JsonObject, "color.accent") == accentBefore,
            "主色修改支持撤销");
        Find<Button>(editor, "RedoButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(ReadString(editor.Draft.Manifest["tokens"] as System.Text.Json.Nodes.JsonObject, "color.accent") == "#A0B7DF",
            "主色修改支持重做");

        var panelSlider = Find<Slider>(editor, "PanelTransparencySlider");
        var oldFill = ReadNumber(editor.Draft.Manifest["tokens"]?["material.fillOpacity"], 0.4);
        ChangeSliderInOneGesture(panelSlider, 42, 48, 54);
        Near(0.46, ReadNumber(editor.Draft.Manifest["tokens"]?["material.fillOpacity"], double.NaN), 0.001,
            "面板透明度滑块映射到主题填充透明度");
        Find<Button>(editor, "UndoButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Near(oldFill, ReadNumber(editor.Draft.Manifest["tokens"]?["material.fillOpacity"], double.NaN), 0.001,
            "透明度滑块整段手势只撤销一步");
        Find<Button>(editor, "RedoButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Near(0.46, ReadNumber(editor.Draft.Manifest["tokens"]?["material.fillOpacity"], double.NaN), 0.001,
            "透明度滑块整段手势可重做");

        var radiusSlider = Find<Slider>(editor, "CornerRadiusSlider");
        ChangeSliderInOneGesture(radiusSlider, 19, 22, 24);
        Near(24, ReadNumber(editor.Draft.Manifest["tokens"]?["radius.panel"], double.NaN), 0.001,
            "圆角滑块同步整体面板与控件圆角");
        Near(24, ReadNumber(editor.Draft.Manifest["tokens"]?["radius.control"], double.NaN), 0.001,
            "整体圆角同时更新控件圆角");

        var keyboardPanelValue = panelSlider.Value;
        RaiseSliderKeyDown(panelSlider, Key.Right);
        panelSlider.Value = 58;
        RaiseSliderKeyDown(panelSlider, Key.Right);
        panelSlider.Value = 62;
        RaiseSliderLostKeyboardFocus(panelSlider, window);
        var previousName = Find<TextBox>(editor, "NameInput").Text;
        Find<TextBox>(editor, "NameInput").Text = "Tab离开后的独立名称修改";
        Find<Button>(editor, "UndoButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(Find<TextBox>(editor, "NameInput").Text == previousName && Math.Abs(panelSlider.Value - 62) < 0.001,
            "Tab离开滑块后名称修改可单独撤销，滑块手势已结束");
        Find<Button>(editor, "UndoButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Near(keyboardPanelValue, panelSlider.Value, 0.001, "失焦后滑块键盘手势单独撤销");

        var focusToggle = Find<CheckBox>(editor, "BackgroundFocusModeCheckBox");
        await WaitUntilAsync(() => Task.FromResult(renderer.CurrentResolvedSkin is { } resolved &&
            Math.Abs((resolved.Background?.OverlayOpacity ?? double.NaN) - 0.37) < 0.001 &&
            resolved.Tokens.TryGetValue("material.fillOpacity", out var renderedFill) &&
            Math.Abs((renderedFill.Number ?? double.NaN) - 0.46) < 0.001 &&
            resolved.Tokens.TryGetValue("radius.panel", out var renderedRadius) &&
            Math.Abs((renderedRadius.Number ?? double.NaN) - 24) < 0.001),
            "连续创作参数已刷新到右侧预览");
        SelectByTag(Find<ComboBox>(editor, "ScopeInput"), "base");
        SelectByTag(Find<ComboBox>(editor, "BackgroundFitInput"), "contain");
        await WaitUntilAsync(() => Task.FromResult(renderer.CurrentResolvedSkin?.Background?.Fit == "contain"),
            "草稿背景使用可垂直移动的包含布局");
        focusToggle.IsChecked = true;
        await WaitUntilAsync(async () => await renderer.ExecuteScriptAsync(
            "window.__SKIN_MANAGER_BACKGROUND_POSITION__?.enabled === true;") == "true",
            "连续样式调整后开启背景焦点拖动");
        await BackgroundDragChecks.VerifyDraftDragAsync(browser, renderer);
        await WaitUntilAsync(() => Task.FromResult(
            editor.Draft.Manifest["background"]?["focusY"] is not null &&
            Math.Abs(ReadNumber(editor.Draft.Manifest["background"]?["focusY"], 0.5) - 0.5) > 0.001),
            "真实鼠标拖动contain留白更新草稿焦点坐标");
        var afterFocus = ReadNumber(editor.Draft.Manifest["background"]?["focusY"], 0.5);
        Find<Button>(editor, "UndoButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(editor.Draft.Manifest["background"]?["focusY"] is null,
            "一次焦点拖动可用一次撤销完整还原");
        Find<Button>(editor, "RedoButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Near(afterFocus, ReadNumber(editor.Draft.Manifest["background"]?["focusY"], 0.5), 0.002,
            "重做恢复焦点手势结果");

        focusToggle.IsChecked = false;
        await WaitUntilAsync(async () => await renderer.ExecuteScriptAsync(
            "window.__SKIN_MANAGER_BACKGROUND_POSITION__ === undefined;") == "true",
            "关闭背景位置模式后移除拖动拦截");
        await renderer.ExecuteScriptAsync("document.querySelector('[data-skin-part=\"window\"]')?.click(); true;");
        await WaitUntilAsync(() => Task.FromResult(modeTabs.SelectedIndex == 1 &&
            Find<TabControl>(editor, "EditorTabs").SelectedItem is TabItem { Name: "ComponentsTab" }),
            "关闭拖动后预览组件点击仍进入组件精细编辑页");
        modeTabs.SelectedIndex = 0;

        var backgroundColor = Find<TextBox>(editor, "CreationBackgroundHexInput");
        // The image currently covers the HEX panel; use a solid fill after validating image drag.
        Find<Button>(editor, "CreationUseColorButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(editor.Draft.Manifest["background"]?["image"] is null && !focusToggle.IsChecked.GetValueOrDefault(),
            "切换纯色背景会移除图片并关闭焦点模式");
        Check(editor.Draft.BuildPackage().ImageBytes is null, "纯色背景不携带已移除图片资源");
        var solidColorBeforeHex = ReadString(editor.Draft.Manifest["background"] as System.Text.Json.Nodes.JsonObject, "color");
        backgroundColor.Text = "#FFF4D6";
        Check(ReadString(editor.Draft.Manifest["background"] as System.Text.Json.Nodes.JsonObject, "color") == "#FFF4D6",
            "纯色HEX写入背景底色");

        // Removing the image is reversible; undo/redo keeps the scoped package asset alive when referenced.
        Find<Button>(editor, "UndoButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(ReadString(editor.Draft.Manifest["background"] as System.Text.Json.Nodes.JsonObject, "color") == solidColorBeforeHex &&
              editor.Draft.Manifest["background"]?["image"] is null,
            "撤销纯色背景颜色修改仍保留纯色步骤");
        Find<Button>(editor, "UndoButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(ReadString(editor.Draft.Manifest["background"] as System.Text.Json.Nodes.JsonObject, "image") is not null &&
              editor.Draft.BuildPackage().ImageBytes is { Length: > 0 },
            "撤销纯色切换恢复背景图片及资源");
        Find<Button>(editor, "RedoButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(editor.Draft.Manifest["background"]?["image"] is null, "重做纯色切换再次移除图片");
        Find<Button>(editor, "RedoButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(ReadString(editor.Draft.Manifest["background"] as System.Text.Json.Nodes.JsonObject, "color") == "#FFF4D6",
            "重做纯色背景颜色并恢复最终值");

        var newId = ReadString(editor.Draft.Manifest, "id")!;
        Find<Expander>(editor, "MetadataExpander").IsExpanded = true;
        var authorInput = Find<TextBox>(editor, "AuthorInput");
        Check(authorInput.Text.Length == 0 && editor.Draft.Manifest["author"] is null,
            "新建草稿作者默认留空且不自动填入固定作者");
        authorInput.Text = "创作作者验收";
        Check(ReadString(editor.Draft.Manifest, "author") == "创作作者验收", "作者信息写入已有author字段");
        authorInput.Text = string.Empty;
        Check(editor.Draft.Manifest["author"] is null, "清空作者后删除可选author字段");
        authorInput.Text = "创作作者验收";
        Find<TextBox>(editor, "NameInput").Text = "创作流程验收";
        var savedDraft = editor.Draft.BuildPackage();
        Check(GetPreviewOptions(window, savedDraft).UserTransparency is null,
            "保存前皮肤预览仍不受手动应用透明度影响");
        Check(renderer.CurrentResolvedSkin?.PanelOpacityOverride is null,
            "皮肤默认透明度在草稿预览中保持生效");
        Find<Button>(editor, "SaveButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntilAsync(() => Task.FromResult(!editor.IsDirty && editor.Visibility == Visibility.Collapsed && store.ContainsId(newId)),
            "新建皮肤使用名称区保存到皮肤库");
        await WaitUntilAsync(() => Task.FromResult(Find<CheckBox>(window, "PreviewTransparencyFollowCheckBox").IsEnabled),
            "保存完成并恢复预览透明度控件");
        var transparencyFollowEnabled = Find<CheckBox>(window, "PreviewTransparencyFollowCheckBox").IsEnabled;
        var restoredUserTransparency = GetPreviewOptions(window, store.LoadSkin(newId)).UserTransparency;
        Check(transparencyFollowEnabled && restoredUserTransparency == 83,
            $"退出编辑后恢复原有应用透明度偏好 (enabled={transparencyFollowEnabled}, value={restoredUserTransparency}, input={transparencyInput.Text})");
        Check(store.LoadSkin(newId).Definition.Author == "创作作者验收",
            "新建皮肤保存重载后保留填写的作者");
        Check(Find<MenuItem>(window, "ExportMenuItem").IsEnabled && !Find<MenuItem>(window, "SubmitSkinMenuItem").IsEnabled &&
            !Find<Button>(window, "SubmitSavedSkinButton").IsEnabled && Find<TextBlock>(window, "SavedSkinMarketHint").IsVisible &&
            Find<TextBlock>(window, "SavedSkinMarketHint").Text == "市场投稿需要背景图片或视频。",
            "纯色皮肤保存后可导出，投稿入口明确提示需要背景图片或视频");
        VerifySavedZip(store, newId, Path.Combine(testRoot, "solid-color.zip"));

        CloseTestWindow(window);
    }

    private static async Task VerifyEditorCatalogLocalizationAsync(
        MainWindow window,
        SkinEditorView editor,
        ComboBox scope)
    {
        var editorTabs = Find<TabControl>(editor, "EditorTabs");
        var previousTab = editorTabs.SelectedItem;
        editorTabs.SelectedItem = Find<TabItem>(editor, "ComponentsTab");
        var componentInput = Find<ComboBox>(editor, "ComponentInput");
        var stateInput = Find<ComboBox>(editor, "ComponentStateInput");
        var propertyInput = Find<ComboBox>(editor, "AddComponentPropertyInput");
        var fields = Find<ItemsControl>(editor, "ComponentFields");

        componentInput.SelectedValue = "content";
        componentInput.SelectedValue = "window";
        stateInput.SelectedValue = "hover";
        var state = editor.Draft.Manifest["variants"]?["dark"]?["components"]?["window"]?["states"]?["hover"] as System.Text.Json.Nodes.JsonObject;
        var definition = SkinDefinitionCatalog.DefaultComponentEditorFields.FirstOrDefault(candidate =>
            candidate.EditorKind != SkinEditorFieldKind.Unsupported && state?[candidate.Key] is null)
            ?? throw new InvalidDataException("测试用例找不到可添加的组件属性。");
        propertyInput.SelectedValue = definition.Key;
        var addProperty = typeof(SkinEditorView).GetMethod("AddComponentPropertyButton_Click", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingMethodException(nameof(SkinEditorView), "AddComponentPropertyButton_Click");
        addProperty.Invoke(editor, [new Button(), new RoutedEventArgs()]);
        var field = fields.Items.Cast<SkinEditorView.SkinEditorField>()
            .Single(candidate => candidate.Path[^1] == definition.Key);
        field.Value = field.IsColor ? "#C0FFEE" : "17";

        var draftJson = editor.Draft.Manifest.ToJsonString();
        var draftValue = field.Value;
        var draftChangedEvents = 0;
        editor.DraftChanged += (_, _) => draftChangedEvents++;
        AppLocalization.SetLanguage(AppLanguage.English);
        await window.Dispatcher.InvokeAsync(() => window.UpdateLayout(), System.Windows.Threading.DispatcherPriority.Render);
        Check(ReadOptionLabel(componentInput.SelectedItem) == "Window" &&
              ReadOptionLabel(stateInput.SelectedItem) == "Hover" &&
              ReadOptionLabel(propertyInput.SelectedItem) == AppLocalization.Get(definition.Label) &&
              field.Label == AppLocalization.Get(definition.Label),
            "英语下动态组件、状态、属性选项与字段标签来自 Core source 翻译");
        Check(editor.SelectedScope == "dark" && componentInput.SelectedValue as string == "window" &&
              stateInput.SelectedValue as string == "hover" && propertyInput.SelectedValue as string == definition.Key &&
              field.Value == draftValue && editor.Draft.Manifest.ToJsonString() == draftJson && editor.IsDirty &&
              draftChangedEvents == 0,
            "切换到英语保留写入范围、组件/属性/状态选择及脏草稿值");
        Check(Find<TextBlock>(editor, "EditorTitle").Text == "New skin" &&
              Find<Button>(editor, "SaveButton").Content?.ToString() == "Create skin",
            "编辑器标题和长保存按钮使用英语，未重建草稿表单");

        AppLocalization.SetLanguage(AppLanguage.SimplifiedChinese);
        await window.Dispatcher.InvokeAsync(() => window.UpdateLayout(), System.Windows.Threading.DispatcherPriority.Render);
        Check(ReadOptionLabel(componentInput.SelectedItem) == "窗口" &&
              ReadOptionLabel(stateInput.SelectedItem) == "悬停" &&
              ReadOptionLabel(propertyInput.SelectedItem) == definition.Label && field.Label == definition.Label &&
              field.Value == draftValue && editor.Draft.Manifest.ToJsonString() == draftJson &&
              editor.SelectedScope == "dark" && draftChangedEvents == 0,
            "切回中文后恢复 Core 中文source显示且不覆盖字段草稿或当前选择");

        field.Value = string.Empty;
        stateInput.SelectedValue = "default";
        editorTabs.SelectedItem = previousTab;
    }

    private static string ReadOptionLabel(object? option) =>
        option?.GetType().GetProperty("Label", BindingFlags.Instance | BindingFlags.Public)?.GetValue(option) as string
        ?? string.Empty;

    private static async Task VerifyCopyWorkflowAsync(
        string testRoot,
        BasePackage basePackage,
        byte[] ayanamiBytes,
        byte[] sayaBytes,
        string screenshotDirectory)
    {
        var store = new SkinStore(Path.Combine(testRoot, "copy-library"));
        store.Initialize();
        var ayanami = SkinPackageReader.ReadZipBytes(ayanamiBytes);
        var saya = SkinPackageReader.ReadZipBytes(sayaBytes);
        store.Save(ayanami, replaceExisting: false);
        store.Save(saya, replaceExisting: false);

        var window = CreateWindow(store, basePackage, Path.Combine(testRoot, "copy-preview"));
        window.Show();
        await WaitUntilAsync(() => Task.FromResult(Find<ListBox>(window, "SkinList").Items.Count == 2), "载入Ayanami与Saya样例皮肤");
        var browser = Find<WebView2>(window, "PreviewBrowser");
        var renderer = await WaitForRendererAsync(window, "加载样例皮肤本地预览");

        // A visible original-base comparison must not leave the editor showing the base document.
        var originalBase = Find<CheckBox>(window, "PreviewOriginalBaseCheckBox");
        originalBase.IsChecked = true;
        await WaitUntilAsync(async () => await renderer.ExecuteScriptAsync(
            "document.documentElement.getAttribute('data-skin-preview-mode') === 'base';") == "true",
            "原版对照切到基础预览");
        Find<MenuItem>(window, "NewSkinButton").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var editor = Find<SkinEditorView>(window, "SkinEditor");
        await WaitUntilAsync(async () => await renderer.ExecuteScriptAsync(
            "document.documentElement.getAttribute('data-skin-preview-mode') === 'package';") == "true",
            "从原版对照进入编辑后显示草稿皮肤");
        Check(!originalBase.IsChecked.GetValueOrDefault() && browser.Visibility == Visibility.Visible,
            "进入编辑时清除原版对照并恢复WebView预览");
        Find<Button>(editor, "CancelButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntilAsync(() => Task.FromResult(editor.Visibility == Visibility.Collapsed), "取消未改动的新建草稿");

        // The original-image overlay uses a separate WPF layer and must be cleared on editor entry too.
        Find<Button>(window, "OriginalButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntilAsync(() => Task.FromResult(Find<Grid>(window, "OriginalImageLayer").Visibility == Visibility.Visible),
            "打开原图对照层");
        Find<MenuItem>(window, "NewSkinButton").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        editor = Find<SkinEditorView>(window, "SkinEditor");
        await WaitUntilAsync(async () => await renderer.ExecuteScriptAsync(
            "document.documentElement.getAttribute('data-skin-preview-mode') === 'package';") == "true",
            "从原图层进入编辑后重新显示草稿");
        Check(Find<Grid>(window, "OriginalImageLayer").Visibility == Visibility.Collapsed &&
              browser.Visibility == Visibility.Visible,
            "进入编辑时隐藏原图层并恢复草稿预览");
        Find<Button>(editor, "CancelButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntilAsync(() => Task.FromResult(editor.Visibility == Visibility.Collapsed), "取消第二个未改动草稿");

        await VerifyComposerCanvasAsync(window, editor, browser, renderer, store, ayanami, SkinScene.Home, screenshotDirectory);
        await VerifyComposerCanvasAsync(window, editor, browser, renderer, store, saya, SkinScene.Conversation, screenshotDirectory);

        SelectSkin(window, saya.Id);
        await WaitUntilAsync(() => Task.FromResult(renderer.CurrentResolvedSkin?.Appearance == SkinAppearance.Dark),
            "选中Saya深色样例");
        var menu = Find<Button>(window, "MoreActionsButton").ContextMenu
            ?? throw new InvalidOperationException("皮肤更多操作菜单未创建。");
        Check(Find<MenuItem>(window, "SubmitSkinMenuItem").IsEnabled &&
            !Find<Button>(window, "SubmitSavedSkinButton").IsVisible, "已有图片皮肤可从更多菜单投稿，无需重新保存");
        ((MenuItem)menu.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        editor = Find<SkinEditorView>(window, "SkinEditor");
        Check(editor.IsNew && editor.IsCreationMode, "以Saya为基础创建进入简化创作页");
        var firstCopyId = ReadString(editor.Draft.Manifest, "id")!;
        Check(firstCopyId == $"{saya.Id}-copy" && !store.ContainsId(firstCopyId),
            "基于皮肤创建分配第一个唯一副本ID");
        var draftCopy = editor.Draft.BuildPackage();
        Check(draftCopy.Definition.FormatVersion == 2 && draftCopy.Definition.Author == saya.Definition.Author && FilesEqual(draftCopy, saya),
            "副本保留Saya作者声明与所有图片资源");
        Near(saya.Definition.Tokens["radius.control"].Number ?? double.NaN,
            Find<Slider>(editor, "CornerRadiusSlider").Value, 0.001,
            "Saya副本创作页显示来源皮肤已有的控件圆角");
        var copyBrowser = Find<WebView2>(window, "PreviewBrowser");
        await WaitUntilAsync(() => Task.FromResult(
            renderer.CurrentResolvedSkin?.Background?.ImageBytes is { Length: > 0 }), "Saya副本创作预览保留背景图片");
        await WaitForCreatorPreviewStableAsync(window, editor, copyBrowser, renderer);
        await CaptureAsync(window, copyBrowser, Path.Combine(screenshotDirectory, "创作-以Saya为基础.png"));

        Find<TextBox>(editor, "NameInput").Text = "Saya 副本验收";
        Find<Button>(editor, "SaveButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntilAsync(() => Task.FromResult(editor.Visibility == Visibility.Collapsed && store.ContainsId(firstCopyId)),
            "保存Saya副本而不覆盖原皮肤");
        await WaitUntilAsync(() => Task.FromResult(Find<Button>(window, "ImportButton").IsEnabled),
            "副本保存与预览刷新完成后再创建第二个副本");
        var savedCopy = store.LoadSkin(firstCopyId);
        Check(savedCopy.Name == "Saya 副本验收" && savedCopy.Definition.Author == saya.Definition.Author && FilesEqual(savedCopy, saya),
            "副本保存名称且保留作者与背景图片资源");
        Check(Find<MenuItem>(window, "ExportMenuItem").IsEnabled && Find<Button>(window, "SubmitSavedSkinButton").IsEnabled,
            "图片皮肤保存后同时提供导出和投稿入口");
        VerifySavedZip(store, firstCopyId, Path.Combine(testRoot, "saya-copy.zip"));

        SelectSkin(window, saya.Id);
        await WaitUntilAsync(() => Task.FromResult(GetSelectedPackageId(window) == saya.Id), "重新选中Saya作为副本来源");
        ((MenuItem)menu.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        editor = Find<SkinEditorView>(window, "SkinEditor");
        var secondCopyId = ReadString(editor.Draft.Manifest, "id")!;
        var expectedSecondCopyId = $"{saya.Id}-copy-2";
        Check(secondCopyId == expectedSecondCopyId && !store.ContainsId(secondCopyId),
            $"再次创建副本使用新的唯一ID (actual={secondCopyId}, expected={expectedSecondCopyId})");
        Find<CheckBox>(editor, "BackgroundFocusModeCheckBox").IsChecked = true;
        await WaitUntilAsync(async () => await renderer.ExecuteScriptAsync(
            "window.__SKIN_MANAGER_BACKGROUND_POSITION__?.enabled === true;") == "true",
            "副本开启背景焦点编辑");
        Find<Button>(editor, "CreationUseColorButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntilAsync(async () => await renderer.ExecuteScriptAsync(
            "window.__SKIN_MANAGER_BACKGROUND_POSITION__ === undefined;") == "true",
            "纯色切换通知预览退出焦点模式");
        Check(Find<CheckBox>(editor, "BackgroundFocusModeCheckBox").IsChecked == false &&
              editor.Draft.Manifest["background"]?["image"] is null,
            "切换纯色后创作面板关闭图片焦点工具");
        Find<Button>(editor, "UndoButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(editor.Draft.BuildPackage().ImageBytes is { Length: > 0 },
            "撤销纯色切换后副本图片资源仍可恢复");
        var copyFocusToggle = Find<CheckBox>(editor, "BackgroundFocusModeCheckBox");
        copyFocusToggle.IsChecked = true;
        await WaitUntilAsync(async () => await renderer.ExecuteScriptAsync(
            "window.__SKIN_MANAGER_BACKGROUND_POSITION__?.enabled === true;") == "true",
            "副本撤销恢复图片后可再次开启焦点模式");
        Find<Button>(editor, "RedoButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntilAsync(async () => await renderer.ExecuteScriptAsync(
            "window.__SKIN_MANAGER_BACKGROUND_POSITION__ === undefined;") == "true",
            "重做移除图片时同步关闭预览焦点模式");
        Check(copyFocusToggle.IsChecked == false && editor.Draft.Manifest["background"]?["image"] is null,
            "重做撤销到无图状态后关闭焦点工具");

        editor.SetSkinId(saya.Id);
        Find<Button>(editor, "SaveButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntilAsync(() => Task.FromResult(Find<TextBlock>(editor, "ValidationErrorText").Visibility == Visibility.Visible),
            "同ID新建被阻止并显示恢复提示");
        Check(store.LoadSkin(saya.Id).Definition.Author == saya.Definition.Author && store.GetCatalog().Count == 3,
            "新建或副本ID冲突不会替换已有皮肤");
        editor.SetSkinId(secondCopyId);
        Find<TextBox>(editor, "NameInput").Text = "Saya 第二副本";
        Find<Button>(editor, "SaveButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntilAsync(() => Task.FromResult(editor.Visibility == Visibility.Collapsed && store.ContainsId(secondCopyId)),
            "唯一副本ID通过验证并保存");

        CloseTestWindow(window);
    }

    private static async Task VerifyComposerCanvasAsync(
        MainWindow window,
        SkinEditorView editor,
        WebView2 browser,
        ThemePreviewRenderer renderer,
        SkinStore store,
        SkinPackage source,
        SkinScene scene,
        string screenshotDirectory)
    {
        var label = $"{source.Name} {scene}";
        SelectSkin(window, source.Id);
        await WaitUntilAsync(() => Task.FromResult(GetSelectedPackageId(window) == source.Id &&
            Find<TextBlock>(window, "PreviewStatus").Visibility == Visibility.Collapsed),
            $"{label} 载入样例并完成库预览");
        Find<Button>(window, "EditSkinButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        SelectByTag(Find<ComboBox>(window, "PreviewSceneBox"), scene == SkinScene.Home ? "home" : "conversation");
        await WaitUntilAsync(async () => editor.IsVisible && editor.Opacity >= 0.99 &&
            Find<Border>(window, "LibraryBorder").Visibility == Visibility.Collapsed &&
            Find<Grid>(window, "SelectedSummary").Visibility == Visibility.Collapsed &&
            Find<TextBlock>(window, "PreviewStatus").Text == "预览草稿 · 点击组件可切换编辑目标" &&
            renderer.CurrentResolvedSkin is { } resolved &&
            resolved.Appearance == source.Appearance && resolved.Scene == scene &&
            await renderer.ExecuteScriptAsync($"innerWidth === {PreviewDocumentBuilder.CanvasWidth} && innerHeight === {PreviewDocumentBuilder.CanvasHeight}") == "true" &&
            await renderer.ExecuteScriptAsync("window.__SKIN_MANAGER_COMPONENT_PICKER__?.enabled === true;") == "true",
            $"{label} 画布可点选");

        var savedManifest = editor.Draft.Manifest.ToJsonString();
        var slider = Find<Slider>(editor, "CanvasTransparencySlider");
        Check(!slider.IsVisible, $"{label} 未点选时隐藏组件透明度");
        var original = await ReadCanvasStyleAsync(renderer);
        await ClickCanvasElementAsync(browser, renderer, """
            document.querySelector('[data-skin-part="composer.editor"]')?.firstElementChild ??
            document.querySelector('[data-skin-part="composer.editor"]')
            """);
        await WaitUntilAsync(async () => slider.IsVisible && slider.IsEnabled &&
            editor.SelectedCanvasComponent == "composer" && (await ReadCanvasStyleAsync(renderer)).Picked,
            $"{label} 点击输入文字区的子节点高亮可见输入面板");
        Near((1 - original.Alpha) * 100, slider.Value, 0.5, $"{label} 滑块读取实际填充透明度");

        if (scene == SkinScene.Home)
        {
            RaiseSliderMouse(slider, UIElement.PreviewMouseLeftButtonDownEvent);
        }
        else
        {
            RaiseSliderKeyDown(slider, Key.Right);
        }

        slider.Value = 42;
        await WaitUntilAsync(async () =>
        {
            var live = await ReadCanvasStyleAsync(renderer);
            return live.Picked && live.Document == original.Document && live.SidebarColor == original.SidebarColor &&
                Math.Abs(live.Alpha - 0.58) < 0.01;
        }, $"{label} 手势进行中输入面板单独刷新，无需重新载入页面");
        slider.Value = 53;
        slider.Value = 67;
        if (scene == SkinScene.Home)
        {
            RaiseSliderMouse(slider, UIElement.PreviewMouseLeftButtonUpEvent);
        }
        else
        {
            RaiseSliderLostKeyboardFocus(slider, window);
        }

        Near(0.33, ReadNumber(editor.Draft.Manifest["components"]?["composer"]?["fillOpacity"], double.NaN), 0.001,
            $"{label} 滑块只写入输入面板的填充透明度");
        Check(SkinDraft.FromPackage(store.LoadSkin(source.Id)).Manifest.ToJsonString() == savedManifest,
            $"{label} 实时调整期间已保存的皮肤内容保持原值");
        await WaitUntilAsync(async () => Math.Abs((await ReadCanvasStyleAsync(renderer)).Alpha - 0.33) < 0.01,
            $"{label} 预览应用手势最终值");
        await CaptureAsync(window, browser, Path.Combine(screenshotDirectory, $"画布点选-{source.Name}.png"));

        if (scene == SkinScene.Home)
        {
            var scope = Find<ComboBox>(editor, "CanvasScopeInput");
            SelectByTag(scope, "dark");
            Check(Find<TextBlock>(editor, "CanvasOpacityStatus").Text == "沿用组件默认" &&
                Find<TextBlock>(editor, "CanvasScopeNotice").IsVisible && Math.Abs(slider.Value - 67) < 0.5,
                $"{label} 非当前预览范围仍可选，并区分继承的组件值与整体令牌");
            SelectByTag(scope, "base");
            await ClickCanvasElementAsync(browser, renderer, "document.querySelector('[data-skin-part=\"sidebar\"]')");
            await WaitUntilAsync(() => Task.FromResult(editor.SelectedCanvasComponent == "sidebar" &&
                Find<TabItem>(editor, "CanvasComponentTab").Header as string == "侧栏" && slider.IsVisible),
                $"{label} 点选侧栏后显示对应组件控件");
        }

        var undo = Find<Button>(editor, "UndoButton");
        undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntilAsync(async () =>
        {
            var restored = await ReadCanvasStyleAsync(renderer);
            return !undo.IsEnabled && slider.IsVisible && slider.IsEnabled && editor.SelectedCanvasComponent == "composer" && restored.Picked &&
                Math.Abs(original.Alpha - restored.Alpha) < 0.01 &&
                Math.Abs((1 - original.Alpha) * 100 - slider.Value) < 0.5;
        }, $"{label} 一次撤销恢复整段手势、滑块数值与点选高亮");
        Check(editor.Draft.Manifest.ToJsonString() == savedManifest && !editor.IsDirty,
            $"{label} 撤销恢复原始草稿");
        if (scene == SkinScene.Conversation)
        {
            await VerifyContextScopeAsync(window, editor, browser, renderer, original.Alpha, screenshotDirectory);
        }

        Find<TabControl>(editor, "EditorModeTabs").SelectedItem = Find<TabItem>(editor, "OverallEditorTab");
        await WaitUntilAsync(async () => editor.SelectedCanvasComponent is null &&
            Find<Border>(editor, "BackgroundDropZone").IsVisible &&
            await renderer.ExecuteScriptAsync("document.querySelector('[data-skin-editor-picked]') === null;") == "true",
            $"{label} 返回整体入口恢复背景工具并退出组件选中");
        Find<Button>(editor, "CancelButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntilAsync(() => Task.FromResult(!editor.IsVisible), $"{label} 退出画布编辑");
    }

    private static async Task VerifyContextScopeAsync(
        MainWindow window, SkinEditorView editor, WebView2 browser, ThemePreviewRenderer renderer,
        double originalAlpha, string screenshotDirectory)
    {
        var scope = Find<ComboBox>(editor, "CanvasScopeInput");
        var scene = Find<ComboBox>(window, "PreviewSceneBox");
        var appearance = Find<ComboBox>(window, "PreviewAppearanceBox");
        var slider = Find<Slider>(editor, "CanvasTransparencySlider");
        var status = Find<TextBlock>(editor, "CanvasOpacityStatus");
        var undo = Find<Button>(editor, "UndoButton");
        var opacityPath = editor.Draft.Manifest;
        SelectByTag(scope, "conversation");
        Check(status.Text == "跟随整体", "显式令牌引用被识别为跟随整体");
        ChangeSliderInOneGesture(slider, 52, 63, 72);
        SelectByTag(scene, "home");
        SelectByTag(appearance, "light");
        await WaitUntilAsync(async () => renderer.CurrentResolvedSkin is { Scene: SkinScene.Home, Appearance: SkinAppearance.Light } &&
            scope.SelectedItem is ComboBoxItem { Tag: "conversation" } && Find<TextBlock>(editor, "CanvasScopeNotice").IsVisible &&
            Math.Abs((await ReadCanvasStyleAsync(renderer)).Alpha - originalAlpha) < 0.01,
            "手势后立即切换预览场景和明暗仍保留写入范围，首页不应用对话覆盖");
        Near(0.28, ReadNumber(opacityPath["scenes"]?["conversation"]?["components"]?["composer"]?["fillOpacity"], double.NaN), 0.001,
            "仅对话写入 scenes.conversation.components.composer.fillOpacity");
        Check(ReadString(opacityPath["components"]?["composer"]?["fillOpacity"]) == "{material.fillOpacity}",
            "场景编辑保留基础输入面板的整体令牌引用");

        SelectByTag(appearance, "skin");
        SelectByTag(scene, "conversation");
        await WaitUntilAsync(async () => renderer.CurrentResolvedSkin is { Scene: SkinScene.Conversation, Appearance: SkinAppearance.Dark } &&
            Math.Abs((await ReadCanvasStyleAsync(renderer)).Alpha - 0.28) < 0.01, "回到对话预览后显示已写入的覆盖");
        SelectByTag(scope, "base");
        await WaitUntilAsync(() => Task.FromResult(status.Text.Contains("仅对话", StringComparison.Ordinal)),
            "整体范围清楚提示当前预览使用对话覆盖");

        SelectByTag(scope, "conversation");
        var reset = Find<Button>(editor, "CanvasOpacityReset");
        Check(reset.IsEnabled, "存在场景覆盖时启用恢复跟随");
        reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntilAsync(async () => !reset.IsEnabled && status.Text == "跟随整体" &&
            Math.Abs((await ReadCanvasStyleAsync(renderer)).Alpha - originalAlpha) < 0.01,
            "恢复跟随只删除当前范围覆盖，CSS 恢复整体填充");
        Check(editor.Draft.Manifest["scenes"]?["conversation"]?["components"]?["composer"]?["fillOpacity"] is null,
            "草稿中对话覆盖字段已移除");
        undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        SelectByTag(appearance, "light");
        await WaitUntilAsync(async () => reset.IsEnabled && scope.SelectedItem is ComboBoxItem { Tag: "conversation" } &&
            renderer.CurrentResolvedSkin is { Scene: SkinScene.Conversation, Appearance: SkinAppearance.Light } &&
            Math.Abs((await ReadCanvasStyleAsync(renderer)).Alpha - 0.28) < 0.01,
            "撤销恢复场景覆盖，同时保留独立的预览外观和写入范围");
        undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntilAsync(async () => !editor.IsDirty && Math.Abs((await ReadCanvasStyleAsync(renderer)).Alpha - originalAlpha) < 0.01,
            "撤销场景编辑恢复原始皮肤");

        SelectByTag(appearance, "skin");
        await WaitUntilAsync(() => Task.FromResult(renderer.CurrentResolvedSkin?.Appearance == SkinAppearance.Dark), "对话组件检查恢复Saya深色");
        Check(await renderer.ExecuteScriptAsync("""
            (() => {
              const surface = document.querySelector('[data-user-message-bubble]');
              surface.style.setProperty('background-color', 'color(srgb 1 0 0 / 0.5)', 'important');
              return getComputedStyle(surface).backgroundColor.startsWith('color(srgb');
            })()
            """) == "true", "WebView2 原生消息表面返回 CSS Color 4 计算值");
        await ClickCanvasElementAsync(browser, renderer, "document.querySelector('[data-user-message-bubble]')");
        await WaitUntilAsync(() => Task.FromResult(editor.SelectedCanvasComponent == "message.user" && Find<Button>(editor, "CanvasColorButton").IsEnabled),
            "点选真实消息气泡打开对应检查器");
        var swatch = Find<Border>(editor, "CanvasColorSwatch");
        Check(swatch.Background is SolidColorBrush { Color: { R: 255, G: 0, B: 0, A: 128 } } &&
            Math.Abs(slider.Value - 50) < 0.5 && !editor.IsDirty,
            "原生 CSS Color 4 色样保留 sRGB 色彩与半透明度，草稿无写入");
        await renderer.ExecuteScriptAsync("""
            document.querySelector('[data-user-message-bubble]').style.removeProperty('background-color');
            """);
        var radius = Find<Slider>(editor, "CanvasRadiusSlider");
        ChangeSliderInOneGesture(radius, 18, 20);
        Find<Button>(editor, "CanvasColorButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Find<ColorPickerControl>(editor, "ColorPicker").SetColor(new CssRgba(43, 104, 92, 255), notify: true);
        Find<Button>(editor, "PaletteConfirmButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntilAsync(async () => await renderer.ExecuteScriptAsync("""
            (() => {
              const surface = document.querySelector('[data-user-message-bubble]');
              const style = getComputedStyle(surface);
              return surface.dataset.skinEditorPicked === 'true' && style.borderTopLeftRadius === '20px' &&
                /^rgba?\(43, 104, 92(?:,|\))/.test(style.backgroundColor);
            })()
            """) == "true", "消息气泡圆角与表面颜色使用真实预览样式");
        window.Width = 960;
        window.Height = 640;
        await CaptureAsync(window, browser, Path.Combine(screenshotDirectory, "画布点选-Saya-960x640.png"));
        window.Width = 1240;
        window.Height = 840;
        await window.Dispatcher.InvokeAsync(window.UpdateLayout);

        Find<Button>(editor, "CanvasAdvancedButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntilAsync(() => Task.FromResult(Find<ComboBox>(editor, "ComponentStateInput").IsVisible &&
            Find<ComboBox>(editor, "ComponentInput").SelectedValue as string == "message.user" &&
            Find<ComboBox>(editor, "ScopeInput").SelectedItem is ComboBoxItem { Tag: "conversation" }),
            "更多属性和状态直接打开对应组件及写入范围");
        undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntilAsync(async () => !editor.IsDirty && editor.IsCanvasComponentMode &&
            await renderer.ExecuteScriptAsync("""
                !/^rgba?\(43, 104, 92(?:,|\))/.test(getComputedStyle(document.querySelector('[data-user-message-bubble]')).backgroundColor)
                """) == "true", "撤销气泡颜色和圆角并返回对应检查器");
    }

    private static async Task ClickCanvasElementAsync(WebView2 browser, ThemePreviewRenderer renderer, string selectorScript)
    {
        await renderer.ExecuteScriptAsync($$"""
            (() => {
              const target = {{selectorScript}};
              target.scrollIntoView({ block: 'nearest', behavior: 'instant' });
            })()
            """);
        await PreviewViewportChecks.WaitForRenderedFrameAsync(browser);
        var result = await renderer.ExecuteScriptAsync($$"""
            (() => {
              const target = {{selectorScript}};
              const rect = target.getBoundingClientRect();
              const x = rect.x + rect.width / 2;
              const y = rect.y + rect.height / 2;
              const hit = document.elementFromPoint(x, y);
              const part = target.closest('[data-skin-part]')?.dataset.skinPart;
              const hitPart = hit?.closest('[data-skin-part]')?.dataset.skinPart;
              if (!part || part !== hitPart) return {part, hitPart, x, y};
              hit.click();
              return true;
            })()
            """);
        Check(result == "true", $"画布点位命中并点击目标组件 {result}");
    }

    private static async Task<(double Alpha, bool Picked, string Document, string SidebarColor)> ReadCanvasStyleAsync(ThemePreviewRenderer renderer)
    {
        var result = await renderer.ExecuteScriptAsync("""
            (() => {
              const owner = document.querySelector('[data-skin-part="composer"]');
              const surface = window.__SKIN_MANAGER_NATIVE_FILL__.surfaceFor(owner, "composer");
              const style = getComputedStyle(surface);
              const color = style.backgroundColor.match(/[\d.]+/g);
              const outline = style.outlineStyle === 'solid' && parseFloat(style.outlineWidth) > 0;
              const picked = surface.dataset.skinEditorPicked === 'true' && outline &&
                document.querySelectorAll('[data-skin-editor-picked="true"]').length === 1;
              const sidebar = document.querySelector('[data-skin-part="sidebar"]');
              return [color?.[3] ?? '1', String(picked), location.pathname, getComputedStyle(sidebar).backgroundColor];
            })()
            """);
        var values = JsonSerializer.Deserialize<string[]>(result)
            ?? throw new InvalidOperationException("无法读取画布输入面板的计算样式。");
        return (double.Parse(values[0], System.Globalization.CultureInfo.InvariantCulture),
            values[1] == "true", values[2], values[3]);
    }

    private static MainWindow CreateWindow(SkinStore store, BasePackage basePackage, string previewPath) => new(
        store,
        basePackage,
        previewProfileDirectory: previewPath,
        readRuntimeStatusOnLoad: false,
        closeAfterSuccessfulInstall: false)
    {
        Width = 1240,
        Height = 840,
        Left = 32,
        Top = 32,
        WindowStartupLocation = WindowStartupLocation.Manual,
        Topmost = true,
        ShowInTaskbar = false,
        WindowStyle = WindowStyle.None,
        ResizeMode = ResizeMode.NoResize
    };

    private static async Task CaptureAsync(MainWindow window, WebView2 browser, string path)
    {
        await window.Dispatcher.InvokeAsync(window.UpdateLayout);
        await Program.SaveManagerWindowScreenshotAsync(window, browser, path);
    }

    private static Task WaitForCreatorPreviewStableAsync(
        MainWindow window,
        SkinEditorView editor,
        WebView2 browser,
        ThemePreviewRenderer renderer) => WaitUntilAsync(() => Task.FromResult(
            editor.IsCreationMode &&
            editor.Visibility == Visibility.Visible && editor.Opacity >= 0.99 &&
            Find<Border>(window, "EditorPanel").Visibility == Visibility.Visible &&
            Find<Border>(window, "EditorPanel").Opacity >= 0.99 &&
            Find<Border>(window, "LibraryBorder").Visibility == Visibility.Collapsed &&
            Find<Grid>(window, "SelectedSummary").Visibility == Visibility.Collapsed &&
            browser.Visibility == Visibility.Visible &&
            Find<TextBlock>(window, "PreviewStatus").Text == "预览草稿 · 点击组件可切换编辑目标" &&
            Find<TextBlock>(window, "PreviewStatus").Opacity >= 0.99 &&
            renderer.CurrentResolvedSkin?.Background?.ImageBytes is { Length: > 0 }),
            "创作页切换与副本预览完整稳定后再截图");

    private static async Task CommitTransparencyAsync(MainWindow window)
    {
        var method = typeof(MainWindow).GetMethod("CommitTransparencyInputAsync", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingMethodException(typeof(MainWindow).FullName, "CommitTransparencyInputAsync");
        await (Task)(method.Invoke(window, null) ?? throw new InvalidOperationException("透明度提交没有返回任务。"));
    }

    private static PreviewOptions GetPreviewOptions(MainWindow window, SkinPackage package)
    {
        var method = typeof(MainWindow).GetMethod("GetPreviewOptions", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingMethodException(typeof(MainWindow).FullName, "GetPreviewOptions");
        return (PreviewOptions)(method.Invoke(window, [package])
            ?? throw new InvalidOperationException("管理器没有返回预览选项。"));
    }

    private static async Task<ThemePreviewRenderer> WaitForRendererAsync(MainWindow window, string label)
    {
        var field = typeof(MainWindow).GetField("_previewRenderer", BindingFlags.Instance | BindingFlags.NonPublic)!;
        ThemePreviewRenderer? renderer = null;
        await WaitUntilAsync(() => Task.FromResult(
            Find<WebView2>(window, "PreviewBrowser").Visibility == Visibility.Visible &&
            (renderer = field.GetValue(window) as ThemePreviewRenderer)?.CurrentResolvedSkin is not null), label);
        return renderer!;
    }

    private static void ChangeSliderInOneGesture(Slider slider, params double[] values)
    {
        RaiseSliderMouse(slider, UIElement.PreviewMouseLeftButtonDownEvent);
        foreach (var value in values)
        {
            slider.Value = value;
        }

        RaiseSliderMouse(slider, UIElement.PreviewMouseLeftButtonUpEvent);
    }

    private static void RaiseSliderMouse(Slider slider, RoutedEvent routedEvent) =>
        slider.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        {
            RoutedEvent = routedEvent
        });

    private static void RaiseSliderKeyDown(Slider slider, Key key)
    {
        var source = PresentationSource.FromVisual(slider)
            ?? throw new InvalidOperationException("创作滑块尚未连接到 WPF 窗口。");
        slider.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent
        });
    }

    private static void RaiseSliderLostKeyboardFocus(Slider slider, Window window) =>
        slider.RaiseEvent(new KeyboardFocusChangedEventArgs(
            Keyboard.PrimaryDevice, Environment.TickCount, slider, window)
        {
            RoutedEvent = Keyboard.LostKeyboardFocusEvent
        });

    private static void SelectByTag(ComboBox comboBox, string tag)
    {
        comboBox.SelectedItem = comboBox.Items.Cast<ComboBoxItem>()
            .Single(item => string.Equals(item.Tag?.ToString(), tag, StringComparison.Ordinal));
    }

    private static void SelectSkin(MainWindow window, string id)
    {
        var list = Find<ListBox>(window, "SkinList");
        list.SelectedItem = list.Items.Cast<object>().Single(item =>
        {
            var entry = item.GetType().GetProperty("Entry", BindingFlags.Instance | BindingFlags.Public)?.GetValue(item);
            return string.Equals(entry?.GetType().GetProperty("Id")?.GetValue(entry)?.ToString(), id, StringComparison.OrdinalIgnoreCase);
        });
    }

    private static string? GetSelectedPackageId(MainWindow window) =>
        typeof(MainWindow).GetField("_selectedPackage", BindingFlags.Instance | BindingFlags.NonPublic)
            ?.GetValue(window) is SkinPackage package ? package.Id : null;

    private static bool FilesEqual(SkinPackage left, SkinPackage right)
    {
        var leftFiles = left.Files.Where(pair => !pair.Key.Equals("skin.json", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
        var rightFiles = right.Files.Where(pair => !pair.Key.Equals("skin.json", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
        return leftFiles.Count == rightFiles.Count && leftFiles.All(pair =>
            rightFiles.TryGetValue(pair.Key, out var bytes) && pair.Value.AsSpan().SequenceEqual(bytes));
    }

    private static void VerifySavedZip(SkinStore store, string id, string path)
    {
        store.ExportZip(id, path, overwriteExisting: false);
        var exported = SkinPackageReader.ReadZipFile(path);
        var saved = store.LoadSkin(id);
        Check(exported.Definition.FormatVersion == 2 && FilesEqual(saved, exported) &&
            SkinDraft.FromPackage(exported).Manifest.ToJsonString() == SkinDraft.FromPackage(saved).Manifest.ToJsonString(),
            $"{id} 导出 ZIP 回读保持 v2 清单和完整资源");
    }

    private static string? ReadString(System.Text.Json.Nodes.JsonObject? parent, string key) =>
        parent?[key] is System.Text.Json.Nodes.JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static string? ReadString(System.Text.Json.Nodes.JsonNode? node) =>
        node is System.Text.Json.Nodes.JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static double ReadNumber(System.Text.Json.Nodes.JsonNode? node, double fallback) =>
        double.TryParse(node?.ToJsonString(), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? number : fallback;

    private static T Find<T>(FrameworkElement root, string name) where T : class =>
        root.FindName(name) as T ?? throw new InvalidOperationException($"找不到控件 {name}。");

    private static void CloseTestWindow(MainWindow window)
    {
        typeof(MainWindow).GetField("_allowWindowClose", BindingFlags.Instance | BindingFlags.NonPublic)?.SetValue(window, true);
        window.Close();
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> predicate, string label)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            if (await predicate())
            {
                Check(true, label);
                return;
            }

            await Task.Delay(80);
        }

        throw new TimeoutException($"等待超时：{label}");
    }

    private static void Near(double expected, double actual, double tolerance, string label)
    {
        if (!double.IsFinite(actual) || Math.Abs(expected - actual) > tolerance)
        {
            throw new InvalidDataException($"{label}：预期 {expected:0.###}，实际 {actual:0.###}。");
        }

        Check(true, $"{label} = {actual:0.###}");
    }

    private static void Check(bool condition, string label)
    {
        if (!condition)
        {
            throw new InvalidDataException($"{label}失败。");
        }

        Console.WriteLine($"通过：{label}");
    }
}
