using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using SkinManager.Core;

namespace SkinManager.Extensions;

public sealed record HarnessStatus(
    string? ExecutablePath, string? ClientVersion, string? InstalledVersion,
    bool Running, bool Initialized, bool Compatible, bool Enabled);

public sealed class HarnessInstallation
{
    public const string BundledVersion = "1.2.0";
    internal const string PackageName = "@ancimen/skinmanager-harness";
    internal const string ClientRange = ">=0.3.0-rc.2 <0.4.0";
    private const string ClientName = "DeepSeek Harness";
    private static readonly HttpClient GitHub = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(20)
    };

    private readonly string _home;
    private readonly Func<(string? ExecutablePath, string? ClientVersion, bool Running)> _detect;
    private readonly Func<ProcessStartInfo, Task> _runCli;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _operation = new(1, 1);

    public HarnessInstallation() : this(HarnessBridge.HomeDirectory, DetectClient, RunCliAsync, GitHub) { }

    internal HarnessInstallation(string homeDirectory,
        Func<(string? ExecutablePath, string? ClientVersion, bool Running)> detect,
        Func<ProcessStartInfo, Task> runCli, HttpClient http)
    {
        _home = Path.GetFullPath(homeDirectory);
        _detect = detect;
        _runCli = runCli;
        _http = http;
    }

    public HarnessStatus Inspect()
    {
        var (path, version, running) = _detect();
        var resources = path is null ? null : Path.Combine(Path.GetDirectoryName(path)!, "resources");
        var compatible = resources is not null && IsSupportedVersion(version) &&
                         File.Exists(Path.Combine(resources, "app.asar")) &&
                         File.Exists(Path.Combine(resources, "runtime", "cli", "bin", "dsh.cmd")) &&
                         File.Exists(Path.Combine(resources, "runtime", "primary-runtime", "dependencies", "pnpm", "bin", "pnpm.mjs"));
        var profile = Path.Combine(_home, "profiles", "desktop");
        var profilePath = Path.Combine(profile, "package.json");
        if (!File.Exists(profilePath))
            return new(path, version, null, running, false, compatible, false);

        using var manifest = JsonDocument.Parse(File.ReadAllBytes(profilePath));
        if (!manifest.RootElement.TryGetProperty("dsh", out var dsh) ||
            !dsh.TryGetProperty("profile", out var settings) ||
            !settings.TryGetProperty("bundles", out var bundles) || bundles.ValueKind != JsonValueKind.Array)
            return new(path, version, null, running, false, compatible, false);

        var enabled = bundles.EnumerateArray().Any(item => item.ValueEquals(PackageName));
        var packagePath = Path.Combine(profile, "node_modules", PackageName, "package.json");
        string? installedVersion = null;
        if (File.Exists(packagePath))
        {
            using var package = JsonDocument.Parse(File.ReadAllBytes(packagePath));
            if (package.RootElement.GetProperty("name").GetString() != PackageName ||
                !Version.TryParse(package.RootElement.GetProperty("version").GetString(), out var installed))
                throw new InvalidDataException(AppLocalization.Get("已安装的 Harness 拓展清单无效。"));
            installedVersion = installed.ToString();
        }
        return new(path, version, installedVersion, running, true, compatible, enabled);
    }

    public ExtensionPreview? LoadPreview(string installedVersion)
    {
        if (Version.Parse(installedVersion) < new Version(1, 1, 0)) return null;

        // Use the published bytes, never execute a script directly from node_modules.
        byte[] package;
        if (installedVersion == BundledVersion)
        {
            package = ExtensionRelease.ReadBundled();
        }
        else
        {
            var archive = Path.Combine(_home, "skinmanager-packages", ExtensionRelease.FileName(installedVersion));
            using var file = File.OpenRead(archive);
            if (file.Length > ExtensionRelease.MaxPackageBytes) throw PreviewMismatch();
            package = new byte[file.Length];
            file.ReadExactly(package);
            using var stamp = File.OpenRead(archive + ".sha256");
            Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
            stamp.ReadExactly(hash);
            if (!SHA256.HashData(package).AsSpan().SequenceEqual(hash)) throw PreviewMismatch();
        }

        var client = ExtensionRelease.VerifyPackage(package, installedVersion);
        if (client is null) return null;
        var path = Path.Combine(_home, "profiles", "desktop", "node_modules", PackageName, "client.js");
        using var script = File.OpenRead(path);
        if (script.Length != client.Length || !SHA256.HashData(script).AsSpan().SequenceEqual(SHA256.HashData(client)))
            throw PreviewMismatch();
        return new ExtensionPreview(installedVersion, Encoding.UTF8.GetString(client));
    }

    private static InvalidDataException PreviewMismatch() =>
        new(AppLocalization.Get("Harness 预览加载失败，请在拓展市场更新或重装拓展。"));

    public Task<ExtensionRelease?> CheckUpdateAsync(CancellationToken token) =>
        ExtensionRelease.CheckAsync(_http, Inspect().InstalledVersion, token);

    public Task InstallAsync(ExtensionRelease? release, IProgress<double>? progress, CancellationToken token,
        Func<Task<bool>>? confirmCacheDownload = null) =>
        ChangeAsync(false, release, progress, token, confirmCacheDownload);

    public Task UninstallAsync(CancellationToken token) => ChangeAsync(true, null, null, token, null);

    // The desktop plugin manager accepts the absolute archive path while Harness is running.
    public async Task<string> PrepareManualInstallAsync(ExtensionRelease? release, IProgress<double>? progress, CancellationToken token)
    {
        await _operation.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var (archive, data, _) = await PreparePackageAsync(release, progress, token).ConfigureAwait(false);
            if (release is not null && release.Version != BundledVersion)
                await File.WriteAllBytesAsync(archive + ".sha256", SHA256.HashData(data), token).ConfigureAwait(false);
            progress?.Report(1);
            return archive;
        }
        finally
        {
            _operation.Release();
        }
    }

    private async Task<(string Archive, byte[] Data, bool Cached)> PreparePackageAsync(
        ExtensionRelease? release, IProgress<double>? progress, CancellationToken token, Action? beforeCommit = null)
    {
        var version = release?.Version ?? BundledVersion;
        progress?.Report(0);
        var data = release is null ? ExtensionRelease.ReadBundled()
            : await release.DownloadAsync(_http, progress, token).ConfigureAwait(false);
        ExtensionRelease.VerifyPackage(data, version);
        token.ThrowIfCancellationRequested();

        // pnpm keeps a file: dependency in the profile, including after a manual installation.
        var directory = Path.Combine(_home, "skinmanager-packages");
        Directory.CreateDirectory(directory);
        var archive = Path.Combine(directory, ExtensionRelease.FileName(version));
        var cached = File.Exists(archive);
        var temp = $"{archive}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllBytesAsync(temp, data, token).ConfigureAwait(false);
            beforeCommit?.Invoke();
            token.ThrowIfCancellationRequested();
            File.Move(temp, archive, overwrite: cached);
        }
        finally
        {
            File.Delete(temp);
        }
        return (archive, data, cached);
    }

    private async Task ChangeAsync(bool remove, ExtensionRelease? release, IProgress<double>? progress, CancellationToken token,
        Func<Task<bool>>? confirmCacheDownload)
    {
        await _operation.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var before = RequireReady();
            var version = release?.Version ?? BundledVersion;
            var directory = Path.Combine(_home, "skinmanager-packages");
            var cli = new ProcessStartInfo(before.ExecutablePath!)
            {
                WorkingDirectory = _home,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            cli.Environment["ELECTRON_RUN_AS_NODE"] = "1";
            cli.Environment["DSH_HOME"] = _home;
            cli.Environment.Remove("ELECTRON_NO_ASAR");
            cli.Environment.Remove("NODE_OPTIONS");
            cli.Environment.Remove("NODE_PATH");
            cli.ArgumentList.Add("--expose-internals");
            cli.ArgumentList.Add(Path.Combine(Path.GetDirectoryName(before.ExecutablePath!)!, "resources",
                "app.asar", "dsh", "node_modules", "@deepseek-ai", "dsh-desktop-host", "lib", "cli.js"));
            cli.ArgumentList.Add("plugin");
            cli.ArgumentList.Add("--profile");
            cli.ArgumentList.Add("desktop");

            if (remove)
            {
                if (before.InstalledVersion is null) return;
                cli.ArgumentList.Add("remove");
                cli.ArgumentList.Add(PackageName);
                token.ThrowIfCancellationRequested();
                await _runCli(cli).ConfigureAwait(false);
                var after = Inspect();
                if (after.InstalledVersion is not null || after.Enabled)
                    throw new InvalidOperationException(AppLocalization.Get("Harness 仍列出了该拓展，卸载未完成。"));
            }
            else
            {
                if (before.InstalledVersion is not null && Version.Parse(version) < Version.Parse(before.InstalledVersion))
                    throw new InvalidOperationException(AppLocalization.Get("当前 Harness 拓展版本较新，已取消降级。"));
                var fileName = ExtensionRelease.FileName(version);
                var initial = ProfileFiles(fileName);
                var (archive, data, cached) = await PreparePackageAsync(release, progress, token, () =>
                {
                    if (RequireReady() != before || ProfileFiles(fileName) != initial)
                        throw new InvalidOperationException(AppLocalization.Get("Harness 的版本或拓展状态已变化，请刷新后重试。"));
                }).ConfigureAwait(false);
                cli.ArgumentList.Add("add");
                cli.ArgumentList.Add($"file:{archive}");
                cli.ArgumentList.Add("--offline");
                cli.ArgumentList.Add("--ignore-scripts");
                try
                {
                    using var locked = File.OpenRead(archive);
                    if (locked.Length != data.Length || !SHA256.HashData(locked).AsSpan().SequenceEqual(SHA256.HashData(data)))
                        throw new InvalidDataException(AppLocalization.Get("安装文件在验证后发生了变化，请重新安装拓展。"));
                    token.ThrowIfCancellationRequested();
                    // Once the desktop CLI owns the profile write, wait for it to finish even if the window closes.
                    progress?.Report(0.9);
                    try
                    {
                        await _runCli(cli).ConfigureAwait(false);
                    }
                    catch (HarnessCliException error) when (error.IsBusy || error.IsOfflineCacheMiss)
                    {
                        token.ThrowIfCancellationRequested();
                        if (error.IsBusy)
                        {
                            await Task.Delay(600, token).ConfigureAwait(false);
                        }
                        else
                        {
                            if (confirmCacheDownload is null || ProfileFiles(fileName, error) != initial || Inspect() != before ||
                                !await confirmCacheDownload().ConfigureAwait(false))
                                throw;
                            cli.ArgumentList[cli.ArgumentList.IndexOf("--offline")] = "--prefer-offline";
                        }
                        token.ThrowIfCancellationRequested();
                        if (ProfileFiles(fileName, error) != initial || Inspect() != before) throw;
                        await _runCli(cli).ConfigureAwait(false);
                    }
                }
                catch (Exception error)
                {
                    // pnpm can finish writing the dependency before the CLI fails to reconcile the enabled bundles.
                    var current = ProfileFiles(fileName, error);
                    if (current.Installed != initial.Installed || current.Client != initial.Client ||
                        (current.Referenced && !initial.Referenced))
                        throw new InvalidOperationException(AppLocalization.Format(
                            "{0}\nSkinManager 拓展可能尚未安装完成，请在 Harness 插件管理器中检查版本和启用状态。", error.Message), error);
                    if (!cached && !current.Referenced && before.InstalledVersion != version)
                        File.Delete(archive);
                    throw;
                }
                var after = Inspect();
                if (after.InstalledVersion != version || after.Enabled != (before.InstalledVersion is null || before.Enabled))
                    throw new InvalidOperationException(AppLocalization.Get("Harness 的拓展版本或启用状态与预期不符，请检查插件管理器。"));
                if (release is not null && version != BundledVersion)
                    File.WriteAllBytes(archive + ".sha256", SHA256.HashData(data));
            }

            if (before.InstalledVersion is { } previous && (remove || previous != version) && Directory.Exists(directory))
            {
                var previousArchive = Path.Combine(directory, ExtensionRelease.FileName(previous));
                File.Delete(previousArchive);
                File.Delete(previousArchive + ".sha256");
                if (remove) HarnessBridge.DeleteIfEmpty(directory);
            }
            progress?.Report(1);
        }
        finally
        {
            _operation.Release();
        }
    }

    private (string? Manifest, string? Lockfile, string? Workspace, string? Installed, string? Client, bool Referenced)
        ProfileFiles(string fileName, Exception? failure = null)
    {
        var profile = Path.Combine(_home, "profiles", "desktop");
        var installed = Path.Combine(profile, "node_modules", PackageName);
        var referenced = false;
        string? Digest(string path, bool dependency = false)
        {
            if (!File.Exists(path)) return null;
            var data = File.ReadAllBytes(path);
            if (dependency) referenced |= data.AsSpan().IndexOf(Encoding.UTF8.GetBytes(fileName)) >= 0;
            return Convert.ToHexString(SHA256.HashData(data));
        }
        try
        {
            return (Digest(Path.Combine(profile, "package.json"), true),
                Digest(Path.Combine(profile, "pnpm-lock.yaml"), true),
                Digest(Path.Combine(profile, "pnpm-workspace.yaml")),
                Digest(Path.Combine(installed, "package.json")), Digest(Path.Combine(installed, "client.js")), referenced);
        }
        catch (Exception error) when (failure is not null && error is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(failure.Message, new AggregateException(failure, error));
        }
    }

    private HarnessStatus RequireReady()
    {
        var status = Inspect();
        if (!status.Compatible)
            throw new InvalidOperationException(AppLocalization.Get("未检测到兼容的 DeepSeek Harness 桌面版及内置命令行。"));
        if (!status.Initialized)
            throw new InvalidOperationException(AppLocalization.Get("请先启动一次 DeepSeek Harness 来初始化桌面配置。"));
        if (status.Running)
            throw new InvalidOperationException(AppLocalization.Get("请完全退出 DeepSeek Harness 后再操作拓展。"));
        return status;
    }

    private static bool IsSupportedVersion(string? version)
    {
        if (version is null) return false;
        if (version.StartsWith("0.3.0-rc.", StringComparison.Ordinal))
            return int.TryParse(version.AsSpan("0.3.0-rc.".Length), out var rc) && rc >= 2;
        return Version.TryParse(version, out var stable) && stable is { Major: 0, Minor: 3, Build: >= 0 };
    }

    internal static (string? ExecutablePath, string? ClientVersion, bool Running) DetectClient()
    {
        var running = false;
        string? processPath = null;
        foreach (var process in Process.GetProcessesByName(ClientName))
        {
            using (process)
            {
                try
                {
                    if (process.HasExited) continue;
                    running = true;
                    processPath ??= process.MainModule?.FileName;
                }
                catch (InvalidOperationException) when (process.HasExited) { }
            }
        }

        const string uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\1bf39983-50d0-5fe0-9ef4-cece76f67c5e";
        using var registered = Registry.CurrentUser.OpenSubKey(uninstall) ?? Registry.LocalMachine.OpenSubKey(uninstall);
        var registeredDirectory = registered?.GetValue("InstallLocation") as string;
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string?[] candidates =
        [
            processPath,
            registeredDirectory is null ? null : Path.Combine(registeredDirectory, ClientName + ".exe"),
            Path.Combine(local, "Programs", ClientName, ClientName + ".exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), ClientName, ClientName + ".exe")
        ];
        foreach (var candidate in candidates)
        {
            if (!Path.IsPathFullyQualified(candidate ?? "") || !File.Exists(candidate)) continue;
            var info = FileVersionInfo.GetVersionInfo(candidate);
            if (info.ProductName == ClientName && info.CompanyName == HarnessPublisher.Name)
                return (candidate, info.FileVersion, running);
        }
        return (null, null, running);
    }

    internal static async Task RunCliAsync(ProcessStartInfo start)
    {
        using var executable = File.OpenRead(start.FileName);
        await Task.Run(() => HarnessPublisher.Verify(start.FileName)).ConfigureAwait(false);
        using var process = Process.Start(start)!;
        process.StandardInput.Close();
        var stdout = ReadOutputAsync(process.StandardOutput);
        var stderr = ReadOutputAsync(process.StandardError);
        await Task.WhenAll(stdout, stderr, process.WaitForExitAsync()).ConfigureAwait(false);
        if (process.ExitCode != 0)
            throw HarnessCliException.Create(process.ExitCode, stdout.Result, stderr.Result);
    }

    private static async Task<string> ReadOutputAsync(StreamReader reader)
    {
        // Drain both pipes even for verbose runs. Keep only the beginning and end in memory for classification.
        const int limit = 32 * 1024;
        var output = new StringBuilder();
        var buffer = new char[4096];
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) != 0)
        {
            output.Append(buffer, 0, read);
            if (output.Length > limit)
            {
                output.Remove(limit / 4, output.Length - limit + 1);
                output.Insert(limit / 4, '\n');
            }
        }
        return output.ToString();
    }
}
