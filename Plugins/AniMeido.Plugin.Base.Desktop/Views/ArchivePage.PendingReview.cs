using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.ViewModels;
using AniMeido.Plugin.Base.Views.Controls;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AniMeido.Plugin.Base.Views;

public sealed partial class ArchivePage
{
    private bool _pendingActionRunning;

    private void OnPendingRecordsChanged()
    {
        var lifetime = _pageLifetime;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (lifetime is null || !ReferenceEquals(lifetime, _pageLifetime)) return;
            _panels.InvalidateAll(); _coverRequests.Clear();
            _ = ReadAsync(async () => await Task.WhenAll(RefreshPendingAsync(), EnsureActivePanelAsync()));
        });
    }

    private async Task RefreshPendingAsync()
    {
        if (_pageLifetime is not { } lifetime) return;
        await _pendingReview.LoadAsync(lifetime.Token);
        if (!ReferenceEquals(lifetime, _pageLifetime)) return;
        PendingReviewList.ItemsSource = _pendingReview.Pending;
        KeptReviewList.ItemsSource = _pendingReview.Kept;
        KeptReviewGroup.Visibility = _pendingReview.Kept.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        KeptReviewGroup.Header = $"暂不处理（{_pendingReview.Kept.Count}）";
        PendingReviewBanner.Content = _pendingReview.Pending.Count > 0
            ? $"有 {_pendingReview.Pending.Count} 部作品需要确认，点此查看"
            : $"查看暂不处理的作品（{_pendingReview.Kept.Count}）";
        PendingReviewBanner.Visibility = _pendingReview.Pending.Count + _pendingReview.Kept.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (PendingReviewBanner.Visibility == Visibility.Collapsed) PendingReviewPanel.Visibility = Visibility.Collapsed;
        PendingReviewPanel.IsEnabled = !_pendingActionRunning;
    }

    private void OnTogglePendingClick(object sender, RoutedEventArgs e)
        => PendingReviewPanel.Visibility = PendingReviewPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
    private async void OnPendingKeepClick(object sender, RoutedEventArgs e) => await SetPendingKeptAsync(sender, true);
    private async void OnPendingUnkeepClick(object sender, RoutedEventArgs e) => await SetPendingKeptAsync(sender, false);
    private async Task SetPendingKeptAsync(object sender, bool kept)
    {
        if (sender is Button { Tag: PendingReviewItem item })
            await RunPendingActionAsync(async _ => await SaveAsync(() => _pendingReview.SetKeptAsync(item, kept, CancellationToken.None)));
    }
    private async void OnPendingPrimaryClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: PendingReviewItem item }) return;
        var anchor = DesktopDialogAnchor.Capture(sender);
        await RunPendingActionAsync(async token =>
        {
            var target = item.HasKnownTarget
                ? new LocalAnimeTarget(item.MergedInto!.Value, PendingReviewRow.TargetTitle(item))
                : await SelectPendingTargetAsync(item, token, anchor);
            if (target is null || token.IsCancellationRequested) return;
            var proposal = await _pendingReview.PrepareAsync(item, target, token);
            if (await ConfirmAsync(proposal.Title, proposal.Message, proposal.Action, token, item.HasKnownTarget ? anchor : null))
                await SaveAsync(() => _pendingReview.ApplyAsync(proposal, CancellationToken.None));
        });
    }

    private async Task RunPendingActionAsync(Func<CancellationToken, Task> action)
    {
        if (_pendingActionRunning || _pageLifetime is not { } lifetime) return;
        _pendingActionRunning = true; PendingReviewPanel.IsEnabled = false;
        try { await ReadAsync(() => action(lifetime.Token)); }
        finally
        {
            _pendingActionRunning = false;
            PendingReviewPanel.IsEnabled = _pageLifetime is not null;
        }
    }

    private async Task<LocalAnimeTarget?> SelectPendingTargetAsync(PendingReviewItem item, CancellationToken token,
        DesktopDialogAnchor? anchor)
    {
        var localOnly = item.PicksFromOwnRecords;
        var local = localOnly ? await _pendingReview.GetTargetsAsync(item.AnimeId, token) : [];
        if (token.IsCancellationRequested) return null;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(token);
        var searchToken = request.Token;
        var input = new TextBox { PlaceholderText = "输入番剧名称" };
        var results = new ListView { Height = 280, DisplayMemberPath = "Title", ItemsSource = local };
        var message = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var search = new Button { Content = "搜索" };
        var more = new Button { Content = "加载更多", IsEnabled = false };
        var content = Fields(input, search, results, more, message);
        content.Width = Math.Min(520, Math.Max(260, (XamlRoot?.Size.Width ?? 600) - 160));
        var dialog = new ContentDialog { Title = localOnly ? "合并到记录过的作品" : "选择对应的番剧", Content = content,
            PrimaryButtonText = "选择", CloseButtonText = "取消", IsPrimaryButtonEnabled = false };
        anchor?.Bind(dialog);
        results.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = results.SelectedItem is LocalAnimeTarget;
        ArchiveTargetSearch? lookup = null;
        var busy = false;
        async Task SearchAsync(bool next)
        {
            if (busy || searchToken.IsCancellationRequested) return;
            busy = true; search.IsEnabled = more.IsEnabled = false;
            try
            {
                if (localOnly)
                {
                    var filter = input.Text.Trim();
                    results.ItemsSource = local.Where(a => a.Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase)).ToArray();
                    return;
                }

                if (!next)
                {
                    lookup = new ArchiveTargetSearch(_animeDataSource, input.Text, item.AnimeId);
                    results.ItemsSource = null;
                }
                if (lookup is null || lookup.Query.Length == 0) return;
                await lookup.ReadNextAsync(searchToken);
                if (searchToken.IsCancellationRequested) return;
                results.ItemsSource = lookup.Items;
                more.IsEnabled = lookup.CanLoadMore;
                message.Text = lookup.Items.Count == 0 ? "没有找到，换个名称试试。" : $"找到 {lookup.Items.Count} 部";
            }
            catch (OperationCanceledException) when (searchToken.IsCancellationRequested) { }
            catch (Exception error) when (error is HttpRequestException or IOException or Exceptions.MetadataServiceException)
            {
                if (!searchToken.IsCancellationRequested)
                { _logger.LogWarning(error, "Archive target search failed"); message.Text = "搜索失败，请稍后重试。"; }
            }
            finally { busy = false; if (!searchToken.IsCancellationRequested) search.IsEnabled = true; }
        }
        search.Click += async (_, _) => await SearchAsync(false);
        more.Click += async (_, _) => await SearchAsync(true);
        try
        {
            var choice = await _dialogs.ShowAsync(dialog, token);
            return choice == ContentDialogResult.Primary && !token.IsCancellationRequested ? results.SelectedItem as LocalAnimeTarget : null;
        }
        finally { request.Cancel(); }
    }
}
