using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using SkinManager.Core;

namespace SkinManager.Desktop;

internal partial class WallpaperImportWindow
{
    private readonly string _videoProfile;
    private readonly SemaphoreSlim _imageGate = new(1);
    private CancellationTokenSource? _preview;
    private Task<CoreWebView2>? _videoReady;
    private string? _playerAddress;
    private int _videoId;
    private bool _closed;

    private void StopPreview()
    {
        _preview?.Cancel();
        _preview?.Dispose();
        _preview = null;
        _videoId++;
        Still.Source = null;
        MediaLine.Text = "";
        PreviewHint.Text = "";
        if (Video.Visibility != Visibility.Collapsed)
        {
            Video.Visibility = Visibility.Collapsed;
            Video.CoreWebView2?.Navigate("about:blank");
        }
    }

    private void DisposePreview()
    {
        _closed = true;
        StopPreview();
        Video.Dispose();
        if (Directory.Exists(_renderCache)) Directory.Delete(_renderCache, true);
    }

    private void UpdateNotice(ProjectRow row)
    {
        string text;
        if (row.Failure is not null || row.Issue is not null)
            text = row.Failure ?? row.Issue!;
        else if (row.Compose)
            text = row.Render?.Settings.Diagnostics ?? "";
        else if (row.Asset is null)
            text = AppLocalization.Get("找到多个候选素材，请先选择要使用的背景。");
        else if (row.Asset.IsCover)
            text = AppLocalization.Get("将使用封面创建皮肤，封面可能已裁切或缩小。");
        else if (row.Project.Type == "scene")
            text = AppLocalization.Get("仅提取选中的静态素材，不包含其他图层、特效或脚本。");
        else if (row.Project.Type == "web")
            text = AppLocalization.Get("仅导入选中的本地素材，网页和脚本不会运行。");
        else
            text = "";
        if (row.Imported && _initial is null)
            text = string.Join(" ", new[] { AppLocalization.Get("覆盖导入会替换原皮肤的背景和样式，保留 ID 和分类。"), text }).TrimEnd();
        Notice.Text = text;
        Notice.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Notice.SetResourceReference(ForegroundProperty, row.Failed ? "ErrorText" : "SecondaryText");
    }

    private async Task ShowAssetAsync(ProjectRow row)
    {
        StopPreview();
        UpdateNotice(row);
        BindComposition(row);
        if (row.Compose)
        {
            await ShowCompositionAsync(row);
            return;
        }
        AssetHint.Visibility = row.Asset is null ? Visibility.Visible : Visibility.Collapsed;
        VideoControls.Visibility = row.IsVideo ? Visibility.Visible : Visibility.Collapsed;
        if (row.IsVideo)
        {
            _binding = true;
            Transcode.IsChecked = row.Compress;
            Transcode.IsEnabled = !row.Required && (WallpaperMediaService.CanTranscode || row.Compress);
            Transcode.ToolTip = WallpaperMediaService.CanTranscode ? null :
                AppLocalization.Get("需要 FFmpeg 和 FFprobe。请将它们放在程序目录或加入 PATH 后重启。");
            ToolTipService.SetShowOnDisabled(Transcode, true);
            Resolution.SelectedIndex = row.SizeIndex;
            FrameRate.SelectedIndex = row.FpsIndex;
            StartInput.Text = row.Start;
            EndInput.Text = row.End;
            _binding = false;
            UpdateClip(row);
        }
        UpdateCommands();
        var asset = row.Asset ?? row.Assets.FirstOrDefault(a => a.IsCover);
        await ShowLocalMediaAsync(row, asset, false);
    }

    private Task ShowProjectPreviewAsync(ProjectRow row)
    {
        var path = WallpaperScanner.GetSafePreviewPath(row.Project);
        if (path is null)
        {
            foreach (var name in new[] { "preview.gif", "preview.mp4", "preview.webm", "preview.jpg", "preview.jpeg", "preview.png", "preview.webp" })
                if ((path = WallpaperScanner.GetSafeAssetPath(row.Project, name)) is not null) break;
        }
        return ShowLocalMediaAsync(row,
            path is null ? null : new WallpaperAsset(Path.GetFileName(path), path, IsCover: true), true);
    }

    private async Task ShowLocalMediaAsync(ProjectRow row, WallpaperAsset? asset, bool projectPreview)
    {
        if (asset is null)
        {
            PreviewHint.Text = AppLocalization.Get(projectPreview
                ? "项目未提供本地预览。可点击“合成并预览”查看实际画面。" : "暂无可预览的素材");
            return;
        }

        _preview = new CancellationTokenSource();
        var token = _preview.Token;
        PreviewHint.Text = AppLocalization.Get("正在加载预览…");
        try
        {
            var path = WallpaperConverter.CheckedPath(row.Project, asset.FilePath);
            var title = projectPreview ? AppLocalization.Get("原项目预览 · 未合成") :
                asset.IsCover ? AppLocalization.Get("项目封面") : asset.Name;
            var animatedImage = projectPreview && Path.GetExtension(path).ToLowerInvariant() is ".gif" or ".webp";
            if (WallpaperConverter.IsVideo(path) || animatedImage)
            {
                MediaLine.Text = MediaInfo(title, new FileInfo(path).Length);
                await StartVideoAsync(path, token, animatedImage);
                return;
            }
            await _imageGate.WaitAsync(token);
            try
            {
                var (bitmap, detail) = await Task.Run(() =>
                {
                    var bytes = WallpaperMediaService.ReadImage(asset);
                    var (w, h) = PreviewImageCropper.ReadDimensions(bytes);
                    var scale = Math.Min(1, 1440d / Math.Max(w, h));
                    var preview = PreviewImageCropper.CreateThumbnail(bytes, w, h, scale, scale, .5, .5);
                    return (preview, MediaInfo(title, bytes.Length, w, h));
                }, token);
                if (token.IsCancellationRequested) return;
                Still.Source = bitmap;
                MediaLine.Text = detail;
                PreviewHint.Text = "";
            }
            finally { _imageGate.Release(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (IsInputError(error) || error is InvalidOperationException or COMException or FormatException)
        {
            if (token.IsCancellationRequested) return;
            Video.Visibility = Visibility.Collapsed;
            PreviewHint.Text = AppLocalization.Format("无法预览素材。{0}", error.Message);
        }
    }

    private static string MediaInfo(string name, long length, int width = 0, int height = 0, double seconds = 0)
    {
        var size = length >= 1024 * 1024 ? $"{length / 1048576d:0.##} MiB" : $"{length / 1024d:0.#} KiB";
        var dimensions = width > 0 ? $"{width} × {height}  ·  " : "";
        var duration = seconds > 0 ? $"{seconds:0.##} s  ·  " : "";
        return $"{dimensions}{duration}{size}  ·  {name}";
    }

    private async Task<CoreWebView2> CreateVideoAsync()
    {
        var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: _videoProfile);
        if (_closed) throw new ObjectDisposedException(nameof(WallpaperImportWindow));
        await Video.EnsureCoreWebView2Async(environment);
        if (_closed) throw new ObjectDisposedException(nameof(WallpaperImportWindow));
        var core = Video.CoreWebView2;
        // The fixed player starts muted. Its volume control can unmute this preview only.
        core.IsMuted = false;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.NavigationStarting += (_, e) => e.Cancel = e.Uri != "about:blank" && e.Uri != _playerAddress;
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.DownloadStarting += (_, e) => e.Cancel = true;
        core.WebMessageReceived += VideoMessage;
        return core;
    }

    private async Task StartVideoAsync(string path, CancellationToken token, bool animatedImage = false)
    {
        // Do not expose a previous frame while navigating, especially after opting out of a rating.
        Video.Visibility = Visibility.Hidden;
        var core = await (_videoReady ??= CreateVideoAsync());
        token.ThrowIfCancellationRequested();
        core.SetVirtualHostNameToFolderMapping("wallpaper-media.invalid", Path.GetDirectoryName(path)!,
            CoreWebView2HostResourceAccessKind.DenyCors);
        var url = $"https://wallpaper-media.invalid/{Uri.EscapeDataString(Path.GetFileName(path))}?v={Guid.NewGuid():N}";
        // Only this fixed player document is navigated. The project supplies media, never markup or script.
        var player = animatedImage ? $$"""
            <!doctype html><html>
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src https://wallpaper-media.invalid; style-src 'unsafe-inline'; script-src 'unsafe-inline'">
            <style>html,body,img{width:100%;height:100%;margin:0;display:block;background:#101112;object-fit:contain}</style>
            <img src="{{url}}" onload="chrome.webview.postMessage({id: {{_videoId}} })"
                 onerror="chrome.webview.postMessage({id: {{_videoId}},error:true})"></html>
            """ : $$"""
            <!doctype html><html>
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; media-src https://wallpaper-media.invalid; style-src 'unsafe-inline'; script-src 'unsafe-inline'">
            <style>html,body,video{width:100%;height:100%;margin:0;display:block;background:#101112;object-fit:contain}</style>
            <video muted autoplay playsinline controls disablepictureinpicture controlslist="nodownload nofullscreen noremoteplayback"></video>
            <script>
              const video = document.querySelector('video'), id = {{_videoId}};
              chrome.webview.postMessage({ id, playerReady:true });
              let start = 0, end = Infinity;
              video.onloadedmetadata = () => chrome.webview.postMessage({
                id, width: video.videoWidth, height: video.videoHeight, duration: Number.isFinite(video.duration) ? video.duration : 0
              });
              video.onerror = () => chrome.webview.postMessage({ id, error:true });
              chrome.webview.addEventListener('message', e => {
                if (e.data.id !== id) return;
                start = e.data.start; end = e.data.end ?? Infinity;
                if (video.currentTime < start || video.currentTime >= end) video.currentTime = start;
              });
              video.ontimeupdate = () => {
                if (video.currentTime >= end || video.currentTime + 0.05 < start) video.currentTime = start;
              };
              video.onended = () => { video.currentTime = start; video.play(); };
              video.src = {{JsonSerializer.Serialize(url)}};
            </script></html>
            """;
        _playerAddress = "data:text/html;charset=utf-8;base64," + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(player));
        core.Navigate(_playerAddress);
    }

    private async void VideoMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        using var message = JsonDocument.Parse(e.WebMessageAsJson);
        var data = message.RootElement;
        if (data.GetProperty("id").GetInt32() != _videoId) return;
        if (!data.TryGetProperty("error", out _))
        {
            Video.Visibility = Visibility.Visible;
            PreviewHint.Text = "";
            if (data.TryGetProperty("playerReady", out _)) return;
        }
        if (Selected?.Compose == true)
        {
            if (data.TryGetProperty("error", out _))
            {
                Video.Visibility = Visibility.Collapsed;
                PreviewHint.Text = AppLocalization.Get(Selected.Render is null && ComparePrevious.IsChecked != true
                    ? "无法显示项目预览，可合成后查看实际画面。" : "合成视频无法播放，请检查预览环境。");
            }
            return;
        }
        if (Selected is not { IsVideo: true, Asset: { } asset } row) return;
        var token = _preview!.Token;
        try
        {
            WallpaperVideoInfo info;
            if (data.TryGetProperty("error", out _))
            {
                Video.Visibility = Visibility.Collapsed;
                PreviewHint.Text = AppLocalization.Get("此编码无法在预览中播放。可尝试转码后查看。");
                if (!WallpaperMediaService.CanTranscode) return;
                info = await WallpaperMediaService.ProbeAsync(WallpaperConverter.CheckedPath(row.Project, asset.FilePath), token);
                if (token.IsCancellationRequested) return;
            }
            else
            {
                info = new WallpaperVideoInfo(data.GetProperty("duration").GetDouble(), data.GetProperty("width").GetInt32(),
                    data.GetProperty("height").GetInt32());
            }

            MediaLine.Text = MediaInfo(asset.Name, new FileInfo(asset.FilePath).Length, info.Width, info.Height, info.DurationSeconds);
            if (row.Duration == 0 && info.DurationSeconds is > 0 and < 20 && row.End == "20")
                EndInput.Text = info.DurationSeconds.ToString("0.######", CultureInfo.InvariantCulture);
            row.Duration = info.DurationSeconds;
            UpdateClip(row);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (IsInputError(error))
        {
            if (!token.IsCancellationRequested) PreviewHint.Text = error.Message;
        }
    }

    private void Transcode_Click(object sender, RoutedEventArgs e)
    {
        var row = Selected!;
        row.Compress = Transcode.IsChecked == true;
        if (!WallpaperMediaService.CanTranscode) Transcode.IsEnabled = false;
        row.Refresh();
        UpdateClip(row);
        UpdateCommands();
    }

    private void ClipTime_Changed(object sender, TextChangedEventArgs e)
    {
        if (_binding || Selected is not { IsVideo: true } row) return;
        row.Start = StartInput.Text;
        row.End = EndInput.Text;
        UpdateClip(row);
    }

    private void VideoSetting_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_binding || Selected is not { IsVideo: true } row) return;
        row.SizeIndex = Resolution.SelectedIndex;
        row.FpsIndex = FrameRate.SelectedIndex;
    }

    private static WallpaperVideoOptions? ReadClip(ProjectRow row)
    {
        if (!row.Compress) return null;
        if (!double.TryParse(row.Start, NumberStyles.Float, CultureInfo.InvariantCulture, out var start) ||
            !double.TryParse(row.End, NumberStyles.Float, CultureInfo.InvariantCulture, out var end) ||
            !double.IsFinite(start) || !double.IsFinite(end) || start < 0 || start >= end ||
            row.Duration > 0 && end > row.Duration + .001)
            throw new InvalidDataException(AppLocalization.Get("请在视频时长内设置有效的开始和结束时间。"));
        var (w, h) = Sizes[row.SizeIndex];
        return new WallpaperVideoOptions(start, end - start, w, h, Rates[row.FpsIndex],
            row.IncludeAudio, row.IncludeAudio ? row.AudioPath : null, row.IncludeAudio && row.SeparateAudio);
    }

    private void UpdateClip(ProjectRow row)
    {
        ClipSettings.Visibility = row.Compress ? Visibility.Visible : Visibility.Collapsed;
        BindAudio(row);
        if (row.Compress && !WallpaperMediaService.CanTranscode)
        {
            Estimate.Text = AppLocalization.Get("需要 FFmpeg 和 FFprobe。请将它们放在程序目录或加入 PATH 后重启。");
            return;
        }
        try
        {
            var clip = ReadClip(row);
            var start = clip?.StartSeconds ?? 0;
            var end = start + clip?.DurationSeconds;
            Estimate.Text = clip is null ? AppLocalization.Get("保留原视频与音轨，可在托盘调节音量。")
                : AppLocalization.Format("截取 {0:0.##} 秒 · MP4 · 预计上限约 {1:0.#} MiB",
                    clip.DurationSeconds, WallpaperMediaService.MaxBitRate(clip.DurationSeconds) *
                    (clip.DurationSeconds + 1) / 8 / 1048576);
            if (Video.Visibility == Visibility.Visible)
                Video.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(new { id = _videoId, start, end }));
        }
        catch (InvalidDataException error) { Estimate.Text = error.Message; }
    }
}
