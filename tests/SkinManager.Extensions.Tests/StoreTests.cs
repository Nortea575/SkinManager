using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.Loader;
using System.Security.Cryptography;
using SkinManager.Core;

namespace SkinManager.Extensions.Tests;

internal static class StoreTests
{
    internal static async Task RunAsync()
    {
        var root = Directory.CreateTempSubdirectory("SkinManager.Store.");
        try
        {
            var package = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "SampleTarget.dll"));
            var update = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "SampleTarget2.dll"));
            var item = new ExtensionDescriptor("sample-target", "Test", "示例", "1.0.0", 1, "3.4.0",
                Convert.ToHexStringLower(SHA256.HashData(package)), "Example");
            var newer = item with { Version = "1.1.0", Sha256 = Convert.ToHexString(SHA256.HashData(update)) };
            var future = item with { Id = "future-target", ApiVersion = 2 };
            var feed = new Feed { Items = [item, future], Bytes = package };
            using var http = new HttpClient(feed);
            var store = new ExtensionStore(root.FullName, http);
            var marker = Path.Combine(root.FullName, "data", item.Id, "installed.txt");
            var disposed = Path.Combine(root.FullName, "data", item.Id, "disposed.txt");
            var cache = Path.Combine(root.FullName, "catalog.json");
            var installed = Path.Combine(root.FullName, "installed");

            Check(store.Catalog.Count == 0 && store.Installed.Count == 0, "Cold start");
            await store.RefreshAsync(default);
            Check(store.CatalogError == null && store.Catalog.SequenceEqual([item, future])
                && feed.Downloads == 0 && !File.Exists(marker), "Discovery does not install or download code");
            Check(ExtensionStore.IsCompatible(item) && !ExtensionStore.IsCompatible(future) &&
                !ExtensionStore.IsCompatible(item with { MinAppVersion = "99.0.0" }), "Host and API versions");
            await Reject<InvalidOperationException>(() => store.InstallAsync(future, null, default));
            await Reject<InvalidDataException>(() => store.InstallAsync(newer, null, default));
            Check(feed.Downloads == 0, "Only listed and compatible records may install");

            var cached = File.ReadAllBytes(cache);
            feed.BadCatalogRedirect = true;
            await store.RefreshAsync(default);
            Check(store.CatalogError != null && store.Catalog.SequenceEqual([item, future]) &&
                File.ReadAllBytes(cache).SequenceEqual(cached), "Malformed redirects preserve the catalog");
            feed.BadCatalogRedirect = false;
            foreach (var invalid in new[]
            {
                item, item with { Id = "../outside" }, item with { Id = "codex" }, item with { Id = "harness" },
                item with { Id = "nul" }, item with { Version = "1.0.0-beta.1" }, item with { Sha256 = "missing" }
            })
            {
                feed.Items = [item, invalid];
                await store.RefreshAsync(default);
                Check(store.CatalogError != null && store.Catalog.SequenceEqual([item, future]) &&
                    File.ReadAllBytes(cache).SequenceEqual(cached), "Invalid catalog preserves the last good copy");
            }
            feed.Offline = true;
            store.Dispose();
            Directory.CreateDirectory(installed);
            var loose = Path.Combine(installed, $"{item.Id}-{item.Sha256}.dll");
            File.WriteAllBytes(loose, package);
            store = new ExtensionStore(root.FullName, http);
            await store.RefreshAsync(default);
            Check(store.CatalogError != null && store.Catalog.SequenceEqual([item, future]), "Offline cache across restarts");
            Check(store.Installed.Count == 0 && !Directory.Exists(Path.Combine(root.FullName, "data")),
                "A valid DLL matching the discovery cache cannot run without an installation record");
            File.Delete(loose);
            feed.Offline = false;
            feed.Items = [item];
            await store.RefreshAsync(default);
            Check(store.CatalogError == null && store.Catalog.SequenceEqual([item]), "Refreshed catalog replaces the cache");
            feed.Redirect = "https://github.com.untrusted.example/fake";
            await Reject<InvalidDataException>(() => store.InstallAsync(item, null, default));
            feed.Redirect = null;
            feed.Bytes = update;
            await Reject<InvalidDataException>(() => store.InstallAsync(item, null, default));
            Check(store.Installed.Count == 0 && !File.Exists(marker), "Untrusted download never initializes a plugin");

            feed.Bytes = package;
            feed.Redirect = "https://release-assets.githubusercontent.com/example";
            var progress = new List<double>();
            await store.InstallAsync(item, new TestProgress(progress.Add), default);
            var target = store.Installed.Single().Adapter!;
            Check(target.Id == item.Id && target.Inspect().Enabled && File.ReadAllText(marker) == item.Version &&
                AssemblyLoadContext.GetLoadContext(target.GetType().Assembly)!.IsCollectible, "Isolated dynamic assembly and install hook");
            Check(progress.First() == 0 && progress.Contains(.8) && progress.Contains(.9) && progress.Last() == 1 &&
                progress.SequenceEqual(progress.Order()), "Progress through verification and installation");
            var skin = SkinPackageReader.ReadZipFile(Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "fixtures"), "*.zip").First());
            var revision = await target.ApplyAsync(skin, SkinAppearance.Dark, 33, .7, default);
            Check(target.LoadPreview()!.Version == item.Version && target.ReadState().AppliedRevision == revision,
                "Independent target preview, apply and receipt");

            var unloads = 0;
            AssemblyLoadContext.GetLoadContext(target.GetType().Assembly)!.Unloading += _ => unloads++;
            store.Dispose();
            Check(unloads == 1 && File.Exists(marker) && File.ReadAllText(disposed) == item.Version,
                "Closing disposes the adapter and unloads the assembly without uninstalling it");
            var broken = Path.Combine(installed, "broken.json");
            File.WriteAllText(broken, "{");
            store = new ExtensionStore(root.FullName, http);
            Check(store.Installed.Count == 2 && store.Installed.First() is
                { Adapter: null, Error: not null, Descriptor.Id: "broken" },
                "A broken registration does not block the next extension");
            await store.UninstallAsync("broken", default);
            Check(!File.Exists(broken), "A broken registration is independently removable");
            target = store.Installed.Single().Adapter!;
            AssemblyLoadContext.GetLoadContext(target.GetType().Assembly)!.Unloading += _ => unloads++;
            Check(target.ReadState().SkinId == skin.Id, "Restart keeps extension data");
            feed.Items = [newer];
            feed.Redirect = null;
            await store.RefreshAsync(default);
            await Reject<InvalidDataException>(() => store.InstallAsync(newer, null, default));
            var wrongVersion = newer with { Sha256 = item.Sha256 };
            feed.Items = [wrongVersion];
            await store.RefreshAsync(default);
            await Reject<InvalidDataException>(() => store.InstallAsync(wrongVersion, null, default));
            feed.Items = [newer];
            feed.Bytes = update;
            await store.RefreshAsync(default);
            foreach (var threshold in new[] { .8, .9 })
            {
                using var cancellation = new CancellationTokenSource();
                await Reject<OperationCanceledException>(() => store.InstallAsync(newer,
                    new TestProgress(value => { if (value == threshold) cancellation.Cancel(); }), cancellation.Token));
            }
            using (var restarted = new ExtensionStore(root.FullName, http))
                Check(store.Installed.Single().Adapter == target && File.ReadAllText(marker) == item.Version &&
                    restarted.Installed.Single().Adapter!.Version == item.Version,
                    "Invalid or cancelled updates keep the active and persisted versions");
            File.Delete(disposed);
            await store.InstallAsync(newer, null, default);
            var upgraded = store.Installed.Single().Adapter!;
            AssemblyLoadContext.GetLoadContext(upgraded.GetType().Assembly)!.Unloading += _ => unloads++;
            Check(unloads == 2 && File.ReadAllText(disposed) == item.Version &&
                upgraded.Version == newer.Version && File.ReadAllText(marker) == newer.Version &&
                upgraded.ReadState().SkinId == skin.Id, "Update in place without restarting the manager");
            await upgraded.SetVolumeAsync(.4, default);
            Check(upgraded.ReadState().Volume == .4, "Target volume");
            await upgraded.RestoreAsync(default);
            Check(upgraded.ReadState().SkinId == null, "Restore");
            feed.Items = [item];
            await store.RefreshAsync(default);
            await Reject<InvalidOperationException>(() => store.InstallAsync(item, null, default));
            await store.UninstallAsync(item.Id, default);
            Check(unloads == 3 && File.ReadAllText(disposed) == newer.Version && !File.Exists(marker) && store.Installed.Count == 0 &&
                (await InstallationTests.SettledFilesAsync(installed)).Length == 0,
                "Uninstall hook and package removal");

            feed.Bytes = package;
            await store.InstallAsync(item, null, default);
            feed.Items = [newer];
            feed.Bytes = update;
            await store.RefreshAsync(default);
            // The sample writes disposed.txt on disposal. A directory at that path makes its cleanup fail.
            File.Delete(disposed);
            Directory.CreateDirectory(disposed);
            using var warnings = new StringWriter();
            using var listener = new TextWriterTraceListener(warnings);
            Trace.Listeners.Add(listener);
            try
            {
                using (File.Open(marker, FileMode.Open, FileAccess.Read, FileShare.None))
                    await Reject<IOException>(() => store.InstallAsync(newer, null, default));
                Check(store.Installed.Single().Adapter!.Version == item.Version, "Cleanup preserves the original installation failure");
                await store.InstallAsync(newer, null, default);
                Check(store.Installed.Single().Adapter!.Version == newer.Version, "Failed cleanup does not undo a successful update");
                store.Dispose();
                Check(warnings.ToString().Contains(item.Id), "Disposal failures are logged");
            }
            finally { Trace.Listeners.Remove(listener); }
            var installedFile = Directory.GetFiles(installed, "*.dll").Single();
            File.WriteAllBytes(installedFile, package);
            File.WriteAllText(cache, "{");
            store = new ExtensionStore(root.FullName, http);
            Check(store.CatalogError != null && store.Installed.Single() is { Adapter: null, Error: not null },
                "Corrupted cache and tampered assembly are never loaded");
            await store.UninstallAsync(item.Id, default);
            Check(!File.Exists(installedFile), "A damaged extension can still be removed");
            store.Dispose();
            Console.WriteLine("Extension catalog, verified install, update, offline restart and removal passed.");
        }
        finally { await InstallationTests.DeleteTestRootAsync(root); }
    }

    private sealed class TestProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    private sealed class Feed : HttpMessageHandler
    {
        public required ExtensionDescriptor[] Items;
        public required byte[] Bytes;
        public string? Redirect;
        public bool BadCatalogRedirect;
        public bool Offline;
        public int Downloads;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (Offline) throw new HttpRequestException("Offline");
            var uri = request.RequestUri!.AbsoluteUri;
            if (uri == "https://raw.githubusercontent.com/Nortea575/SkinManager/main/extensions.json")
            {
                if (BadCatalogRedirect)
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Redirect)
                        { Headers = { Location = new Uri("//[", UriKind.Relative) } });
                return Task.FromResult(new HttpResponseMessage { Content = JsonContent.Create(new { schema = 1, extensions = Items }) });
            }
            if (uri != "https://release-assets.githubusercontent.com/example")
            {
                var version = Items[0].Version;
                Check(uri == $"https://github.com/Nortea575/SkinManager/releases/download/ext-sample-target-v{version}/skinmanager-sample-target-{version}.dll",
                    "Fixed GitHub release asset");
                Downloads++;
                if (Redirect != null)
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri(Redirect) } });
            }
            return Task.FromResult(new HttpResponseMessage { Content = new ByteArrayContent(Bytes) });
        }
    }

    private static async Task Reject<T>(Func<Task> run) where T : Exception
    {
        try { await run(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }

    private static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException(label);
    }
}
