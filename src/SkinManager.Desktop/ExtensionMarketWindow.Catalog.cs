using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using SkinManager.Extensions;

namespace SkinManager.Desktop;

internal partial class ExtensionMarketWindow
{
    private sealed class AdapterCard
    {
        public ExtensionDescriptor Item { get; }
        public bool HasMetadata => Item.Sha256.Length > 0;
        public string Initial => StringInfo.GetNextTextElement(Item.Name);
        public string Description => AppLocalization.IsEnglish && !string.IsNullOrWhiteSpace(Item.DescriptionEn)
            ? Item.DescriptionEn : Item.Description;
        public string Requirements => AppLocalization.Format("需要 SkinManager {0} 或更高版本 · 拓展接口 v{1}",
            Item.MinAppVersion, Item.ApiVersion);
        public string Version { get; }
        public string Status { get; }
        public string? Detail { get; }
        public bool HasDetail => !string.IsNullOrEmpty(Detail);
        public bool Compatible => ExtensionStore.IsCompatible(Item);
        public bool Installed { get; }
        public bool Active { get; }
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
            Version = update ? AppLocalization.Format("拓展 v{0} · 可更新至 v{1}", local!.Descriptor.Version, Item.Version)
                : AppLocalization.Format("拓展 v{0}", Item.Version);
            InstallLabel = AppLocalization.Get(update ? "更新拓展" : repair ? "重新安装" : "安装拓展");

            var error = local?.Error;
            ExtensionStatus? state = null;
            try { state = local?.Adapter?.Inspect(); }
            catch (Exception ex) { error = ex.Message; }
            Active = state?.Enabled == true;
            Status = AppLocalization.Get(!Installed ? "未安装" : error != null ? "已安装 · 检测失败"
                : Active ? "已安装 · 已启用" : "已安装 · 已停用");
            Detail = error ?? state?.Detail;
            if (!Compatible)
                Detail = AppLocalization.Get("此拓展需要不同的接口或更新的 SkinManager 版本。")
                    + (HasDetail ? "\n" + Detail : "");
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

    private async void RefreshCatalogButton_Click(object sender, RoutedEventArgs e) => await RefreshCatalogAsync();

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

    private void AdapterSelectButton_Click(object sender, RoutedEventArgs e)
    {
        SelectedTargetId = (string)((Button)sender).Tag;
        DialogResult = true;
    }

    private async void AdapterInstallButton_Click(object sender, RoutedEventArgs e)
    {
        var card = (AdapterCard)((Button)sender).DataContext;
        var prompt = AppLocalization.Format("安装 {0} v{1}？\n\n此拓展会在本机以当前用户权限运行 .NET 代码。请仅安装你信任的拓展。",
            card.Item.Name, card.Item.Version);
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
        if (MessageBox.Show(this, AppLocalization.Format("卸载 {0} 拓展？皮肤库会保留。", card.Item.Name),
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
        _writing = remove;
        ExtensionList.IsEnabled = HarnessCard.IsEnabled = DetectButton.IsEnabled = RefreshCatalogButton.IsEnabled = false;
        AdapterPanel.Visibility = AdapterProgress.Visibility = Visibility.Visible;
        AdapterProgress.Value = 0;
        AdapterProgress.IsIndeterminate = true;
        AdapterCancelButton.Visibility = remove ? Visibility.Collapsed : Visibility.Visible;
        AdapterStatus.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryText");
        AdapterStatus.Text = AppLocalization.Format(remove ? "正在卸载 {0}…" : "正在下载 {0}…", card.Item.Name);
        try
        {
            await Dispatcher.Yield(DispatcherPriority.Background);
            if (remove)
            {
                await _store!.UninstallAsync(id, cancellation.Token);
                AdapterStatus.Text = AppLocalization.Format("已卸载 {0}。", card.Item.Name);
            }
            else
            {
                var progress = new Progress<double>(value =>
                {
                    if (_operation != cancellation) return;
                    _writing = value >= .9;
                    if (_writing) AdapterCancelButton.Visibility = Visibility.Collapsed;
                    AdapterProgress.IsIndeterminate = value is 0 or >= .8;
                    AdapterProgress.Value = Math.Min(1, value / .8);
                    if (value >= .8) AdapterStatus.Text = AppLocalization.Get(_writing
                        ? "正在安装拓展…" : "正在验证拓展包…");
                });
                await _store!.InstallAsync(card.Item, progress, cancellation.Token);
                AdapterStatus.Text = AppLocalization.Format("已安装 {0} v{1}。", card.Item.Name, card.Item.Version);
            }
            AdapterStatus.SetResourceReference(TextBlock.ForegroundProperty, "SuccessText");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            AdapterStatus.Text = AppLocalization.Get("操作已取消。");
        }
        catch (Exception ex)
        {
            AdapterStatus.SetResourceReference(TextBlock.ForegroundProperty, "ErrorText");
            AdapterStatus.Text = AppLocalization.Format("{0} 操作失败。{1}", card.Item.Name, ex.Message);
        }
        finally
        {
            _writing = false;
            _operation = null;
            AdapterProgress.Visibility = AdapterCancelButton.Visibility = Visibility.Collapsed;
            ExtensionList.IsEnabled = HarnessCard.IsEnabled = DetectButton.IsEnabled = true;
            if (_closeAfterCancel) Close();
            else if (IsLoaded) RenderCatalog();
        }
    }
}
