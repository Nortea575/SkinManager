using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using SkinManager.Core;
using SkinManager.Desktop;

namespace SkinManager.Preview.Tests;

internal static class GalleryChecks
{
    internal static async Task RunAsync(string root)
    {
        var library = new SkinStore(Path.Combine(root, "library"));
        library.Initialize();
        var sources = new SkinSourceStore(library.DataDirectory);
        var folderPath = Path.Combine(library.DataDirectory, ".skin-folders.json");
        var folder = new SkinFolderStore(folderPath).Create("Favorites");
        var images = new List<byte[]>();
        foreach (var title in new[] { "Saya", "Ayanami" })
        {
            using var archive = new ZipArchive(typeof(GalleryChecks).Assembly.GetManifestResourceStream(
                $"SkinManager.Preview.Tests.Resources.{title}.zip")!);
            using var image = new MemoryStream();
            using var source = archive.Entries.First(entry => entry.Name.EndsWith(".png")).Open();
            source.CopyTo(image);
            images.Add(image.ToArray());
        }
        var video = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures", "videos", "loop.mp4"));
        var cover = new JpegBitmapEncoder();
        using var bytes = new MemoryStream(images[0]);
        cover.Frames.Add(BitmapFrame.Create(bytes));
        using var jpeg = new MemoryStream();
        cover.Save(jpeg);
        var projectFolder = Directory.CreateDirectory(Path.Combine(root, "project")).FullName;
        var manifest = Path.Combine(projectFolder, "project.json");
        File.WriteAllText(manifest, """{"type":"video","file":"source.mp4","title":"Demo","contentrating":"Everyone"}""");
        File.WriteAllBytes(Path.Combine(projectFolder, "source.mp4"), video);
        var still = Path.Combine(projectFolder, "poster.png");
        File.WriteAllBytes(still, images[1]);
        var project = WallpaperScanner.LoadProject(manifest);
        for (var i = 0; i < 24; i++)
        {
            var id = $"skin-{i:00}";
            var draft = SkinCreation.Create(id, $"{i:00} · {(i % 2 == 0 ? "Saya" : "Ayanami")}");
            if (i == 23)
            {
                var converted = await WallpaperMediaService.ConvertAsync(project, WallpaperConverter.SelectFile(project, still),
                    SkinAppearance.Light, null, null, default);
                converted.Draft.Manifest["id"] = id;
                converted.Draft.Manifest["name"] = draft.Manifest["name"]!.DeepClone();
                draft = converted.Draft;
            }
            else if (i % 4 == 0)
            {
                draft.SetBackgroundImage(video, "video.mp4");
                draft.SetVideoCover(jpeg.ToArray());
            }
            else draft.SetBackgroundImage(images[i % 2], "background.png");
            library.Save(draft.BuildPackage(), false);
            if (i % 2 == 1) sources.Set(new SkinSource(id, SkinSourceKind.Imported));
        }
        var screenshots = Program.FindTestOutputDirectory();
        AppThemeService.Initialize(Path.Combine(root, "theme.json"));
        AppThemeService.SetMode(AppThemeMode.Day);
        var main = new MainWindow(library, App.ReadEmbeddedBasePackage(), Path.Combine(root, "profile"),
            readRuntimeStatusOnLoad: false, startupPreferencesService: StartupPreferencesService.CreatePreview(root))
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -3000, Top = -3000,
            Width = 1240, Height = 840, ShowInTaskbar = false, ShowActivated = false
        };
        try
        {
            main.Show();
            await WaitAsync(() => main.SkinList.Items.Count == 24 && main.PreviewBrowser.CoreWebView2 != null);
            main.SearchBox.Text = "skin-01";
            var browse = main.Dispatcher.InvokeAsync(async () =>
            {
                var gallery = main.OwnedWindows.OfType<SkinGalleryWindow>().Single();
                try
                {
                    await WaitAsync(() => gallery.GalleryList.Items.Count > 1 &&
                        gallery.GalleryList.Items.Cast<MainWindow.SkinCard>().All(c => c.Thumbnail != null));
                    Check(gallery.NextPage.IsEnabled && gallery.GalleryList.Items.Count < 24, "Page not bounded");
                    await Program.SaveWindowScreenshotAsync(gallery, Path.Combine(screenshots, "gallery.png"));
                    gallery.BatchMode.IsChecked = true;
                    gallery.BatchMode.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                    gallery.UpdateLayout();
                    gallery.GalleryList.SelectedIndex = 0;
                    Click(gallery.NextPage);
                    gallery.GalleryList.SelectedIndex = 1;
                    gallery.Destination.SelectedIndex = 1;
                    Check(gallery.MoveButton.IsEnabled, "Missing selection");
                    Click(gallery.MoveButton);
                    var saved = new SkinFolderStore(folderPath);
                    Check(saved.FolderFor("skin-00") == folder.Id &&
                        library.GetCatalog().Count(entry => saved.FolderFor(entry.Id) == folder.Id) == 2, "Cross-page move failed");
                    gallery.FolderFilter.SelectedIndex = 2;
                    Check(gallery.GalleryList.Items.Count == 2, "Folder result mismatch");
                    gallery.FolderFilter.SelectedIndex = 0;
                    gallery.SourceFilter.SelectedItem = gallery.SourceFilter.Items.Cast<MainWindow.LibrarySourceChoice>()
                        .Single(choice => choice.Kind == SkinSourceKind.Imported);
                    gallery.Search.Text = "Saya";
                    Check(gallery.Empty.IsVisible, "Source filter mismatch");
                    gallery.Search.Text = "Ayanami";
                    Click(gallery.SelectResults);
                    gallery.Destination.SelectedIndex = 0;
                    gallery.Width = 790;
                    gallery.Height = 540;
                    gallery.UpdateLayout();
                    await WaitAsync(() => gallery.GalleryList.Items.Cast<MainWindow.SkinCard>().All(c => c.Thumbnail != null));
                    await Program.SaveWindowScreenshotAsync(gallery, Path.Combine(screenshots, "gallery-small.png"));
                    gallery.BatchMode.IsChecked = false;
                    gallery.BatchMode.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                    gallery.Search.Text = "skin-23";
                    Check(gallery.SelectedId == "skin-23", "Wrong search result");
                    Click(gallery.OpenButton);
                }
                finally { if (gallery.IsVisible) gallery.Close(); }
            }).Task.Unwrap();
            Click(main.OpenGalleryButton);
            await browse;
            await WaitAsync(() => main.SelectedName.Text.StartsWith("23") && main.SearchBox.Text.Length == 0 &&
                main.ColorItems.Items.Count == 15);
            main.PreviewSettingsExpander.IsExpanded = true;
            await Task.Delay(400);
            Check(main.ColorItemsScrollViewer.ViewportHeight >= 77, "Expected two full rows at normal height");
            await Program.SaveManagerWindowScreenshotAsync(main, main.PreviewBrowser, Path.Combine(screenshots, "gallery-options.png"));
            AppLocalization.SetLanguage(AppLanguage.English);
            AppThemeService.SetMode(AppThemeMode.Night);
            AppThemeService.SetMenuLayout(AppMenuLayout.Compact);
            main.Width = 960;
            main.Height = 640;
            main.PreviewSceneBox.SelectedIndex = 1;
            main.PreviewAppearanceBox.SelectedIndex = 3;
            await Task.Delay(440);
            Check(main.ColorItemsScrollViewer.TranslatePoint(new Point(0, main.ColorItemsScrollViewer.ActualHeight),
                      main.DetailsScroll).Y <= main.DetailsScroll.ActualHeight + 1 &&
                  main.PreviewOriginalBaseCheckBox.TranslatePoint(new Point(main.PreviewOriginalBaseCheckBox.ActualWidth, 0),
                      main.DetailsScroll).X <= main.DetailsScroll.ActualWidth,
                "Preview options or palette overflow at 960×640");
            await Program.SaveManagerWindowScreenshotAsync(main, main.PreviewBrowser, Path.Combine(screenshots, "gallery-options-en.png"));
            var palette = main.ColorItemsScrollViewer;
            Check(palette.ViewportHeight >= 38 && palette.ScrollableHeight > 0, "Small-window color rows are clipped");
            palette.ScrollToBottom();
            await Task.Delay(100);
            var last = (FrameworkElement)main.ColorItems.ItemContainerGenerator.ContainerFromIndex(14);
            var button = (Button)System.Windows.Media.VisualTreeHelper.GetChild(last, 0);
            var top = button.TranslatePoint(new Point(), palette).Y;
            Check(top >= -1 && top + button.ActualHeight <= palette.ActualHeight + 1 &&
                button.IsEnabled && button.IsVisible && button.IsHitTestVisible, "Last color is not accessible");
            await Program.SaveManagerWindowScreenshotAsync(main, main.PreviewBrowser, Path.Combine(screenshots, "gallery-colors-last.png"));
            var pick = main.Dispatcher.InvokeAsync(async () =>
            {
                var gallery = main.OwnedWindows.OfType<SkinGalleryWindow>().Single();
                try
                {
                    await WaitAsync(() => gallery.GalleryList.Items.Count > 1 && gallery.OpenButton.IsEnabled);
                    Check(gallery.BatchMode.Visibility == Visibility.Collapsed && gallery.SelectedId == "skin-00",
                        "The first eligible video should be selected for submission");
                    gallery.GalleryList.SelectedIndex = 1;
                    Check(gallery.OpenButton.IsEnabled && gallery.SelectedId == "skin-01", "Image submission disabled");
                    gallery.GalleryList.SelectedIndex = 0;
                    Check(gallery.OpenButton.IsEnabled, "Video submission disabled");
                    await WaitAsync(() => gallery.GalleryList.Items.Cast<MainWindow.SkinCard>().All(c => c.Thumbnail != null));
                    await Program.SaveWindowScreenshotAsync(gallery, Path.Combine(screenshots, "gallery-submit.png"));
                    Click(gallery.OpenButton);
                }
                finally { if (gallery.IsVisible) gallery.Close(); }
            }).Task.Unwrap();
            var id = SkinGalleryWindow.PickForSubmission(main, library);
            await pick;
            Check(id == "skin-00", "The picker should return the selected video skin");
            var large = new SkinGalleryWindow(library, null, null, Enumerable.Range(0, 5000)
                .Select(i => new SkinCatalogEntry($"grid-{i}", $"Grid {i}", "1", SkinAppearance.Light, null, null, null)),
                preferred: "grid-4999") { Owner = main, Width = 790, Height = 540 };
            try
            {
                large.Show();
                large.UpdateLayout();
                Check(large.SelectedId == "grid-4999" && large.GalleryList.Items.Count <= 8 &&
                      !large.NextPage.IsEnabled && large.PreviousPage.IsEnabled, "Large catalog focus or paging failed");
                large.Search.Text = "grid-41";
                Check(large.SelectedId == "grid-41" && large.NextPage.IsEnabled, "Large catalog search failed");
                large.Search.Text = "absent";
                Check(!large.OpenButton.IsEnabled && large.Empty.IsVisible, "Empty catalog still allows opening a skin");
                await Program.SaveWindowScreenshotAsync(large, Path.Combine(screenshots, "gallery-empty-en.png"));
            }
            finally { large.Close(); }
            Console.WriteLine("5,000-entry gallery and empty state passed.");
            Console.WriteLine("Gallery filters, cross-page assignment, covers, preview and submission picker passed.");
        }
        finally { main.Close(); }
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static async Task WaitAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!condition() && DateTime.UtcNow < deadline) await Task.Delay(50);
        Check(condition(), "Gallery timed out");
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }
}
