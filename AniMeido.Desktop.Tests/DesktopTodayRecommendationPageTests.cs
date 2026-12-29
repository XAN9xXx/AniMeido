using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.ViewModels;
using AniMeido.Plugin.Base.Views;
using Microsoft.Data.Sqlite;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Xunit;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using Microsoft.UI.Xaml.Media;
using AniMeido.Plugin.Base.Views.Controls;
using static AniMeido.Desktop.Tests.DesktopTestPages;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopTodayRecommendationPageTests
{
    [Fact]
    public Task TodayDefersNavigationReadsUntilThePageIsAttached()
        => UnoHeadlessTestHost.RunAsync(async _ =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var source = new Source();
            var page = fixture.Today(source);
            await page.OnNavigatedToAsync(null);
            try { Assert.Equal(0, source.ScheduleCalls); }
            finally { page.ViewModel.Theme.CancelLoad(); await page.ViewModel.Theme.PendingLoad; }
        });

    [Fact]
    public Task RecommendationDefersNavigationReadsUntilThePageIsAttached()
        => UnoHeadlessTestHost.RunAsync(async _ =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var source = new Source();
            var page = fixture.Recommendation(source, State());
            await page.OnNavigatedToAsync(null);
            Assert.Empty(page.ViewModel.Items);
            Assert.Equal(0, source.TagCalls);
        });

    [Fact]
    public Task RecentBrowseShelfSkipsEmptyLayoutAndScrollsWhenPopulated()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var page = fixture.Today(new Source());
            var history = new BrowseHistoryService(fixture.Factory);
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                var shelf = (ScrollViewer)page.FindName("RecentBrowseScroll");
                foreach (var width in new[] { 800, 1100, 680 })
                {
                    page.Width = width;
                    root.UpdateLayout();
                    Assert.Equal(Visibility.Collapsed, shelf.Visibility);
                }

                foreach (var id in Enumerable.Range(1, 8)) await history.RecordAsync(id, $"作品{id}");
                await page.RefreshAsync();
                root.UpdateLayout();
                Assert.Equal(Visibility.Visible, shelf.Visibility);
                await UnoVisualEvidence.WaitForAsync(() => shelf.ScrollableWidth > 0);
                shelf.ChangeView(120, null, null, true);
                await UnoVisualEvidence.WaitForAsync(() => shelf.HorizontalOffset > 0);

                await page.ViewModel.ClearBrowseHistoryAsync();
                root.UpdateLayout();
                Assert.Equal(Visibility.Collapsed, shelf.Visibility);
            }
            finally { await DetachAsync(root, page); await page.PendingActivation; await page.ViewModel.Theme.PendingLoad; }
        });

    [Fact]
    public Task TodayRejectsTheInterruptedScheduleWhenTheSamePageReturns()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            await new TrackingService(fixture.Factory).SetStatusAsync(2, AnimeTrackingStatus.Following);
            var delayed = new TaskCompletionSource<List<Anime>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var source = new Source { Schedule = (call, _) => call == 1 ? delayed.Task : Task.FromResult(new List<Anime> { Item(2) }) };
            var page = fixture.Today(source);
            try
            {
                await AttachAsync(root, page);
                var first = page.PendingActivation;
                Assert.Equal(1, source.ScheduleCalls);
                await DetachAsync(root, page);
                await AttachAsync(root, page);
                await page.PendingActivation;
                delayed.SetResult([Item(1)]);
                await first;
                Assert.Equal(2, source.ScheduleCalls);
                Assert.Equal(2, Assert.Single(page.ViewModel.PersonalBroadcasts).Anime.ID);
                Assert.False(page.ViewModel.IsLoading);
                Assert.Equal(Visibility.Collapsed, ((Border)page.FindName("PlaybackCard")).Visibility);
                Assert.Equal(Visibility.Collapsed, ((StackPanel)page.FindName("PlanFooter")).Visibility);
            }
            finally
            {
                delayed.TrySetResult([]);
                await DetachAsync(root, page);
                await page.PendingActivation;
                await page.ViewModel.Theme.PendingLoad;
            }
        });

    [Fact]
    public Task TodayRefreshKeepsOneInFlightReadAndFiltersTheWholeWeekToPersonalMarks()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            await new TrackingService(fixture.Factory).SetStatusAsync(1, AnimeTrackingStatus.Watching);
            var source = new Source { Schedule = (_, _) => Task.FromResult(new List<Anime> { Item(1), Item(2) }) };
            var page = fixture.Today(source);
            var delayed = new TaskCompletionSource<List<Anime>>(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                Assert.Equal(1, Assert.Single(page.ViewModel.PersonalBroadcasts).Anime.ID);
                Assert.All(page.ViewModel.BroadcastDays.SelectMany(day => day.Items), anime => Assert.Equal(1, anime.ID));
                source.Schedule = (_, _) => delayed.Task;
                var refresh = page.RefreshAsync();
                Assert.Same(refresh, page.RefreshAsync());
                Assert.Equal(2, source.ScheduleCalls);
                delayed.SetResult([Item(1)]);
                await refresh;
                Assert.False(page.ViewModel.IsLoading);
            }
            finally
            {
                delayed.TrySetResult([]);
                await DetachAsync(root, page);
                await page.PendingActivation;
                await page.ViewModel.Theme.PendingLoad;
            }
        });

    [Fact]
    public Task TodayRefreshKeepsScrollingDuringTheReadAndRestoresOnlyOnReturn()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var tracking = new TrackingService(fixture.Factory);
            var items = Enumerable.Range(1, 6).Select(Item).ToList();
            foreach (var item in items) await tracking.SetStatusAsync(item.ID, AnimeTrackingStatus.Watching);
            var delayed = new TaskCompletionSource<List<Anime>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var source = new Source { Schedule = (call, _) => call == 2 ? delayed.Task : Task.FromResult(items) };
            var page = fixture.Today(source);
            page.Width = 880;
            page.Height = 490;
            var scroll = (ScrollViewer)page.FindName("PageScroll");
            async Task ScrollTo(double y)
            {
                scroll.ChangeView(null, y, null, true);
                root.UpdateLayout();
                await UnoVisualEvidence.WaitForAsync(() => Math.Abs(scroll.VerticalOffset - y) < 1);
            }
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                await page.ViewModel.Theme.PendingLoad;
                root.UpdateLayout();
                Assert.True(scroll.ScrollableHeight >= 160);
                await ScrollTo(64);
                var refresh = page.RefreshAsync();
                await ScrollTo(160);
                delayed.SetResult(items);
                await refresh;
                await page.ViewModel.Theme.PendingLoad;
                root.UpdateLayout();
                Assert.InRange(scroll.VerticalOffset, 159, 161);

                await DetachAsync(root, page);
                await AttachAsync(root, page);
                await page.PendingActivation;
                root.UpdateLayout();
                Assert.InRange(scroll.VerticalOffset, 159, 161);
            }
            finally
            {
                delayed.TrySetResult(items);
                await DetachAsync(root, page);
                await page.PendingActivation;
                await page.ViewModel.Theme.PendingLoad;
            }
        });

    [Fact]
    public Task PlanOverlayMovesOneSurfaceAndRestoresItOnLeaveAndReturn()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var action = new ActionCenterService(fixture.Factory);
            foreach (var id in Enumerable.Range(1, 5))
                await action.UpsertPlanAsync(id, $"计划{id}", AnimePlanPriority.Normal, null, id);
            var page = fixture.Today(new Source());
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                root.UpdateLayout();
                var host = (Grid)page.FindName("PlanCard");
                var surface = (Grid)page.FindName("PlanVisual");
                await page.OpenPlansAsync();
                Assert.True(page.IsPlanDeckOpen);
                Assert.DoesNotContain(surface, host.Children);
                Assert.Same(surface, Assert.Single(((Canvas)page.FindName("PlanDismissCanvas")).Children));
                await page.OpenPlansAsync();
                Assert.Single(((Canvas)page.FindName("PlanDismissCanvas")).Children);

                var canceled = page.Dialogs.ShowAsync(new ContentDialog(), new CancellationToken(canceled: true));
                Assert.True(canceled.IsCompletedSuccessfully);
                Assert.Equal(ContentDialogResult.None, await canceled);
                Assert.True(page.IsPlanDeckOpen);
                await DetachAsync(root, page);
                Assert.False(page.IsPlanDeckOpen);
                Assert.Same(surface, Assert.Single(host.Children));
                await AttachAsync(root, page);
                await page.PendingActivation;
                Assert.Equal(5, page.ViewModel.Plans.Count);
                Assert.Same(surface, Assert.Single(host.Children));
            }
            finally
            {
                await DetachAsync(root, page);
                await page.PendingActivation;
                await page.ViewModel.Theme.PendingLoad;
            }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ASecondConfirmationIsRejectedAndLeavingClosesTheFirst(bool recommendation)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var today = recommendation ? null : fixture.Today(new Source());
            var feed = recommendation ? fixture.Recommendation(new Source(), State()) : null;
            Page page = today is not null ? today : feed!;
            Task<ContentDialogResult> Show(ContentDialog dialog, CancellationToken token = default)
                => today is not null ? today.Dialogs.ShowAsync(dialog, token) : feed!.Dialogs.ShowAsync(dialog, token);
            await AttachAsync(root, page);
            await (today?.PendingActivation ?? feed!.PendingActivation);
            try
            {
                var first = Show(new ContentDialog { Title = "确认操作", CloseButtonText = "取消" });
                Assert.False(first.IsCompleted);
                Assert.Equal(ContentDialogResult.None, await Show(new ContentDialog { Title = "重复弹窗" }));
                await DetachAsync(root, page);
                Assert.Equal(ContentDialogResult.None, await first);

                await AttachAsync(root, page);
                await (today?.PendingActivation ?? feed!.PendingActivation);
                using var canceled = new CancellationTokenSource();
                Assert.Equal(ContentDialogResult.None, await ConfirmAsync(canceled));
                Assert.Equal(ContentDialogResult.Primary, await ConfirmAsync(null));

                async Task<ContentDialogResult> ConfirmAsync(CancellationTokenSource? cancelBeforeClick)
                {
                    var dialog = new ContentDialog { Title = "确认操作", PrimaryButtonText = "确认", CloseButtonText = "取消" };
                    var result = Show(dialog, cancelBeforeClick?.Token ?? default);
                    Assert.False(result.IsCompleted);
                    await UnoVisualEvidence.WaitForAsync(() => dialog.IsLoaded);
                    if (feed is not null) Assert.False(feed.TryRefreshFromKeyboard(_ => { }));
                    cancelBeforeClick?.Cancel();
                    Invoke(Find<Button>(dialog, button => button.Name == "PrimaryButton"));
                    return await result.WaitAsync(TimeSpan.FromSeconds(5));
                }
            }
            finally
            {
                await DetachAsync(root, page);
                if (today is not null) await today.ViewModel.Theme.PendingLoad;
                if (feed is not null) await feed.PendingTags;
            }
        });

    [Fact]
    public Task RecommendationKeepsSelectionSectionAndHorizontalPositionOnReturn()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var state = State(30);
            state.SelectedAnimeId = 12;
            var mouse = new DesktopTestMouse(root);
            var page = fixture.Recommendation(new Source(), state);
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                var scroll = (ScrollViewer)page.FindName("CandidateScroll");
                await UnoVisualEvidence.WaitForAsync(() => scroll.ScrollableWidth > 420);
                scroll.ChangeView(420, null, null, true);
                await UnoVisualEvidence.WaitForAsync(() => Math.Abs(scroll.HorizontalOffset - 420) < 1);
                mouse.Click((ToggleButton)page.FindName("ProfileSectionButton"));
                Assert.Equal(RecommendationSection.Profile, state.Section);
                Assert.InRange(state.HorizontalOffset, 419, 421);
                await DetachAsync(root, page);
                await page.PendingTags;

                // 换一个页面实例，排除原来的 ScrollViewer 自己保留了位置。
                page = fixture.Recommendation(new Source(), state);
                await AttachAsync(root, page);
                await page.PendingActivation;
                Assert.Equal(12, page.ViewModel.SelectedItem?.Anime.ID);
                Assert.True(((ToggleButton)page.FindName("ProfileSectionButton")).IsChecked);
                Assert.Equal(Visibility.Visible, ((Grid)page.FindName("ProfilePanel")).Visibility);
                mouse.Click((ToggleButton)page.FindName("RecommendationsSectionButton"));
                var restored = (ScrollViewer)page.FindName("CandidateScroll");
                await UnoVisualEvidence.WaitForAsync(() => Math.Abs(restored.HorizontalOffset - 420) < 1);
                Assert.True(((ToggleButton)page.FindName("RecommendationsSectionButton")).IsChecked);
                Assert.Equal(Visibility.Collapsed, ((Grid)page.FindName("ProfilePanel")).Visibility);
                Assert.Equal(12, page.ViewModel.SelectedItem?.Anime.ID);
            }
            finally { await DetachAsync(root, page); await page.PendingTags; }
        });

    [Fact]
    public Task PreviewRendersTheNamedPrequelAndClearsItForTheNextWork()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var source = fixture.CreateRatingSource(new HttpClient(new PreviewRelationHandler())
                { BaseAddress = new Uri("https://api.animeido.com:38443") });
            var page = fixture.Recommendation(source, State(2));
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                await page.PendingTags;
                var expected = page.ViewModel.Items[0].Metadata + " · 前作《起点》";
                var metadata = Find<TextBlock>(page, text => text.Text == expected);
                Assert.Equal(TextWrapping.Wrap, metadata.TextWrapping);

                page.ViewModel.SelectedItem = page.ViewModel.Items[1];
                await page.PendingTags;
                Assert.Equal(page.ViewModel.Items[1].Metadata, metadata.Text);
                page.ViewModel.SelectedItem = page.ViewModel.Items[0];
                await page.PendingTags;
                Assert.Equal(expected, metadata.Text);
            }
            finally { await DetachAsync(root, page); await page.PendingTags; await page.PendingPrefetch; }
        });

    [Fact]
    public Task LateTagsForTheOldSelectionDoNotReplaceTheNewSelection()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var delayed = new TaskCompletionSource<List<Tag>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var source = new Source { Tags = (call, _) => call == 1 ? delayed.Task : Task.FromResult(new List<Tag> { new("新标签") }) };
            var page = fixture.Recommendation(source, State());
            try
            {
                await AttachAsync(root, page);
                while (source.TagCalls == 0) await Task.Delay(10);
                var first = page.PendingActivation;
                page.ViewModel.SelectedItem = page.ViewModel.Items[1];
                await page.PendingTags;
                delayed.SetResult([new("旧标签")]);
                await first;
                Assert.Equal(2, page.ViewModel.SelectedItem?.Anime.ID);
                Assert.Equal("新标签", Assert.Single(page.ViewModel.SelectedTags).Name);
                Assert.False(page.ViewModel.IsLoadingTags);
            }
            finally { delayed.TrySetResult([]); await DetachAsync(root, page); await page.PendingActivation; await page.PendingTags; }
        });

    [Fact]
    public Task HidingAndRestoringUseTheActualPageButtonsAndPersonalDatabase()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var page = fixture.Recommendation(new Source(), State());
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                Invoke((Button)page.FindName("HideSelectedButton"));
                await page.PendingOperation;
                Assert.DoesNotContain(page.ViewModel.Items, item => item.Anime.ID == 1);
                Assert.Equal(1, Assert.Single(page.ViewModel.HiddenAnime).AnimeId);
                Assert.Equal(2, page.ViewModel.SelectedItem?.Anime.ID);
                var service = fixture.Recommendations!;
                Assert.Equal(1, Assert.Single(await service.GetHiddenAnimeAsync()).AnimeId);
                var tab = (ToggleButton)page.FindName("HiddenSectionButton");
                new DesktopTestMouse(root).Click(tab);
                Assert.True(tab.IsChecked);
                var hidden = (Grid)page.FindName("HiddenPanel");
                Assert.Equal(Visibility.Visible, hidden.Visibility);
                Button? restore = null;
                await UnoVisualEvidence.WaitForAsync(() => (restore = UnoVisualEvidence.Descendants(hidden)
                    .OfType<Button>().SingleOrDefault(button => Equals(button.Content, "恢复")))?.IsLoaded == true);
                Invoke(restore!);
                await page.PendingOperation;
                Assert.Empty(await service.GetHiddenAnimeAsync());
                Assert.Empty(page.ViewModel.HiddenAnime);
                Assert.DoesNotContain(page.ViewModel.Items, item => item.Anime.ID == 1);
                Assert.Equal(2, page.ViewModel.SelectedItem?.Anime.ID);
            }
            finally { await DetachAsync(root, page); await page.PendingTags; }
        });

    [Fact]
    [Trait("Category", "Mechanism")]
    public Task AnAcceptedHideFinishesAfterLeavingWhileItsOldUiResultStaysDetached()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var page = fixture.Recommendation(new Source(), State());
            await AttachAsync(root, page);
            await page.PendingActivation;
            using (var blocker = await fixture.Factory.OpenAsync())
            using (blocker.BeginTransaction(deferred: false))
            {
                Invoke((Button)page.FindName("HideSelectedButton"));
                Assert.False(page.PendingOperation.IsCompleted);
                Invoke((Button)page.FindName("HideSelectedButton"));
                Assert.False(page.PendingOperation.IsCompleted);
                await DetachAsync(root, page);
                await AttachAsync(root, page);
                Assert.False(page.PendingActivation.IsCompleted);
            }
            try
            {
                await page.PendingOperation;
                await page.PendingActivation;
                Assert.Equal(1, Assert.Single(page.ViewModel.HiddenAnime).AnimeId);
                Assert.DoesNotContain(page.ViewModel.Items, item => item.Anime.ID == 1);
            }
            finally { await DetachAsync(root, page); await page.PendingTags; }
        });

    [Fact]
    public Task CancellingTheReadAfterACommittedHideDoesNotLogASaveFailure()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var log = new PageLog();
            var page = fixture.Recommendation(new Source(), State(), log);
            await AttachAsync(root, page);
            await page.PendingActivation;
            using var visit = new CancellationTokenSource();
            var cancelledAfterCommit = false;
            void OnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
            {
                if (args.PropertyName != nameof(RecommendationViewModel.HasItems)
                    || page.ViewModel.Items.Any(item => item.Anime.ID == 1)) return;
                cancelledAfterCommit = true;
                visit.Cancel();
                page.ViewModel.Suspend();
            }
            page.ViewModel.PropertyChanged += OnChanged;
            try
            {
                var item = page.ViewModel.Items[0];
                await page.ViewModel.RunActionAsync(token => page.ViewModel.HideAsync(item, token), visit.Token);
                Assert.True(cancelledAfterCommit);
                Assert.Equal(1, Assert.Single(await fixture.Recommendations!.GetHiddenAnimeAsync()).AnimeId);
                Assert.Empty(log.Errors);
            }
            finally
            {
                page.ViewModel.PropertyChanged -= OnChanged;
                await DetachAsync(root, page);
                await page.PendingTags;
            }
        });

    [Fact]
    public Task PreCancelledPreferenceAndLeavingTheConfirmationBothKeepPersonalData()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var page = fixture.Recommendation(new Source(), State());
            var feature = new RecommendationFeature(RecommendationFeatureKind.Tag, "科幻", "科幻");
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => page.ViewModel.SetPreferenceAsync(feature,
                RecommendationAdjustment.Like, new CancellationToken(canceled: true)));
            Assert.Empty(await fixture.Recommendations!.GetFeaturePreferencesAsync());
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                Invoke((Button)page.FindName("NotInterestedButton"));
                Assert.False(page.PendingOperation.IsCompleted);
                await DetachAsync(root, page);
                await page.PendingOperation;
                Assert.Null(await new TrackingService(fixture.Factory).GetStatusAsync(1));
                Assert.Empty(await fixture.Recommendations.GetHiddenAnimeAsync());
            }
            finally { await DetachAsync(root, page); await page.PendingTags; }
        });

    [Fact]
    [Trait("Category", "Mechanism")]
    public Task ADetachedAcceptedSaveFailureIsLoggedOnceAndTheReturnedPageCanSaveAgain()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var log = new PageLog();
            var page = fixture.Recommendation(new Source(), State(), log);
            await AttachAsync(root, page);
            await page.PendingActivation;
            using (var connection = await fixture.Factory.OpenAsync())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "CREATE TRIGGER reject_hidden BEFORE INSERT ON recommendation_hidden_anime BEGIN SELECT RAISE(ABORT, 'fixture save rejected'); END";
                await command.ExecuteNonQueryAsync();
            }
            using (var blocker = await fixture.Factory.OpenAsync())
            using (blocker.BeginTransaction(deferred: false))
            {
                Invoke((Button)page.FindName("HideSelectedButton"));
                await DetachAsync(root, page);
            }
            try
            {
                await page.PendingOperation;
                Assert.IsType<SqliteException>(Assert.Single(log.Errors));
                Assert.False(((InfoBar)page.FindName("StatusInfoBar")).IsOpen);
                using (var connection = await fixture.Factory.OpenAsync())
                using (var command = connection.CreateCommand())
                {
                    command.CommandText = "DROP TRIGGER reject_hidden";
                    await command.ExecuteNonQueryAsync();
                }
                await AttachAsync(root, page);
                await page.PendingActivation;
                Invoke((Button)page.FindName("HideSelectedButton"));
                await page.PendingOperation;
                Assert.Equal(1, Assert.Single(page.ViewModel.HiddenAnime).AnimeId);
                Assert.Single(log.Errors);
            }
            finally { await DetachAsync(root, page); await page.PendingTags; }
        });

    [Fact]
    public Task CandidateScrollingLoadsTheRemainingPagesWithoutDuplicatesOrChangingSelection()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var profile = new RecommendationFeatureProfile(new(RecommendationFeatureKind.Tag, "科幻", "科幻"), 2.5, null, [], IsSavedTag: true);
            var state = State(1);
            state.Profile = [profile];
            state.Snapshot = state.Snapshot! with { IsPersonalized = true, HasMore = true, RoundProfile = [profile] };
            var offsets = new ConcurrentQueue<int>();
            var source = new Source
            {
                Search = (offset, from, _) =>
                {
                    if (from is null) return Task.FromResult((new List<Anime>(), 0));
                    offsets.Enqueue(offset);
                    return Task.FromResult((Enumerable.Range(offset + 1, Math.Min(20, 45 - offset)).Select(Item).ToList(), 45));
                },
            };
            var page = fixture.Recommendation(source, state);
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                await Task.Delay(30);
                await page.PendingPrefetch;
                var scroll = (ScrollViewer)page.FindName("CandidateScroll");
                scroll.ChangeView(scroll.ScrollableWidth, null, null, true);
                await Task.Delay(30);
                await page.PendingPrefetch;
                for (var attempt = 0; attempt < 6 && page.ViewModel.HasMoreRecommendations; attempt++)
                {
                    scroll.ChangeView(scroll.ScrollableWidth, null, null, true);
                    await Task.Delay(20);
                    await page.PrefetchAsync();
                    await page.PendingPrefetch;
                }
                Assert.True(!page.ViewModel.HasMoreRecommendations,
                    $"count={page.ViewModel.Items.Count}; offsets={string.Join(',', offsets)}; error={page.ViewModel.LoadMoreError}");
                Assert.Equal(45, page.ViewModel.Items.Count);
                Assert.Equal(45, page.ViewModel.Items.Select(item => item.Anime.ID).Distinct().Count());
                Assert.Equal(1, page.ViewModel.SelectedItem?.Anime.ID);
                Assert.Equal(offsets.Count, offsets.Distinct().Count());
                var requests = offsets.Count;
                await page.PrefetchAsync();
                Assert.Equal(requests, offsets.Count);
            }
            finally { await DetachAsync(root, page); await page.PendingTags; await page.PendingPrefetch; }
        });

    [Fact]
    [Trait("Category", "Mechanism")]
    public Task AcceptedOnboardingCompletesTheWholeTagSelectionAfterLeaving()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var page = fixture.Recommendation(new Source(), State());
            await AttachAsync(root, page);
            await page.PendingActivation;
            page.ViewModel.SuggestedTags[0].IsSelected = true;
            page.ViewModel.SuggestedTags[1].IsSelected = true;
            var selected = page.ViewModel.SelectedOnboardingTags;
            using (var blocker = await fixture.Factory.OpenAsync())
            using (blocker.BeginTransaction(deferred: false))
            {
                var generate = (Button)page.FindName("GenerateFromTagsButton");
                generate.IsEnabled = true;
                Invoke(generate);
                Assert.False(page.PendingOperation.IsCompleted);
                await DetachAsync(root, page);
            }
            try
            {
                await page.PendingOperation;
                var saved = await fixture.Recommendations!.GetFeaturePreferencesAsync();
                Assert.Equal(selected.Order(), saved.Select(item => item.DisplayName).Order());
                Assert.All(saved, item => Assert.Equal(RecommendationAdjustment.Like, item.Adjustment));
            }
            finally { await DetachAsync(root, page); await page.PendingTags; }
        });

    [Fact]
    [Trait("Category", "Mechanism")]
    public Task ManagingRemindersExcludesPlanEditsBeforeTheDialogIsVisible()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var action = new ActionCenterService(fixture.Factory);
            await action.UpsertPlanAsync(1, "计划1", AnimePlanPriority.Normal, null, 0);
            await action.AddReminderAsync(PlanReminder.Absolute(1, DateTimeOffset.Now.AddDays(1)));
            var previous = DesktopPresentationPreferences.ShowPlanReminders;
            DesktopPresentationPreferences.Apply(DesktopPresentationPreferences.UseDetailedCatalogCards, true);
            var page = fixture.Today(new Source());
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                await page.ViewModel.Theme.PendingLoad;
                var edit = Find<Button>(page, button => Equals(button.Content, "调整计划"));
                var reminders = Find<DropDownButton>(page, button => Equals(button.Content, "提醒"));
                var menu = Assert.IsType<MenuFlyout>(reminders.Flyout);
                var manage = menu.Items.OfType<MenuFlyoutItem>().Single(item => item.Text == "管理提醒");
                using (await LockDatabaseAsync(fixture))
                {
                    Invoke(manage);
                    var pending = page.PendingOperation;
                    Assert.False(pending.IsCompleted);
                    Invoke(edit);
                    Invoke(manage);
                    Assert.Same(pending, page.PendingOperation);
                    Assert.Null(UnoVisualEvidence.OpenDialog(page));
                }

                var dialog = await UnoVisualEvidence.WaitForDialogAsync(page);
                Assert.Equal("管理《计划1》提醒", dialog.Title);
                dialog.Hide();
                await page.PendingOperation;
                Invoke(edit);
                Assert.Equal("调整《计划1》的计划", (await UnoVisualEvidence.WaitForDialogAsync(page)).Title);
            }
            finally
            {
                await DetachAsync(root, page);
                await page.PendingOperation;
                await page.ViewModel.Theme.PendingLoad;
                DesktopPresentationPreferences.Apply(DesktopPresentationPreferences.UseDetailedCatalogCards, previous);
            }
        });

    [Fact]
    [Trait("Category", "Mechanism")]
    public Task APlanSaveSurvivesARepeatedEditAndReentryWaitsForItsCommit()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var action = new ActionCenterService(fixture.Factory);
            await action.UpsertPlanAsync(1, "计划1", AnimePlanPriority.Normal, null, 0);
            var page = fixture.Today(new Source());
            await AttachAsync(root, page);
            await page.PendingActivation;
            await page.ViewModel.Theme.PendingLoad;
            var edit = Find<Button>(page, button => Equals(button.Content, "调整计划"));
            Invoke(edit);
            var dialog = await UnoVisualEvidence.WaitForDialogAsync(page);
            Assert.IsType<StackPanel>(dialog.Content).Children.OfType<NumberBox>().Single().Value = 31;
            using (var blocker = await LockDatabaseAsync(fixture))
            {
                Invoke(Find<Button>(dialog, button => button.Name == "PrimaryButton"));
                // 弹窗本身也算待完成的操作。等页面接收确认后再离开，才是在测保存而非取消弹窗。
                await UnoVisualEvidence.WaitForAsync(() => !page.Dialogs.IsOpen);
                var saving = page.PendingOperation;
                Assert.False(saving.IsCompleted);
                Invoke(edit);
                Assert.Same(saving, page.PendingOperation);
                Assert.False(page.Dialogs.IsOpen);
                await DetachAsync(root, page);
                await AttachAsync(root, page);
                Assert.False(page.PendingActivation.IsCompleted);
            }
            try
            {
                await page.PendingOperation;
                await page.PendingActivation;
                Assert.Equal(31, (await action.GetPlanAsync(1))!.SortOrder);
                Assert.Equal(31, Assert.Single(page.ViewModel.Plans).Plan.SortOrder);
            }
            finally { await DetachAsync(root, page); await page.ViewModel.Theme.PendingLoad; }
        });

    [Fact]
    [Trait("Category", "Mechanism")]
    public Task TagChoiceSaveIsRegisteredBeforeLeavingAndReturning()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var source = new Source { Tags = (_, _) => Task.FromResult(new List<Tag> { new("科幻"), new("冒险") }) };
            var page = fixture.Recommendation(source, State());
            await AttachAsync(root, page);
            await page.PendingActivation;
            ((Expander)page.FindName("TagPreferencesExpander")).IsExpanded = true;
            root.UpdateLayout();
            ComboBox? picker = null;
            await UnoVisualEvidence.WaitForAsync(() => (picker = UnoVisualEvidence.Descendants(page)
                .OfType<DesktopChoice>()
                .Where(item => item.Tag is RecommendationTagPreference { Name: "科幻" })
                .SelectMany(UnoVisualEvidence.Descendants).OfType<ComboBox>()
                .FirstOrDefault(item => item is { Visibility: Visibility.Visible, IsLoaded: true })) is not null);
            Assert.NotNull(picker);
            using (var blocker = await fixture.Factory.OpenAsync())
            using (blocker.BeginTransaction(deferred: false))
            {
                picker.SelectedIndex = 0;
                Assert.False(page.PendingOperation.IsCompleted);
                picker.SelectedIndex = 2;
                Assert.False(page.PendingOperation.IsCompleted);
                await DetachAsync(root, page);
                await AttachAsync(root, page);
                Assert.False(page.PendingActivation.IsCompleted);
            }
            try
            {
                await page.PendingOperation;
                await page.PendingActivation;
                Assert.Equal(RecommendationAdjustment.Like, Assert.Single(await fixture.Recommendations!.GetFeaturePreferencesAsync()).Adjustment);
                Assert.True(page.ViewModel.SelectedTags.Single(tag => tag.Name == "科幻").IsLiked);
            }
            finally { await DetachAsync(root, page); await page.PendingTags; }
        });

    [Fact]
    public Task CollapsedTagDeckKeepsRearFramesAndExpandedRowsRestoreKeyboardStops()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            var panel = new TodayPlanStackPanel { Width = 240, VisibleCardCount = 1, FanAngleStep = 1.5, HideRearContent = true };
            var faces = new List<StackPanel>();
            var buttons = new List<Button>();
            for (var index = 0; index < 5; index++)
            {
                var button = new Button { Content = $"标签{index}", IsTabStop = true };
                var face = new StackPanel { Name = "CardPackFace" };
                face.Children.Add(button);
                faces.Add(face); buttons.Add(button);
                panel.Children.Add(new Border { Height = 60, Child = face });
            }
            root.Children.Add(panel);
            await Task.Delay(20);
            root.UpdateLayout();
            Assert.Equal(1, panel.Children[1].Opacity);
            Assert.Equal(0, faces[1].Opacity);
            Assert.Equal(1.5, Assert.IsType<RotateTransform>(panel.Children[1].RenderTransform).Angle);
            Assert.False(buttons[1].IsTabStop);
            Assert.Equal(0, panel.Children[4].Opacity);
            panel.Expanded = true;
            root.UpdateLayout();
            Assert.All(faces, face => Assert.Equal(1, face.Opacity));
            Assert.All(buttons, button => Assert.True(button.IsTabStop));
            Assert.All(panel.Children, child => Assert.Equal(0, Assert.IsType<RotateTransform>(child.RenderTransform).Angle));
        });

    private sealed class PreviewRelationHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var json = request.RequestUri!.AbsolutePath switch
            {
                "/v1/works/1" => """{"data":{"id":1,"relatedWorks":[{"id":9,"relation":"prequel","title":"起点"}]}}""",
                "/v1/works/2" => """{"data":{"id":2}}""",
                _ => """{"items":[]}""",
            };
            var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(json) };
            response.Headers.Add("X-Data-Version", "20261112.1");
            return Task.FromResult(response);
        }
    }

    private sealed class PageLog : ILogger<RecommendationPage>
    {
        internal List<Exception?> Errors { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Error) Errors.Add(exception);
        }
    }
}
