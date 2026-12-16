using SkinManager.Core;

namespace SkinManager.Extensions;

public sealed class HarnessExtension(HarnessInstallation installation, HarnessBridge bridge) : ISkinExtension
{
    public string Id => "harness";
    public string Version => installation.Inspect().InstalledVersion ?? HarnessInstallation.BundledVersion;

    public ExtensionStatus Inspect()
    {
        var client = installation.Inspect();
        return client is { Compatible: true, Enabled: true, InstalledVersion: not null }
            ? new ExtensionStatus(true)
            : new ExtensionStatus(false, AppLocalization.Get("请先在拓展市场安装并启用 DeepSeek Harness 拓展。"));
    }

    public Task InstallAsync(CancellationToken token) => installation.InstallAsync(null, null, token);

    public async Task UninstallAsync(CancellationToken token)
    {
        await installation.UninstallAsync(token).ConfigureAwait(false);
        await bridge.ClearAsync(token).ConfigureAwait(false);
    }

    public ExtensionPreview? LoadPreview() =>
        installation.Inspect().InstalledVersion is { } version ? installation.LoadPreview(version) : null;

    public ExtensionState ReadState() => bridge.Inspect();
    public Task<string> ApplyAsync(SkinPackage package, SkinAppearance appearance, double? transparency, double volume, CancellationToken token) =>
        bridge.ApplyAsync(package, appearance, transparency, volume, token);
    public Task<string> RestoreAsync(CancellationToken token) => bridge.RestoreAsync(token);
    public Task<string> SetVolumeAsync(double volume, CancellationToken token) => bridge.SetVolumeAsync(volume, token);
}
