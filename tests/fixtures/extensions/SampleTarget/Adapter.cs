using System.Text.Json;
using SkinManager.Core;
using SkinManager.Extensions;

namespace SampleTarget;

public sealed class Adapter : ISkinExtension, IDisposable
{
    public string Id => "sample-target";
    public string Version => GetType().Assembly.GetName().Version!.ToString(3);
    private string _directory = null!;
    private string Marker => Path.Combine(_directory, "installed.txt");
    private string StateFile => Path.Combine(_directory, "state.json");

    public void Initialize(string dataDirectory) => _directory = dataDirectory;
    public void Dispose()
    {
        if (_directory is not null) File.WriteAllText(Path.Combine(_directory, "disposed.txt"), Version);
    }
    public Task InstallAsync(CancellationToken token) => File.WriteAllTextAsync(Marker, Version, token);
    public Task UninstallAsync(CancellationToken token)
    {
        File.Delete(Marker);
        File.Delete(StateFile);
        return Task.CompletedTask;
    }

    public ExtensionStatus Inspect() => new(File.Exists(Marker));
    public ExtensionPreview LoadPreview() => new(Version, """
        window.__SKIN_MANAGER_PREVIEW__.render = ({ scene, appearance, sidebarVisible, style }) => {
          const view = document.createElement('div');
          view.id = 'sample-view';
          view.textContent = [scene, appearance, sidebarVisible].join(' / ');
          view.style.color = style?.tokens?.accent || '#598acd';
          document.body.replaceChildren(view);
        };
        """);

    public ExtensionState ReadState() => File.Exists(StateFile)
        ? JsonSerializer.Deserialize<ExtensionState>(File.ReadAllText(StateFile))!
        : new(true, null, null, null, null, SkinAppearance.System, 0);

    public Task<string> ApplyAsync(SkinPackage package, SkinAppearance appearance, double? transparency, double volume, CancellationToken token) =>
        Save(new(true, null, null, package.Id, transparency, appearance, volume), token);

    public Task<string> RestoreAsync(CancellationToken token) =>
        Save(new(true, null, null, null, null, SkinAppearance.System, 0), token);

    public Task<string> SetVolumeAsync(double volume, CancellationToken token) =>
        Save(ReadState() with { Volume = volume }, token);

    private async Task<string> Save(ExtensionState state, CancellationToken token)
    {
        var revision = Guid.NewGuid().ToString("N");
        var applied = state with { Revision = revision, AppliedRevision = revision };
        await File.WriteAllTextAsync(StateFile, JsonSerializer.Serialize(applied), token);
        return revision;
    }
}
