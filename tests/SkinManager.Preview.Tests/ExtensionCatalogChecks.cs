using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using SkinManager.Core;
using SkinManager.Desktop;
using SkinManager.Extensions;

namespace SkinManager.Preview.Tests;

internal sealed class SampleFeed : HttpMessageHandler
{
    internal bool Updated { get; set; }
    internal int Requests { get; private set; }
    internal int Downloads { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var version = Updated ? "1.1.0" : "1.0.0";
        var bytes = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, Updated ? "SampleTarget2.dll" : "SampleTarget.dll"));
        HttpContent content;
        if (request.RequestUri!.AbsolutePath.EndsWith("/extensions.json", StringComparison.Ordinal))
        {
            Requests++;
            var target = new ExtensionDescriptor("sample-target", "Sample Target", "用于验证独立拓展的加载和更新。",
                version, 1, "3.4.0", Convert.ToHexString(SHA256.HashData(bytes)), "A sample target.");
            content = JsonContent.Create(new { schema = 1, extensions = new[] { target } });
        }
        else if (request.RequestUri.AbsolutePath.EndsWith($"/ext-sample-target-v{version}/skinmanager-sample-target-{version}.dll", StringComparison.Ordinal))
        {
            Downloads++;
            content = new ByteArrayContent(bytes);
        }
        else throw new HttpRequestException(request.RequestUri.AbsolutePath);
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
    }
}

internal static class ExtensionCatalogChecks
{
    internal static async Task RunAsync(string root)
    {
        WindowMotion.AnimationEnabledOverrideForTests = false;
        AppThemeService.Initialize(Path.Combine(root, "theme.json"));
        var feed = new SampleFeed();
        using var http = new HttpClient(feed);
        using var store = new ExtensionStore(Path.Combine(root, "store"), http);
        var home = Path.Combine(root, "dsh");
        var install = new HarnessInstallation(home, () => (null, null, false),
            _ => throw new InvalidOperationException("Unexpected CLI invocation"), http);
        var market = new ExtensionMarketWindow(install, new HarnessBridge(home), store)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -5000, Top = -5000, ShowInTaskbar = false, ShowActivated = false
        };
        market.Show();
        try
        {
            await Program.WaitUntilAsync(() => Task.FromResult(market.ExtensionList.Items.Count == 1), "自动发现");
            if (feed.Requests != 1 || feed.Downloads != 0) throw new InvalidOperationException("列出拓展时不得下载程序集");
            await Confirm("AdapterInstallButton", "安装拓展", 7);
            if (feed.Downloads != 0 || store.Installed.Count != 0) throw new InvalidOperationException("取消授权后触发安装");
            await Confirm("AdapterInstallButton", "安装拓展", 6);
            if (!Find("AdapterSelectButton").IsVisible || store.Installed.Single().Adapter?.Version != "1.0.0")
                throw new InvalidOperationException(market.AdapterStatus.Text);
            feed.Updated = true;
            market.RefreshCatalogButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await Program.WaitUntilAsync(() => Task.FromResult(market.RefreshCatalogButton.IsEnabled), "刷新可更新版本");
            if (feed.Downloads != 1 || feed.Requests != 2) throw new InvalidOperationException("刷新不应自动更新已安装拓展");
            await Confirm("AdapterInstallButton", "更新拓展", 6);
            if (feed.Downloads != 2 || store.Installed.Single().Adapter?.Version != "1.1.0")
                throw new InvalidOperationException(market.AdapterStatus.Text);
            await Confirm("AdapterUninstallButton", "卸载拓展", 6);
            if (store.Installed.Count != 0 || !Find("AdapterInstallButton").IsVisible)
                throw new InvalidOperationException(market.AdapterStatus.Text);
            Console.WriteLine("通过市场窗口自动发现、取消授权、安装、检查更新、更新与卸载");
        }
        finally { market.Close(); }

        Button Find(string name)
        {
            market.UpdateLayout();
            return Program.FindVisualChildren<Button>(market.ExtensionList)
                .Single(button => button.Name == name && button.Tag as string == "sample-target");
        }

        async Task Confirm(string name, string title, int action)
        {
            var button = Find(name);
            if (!button.IsVisible || !button.IsEnabled) throw new InvalidOperationException(title);
            var answer = Program.ClickDialogButtonWhenVisibleAsync(title, action);
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await answer;
            await Program.WaitUntilAsync(() => Task.FromResult(market.ExtensionList.IsEnabled), title);
        }
    }
}
