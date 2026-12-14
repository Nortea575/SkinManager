using System.IO;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using SkinManager.Core;
using SkinManager.Desktop;

namespace SkinManager.Preview.Tests;

internal static class QuickColorChecks
{
    internal static async Task RunAsync(string root)
    {
        var library = new SkinStore(Path.Combine(root, "library"));
        library.Initialize();
        var draft = SkinCreation.Create("dual", "A Dual");
        SkinCreation.AddAppearance(draft, SkinAppearance.Dark);
        draft.Manifest["scenes"] = JsonNode.Parse("""{"conversation":{"tokens":{"color.accent":"#CF7329"}}}""");
        var original = draft.BuildPackage();
        library.Save(original, false);
        library.Save(SkinCreation.Create("single", "B Single", SkinAppearance.Dark).BuildPackage(), false);
        var foldersFile = Path.Combine(library.DataDirectory, ".skin-folders.json");
        var folders = new SkinFolderStore(foldersFile);
        var category = folders.Create("Demo");
        folders.MoveSkin("dual", category.Id);
        var source = new SkinSource("dual", SkinSourceKind.Imported);
        new SkinSourceStore(library.DataDirectory).Set(source);
        var screenshots = Program.FindTestOutputDirectory();
        AppThemeService.Initialize(Path.Combine(root, "theme.json"));
        var window = new MainWindow(library, App.ReadEmbeddedBasePackage(), Path.Combine(root, "profile"),
            readRuntimeStatusOnLoad: false, startupPreferencesService: StartupPreferencesService.CreatePreview(root))
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -8000, Top = -8000,
            Width = 1100, Height = 800, ShowInTaskbar = false, ShowActivated = false
        };
        ResolvedSkin? Preview() => (typeof(MainWindow).GetField("_previewRenderer", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(window) as ThemePreviewRenderer)?.CurrentResolvedSkin;
        string Color(string id, SkinAppearance appearance, SkinScene scene) =>
            SkinResolver.Resolve(library.LoadSkin(id), appearance, scene).Colors["color.accent"];

        async Task EditAsync(string value, bool save, string? screenshot = null, bool readOnly = false)
        {
            window.UpdateLayout();
            var button = Descendants(window.ColorItems).OfType<Button>()
                .Single(control => AutomationProperties.GetHelpText(control) == "color.accent");
            var initial = Preview()!.Colors["color.accent"];
            Console.WriteLine($"Quick color {window.SelectedName.Text} {Preview()!.Scene} {initial} → {value}, save={save}, readOnly={readOnly}");
            var change = window.Dispatcher.InvokeAsync(async () =>
            {
                var dialog = window.OwnedWindows.OfType<QuickColorWindow>().Single();
                try
                {
                    Check(dialog.ColorName.Text == AppLocalization.Get("强调色"), "Stale picker language");
                    dialog.HexInput.Text = "#gg";
                    Check(!dialog.SaveColor.IsEnabled, "Invalid HEX accepted");
                    dialog.Picker.SetColor(new CssRgba(51, 76, 80, 255), notify: true);
                    Check(dialog.HexInput.Text == "#334C50", "Color wheel did not update HEX");
                    dialog.HexInput.Text = value;
                    Check(dialog.SaveColor.IsEnabled != readOnly, "Read-only status mismatch");
                    await WaitAsync(() => Preview()?.Colors["color.accent"] == value);
                    if (screenshot is not null)
                    {
                        await Task.Delay(200);
                        await Program.SaveWindowScreenshotAsync(dialog, Path.Combine(screenshots, screenshot));
                    }
                    if (save) dialog.SaveColor.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    else dialog.DialogResult = false;
                }
                finally { if (dialog.IsVisible) dialog.Close(); }
            }).Task.Unwrap();
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await change;
            var expected = save ? value : initial;
            await WaitAsync(() => window.ColorItems.IsEnabled && Preview()?.Colors["color.accent"] == expected &&
                window.ColorItems.Items.Cast<object>().Any(item => item.GetType().GetProperty("Value")!.GetValue(item)?.ToString() == expected));
        }

        try
        {
            window.Show();
            await WaitAsync(() => window.ColorItems.Items.Count != 0 && Preview() != null);
            window.PreviewAppearanceBox.SelectedIndex = 1;
            await WaitAsync(() => Preview()?.Appearance == SkinAppearance.Light);
            await EditAsync("#8C5498", false, "quick-color-zh.png");
            Check(library.LoadSkin("dual").Files["skin.json"].SequenceEqual(original.Files["skin.json"]), "Cancel saved changes");
            await EditAsync("#624984", true);
            await Program.SaveManagerWindowScreenshotAsync(window, window.PreviewBrowser, Path.Combine(screenshots, "quick-color-main.png"));
            Check(Color("dual", SkinAppearance.Light, SkinScene.Home) == "#624984" &&
                Color("dual", SkinAppearance.Dark, SkinScene.Home) == "#9AB3DF", "Dual appearance bleed");
            window.PreviewSceneBox.SelectedIndex = 1;
            await WaitAsync(() => Preview()?.Scene == SkinScene.Conversation && Preview()?.Colors["color.accent"] == "#CF7329");
            AppLocalization.SetLanguage(AppLanguage.English);
            await EditAsync("#554499", true, "quick-color-en.png");
            Check(Color("dual", SkinAppearance.Dark, SkinScene.Conversation) == "#554499" &&
                Color("dual", SkinAppearance.Light, SkinScene.Home) == "#624984", "Scene override mismatch");
            Check(new SkinFolderStore(foldersFile).FolderFor("dual") == category.Id &&
                new SkinSourceStore(library.DataDirectory).Find("dual") == source, "Lost category or source");
            window.SkinList.SelectedIndex = 1;
            await WaitAsync(() => window.SelectedName.Text == "B Single" && window.ColorItems.Items.Count != 0 &&
                Preview()?.Appearance == SkinAppearance.Dark && Preview()?.Colors["color.accent"] == "#9AB3DF");
            await EditAsync("#91AEE7", true);
            Check(!library.LoadSkin("single").IsDualAppearance && Color("single", SkinAppearance.Dark, SkinScene.Home) == "#91AEE7",
                "Single mode changed");
            var file = Path.Combine(library.DataDirectory, "single", "skin.json");
            File.SetAttributes(file, FileAttributes.ReadOnly);
            try { await EditAsync("#FF9900", false, readOnly: true); }
            finally { File.SetAttributes(file, FileAttributes.Normal); }
            Check(Color("single", SkinAppearance.Dark, SkinScene.Home) == "#91AEE7", "Read-only skin changed");
            Console.WriteLine("Quick color preview, HEX, picker, cancel, light, dark, scene, category, source and read-only checks passed.");
        }
        finally { window.Close(); }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject element)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
        {
            var child = VisualTreeHelper.GetChild(element, i);
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        var end = DateTime.UtcNow.AddSeconds(18);
        while (!condition() && DateTime.UtcNow < end) await Task.Delay(40);
        Check(condition(), "Quick color preview timed out");
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidDataException(message);
    }
}
