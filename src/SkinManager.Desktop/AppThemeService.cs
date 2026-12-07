using System.IO;
using System.Text.Json;
using System.Windows;
using SkinManager.Core;

namespace SkinManager.Desktop;

internal enum AppThemeMode
{
    Night,
    Day
}

internal enum AppMenuLayout
{
    MultiMenu,
    Compact
}

internal static class AppThemeService
{
    private static AppThemeMode _mode = AppThemeMode.Night;
    private static string? _settingsPath;
    private static bool _initialized;

    internal static AppThemeMode Mode => _mode;
    internal static bool CloseToTray { get; private set; }
    internal static AppMenuLayout MenuLayout { get; private set; } = AppMenuLayout.MultiMenu;

    internal static event EventHandler? ThemeChanged;
    internal static event EventHandler? MenuLayoutChanged;

    internal static void Initialize(string? settingsPath = null)
    {
        var nextPath = settingsPath ?? Path.Combine(SkinManagerPaths.UserDataDirectory, "app-preferences.json");
        var (nextMode, closeToTray, menuLayout) = ReadPreferences(nextPath);
        var changed = _initialized && _mode != nextMode;
        var menuChanged = MenuLayout != menuLayout;
        _settingsPath = nextPath;
        _mode = nextMode;
        CloseToTray = closeToTray;
        MenuLayout = menuLayout;
        ApplyPalette();
        _initialized = true;
        if (changed)
        {
            ThemeChanged?.Invoke(null, EventArgs.Empty);
        }

        if (menuChanged)
        {
            MenuLayoutChanged?.Invoke(null, EventArgs.Empty);
        }
    }

    internal static void SetMode(AppThemeMode mode)
    {
        if (!_initialized)
        {
            _initialized = true;
            _settingsPath = null;
        }

        if (_mode == mode)
        {
            return;
        }

        SavePreferences(mode, CloseToTray, MenuLayout);
        _mode = mode;
        ApplyPalette();
        ThemeChanged?.Invoke(null, EventArgs.Empty);
    }

    internal static void SetCloseToTray(bool closeToTray)
    {
        if (CloseToTray == closeToTray)
        {
            return;
        }

        SavePreferences(_mode, closeToTray, MenuLayout);
        CloseToTray = closeToTray;
    }

    internal static void SetMenuLayout(AppMenuLayout menuLayout)
    {
        if (MenuLayout == menuLayout)
        {
            return;
        }

        SavePreferences(_mode, CloseToTray, menuLayout);
        MenuLayout = menuLayout;
        MenuLayoutChanged?.Invoke(null, EventArgs.Empty);
    }

    private static (AppThemeMode Mode, bool CloseToTray, AppMenuLayout MenuLayout) ReadPreferences(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                using var document = JsonDocument.Parse(File.ReadAllText(path));
                var mode = AppThemeMode.Night;
                if (document.RootElement.TryGetProperty("Mode", out var modeElement) &&
                    modeElement.ValueKind == JsonValueKind.String &&
                    Enum.TryParse<AppThemeMode>(modeElement.GetString(), ignoreCase: true, out var savedMode) &&
                    Enum.IsDefined(savedMode))
                {
                    mode = savedMode;
                }

                var closeToTray = document.RootElement.TryGetProperty("CloseToTray", out var trayElement) &&
                                  trayElement.ValueKind == JsonValueKind.True;
                var menuLayout = AppMenuLayout.MultiMenu;
                if (document.RootElement.TryGetProperty("MenuLayout", out var menuElement) &&
                    menuElement.ValueKind == JsonValueKind.String &&
                    Enum.TryParse<AppMenuLayout>(menuElement.GetString(), ignoreCase: true, out var savedLayout) &&
                    Enum.IsDefined(savedLayout))
                {
                    menuLayout = savedLayout;
                }

                return (mode, closeToTray, menuLayout);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
        }

        return (AppThemeMode.Night, false, AppMenuLayout.MultiMenu);
    }

    private static void SavePreferences(AppThemeMode mode, bool closeToTray, AppMenuLayout menuLayout)
    {
        if (_settingsPath is null)
        {
            return;
        }

        var directory = Path.GetDirectoryName(_settingsPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(_settingsPath, JsonSerializer.Serialize(
            new AppPreferences(mode.ToString(), closeToTray, menuLayout.ToString())));
    }

    private static void ApplyPalette()
    {
        var application = Application.Current;
        if (application is null)
        {
            return;
        }

        void ReplacePalette()
        {
            var palette = new ResourceDictionary
            {
                Source = new Uri($"/SkinManager;component/Themes/Klay.{_mode}.xaml", UriKind.Relative)
            };

            var mergedDictionaries = application.Resources.MergedDictionaries;
            var existingPaletteIndex = -1;
            for (var index = 0; index < mergedDictionaries.Count; index++)
            {
                var source = mergedDictionaries[index].Source?.OriginalString;
                if (source?.Contains("Themes/Klay.Night.xaml", StringComparison.OrdinalIgnoreCase) == true ||
                    source?.Contains("Themes/Klay.Day.xaml", StringComparison.OrdinalIgnoreCase) == true ||
                    source?.Contains("Themes\\Klay.Night.xaml", StringComparison.OrdinalIgnoreCase) == true ||
                    source?.Contains("Themes\\Klay.Day.xaml", StringComparison.OrdinalIgnoreCase) == true)
                {
                    existingPaletteIndex = index;
                    break;
                }
            }

            if (existingPaletteIndex < 0)
            {
                mergedDictionaries.Add(palette);
            }
            else
            {
                mergedDictionaries[existingPaletteIndex] = palette;
            }
        }

        if (application.Dispatcher.CheckAccess())
        {
            ReplacePalette();
        }
        else
        {
            application.Dispatcher.Invoke(ReplacePalette);
        }
    }

    private sealed record AppPreferences(string Mode, bool CloseToTray, string MenuLayout);
}
