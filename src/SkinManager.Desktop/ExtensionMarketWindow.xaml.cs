using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using SkinManager.Extensions;

namespace SkinManager.Desktop;

internal partial class ExtensionMarketWindow : Window
{
    private readonly HarnessInstallation _installation;
    private readonly HarnessBridge _bridge;
    private readonly ExtensionStore? _store;
    private readonly Action<string> _copyPath;
    private HarnessStatus? _status;
    private ExtensionRelease? _release;
    private CancellationTokenSource? _catalogRequest;
    private CancellationTokenSource? _operation;
    private bool _writing;
    private bool _adapterOperation;
    private bool _closeAfterCancel;

    internal string? SelectedTargetId { get; private set; }

    internal ExtensionMarketWindow(HarnessInstallation installation, HarnessBridge bridge,
        ExtensionStore? store = null, Action<string>? copyPath = null)
    {
        _installation = installation;
        _bridge = bridge;
        _store = store;
        _copyPath = copyPath ?? Clipboard.SetText;
        InitializeComponent();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        WindowMotion.Attach(this, animateClose: false);
        Closing += Window_Closing;
        Detect();
        if (_store is null)
        {
            CatalogStatus.Visibility = RefreshCatalogButton.Visibility = Visibility.Collapsed;
            return;
        }
        RenderCatalog();
        Loaded += async (_, _) => await RefreshCatalogAsync();
    }

    private void Detect(string? failure = null)
    {
        try
        {
            _status = _installation.Inspect();
        }
        catch (Exception ex)
        {
            _status = null;
            failure = failure is null ? ex.Message
                : AppLocalization.Format("{0}\n未能重新检测桌面配置，请稍后再试。", failure);
        }
        if (failure is not null) ShowResult(failure, error: true);

        var version = _status?.InstalledVersion;
        if (_release is not null && version is not null && Version.Parse(_release.Version) <= Version.Parse(version))
            _release = null;
        var available = _release?.Version ?? HarnessInstallation.BundledVersion;
        var update = version is not null && Version.Parse(available) > Version.Parse(version);
        var usable = _status is { Compatible: true, Initialized: true };
        var active = usable && version is not null && _status!.Enabled;
        HarnessCard.DataContext = new Card
        {
            Name = PlatformIdentity.DisplayName("harness", "DeepSeek Harness"),
            Icon = PlatformIdentity.Icon("harness"),
            Status = AppLocalization.Get(_status is null ? "检测失败" : version is null ? "未安装"
                : _status.Enabled ? "已安装 · 已启用" : "已安装 · 已停用"),
            Active = active,
            Warning = _status is null or { ExecutablePath: not null, Compatible: false },
            Version = Card.VersionLine("harness", version ?? available, update ? available : null),
            Requirements = AppLocalization.Format(_release is null ? "内置拓展 v{0}" : "GitHub 拓展 v{0}", available),
            Description = AppLocalization.Get("将皮肤库中的背景、配色和面板样式应用到 DeepSeek Harness 主工作区。"),
            ClientStatus = _status?.ExecutablePath is null
                ? AppLocalization.Get(_status is null ? "检测失败" : "未检测到")
                : AppLocalization.Format(_status.Running ? "{0} · 运行中" : "{0} · 已退出", _status.ClientVersion),
            ClientPath = _status?.ExecutablePath,
            Info = AppLocalization.Get("0.3.x 桌面版（从 0.3.0-rc.2 起）")
        };
        Guidance.Visibility = Visibility.Visible;
        Guidance.Text = AppLocalization.Get(_status switch
        {
            null => "请检查客户端和插件配置，再重新检测。",
            { ExecutablePath: null } => "请安装官方 DeepSeek Harness 桌面版，再重新检测。",
            { Compatible: false } => "请检查客户端版本及其内置命令行是否完整。",
            { Initialized: false } => "请先启动一次 DeepSeek Harness，进入主工作区后重新检测。",
            { InstalledVersion: not null, Enabled: false } => "请在 DeepSeek Harness 的插件页面启用此拓展，再重新检测。",
            { InstalledVersion: not null } => "选择此目标后，从皮肤库选择皮肤并应用。下次启动 Harness 时会保留已应用的皮肤。",
            { Running: true } => "关闭窗口后 Harness 仍在托盘运行。点击安装后，请在任务完成时从托盘退出 Harness。",
            _ => "安装后可在主窗口切换应用目标。下次启动 Harness 时会加载拓展。"
        });

        DetectButton.IsEnabled = true;
        var missing = _status is { ExecutablePath: null };
        DownloadButton.Visibility = missing ? Visibility.Visible : Visibility.Collapsed;
        InstallButton.Visibility = !missing && (version is null || update) ? Visibility.Visible : Visibility.Collapsed;
        InstallButton.IsEnabled = usable;
        InstallButton.Content = AppLocalization.Get(update ? "更新拓展" : "安装拓展");
        SelectTargetButton.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        SelectTargetButton.Style = (Style)FindResource(update ? "CardAction" : "MainAction");
        CheckButton.Visibility = Visibility.Visible;
        UninstallButton.Visibility = version is null ? Visibility.Collapsed : Visibility.Visible;
        UninstallButton.IsEnabled = usable;
        CancelButton.Visibility = Visibility.Collapsed;
        ManualInstallPanel.Visibility = _status is { Compatible: true } && (version is null || update)
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void DetectButton_Click(object sender, RoutedEventArgs e)
    {
        ResultText.Visibility = Visibility.Collapsed;
        PlatformIdentity.Refresh();
        Detect();
        RenderCatalog();
    }

    private void SelectTargetButton_Click(object sender, RoutedEventArgs e)
    {
        SelectedTargetId = "harness";
        DialogResult = true;
    }

    private async void CopyPathButton_Click(object sender, RoutedEventArgs e) =>
        await RunAsync(Operation.Manual);

    private void DownloadButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            using var browser = Process.Start(new ProcessStartInfo("https://deepseek.com/download/") { UseShellExecute = true });
        }
        catch (Win32Exception ex)
        {
            ShowResult(ex.Message, error: true);
        }
    }

    private async void CheckButton_Click(object sender, RoutedEventArgs e) => await RunAsync(Operation.Check);

    private async void InstallButton_Click(object sender, RoutedEventArgs e) => await RunAsync(Operation.Install);

    private Task<bool> ConfirmCacheDownloadAsync() => Dispatcher.InvokeAsync(() =>
    {
        var answer = MessageBox.Show(this,
            AppLocalization.Get("本地缓存缺少部分依赖。是否允许 Harness 从已配置的软件源联网下载缺失的依赖并重试一次？安装脚本仍会禁用。"),
            AppLocalization.Get("联网补齐依赖"), MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        if (answer != MessageBoxResult.OK) return false;
        ShowStage("正在通过 Harness 补齐依赖并重试…");
        return true;
    }).Task;

    private async void UninstallButton_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, AppLocalization.Get("卸载 DeepSeek Harness 拓展并恢复原生外观？皮肤库会保留。"),
            AppLocalization.Get("卸载拓展"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
        {
            await RunAsync(Operation.Uninstall);
        }
    }

    internal enum Operation { Check, Install, Uninstall, Manual }

    private void ActivityMarker_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) =>
        AnimateMarker((Border)sender);

    private void ActivityMarker_SizeChanged(object sender, SizeChangedEventArgs e) => AnimateMarker((Border)sender);

    private static void AnimateMarker(Border marker)
    {
        if (!marker.IsVisible || !WindowMotion.AnimationsEnabled)
        {
            marker.RenderTransform = Transform.Identity;
            return;
        }

        var offset = new TranslateTransform();
        marker.RenderTransform = offset;
        offset.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(
            -marker.ActualWidth, marker.ActualWidth, TimeSpan.FromSeconds(1.25))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        });
    }

    private void ShowStage(string stage)
    {
        if (!_adapterOperation) Guidance.Visibility = Visibility.Collapsed;
        ShowProgress(AppLocalization.Get(stage));
    }

    private void ShowProgress(string message)
    {
        ProgressStage.Text = message;
        DownloadPercentage.Text = "";
        InstallProgress.Value = 0;
        InstallProgress.IsIndeterminate = true;
        ProgressPanel.Visibility = Visibility.Visible;
    }

    private void ShowDownload(double value)
    {
        // The installer reports downloaded bytes in the 0–0.8 range.
        ProgressStage.Text = AppLocalization.Get("正在下载拓展…");
        InstallProgress.IsIndeterminate = false;
        InstallProgress.Value = Math.Min(1, value / .8);
        DownloadPercentage.Text = $"{Math.Floor((decimal)InstallProgress.Value * 100)}%";
    }

    internal async Task RunAsync(Operation operation)
    {
        if (_operation != null) return;
        using var cancellation = new CancellationTokenSource();
        _operation = cancellation;
        var token = cancellation.Token;
        DetectButton.IsEnabled = RefreshCatalogButton.IsEnabled = ExtensionList.IsEnabled = false;
        ManualInstallPanel.Visibility = Visibility.Collapsed;
        DownloadButton.Visibility = InstallButton.Visibility = SelectTargetButton.Visibility =
            CheckButton.Visibility = UninstallButton.Visibility = Visibility.Collapsed;
        ResultText.Visibility = Visibility.Collapsed;
        CancelButton.Visibility = Visibility.Visible;
        string? failure = null;
        try
        {
            ShowStage(operation switch
            {
                Operation.Check => "正在从 GitHub 检查拓展更新…",
                Operation.Manual => "正在准备手动安装包…",
                _ => "正在检查 Harness 状态…"
            });
            await Dispatcher.Yield(DispatcherPriority.Background);
            token.ThrowIfCancellationRequested();
            if (operation == Operation.Check)
            {
                _release = await _installation.CheckUpdateAsync(token);
                if (_release is not null && Version.Parse(_release.Version) <= Version.Parse(HarnessInstallation.BundledVersion))
                    _release = null;
                ShowResult(_release is null ? AppLocalization.Get("GitHub 上没有更新的拓展版本。")
                    : AppLocalization.Format("可从 GitHub 下载 v{0}。", _release.Version));
                return;
            }

            var progress = new Progress<double>(value =>
            {
                if (_operation != cancellation) return;
                if (value >= .9 && operation == Operation.Install)
                {
                    _writing = true;
                    CancelButton.Visibility = Visibility.Collapsed;
                    ShowStage("正在通过 Harness 安装拓展…");
                }
                else if (value >= .8)
                {
                    ShowStage("正在验证拓展包…");
                }
                else if (value > 0) ShowDownload(value);
            });
            if (operation == Operation.Manual)
            {
                var path = await _installation.PrepareManualInstallAsync(_release, progress, token);
                token.ThrowIfCancellationRequested();
                _copyPath(path);
                ShowResult(AppLocalization.Get("安装路径已复制。请在 Harness 的「添加插件」中粘贴。"));
                return;
            }

            var status = _installation.Inspect();
            if (status.Running)
            {
                ShowStage("等待 Harness 退出");
                Guidance.Visibility = Visibility.Visible;
                Guidance.Text = AppLocalization.Get("请保留拓展市场窗口，任务完成后从系统托盘退出 Harness。退出后将自动继续，关闭本窗口会取消等待。");
                do
                {
                    await Task.Delay(1000, token);
                    status = _installation.Inspect();
                } while (status.Running);
            }
            token.ThrowIfCancellationRequested();
            if (status.InstalledVersion != _status!.InstalledVersion || status.ExecutablePath != _status.ExecutablePath)
                throw new InvalidOperationException(AppLocalization.Get("客户端或拓展已变化，请重新检测后再操作。"));

            HarnessCard.DataContext = (Card)HarnessCard.DataContext with
            {
                ClientStatus = AppLocalization.Format("{0} · 已退出", status.ClientVersion)
            };
            _writing = operation == Operation.Uninstall || _release is null;
            CancelButton.Visibility = _writing ? Visibility.Collapsed : Visibility.Visible;
            if (operation == Operation.Uninstall)
            {
                ShowStage("正在卸载拓展并恢复原生外观…");
                await Dispatcher.Yield(DispatcherPriority.Background);
                await _installation.UninstallAsync(token);
                await _bridge.ClearAsync(token);
                ShowResult(AppLocalization.Get("已卸载拓展，皮肤库已保留。"));
            }
            else
            {
                ShowStage(_release is null ? "正在准备内置拓展…" : "正在连接 GitHub…");
                await Dispatcher.Yield(DispatcherPriority.Background);
                token.ThrowIfCancellationRequested();
                await _installation.InstallAsync(_release, progress, token, ConfirmCacheDownloadAsync);
                _release = null;
                ShowResult(AppLocalization.Get(status.InstalledVersion is null
                    ? "安装完成。下次启动 Harness 时会加载拓展。"
                    : "更新完成，已保留拓展启用设置。"));
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            ShowResult(AppLocalization.Get("操作已取消。"));
        }
        catch (Exception ex)
        {
            failure = ex.Message;
        }
        finally
        {
            _writing = false;
            _operation = null;
            ProgressPanel.Visibility = Visibility.Collapsed;
            InstallProgress.Value = 0;
            DownloadPercentage.Text = "";
            if (IsLoaded)
            {
                ExtensionList.IsEnabled = true;
                Detect(failure);
                RenderCatalog();
                if (operation == Operation.Install && failure is not null && ManualInstallPanel.IsVisible)
                    ManualInstallPanel.BringIntoView();
            }
        }
    }

    private void ShowResult(string text, bool error = false)
    {
        ResultText.Text = text;
        ResultText.SetResourceReference(TextBlock.ForegroundProperty, error ? "ErrorText" : "SecondaryText");
        ResultText.Visibility = Visibility.Visible;
        ResultText.BringIntoView();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e) => _operation?.Cancel();

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_writing)
        {
            e.Cancel = true;
            ShowResult(AppLocalization.Get("请等待当前拓展操作完成后再关闭。"));
            return;
        }
        _catalogRequest?.Cancel();
        // The store may have crossed its commit boundary before the progress callback reached the UI.
        if (_operation != null && _adapterOperation)
            e.Cancel = _closeAfterCancel = true;
        _operation?.Cancel();
    }
}
