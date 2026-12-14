using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using SkinManager.Core;
using SkinManager.Desktop;

namespace SkinManager.Preview.Tests;

// Explicit opt-in only. Scanning and the ordinary UI suite must never execute a project.
internal static class WallpaperCompositionChecks
{
    internal static async Task RunAsync(string root, string backend, string projectJson, string destination,
        bool audio, bool highLoad, bool separateAudio)
    {
        var engine = Enum.Parse<WallpaperRenderEngine>(backend);
        var native = engine != WallpaperRenderEngine.WebWallGL;
        if (Path.Exists(destination)) throw new IOException("Choose an unused evidence folder");
        Directory.CreateDirectory(destination);
        AppThemeService.Initialize(Path.Combine(root, "theme.json"));
        AppThemeService.SetMode(AppThemeMode.Night);
        AppThemeService.SetMenuLayout(AppMenuLayout.MultiMenu);
        AppLocalization.SetLanguage(AppLanguage.SimplifiedChinese);
        var project = WallpaperScanner.LoadVisibleProject(projectJson, default)
            ?? throw new InvalidDataException("Composition checks require a project explicitly rated Everyone.");
        var sourceHash = WallpaperConverter.CompositionHash(project, default);
        var evidence = new List<object>();
        foreach (var motion in new[] { false, true })
        {
            var name = motion ? "clip" : "still";
            var library = Path.Combine(root, name);
            var store = new SkinStore(library);
            store.Initialize();
            var sources = new SkinSourceStore(library);
            new WallpaperCatalogStore(Path.Combine(library, ".wallpaper-catalog.json")).Save([project]);
            WallpaperImportResult? saved = null;
            var window = new WallpaperImportWindow(library, sources, [], null, result =>
            {
                store.Save(result.Draft.BuildPackage(), replaceExisting: false);
                sources.Set(result.Source);
                saved = result;
                return Task.FromResult(true);
            }, previewProfileDirectory: Path.Combine(root, "browser"))
            {
                ShowInTaskbar = native, ShowActivated = native,
                WindowStartupLocation = native ? WindowStartupLocation.CenterScreen : WindowStartupLocation.Manual,
                Left = native ? 0 : -3000, Top = native ? 0 : -3000
            };
            try
            {
                window.Show();
                await WaitAsync(() => window.IsLoaded && !window.IsBusy && window.ProjectList.SelectedItem is not null);
                var row = (WallpaperImportWindow.ProjectRow)window.ProjectList.SelectedItem;
                Assert(row.Compose && !window.ImportButton.IsEnabled && window.TrustProject.IsChecked == true && row.Render == null,
                    "A scan must not execute projects or select an asset");
                window.EnginePicker.SelectedIndex = (int)engine;
                var stress = highLoad && motion;
                var song = separateAudio && motion;
                window.CanvasPicker.SelectedIndex = stress ? 5 : 3;
                window.OutputPicker.SelectedIndex = motion ? 1 : 0;
                window.SecondsInput.Text = stress ? "0.5" : "2";
                if (audio && motion)
                {
                    if (stress)
                    {
                        window.ComposeRate.SelectedIndex = 5;
                        row.AudioPath = Path.Combine(AppContext.BaseDirectory, "fixtures", "videos", "loop.mp4");
                    }
                    window.IncludeSound.IsChecked = true;
                    window.IncludeSound.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                    Assert(row.IncludeAudio && window.AudioOptions.IsVisible, "Missing audio options");
                    if (song)
                    {
                        window.SeparateSound.IsChecked = true;
                        window.SeparateSound.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                        Assert(row.SeparateAudio, "The complete track was not selected");
                    }
                }
                if (separateAudio && project.Type == "scene")
                {
                    window.LayerPicker.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await WaitAsync(() => window.OwnedWindows.OfType<WallpaperLayersWindow>().Any());
                    var picker = window.OwnedWindows.OfType<WallpaperLayersWindow>().Single();
                    var hasClocks = picker.SelectClocks.IsEnabled;
                    if (hasClocks) picker.SelectClocks.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    picker.Confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await WaitAsync(() => !window.IsBusy);
                    Assert(!hasClocks || row.HiddenLayers is not null, "Clock filter was lost");
                }
                Assert(window.ComposeButton.IsEnabled, window.RenderNotice.Text);
                if (native)
                {
                    // A foreground user action is required to start the guarded WE session.
                    window.ComposeButton.BringIntoView();
                    await WaitAsync(() => !window.IsBusy && (row.Render != null || row.Failed));
                    if (row.Render != null && !motion) await WaitAsync(() => window.Still.Source != null);
                }
                else if (stress)
                {
                    void AnswerWarning(bool accept)
                    {
                        _ = window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
                        {
                            var warning = window.OwnedWindows.OfType<WallpaperPerformanceWindow>().Single();
                            warning.SkipNext.IsChecked = true;
                            if (accept) warning.ProceedButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            else warning.Close();
                        }));
                    }
                    AnswerWarning(false);
                    await window.RenderSelectedAsync();
                    Assert(row.Render is null && !StartupPreferencesService.CreatePreview(library).ReadSkipWallpaperWarning(),
                        "Cancelled warning started a render or changed future warnings");
                    AnswerWarning(true);
                    await window.RenderSelectedAsync();
                    Assert(StartupPreferencesService.CreatePreview(library).ReadSkipWallpaperWarning(),
                        "The warning preference did not survive reopening");
                }
                else await window.RenderSelectedAsync();
                var output = row.Render ?? throw new InvalidDataException(row.Failure ?? window.StatusMessage.Text);
                if (output.Settings.Diagnostics?.Length > 0)
                {
                    Assert(!row.CanConvert, "Partial results need explicit review");
                    window.AcceptRender.IsChecked = true;
                    window.AcceptRender.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                }
                Assert(window.ImportButton.IsEnabled && row.CanConvert, "Prepared result not available");
                if (motion)
                {
                    var track = await WallpaperMediaService.ProbeAsync(output.Path, default);
                    Assert(track.HasAudio == (audio && !song) && track.Width == (stress ? 3840 : 960) &&
                        track.Height == (stress ? 2160 : 540) && output.OutputFrames == 60,
                        "Wrong audio, resolution or frame count");
                    await WaitAsync(() => window.Video.IsVisible && window.Video.CoreWebView2 != null);
                    var deadline = DateTime.UtcNow.AddSeconds(10);
                    string media;
                    do
                    {
                        await Task.Delay(180);
                        media = await window.Video.ExecuteScriptAsync(
                            "(()=>{const v=document.querySelector('video');return !!(v&&v.muted&&v.videoWidth>0&&v.readyState>=2)})()");
                    } while (media != "true" && DateTime.UtcNow < deadline);
                    Assert(media == "true", "Video preview failed to decode");
                }
                else Assert(window.Still.Source != null, "Still preview missing");
                await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
                await Task.Delay(200);
                if (motion) await Program.SaveManagerWindowScreenshotAsync(window, window.Video, Path.Combine(destination, name + ".png"));
                else await Program.SaveWindowScreenshotAsync(window, Path.Combine(destination, name + ".png"));
                await window.ConvertAsync(false);
                if (saved is null) throw new InvalidDataException(row.Failure ?? window.StatusMessage.Text);
                var id = saved.Source.SkinId;
                var reopened = new SkinSourceStore(library).Find(id)!;
                Assert(reopened.Composition == output.Settings && reopened.Composition.ContentHash == sourceHash &&
                    !WallpaperConverter.HasChanged(reopened), "Reopened source differs");
                var archive = Path.Combine(destination, name + ".zip");
                new SkinStore(library).ExportZip(id, archive);
                var package = SkinPackageReader.ReadZipFile(archive);
                Assert(package.Id == id && Convert.ToHexString(SHA256.HashData(package.ImageBytes!)) == output.MediaHash,
                    "Saved media differs from the preview");
                using var zip = ZipFile.OpenRead(archive);
                var songPath = package.ImagePath + SkinDraft.VideoAudioSuffix;
                Assert(zip.Entries.Count == (song ? 4 : motion ? 3 : 2) && zip.Entries.All(entry => entry.FullName == "skin.json" ||
                    entry.FullName == package.ImagePath || motion && entry.FullName == package.ImagePath + SkinDraft.VideoCoverSuffix ||
                    song && entry.FullName == songPath),
                    "Unexpected exported project data");
                if (song)
                    Assert(Convert.ToHexString(SHA256.HashData(package.Files[songPath])) == output.SoundtrackHash,
                        "The exported soundtrack differs from the rendered track");
                Assert(output.Settings.HiddenLayers == row.HiddenLayers, "Layer filter changed during render");
                Assert(package.SupportsAppearance(SkinAppearance.Light) && package.SupportsAppearance(SkinAppearance.Dark),
                    "Expected a light and dark appearance");
                evidence.Add(new { name, project.Type, output.MediaHash, output.Settings, output.Samples, output.OutputFrames,
                    size = new FileInfo(archive).Length });
                File.WriteAllText(Path.Combine(destination, "result.json"), JsonSerializer.Serialize(evidence));
                window.OffsetInput.Text = "0.5";
                Assert(!row.CanConvert && row.Render == null, "Stale preview survived changed settings");
                var reselect = new WallpaperImportWindow(library, sources, [], null, _ => throw new Exception("Unexpected save"),
                    project, Path.Combine(root, "browser"), reopened, package)
                    { ShowActivated = false, Left = -2900, Top = -2900, WindowStartupLocation = WindowStartupLocation.Manual };
                try
                {
                    reselect.Show();
                    await WaitAsync(() => !reselect.IsBusy && reselect.ProjectList.SelectedItem is not null);
                    Assert(reselect.ModePicker.SelectedIndex == 0 && reselect.EnginePicker.SelectedIndex == (int)output.Settings.Engine &&
                        reselect.OutputPicker.SelectedIndex == (motion ? 1 : 0) && reselect.CanvasPicker.SelectedIndex == (stress ? 5 : 3) &&
                        reselect.IncludeSound.IsChecked == (audio && motion) && reselect.ComposeRate.SelectedIndex == (stress ? 5 : 0) &&
                        reselect.SeparateSound.IsChecked == song &&
                        ((WallpaperImportWindow.ProjectRow)reselect.ProjectList.SelectedItem).HiddenLayers == output.Settings.HiddenLayers &&
                        (!stress || reselect.Soundtrack.Text == "loop.mp4") &&
                        !reselect.EditButton.IsEnabled && reselect.ComparePrevious.IsVisible,
                        "Reconversion failed to restore the recipe or exposed an unconfirmed replacement");
                }
                finally { reselect.Close(); }
            }
            finally { window.Close(); }
            if (motion && !native)
            {
                var main = new MainWindow(store, App.ReadEmbeddedBasePackage(), Path.Combine(root, "library-profile"),
                    readRuntimeStatusOnLoad: false, startupPreferencesService: StartupPreferencesService.CreatePreview(root))
                {
                    WindowStartupLocation = WindowStartupLocation.Manual, Left = -3000, Top = -3000,
                    Width = 1240, Height = 840, ShowInTaskbar = false, ShowActivated = false
                };
                try
                {
                    main.Show();
                    await WaitAsync(() => main.SkinList.SelectedItem is { } card &&
                        card.GetType().GetProperty("Thumbnail")!.GetValue(card) is not null &&
                        main.ColorItems.Items.Count >= 15 && main.PreviewBrowser.CoreWebView2 != null);
                    await Task.Delay(480);
                    await Program.SaveManagerWindowScreenshotAsync(main, main.PreviewBrowser,
                        Path.Combine(destination, "library.png"));
                }
                finally { main.Close(); }
            }
        }
        Assert(WallpaperConverter.CompositionHash(project, default) == sourceHash, "Original project changed");
    }

    private static async Task WaitAsync(Func<bool> ready)
    {
        var deadline = DateTime.UtcNow.AddSeconds(100);
        while (!ready() && DateTime.UtcNow < deadline) await Task.Delay(80);
        Assert(ready(), "Timed out waiting for the import window");
    }

    private static void Assert(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }
}
