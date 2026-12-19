using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using SkinManager.Extensions;

namespace SkinManager.Desktop;

internal partial class ExtensionMarketWindow
{
    private record Card
    {
        public string Name { get; init; } = "";
        public ImageSource? Icon { get; init; }
        public string Initial => StringInfo.GetNextTextElement(Name);
        public string? Version { get; init; }
        public string? Requirements { get; init; }
        public string? Description { get; init; }
        public bool HasMetadata => Version is not null;
        public string? ClientStatus { get; init; }
        public string? ClientPath { get; init; }
        public bool HasClient => ClientStatus is not null;
        public string InfoLabel { get; init; } = AppLocalization.Get("兼容版本");
        public string? Info { get; init; }
        public string Status { get; init; } = "";
        public bool Active { get; init; }
        public bool Warning { get; init; }

        internal static string VersionLine(string id, string current, string? update)
        {
            var prefix = id is "claude" or "harness" ? "Ancimen · " : "";
            return prefix + (update == null ? "v" + current : AppLocalization.Format("v{0} · 可更新至 v{1}", current, update));
        }
    }

    private sealed record AdapterCard : Card
    {
        public ExtensionDescriptor Item { get; }
        public string? Detail { get; }
        public bool HasDetail => !string.IsNullOrWhiteSpace(Detail);
        public bool Compatible => ExtensionStore.IsCompatible(Item);
        public bool Installed { get; }
        public bool OfferInstall { get; }
        public string InstallLabel { get; }

        internal AdapterCard(ExtensionDescriptor? offer, InstalledExtension? local)
        {
            Installed = local != null;
            var update = offer != null && local is { Descriptor.Sha256.Length: > 0 } &&
                System.Version.Parse(offer.Version) > System.Version.Parse(local.Descriptor.Version);
            var repair = offer != null && local is { Adapter: null } &&
                (local.Descriptor.Sha256.Length == 0 || offer.Version == local.Descriptor.Version);
            OfferInstall = !Installed || update || repair;
            Item = OfferInstall ? offer! : local!.Descriptor;
            Name = PlatformIdentity.DisplayName(Item.Id, Item.Name);
            Icon = PlatformIdentity.Icon(Item.Id);
            if (Item.Sha256.Length > 0)
            {
                Version = VersionLine(Item.Id, update ? local!.Descriptor.Version : Item.Version, update ? Item.Version : null);
                Description = AppLocalization.IsEnglish && !string.IsNullOrWhiteSpace(Item.DescriptionEn)
                    ? Item.DescriptionEn : Item.Description;
                Requirements = AppLocalization.Format("需要 SkinManager {0} 或更高版本 · 拓展接口 v{1}",
                    Item.MinAppVersion, Item.ApiVersion);
                Info = "SkinManager " + Item.MinAppVersion + "+";
            }
            InstallLabel = AppLocalization.Get(update ? "更新拓展" : repair ? "重新安装" : "安装拓展");

            var error = local?.Error;
            ExtensionStatus? state = null;
            try { state = local?.Adapter?.Inspect(); }
            catch (Exception ex) { error = ex.Message; }
            Active = state?.Enabled == true;
            Status = AppLocalization.Get(!Installed ? "未安装" : error != null ? "已安装 · 检测失败"
                : Active ? "已安装 · 已启用" : "已安装 · 已停用");
            Warning = error != null || !Compatible;
            Detail = error ?? state?.Detail;
            if (Item.Id == "claude" && HasMetadata)
            {
                var (version, running) = PlatformIdentity.DetectClaude();
                ClientStatus = version == null ? AppLocalization.Get("未检测到")
                    : AppLocalization.Format(running ? "{0} · 运行中" : "{0} · 已退出", version);
                InfoLabel = AppLocalization.Get("后台预加载");
                Info = AppLocalization.Get(!Installed ? "未安装" : ReadBackgroundSetting(local?.Adapter) switch
                {
                    true => "已启用",
                    false => "未启用",
                    _ => "未知"
                });
                if (!HasDetail && !Installed && Compatible)
                    Detail = AppLocalization.Get("首次应用前，请在 Claude 中启用开发者模式，再从托盘完全退出 Claude。");
            }
            if (!Compatible)
                Detail = AppLocalization.Get("此拓展需要不同的接口或更新的 SkinManager 版本。")
                    + (HasDetail ? "\n" + Detail : "");
        }

        // Claude 1.5.1 exposes this optional setting without changing the v1 extension contract.
        private static bool? ReadBackgroundSetting(ISkinExtension? adapter)
        {
            if (adapter == null) return null;
            try
            {
                var setting = adapter.GetType().GetProperty("BackgroundLoadingEnabled");
                return setting?.PropertyType == typeof(bool) && setting.GetMethod is { IsPublic: true, IsStatic: false }
                    && setting.GetIndexParameters().Length == 0 ? (bool?)setting.GetValue(adapter) : null;
            }
            catch (Exception) { return null; }
        }
    }

    private void RenderCatalog()
    {
        if (_store == null) return;
        var installed = _store.Installed.ToDictionary(entry => entry.Descriptor.Id);
        var cards = new List<AdapterCard>();
        foreach (var offer in _store.Catalog)
        {
            installed.Remove(offer.Id, out var local);
            cards.Add(new AdapterCard(offer, local));
        }
        cards.AddRange(installed.Values.Select(local => new AdapterCard(null, local)));
        ExtensionList.ItemsSource = cards;
        if (_catalogRequest != null) return;
        RefreshCatalogButton.IsEnabled = true;
        CatalogStatus.Text = _store.CatalogError ?? AppLocalization.Format("共 {0} 个拓展", cards.Count + 1);
        CatalogStatus.SetResourceReference(TextBlock.ForegroundProperty,
            _store.CatalogError == null ? "SecondaryText" : "WarningText");
    }

    private async void RefreshCatalogButton_Click(object sender, RoutedEventArgs e)
    {
        ResultText.Visibility = Visibility.Collapsed;
        await RefreshCatalogAsync();
    }

    private async Task RefreshCatalogAsync()
    {
        if (_catalogRequest != null || _operation != null) return;
        using var request = new CancellationTokenSource();
        _catalogRequest = request;
        RefreshCatalogButton.IsEnabled = false;
        CatalogStatus.Text = AppLocalization.Get("正在从 GitHub 刷新目录…");
        CatalogStatus.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryText");
        try { await _store!.RefreshAsync(request.Token); }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { return; }
        finally { _catalogRequest = null; }
        if (IsLoaded && _operation == null) RenderCatalog();
    }

    private async void AdapterCheckButton_Click(object sender, RoutedEventArgs e)
    {
        if (_catalogRequest != null || _operation != null) return;
        var card = (AdapterCard)((Button)sender).DataContext;
        ResultText.Visibility = Visibility.Collapsed;
        await RefreshCatalogAsync();
        if (!IsLoaded || _operation != null || _store!.CatalogError != null) return;
        var offer = _store.Catalog.FirstOrDefault(item => item.Id == card.Item.Id);
        var local = _store.Installed.FirstOrDefault(item => item.Descriptor.Id == card.Item.Id);
        if (offer == null) ShowResult(AppLocalization.Format("当前目录中没有 {0}。", card.Name));
        else if (local?.Adapter == null)
            ShowResult(AppLocalization.Format("{0} 的目录版本为 v{1}。", card.Name, offer.Version));
        else if (Version.Parse(offer.Version) <= Version.Parse(local.Descriptor.Version))
            ShowResult(AppLocalization.Format("{0} v{1} 无需更新。", card.Name, local.Descriptor.Version));
        else
            ShowResult(AppLocalization.Format("{0} 有新版本 v{1}。", card.Name, offer.Version));
    }

    private void AdapterSelectButton_Click(object sender, RoutedEventArgs e)
    {
        SelectedTargetId = (string)((Button)sender).Tag;
        DialogResult = true;
    }

    private async void AdapterInstallButton_Click(object sender, RoutedEventArgs e)
    {
        var card = (AdapterCard)((Button)sender).DataContext;
        var prompt = AppLocalization.Format("安装 {0} v{1}？\n\n此拓展会在本机以当前用户权限运行 .NET 代码。请仅安装你信任的拓展。",
            card.Name, card.Item.Version);
        if (MessageBox.Show(this, prompt, card.InstallLabel, MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.No) != MessageBoxResult.Yes) return;
        // A refresh can finish while the confirmation prompt is open.
        if (!_store!.Catalog.Contains(card.Item))
        {
            RenderCatalog();
            CatalogStatus.Text = AppLocalization.Get("拓展目录已变化，请核对版本后重试。");
            return;
        }
        await RunAdapterAsync(card.Item.Id, remove: false);
    }

    private async void AdapterUninstallButton_Click(object sender, RoutedEventArgs e)
    {
        var card = (AdapterCard)((Button)sender).DataContext;
        if (MessageBox.Show(this, AppLocalization.Format("卸载 {0} 拓展？皮肤库会保留。", card.Name),
                AppLocalization.Get("卸载拓展"), MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.No) == MessageBoxResult.Yes)
            await RunAdapterAsync(card.Item.Id, remove: true);
    }

    internal async Task RunAdapterAsync(string id, bool remove)
    {
        if (_operation != null) return;
        var card = ExtensionList.Items.Cast<AdapterCard>().Single(x => x.Item.Id == id);
        using var cancellation = new CancellationTokenSource();
        _operation = cancellation;
        _adapterOperation = true;
        _writing = remove;
        ExtensionList.IsEnabled = HarnessCard.IsEnabled = DetectButton.IsEnabled = RefreshCatalogButton.IsEnabled = false;
        ResultText.Visibility = Visibility.Collapsed;
        CancelButton.Visibility = remove ? Visibility.Collapsed : Visibility.Visible;
        ShowProgress(AppLocalization.Format(remove ? "正在卸载 {0}…" : "正在下载 {0}…", card.Name));
        try
        {
            await Dispatcher.Yield(DispatcherPriority.Background);
            if (remove)
            {
                await _store!.UninstallAsync(id, cancellation.Token);
                ShowResult(AppLocalization.Format("已卸载 {0}。", card.Name));
            }
            else
            {
                var progress = new Progress<double>(value =>
                {
                    if (_operation != cancellation) return;
                    _writing = value >= .9;
                    if (_writing) CancelButton.Visibility = Visibility.Collapsed;
                    if (value >= .8) ShowStage(_writing ? "正在安装拓展…" : "正在验证拓展包…");
                    else if (value > 0) ShowDownload(value);
                });
                await _store!.InstallAsync(card.Item, progress, cancellation.Token);
                ShowResult(AppLocalization.Format("已安装 {0} v{1}。", card.Name, card.Item.Version));
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            ShowResult(AppLocalization.Get("操作已取消。"));
        }
        catch (Exception ex)
        {
            ShowResult(AppLocalization.Format("{0} 操作失败。{1}", card.Name, ex.Message), error: true);
        }
        finally
        {
            _writing = _adapterOperation = false;
            _operation = null;
            ProgressPanel.Visibility = CancelButton.Visibility = Visibility.Collapsed;
            ExtensionList.IsEnabled = HarnessCard.IsEnabled = DetectButton.IsEnabled = true;
            if (_closeAfterCancel) Close();
            else if (IsLoaded) RenderCatalog();
        }
    }
}
