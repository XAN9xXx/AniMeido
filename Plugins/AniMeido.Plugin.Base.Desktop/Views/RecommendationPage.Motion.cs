using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Views.Controls;
using Microsoft.UI.Xaml;

namespace AniMeido.Plugin.Base.Views;

public sealed partial class RecommendationPage
{
    private readonly DesktopSectionMotion _previewMotion = new();
    private readonly DesktopSectionMotion _coverMotion = new();
    private bool _selectingCandidate;
    private (int AnimeId, int Index)? _pendingRemoval;

    private void SelectCandidate(RecommendationItem item, bool backward)
    {
        CancelPendingRestore();
        _selectingCandidate = true;
        try { ViewModel.SelectedItem = item; }
        finally { _selectingCandidate = false; }

        PlayCandidatePreview(backward);
    }

    private Task RunRemovalAsync(RecommendationItem item, Func<CancellationToken, Task> action)
        => RunActionAsync(async token =>
        {
            ExpectReplacement(item);
            try { await action(token); }
            finally { _pendingRemoval = null; }
        });

    private void ExpectReplacement(RecommendationItem item)
    {
        if (IsLoaded && RecommendationsPanel.Visibility == Visibility.Visible
            && Application.Current.Resources["DesktopMotionEnabled"] is true)
            _pendingRemoval = (item.Anime.ID, ViewModel.Items.IndexOf(item));
    }

    private void OnCandidateAppearanceChanged(object? sender, EventArgs args) => _pendingRemoval = null;

    private void OnCandidateSelectionChanged()
    {
        // 隐藏写入成功后先换选，再异步读取隐藏列表。只在换选这一帧接续预览，不能等整个操作返回。
        var pending = _pendingRemoval;
        _pendingRemoval = null;
        if (_selectingCandidate) return;
        var browse = ViewModel.BrowseState;
        if (pending is { } removed && ViewModel.SelectedItem is { } replacement
            && (browse.RemovedIds.Contains(removed.AnimeId) || browse.SkippedIds.Contains(removed.AnimeId)))
            PlayCandidatePreview(ViewModel.Items.IndexOf(replacement) < removed.Index);
        else
            StopCandidateMotion();
    }

    private void PlayCandidatePreview(bool backward)
    {
        _previewMotion.Play(SelectedPreviewContent, backward);
        _coverMotion.Play(DesktopRecommendationCover, backward);
    }

    private void OnCandidateInput(object sender, RoutedEventArgs args) => CancelPendingRestore();

    private void CancelPendingRestore()
    {
        // 切回推荐分区时可能还有一个排队的恢复操作，不能覆盖用户刚刚选择的位置。
        if (_restoring) _restorePending = _restoring = false;
    }

    private void StopCandidateMotion()
    {
        _pendingRemoval = null;
        CandidateScroll.StopScroll();
        _previewMotion.Stop();
        _coverMotion.Stop();
    }
}
