using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static SkinManager.Desktop.MainWindow;

namespace SkinManager.Desktop;

internal sealed partial class SkinGalleryWindow : Window
{
    private readonly SkinStore _store;
    private readonly SkinFolderStore? _folders;
    private readonly SkinSourceStore? _sources;
    private readonly SkinCard[] _catalog;
    private readonly bool _submission;
    private readonly HashSet<string> _selected = new(StringComparer.OrdinalIgnoreCase);
    private SkinCard[] _results = [];
    private CancellationTokenSource? _loading;
    private string? _preferred;
    private bool _updating;
    private int _page, _columns, _rows;
    private int PageSize => _columns * _rows;
    private bool Batch => BatchMode.IsChecked == true;

    internal SkinGalleryWindow(SkinStore store, SkinFolderStore? folders, SkinSourceStore? sources,
        IEnumerable<SkinCatalogEntry> entries, string? preferred = null, bool submission = false)
    {
        _store = store;
        _folders = folders;
        _sources = sources;
        _submission = submission;
        _catalog = entries.Select(entry => new SkinCard(entry, sources?.Find(entry.Id))).ToArray();
        _preferred = preferred;
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        SetFolders();
        SourceFilter.ItemsSource = LibrarySources();
        SourceFilter.SelectedIndex = 0;
        SourceFilter.IsEnabled = sources is not null;
        BatchMode.Visibility = !submission && folders is not null ? Visibility.Visible : Visibility.Collapsed;
        if (submission)
        {
            GalleryTitle.Text = Title = AppLocalization.Get("选择投稿皮肤");
            OpenButton.Content = AppLocalization.Get("选择并打包");
            _preferred = _catalog.FirstOrDefault(CanSubmit)?.Entry.Id;
            ShowNotice(AppLocalization.Get("可选择图片、GIF 或视频皮肤。独立音轨会一起打包。"));
        }
        Closed += (_, _) => _loading?.Cancel();
    }

    internal string? SelectedId => (GalleryList.SelectedItem as SkinCard)?.Entry.Id;
    internal bool FoldersChanged { get; private set; }

    internal static string? PickForSubmission(Window owner, SkinStore store)
    {
        var gallery = new SkinGalleryWindow(store,
            new SkinFolderStore(Path.Combine(store.DataDirectory, ".skin-folders.json")),
            new SkinSourceStore(store.DataDirectory), store.GetCatalog(), submission: true) { Owner = owner };
        return gallery.ShowDialog() == true ? gallery.SelectedId : null;
    }

    private static bool CanSubmit(SkinCard card) => card.Entry.CanSubmitBackground;

    private void SetFolders(Guid? newDestination = null)
    {
        var current = (FolderFilter.SelectedItem as LibraryFolderChoice)?.Id;
        var choices = LibraryFolders(_folders);
        _updating = true;
        FolderFilter.ItemsSource = choices;
        FolderFilter.SelectedItem = choices.Single(item => item.Id == current);
        FolderFilter.IsEnabled = _folders is not null;
        Destination.ItemsSource = choices.Skip(1);
        Destination.SelectedItem = choices.FirstOrDefault(item => item.Id == newDestination && item.Id is not null);
        _updating = false;
    }

    private void GalleryViewport_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var columns = Math.Max(1, (int)e.NewSize.Width / 184);
        var rows = Math.Max(2, (int)Math.Round(e.NewSize.Height / 178));
        if (_columns == columns && _rows == rows) return;
        var first = _page * PageSize;
        var initial = PageSize == 0;
        _columns = columns;
        _rows = rows;
        GalleryList.DataContext = new { Columns = columns, Rows = rows };
        if (initial) Filter(_preferred);
        else
        {
            var anchor = Batch ? -1 : Array.FindIndex(_results, item => item.Entry.Id == SelectedId);
            ShowPage((anchor >= 0 ? anchor : first) / PageSize);
        }
    }

    private void FilterChanged(object sender, RoutedEventArgs e)
    {
        if (_updating || PageSize == 0) return;
        if (!_submission) Notice.Visibility = Visibility.Collapsed;
        Filter(SelectedId);
    }

    private void Filter(string? preferred)
    {
        var query = Search.Text.Trim();
        SearchHint.Visibility = query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var folder = ((LibraryFolderChoice)FolderFilter.SelectedItem).Id;
        var kind = ((LibrarySourceChoice)SourceFilter.SelectedItem).Kind;
        _results = _catalog.Where(c => (kind is null || kind == c.Kind) &&
            (folder is null || folder == (_folders?.FolderFor(c.Entry.Id) ?? Guid.Empty)) &&
            MatchesQuery(query, c.Entry.Id, c.Entry.Name, c.Entry.Author, c.WorkshopId)).ToArray();
        ResultCount.Text = AppLocalization.Format("{0} 款皮肤", _results.Length);
        Empty.Visibility = _results.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _selected.Clear();
        _preferred = preferred;
        ShowPage(Math.Max(0, Array.FindIndex(_results, c => c.Entry.Id == preferred)) / PageSize);
    }

    private void ShowPage(int page)
    {
        var pages = Math.Max(1, (_results.Length + PageSize - 1) / PageSize);
        _page = Math.Clamp(page, 0, pages - 1);
        PreviousPage.IsEnabled = _page > 0;
        NextPage.IsEnabled = _page + 1 < pages;
        PageNumber.Text = $"{_page + 1} / {pages}";
        var names = FolderFilter.Items.Cast<LibraryFolderChoice>().Skip(1).ToDictionary(item => item.Id!.Value, item => item.Label);
        var cards = _results.Skip(_page * PageSize).Take(PageSize).Select(c => new SkinCard(c.Entry, _sources?.Find(c.Entry.Id))
        {
            FolderName = names[_folders?.FolderFor(c.Entry.Id) ?? Guid.Empty]
        }).ToArray();
        _updating = true;
        GalleryList.ItemsSource = cards;
        if (Batch)
        {
            foreach (var card in cards.Where(c => _selected.Contains(c.Entry.Id))) GalleryList.SelectedItems.Add(card);
        }
        else
        {
            GalleryList.SelectedItem = cards.FirstOrDefault(c => c.Entry.Id == _preferred)
                ?? (_submission ? cards.FirstOrDefault(CanSubmit) : null) ?? cards.FirstOrDefault();
            _preferred = SelectedId;
        }
        _updating = false;
        UpdateButtons();
        _loading?.Cancel();
        _loading = new CancellationTokenSource();
        _ = ReadCoversAsync(cards, _loading);
    }

    private async Task ReadCoversAsync(SkinCard[] cards, CancellationTokenSource loading)
    {
        var token = loading.Token;
        var dpi = VisualTreeHelper.GetDpi(GalleryList);
        var width = GalleryViewport.ActualWidth / _columns - 26;
        var height = GalleryViewport.ActualHeight / _rows - 68;
        try
        {
            foreach (var card in cards.Where(c => c.Entry.BackgroundImagePath is not null))
            {
                try
                {
                    var image = await Task.Run(() => card.ReadThumbnail(_store, width, height, dpi, token), token);
                    token.ThrowIfCancellationRequested();
                    card.CompleteThumbnail(image);
                }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
                    or NotSupportedException or ArgumentException or FormatException or InvalidOperationException)
                {
                    token.ThrowIfCancellationRequested();
                    card.CompleteThumbnail(null);
                    ShowNotice(AppLocalization.Format("无法读取“{0}”的封面。{1}", card.Entry.Name, error.Message));
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (_loading == loading) _loading = null;
            loading.Dispose();
        }
    }

    private void GalleryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating) return;
        if (Batch)
        {
            foreach (SkinCard removed in e.RemovedItems) _selected.Remove(removed.Entry.Id);
            foreach (SkinCard added in e.AddedItems) _selected.Add(added.Entry.Id);
        }
        else _preferred = SelectedId;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        OpenButton.IsEnabled = !Batch && GalleryList.SelectedItem is SkinCard card && (!_submission || CanSubmit(card));
        MoveButton.IsEnabled = _selected.Count > 0 && Destination.SelectedItem is not null;
        SelectResults.IsEnabled = _results.Length != 0;
        SelectResults.Content = AppLocalization.Get(_selected.Count > 0 && _selected.Count == _results.Length ? "清空选择" : "全选结果");
        BatchCount.Text = AppLocalization.Format("已选择 {0} 款", _selected.Count);
    }

    private void BatchMode_Click(object sender, RoutedEventArgs e)
    {
        BatchBar.Visibility = Batch ? Visibility.Visible : Visibility.Collapsed;
        OpenButton.Visibility = Batch ? Visibility.Collapsed : Visibility.Visible;
        _updating = true;
        _selected.Clear();
        GalleryList.UnselectAll();
        GalleryList.SelectionMode = Batch ? SelectionMode.Multiple : SelectionMode.Single;
        _updating = false;
        ShowPage(_page);
    }

    private void SelectResults_Click(object sender, RoutedEventArgs e)
    {
        var all = _selected.Count == _results.Length;
        _selected.Clear();
        if (!all) _selected.UnionWith(_results.Select(c => c.Entry.Id));
        if (all) GalleryList.UnselectAll();
        else GalleryList.SelectAll();
        UpdateButtons();
    }

    private void DestinationChanged(object sender, SelectionChangedEventArgs e)
    {
        DestinationHint.Visibility = Destination.SelectedIndex < 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateButtons();
    }

    private void CreateFolder_Click(object sender, RoutedEventArgs e) =>
        EditFolderName(this, null, name =>
        {
            SetFolders(_folders!.Create(name).Id);
            FoldersChanged = true;
            UpdateButtons();
        });

    private void Move_Click(object sender, RoutedEventArgs e)
    {
        var destination = (LibraryFolderChoice)Destination.SelectedItem;
        try
        {
            _folders!.MoveSkins(_selected, destination.Id == Guid.Empty ? null : destination.Id);
            FoldersChanged = true;
            ShowNotice(AppLocalization.Format("已将 {0} 款皮肤移至“{1}”。", _selected.Count, destination.Label));
            Filter(null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowNotice(AppLocalization.Get("无法移动皮肤") + " " + error.Message);
        }
    }

    private void ShowNotice(string text)
    {
        Notice.Text = text;
        Notice.Visibility = Visibility.Visible;
    }

    private void Gallery_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox || FolderFilter.IsDropDownOpen || SourceFilter.IsDropDownOpen || Destination.IsDropDownOpen) return;
        if (e.Key == Key.PageDown && NextPage.IsEnabled) ShowPage(_page + 1);
        else if (e.Key == Key.PageUp && PreviousPage.IsEnabled) ShowPage(_page - 1);
        else if (e.Key == Key.Enter && GalleryList.IsKeyboardFocusWithin && OpenButton.IsEnabled) DialogResult = true;
        else return;
        e.Handled = true;
    }

    private void Previous_Click(object sender, RoutedEventArgs e) => ShowPage(_page - 1);
    private void Next_Click(object sender, RoutedEventArgs e) => ShowPage(_page + 1);

    private void GalleryList_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Delta > 0 && PreviousPage.IsEnabled) ShowPage(_page - 1);
        if (e.Delta < 0 && NextPage.IsEnabled) ShowPage(_page + 1);
        e.Handled = true;
    }

    private void GalleryList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (OpenButton.IsEnabled && e.ChangedButton == MouseButton.Left &&
            ItemsControl.ContainerFromElement(GalleryList, (DependencyObject)e.OriginalSource) is ListBoxItem)
            DialogResult = true;
    }

    private void Open_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
