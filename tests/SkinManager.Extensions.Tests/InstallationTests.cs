using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SkinManager.Extensions.Tests;

internal static class InstallationTests
{
    private const string Id = "@ancimen/skinmanager-harness";
    private const string Repository = "Nortea575/SkinManager";

    internal static async Task RunAsync()
    {
        var root = Directory.CreateTempSubdirectory("Harness.Installation.");
        try
        {
            var home = Path.Combine(root.FullName, "中文 Home & 100% !");
            var profile = Path.Combine(home, "profiles", "desktop");
            var manifest = Path.Combine(profile, "package.json");
            var installed = Path.Combine(profile, "node_modules", Id, "package.json");
            var client = Path.Combine(profile, "node_modules", Id, "client.js");
            var cache = Path.Combine(home, "skinmanager-packages");
            var exe = Path.Combine(root.FullName, "DeepSeek Harness", "DeepSeek Harness.exe");
            var resources = Path.Combine(Path.GetDirectoryName(exe)!, "resources");
            var running = false;
            string? clientVersion = null;
            var remote = Package("1.10.0");
            var calls = 0;
            var cliCalls = 0;
            var releasePage = new[]
            {
                Release("1.2.0", Package("1.2.0")), Release("1.10.0", remote),
                Release("1.20.0", remote, draft: true), Release("1.18.0", remote, prerelease: true),
                Release("3.3.0", remote, tag: "v3.3.0")
            };
            using var http = new HttpClient(new Handler(request =>
            {
                calls++;
                if (request.RequestUri!.Host == "api.github.com")
                {
                    Check(request.RequestUri.AbsoluteUri == $"https://api.github.com/repos/{Repository}/releases?per_page=100&page=1", "Independent extension feed");
                    return new HttpResponseMessage { Content = JsonContent.Create(releasePage) };
                }
                if (request.RequestUri.Host == "github.com")
                {
                    Check(request.RequestUri.AbsoluteUri == $"https://github.com/{Repository}/releases/download/harness-v1.10.0/ancimen-skinmanager-harness-1.10.0.tgz", "Selected tag and package");
                    return Redirect("https://release-assets.githubusercontent.com/files/harness.tgz");
                }
                return new HttpResponseMessage { Content = new ByteArrayContent(remote) };
            }));

            void SetState(string? version, bool enabled)
            {
                File.WriteAllText(manifest, JsonSerializer.Serialize(new
                {
                    dsh = new { profile = new { bundles = enabled ? new[] { "base", Id } : ["base"] } }
                }));
                if (version is null) File.Delete(installed);
                else File.WriteAllText(installed, JsonSerializer.Serialize(new { name = Id, version }));
            }

            var targetVersion = HarnessInstallation.BundledVersion;
            var fail = false;
            using var duringCli = new CancellationTokenSource();
            var manager = new HarnessInstallation(home, () => (clientVersion is null ? null : exe, clientVersion, running), start =>
            {
                cliCalls++;
                Check(start.FileName == exe && !start.UseShellExecute && start.CreateNoWindow, "Only the desktop runtime");
                Check(start.RedirectStandardOutput && start.RedirectStandardError &&
                    start.StandardOutputEncoding == Encoding.UTF8 && start.StandardErrorEncoding == Encoding.UTF8,
                    "Both CLI diagnostic streams use UTF-8");
                Check(start.WorkingDirectory == home && start.Environment["DSH_HOME"] == home &&
                    start.Environment["ELECTRON_RUN_AS_NODE"] == "1", "Explicit desktop environment");
                Check(start.ArgumentList.Take(5).SequenceEqual(new[]
                {
                    "--expose-internals", Path.Combine(resources, @"app.asar\dsh\node_modules\@deepseek-ai\dsh-desktop-host\lib\cli.js"),
                    "plugin", "--profile", "desktop"
                }), "Built-in CLI arguments");
                if (fail) throw new IOException("Simulated CLI failure");
                if (start.ArgumentList[5] == "add")
                {
                    var archive = Path.Combine(cache, $"ancimen-skinmanager-harness-{targetVersion}.tgz");
                    Check(start.ArgumentList.Skip(5).SequenceEqual(new[] { "add", "file:" + archive, "--offline", "--ignore-scripts" }), "One file argument including spaces");
                    var script = ExtensionRelease.VerifyPackage(File.ReadAllBytes(archive), targetVersion);
                    File.WriteAllBytes(client, script!);
                    var firstInstall = !File.Exists(installed);
                    SetState(targetVersion, enabled: firstInstall);
                    if (firstInstall) duringCli.Cancel();
                }
                else
                {
                    Check(start.ArgumentList.Skip(5).SequenceEqual(new[] { "remove", Id }), "Remove only the selected extension");
                    SetState(null, false);
                }
                return Task.CompletedTask;
            }, http);

            Check(manager.Inspect() is { Compatible: false, ExecutablePath: null, Initialized: false }, "No app");
            clientVersion = "0.3.0-rc.2";
            Check(!manager.Inspect().Compatible, "Missing client runtime");
            foreach (var path in new[]
            {
                exe, Path.Combine(resources, "app.asar"), Path.Combine(resources, @"runtime\cli\bin\dsh.cmd"),
                Path.Combine(resources, @"runtime\primary-runtime\dependencies\pnpm\bin\pnpm.mjs")
            })
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "");
            }
            Check(manager.Inspect() is { Compatible: true, Running: false, Initialized: false }, "Desktop not initialized");
            await Fails<InvalidOperationException>(() => manager.InstallAsync(null, null, default));
            await Fails<InvalidDataException>(() => Task.Run(() => HarnessPublisher.Verify(exe)));
            Directory.CreateDirectory(Path.GetDirectoryName(installed)!);
            SetState(null, false);
            clientVersion = "0.3.0-rc.1";
            Check(!manager.Inspect().Compatible, "Earlier release candidate");
            clientVersion = "0.4.0";
            Check(!manager.Inspect().Compatible, "Unsupported client series");
            clientVersion = "0.3.1";
            running = true;
            Check(manager.Inspect() is { Compatible: true, Running: true, Initialized: true }, "Active client");
            await Fails<InvalidOperationException>(() => manager.InstallAsync(null, null, default));
            await Fails<InvalidOperationException>(() => manager.UninstallAsync(default));
            running = false;
            await Fails<OperationCanceledException>(() => manager.InstallAsync(null, null, new CancellationToken(true)));
            Check(calls == 0 && cliCalls == 0 && !Directory.Exists(cache), "Rejected before writes");

            var progress = new List<double>();
            await manager.InstallAsync(null, new TestProgress(progress.Add), duringCli.Token);
            Check(calls == 0 && cliCalls == 1 && progress is [0, 0.9, 1], "Embedded install completes once CLI starts");
            Check(manager.Inspect() is { InstalledVersion: HarnessInstallation.BundledVersion, Enabled: true }, "Enabled on first install");
            Check(manager.LoadPreview("1.0.0") is null, "Legacy packages have no preview");
            var preview = manager.LoadPreview(targetVersion);
            Check(preview?.Version == targetVersion && preview.Script.Contains("__SKIN_MANAGER_PREVIEW__"), "Bundled preview");
            File.WriteAllText(client, "changed");
            await Fails<InvalidDataException>(() => Task.Run(() => manager.LoadPreview(targetVersion)));
            File.WriteAllText(client, preview!.Script);
            var original = Directory.GetFiles(cache).Single();
            SetState(targetVersion, false);
            Check(manager.Inspect() is { InstalledVersion: HarnessInstallation.BundledVersion, Enabled: false }, "Installed and disabled");

            var update = await manager.CheckUpdateAsync(default);
            Check(update?.Version == "1.10.0", "Highest stable matching extension");
            targetVersion = "1.10.0";
            await Fails<InvalidOperationException>(() => manager.InstallAsync(update, new TestProgress(value => running = value == 0.8), default));
            running = false;
            using var cancel = new CancellationTokenSource();
            await Fails<OperationCanceledException>(() => manager.InstallAsync(update, new TestProgress(value => { if (value > 0) cancel.Cancel(); }), cancel.Token));
            Check(cliCalls == 1 && Directory.GetFiles(cache).Single() == original, "Cancellation and concurrent client start preserve the old package");
            fail = true;
            await Fails<IOException>(() => manager.InstallAsync(update, null, default));
            Check((await SettledFilesAsync(cache)).Single() == original && manager.Inspect().InstalledVersion == HarnessInstallation.BundledVersion, "CLI failure keeps previous install");
            fail = false;
            progress.Clear();
            await manager.InstallAsync(update, new TestProgress(progress.Add), default);
            Check(manager.Inspect() is { InstalledVersion: "1.10.0", Enabled: false }, "Update preserves disabled selection");
            Check(progress[0] == 0 && progress[^1] == 1 && progress.SequenceEqual(progress.Order()), "Monotone update progress");
            var updated = Directory.GetFiles(cache, "*.tgz").Single();
            Check(!File.Exists(original) && File.ReadAllBytes(updated).SequenceEqual(remote), "Current file dependency retained");
            Check(manager.LoadPreview(targetVersion) is { Version: "1.10.0", Script: "export {}" }, "Verified update supplies the new preview offline");
            File.AppendAllText(updated, "changed");
            await Fails<InvalidDataException>(() => Task.Run(() => manager.LoadPreview(targetVersion)));
            Check(await manager.CheckUpdateAsync(default) is null, "Already up to date");
            await Fails<InvalidOperationException>(() => manager.InstallAsync(null, null, default));
            await manager.UninstallAsync(default);
            Check(manager.Inspect() is { InstalledVersion: null, Enabled: false } && !Directory.Exists(cache), "Removal clears only installed package");
            SetState("1.0.0", true);
            await manager.UninstallAsync(default);
            Check(manager.Inspect() is { InstalledVersion: null, Enabled: false }, "Removal also works without SkinManager's archive cache");
            var manualHome = Path.Combine(root.FullName, "手动安装 与 预览");
            var manual = new HarnessInstallation(manualHome, () => (exe, clientVersion, true),
                _ => throw new Exception("Manual path preparation must not launch any CLI"), http);
            var bundledPath = await manual.PrepareManualInstallAsync(null, null, default);
            Check(Path.IsPathFullyQualified(bundledPath) && File.ReadAllBytes(bundledPath).SequenceEqual(ExtensionRelease.ReadBundled()),
                "Manual install returns a persistent, verified absolute path even when Harness is open");
            var manualUpdate = await manual.PrepareManualInstallAsync(update, null, default);
            Check(File.ReadAllBytes(manualUpdate).SequenceEqual(remote)
                && File.ReadAllBytes(manualUpdate + ".sha256").SequenceEqual(SHA256.HashData(remote))
                && !Directory.Exists(Path.Combine(manualHome, "profiles")), "Manual update saves verified preview bytes without profile edits");
            var manualClient = Path.Combine(manualHome, "profiles", "desktop", "node_modules", Id, "client.js");
            Directory.CreateDirectory(Path.GetDirectoryName(manualClient)!);
            File.WriteAllBytes(manualClient, ExtensionRelease.VerifyPackage(remote, update!.Version)!);
            Check(manual.LoadPreview(update.Version)?.Version == update.Version, "Manual update preview after external installation");
            await Fails<OperationCanceledException>(() => manual.PrepareManualInstallAsync(null, null, new CancellationToken(true)));
            await TestRecoveryAsync(home, exe, http, update!, SetState);
            await TestReleasesAsync();
            Console.WriteLine("Harness extension installation and release checks passed.");
        }
        finally
        {
            await DeleteTestRootAsync(root);
        }
    }

    private static async Task TestRecoveryAsync(string home, string exe, HttpClient http, ExtensionRelease update,
        Action<string?, bool> setState)
    {
        var profile = Path.Combine(home, "profiles", "desktop");
        var lockfile = Path.Combine(profile, "pnpm-lock.yaml");
        var cache = Path.Combine(home, "skinmanager-packages");
        var bundled = Path.Combine(cache, ExtensionRelease.FileName(HarnessInstallation.BundledVersion));
        var upgraded = Path.Combine(cache, ExtensionRelease.FileName(update.Version));
        var busy = HarnessCliException.Create(1, "", "Error: EBUSY: resource busy or locked, open");
        var missing = HarnessCliException.Create(1, "[ERR_PNPM_NO_OFFLINE_META] Failed to resolve plugin in package mirror", "");
        var running = false;
        var attempts = new List<string>();
        Action<int> execute = attempt =>
        {
            if (attempt == 1) throw busy;
            setState(HarnessInstallation.BundledVersion, true);
        };
        var manager = new HarnessInstallation(home, () => (exe, "0.3.0-rc.2", running), start =>
        {
            var args = start.ArgumentList;
            if (args[5] == "add")
            {
                Check(args.Count == 9 && args[8] == "--ignore-scripts", "Retries always block package scripts");
                attempts.Add(args[7]);
            }
            else attempts.Add(args[5]);
            execute(attempts.Count);
            return Task.CompletedTask;
        }, http);

        await manager.InstallAsync(null, null, default);
        Check(attempts is ["--offline", "--offline"] && manager.Inspect().Enabled, "Busy install retries once offline");

        attempts.Clear();
        execute = _ => throw busy;
        await Fails<HarnessCliException>(() => manager.UninstallAsync(default));
        Check(attempts is ["remove"] && File.Exists(bundled), "Uninstall does not retry");

        var prompts = 0;
        Task<bool> Accept() { prompts++; return Task.FromResult(true); }
        attempts.Clear();
        execute = attempt => throw (attempt == 1 ? busy : missing);
        var second = await Fails<HarnessCliException>(() => manager.InstallAsync(update, null, default, Accept));
        Check(attempts is ["--offline", "--offline"] && prompts == 0 && second == missing, "No third attempt on a different error");
        Check(File.Exists(bundled) && !File.Exists(upgraded), "Failed update retains only the old package");

        attempts.Clear();
        execute = _ => throw missing;
        await Fails<HarnessCliException>(() => manager.InstallAsync(update, null, default));
        var denied = await Fails<HarnessCliException>(() => manager.InstallAsync(update, null, default, () => Task.FromResult(false)));
        Check(attempts is ["--offline", "--offline"] && denied == missing, "Missing or negative consent stays offline");

        attempts.Clear();
        execute = _ => { File.WriteAllText(lockfile, "changed"); throw missing; };
        await Fails<HarnessCliException>(() => manager.InstallAsync(update, null, default, Accept));
        Check(attempts.Count == 1 && prompts == 0, "Changed lockfile prevents even asking for download");

        attempts.Clear();
        execute = _ => throw missing;
        await Fails<HarnessCliException>(() => manager.InstallAsync(update, null, default, () =>
        {
            File.AppendAllText(Path.Combine(profile, "package.json"), " ");
            return Accept();
        }));
        Check(attempts.Count == 1 && prompts == 1, "Profile change during confirmation stops retry");

        attempts.Clear();
        await Fails<HarnessCliException>(() => manager.InstallAsync(update, null, default, () =>
        {
            running = true;
            return Accept();
        }));
        running = false;
        Check(attempts.Count == 1 && prompts == 2, "Client restart during confirmation stops retry");

        attempts.Clear();
        using var cancel = new CancellationTokenSource();
        await Fails<OperationCanceledException>(() => manager.InstallAsync(update, null, cancel.Token, () =>
        {
            cancel.Cancel();
            return Accept();
        }));
        Check(attempts.Count == 1 && !File.Exists(upgraded), "Cancelled confirmation does not start another CLI");

        attempts.Clear();
        execute = _ => { File.WriteAllText(lockfile, "file:" + upgraded); throw missing; };
        var partial = await Fails<InvalidOperationException>(() => manager.InstallAsync(update, null, default, Accept));
        Check(partial.InnerException == missing && attempts.Count == 1 && File.Exists(upgraded) && File.Exists(bundled),
            "Keep both archives after pnpm has recorded a dependency");
        File.Delete(lockfile);
        execute = _ => throw missing;
        await Fails<HarnessCliException>(() => manager.InstallAsync(update, null, default));
        Check(File.Exists(upgraded), "Never delete an already cached archive on failure");

        attempts.Clear();
        File.Delete(upgraded);
        execute = _ => { setState(update.Version, false); throw busy; };
        partial = await Fails<InvalidOperationException>(() => manager.InstallAsync(update, null, default));
        Check(partial.InnerException == busy && attempts.Count == 1 && File.Exists(upgraded) && File.Exists(bundled),
            "A partially installed package cannot be retried or discarded");
        setState(HarnessInstallation.BundledVersion, true);

        attempts.Clear();
        execute = attempt =>
        {
            if (attempt == 1) throw missing;
            setState(update.Version, true);
        };
        await manager.InstallAsync(update, null, default, Accept);
        Check(attempts is ["--offline", "--prefer-offline"] && prompts == 4 && manager.Inspect().Enabled &&
            !File.Exists(bundled) && File.Exists(upgraded), "Only consent permits the single cache download retry");
    }

    internal static async Task<string[]> SettledFilesAsync(string path)
    {
        // Windows can briefly report a .tmp entry after a just-installed file has been removed.
        var files = Directory.GetFiles(path);
        for (var i = 0; i < 10 && files.Any(file => file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)); i++)
        {
            await Task.Delay(20);
            files = Directory.GetFiles(path);
        }
        return files;
    }

    internal static async Task DeleteTestRootAsync(DirectoryInfo root)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                root.Delete(recursive: true);
                return;
            }
            catch (IOException error) when (attempt < 3 && error.HResult == unchecked((int)0x80070091))
            {
                await Task.Delay(40);
            }
        }
    }

    private static async Task TestReleasesAsync()
    {
        var bundled = Version.Parse(HarnessInstallation.BundledVersion);
        var candidate = new Version(bundled.Major, bundled.Minor, bundled.Build + 1).ToString();
        var bytes = Package(candidate);
        using var unpublished = new HttpClient(new Handler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        Check(await ExtensionRelease.CheckAsync(unpublished, null, default) is null, "Unpublished release");
        using var limited = new HttpClient(new Handler(_ => new HttpResponseMessage(HttpStatusCode.TooManyRequests)));
        await Fails<HttpRequestException>(() => ExtensionRelease.CheckAsync(limited, null, default));
        foreach (var bad in new[]
        {
            Release(candidate, bytes, digest: "missing"),
            Release(candidate, bytes, url: "https://example.com/fake.tgz")
        })
        {
            using var http = new HttpClient(new Handler(_ => new HttpResponseMessage { Content = JsonContent.Create(new[] { bad }) }));
            await Fails<InvalidDataException>(() => ExtensionRelease.CheckAsync(http, null, default));
        }
        using var feed = new HttpClient(new Handler(_ => new HttpResponseMessage { Content = JsonContent.Create(new[] { Release(candidate, bytes) }) }));
        var release = (await ExtensionRelease.CheckAsync(feed, null, default))!;
        using var foreign = new HttpClient(new Handler(_ => Redirect("https://example.com/x")));
        await Fails<InvalidDataException>(() => release.DownloadAsync(foreign, null, default));
        foreach (var bad in new[] { bytes[1..], new byte[bytes.Length] })
        {
            using var http = new HttpClient(new Handler(_ => new HttpResponseMessage { Content = new ByteArrayContent(bad) }));
            await Fails<InvalidDataException>(() => release.DownloadAsync(http, null, default));
        }
        foreach (var bad in new[] { Package(bundled.ToString()), Package(candidate, "another-package"), Package(candidate, extra: "package/../file.js") })
            await Fails<InvalidDataException>(() => Task.Run(() => ExtensionRelease.VerifyPackage(bad, candidate)));
    }

    private static object Release(string version, byte[] bytes, bool draft = false, bool prerelease = false,
        string? tag = null, string? digest = null, string? url = null)
    {
        var name = $"ancimen-skinmanager-harness-{version}.tgz";
        var tagName = tag ?? $"harness-v{version}";
        return new
        {
            tag_name = tagName, draft, prerelease,
            assets = new[] { new {
                name, state = "uploaded", size = bytes.Length,
                digest = digest ?? "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes)),
                browser_download_url = url ?? $"https://github.com/{Repository}/releases/download/{tagName}/{name}"
            } }
        };
    }

    private static byte[] Package(string version, string name = Id, string? extra = null)
    {
        var entries = new Dictionary<string, string>
        {
            ["package/package.json"] = JsonSerializer.Serialize(new
            {
                name, version, dsh = new { bundle = new { patch = "./cordis.patch.yml" } },
                engines = new { dsh = HarnessInstallation.ClientRange }, skinManager = new { previewApi = 1 }
            }),
            ["package/host.js"] = "export {}",
            ["package/client.js"] = "export {}",
            ["package/cordis.patch.yml"] = "[]"
        };
        if (extra is not null) entries.Add(extra, "extra");
        using var result = new MemoryStream();
        using (var gzip = new GZipStream(result, CompressionLevel.Fastest, leaveOpen: true))
        using (var tar = new TarWriter(gzip))
            foreach (var (path, data) in entries)
                tar.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, path) { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(data)) });
        return result.ToArray();
    }

    private static HttpResponseMessage Redirect(string location) =>
        new(HttpStatusCode.Redirect) { Headers = { Location = new Uri(location) } };

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => Task.FromResult(response(request));
    }

    private sealed class TestProgress(Action<double> action) : IProgress<double>
    {
        public void Report(double value) => action(value);
    }

    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    private static async Task<TException> Fails<TException>(Func<Task> action) where TException : Exception
    {
        try { await action(); }
        catch (TException error) { return error; }
        throw new Exception($"Expected {typeof(TException).Name}");
    }
}
