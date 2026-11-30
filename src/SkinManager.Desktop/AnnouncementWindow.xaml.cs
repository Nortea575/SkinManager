using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Input;

namespace SkinManager.Desktop;

public partial class AnnouncementWindow : Window
{
    private readonly AnnouncementClient _client;
    private readonly CancellationTokenSource _lifetime = new();
    private string _status = "正在读取公告…";
    private SiteAnnouncement? _announcement;

    internal AnnouncementWindow(AnnouncementClient client)
    {
        _client = client;
        InitializeComponent();
        Icon = App.ReadApplicationIcon();
        WindowMotion.Attach(this, animateClose: false);
        Loaded += Window_Loaded;
        Closed += Window_Closed;
        AppLocalization.LanguageChanged += AppLocalization_LanguageChanged;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        Loaded -= Window_Loaded;
        var cancellationToken = _lifetime.Token;
        try
        {
            _announcement = await _client.ReadAsync(cancellationToken);
            _status = "暂无公告。";
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException
                                          or NotSupportedException or OperationCanceledException)
        {
            _status = "无法读取公告。";
        }

        if (!cancellationToken.IsCancellationRequested)
        {
            RenderResult();
            UIElementAutomationPeer.CreatePeerForElement(StatusText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }

    private void RenderResult()
    {
        if (_announcement is { } announcement)
        {
            AnnouncementTitle.Text = announcement.Title;
            AnnouncementDate.Text = announcement.PublishedAt.ToLocalTime().ToString("D", AppLocalization.Culture);
            AnnouncementBody.Text = announcement.Body;
            StatusText.Visibility = Visibility.Collapsed;
            AnnouncementContent.Visibility = Visibility.Visible;
            return;
        }

        StatusText.Text = AppLocalization.Get(_status);
        if (_status == "无法读取公告。")
        {
            StatusText.SetResourceReference(ForegroundProperty, "ErrorText");
        }
    }

    private void AppLocalization_LanguageChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.CheckAccess())
            RenderResult();
        else
            _ = Dispatcher.BeginInvoke(RenderResult);
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        AppLocalization.LanguageChanged -= AppLocalization_LanguageChanged;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }
}
