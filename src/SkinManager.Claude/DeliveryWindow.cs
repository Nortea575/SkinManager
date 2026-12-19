using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.Win32;
using SkinManager.Core;

namespace SkinManager.Claude;

internal sealed class DeliveryWindow : Window
{
    private readonly bool _english = AppLocalization.IsEnglish;
    private readonly Delivery? _original;
    private readonly Func<string, CancellationToken, Task<Delivery>>? _importWeb;
    private readonly TextBlock _status;
    private readonly TextBlock _selection;
    private readonly TextBlock _notes;
    private readonly StackPanel _options = new();
    private readonly Button _primary;
    private readonly BackgroundSession? _background;
    private CancellationTokenSource? _pending;
    internal Delivery? Selected { get; private set; }
    internal bool Requested { get; private set; }
    internal bool RequestBackground { get; private set; }

    internal DeliveryWindow(Delivery? original, Delivery? selected = null, bool automatic = false,
        bool advanced = false, string? error = null, Func<string, CancellationToken, Task<Delivery>>? importWeb = null,
        bool uninstall = false, bool progress = false, BackgroundSession? background = null)
    {
        _original = original;
        _background = background;
        _importWeb = importWeb;
        Selected = selected ?? original;
        Language = XmlLanguage.GetLanguage(_english ? "en-US" : "zh-CN");
        Title = uninstall ? T("卸载 Claude Desktop 拓展", "Uninstall the Claude Desktop extension") :
            original is null ? T("恢复 Claude 原生外观", "Restore Claude’s original appearance") :
            T("自动应用 Claude 皮肤", "Apply Claude skin automatically");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var area = SystemParameters.WorkArea;
        Width = Math.Min(progress ? 450 : 600, area.Width);
        MinWidth = Math.Min(400, area.Width);
        MaxHeight = Math.Max(180, area.Height - 50);
        SizeToContent = SizeToContent.Height;
        if (progress) ShowActivated = false;
        ShowInTaskbar = false;
        UseLayoutRounding = true;
        FontSize = 14;
        Background = ColorFor("WindowSurface", SystemColors.WindowBrush);
        Foreground = ColorFor("PrimaryText", SystemColors.WindowTextBrush);

        var body = new StackPanel { Margin = new Thickness(24, 20, 24, 18) };
        var caption = Label("CLAUDE DESKTOP    /    1.5.1", 12, bold: true);
        caption.Foreground = ColorFor("FocusAccent", SystemColors.WindowTextBrush);
        body.Children.Add(caption);
        _selection = Label("", 21, bold: true, top: 6);
        _notes = Label("", 13, muted: true, top: 5);
        body.Children.Add(_selection);
        body.Children.Add(_notes);
        DescribeSelection();
        _status = Label("", 14, top: 12);
        AutomationProperties.SetAutomationId(_status, "ClaudeStatus");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        _status.Visibility = Visibility.Collapsed;
        body.Children.Add(_status);

        var cancel = ActionButton(T("取消", "Cancel"), "ClaudeCancel");
        cancel.IsCancel = !progress;
        _primary = ActionButton(
            uninstall ? T("确认卸载", "Uninstall") :
            error is not null ? T("重试", "Retry") :
            original is null ? T("恢复原生", "Restore original") :
            automatic ? T("应用皮肤", "Apply skin") : T("启用并应用", "Enable and apply"),
            uninstall ? "ClaudeUninstall" : original is null ? "ClaudeRestore" : "ClaudeApply");
        if (!uninstall && TryFindResource("PrimaryButton") is Style style) _primary.Style = style;
        _primary.Margin = new Thickness(8, 0, 0, 0);
        _primary.Click += (_, _) => { Requested = true; DialogResult = true; };

        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel } };
        if (progress)
        {
            cancel.Click += (_, _) => Close();
            PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
            body.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 4, Margin = new Thickness(0, 14, 0, 0) });
        }
        else
        {
            buttons.Children.Add(_primary);
            if (error is not null) Announce(error, error: true);
            if (uninstall)
            {
                body.Children.Add(Label(T("请先恢复原生外观。卸载会关闭后台预加载并取消一键应用授权。Claude 里的片段、最近使用的皮肤和另存的数据包会保留。",
                    "Restore the original appearance first. Uninstalling turns off background loading and one-click approval. Claude’s snippets, recent skins and exported packages are kept."), top: 10));
            }
            else if (original is null)
            {
                body.Children.Add(Label(T("在 Claude 聊天页面恢复原生外观，并取消下次自动恢复皮肤。最近使用的皮肤仍会保留。",
                    "Restore the original chat interface and stop loading the last skin automatically. Recent skins stay available."), top: 10));
            }
            else if (!automatic)
            {
                body.Children.Add(Card(
                    Label(T("首次设置", "First-time setup"), 15, bold: true),
                    Label(T("在 Claude 的「帮助 → 故障排除」中启用开发者模式。首次安装或更新加载器前，请从托盘完全退出 Claude。",
                        "In Claude, enable developer mode under Help → Troubleshooting. Quit Claude from the system tray before installing or updating the loader."), top: 6),
                    Label(T("SkinManager 会在 Claude 本机偏好中安装或更新 SM-Load 片段，按需启动 Claude 和开发者工具。背景资源会进入 Claude 页面，最近 5 个皮肤包会缓存在本机。",
                        "SkinManager installs or updates the SM-Load snippet in Claude’s local preferences and opens Claude and DevTools as needed. The page receives the media and caches up to five skin packages locally."), top: 8),
                    Label(T("普通应用可能切换到 Claude 并发送快捷键。要在启动时静默恢复上次的皮肤，请在高级选项中配置后台预加载。",
                        "Applying a skin may activate Claude and send shortcuts. To restore your last skin on startup, set up background loading in Advanced options."), top: 8)));
                body.Children.Add(Label(T("启用后，点击「应用皮肤」即可换肤。按住 Shift 点击该按钮可随时打开高级选项。",
                    "Once enabled, click Apply to switch skins. Hold Shift while clicking Apply to reopen advanced options."), 13, muted: true, top: 12));
            }

            if (original is null) AddRestoreOptions();
            else AddSkinOptions();
            var expand = new Expander
            {
                Header = original is null ? T("手动恢复", "Manual restore") : T("高级选项", "Advanced options"),
                IsExpanded = advanced, Content = _options, Margin = new Thickness(0, 12, 0, 0)
            };
            AutomationProperties.SetAutomationId(expand, "ClaudeAdvanced");
            body.Children.Add(expand);
            Loaded += (_, _) => { if (uninstall) cancel.Focus(); else _primary.Focus(); };
        }

        var footer = new Border
        {
            BorderBrush = ColorFor("Line", SystemColors.ActiveBorderBrush), BorderThickness = new Thickness(0, 1, 0, 0),
            Background = ColorFor("PanelSurface", SystemColors.WindowBrush), Padding = new Thickness(20, 12, 20, 12),
            Child = buttons
        };
        DockPanel.SetDock(footer, Dock.Bottom);
        var scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = body, Focusable = true
        };
        Content = new DockPanel { Children = { footer, scroll } };
        Closed += (_, _) => _pending?.Cancel();
    }

    internal bool Ask(Window? owner, CancellationToken token)
    {
        if (owner is { IsVisible: true }) Owner = owner;
        using var registration = token.Register(() => Dispatcher.InvokeAsync(() => { if (IsVisible) Close(); }));
        token.ThrowIfCancellationRequested();
        var accepted = ShowDialog() == true;
        token.ThrowIfCancellationRequested();
        return accepted;
    }

    private void DescribeSelection()
    {
        _selection.Text = Selected?.Name ?? Title;
        _notes.Visibility = Selected is null ? Visibility.Collapsed : Visibility.Visible;
        if (Selected is { } item)
            _notes.Text = $"{item.Appearance}    ·    {FileSize(item.PackageFile.Length)}    ·    {item.Notes}";
    }

    private void AddSkinOptions()
    {
        var web = Selected != _original;
        _options.Children.Clear();
        if (_background is { } background) _options.Children.Add(BackgroundOptions(background));
        var save = ActionButton(T("另存皮肤数据包", "Save a copy"), "ClaudeSave");
        save.Click += SavePackage;
        var tools = new WrapPanel { Margin = new Thickness(0, 8, 0, 0), Children = { save } };
        if (_importWeb is not null)
        {
            var choose = ActionButton(web ? T("选择其他网页", "Choose another page") :
                T("导入本地网页", "Import local HTML"), "ClaudeWeb");
            choose.Click += ImportWeb;
            tools.Children.Add(choose);
            if (web)
            {
                var reset = ActionButton(T("切回原皮肤", "Use original skin"), "ClaudeReset");
                reset.Click += (_, _) => SelectDelivery(_original!);
                tools.Children.Add(reset);
            }
        }
        foreach (Button button in tools.Children) button.Margin = new Thickness(0, 0, 8, 5);
        _options.Children.Add(tools);
        _options.Children.Add(Label(T("仅导入可信的自包含 HTML/CSS 文件，最大 512 KiB。网页背景不运行脚本，也不加载外部资源。",
            "Choose trusted, self-contained HTML/CSS up to 512 KiB. Web backgrounds cannot run scripts or load external resources."), 13, muted: true, top: 4));
        _options.Children.Add(SnippetCard("SM-Load", Selected!.Script, true));
        _options.Children.Add(Label(T("手动应用时，先另存数据包。在 Claude 聊天页按 Ctrl + Alt + I，在 Sources → Snippets 中保存或更新 SM-Load，按 Ctrl + Enter 运行。皮肤生效后面板会自动隐藏。再次运行 SM-Load 即可展开面板并选择其他数据包。",
            "To apply a package manually, save a copy. In a Claude chat press Ctrl + Alt + I. Save or update SM-Load under Sources → Snippets and press Ctrl + Enter. The panel hides after a skin loads. Run SM-Load again to open it and select another package."), 13, muted: true, top: 8));
    }

    private Border BackgroundOptions(BackgroundSession session)
    {
        var heading = Label(T("后台预加载", "Background loading"), 15, bold: true);
        var note = Label("", 13, top: 6);
        var toggle = ActionButton("", "ClaudePreloadToggle");
        var launch = ActionButton(T("立即后台启动", "Start in background"), "ClaudePreloadStart");
        launch.Margin = new Thickness(8, 0, 0, 0);
        void Refresh()
        {
            var enabled = session.Enabled;
            toggle.Content = enabled ? T("关闭预加载", "Turn off") : T("安装片段并启用", "Install snippets and enable");
            launch.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            note.Text = (enabled
                ? T("已启用。SkinManager 启动时会在后台打开已退出的 Claude，恢复上次使用的皮肤。若 Claude 已运行则跳过。",
                    "Enabled. When SkinManager starts, it starts Claude in the background to restore the last skin. It skips Claude if it is already running.")
                : T("请先从托盘退出 Claude。启用后将安装 SM-Load 和一个空白辅助片段，选中 Sources 和 Snippets。以后启动 SkinManager 时会尝试在后台启动 Claude。",
                    "Quit Claude from the tray first. Enabling installs SM-Load and a blank companion snippet, selects Sources and Snippets, and starts Claude in the background with SkinManager."))
                + "\n" + T("首次设置请打开 Claude 聊天页，按 Ctrl + Alt + I。在 Sources → Snippets 依次打开 SM-Test-Pad 和 SM-Load，保留两个标签，按 Ctrl + Enter 并选好皮肤。关闭开发者工具，再从托盘退出 Claude。",
                    "Once, open a Claude chat, press Ctrl + Alt + I and open SM-Test-Pad then SM-Load under Sources → Snippets. Leave both tabs open. Press Ctrl + Enter and choose a skin. Close DevTools, then quit Claude from the tray.")
                + (string.IsNullOrEmpty(session.Status) ? "" : "\n" + session.Status);
        }
        Refresh();
        toggle.Click += async (_, _) =>
        {
            using var pending = new CancellationTokenSource();
            _pending = pending;
            _options.IsEnabled = _primary.IsEnabled = false;
            try
            {
                if (session.Enabled) session.Disable();
                else await session.EnableAsync(pending.Token);
                if (pending.IsCancellationRequested) return;
                Refresh();
                Announce(session.Enabled
                    ? T("片段已安装。请完成一次标签设置，再使用后台启动。", "Snippets installed. Set up the two tabs before starting in the background.")
                    : T("已关闭预加载。Claude 里的片段和皮肤缓存已保留。", "Background loading is off. Snippets and cached skins are kept."));
            }
            catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
            catch (Exception e) { Announce(e.Message, error: true); }
            finally { _pending = null; _options.IsEnabled = _primary.IsEnabled = true; }
        };
        launch.Click += (_, _) =>
        {
            if (!session.Enabled || session.Busy) return;
            RequestBackground = true;
            DialogResult = true;
        };
        return Card(heading, note, new WrapPanel { Margin = new Thickness(0, 10, 0, 0), Children = { toggle, launch } });
    }

    private void AddRestoreOptions()
    {
        _options.Children.Add(Label(T("皮肤生效后面板会自动隐藏。要手动恢复，请在 Claude 聊天页按 Ctrl + Alt + I，在 Sources → Snippets 中再次运行 SM-Load 并点击「恢复原生」。也可以保存下方的 SM-Restore，按 Ctrl + Enter 运行。",
            "The panel hides after a skin loads. To restore manually, press Ctrl + Alt + I in a Claude chat. Run SM-Load again under Sources → Snippets and click Restore original. You can also save SM-Restore below and press Ctrl + Enter to run it."), 13, muted: true, top: 6));
        _options.Children.Add(SnippetCard("SM-Restore", Snippets.Restore, false));
    }

    private void SelectDelivery(Delivery delivery)
    {
        Selected = delivery;
        _status.Visibility = Visibility.Collapsed;
        DescribeSelection();
        AddSkinOptions();
    }

    private async void SavePackage(object sender, RoutedEventArgs args)
    {
        if (Selected is not { } delivery) return;
        var picker = new SaveFileDialog
        {
            Title = T("保存皮肤数据包", "Save skin package"), FileName = delivery.PackageName,
            DefaultExt = ".smjson", Filter = "SkinManager (*.smjson)|*.smjson", OverwritePrompt = true
        };
        if (picker.ShowDialog(this) != true) return;
        if (!string.Equals(Path.GetExtension(picker.FileName), ".smjson", StringComparison.OrdinalIgnoreCase))
        {
            Announce(T("请以 .smjson 扩展名保存皮肤数据包。", "Use the .smjson extension."), true);
            return;
        }
        _options.IsEnabled = _primary.IsEnabled = false;
        try
        {
            await File.WriteAllBytesAsync(picker.FileName, delivery.PackageFile);
            Announce(T("已保存到 ", "Saved to ") + picker.FileName);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Announce(T("保存失败。", "Save failed. ") + e.Message, true);
        }
        finally { _options.IsEnabled = _primary.IsEnabled = true; }
    }

    private async void ImportWeb(object sender, RoutedEventArgs args)
    {
        var picker = new OpenFileDialog
        {
            Title = T("选择本地网页背景", "Choose a local web background"), Filter = "HTML (*.html;*.htm)|*.html;*.htm"
        };
        if (picker.ShowDialog(this) != true) return;
        using var pending = new CancellationTokenSource();
        _pending = pending;
        _options.IsEnabled = _primary.IsEnabled = false;
        try
        {
            var next = await _importWeb!(picker.FileName, pending.Token);
            if (!pending.IsCancellationRequested) SelectDelivery(next);
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
        catch (Exception e) { Announce(T("网页导入失败。", "Cannot import this page. ") + e.Message, true); }
        finally { _pending = null; _options.IsEnabled = _primary.IsEnabled = true; }
    }

    private Border SnippetCard(string name, string script, bool loader)
    {
        var copy = ActionButton(loader ? T("复制加载器", "Copy loader") : T("复制恢复片段", "Copy restore"),
            loader ? "ClaudeCopyLoader" : "ClaudeCopyRestore");
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(script); Announce(T("已复制 ", "Copied ") + name); }
            catch (COMException e) { Announce(T("无法复制。", "Could not copy. ") + e.Message, true); }
        };
        DockPanel.SetDock(copy, Dock.Right);
        var review = new Expander { Header = T("查看完整片段", "Review full snippet"), Margin = new Thickness(0, 7, 0, 0) };
        AutomationProperties.SetName(review, $"{review.Header} · {name}");
        review.Expanded += (_, _) =>
        {
            if (review.Content is not null) return;
            var viewer = new TextBox
            {
                Text = script, IsReadOnly = true, IsUndoEnabled = false, TextWrapping = TextWrapping.NoWrap,
                AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new FontFamily("Consolas"),
                FontSize = 13, Height = 180
            };
            AutomationProperties.SetName(viewer, name);
            review.Content = viewer;
        };
        return Card(new DockPanel { Children = { copy, Label(name, 15, bold: true, top: 6) } }, review);
    }

    internal void ShowProgress(string message) => Announce(message, progress: true);

    private void Announce(string message, bool error = false, bool progress = false)
    {
        _status.Text = message;
        _status.Visibility = Visibility.Visible;
        _status.Foreground = progress ? Foreground : ColorFor(error ? "ErrorText" : "SuccessText", Foreground);
        UIElementAutomationPeer.FromElement(_status)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        _status.BringIntoView();
    }

    private string T(string chinese, string english) => _english ? english : chinese;
    private Brush ColorFor(string key, Brush fallback) => TryFindResource(key) as Brush ?? fallback;

    private TextBlock Label(string text, double size = 14, bool bold = false, bool muted = false, double top = 0) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, FontSize = size,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        Foreground = muted ? ColorFor("SecondaryText", Foreground) : Foreground,
        Margin = new Thickness(0, top, 0, 0)
    };

    private Border Card(params UIElement[] elements)
    {
        var panel = new StackPanel();
        foreach (var element in elements) panel.Children.Add(element);
        return new Border
        {
            Background = ColorFor("PanelSurface", SystemColors.WindowBrush),
            BorderBrush = ColorFor("Line", SystemColors.ActiveBorderBrush), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Padding = new Thickness(15, 12, 15, 12),
            Margin = new Thickness(0, 12, 0, 0), Child = panel
        };
    }

    private static Button ActionButton(string caption, string id)
    {
        var button = new Button { Content = caption, MinHeight = 34, Padding = new Thickness(13, 7, 13, 7) };
        AutomationProperties.SetAutomationId(button, id);
        return button;
    }

    private static string FileSize(int bytes) => bytes switch
    {
        >= 1048576 => $"{bytes / 1048576d:N2} MiB",
        >= 1024 => $"{bytes / 1024d:N1} KiB",
        _ => $"{bytes} B"
    };
}
