using SkinManager.Core;

namespace SkinManager.Extensions;

public sealed record ExtensionStatus(bool Enabled, string? Detail = null);

public sealed record ExtensionPreview(string Version, string Script);

public sealed record ExtensionState(bool Connected, string? AppliedRevision, string? Revision,
    string? SkinId, double? Transparency, SkinAppearance Appearance, double Volume);

public interface ISkinExtension
{
    string Id { get; }
    string Version { get; }
    void Initialize(string dataDirectory) { }
    Task InstallAsync(CancellationToken token) => Task.CompletedTask;
    Task UninstallAsync(CancellationToken token) => Task.CompletedTask;
    ExtensionStatus Inspect();
    ExtensionPreview? LoadPreview();
    ExtensionState ReadState();
    Task<string> ApplyAsync(SkinPackage package, SkinAppearance appearance, double? transparency, double volume, CancellationToken token);
    Task<string> RestoreAsync(CancellationToken token);
    Task<string> SetVolumeAsync(double volume, CancellationToken token);
}

public sealed record ExtensionDescriptor(string Id, string Name, string Description, string Version,
    int ApiVersion, string MinAppVersion, string Sha256, string? DescriptionEn = null);

public sealed record InstalledExtension(ExtensionDescriptor Descriptor, ISkinExtension? Adapter, string? Error = null);
