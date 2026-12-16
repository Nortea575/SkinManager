using System.Security.Cryptography;
using System.Text.Json;
using SkinManager.Core;
using SkinManager.Extensions;
using SkinManager.Extensions.Tests;

var temporary = Directory.CreateTempSubdirectory("SkinManager.Harness.");
var fixtures = Path.Combine(AppContext.BaseDirectory, "fixtures");
var bridge = new HarnessBridge(temporary.FullName);
var directory = Path.Combine(temporary.FullName, "skinmanager");
var manifest = Path.Combine(directory, "current.json");
var media = Path.Combine(directory, "media");
var token = CancellationToken.None;

try
{
    CheckCliDiagnostics(Path.Combine(temporary.FullName, "language.json"));
    await StoreTests.RunAsync();
    await InstallationTests.RunAsync();
    Check(bridge.Inspect() is { Connected: false, SkinId: null }, "New profile");
    var count = 0;
    foreach (var path in new[] { fixtures }.Concat(args).SelectMany(folder => Directory.EnumerateFiles(folder, "*.zip")))
    {
        var hash = SHA256.HashData(File.ReadAllBytes(path));
        var package = SkinPackageReader.ReadZipFile(path);
        var revision = await bridge.ApplyAsync(package, SkinAppearance.System, 77, 0.3, token);
        var state = bridge.Inspect();
        Check(state.Revision == revision && state.SkinId == package.Id && !state.Connected, "Staged, not acknowledged");
        using var json = JsonDocument.Parse(File.ReadAllBytes(manifest));
        var root = json.RootElement;
        Check(root.GetProperty("schema").GetInt32() == 1 && root.GetProperty("volume").GetDouble() == 0.3, "Wire version and volume");
        foreach (var mode in new[] { SkinAppearance.Light, SkinAppearance.Dark })
        foreach (var scene in new[] { SkinScene.Home, SkinScene.Conversation })
        {
            var style = root.GetProperty("styles").GetProperty(mode.ToString().ToLowerInvariant())
                .GetProperty(scene.ToString().ToLowerInvariant());
            var expected = SkinResolver.Resolve(package, mode, scene, 0.23);
            using var preview = JsonDocument.Parse(SkinStyle.SerializePreviewStyle(expected));
            foreach (var field in new[] { "tokens", "components", "panelOpacity" })
                Check(JsonElement.DeepEquals(preview.RootElement.GetProperty(field), style.GetProperty(field)), "Preview matches applied " + field);
            if (preview.RootElement.TryGetProperty("background", out var previewBackground))
                Check(!previewBackground.TryGetProperty("image", out _) && !previewBackground.TryGetProperty("audio", out _), "Preview uses local media only");
            Check(style.GetProperty("panelOpacity").GetDouble() == 0.23, "Transparency unit conversion");
            foreach (var pair in expected.Colors)
                Check(style.GetProperty("tokens").GetProperty(pair.Key).GetString() == pair.Value, "Palette " + pair.Key);
            foreach (var pair in expected.Components)
            {
                var actual = style.GetProperty("components").GetProperty(pair.Key);
                Check(actual.GetProperty("properties").EnumerateObject().Count() == pair.Value.Properties.Count, "Component properties");
                Check(actual.GetProperty("states").EnumerateObject().Count() == pair.Value.States.Count, "Component states");
            }
            if (expected.Background?.ImageBytes is { } data)
            {
                var name = style.GetProperty("background").GetProperty("image").GetString()!;
                Check(File.ReadAllBytes(Path.Combine(media, name)).SequenceEqual(data), "Background bytes");
            }
            count++;
        }
        Check(SHA256.HashData(File.ReadAllBytes(path)).SequenceEqual(hash), "Source archive intact");
    }
    Console.WriteLine($"Resolved and exported {count} appearance / scene combinations.");

    foreach (var file in new[] { "loop.mp4", "loop.sound.webm", "transparent-animation.gif", "loop.silent.mp4" })
    {
        var files = new Dictionary<string, byte[]>
        {
            ["skin.json"] = JsonSerializer.SerializeToUtf8Bytes(new
            {
                formatVersion = 2, id = "media", name = "Media", version = "1.0.0",
                background = new { image = file, fit = "contain", focusX = 0.2, focusY = 0.9, opacity = 0.7 },
                variants = new { dark = new { tokens = new Dictionary<string, string> { ["color.accent"] = "#101010" } } },
                scenes = new { conversation = new { background = new { overlayColor = "#171717", overlayOpacity = 0.3 } } }
            }),
            [file] = File.ReadAllBytes(Path.Combine(fixtures, file))
        };
        var audio = file == "loop.silent.mp4";
        if (audio) files.Add(file + SkinDraft.VideoAudioSuffix, File.ReadAllBytes(Path.Combine(fixtures, "loop.audio.m4a")));
        var package = SkinPackageReader.ReadFiles(files);
        var revision = await bridge.ApplyAsync(package, SkinAppearance.System, null, 0, token);
        Check(bridge.Inspect() is { Appearance: SkinAppearance.Dark, Transparency: null }, "Single dark theme");
        var assets = await InstallationTests.SettledFilesAsync(media);
        Check(assets.Length == (audio ? 2 : 1), "Media deduplication, old media pruned");
        var timestamps = assets.Select(File.GetLastWriteTimeUtc).ToArray();
        var receipt = Path.Combine(directory, "status.json");
        File.WriteAllText(receipt, JsonSerializer.Serialize(new { revision, timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }));
        Check(bridge.Inspect() is { Connected: true } state && state.AppliedRevision == revision, "Live receipt");
        var next = await bridge.SetVolumeAsync(0.42, token);
        Check(bridge.Inspect() is { Volume: 0.42 } changed && changed.Revision == next && changed.AppliedRevision != next, "New volume pending");
        Check(assets.Select(File.GetLastWriteTimeUtc).SequenceEqual(timestamps), "Volume does not rewrite media");
        using var json = JsonDocument.Parse(File.ReadAllBytes(manifest));
        var scenes = json.RootElement.GetProperty("styles").GetProperty("dark");
        var background = scenes.GetProperty("conversation").GetProperty("background");
        Check(background.GetProperty("fit").GetString() == "contain" && background.GetProperty("focusY").GetDouble() == 0.9 &&
              background.GetProperty("overlayOpacity").GetDouble() == 0.3, "Scene, crop and scrim");
        Check(!scenes.GetProperty("home").GetProperty("background").TryGetProperty("overlayOpacity", out _), "No patch leak");
        Check(background.TryGetProperty("audio", out var music) == audio, "Independent audio");
        if (audio) Check(music.GetString()!.EndsWith(".m4a"), "Correct audio suffix");
        File.WriteAllText(receipt, """{"revision":"old","timestamp":1}""");
        Check(!bridge.Inspect().Connected, "Expired heartbeat");
    }

    var before = bridge.Inspect();
    try
    {
        await bridge.RestoreAsync(new CancellationToken(true));
        throw new Exception("Cancelled restore executed");
    }
    catch (OperationCanceledException)
    {
        Check(bridge.Inspect() == before, "Cancel preserves current skin");
    }
    var reset = await bridge.RestoreAsync(token);
    Check(bridge.Inspect() is { SkinId: null } restored && restored.Revision == reset, "Restore manifest");
    Check((await InstallationTests.SettledFilesAsync(media)).Length == 0, "Restore cleaned media");
    var otherFile = Path.Combine(media, "custom.png");
    File.WriteAllText(otherFile, "other");
    await bridge.ClearAsync(token);
    Check(!File.Exists(manifest) && !File.Exists(Path.Combine(directory, "status.json")) && File.Exists(otherFile),
        "Uninstall only deletes data owned by this adapter");
    File.Delete(otherFile);
    await bridge.ClearAsync(token);
    Check(!Directory.Exists(directory), "Uninstall removed empty state directories");
    Console.WriteLine("Harness bridge tests passed.");
}
finally
{
    await InstallationTests.DeleteTestRootAsync(temporary);
}

static void CheckCliDiagnostics(string settings)
{
    AppLocalization.Initialize(settings);
    foreach (var language in new[] { AppLanguage.English, AppLanguage.SimplifiedChinese })
    {
        AppLocalization.SetLanguage(language);
        var english = language == AppLanguage.English;
        const string wrapper = @"Command failed with exit code 1: cli.exe --token secret. Diagnostics: C:\Users\private\pnpm.log";
        var offline = HarnessCliException.Create(1,
            "Progress: resolved 0\r\n[ERR_PNPM_NO_OFFLINE_META] Failed to resolve dsh-blender-plugin in package mirror C:\\private\\registry", wrapper);
        Check(offline is { IsOfflineCacheMiss: true, IsBusy: false } &&
            offline.Message.Contains("ERR_PNPM_NO_OFFLINE_META") && offline.Message.Contains("dsh-blender-plugin") &&
            offline.Message.Contains(english ? "exit code 1" : "退出码 1") && !offline.Message.Contains("private") &&
            !offline.Message.Contains("secret"), "Read pnpm stdout without repeating arguments or local paths");
        Check(HarnessCliException.Create(1, "", "[ERR_PNPM_NO_OFFLINE_TARBALL] https://private") is
            { IsOfflineCacheMiss: true, IsBusy: false }, "Offline archive miss");
        foreach (var busy in new[]
        {
            "Error: EBUSY: resource busy or locked, open 'private'",
            "Error: dsh: failed to read profile manifest private: Error: EBUSY: resource busy or locked, open 'private'",
            "[EBUSY] EBUSY: resource busy or locked, open 'private'",
            "[ERROR] EBUSY: resource busy or locked, open 'private'"
        })
        {
            var error = HarnessCliException.Create(1, "", busy);
            Check(error is { IsBusy: true, IsOfflineCacheMiss: false } && error.Message.Contains("EBUSY") &&
                !error.Message.Contains("private"), "Only report the file contention code");
        }
        var bundle = HarnessCliException.Create(1, "", "throw new Error('cannot resolve profile bundle')\n" +
            @"Error: dsh: cannot resolve profile bundle ""@deepoex/desktop"" from the dsh installation or C:\private");
        Check(bundle.Message.Contains("@deepoex/desktop") && !bundle.Message.Contains("private") &&
            bundle.Message.Contains(english ? "configured plugin" : "已配置的插件"), "Resolve only the explicit bundle name");
        foreach (var invalid in new[] { "https://private", @"C:\private", "npm_private", "@ghp_private/demo", "private?token=x", "private/other" })
        {
            var hidden = HarnessCliException.Create(1, $"[ERR_PNPM_NO_OFFLINE_META] Failed to resolve {invalid} in package mirror", "");
            Check(!hidden.Message.Contains("private"), "Suppress invalid or sensitive package names");
            hidden = HarnessCliException.Create(1, "", $"Error: dsh: cannot resolve profile bundle \"{invalid}\" from bundle \"private\"");
            Check(!hidden.Message.Contains("private"), "Do not take a bundle name from trailing text");
        }
        foreach (var code in new[] { "EPERM", "EACCES", "ENOENT", "ENOSPC", "ETIMEDOUT", "ERR_PNPM_BAD_PACKAGE_JSON",
                     "ERR_PNPM_UNEXPECTED_STORE", "ERR_PNPM_UNSUPPORTED_ENGINE", "ERR_PNPM_OTHER" })
        {
            var line = code.StartsWith("ERR_PNPM_") ? $"[{code}] private" : $"[{code}] {code}: private";
            var error = HarnessCliException.Create(7, line, "dsh: warning: Error: EBUSY: private");
            Check(error is { IsBusy: false, IsOfflineCacheMiss: false } && error.Message.Contains(code) &&
                !error.Message.Contains("private"), $"Safe non-retryable {code} diagnostic");
        }
        var unknown = HarnessCliException.Create(9, "script EBUSY [ERR_PNPM_NO_OFFLINE_META]", wrapper);
        Check(unknown is { IsBusy: false, IsOfflineCacheMiss: false } && unknown.Message.Contains("pnpm.log") &&
            unknown.Message.Contains(english ? "exit code 9" : "退出码 9") &&
            !unknown.Message.Contains("secret") && !unknown.Message.Contains("private"), "No retries from incidental text");
        Check(HarnessCliException.Create(2, "", "").Message.Contains(english ? "Plugin Manager" : "插件管理器"), "Empty CLI output");
        Check(AppLocalization.MissingSources.Count == 0, "All Harness CLI diagnostics are localized");
    }
    Console.WriteLine("Harness CLI diagnostics and localization passed.");
}

static void Check(bool test, string message)
{
    if (!test) throw new InvalidOperationException(message);
}
