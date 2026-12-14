using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace SkinManager.Desktop;

internal partial class WallpaperImportWindow
{
    private readonly string _renderCache = Path.Combine(Path.GetTempPath(), $"SkinManager-Render-{Guid.NewGuid():N}");
    private WallpaperRenderEngine _shownEngine;

    private static void RestoreComposition(ProjectRow row, WallpaperComposition prior)
    {
        row.Engine = prior.Engine;
        row.SceneSource = prior.SceneSource;
        row.HiddenLayers = prior.HiddenLayers;
        row.Motion = prior.Video;
        row.Warmup = (prior.WarmupMs / 1000d).ToString("0.###", CultureInfo.InvariantCulture);
        var clip = prior.Clip;
        row.Offset = clip.StartSeconds.ToString("0.######", CultureInfo.InvariantCulture);
        if (prior.Video) row.Seconds = clip.DurationSeconds.ToString("0.######", CultureInfo.InvariantCulture);
        row.CanvasIndex = Math.Max(0, Array.IndexOf(Sizes, (clip.MaxWidth, clip.MaxHeight)));
        row.RateIndex = Math.Max(0, Array.IndexOf(Rates, clip.FrameRate));
        row.IncludeAudio = clip.IncludeAudio;
        row.SeparateAudio = clip.SeparateAudio;
        row.AudioPath = clip.AudioPath;
    }

    private void BindComposition(ProjectRow row)
    {
        _binding = true;
        try
        {
            ProjectOptions.Visibility = row.IsProject ? Visibility.Visible : Visibility.Collapsed;
            ModePicker.SelectedIndex = row.Compose ? 0 : 1;
            EnginePanel.Visibility = OutputPanel.Visibility = ComposeControls.Visibility =
                row.Compose ? Visibility.Visible : Visibility.Collapsed;
            AssetPanel.Visibility = row.Compose ? Visibility.Collapsed : Visibility.Visible;
            LayerPicker.Visibility = row.Compose && row.Project.Type == "scene" ? Visibility.Visible : Visibility.Collapsed;
            ComparePrevious.Visibility = row.Compose && _previousPackage?.ImageBytes is not null
                ? Visibility.Visible : Visibility.Collapsed;
            ComparePrevious.IsChecked = false;
            if (!row.Compose)
            {
                BindAudio(row);
                return;
            }
            VideoControls.Visibility = Visibility.Collapsed;
            EnginePicker.SelectedIndex = (int)row.Engine;
            OutputPicker.SelectedIndex = row.Motion ? 1 : 0;
            SourcePicker.SelectedIndex = (int)row.SceneSource;
            CanvasPicker.SelectedIndex = row.CanvasIndex;
            ComposeRate.SelectedIndex = row.RateIndex;
            OffsetInput.Text = row.Offset;
            SecondsInput.Text = row.Seconds;
            WarmupInput.Text = row.Warmup;
            TrustProject.IsChecked = row.Trusted;
            AcceptRender.IsChecked = row.Accepted;
            UpdateRenderControls(row);
        }
        finally { _binding = false; }
    }

    private void UpdateRenderControls(ProjectRow row)
    {
        var scene = row.Project.Type == "scene";
        if (scene)
        {
            if (row.HiddenLayers is null) LocalizedUiText.SetContent(LayerPicker, "选择图层…");
            else LocalizedUiText.SetContent(LayerPicker, "已隐藏 {0} 层…", row.HiddenLayers.Split(',').Length);
        }
        BindAudio(row);
        RenderTiming.Columns = row.Motion ? 3 : scene ? 4 : 3;
        OffsetPanel.Margin = row.Motion && scene ? new Thickness(0, 7, 7, 0) : new Thickness(0);
        SceneSourcePanel.Visibility = scene ? Visibility.Visible : Visibility.Collapsed;
        LengthPanel.Visibility = RatePanel.Visibility = row.Motion ? Visibility.Visible : Visibility.Collapsed;
        AcceptRender.Visibility = string.IsNullOrEmpty(row.Render?.Settings.Diagnostics)
            ? Visibility.Collapsed : Visibility.Visible;
        _shownEngine = row.Render?.Settings.Engine ?? WallpaperMediaService.ResolveEngine(row.Engine);
        var native = _shownEngine == WallpaperRenderEngine.Native;
        var available = native ? WallpaperNativeRenderer.IsAvailable : WallpaperWebRenderer.IsAvailable;
        var text = native
            ? AppLocalization.Get("WE 离屏合成。原项目可能播放声音、联网或控制外设。")
            : AppLocalization.Get("WebWallGL 离线合成。部分字体、效果或脚本可能有差异。");
        if (!available)
            text = native ? AppLocalization.Get("请启动 Wallpaper Engine 并确认已安装原生捕获组件。")
                          : WallpaperWebRenderer.UnavailableReason!;
        if (row.Motion && !WallpaperMediaService.CanTranscode)
        {
            available = false;
            text = AppLocalization.Get("需要 FFmpeg 和 FFprobe。请将它们放在程序目录或加入 PATH 后重启。");
        }
        if (available && row.Motion && double.TryParse(row.Seconds, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
            && seconds is > 0 and <= 600)
            text += " " + AppLocalization.Format("片段循环 · 预计上限约 {0:0.#} MiB",
                WallpaperMediaService.MaxBitRate(seconds) * (seconds + 1) / 8 / 1048576);
        RenderNotice.Text = text;
        RenderNotice.ToolTip = text;
        ComposeButton.IsEnabled = available && row.Trusted;
    }

    private async void ModePicker_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_binding || Selected is not { IsProject: true } row) return;
        row.Compose = ModePicker.SelectedIndex == 0;
        DiscardRender(row);
        row.Marked = false;
        row.Failure = row.Issue = null;
        if (!row.Compose && row.Asset is null)
        {
            var media = row.Assets.Where(asset => !asset.IsCover).ToArray();
            if (media.Length == 1)
            {
                await SelectAssetAsync(row, media[0]);
                return;
            }
        }
        row.Refresh();
        await ShowAssetAsync(row);
    }

    private void ComposeTime_Changed(object sender, TextChangedEventArgs e) => ChangeRenderSettings(sender);
    private void ComposeOption_Changed(object sender, SelectionChangedEventArgs e) => ChangeRenderSettings(sender);

    private async void ChangeRenderSettings(object sender)
    {
        if (_binding || Selected is not { Compose: true } row) return;
        row.Engine = (WallpaperRenderEngine)EnginePicker.SelectedIndex;
        if (row.SceneSource != (WallpaperSceneSource)SourcePicker.SelectedIndex) row.HiddenLayers = null;
        row.SceneSource = (WallpaperSceneSource)SourcePicker.SelectedIndex;
        row.Motion = OutputPicker.SelectedIndex == 1;
        row.CanvasIndex = CanvasPicker.SelectedIndex;
        row.RateIndex = ComposeRate.SelectedIndex;
        row.Offset = OffsetInput.Text;
        row.Seconds = SecondsInput.Text;
        row.Warmup = WarmupInput.Text;
        var reset = row.Render is not null || ComparePrevious.IsChecked == true;
        if (reset) StopPreview();
        ComparePrevious.IsChecked = false;
        DiscardRender(row);
        row.Failure = row.Issue = null;
        row.Refresh();
        UpdateNotice(row);
        UpdateRenderControls(row);
        UpdateCommands();
        if (reset) await ShowCompositionAsync(row);
    }

    private static void DiscardRender(ProjectRow row)
    {
        if (row.Render is null) return;
        File.Delete(row.Render.Path);
        if (row.Render.SoundtrackHash is not null)
            File.Delete(row.Render.Path + SkinDraft.VideoAudioSuffix);
        row.Render = null;
        row.Marked = row.Accepted = false;
    }

    private void TrustProject_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { Compose: true } row) return;
        row.Trusted = TrustProject.IsChecked == true;
        UpdateRenderControls(row);
    }

    private void AcceptRender_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { Compose: true } row) return;
        row.Accepted = AcceptRender.IsChecked == true;
        if (!row.CanImport) row.Marked = false;
        row.Refresh();
        UpdateCommands();
    }

    private async void ComparePrevious_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { Compose: true } row) return;
        StopPreview();
        await ShowCompositionAsync(row);
    }

    private async Task ShowCompositionAsync(ProjectRow row)
    {
        UpdateCommands();
        var old = ComparePrevious.IsChecked == true;
        var result = row.Render;
        if (result == null && !old)
        {
            await ShowProjectPreviewAsync(row);
            return;
        }

        _preview = new CancellationTokenSource();
        var token = _preview.Token;
        try
        {
            string file;
            if (old)
            {
                Directory.CreateDirectory(_renderCache);
                file = Path.Combine(_renderCache, "previous" + Path.GetExtension(_previousPackage!.ImagePath));
                if (!File.Exists(file)) File.WriteAllBytes(file, _previousPackage.ImageBytes!);
                MediaLine.Text = AppLocalization.Get("原背景");
            }
            else
            {
                file = result!.Path;
                var settings = result.Settings;
                var clip = settings.Clip;
                var summary = WallpaperMediaService.EngineVersion(settings);
                if (row.Project.Type == "scene")
                    summary += " · " + AppLocalization.Get(settings.SceneSource == WallpaperSceneSource.Package ? "PKG 文件" : "散装目录");
                if (settings.Video)
                    summary += " · " + AppLocalization.Format("采集 {0} 帧 / 输出 {1} 帧", result.Samples, result.OutputFrames);
                var size = new FileInfo(file).Length;
                if (clip.SeparateAudio)
                {
                    summary += " · " + AppLocalization.Get("整曲独立循环");
                    size += new FileInfo(file + SkinDraft.VideoAudioSuffix).Length;
                }
                MediaLine.Text = MediaInfo(summary, size, clip.MaxWidth, clip.MaxHeight, clip.DurationSeconds);
            }
            if (WallpaperConverter.IsVideo(file))
                await StartVideoAsync(file, token);
            else
            {
                var picture = await Task.Run(() =>
                {
                    var bytes = File.ReadAllBytes(file);
                    var (width, height) = PreviewImageCropper.ReadDimensions(bytes);
                    var scale = Math.Min(1, 1440d / Math.Max(width, height));
                    return PreviewImageCropper.CreateThumbnail(bytes, width, height, scale, scale, .5, .5);
                }, token);
                if (!token.IsCancellationRequested) Still.Source = picture;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (IsInputError(error) || error is InvalidOperationException or FormatException)
        {
            if (token.IsCancellationRequested) return;
            Video.Visibility = Visibility.Collapsed;
            PreviewHint.Text = AppLocalization.Format("无法预览素材。{0}", error.Message);
        }
    }

    private async void Compose_Click(object sender, RoutedEventArgs e) => await RenderSelectedAsync();

    private async void LayerPicker_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy || Selected is not { Compose: true } row) return;
        using var job = new CancellationTokenSource();
        SetBusy(job);
        try
        {
            var layers = await Task.Run(() => WallpaperSceneEntry.ReadLayers(row.Project, row.SceneSource, job.Token), job.Token);
            job.Token.ThrowIfCancellationRequested();
            var picker = new WallpaperLayersWindow(layers, row.HiddenLayers) { Owner = this };
            if (picker.ShowDialog() != true || picker.Selection == row.HiddenLayers) return;
            row.HiddenLayers = picker.Selection;
            ChangeRenderSettings(LayerPicker);
            LocalizedUiText.SetText(StatusMessage, "图层选择已更新，合成后可查看效果。");
        }
        catch (OperationCanceledException) when (job.IsCancellationRequested)
        {
            LocalizedUiText.SetText(StatusMessage, "已取消扫描。");
        }
        catch (Exception error) when (IsInputError(error))
        {
            LocalizedUiText.SetRawText(StatusMessage, error.Message);
        }
        finally { SetBusy(null); }
    }

    internal async Task RenderSelectedAsync()
    {
        if (IsBusy || Selected is not { Compose: true, Trusted: true } row || !ComposeButton.IsEnabled) return;
        if (HighLoad(row.CanvasIndex, row.Motion ? row.RateIndex : 0) && !ConfirmHighLoad()) return;
        using var job = new CancellationTokenSource();
        SetBusy(job);
        StopPreview();
        var engine = _shownEngine;
        Progress.IsIndeterminate = false;
        LocalizedUiText.SetText(StatusMessage, "正在使用 {0} 合成…", WallpaperMediaService.EngineName(engine));
        try
        {
            if (!double.TryParse(row.Offset, NumberStyles.Float, CultureInfo.InvariantCulture, out var offset) ||
                !double.TryParse(row.Warmup, NumberStyles.Float, CultureInfo.InvariantCulture, out var warmup) ||
                !double.IsFinite(warmup) || warmup is < .4 or > 30)
                throw new InvalidDataException(AppLocalization.Get("请检查开始时间，预热时间应在 0.4 至 30 秒之间。"));
            double seconds = 0;
            if (row.Motion && !double.TryParse(row.Seconds, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds))
                throw new InvalidDataException(AppLocalization.Get("请检查截取区间、分辨率和帧率。"));
            var (w, h) = Sizes[row.CanvasIndex];
            var audio = row.Motion && row.IncludeAudio;
            var clip = new WallpaperVideoOptions(offset, seconds, w, h, row.Motion ? Rates[row.RateIndex] : 30,
                audio, audio ? row.AudioPath : null, audio && row.SeparateAudio);
            var request = new WallpaperComposition(engine, row.SceneSource, row.Motion, clip, (int)Math.Round(warmup * 1000),
                HiddenLayers: row.HiddenLayers);
            var progress = new Progress<double>(n => { if (job == _operation) Progress.Value = n; });
            var result = await WallpaperMediaService.RenderAsync(row.Project, request, _renderCache, progress, job.Token);
            job.Token.ThrowIfCancellationRequested();
            DiscardRender(row);
            row.Render = result;
            row.Failure = row.Issue = null;
            LocalizedUiText.SetText(StatusMessage, "合成完成，请检查画面后导入。");
        }
        catch (OperationCanceledException) when (job.IsCancellationRequested)
        {
            LocalizedUiText.SetText(StatusMessage, "已取消合成。");
        }
        catch (Exception error) when (IsInputError(error) || error is InvalidOperationException or FormatException)
        {
            row.Failure = error.Message;
            LocalizedUiText.SetRawText(StatusMessage, error.Message);
        }
        finally
        {
            row.Refresh();
            SetBusy(null);
            await ShowAssetAsync(row);
        }
    }
}
