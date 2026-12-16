using System.Diagnostics;
using System.Net;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using SkinManager.Core;

namespace SkinManager.Extensions;

public sealed class ExtensionStore : IDisposable
{
    private const string Repository = "Nortea575/SkinManager";
    private const int MaxCatalogBytes = 1024 * 1024;
    private const int MaxAdapterBytes = 16 * 1024 * 1024;
    private static readonly HttpClient GitHub = new(new HttpClientHandler { AllowAutoRedirect = false });
    private static readonly Version HostVersion = typeof(ExtensionStore).Assembly.GetName().Version!;
    private readonly HttpClient _http;
    private readonly string _root;
    private readonly string _installed;
    private readonly string _cache;
    private readonly SemaphoreSlim _operation = new(1, 1);

    public IReadOnlyList<InstalledExtension> Installed { get; private set; } = [];
    public IReadOnlyList<ExtensionDescriptor> Catalog { get; private set; } = [];
    public string? CatalogError { get; private set; }

    public ExtensionStore() : this(Path.Combine(SkinManagerPaths.UserDataDirectory, "extensions"), GitHub) { }

    internal ExtensionStore(string root, HttpClient http)
    {
        _http = http;
        _root = Path.GetFullPath(root);
        _installed = Path.Combine(_root, "installed");
        _cache = Path.Combine(_root, "catalog.json");
        try
        {
            if (File.Exists(_cache)) Catalog = ParseCatalog(ReadFile(_cache, MaxCatalogBytes));
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        {
            CatalogError = AppLocalization.Get("拓展目录缓存不可用，请联网刷新。");
        }
        // Only explicit installation records can activate code. Neither the discovery cache nor loose DLLs count.
        if (Directory.Exists(_installed))
            Installed = Directory.GetFiles(_installed, "*.json").Order(StringComparer.Ordinal)
                .Where(path => ValidId(Path.GetFileNameWithoutExtension(path))).Select(ReadInstalled).ToArray();
    }

    public static bool IsCompatible(ExtensionDescriptor item) =>
        item.ApiVersion == 1 && Stable(item.MinAppVersion) && Version.Parse(item.MinAppVersion) <= HostVersion;

    public async Task RefreshAsync(CancellationToken token)
    {
        try
        {
            var uri = new Uri($"https://raw.githubusercontent.com/{Repository}/main/extensions.json");
            var bytes = await DownloadAsync(uri, MaxCatalogBytes, null, token).ConfigureAwait(false);
            var catalog = ParseCatalog(bytes);
            Directory.CreateDirectory(_root);
            await WriteFileAsync(_cache, bytes, token).ConfigureAwait(false);
            Catalog = catalog;
            CatalogError = null;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or HttpRequestException or
            JsonException or UnauthorizedAccessException or UriFormatException || error is OperationCanceledException && !token.IsCancellationRequested)
        {
            token.ThrowIfCancellationRequested();
            CatalogError = error switch
            {
                JsonException or InvalidDataException => InvalidCatalog().Message,
                IOException or UnauthorizedAccessException => AppLocalization.Get("无法保存拓展目录，请检查存储空间和目录权限。"),
                _ => AppLocalization.Get("无法连接 GitHub，当前显示本地可用的拓展。")
            };
        }
    }

    private sealed record Index(int Schema, ExtensionDescriptor[] Extensions);

    private static ExtensionDescriptor[] ParseCatalog(byte[] bytes)
    {
        var index = JsonSerializer.Deserialize<Index>(bytes, JsonSerializerOptions.Web);
        if (index is not { Schema: 1, Extensions: not null }) throw InvalidCatalog();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in index.Extensions)
            if (!ValidDescriptor(item) || !ids.Add(item.Id)) throw InvalidCatalog();
        return index.Extensions;
    }

    private static bool ValidId(string? id) => id is { Length: > 0 and <= 64 } and not ("codex" or "harness")
        && Regex.IsMatch(id, @"\A(?!(?:con|prn|aux|nul|com[1-9]|lpt[1-9])\z)[a-z0-9]+(?:-[a-z0-9]+)*\z");

    private static bool Stable(string value) => Version.TryParse(value, out var version)
        && version.Build >= 0 && version.Revision == -1 && version.ToString() == value;

    private static bool ValidDescriptor(ExtensionDescriptor? item) =>
        item is { ApiVersion: > 0, Sha256.Length: 64 } && ValidId(item.Id) && !string.IsNullOrWhiteSpace(item.Name)
        && !string.IsNullOrWhiteSpace(item.Description) && Stable(item.Version) && Stable(item.MinAppVersion)
        && item.Sha256.All(Uri.IsHexDigit);

    public async Task InstallAsync(ExtensionDescriptor item, IProgress<double>? progress, CancellationToken token)
    {
        await _operation.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!Catalog.Contains(item) || !ValidDescriptor(item)) throw InvalidCatalog();
            if (!IsCompatible(item)) throw Incompatible();
            var previous = Installed.FirstOrDefault(x => x.Descriptor.Id == item.Id);
            if (previous != null && Version.Parse(previous.Descriptor.Version) > Version.Parse(item.Version))
                throw new InvalidOperationException(AppLocalization.Get("已安装的拓展版本较新，已取消降级。"));

            var uri = new Uri($"https://github.com/{Repository}/releases/download/ext-{item.Id}-v{item.Version}/skinmanager-{item.Id}-{item.Version}.dll");
            progress?.Report(0);
            var bytes = await DownloadAsync(uri, MaxAdapterBytes, progress, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            progress?.Report(.8);
            Verify(item, bytes);

            // Stage the verified bytes under their digest. Swap the approved record only after installation succeeds.
            Directory.CreateDirectory(_installed);
            var path = AssemblyPath(item);
            var replaced = previous?.Descriptor.Sha256.Length > 0 ? AssemblyPath(previous.Descriptor) : null;
            await WriteFileAsync(path, bytes, token).ConfigureAwait(false);
            ISkinExtension? adapter = null;
            try
            {
                progress?.Report(.9);
                token.ThrowIfCancellationRequested();
                adapter = Load(item, bytes);
                await adapter.InstallAsync(token).ConfigureAwait(false);
                await WriteFileAsync(Path.Combine(_installed, item.Id + ".json"),
                    JsonSerializer.SerializeToUtf8Bytes(item, JsonSerializerOptions.Web), CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                if (adapter != null) Unload(adapter);
                if (path != replaced) File.Delete(path);
                throw;
            }
            Installed = [.. Installed.Where(x => x != previous), new InstalledExtension(item, adapter)];
            if (previous?.Adapter != null) Unload(previous.Adapter);
            if (replaced != null && path != replaced) File.Delete(replaced);
            progress?.Report(1);
        }
        finally { _operation.Release(); }
    }

    public async Task UninstallAsync(string id, CancellationToken token)
    {
        await _operation.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var current = Installed.Single(x => x.Descriptor.Id == id);
            if (current.Adapter != null) await current.Adapter.UninstallAsync(token).ConfigureAwait(false);
            File.Delete(Path.Combine(_installed, id + ".json"));
            Installed = Installed.Where(x => x != current).ToArray();
            if (current.Adapter != null) Unload(current.Adapter);
            if (current.Descriptor.Sha256.Length > 0) File.Delete(AssemblyPath(current.Descriptor));
        }
        finally { _operation.Release(); }
    }

    private string AssemblyPath(ExtensionDescriptor item) =>
        Path.Combine(_installed, $"{item.Id}-{item.Sha256.ToLowerInvariant()}.dll");

    private static byte[] ReadFile(string path, int limit)
    {
        using var file = File.OpenRead(path);
        if (file.Length > limit) throw InvalidPackage();
        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }

    private static async Task WriteFileAsync(string path, byte[] bytes, CancellationToken token)
    {
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllBytesAsync(temp, bytes, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    private InstalledExtension ReadInstalled(string path)
    {
        var id = Path.GetFileNameWithoutExtension(path);
        ExtensionDescriptor? item = null;
        try
        {
            var candidate = JsonSerializer.Deserialize<ExtensionDescriptor>(ReadFile(path, MaxCatalogBytes), JsonSerializerOptions.Web);
            if (candidate?.Id != id || !ValidDescriptor(candidate)) throw InvalidPackage();
            item = candidate;
            if (!IsCompatible(item)) throw Incompatible();
            var bytes = ReadFile(AssemblyPath(item), MaxAdapterBytes);
            Verify(item, bytes);
            return new(item, Load(item, bytes));
        }
        catch (Exception error)
        {
            // A broken plugin must remain removable and must not prevent other targets from loading.
            item ??= new ExtensionDescriptor(id, id, "", "0.0.0", 1, "0.0.0", "");
            return new(item, null, AppLocalization.Format("拓展加载失败。{0}", error.Message));
        }
    }

    private static void Verify(ExtensionDescriptor item, byte[] bytes)
    {
        if (!SHA256.HashData(bytes).AsSpan().SequenceEqual(Convert.FromHexString(item.Sha256))) throw InvalidPackage();
    }

    private ISkinExtension Load(ExtensionDescriptor item, byte[] bytes)
    {
        var context = new AssemblyLoadContext(item.Id, isCollectible: true);
        ISkinExtension? adapter = null;
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var assembly = context.LoadFromStream(stream);
            var targets = assembly.GetExportedTypes().Where(t => typeof(ISkinExtension).IsAssignableFrom(t)
                && !t.IsAbstract && !t.ContainsGenericParameters && t.GetConstructor(Type.EmptyTypes) != null).ToArray();
            if (targets.Length != 1) throw InvalidPackage();
            adapter = (ISkinExtension)Activator.CreateInstance(targets[0])!;
            if (adapter.Id != item.Id || adapter.Version != item.Version) throw InvalidPackage();
            var data = Directory.CreateDirectory(Path.Combine(_root, "data", item.Id));
            adapter.Initialize(data.FullName);
            return adapter;
        }
        catch
        {
            Unload(context, adapter);
            throw;
        }
    }

    private static void Unload(ISkinExtension adapter) =>
        Unload(AssemblyLoadContext.GetLoadContext(adapter.GetType().Assembly)!, adapter);

    private static void Unload(AssemblyLoadContext context, ISkinExtension? adapter)
    {
        // Cleanup runs after a committed change or while propagating the original installation error.
        try { (adapter as IDisposable)?.Dispose(); }
        catch (Exception error) { Trace.TraceWarning("Failed to dispose extension {0}. {1}", context.Name, error); }
        try { context.Unload(); }
        catch (Exception error) { Trace.TraceWarning("Failed to unload extension {0}. {1}", context.Name, error); }
    }

    public void Dispose()
    {
        var installed = Installed;
        Installed = [];
        foreach (var item in installed)
            if (item.Adapter != null) Unload(item.Adapter);
        _operation.Dispose();
    }

    private async Task<byte[]> DownloadAsync(Uri uri, int limit, IProgress<double>? progress, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(limit == MaxCatalogBytes ? 15 : 90));
        for (var redirects = 0; ; redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("SkinManager");
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.MovedPermanently or
                HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                if (redirects >= 3 || response.Headers.Location is not { } location ||
                    !Uri.TryCreate(uri, location, out var target)) throw InvalidPackage();
                uri = target;
                if (uri.Scheme != "https" || uri.Port != 443 || uri.UserInfo.Length != 0 ||
                    uri.Host is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                    throw InvalidPackage();
                continue;
            }
            response.EnsureSuccessStatusCode();
            var length = response.Content.Headers.ContentLength;
            if (length > limit) throw InvalidPackage();
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var output = new MemoryStream();
            var buffer = new byte[65536];
            int read;
            while ((read = await stream.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) > 0)
            {
                if (output.Length + read > limit || output.Length + read > length) throw InvalidPackage();
                output.Write(buffer, 0, read);
                if (length is > 0) progress?.Report(.8 * output.Length / length.Value);
            }
            if (length != null && output.Length != length) throw InvalidPackage();
            return output.ToArray();
        }
    }

    private static InvalidDataException InvalidCatalog() =>
        new(AppLocalization.Get("拓展目录格式无效，已保留本地可用的拓展。"));

    private static InvalidDataException InvalidPackage() =>
        new(AppLocalization.Get("拓展文件与发布信息不符，已停止加载。"));

    private static InvalidOperationException Incompatible() =>
        new(AppLocalization.Get("此拓展需要不同的接口或更新的 SkinManager 版本。"));
}
