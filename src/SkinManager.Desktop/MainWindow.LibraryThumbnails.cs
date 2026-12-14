using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SkinManager.Core;

namespace SkinManager.Desktop;

public partial class MainWindow
{
    private readonly SemaphoreSlim _thumbnailDecodeGate = new(1);
    private SkinCard[] _thumbnailTargets = [];
    private CancellationTokenSource? _thumbnailBatch;
    private DispatcherOperation? _queuedThumbnailUpdate;

    private void SkinListViewportChanged(object sender, ScrollChangedEventArgs e) =>
        QueueLibraryThumbnailLoading();

    private void QueueLibraryThumbnailLoading()
    {
        if (!_windowClosed && SkinList is { IsVisible: true } && !_isBusy && !_isEditing && _queuedThumbnailUpdate is null)
        {
            _queuedThumbnailUpdate = Dispatcher.BeginInvoke(new Action(StartVisibleLibraryThumbnails), DispatcherPriority.Background);
        }
    }

    private void StopLibraryThumbnailLoading()
    {
        _queuedThumbnailUpdate?.Abort();
        _queuedThumbnailUpdate = null;
        _thumbnailBatch?.Cancel();
        _thumbnailBatch = null;
        _thumbnailTargets = [];
    }

    private void StartVisibleLibraryThumbnails()
    {
        _queuedThumbnailUpdate = null;
        if (_windowClosed || !SkinList.IsVisible || _isBusy || _isEditing ||
            FindVisualChildren<ScrollContentPresenter>(SkinList).FirstOrDefault() is not { } viewport)
        {
            return;
        }

        var viewportBounds = new Rect(viewport.RenderSize);
        var visibleCards = FindVisualChildren<ListBoxItem>(viewport)
            .Where(item => item.IsVisible && item.IsArrangeValid &&
                           item.TransformToAncestor(viewport).TransformBounds(new Rect(item.RenderSize)).IntersectsWith(viewportBounds))
            .Select(item => item.DataContext)
            .OfType<SkinCard>()
            .Where(card => !card.ThumbnailSettled && card.Entry.BackgroundImagePath is not null)
            .ToArray();
        if (_thumbnailTargets.Where(card => !card.ThumbnailSettled).SequenceEqual(visibleCards))
        {
            return;
        }

        StopLibraryThumbnailLoading();
        if (visibleCards.Length > 0)
        {
            _thumbnailTargets = visibleCards;
            var cancellation = new CancellationTokenSource();
            _thumbnailBatch = cancellation;
            _ = LoadLibraryThumbnailsAsync(visibleCards, VisualTreeHelper.GetDpi(SkinList), cancellation);
        }
    }

    private async Task LoadLibraryThumbnailsAsync(SkinCard[] cards, DpiScale dpi, CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        try
        {
            await _thumbnailDecodeGate.WaitAsync(token);
            try
            {
                foreach (var card in cards)
                {
                    try
                    {
                        var thumbnail = await Task.Run(() => card.ReadThumbnail(
                            _store, SkinThumbnailWidth, SkinThumbnailHeight, dpi, token), token);
                        token.ThrowIfCancellationRequested();
                        card.CompleteThumbnail(thumbnail);
                    }
                    catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException
                                                        or NotSupportedException or ArgumentException or FormatException or InvalidOperationException)
                    {
                        token.ThrowIfCancellationRequested();
                        card.CompleteThumbnail(null);
                        _imageReadWarning = true;
                        UpdateLibraryWarning();
                    }
                }
            }
            finally
            {
                _thumbnailDecodeGate.Release();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(_thumbnailBatch, cancellation))
            {
                _thumbnailBatch = null;
                _thumbnailTargets = [];
            }

            cancellation.Dispose();
        }
    }

    internal sealed class SkinCard(SkinCatalogEntry entry, SkinSource? source) : INotifyPropertyChanged
    {
        public SkinCatalogEntry Entry { get; } = entry;
        public SkinSourceKind Kind { get; } = source?.Kind ?? SkinSourceKind.Local;
        public string? WorkshopId { get; } = source?.Project?.WorkshopId;
        public string? FolderName { get; init; }
        public string MediaLabel
        {
            get
            {
                var format = Path.GetExtension(Entry.BackgroundImagePath)?.TrimStart('.').ToUpperInvariant();
                var label = Entry.Author ?? Entry.Id;
                return (Kind == SkinSourceKind.WallpaperEngine ? "WE · " : string.Empty) +
                    (string.IsNullOrEmpty(format) ? label : $"{format} · {label}");
            }
        }
        public BitmapSource? Thumbnail { get; private set; }
        public bool IsVideo { get; } = SkinPackageReader.IsSupportedVideoPath(entry.BackgroundImagePath);
        public bool ThumbnailSettled { get; private set; }
        public string ThumbnailPlaceholder => Entry.BackgroundImagePath is null
            ? AppLocalization.Get("无背景图")
            : IsVideo ? (Entry.BackgroundImagePath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) ? "MP4" : "WebM")
            : ThumbnailSettled ? AppLocalization.Get("缩略图不可用") : string.Empty;
        public string AppearanceLabel => $"{TranslateAppearance(Entry.Appearance)} · v{Entry.Version}";
        public event PropertyChangedEventHandler? PropertyChanged;

        public BitmapSource? ReadThumbnail(SkinStore store, double width, double height, DpiScale dpi, CancellationToken token)
        {
            var entry = IsVideo ? Entry with { BackgroundImagePath = Entry.BackgroundImagePath + SkinDraft.VideoCoverSuffix } : Entry;
            var image = store.ReadCatalogImage(entry);
            if (image is null && IsVideo) return null;
            if (image is null) throw new FileNotFoundException(AppLocalization.Get("背景图片不存在。"));
            token.ThrowIfCancellationRequested();
            return PreviewImageCropper.CreateThumbnail(image, width, height,
                dpi.DpiScaleX, dpi.DpiScaleY, Entry.FocusX ?? 0.5, Entry.FocusY ?? 0.5);
        }

        public void CompleteThumbnail(BitmapSource? thumbnail)
        {
            Thumbnail = thumbnail;
            ThumbnailSettled = true;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ThumbnailPlaceholder)));
        }
    }
}
