using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.Win32;

namespace SkinManager.Claude;

internal sealed class DeliveryWindow : Window
{
    private readonly bool _english;
    private readonly TextBlock _status;
    private readonly Button _finish;
    private readonly Delivery? _original;
    private readonly string _restore;
    private readonly Func<string, CancellationToken, Task<Delivery>>? _importWeb;
    private readonly StackPanel _details = new();
    private readonly ScrollViewer _scroll;
    private CancellationTokenSource? _import;

    internal DeliveryWindow(Delivery? delivery, string restore, bool english, bool uninstall = false,
        Func<string, CancellationToken, Task<Delivery>>? importWeb = null)
    {
        _english = english;
        _original = delivery;
        _restore = restore;
        _importWeb = uninstall || delivery is null ? null : importWeb;
        Language = XmlLanguage.GetLanguage(english ? "en-US" : "zh-CN");
        Title = uninstall ? T("卸载 Claude Desktop 拓展", "Uninstall the Claude Desktop extension") :
            delivery is null ? T("恢复 Claude 原生外观", "Restore Claude’s original appearance") :
            T("导出 Claude 皮肤数据包", "Export a Claude skin package");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var area = SystemParameters.WorkArea;
        MinWidth = Math.Min(416, area.Width);
        MinHeight = Math.Min(350, area.Height);
        Width = Math.Min(740, area.Width);
        Height = Math.Min(delivery is null ? 680 : 805, area.Height);
        UseLayoutRounding = true;
        FontSize = 14;
        Background = ColorFor("WindowSurface", SystemColors.WindowBrush);
        Foreground = ColorFor("PrimaryText", SystemColors.WindowTextBrush);

        _status = LabelText(uninstall ? T("取消将保留拓展。", "Cancel to keep the extension.") : "", 13, muted: true);
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.MaxHeight = 64;
        _status.TextTrimming = TextTrimming.CharacterEllipsis;
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        _finish = ActionButton(uninstall ? T("确认卸载", "Uninstall") : T("完成", "Done"));
        _finish.IsEnabled = uninstall;
        _finish.MinWidth = 84;
        _finish.Click += (_, _) => DialogResult = true;
        var cancel = ActionButton(T("取消", "Cancel"));
        cancel.IsCancel = true;
        cancel.Margin = new Thickness(0, 0, 8, 0);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(cancel);
        buttons.Children.Add(_finish);
        DockPanel.SetDock(buttons, Dock.Right);
        var actions = new DockPanel { Children = { buttons, _status } };
        _status.Margin = new Thickness(0, 0, 12, 0);
        var footer = new Border
        {
            BorderBrush = ColorFor("Line", SystemColors.ActiveBorderBrush), BorderThickness = new Thickness(0, 1, 0, 0),
            Background = ColorFor("PanelSurface", SystemColors.WindowBrush), Padding = new Thickness(20, 12, 20, 12), Child = actions
        };
        DockPanel.SetDock(footer, Dock.Bottom);

        var body = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
        var eyebrow = LabelText(T("CLAUDE DESKTOP    /    手动运行    ·    加载器 1.2.0", "CLAUDE DESKTOP    /    MANUAL RUN    ·    LOADER 1.2.0"), 12, bold: true);
        eyebrow.Foreground = ColorFor("FocusAccent", SystemColors.WindowTextBrush);
        body.Children.Add(eyebrow);
        body.Children.Add(LabelText(Title, 23, bold: true, top: 6));
        body.Children.Add(LabelText(uninstall
            ? T("卸载不会恢复外观，也不会删除 Claude 中已保存的片段或另存的皮肤数据包。请先运行 SM-Restore，再按需手动清理。",
                "Uninstalling won’t restore Claude or delete saved snippets or local skin packages. Run SM-Restore first, then remove them manually if desired.")
            : T("仅在本机生成皮肤数据包和固定加载器，不会自动同步。补充保存一次 SM-Load，之后用它切换或重载皮肤。",
                "Skin packages and the fixed loader are generated locally and never sync automatically. Save SM-Load once, then use it to switch or reapply skins."), 14, top: 8));

        body.Children.Add(_details);
        _scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = body, Focusable = true
        };
        Content = new DockPanel { Children = { footer, _scroll } };
        KeyboardNavigation.SetTabIndex(_scroll, 0);
        ShowDelivery(delivery, false);
        Loaded += (_, _) => { if (uninstall) cancel.Focus(); else _scroll.Focus(); };
        Closed += (_, _) => _import?.Cancel();
    }

    private void ShowDelivery(Delivery? delivery, bool web)
    {
        _details.Children.Clear();
        var package = delivery?.PackageFile;
        bool saved = package is null, copied = false;
        if (delivery is null)
        {
            if (!_finish.IsEnabled) _status.Text = T("复制恢复片段后即可完成。", "Copy the restore snippet to finish.");
        }
        else
        {
            _finish.IsEnabled = false;
            _status.Foreground = ColorFor("SecondaryText", Foreground);
            _status.ToolTip = null;
            _status.Text = T("请先保存皮肤数据包，再复制 SM-Load 加载器。", "Save the skin package, then copy the SM-Load loader.");
            var skin = new StackPanel();
            skin.Children.Add(LabelText(delivery.Name, 18, bold: true));
            skin.Children.Add(LabelText(T("外观：", "Appearance: ") + delivery.Appearance, 13, muted: true, top: 3));
            if (!string.IsNullOrWhiteSpace(delivery.Notes))
                skin.Children.Add(LabelText(delivery.Notes, 13, top: 7));
            if (_importWeb is not null)
            {
                var choose = ActionButton(web ? T("选择其他网页", "Choose another page") : T("改用本地网页背景", "Use a local web background"));
                choose.Click += ImportWeb;
                var actions = new WrapPanel { Margin = new Thickness(0, 6, 0, 0), Children = { choose } };
                choose.Margin = new Thickness(0, 4, 8, 0);
                if (web)
                {
                    var reset = ActionButton(T("切回原皮肤", "Use original skin"));
                    reset.Margin = new Thickness(0, 4, 0, 0);
                    reset.Click += (_, _) => ShowDelivery(_original, false);
                    actions.Children.Add(reset);
                }
                skin.Children.Add(actions);
                skin.Children.Add(LabelText(T("选择可信的自包含 HTML/CSS 动画。脚本项目需由 SkinManager WebWallGL 离线合成为 PNG 或视频再使用。",
                    "Choose a trusted, self-contained HTML/CSS animation. Scripted projects must be rendered to PNG or video by SkinManager WebWallGL first."), 13, muted: true, top: 6));
            }
            _details.Children.Add(Card(skin));
        }

        _details.Children.Add(LabelText(T("检查内容并保存", "Review and save"), 16, bold: true, top: 18));
        _details.Children.Add(LabelText(T("只加载你信任的数据包。保存会写入本地文件，复制会替换剪贴板内容。背景资源会进入 Claude 页面，可能保存在本机 Claude/DevTools 数据中。",
            "Load only trusted packages. Saving writes a local file and copying replaces your clipboard. Backgrounds enter the Claude page and may be stored in local Claude/DevTools data."), 13, muted: true, top: 5));
        if (delivery is not null && package is not null)
        {
            var save = ActionButton(T("保存皮肤数据包", "Save skin package"));
            var file = LabelText(delivery.PackageName, 13, muted: true, top: 5);
            var panel = new StackPanel();
            panel.Children.Add(LabelText(T("皮肤数据包", "Skin package") + "  ·  " + FileSize(package.Length), 15, bold: true));
            panel.Children.Add(file);
            panel.Children.Add(LabelText(T("先保存此 .smjson 文件。之后在 Claude 页面右下角的 SkinManager 控件点击“选择皮肤数据包”，选择同一文件；校验通过后皮肤才会生效。",
                "Save this .smjson file first. Then choose the same file from the SkinManager control at the bottom-right of Claude. The skin applies only after verification."), 13, top: 6));
            save.HorizontalAlignment = HorizontalAlignment.Left;
            save.Margin = new Thickness(0, 9, 0, 0);
            save.Click += async (_, _) =>
            {
                var picker = new SaveFileDialog
                {
                    Title = T("保存皮肤数据包", "Save skin package"), FileName = delivery.PackageName,
                    DefaultExt = ".smjson", Filter = "SkinManager (*.smjson)|*.smjson", OverwritePrompt = true
                };
                if (picker.ShowDialog(this) != true) return;
                if (!string.Equals(Path.GetExtension(picker.FileName), ".smjson", StringComparison.OrdinalIgnoreCase))
                {
                    Announce(T("请以 .smjson 扩展名保存皮肤数据包。", "Save the skin package with a .smjson extension."), true);
                    return;
                }
                _details.IsEnabled = _finish.IsEnabled = false;
                saved = false;
                Announce(T("正在保存皮肤数据包…", "Saving skin package…"), false);
                try
                {
                    await File.WriteAllBytesAsync(picker.FileName, package);
                    saved = true;
                    file.Text = T("已保存：", "Saved: ") + picker.FileName;
                    Announce(copied ? T("皮肤数据包已保存，SM-Load 加载器已复制。", "Skin package saved and the SM-Load loader copied.") :
                        T("皮肤数据包已保存，请复制 SM-Load 加载器。", "Skin package saved. Copy the SM-Load loader next."), false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    file.Text = T("保存失败：", "Save failed: ") + ex.Message;
                    Announce(T("请重新选择保存位置。", "Choose a different save location."), true);
                }
                finally { _details.IsEnabled = true; _finish.IsEnabled = saved && copied; }
            };
            panel.Children.Add(save);
            _details.Children.Add(Card(panel));
        }
        if (delivery is not null)
            _details.Children.Add(SnippetCard("SM-Load", delivery.Script, true, true, () =>
            {
                copied = true;
                _finish.IsEnabled = saved;
                if (!saved) Announce(T("SM-Load 加载器已复制，还需保存皮肤数据包。", "SM-Load loader copied. Save the skin package too."), false);
            }));
        _details.Children.Add(SnippetCard("SM-Restore", _restore, false, delivery is null, () =>
        {
            if (delivery is null) _finish.IsEnabled = true;
        }));

        _details.Children.Add(LabelText(T("在 Claude 中首次使用", "First use in Claude"), 16, bold: true, top: 18));
        _details.Children.Add(Step("1", T("自行启用开发者模式，按 Ctrl + Alt + I 打开开发者工具。选择 Sources → Snippets → New snippet。",
            "Enable developer mode, then press Ctrl + Alt + I to open DevTools. Choose Sources → Snippets → New snippet.")));
        _details.Children.Add(Step("2", T("保存一次加载器：命名为 SM-Load，粘贴 SM-Load 内容并按 Ctrl + S 保存。以后切换皮肤不需要重建或替换它。",
            "Save the loader once: name it SM-Load, paste the SM-Load contents and save with Ctrl + S. Future skins do not replace it.")));
        _details.Children.Add(Step("3", T("按 Ctrl + Enter 运行 SM-Load，然后点击 Claude 右下角的“选择皮肤数据包”，选择已保存的 .smjson，等待校验通过。",
            "Run SM-Load with Ctrl + Enter, then choose the saved .smjson from the SkinManager control at the bottom-right of Claude and wait for verification.")));
        _details.Children.Add(Step("4", T("之后切换皮肤：在 SkinManager 保存新的皮肤数据包，在 Claude 里按 Ctrl + O，输入 !SM-Load 并回车，再选择新数据包；也可直接点击页内“更换皮肤”。",
            "To switch later, save a new skin package in SkinManager, press Ctrl + O in DevTools, type !SM-Load and press Enter, then choose it; or use the in-page Change skin button.")));
        _details.Children.Add(Step("5", T("页面重载或客户端重启后不会自动应用：重新运行一次 SM-Load，加载器会从当前 Claude 站点的本地缓存自动恢复上次皮肤。清除站点数据后需重新选择数据包。",
            "A reload or restart does not apply automatically: run SM-Load again and it restores the last skin from this Claude site’s local cache. If site data is cleared, choose the package again.")));
        if (delivery is not null)
            _details.Children.Add(LabelText(T("要移除皮肤和页内控件，点击“恢复原生”或单独保存并运行 SM-Restore。卸载拓展不会删除 Claude 中保存的片段或本机的皮肤数据包。",
                "To remove the skin and in-page controls, click Restore original or save and run SM-Restore separately. Uninstalling won’t delete saved snippets or local skin packages."), 13, muted: true, top: 12));
        _scroll.ScrollToTop();
    }
    private async void ImportWeb(object sender, RoutedEventArgs args)
    {
        var picker = new OpenFileDialog
        {
            Title = T("选择本地网页背景", "Choose a local web background"), Filter = "HTML (*.html;*.htm)|*.html;*.htm"
        };
        if (picker.ShowDialog(this) != true) return;
        using var pending = new CancellationTokenSource();
        _import = pending;
        var previous = _finish.IsEnabled;
        _details.IsEnabled = _finish.IsEnabled = false;
        Announce(T("正在准备网页背景…", "Preparing web background…"), false);
        try
        {
            var next = await _importWeb!(picker.FileName, pending.Token);
            if (!pending.IsCancellationRequested) ShowDelivery(next, true);
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested) { return; }
        catch (Exception ex)
        {
            _finish.IsEnabled = previous;
            Announce(T("导入失败，保留原内容：", "Import failed; unchanged: ") + ex.Message, true);
        }
        finally { _import = null; _details.IsEnabled = true; }
    }

    private string T(string chinese, string english) => _english ? english : chinese;

    private Brush ColorFor(string key, Brush fallback) => TryFindResource(key) as Brush ?? fallback;

    private TextBlock LabelText(string text, double size, bool bold = false, bool muted = false, double top = 0) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, FontSize = size,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        Foreground = muted ? ColorFor("SecondaryText", Foreground) : Foreground,
        Margin = new Thickness(0, top, 0, 0)
    };

    private Border Card(UIElement content) => new()
    {
        Background = ColorFor("PanelSurface", SystemColors.WindowBrush),
        BorderBrush = ColorFor("Line", SystemColors.ActiveBorderBrush), BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(12), Padding = new Thickness(15, 12, 15, 12),
        Margin = new Thickness(0, 10, 0, 0), Child = content
    };

    private DockPanel Step(string number, string instruction)
    {
        var index = LabelText(number, 14, bold: true);
        index.Width = 26;
        index.Foreground = ColorFor("FocusAccent", Foreground);
        return new DockPanel { Margin = new Thickness(0, 8, 0, 0), Children = { index, LabelText(instruction, 14) } };
    }

    private static Button ActionButton(string caption) => new()
    {
        Content = caption, MinHeight = 34, Padding = new Thickness(13, 7, 13, 7)
    };

    private static string FileSize(int bytes) => bytes switch
    {
        >= 1048576 => $"{bytes / 1048576d:N2} MiB",
        >= 1024 => $"{bytes / 1024d:N1} KiB",
        _ => $"{bytes} B"
    };

    private Border SnippetCard(string name, string script, bool isSkin, bool requested, Action copied)
    {
        var copy = ActionButton(isSkin ? T("复制加载器片段", "Copy loader") : T("复制恢复片段", "Copy restore"));
        copy.VerticalAlignment = VerticalAlignment.Center;
        copy.Margin = new Thickness(10, 0, 0, 0);
        if (requested && TryFindResource("PrimaryButton") is Style primary) copy.Style = primary;
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(script); }
            catch (COMException error)
            {
                Announce(T($"复制失败（0x{error.HResult:X8}），请重试。", $"Copy failed (0x{error.HResult:X8}). Please retry."), true);
                return;
            }
            Announce(isSkin ? T("已复制 SM-Load 加载器，请在 Claude 中运行。", "SM-Load loader copied. Run it in Claude.") :
                T("已复制恢复片段，请在 Claude 中运行。", "Restore snippet copied. Run it in Claude."), false);
            copied();
        };
        DockPanel.SetDock(copy, Dock.Right);
        var size = FileSize(Encoding.UTF8.GetByteCount(script));
        var info = new StackPanel();
        info.Children.Add(LabelText(name, 15, bold: true));
        info.Children.Add(LabelText(T($"片段大小  {size}", $"Snippet size  ·  {size}"), 12, muted: true, top: 3));
        var heading = new DockPanel { Children = { copy, info } };
        var review = new Expander { Header = T("查看完整内容", "Review full script"), Margin = new Thickness(0, 5, 0, 0) };
        AutomationProperties.SetName(review, $"{review.Header} · {name}");
        review.Expanded += (_, _) => review.Content ??= ScriptReader(name, script);
        return Card(new StackPanel { Children = { heading, review } });
    }

    private void Announce(string text, bool error)
    {
        _status.Foreground = ColorFor(error ? "ErrorText" : "SuccessText", Foreground);
        _status.Text = text;
        _status.ToolTip = text;
        UIElementAutomationPeer.FromElement(_status)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private StackPanel ScriptReader(string name, string script)
    {
        // Limit WPF text layout to a single page even for multi-megabyte image literals.
        const int chunk = 8192;
        int pages = Math.Max(1, (script.Length + chunk - 1) / chunk);
        var text = new TextBox
        {
            IsReadOnly = true, IsUndoEnabled = false, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top,
            FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"), FontSize = 13, Height = 190
        };
        AutomationProperties.SetName(text, name);
        var panel = new StackPanel();
        var position = LabelText("", 13);
        var previous = ActionButton(T("上一页", "Previous"));
        var next = ActionButton(T("下一页", "Next"));
        int Boundary(int i)
        {
            int offset = Math.Min(i * chunk, script.Length);
            return offset > 0 && offset < script.Length && char.IsLowSurrogate(script[offset]) ? offset - 1 : offset;
        }
        void ShowPage(int page)
        {
            text.Text = script[Boundary(page)..Boundary(page + 1)];
            text.ScrollToHome();
            position.Text = $"{page + 1} / {pages}";
            previous.IsEnabled = page > 0;
            next.IsEnabled = page + 1 < pages;
        }
        if (pages > 1)
        {
            var jump = new Slider { Minimum = 1, Maximum = pages, Value = 1, TickFrequency = 1,
                IsSnapToTickEnabled = true, IsMoveToPointEnabled = true, AutoToolTipPlacement = AutoToolTipPlacement.TopLeft,
                Margin = new Thickness(0, 3, 0, 9) };
            AutomationProperties.SetName(jump, T("跳转至片段页", "Go to snippet page"));
            jump.ValueChanged += (_, _) => ShowPage((int)jump.Value - 1);
            previous.Click += (_, _) => jump.Value--;
            next.Click += (_, _) => jump.Value++;
            position.Margin = new Thickness(12, 0, 12, 0);
            position.VerticalAlignment = VerticalAlignment.Center;
            panel.Children.Add(new WrapPanel { Children = { previous, position, next }, Margin = new Thickness(0, 0, 0, 6) });
            panel.Children.Add(jump);
        }
        ShowPage(0);
        panel.Children.Add(text);
        return panel;
    }
}
