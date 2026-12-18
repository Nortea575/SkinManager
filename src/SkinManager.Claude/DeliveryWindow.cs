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
    private CancellationTokenSource? _auto;
    private string? _savedPath;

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
            T("自动应用 Claude 皮肤", "Apply Claude skin automatically");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var area = SystemParameters.WorkArea;
        MinWidth = Math.Min(416, area.Width);
        MinHeight = Math.Min(350, area.Height);
        Width = Math.Min(740, area.Width);
        Height = Math.Min(delivery is null ? 680 : 840, area.Height);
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
        var eyebrow = LabelText(T("CLAUDE DESKTOP    /    自动启动    ·    加载器 1.3.0", "CLAUDE DESKTOP    /    AUTOMATIC START    ·    LOADER 1.3.0"), 12, bold: true);
        eyebrow.Foreground = ColorFor("FocusAccent", SystemColors.WindowTextBrush);
        body.Children.Add(eyebrow);
        body.Children.Add(LabelText(Title, 23, bold: true, top: 6));
        body.Children.Add(LabelText(uninstall
            ? T("卸载不会恢复外观，也不会删除 Claude 中已保存的片段或另存的皮肤数据包。请先运行 SM-Restore，再按需手动清理。",
                "Uninstalling won’t restore Claude or delete saved snippets or local skin packages. Run SM-Restore first, then remove them manually if desired.")
            : T("点击“启动 Claude 并自动应用”后，SkinManager 会把固定的 SM-Load 加载器写入 Claude、启动 Claude 并应用当前皮肤。所有操作仅在本机进行。",
                "When you start Claude and apply, SkinManager writes the fixed SM-Load loader into Claude, starts Claude, and applies the current skin. Everything stays local."), 14, top: 8));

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
        Closed += (_, _) => { _import?.Cancel(); _auto?.Cancel(); };
    }

    private void ShowDelivery(Delivery? delivery, bool web)
    {
        _details.Children.Clear();
        _savedPath = null;
        if (delivery is null)
        {
            if (!_finish.IsEnabled) _status.Text = T("复制恢复片段后即可完成。", "Copy the restore snippet to finish.");
            _details.Children.Add(LabelText(T("手动恢复原生外观", "Restore the original appearance manually"), 16, bold: true));
            _details.Children.Add(LabelText(T("如果 Claude 页面右下角仍显示 SkinManager 控件，可直接点击“恢复原生”。否则复制 SM-Restore 片段，在 Claude 开发者工具中手动运行。",
                "If the SkinManager control is still visible at the bottom-right of Claude, click Restore original. Otherwise copy SM-Restore and run it manually in Claude DevTools."), 13, muted: true, top: 5));
            _details.Children.Add(SnippetCard("SM-Restore", _restore, false, true, () => _finish.IsEnabled = true));
            _details.Children.Add(Step("1", T("在 Claude 中按 Ctrl + Alt + I 打开开发者工具，按 Ctrl + O，输入 !SM-Restore 并回车。",
                "Press Ctrl + Alt + I in Claude, then Ctrl + O, type !SM-Restore and press Enter.")));
            _details.Children.Add(Step("2", T("皮肤和加载器控件会立即移除。若当前页面已重载、没有开发者工具，可先重新运行 SM-Load。",
                "The skin and loader controls are removed immediately. If the page was reloaded, you can run SM-Load again first.")));
            _scroll.ScrollToTop();
            return;
        }

        var package = delivery.PackageFile;
        _finish.IsEnabled = false;
        _status.Foreground = ColorFor("SecondaryText", Foreground);
        _status.ToolTip = null;
        _status.Text = T("点击“启动 Claude 并自动应用”。也可以先把数据包另存到本机备份。",
            "Start Claude and apply the skin. You can also save a backup copy of the package first.");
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

        _details.Children.Add(LabelText(T("备份皮肤数据包（可选）", "Back up the skin package (optional)"), 16, bold: true, top: 18));
        _details.Children.Add(LabelText(T("只需加载可信的数据包。另存为会把数据包写入本地文件；背景资源会进入 Claude 页面，并可能保存在本机 Claude/DevTools 数据中。",
            "Load only trusted packages. Save a copy writes a local file; background assets enter the Claude page and may be stored in local Claude/DevTools data."), 13, muted: true, top: 5));
        Button? launch = null;
        if (package is not null)
        {
            var save = ActionButton(T("保存皮肤数据包", "Save skin package"));
            var file = LabelText(T("尚未保存", "Not saved yet"), 13, muted: true, top: 5);
            var panel = new StackPanel();
            panel.Children.Add(LabelText(T("数据包", "Package") + "  ·  " + FileSize(package.Length), 15, bold: true));
            panel.Children.Add(file);
            save.HorizontalAlignment = HorizontalAlignment.Left;
            save.Margin = new Thickness(0, 8, 0, 0);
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
                _savedPath = null;
                Announce(T("正在保存皮肤数据包…", "Saving skin package…"), false);
                try
                {
                    await File.WriteAllBytesAsync(picker.FileName, package);
                    _savedPath = picker.FileName;
                    file.Text = T("已保存：", "Saved: ") + picker.FileName;
                    Announce(T("皮肤数据包已保存。点击“启动 Claude 并自动应用”即可继续。",
                        "Skin package saved. Now start Claude and apply it automatically."), false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    file.Text = T("保存失败：", "Save failed: ") + ex.Message;
                    Announce(T("请重新选择保存位置。", "Choose a different save location."), true);
                }
                finally { _details.IsEnabled = true; }
            };
            panel.Children.Add(save);
            _details.Children.Add(Card(panel));
        }

        _details.Children.Add(LabelText(T("自动应用到 Claude", "Automatic start in Claude"), 16, bold: true, top: 18));
        _details.Children.Add(LabelText(T("点击后，SkinManager 会自动写入 SM-Load 加载器、启动 Claude、打开开发者工具，并自动选择此皮肤的数据包。不需要先手动保存数据包。",
            "SkinManager writes the SM-Load loader into Claude, starts Claude, opens DevTools, and chooses this skin package automatically. You do not need to save the package first."), 13, muted: true, top: 5));
        var auto = new StackPanel();
        launch = ActionButton(T("启动 Claude 并自动应用", "Start Claude and apply"));
        if (TryFindResource("PrimaryButton") is Style primary) launch.Style = primary;
        launch.HorizontalAlignment = HorizontalAlignment.Left;
        launch.Margin = new Thickness(0, 4, 0, 0);
        launch.IsEnabled = package is not null;
        var autoNote = LabelText(T("首次使用前：在 Claude 中启用开发者模式，然后完全退出 Claude。之后每次从这里启动，加载器会自动恢复上次皮肤；如果缓存为空，会在页面内请你选择数据包。",
            "Before first use, enable developer mode in Claude and quit Claude completely. On later starts from here, the loader restores the last skin automatically; if no cache exists, the page asks you to choose a package."), 13, muted: true, top: 9);
        launch.Click += async (_, _) =>
        {
            if (launch is null) return;
            await AutoApplyAsync(delivery, launch, autoNote);
        };
        auto.Children.Add(launch);
        auto.Children.Add(autoNote);
        _details.Children.Add(Card(auto));

        var fallback = new Expander { Header = T("自动启动失败时", "If automatic start fails"), Margin = new Thickness(0, 8, 0, 0) };
        fallback.Content = new TextBlock
        {
            Text = T("确认 Claude 已完全退出，并且已经在 Claude 中手动启用开发者模式。若仍无法自动启动，可在 Claude 中按 Ctrl + Alt + I，按 Ctrl + O，输入 !SM-Load 并回车，然后在页面内选择已保存的皮肤数据包。",
                "Make sure Claude is fully quit and developer mode was enabled in Claude. If automatic start still fails, press Ctrl + Alt + I in Claude, press Ctrl + O, type !SM-Load and press Enter, then choose the saved package in the page."),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), FontSize = 13, Foreground = ColorFor("SecondaryText", Foreground)
        };
        _details.Children.Add(fallback);
        _details.Children.Add(LabelText(T("恢复原生：Claude 页面右下角的 SkinManager 控件中有“恢复原生”。卸载或清除数据前，请先恢复原生外观。",
            "To restore, use Restore original in the SkinManager control at the bottom-right of Claude. Do this before uninstalling or clearing data."), 13, muted: true, top: 12));
        _scroll.ScrollToTop();
    }

    private async Task AutoApplyAsync(Delivery delivery, Button launch, TextBlock note)
    {
        using var pending = new CancellationTokenSource();
        _auto = pending;
        _details.IsEnabled = false;
        _finish.IsEnabled = false;
        var progress = new Progress<string>(message => Announce(message, false));
        string? staged = null;
        try
        {
            if (delivery.PackageFile is null) throw new InvalidOperationException(T("皮肤数据包为空。", "The skin package is empty."));
            var path = _savedPath;
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                var stagingDirectory = Path.Combine(Path.GetTempPath(), "SkinManager-Claude");
                Directory.CreateDirectory(stagingDirectory);
                path = Path.Combine(stagingDirectory, delivery.PackageName);
                await File.WriteAllBytesAsync(path, delivery.PackageFile, pending.Token);
                staged = path;
            }
            var result = await Task.Run(() => ClaudeAutoLaunch.RunAsync(delivery.Script, path, delivery.Name, progress, pending.Token), pending.Token);
            launch.IsEnabled = false;
            _finish.IsEnabled = true;
            note.Text = T("已通过 SkinManager 启动 Claude 并应用此皮肤。可以点击“完成”关闭本窗口。",
                "Claude was started from SkinManager and the skin was applied. You can close this window with Done.");
            Announce(T($"已自动启动 Claude 并应用：{result.SkinName}", $"Started Claude and applied: {result.SkinName}"), false);
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
        catch (Exception error)
        {
            launch.IsEnabled = true;
            Announce(T("自动启动失败：", "Automatic start failed: ") + error.Message, true);
        }
        finally
        {
            if (staged is not null)
            {
                try { File.Delete(staged); } catch { }
            }
            _details.IsEnabled = true;
            if (_auto == pending) _auto = null;
        }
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
