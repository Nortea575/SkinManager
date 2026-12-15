using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using SkinManager.Core;

namespace SkinManager.Desktop;

public sealed record VideoSound(int Volume = 50, bool Muted = true)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public int EffectiveVolume => Muted ? 0 : Volume;
}

public sealed record StartupPreferencesState(
    bool ManagerStartsAtWindowsSignIn,
    bool ApplyLastSelectedSkin,
    string? LastSelectedSkinId,
    bool UseHarness = false,
    string? HarnessSkinId = null,
    int? HarnessTransparency = null)
{
    public bool ShouldApplyLastSelectedSkinOnAutostart =>
        ManagerStartsAtWindowsSignIn && ApplyLastSelectedSkin;
}

public interface IStartupPreferencesService
{
    StartupPreferencesState Read();

    StartupPreferencesState SetManagerStartsAtWindowsSignIn(bool enabled);

    StartupPreferencesState SetApplyLastSelectedSkin(bool enabled);

    void SelectTarget(bool harness);

    void RecordLastSelectedSkin(string skinId, bool harness = false);

    void SetHarnessTransparency(int? transparency);

    SkinAppearance ReadSkinAppearance(string skinId, bool harness = false);

    void SetSkinAppearance(string skinId, SkinAppearance appearance, bool harness = false);

    VideoSound ReadVideoSound(bool harness = false);

    void SetVideoSound(VideoSound sound, bool harness = false);

    bool ReadSkipWallpaperWarning();

    void SetSkipWallpaperWarning(bool skip);
}

public interface IStartupRunRegistration
{
    bool IsEnabled();

    void SetEnabled(bool enabled);
}

public sealed class StartupPreferencesService : IStartupPreferencesService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _preferencesPath;
    private readonly IStartupRunRegistration _runRegistration;

    public StartupPreferencesService(string preferencesPath, IStartupRunRegistration runRegistration)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(preferencesPath);
        ArgumentNullException.ThrowIfNull(runRegistration);
        _preferencesPath = Path.GetFullPath(preferencesPath);
        _runRegistration = runRegistration;
    }

    public static StartupPreferencesService CreateForCurrentUser()
    {
        var preferencesPath = Path.Combine(SkinManagerPaths.UserDataDirectory, "startup-preferences.json");
        return new StartupPreferencesService(
            preferencesPath,
            SkinManagerPaths.IsPortable ? new DisabledStartupRunRegistration()
                                       : new WindowsCurrentUserRunRegistration(() => Environment.ProcessPath));
    }

    public static StartupPreferencesService CreatePreview(string profileDirectory) => new(
        Path.Combine(Path.GetFullPath(profileDirectory), "startup-preferences.json"),
        new DisabledStartupRunRegistration());

    public StartupPreferencesState Read()
    {
        var preferences = LoadPreferences();
        return preferences.ToState(_runRegistration.IsEnabled());
    }

    public StartupPreferencesState SetManagerStartsAtWindowsSignIn(bool enabled)
    {
        var preferences = LoadPreferences();
        _runRegistration.SetEnabled(enabled);
        return preferences.ToState(enabled);
    }

    public StartupPreferencesState SetApplyLastSelectedSkin(bool enabled)
    {
        var current = LoadPreferences();
        var managerStartsAtWindowsSignIn = _runRegistration.IsEnabled();
        if (enabled && !managerStartsAtWindowsSignIn)
        {
            throw new InvalidOperationException(AppLocalization.Get("请先开启“管理器随 Windows 登录启动”。"));
        }

        var updated = current with { ApplyLastSelectedSkin = enabled };
        SavePreferences(updated);
        return updated.ToState(managerStartsAtWindowsSignIn);
    }

    public void SelectTarget(bool harness) => SavePreferences(LoadPreferences() with { UseHarness = harness });

    public void RecordLastSelectedSkin(string skinId, bool harness = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(skinId);
        var current = LoadPreferences();
        SavePreferences(harness ? current with { HarnessSkinId = skinId.Trim() }
                                : current with { LastSelectedSkinId = skinId.Trim() });
    }

    public void SetHarnessTransparency(int? transparency) =>
        SavePreferences(LoadPreferences() with { HarnessTransparency = transparency });

    public SkinAppearance ReadSkinAppearance(string skinId, bool harness = false)
    {
        var current = LoadPreferences();
        var choices = harness ? current.HarnessAppearances : current.SkinAppearances;
        return choices?.GetValueOrDefault(skinId.ToLowerInvariant()) switch
        {
            "light" => SkinAppearance.Light,
            "dark" => SkinAppearance.Dark,
            _ => SkinAppearance.System
        };
    }

    public void SetSkinAppearance(string skinId, SkinAppearance appearance, bool harness = false)
    {
        var current = LoadPreferences();
        var choices = (harness ? current.HarnessAppearances : current.SkinAppearances)
            ?? new Dictionary<string, string>(StringComparer.Ordinal);
        var id = skinId.ToLowerInvariant();
        if (appearance == SkinAppearance.System)
        {
            choices.Remove(id);
        }
        else
        {
            choices[id] = appearance.ToString().ToLowerInvariant();
        }

        SavePreferences(harness ? current with { HarnessAppearances = choices.Count == 0 ? null : choices }
                                : current with { SkinAppearances = choices.Count == 0 ? null : choices });
    }

    public VideoSound ReadVideoSound(bool harness = false)
    {
        var current = LoadPreferences();
        var sound = (harness ? current.HarnessSound : current.VideoSound) ?? new VideoSound();
        if (sound.Volume is < 0 or > 100)
            throw new InvalidDataException(AppLocalization.Get("皮肤音量必须在 0 到 100 之间。"));
        return sound;
    }

    public void SetVideoSound(VideoSound sound, bool harness = false)
    {
        var current = LoadPreferences();
        SavePreferences(harness ? current with { HarnessSound = sound } : current with { VideoSound = sound });
    }

    public bool ReadSkipWallpaperWarning() => LoadPreferences().SkipWallpaperWarning;

    public void SetSkipWallpaperWarning(bool skip) => SavePreferences(LoadPreferences() with { SkipWallpaperWarning = skip });

    private StoredStartupPreferences LoadPreferences()
    {
        if (!File.Exists(_preferencesPath))
        {
            return new StoredStartupPreferences();
        }

        var content = File.ReadAllText(_preferencesPath);
        return JsonSerializer.Deserialize<StoredStartupPreferences>(content)
            ?? throw new InvalidDataException(AppLocalization.Get("开机启动设置文件为空或格式无效。"));
    }

    private void SavePreferences(StoredStartupPreferences preferences)
    {
        var directory = Path.GetDirectoryName(_preferencesPath);
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new InvalidOperationException(AppLocalization.Get("开机启动设置路径无效。"));
        }

        Directory.CreateDirectory(directory);
        var temporaryPath = _preferencesPath + ".tmp";
        try
        {
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(preferences, JsonOptions));
            File.Move(temporaryPath, _preferencesPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private sealed record StoredStartupPreferences(
        bool ApplyLastSelectedSkin = false,
        string? LastSelectedSkinId = null,
        Dictionary<string, string>? SkinAppearances = null,
        VideoSound? VideoSound = null,
        bool SkipWallpaperWarning = false,
        bool UseHarness = false,
        string? HarnessSkinId = null,
        Dictionary<string, string>? HarnessAppearances = null,
        VideoSound? HarnessSound = null,
        int? HarnessTransparency = null)
    {
        public StartupPreferencesState ToState(bool startsOnSignIn) =>
            new(startsOnSignIn, ApplyLastSelectedSkin, LastSelectedSkinId, UseHarness, HarnessSkinId, HarnessTransparency);
    }

    private sealed class DisabledStartupRunRegistration : IStartupRunRegistration
    {
        public bool IsEnabled() => false;

        public void SetEnabled(bool enabled)
        {
            if (enabled)
            {
                throw new InvalidOperationException(AppLocalization.Get("此预览窗口不会写入 Windows 开机启动设置。"));
            }
        }
    }
}

public sealed class WindowsCurrentUserRunRegistration : IStartupRunRegistration
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "SkinManager";
    private readonly Func<string?> _executablePathProvider;

    public WindowsCurrentUserRunRegistration(Func<string?> executablePathProvider)
    {
        ArgumentNullException.ThrowIfNull(executablePathProvider);
        _executablePathProvider = executablePathProvider;
    }

    public bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
        return key?.GetValue(ValueName) is string command && !string.IsNullOrWhiteSpace(command);
    }

    public void SetEnabled(bool enabled)
    {
        if (!OperatingSystem.IsWindows())
        {
                throw new PlatformNotSupportedException(AppLocalization.Get("Windows 登录自启仅适用于 Windows。"));
        }

        if (!enabled)
        {
            using var existingKey = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            existingKey?.DeleteValue(ValueName, throwOnMissingValue: false);
            return;
        }

        var executablePath = _executablePathProvider();
        if (string.IsNullOrWhiteSpace(executablePath) ||
            !string.Equals(Path.GetFileNameWithoutExtension(executablePath), "SkinManager", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(AppLocalization.Get("只能从 SkinManager.exe 开启 Windows 登录自启；当前进程不是管理器程序。"));
        }

        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true)
            ?? throw new InvalidOperationException(AppLocalization.Get("无法打开当前用户的 Windows 登录自启项。"));
        key.SetValue(ValueName, BuildCommandLine(executablePath), RegistryValueKind.String);
    }

    internal static string BuildCommandLine(string executablePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        var fullPath = Path.GetFullPath(executablePath);
        if (fullPath.Contains('"', StringComparison.Ordinal))
        {
            throw new ArgumentException(AppLocalization.Get("可执行文件路径包含无效引号。"), nameof(executablePath));
        }

        return $"\"{fullPath}\" --autostart";
    }
}
