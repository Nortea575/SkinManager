using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace SkinManager.Desktop;

internal partial class WallpaperImportWindow
{
    private static bool HighLoad(int size, int rate) => Sizes[size].Width > 1920 || Rates[rate] > 60;

    private bool ConfirmHighLoad()
    {
        try
        {
            if (_preferences.ReadSkipWallpaperWarning()) return true;
            var prompt = new WallpaperPerformanceWindow { Owner = this };
            if (prompt.ShowDialog() != true) return false;
            if (prompt.SkipNext.IsChecked == true)
                _preferences.SetSkipWallpaperWarning(true);
            return true;
        }
        catch (Exception error) when (IsInputError(error))
        {
            LocalizedUiText.SetRawText(StatusMessage, error.Message);
            return false;
        }
    }

    private void BindAudio(ProjectRow row)
    {
        AudioOptions.Visibility = (row.Compose ? row.Motion : row.IsVideo && row.Compress)
            ? Visibility.Visible : Visibility.Collapsed;
        IncludeSound.IsChecked = row.IncludeAudio;
        SeparateSound.IsChecked = row.SeparateAudio;
        SeparateSound.Visibility = row.IncludeAudio ? Visibility.Visible : Visibility.Collapsed;
        ClearMusic.Visibility = row.AudioPath is null ? Visibility.Collapsed : Visibility.Visible;
        Soundtrack.Text = !row.IncludeAudio ? AppLocalization.Get("静音")
            : row.AudioPath is null ? AppLocalization.Get("项目原声") : Path.GetFileName(row.AudioPath);
        Soundtrack.ToolTip = row.IncludeAudio ? row.AudioPath : null;
        SoundNote.Visibility = row.IncludeAudio ? Visibility.Visible : Visibility.Collapsed;
        SoundNote.Text = AppLocalization.Get(row.SeparateAudio
            ? "视频静音，皮肤另存完整音轨（最多 32 MiB）。应用后音乐独立循环，需 SkinManager 3.1.0 或更高版本。"
            : row.AudioPath is null
            ? "读取本地音轨，不录制桌面声音。脚本或随机触发的声音可能缺失。"
            : "配乐从头循环播放至片段结束，替代项目原声。");
    }

    private void SeparateSound_Click(object sender, RoutedEventArgs e)
    {
        var row = Selected!;
        row.SeparateAudio = SeparateSound.IsChecked == true;
        AudioChanged(row);
    }

    private void IncludeSound_Click(object sender, RoutedEventArgs e)
    {
        var row = Selected!;
        row.IncludeAudio = IncludeSound.IsChecked == true;
        AudioChanged(row);
    }

    private void ChooseMusic_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog
        {
            Title = AppLocalization.Get("选择配乐"),
            Filter = AppLocalization.Get("音频或视频|*.mp3;*.wav;*.ogg;*.flac;*.aac;*.m4a;*.opus;*.mp4;*.webm;*.mkv;*.mov;*.m4v;*.avi;*.wmv;*.mpg;*.mpeg;*.ogv")
        };
        if (picker.ShowDialog(this) != true) return;
        var row = Selected!;
        row.AudioPath = picker.FileName;
        row.IncludeAudio = true;
        AudioChanged(row);
    }

    private void ClearMusic_Click(object sender, RoutedEventArgs e)
    {
        var row = Selected!;
        row.AudioPath = null;
        row.IncludeAudio = true;
        AudioChanged(row);
    }

    private void AudioChanged(ProjectRow row)
    {
        if (row.Compose) ChangeRenderSettings(IncludeSound);
        else
        {
            row.Failure = null;
            row.Refresh();
            UpdateNotice(row);
            UpdateClip(row);
        }
    }
}
