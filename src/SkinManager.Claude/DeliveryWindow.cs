using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;

namespace SkinManager.Claude;

internal sealed class DeliveryWindow : Window
{
    private readonly bool _english;
    private readonly TextBlock _status;
    private readonly Button _finish;

    internal DeliveryWindow(Delivery? delivery, string restore, bool english, bool uninstall = false)
    {
        _english = english;
        Language = XmlLanguage.GetLanguage(english ? "en-US" : "zh-CN");
        Title = uninstall ? T("卸载 Claude Desktop 拓展", "Uninstall the Claude Desktop extension") :
            delivery is null ? T("恢复 Claude 原生外观", "Restore Claude’s original appearance") :
            T("生成 Claude 皮肤片段", "Generate a Claude skin snippet");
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

        _status = LabelText(uninstall ? T("取消将保留拓展。", "Cancel to keep the extension.") :
            T("复制所需片段后即可完成。", "Copy the requested snippet to finish."), 13, muted: true);
        _status.VerticalAlignment = VerticalAlignment.Center;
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
        var eyebrow = LabelText(T("CLAUDE DESKTOP    /    手动运行    ·    模板 1.0.0", "CLAUDE DESKTOP    /    MANUAL RUN    ·    TEMPLATE 1.0.0"), 12, bold: true);
        eyebrow.Foreground = ColorFor("FocusAccent", SystemColors.WindowTextBrush);
        body.Children.Add(eyebrow);
        body.Children.Add(LabelText(Title, 23, bold: true, top: 6));
        body.Children.Add(LabelText(uninstall
            ? T("卸载不会恢复外观，也不会删除 Claude 中已保存的片段。请先运行恢复片段，再按需手动移除自己的皮肤片段。",
                "Uninstalling won’t restore Claude or delete its saved snippets. Run the restore snippet first, then remove your own saved skins if desired.")
            : T("仅在本地生成，不会自动同步。复制后仍需在 Claude 中运行，效果以实际页面为准。",
                "Generated locally, not synced. Copying does not change Claude. Run the snippet in Claude and check the page."), 14, top: 8));

        var name = delivery is null ? "SM-Restore" : SnippetName(delivery.Name);
        if (delivery is not null)
        {
            var skin = new StackPanel();
            skin.Children.Add(LabelText(delivery.Name, 18, bold: true));
            skin.Children.Add(LabelText(T("外观：", "Appearance: ") + delivery.Appearance, 13, muted: true, top: 3));
            if (!string.IsNullOrWhiteSpace(delivery.Notes))
                skin.Children.Add(LabelText(delivery.Notes, 13, top: 7));
            body.Children.Add(Card(skin));
        }

        body.Children.Add(LabelText(T("复制前请先检查内容", "Review before copying"), 16, bold: true, top: 18));
        body.Children.Add(LabelText(T("只运行你信任的片段。复制会替换剪贴板内容。片段中的图片会进入 Claude 页面，并可能保存在本机 DevTools 中。",
            "Run only snippets you trust. Copying replaces your clipboard. Embedded images enter the Claude page and may be stored in local DevTools."), 13, muted: true, top: 5));
        if (delivery is not null)
            body.Children.Add(SnippetCard(name, delivery.Script, isSkin: true, requested: true));
        body.Children.Add(SnippetCard("SM-Restore", restore, isSkin: false, requested: delivery is null));

        body.Children.Add(LabelText(T("在 Claude 中运行", "Run in Claude"), 16, bold: true, top: 18));
        body.Children.Add(Step("1", T("自行启用开发者模式，按 Ctrl + Alt + I 打开开发者工具。选择 Sources → Snippets → New snippet。",
            "Enable developer mode, then press Ctrl + Alt + I to open DevTools. Choose Sources → Snippets → New snippet.")));
        body.Children.Add(Step("2", T($"命名为 {name}，粘贴对应内容并按 Ctrl + S 保存。按 Ctrl + Enter 运行。",
            $"Name it {name}, paste its contents and save with Ctrl + S. Run with Ctrl + Enter.")));
        body.Children.Add(Step("3", T($"重载后如需再次运行，在开发者工具中按 Ctrl + O，输入 !{name}，选中并回车。片段丢失时请重新生成。",
            $"To reapply after a reload, press Ctrl + O in DevTools, type !{name}, select it and press Enter. Regenerate if missing.")));
        if (delivery is not null)
            body.Children.Add(LabelText(T("更改皮肤或透明度后，重新生成并替换同名片段。要恢复外观，请将 SM-Restore 单独保存并运行。",
                "After edits, regenerate and replace the saved snippet. To restore Claude, save SM-Restore separately and run it."), 13, muted: true, top: 12));

        var scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = body, Focusable = true
        };
        var layout = new DockPanel { Children = { footer, scroll } };
        KeyboardNavigation.SetTabIndex(scroll, 0);
        Content = layout;
        Loaded += (_, _) => { if (uninstall) cancel.Focus(); else scroll.Focus(); };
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

    private static string SnippetName(string raw)
    {
        var safe = Regex.Replace(raw, @"[^\p{L}\p{Nd}_-]+", "-").Trim('-', '_');
        if (safe.Length == 0 || safe.Equals("Restore", StringComparison.OrdinalIgnoreCase)) safe = "Skin";
        if (safe.Length > 40 || safe != raw)
            safe = string.Concat(safe.AsSpan(0, Math.Min(safe.Length, 32)), "-", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)), 0, 4));
        return "SM-" + safe;
    }

    private Border SnippetCard(string name, string script, bool isSkin, bool requested)
    {
        var copy = ActionButton(isSkin ? T("复制皮肤片段", "Copy skin") : T("复制恢复片段", "Copy restore"));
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
            if (requested) _finish.IsEnabled = true;
            Announce(isSkin ? T("已复制皮肤片段，请在 Claude 中运行。", "Skin copied. Run it in Claude.") :
                T("已复制恢复片段，请在 Claude 中运行。", "Restore snippet copied. Run it in Claude."), false);
        };
        DockPanel.SetDock(copy, Dock.Right);
        var bytes = Encoding.UTF8.GetByteCount(script);
        var size = bytes switch
        {
            >= 1048576 => $"{bytes / 1048576d:N2} MiB",
            >= 1024 => $"{bytes / 1024d:N1} KiB",
            _ => $"{bytes} B"
        };
        var info = new StackPanel();
        info.Children.Add(LabelText(name, 15, bold: true));
        info.Children.Add(LabelText(T($"片段大小（含资源）  {size}", $"Snippet incl. assets  ·  {size}"), 12, muted: true, top: 3));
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
