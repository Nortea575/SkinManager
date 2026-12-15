using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using SkinManager.Core;

namespace SkinManager.Extensions;

public sealed class ExtensionRelease
{
    private const string Repository = "Nortea575/SkinManager";
    private const string TagPrefix = "harness-v";
    internal const int MaxPackageBytes = 8 * 1024 * 1024;
    private readonly int _size;
    private readonly byte[] _sha256;

    private ExtensionRelease(string version, int size, byte[] sha256)
    {
        Version = version;
        _size = size;
        _sha256 = sha256;
    }

    public string Version { get; }
    internal static string FileName(string version) => $"ancimen-skinmanager-harness-{version}.tgz";
    private string DownloadUrl => $"https://github.com/{Repository}/releases/download/{TagPrefix}{Version}/{FileName(Version)}";

    internal static async Task<ExtensionRelease?> CheckAsync(HttpClient http, string? installedVersion, CancellationToken token)
    {
        var installed = installedVersion is null ? null : System.Version.Parse(installedVersion);
        var bundled = System.Version.Parse(HarnessInstallation.BundledVersion);
        System.Version? highest = null;
        Asset? selected = null;
        for (var page = 1; ; page++)
        {
            var url = $"https://api.github.com/repos/{Repository}/releases?per_page=100&page={page}";
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("SkinManager");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
            using var response = await http.SendAsync(request, token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound) break;
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                throw new HttpRequestException(AppLocalization.Get("GitHub 暂时限制了拓展检查，请稍后重试。"), null, response.StatusCode);
            response.EnsureSuccessStatusCode();
            var releases = await response.Content.ReadFromJsonAsync<Release[]>(token).ConfigureAwait(false)
                ?? throw InvalidPackage();
            foreach (var release in releases)
            {
                if (release.draft != false || release.prerelease != false ||
                    release.tag_name?.StartsWith(TagPrefix, StringComparison.Ordinal) != true)
                    continue;

                var value = release.tag_name[TagPrefix.Length..];
                if (!System.Version.TryParse(value, out var version) || version.ToString() != value ||
                    version.Build < 0 || version.Revision >= 0 || version < bundled || version <= installed || version <= highest)
                    continue;

                var matches = release.assets?.Where(a => a.name == FileName(value)).ToArray();
                if (matches is not { Length: 1 } || matches[0].state != "uploaded") continue;
                highest = version;
                selected = matches[0];
            }
            if (!response.Headers.TryGetValues("Link", out var links) || !links.Any(s => s.Contains("rel=\"next\"", StringComparison.Ordinal))) break;
        }
        if (selected is null) return null;
        if (selected.size is <= 0 or > MaxPackageBytes ||
            selected.digest is not { Length: 71 } digest || !digest.StartsWith("sha256:", StringComparison.Ordinal) ||
            !digest[7..].All(Uri.IsHexDigit))
            throw InvalidPackage();
        var candidate = new ExtensionRelease(highest!.ToString(), (int)selected.size, Convert.FromHexString(digest[7..]));
        if (selected.browser_download_url != candidate.DownloadUrl) throw InvalidPackage();
        return candidate;
    }

    internal async Task<byte[]> DownloadAsync(HttpClient http, IProgress<double>? progress, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        var uri = new Uri(DownloadUrl);
        for (var redirects = 0; ; redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("SkinManager");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.MovedPermanently or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                if (redirects >= 3 || response.Headers.Location is not { } location) throw InvalidPackage();
                uri = new Uri(uri, location);
                if (uri.Scheme != "https" || uri.Port != 443 || uri.UserInfo.Length != 0 ||
                    uri.Host != "github.com" && !uri.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase))
                    throw InvalidPackage();
                continue;
            }
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is long length && length != _size) throw InvalidPackage();
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            var data = new byte[_size];
            var offset = 0;
            while (offset < data.Length)
            {
                var count = await stream.ReadAsync(data.AsMemory(offset, Math.Min(65536, data.Length - offset)), timeout.Token).ConfigureAwait(false);
                if (count == 0) throw InvalidPackage();
                offset += count;
                progress?.Report(0.8 * ((double)offset / data.Length));
            }
            if (await stream.ReadAsync(new byte[1], timeout.Token).ConfigureAwait(false) != 0 ||
                !CryptographicOperations.FixedTimeEquals(SHA256.HashData(data), _sha256))
                throw InvalidPackage();
            return data;
        }
    }

    internal static byte[] ReadBundled()
    {
        using var stream = typeof(ExtensionRelease).Assembly.GetManifestResourceStream("SkinManager.Extensions.Harness.tgz")
            ?? throw new InvalidOperationException(AppLocalization.Get("找不到内置的 Harness 拓展，请重新安装 SkinManager。"));
        var data = new byte[stream.Length];
        stream.ReadExactly(data);
        return data;
    }

    internal static byte[]? VerifyPackage(byte[] package, string version)
    {
        var required = new HashSet<string>(StringComparer.Ordinal)
        {
            "package/package.json", "package/cordis.patch.yml", "package/host.js", "package/client.js"
        };
        byte[]? client = null;
        var supportsPreview = false;
        using var gzip = new GZipStream(new MemoryStream(package), CompressionMode.Decompress);
        using var tar = new TarReader(gzip);
        long remaining = 4 * MaxPackageBytes;
        while (tar.GetNextEntry() is { } entry)
        {
            if (entry.EntryType != TarEntryType.RegularFile || !required.Remove(entry.Name) ||
                entry.Length <= 0 || entry.Length > remaining)
                throw InvalidPackage();
            remaining -= entry.Length;
            if (entry.Name == "package/client.js")
            {
                client = new byte[entry.Length];
                entry.DataStream!.ReadExactly(client);
            }
            if (entry.Name != "package/package.json") continue;

            using var manifest = JsonDocument.Parse(entry.DataStream!);
            var root = manifest.RootElement;
            if (root.GetProperty("name").GetString() != HarnessInstallation.PackageName ||
                root.GetProperty("version").GetString() != version ||
                root.GetProperty("dsh").GetProperty("bundle").GetProperty("patch").GetString() != "./cordis.patch.yml" ||
                root.GetProperty("engines").GetProperty("dsh").GetString() != HarnessInstallation.ClientRange ||
                root.TryGetProperty("scripts", out _) || root.TryGetProperty("dependencies", out _) ||
                root.TryGetProperty("optionalDependencies", out _) || root.TryGetProperty("peerDependencies", out _))
                throw InvalidPackage();
            supportsPreview = root.TryGetProperty("skinManager", out var settings) && settings.ValueKind == JsonValueKind.Object &&
                settings.TryGetProperty("previewApi", out var api) && api.ValueKind == JsonValueKind.Number &&
                api.TryGetInt32(out var previewApi) && previewApi == 1;
        }
        if (required.Count != 0) throw InvalidPackage();
        return supportsPreview ? client : null;
    }

    private static InvalidDataException InvalidPackage() =>
        new(AppLocalization.Get("Harness 拓展包与发布信息不符或与当前版本不兼容，已停止安装。"));

    private sealed record Release(string? tag_name, bool? draft, bool? prerelease, Asset[]? assets);
    private sealed record Asset(string name, string state, long size, string? digest, string browser_download_url);
}
