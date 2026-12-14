namespace SkinManager.Core;

public sealed record WallpaperAsset(string Name, string FilePath, string? Entry = null, bool IsCover = false);

public sealed record WallpaperVideoOptions(double StartSeconds, double DurationSeconds,
    int MaxWidth = 1920, int MaxHeight = 1080, int FrameRate = 30,
    bool IncludeAudio = false, string? AudioPath = null, bool SeparateAudio = false)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool EmbedAudio => IncludeAudio && !SeparateAudio;

    internal bool HasValidAudioSource => IncludeAudio
        ? AudioPath is null || WallpaperScanner.IsLocalPath(AudioPath)
        : AudioPath is null && !SeparateAudio;

    public bool IsSoundtrackAvailable() => AudioPath != null && HasValidAudioSource &&
        WallpaperScanner.ExistsWithoutLinks(Path.GetFullPath(AudioPath), directory: false);
}
