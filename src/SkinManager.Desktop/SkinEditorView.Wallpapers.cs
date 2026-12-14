using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using SkinManager.Core;

namespace SkinManager.Desktop;

public partial class SkinEditorView
{
    private void UpdateWallpaperSource(string? backgroundPath)
    {
        var source = WallpaperSource;
        if (source?.Project is not { } project)
        {
            WallpaperSourcePanel.Visibility = Visibility.Collapsed;
            return;
        }

        var type = AppLocalization.Get(project.Type switch
        {
            "video" => "视频",
            "scene" => "场景",
            "web" => "网页",
            _ => "未知"
        });
        var mode = AppLocalization.Get(source.ConversionMode switch
        {
            "transcode" => "视频转码",
            "static" => "静态提取",
            "web" => "网页素材",
            "cover" => "壁纸封面",
            "compose-image" => "合成静帧",
            "compose-video" => "合成视频",
            _ => "原始媒体"
        });
        var media = backgroundPath is null ? AppLocalization.Get("无背景图") :
            Path.GetExtension(backgroundPath).TrimStart('.').ToUpperInvariant();
        WallpaperSourcePanel.Visibility = Visibility.Visible;
        WallpaperSourceInfo.Text = $"{type} · {mode} · {media}";
        if (source.Composition is { } settings)
            WallpaperSourceInfo.Text += $" · {WallpaperMediaService.EngineVersion(settings)}";
        WallpaperSourceTitle.Text = project.WorkshopId is { } workshopId
            ? AppLocalization.Format("工坊 ID {0}", workshopId) + " · " + project.Title
            : project.Title;
        WallpaperSourceTitle.ToolTip = project.ProjectPath;
    }

    private void OpenWallpaperSourceButton_Click(object sender, RoutedEventArgs e)
    {
        var directory = Path.GetDirectoryName(WallpaperSource!.Project!.ProjectPath)!;
        if (!Directory.Exists(directory))
        {
            SetValidationError(AppLocalization.Get("原始壁纸文件夹已移除。已保存的背景仍可使用。"));
            return;
        }

        try
        {
            using var explorer = Process.Start(new ProcessStartInfo(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
            {
                UseShellExecute = false, ArgumentList = { directory }
            });
        }
        catch (Win32Exception error)
        {
            SetValidationError(error.Message);
        }
    }

    private void ReconvertWallpaperButton_Click(object sender, RoutedEventArgs e) =>
        ReconvertRequested?.Invoke(this, EventArgs.Empty);

    internal void ApplyWallpaper(WallpaperImportResult result)
    {
        CancelColorPickerSession();
        EndBackgroundFocusGesture();
        var before = CaptureSnapshot();
        try
        {
            WallpaperConverter.ReplaceBackground(Draft, result.Draft.BuildPackage());
            _ = Draft.BuildPackage();
        }
        catch
        {
            Draft.RestoreManifest(before.Manifest);
            PruneDraftResources();
            throw;
        }

        WallpaperSource = result.Source with { SkinId = WallpaperSource!.SkinId };
        FinishBackgroundChange(before);
    }
}
