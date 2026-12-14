using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Windows;
using System.Windows.Media.Imaging;
using SkinManager.Core;
using SkinManager.Runtime;
using SkinManager.Updating;

namespace SkinManager.Desktop;

public partial class App : Application
{
    internal const string PreviewBaseVersion = "26.1209.5187.0";
    internal const string LegacyPreviewBaseVersion = "26.1027.3384.0";
    protected override void OnStartup(StartupEventArgs e)
    {
        AppLocalization.Initialize();
        base.OnStartup(e);
        AppThemeService.Initialize();
        UpdateCoordinator? updateCoordinator = null;
        try
        {
            var skinsDirectory = Path.Combine(AppContext.BaseDirectory, "skin");
            var store = new SkinStore(skinsDirectory);
            store.Initialize();
            var updatesDirectory = Path.Combine(SkinManagerPaths.UserDataDirectory, "updates");
            var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            updateCoordinator = new UpdateCoordinator(
                new GitHubUpdateClient(httpClient, Path.Combine(updatesDirectory, "cache"), SkinManagerPaths.IsPortable),
                updatesDirectory,
                UpdateCoordinator.ReadCurrentVersion(),
                ownedHttpClient: httpClient,
                currentVersionTag: UpdateCoordinator.ReadCurrentVersionTag());
            var window = new MainWindow(
                store,
                basePackage: null,
                updateCoordinator: updateCoordinator,
                installerLauncher: new ProcessInstallerLauncher(),
                codexInstanceService: new WindowsCodexInstanceService(),
                startupPreferencesService: StartupPreferencesService.CreateForCurrentUser(),
                launchedByAutostart: IsAutostartInvocation(e.Args));
            MainWindow = window;
            window.Show();
        }
        catch (Exception exception)
        {
            updateCoordinator?.Dispose();
            MessageBox.Show(
                AppLocalization.Format("皮肤库启动失败。\n\n{0}", exception.Message),
                AppLocalization.Get("ChatGPT 皮肤管理器"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    internal static bool IsAutostartInvocation(IEnumerable<string> arguments) =>
        arguments.Any(argument => string.Equals(argument, "--autostart", StringComparison.OrdinalIgnoreCase));

    internal static BasePackage ReadEmbeddedBasePackage(string sourceVersion = PreviewBaseVersion)
    {
        var resourceName = "SkinManager.Desktop.Resources.CodexBase-" + sourceVersion + ".zip";
        using var source = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException(AppLocalization.Format("内置原生预览资源不可用：{0}", resourceName));
        using var destination = new MemoryStream();
        source.CopyTo(destination);
        return BasePackageReader.ReadZipBytes(destination.ToArray());
    }

    internal static BitmapFrame ReadApplicationIcon()
    {
        var resource = Application.GetResourceStream(new Uri(
            "pack://application:,,,/SkinManager;component/SkinManager.ico", UriKind.Absolute))
            ?? throw new InvalidOperationException(AppLocalization.Get("应用程序图标资源不可用。"));
        using (resource.Stream)
        {
            var decoder = BitmapDecoder.Create(
                resource.Stream,
                BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnLoad);
            return decoder.Frames.OrderByDescending(frame => frame.PixelWidth).First();
        }
    }
}
