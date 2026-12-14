namespace SkinManager.Core;

public sealed record WallpaperAsset(string Name, string FilePath, string? Entry = null, bool IsCover = false);

public sealed record WallpaperVideoOptions(double StartSeconds, double DurationSeconds,
    int MaxWidth = 1920, int MaxHeight = 1080, int FrameRate = 30,
    bool IncludeAudio = false, string? AudioPath = null)
{
    internal bool HasValidAudioSource => AudioPath is null || IncludeAudio && WallpaperScanner.IsLocalPath(AudioPath);

    public bool IsSoundtrackAvailable() => AudioPath != null && HasValidAudioSource &&
        WallpaperScanner.ExistsWithoutLinks(Path.GetFullPath(AudioPath), directory: false);
}
