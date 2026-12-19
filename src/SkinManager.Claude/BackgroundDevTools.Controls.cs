using System.Text.RegularExpressions;
using System.Windows.Automation;

namespace SkinManager.Claude;

internal static partial class BackgroundDevTools
{
    private sealed record Item(AutomationElement Node, ControlType Type, string Name, string Id, string Tip);
    private sealed record Page(Host Host, AutomationElement Document, Item[] Items);
    private sealed record Pair(Item Pad, Item Loader, Item? Run, string Selected);
    private static readonly Condition Documents = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document);
    private static readonly Condition Controls = new OrCondition(
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem),
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));

    internal static bool ToolTitle(string text) => text is "DevTools" or "Developer Tools" or "开发者工具" or "开发人员工具";
    internal static bool CloseTitle(string name, string tip) => name is "Close" or "关闭" && tip == name;
    internal static bool EditorId(string id) => Regex.IsMatch(id, @"\Atab-tab-[0-9]+\z");
    internal static bool RunTitle(string name, string tip)
    {
        static bool Match(string value) => value.Length is > 0 and <= 100 && Regex.IsMatch(
            Regex.Replace(value, @"[\p{Z}\p{Cf}\t]+", " ").Trim(),
            @"\A(?:Run (?:code )?snippet|运行代码片段|运行代码段|运行片段)(?: *(?:[\p{Pd}:：]|[(（])? *(?:Ctrl|Control) *[+＋] *(?:Enter|Return|回车) *[)）]?)?\z",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        return (name.Length != 0 || tip.Length != 0) && (name.Length == 0 || Match(name)) &&
            (tip.Length == 0 || Match(tip));
    }

    private static Item[] Snapshot(AutomationElement scope)
    {
        // Restrict reads to the tools. Do not request edit values, source or chat text.
        var cache = new CacheRequest { TreeScope = TreeScope.Element };
        cache.Add(AutomationElement.ControlTypeProperty);
        cache.Add(AutomationElement.NameProperty);
        cache.Add(AutomationElement.AutomationIdProperty);
        cache.Add(AutomationElement.HelpTextProperty);
        using (cache.Activate())
        {
            return scope.FindAll(TreeScope.Descendants, Controls).Cast<AutomationElement>()
                .Select(node => new Item(node, node.Cached.ControlType, node.Cached.Name,
                    node.Cached.AutomationId, node.Cached.HelpText)).ToArray();
        }
    }

    private static AutomationElement Root(nint hwnd, int pid)
    {
        var root = AutomationElement.FromHandle(hwnd);
        if (root.Current.NativeWindowHandle != hwnd.ToInt32() || root.Current.ProcessId != pid)
            throw new Stop("changed");
        return root;
    }

    private static AutomationElement[] DocumentsUnder(nint hwnd, int pid) =>
        Root(hwnd, pid).FindAll(TreeScope.Subtree, Documents).Cast<AutomationElement>().ToArray();

    private static Page ReadPage(Guard guard, Action<int> report)
    {
        var candidates = guard.Candidates();
        report(candidates.Count);
        var matches = new List<(nint Main, uint Thread, AutomationElement Document, int Count)>();
        foreach (var (main, thread) in candidates)
        {
            guard.Check();
            var docs = DocumentsUnder(main, guard.Pid);
            foreach (var doc in docs)
                if (ToolTitle(doc.Current.Name)) matches.Add((main, thread, doc, docs.Length));
        }
        if (matches.Count > 1) throw new Stop("ambiguous");
        if (matches.Count == 0 || matches[0].Count < 2) throw new Pending("document");
        var match = matches[0];
        var id = match.Document.GetRuntimeId();
        if (id is not { Length: > 0 }) throw new Pending("document");

        // A hidden Claude window can expose only the DevTools renderer as an HWND.
        // The page remains in the main UIA tree. Scope the renderer lookup to the
        // whole subtree and require the exact document identity from the main tree.
        var renderers = guard.Renderers(match.Main, match.Thread);
        if (renderers.Count == 0) throw new Pending("renderer");
        var tools = renderers.Where(child => DocumentsUnder(child, guard.Pid)
            .Any(doc => ToolTitle(doc.Current.Name) && id.SequenceEqual(doc.GetRuntimeId()))).ToArray();
        if (tools.Length > 1) throw new Stop("ambiguous");
        if (tools.Length == 0) throw new Pending("renderer");
        var host = new Host(match.Main, match.Thread, tools[0], id);
        var page = new Page(host, match.Document, Snapshot(match.Document));
        CloseButton(page);
        guard.Bind(host);
        return page;
    }

    private static bool Closed(Guard guard)
    {
        var target = guard.Bound ?? throw new Stop("changed");
        bool mainConfirmed = false;
        foreach (var (main, _) in guard.Candidates())
        {
            var docs = DocumentsUnder(main, guard.Pid);
            if (docs.Any(d => ToolTitle(d.Current.Name) || target.DocumentId.SequenceEqual(d.GetRuntimeId())))
                return false;
            if (main == target.Main)
            {
                // DevTools may have been the only native renderer. Confirm that its
                // HWND is gone and that the hidden main window still owns a page.
                mainConfirmed = docs.Length != 0 && GetWindowThreadProcessId(target.Renderer, out _) == 0;
            }
        }
        guard.Check();
        return mainConfirmed;
    }

    private static void Verify(Page page, Item item)
    {
        var node = item.Node;
        if (!node.Current.IsEnabled || node.Current.IsOffscreen) throw new Pending("offscreen");
        if (node.Current.Name != item.Name || node.Current.ControlType != item.Type ||
            node.Current.AutomationId != item.Id || node.Current.HelpText != item.Tip)
            throw new Pending("stale");
        for (int depth = 0; node != null && depth < 64; depth++)
        {
            if (Automation.Compare(node, page.Document)) return;
            if (node.Current.NativeWindowHandle != 0 || node.Current.ControlType == ControlType.Window ||
                node.Current.ControlType == ControlType.Document) break;
            node = TreeWalker.RawViewWalker.GetParent(node);
        }
        throw new Stop("unverified");
    }

    private static Item CloseButton(Page page)
    {
        var buttons = page.Items.Where(i => i.Type == ControlType.Button && i.Name is "Close" or "关闭").ToArray();
        if (buttons.Length != 1 || !CloseTitle(buttons[0].Name, buttons[0].Tip)) throw new Pending("toolbar");
        var close = buttons[0];
        var walker = TreeWalker.RawViewWalker;
        var wrapper = walker.GetParent(close.Node);
        if (wrapper == null || wrapper.Current.ControlType != ControlType.Group || wrapper.Current.Name != close.Name)
            throw new Pending("toolbar");
        var bar = walker.GetParent(wrapper);
        if (bar == null || bar.Current.ControlType != ControlType.ToolBar) throw new Pending("toolbar");
        var toolbar = walker.GetParent(bar);
        if (toolbar == null || toolbar.Current.ControlType != ControlType.Group ||
            toolbar.Current.Name is not ("Main toolbar" or "主工具栏")) throw new Pending("toolbar");
        var neighbors = Snapshot(toolbar);
        bool customize = neighbors.Any(i => i.Type == ControlType.Button && i.Name is
            "Customize and control DevTools" or "自定义和控制 DevTools" or "自定义和控制开发者工具" or
            "自定义及控制 DevTools" or "自定义和控制开发人员工具");
        bool settings = toolbar.FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Group),
            new OrCondition(new PropertyCondition(AutomationElement.NameProperty, "Settings"),
                new PropertyCondition(AutomationElement.NameProperty, "设置")))) != null;
        if (!customize || !settings || neighbors.Count(i => i.Type == ControlType.Button && i.Name == close.Name) != 1)
            throw new Pending("toolbar");
        Verify(page, close);
        return close;
    }

    private static bool Selected(Item item)
    {
        if (!item.Node.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var pattern))
            throw new Pending("selection");
        return ((SelectionItemPattern)pattern).Current.IsSelected;
    }

    private static AutomationElement TabStrip(Item item)
    {
        var parent = item.Node;
        for (int i = 0; i < 7; i++)
        {
            parent = TreeWalker.RawViewWalker.GetParent(parent);
            if (parent == null || parent.Current.NativeWindowHandle != 0 || parent.Current.ControlType == ControlType.Window ||
                parent.Current.ControlType == ControlType.Document) break;
            if (parent.Current.ControlType == ControlType.Tab) return parent;
        }
        throw new Pending("pair");
    }

    internal static bool PanelTitle(string id, string name) => id switch
    {
        "tab-sources" => name is "Sources" or "源代码" or "来源",
        "tab-navigator-snippets" => name is "Snippets" or "代码片段" or "代码段" or "片段",
        _ => false
    };

    private static Item Panel(Page page, string id)
    {
        var matches = page.Items.Where(i => i.Id == id && i.Type == ControlType.TabItem).ToArray();
        if (matches.Length != 1 || !PanelTitle(id, matches[0].Name)) throw new Pending("navigation");
        Verify(page, matches[0]);
        return matches[0];
    }

    private static Pair EditorState(Page page)
    {
        if (!Selected(Panel(page, "tab-sources")) || !Selected(Panel(page, "tab-navigator-snippets")))
            throw new Pending("navigation");
        var tabs = page.Items.Where(i => i.Type == ControlType.TabItem && EditorId(i.Id)).ToArray();
        var pads = tabs.Where(i => i.Name == ClaudePreferences.PadName).ToArray();
        var loaders = tabs.Where(i => i.Name == ClaudePreferences.LoaderName).ToArray();
        if (pads.Length > 1 || loaders.Length > 1) throw new Stop("ambiguous");
        if (pads.Length != 1 || loaders.Length != 1) throw new Pending("pair");
        var pad = pads[0];
        var loader = loaders[0];
        Verify(page, pad);
        Verify(page, loader);
        if (pad.Id == loader.Id || !Automation.Compare(TabStrip(pad), TabStrip(loader))) throw new Stop("ambiguous");
        var active = tabs.Where(Selected).ToArray();
        if (active.Length != 1 || (active[0] != pad && active[0] != loader)) throw new Pending("selection");
        var runs = page.Items.Where(i => i.Type == ControlType.Button && RunTitle(i.Name, i.Tip)).ToArray();
        if (runs.Length > 1) throw new Stop("ambiguous");
        return new Pair(pad, loader, runs.SingleOrDefault(), active[0].Name);
    }
}
