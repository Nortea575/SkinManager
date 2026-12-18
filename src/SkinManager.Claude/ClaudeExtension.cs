using System.Windows;
using SkinManager.Core;
using SkinManager.Extensions;

namespace SkinManager.Claude;

public sealed class ClaudeExtension : ISkinExtension
{
    public string Id => "claude";
    public string Version => "1.3.0";

    public ExtensionStatus Inspect() => new(true, AppLocalization.IsEnglish
        ? "Offline skin packages. Start Claude from SkinManager to load SM-Load automatically."
        : "离线生成皮肤数据包，可从 SkinManager 自动启动 Claude 并加载 SM-Load。");

    // An export isn't a pending command. A revision here would promise automatic sync in 3.4.0.
    public ExtensionState ReadState() => new(false, null, null, null, null, SkinAppearance.System, 0);
    public ExtensionPreview LoadPreview() => new(Version, Snippets.Preview);

    public async Task<string> ApplyAsync(SkinPackage package, SkinAppearance appearance, double? transparency,
        double volume, CancellationToken token)
    {
        var delivery = await Task.Run(() => Snippets.Create(package, appearance, transparency, token, volume), token);
        return await PresentAsync(delivery, false, token, (path, ct) => Task.Run(() =>
            Snippets.FromWebFile(package, appearance, transparency, path, ct), ct));
    }

    public Task<string> RestoreAsync(CancellationToken token) => PresentAsync(null, false, token);

    public Task<string> SetVolumeAsync(double volume, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(string.Empty);
    }

    public async Task UninstallAsync(CancellationToken token)
    {
        if (await PresentAsync(null, true, token) == string.Empty)
            throw new OperationCanceledException(AppLocalization.IsEnglish ? "Removal cancelled." : "已取消卸载。", token);
    }

    private static async Task<string> PresentAsync(Delivery? delivery, bool uninstall, CancellationToken token,
        Func<string, CancellationToken, Task<Delivery>>? importWeb = null)
    {
        token.ThrowIfCancellationRequested();
        var app = Application.Current ?? throw new InvalidOperationException(AppLocalization.IsEnglish
            ? "Open SkinManager Desktop to manage Claude snippets." : "请在 SkinManager 桌面端管理 Claude 片段。");
        return await app.Dispatcher.InvokeAsync(() =>
        {
            var owner = app.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive);
            var dialog = new DeliveryWindow(delivery, Snippets.Restore, AppLocalization.IsEnglish, uninstall, importWeb);
            if (owner != null) dialog.Owner = owner;
            using var registration = token.Register(() => dialog.Dispatcher.InvokeAsync(() =>
            {
                if (dialog.IsVisible) dialog.Close();
            }));
            token.ThrowIfCancellationRequested();
            var accepted = dialog.ShowDialog();
            token.ThrowIfCancellationRequested();
            return accepted == true ? Guid.NewGuid().ToString("N") : string.Empty;
        });
    }
}
