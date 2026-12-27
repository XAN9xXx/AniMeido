using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Views;
using AniMeido.Contracts.Models;
using AniMeido.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Reflection;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTodayRecommendationPageTests;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopRecommendationReturnTests
{
    [Theory]
    [InlineData(DesktopVisualStyle.Fluent11, true)]
    [InlineData(DesktopVisualStyle.Fluent10, true)]
    [InlineData(DesktopVisualStyle.Fluent10, false)]
    [InlineData(DesktopVisualStyle.Paper, true)]
    [InlineData(DesktopVisualStyle.Paper, false)]
    public Task ColdRecommendationsShowProgressWithoutMovingTheTabsOrCoveringOtherSections(DesktopVisualStyle style, bool motion)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var settings = new DesktopSettingsStore(fixture);
            await settings.SaveAsync(new DesktopSettings { VisualStyle = style.ToString() });
            await using var theme = new ThemeService(settings, null, () => motion);
            await theme.InitializeThemeAsync(root);
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var reply = new TaskCompletionSource<List<Anime>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var page = fixture.Recommendation(new Source
            {
                Seasonal = token => { started.TrySetResult(); return reply.Task.WaitAsync(token); },
                Search = (_, from, _) => Task.FromResult((from is null ? new List<Anime>() : [Item(1)], from is null ? 0 : 1)),
            }, new());
            page.Width = motion ? 1080 : 760;
            page.Height = 680;
            var tabs = (FrameworkElement)page.FindName("RecommendationsSectionButton");
            var bar = (InfoBar)page.FindName("StatusInfoBar");
            var empty = (FrameworkElement)page.FindName("EmptyRecommendations");
            bool opened = false;
            bar.RegisterPropertyChangedCallback(InfoBar.IsOpenProperty, (_, _) => opened |= bar.IsOpen);
            try
            {
                await AttachAsync(root, page);
                await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                root.UpdateLayout();
                Assert.Same(page.FindName("SectionBody"), page.LoadSurface.ReadyTarget);
                var y = tabs.TransformToVisual(page).TransformPoint(default).Y;
                var loader = page.FindName("LoadingOverlay") as FrameworkElement;
                bool waiting = loader is { IsLoaded: true, Visibility: Visibility.Visible, ActualHeight: > 0 }
                    && empty.Visibility == Visibility.Collapsed && !((ProgressRing)page.FindName("RecommendationBusyRing")).IsActive;
                page.ShowSection("profile");
                root.UpdateLayout();
                Assert.Equal(Visibility.Visible, ((Grid)page.FindName("ProfilePanel")).Visibility);
                if (loader != null)
                    Assert.Contains(loader, UnoVisualEvidence.Descendants((Grid)page.FindName("RecommendationsPanel")));
                page.ShowSection("recommendations");
                // 首批作品比画像先发布。此刻“选择偏好标签”还可能消失，不能提前露出正文。
                bool? holding = null;
                page.ViewModel.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(page.ViewModel.HasItems) && page.ViewModel.HasItems)
                        holding ??= loader?.Visibility == Visibility.Visible;
                };
                await UnoVisualEvidence.WaitForAsync(() => loader is { Visibility: Visibility.Visible, Opacity: > .99 });
                bool fading = false;
                void Observe(object? sender, object args)
                    => fading |= !page.ViewModel.IsBusy && loader is { Visibility: Visibility.Visible, Opacity: > .01 and < .99 };
                CompositionTarget.Rendering += Observe;
                try
                {
                    reply.SetResult([Item(1)]);
                    await page.PendingActivation;
                    await UnoVisualEvidence.WaitForAsync(() => loader!.Visibility == Visibility.Collapsed);
                }
                finally { CompositionTarget.Rendering -= Observe; }
                Assert.Equal(motion, fading);
                root.UpdateLayout();
                Assert.NotNull(page.ViewModel.SelectedItem);
                double after = tabs.TransformToVisual(page).TransformPoint(default).Y;
                Assert.True(waiting && !opened && Math.Abs(y - after) < 1,
                    $"正文有加载提示={waiting}，顶部信息栏曾弹出={opened}，标签栏 Y={y} → {after}");
                Assert.True(holding, "画像尚未发布就已露出正文");
                Assert.Equal(Visibility.Collapsed, empty.Visibility);
                Assert.Equal(page.ViewModel.Message, ((TextBlock)page.FindName("InitialNotice")).Text);
                page.ViewModel.ReportError("请重试。");
                Assert.True(bar.IsOpen);
                Assert.Equal(InfoBarSeverity.Error, bar.Severity);
            }
            finally
            {
                reply.TrySetResult([]);
                await DetachAsync(root, page);
                await page.PendingActivation;
                await page.PendingPrefetch;
            }
        });

    [Fact]
    public Task RefreshingCachedRecommendationsRestoresSelectionAndPositionBeforeTheNetworkReturns()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var reply = new TaskCompletionSource<List<Anime>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var state = State(12);
            state.Snapshot = state.Snapshot! with { GeneratedAt = DateTimeOffset.UtcNow.AddDays(-7) };
            state.SelectedAnimeId = 4;
            state.VerticalOffset = 205;
            var page = fixture.Recommendation(new Source
            {
                Seasonal = ct => { started.TrySetResult(); return reply.Task.WaitAsync(ct); }
            }, state);
            page.Width = 810;
            page.Height = 680;
            try
            {
                await AttachAsync(root, page);
                await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                var shelf = (ScrollViewer)page.FindName("CandidateScroll");
                await UnoVisualEvidence.WaitForAsync(() => shelf.ScrollableWidth > 205
                    && ((Grid)page.FindName("LoadingOverlay")).Visibility == Visibility.Collapsed);
                Assert.True(page.ViewModel.IsRefreshing);
                Assert.Equal(4, page.ViewModel.SelectedItem?.Anime.ID);
                Assert.Same(page.FindName("SectionBody"), page.LoadSurface.ReadyTarget);
                Assert.InRange(shelf.HorizontalOffset, 204, 206);
            }
            finally
            {
                reply.TrySetResult([]);
                await page.PendingActivation;
                await DetachAsync(root, page);
                await page.PendingPrefetch;
            }
        });

    [Fact]
    public Task RecommendationDefersSecondarySectionsUntilFirstOpenAndKeepsThemOnReturn()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var page = fixture.Recommendation(new Source(), State());
            var host = (Grid)page.FindName("SectionBody");
            string[] Panels() => host.Children.OfType<Grid>().Select(child => child.Name).ToArray();
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                Assert.Equal(["RecommendationsPanel"], Panels());
                page.ShowSection("hidden");
                root.UpdateLayout();
                Assert.Equal(["RecommendationsPanel", "HiddenPanel"], Panels());
                var hidden = Assert.IsType<Grid>(page.FindName("HiddenPanel"));
                Assert.Equal(Visibility.Visible, hidden.Visibility);
                page.ShowSection("profile");
                root.UpdateLayout();
                Assert.Equal(Visibility.Collapsed, hidden.Visibility);
                Assert.True(((Button)page.FindName("PreferenceHabitsButton")).ActualWidth > 0);
                page.ShowSection("hidden");
                Assert.Same(hidden, page.FindName("HiddenPanel"));
                Assert.Equal(Visibility.Visible, hidden.Visibility);
            }
            finally { await DetachAsync(root, page); await page.PendingTags; }
        });

    [Fact]
    public Task ReopeningVisibleRecommendationsDoesNotPutTheLoaderOverTheSavedSelection()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var state = State(10);
            state.SelectedAnimeId = 3;
            var page = fixture.Recommendation(new Source(), state);
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                await DetachAsync(root, page);
                var loader = (FrameworkElement)page.FindName("LoadingOverlay");
                bool covered = false;
                loader.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => covered |= loader.Visibility == Visibility.Visible);
                await AttachAsync(root, page);
                await page.PendingActivation;
                Assert.Equal(3, page.ViewModel.SelectedItem?.Anime.ID);
                Assert.False(covered);
                Assert.Equal(Visibility.Collapsed, loader.Visibility);
            }
            finally { await DetachAsync(root, page); await page.PendingTags; }
        });

    [Fact]
    public Task RefreshAfterEditingATagReconsidersVisibleCandidatesBeforeRotating()
        => UnoHeadlessTestHost.RunAsync(async _ =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var source = new Source
            {
                Seasonal = _ => Task.FromResult(new List<Anime> { Item(1) }),
                Search = (_, from, _) => Task.FromResult((from is null ? new List<Anime>() : [Item(1)], from is null ? 0 : 1)),
            };
            var state = new RecommendationBrowseState();
            var model = fixture.Recommendation(source, state).ViewModel;
            await model.LoadAsync();
            Assert.False(Assert.Single(model.Items).IsPersonalized);
            var tag = new RecommendationFeature(RecommendationFeatureKind.Tag, "校园", "校园");
            await model.SetPreferenceAsync(tag, RecommendationAdjustment.Like);
            Assert.True(state.HasPendingPreferences);
            Assert.True(await model.RefreshAsync(preferNewBatch: true));
            Assert.False(state.HasPendingPreferences);
            Assert.Contains("设为了喜欢", Assert.Single(model.Items).PrimaryReason);
            await model.SetPreferenceAsync(tag, null);
            Assert.Empty(model.Profile);
            Assert.True(model.IsColdStart);
        });

    [Fact]
    [Trait("Category", "Mechanism")]
    public Task CachedProfileRestoresExamplesAndDistinguishesNeutralFromMissing()
        => UnoHeadlessTestHost.RunAsync(async _ =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var source = new Source
            {
                Tags = (_, _) => Task.FromResult(new List<Tag> { new("校园") }),
                Search = (_, from, _) => Task.FromResult((from is null ? new List<Anime>() : [Item(100)], from is null ? 0 : 1)),
            };
            var first = fixture.Recommendation(source, new()).ViewModel;
            var service = fixture.Recommendations!;
            var tracking = new TrackingService(fixture.Factory);
            foreach (var id in Enumerable.Range(1, 5))
                await tracking.SetStatusAsync(id, AnimeTrackingStatus.Completed);
            await service.Preferences.SetWorkAsync(1, new(WorkAttitude.Like));
            await service.Preferences.SetWorkAsync(2, new(WorkAttitude.Neutral));
            await service.Preferences.SetWorkAsync(3, new(WorkAttitude.Dislike));
            await service.Preferences.SetWorkAsync(4, new(WorkAttitude.Like, true));
            Assert.True(await first.RefreshAsync());
            var state = new RecommendationBrowseState();
            var restored = fixture.Recommendation(new Source(), state).ViewModel;
            await restored.LoadAsync();
            Assert.Contains("喜欢 1 部、无感 1 部、不喜欢 1 部、未表态 1 部", restored.TasteSummary);
            Assert.Contains("3 部已表态作品中，3 部有题材资料", restored.TasteSummary);
            Assert.Equal(first.TasteSummary, restored.TasteSummary);
            var profile = Assert.Single(restored.Profile);
            Assert.Contains("喜欢《作品1》", profile.EvidenceText);
            Assert.Contains("不喜欢《作品3》", profile.EvidenceText);
            Assert.DoesNotContain("作品4", profile.EvidenceText);
            Assert.Equal(profile, Assert.Single(state.Profile));
            restored.Suspend();
            await restored.LoadAsync();
            Assert.Equal(first.TasteSummary, restored.TasteSummary);
            Assert.Equal(profile, Assert.Single(restored.Profile));
        });

    [Fact]
    [Trait("Category", "Mechanism")]
    public Task CancellingViewModelDuringCacheWriteKeepsTheBatchForTheNextVisit()
        => UnoHeadlessTestHost.RunAsync(async _ =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var state = State();
            var source = new Source { Search = (offset, from, _) => Task.FromResult((from is not null ? Enumerable.Range(1, 21).Skip(offset).Take(20).Select(Item).ToList() : [], from is not null ? 21 : 0)) };
            var model = fixture.Recommendation(source, state).ViewModel;
            var service = fixture.Recommendations!;
            await service.SetFeaturePreferenceAsync(new(RecommendationFeatureKind.Tag, "A", "A"), RecommendationAdjustment.Like);
            state.Snapshot = (await service.RefreshAsync())!.Snapshot;
            state.Profile = state.Snapshot.RoundProfile!;
            Assert.Equal(20, state.Snapshot.Items.Count);
            await model.LoadAsync();
            state.SelectedAnimeId = 2; state.Section = "profile"; state.VerticalOffset = 73; state.HasPendingPreferences = true;
            var gate = (SemaphoreSlim)typeof(CacheService).GetField("_mutationGate", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(fixture.RecommendationCache)!;
            using var cancellation = new CancellationTokenSource();
            await gate.WaitAsync();
            Task? loading = null;
            try
            {
                loading = model.LoadMoreAsync(cancellation.Token);
                var queued = typeof(SemaphoreSlim).GetField("m_asyncHead", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var deadline = DateTime.UtcNow.AddSeconds(10);
                while (queued.GetValue(gate) is null && !loading.IsCompleted && DateTime.UtcNow < deadline) await Task.Delay(10);
                Assert.NotNull(queued.GetValue(gate));
                cancellation.Cancel(); model.Suspend();
            }
            finally { gate.Release(); if (loading is not null) await loading; }
            Assert.Equal(20, state.Snapshot.Items.Count);
            Assert.Equal(21, (await service.GetCachedSnapshotAsync(true))!.Items.Count);
            await model.LoadAsync();
            Assert.Equal(21, model.Items.Count); Assert.False(model.HasMoreRecommendations);
            Assert.Equal(2, model.SelectedItem!.Anime.ID);
            Assert.True(state.HasPendingPreferences); Assert.Equal("profile", state.Section); Assert.Equal(73, state.VerticalOffset);
        });

    [Fact]
    public Task ReturningRestoresACommittedBatchThatTheOldVisitDidNotApply()
        => UnoHeadlessTestHost.RunAsync(async _ =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var state = State();
            RecommendationFeatureProfile profile = new(new(RecommendationFeatureKind.Tag, "A", "A"), 2, null, []);
            state.Snapshot = state.Snapshot! with { IsPersonalized = true, HasMore = true, RoundProfile = [profile] };
            state.SelectedAnimeId = 2; state.SkippedIds.Add(3); state.HasPendingPreferences = true; state.Section = "profile"; state.VerticalOffset = 73;
            var source = new Source { Search = (offset, from, _) => Task.FromResult((from is not null && offset == 0 ? new List<AniMeido.Contracts.Models.Anime> { Item(4) } : [], from is not null ? 1 : 0)) };
            var model = fixture.Recommendation(source, state).ViewModel;
            await model.LoadAsync();
            model.Suspend();
            var batch = await fixture.Recommendations!.LoadMoreAsync(state.Snapshot, state.SkippedIds);
            Assert.Contains(batch.Items, item => item.Anime.ID == 4);
            Assert.DoesNotContain(state.Snapshot.Items, item => item.Anime.ID == 4);
            await model.LoadAsync();
            Assert.Equal(new[] { 1, 2, 4 }, model.Items.Select(item => item.Anime.ID));
            Assert.Equal(2, model.SelectedItem!.Anime.ID); Assert.False(model.HasMoreRecommendations);
            Assert.True(state.HasPendingPreferences); Assert.Equal("profile", state.Section); Assert.Equal(73, state.VerticalOffset);
        });

    [Fact]
    public Task LoadMoreReconcilesVisibleItemsWithSnapshotAndKeepsBrowsePreferences()
        => UnoHeadlessTestHost.RunAsync(async _ =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var state = State();
            RecommendationFeatureProfile profile = new(new(RecommendationFeatureKind.Tag, "A", "A"), 2, null, []);
            state.Snapshot = state.Snapshot! with { IsPersonalized = true, HasMore = true, RoundProfile = [profile] };
            state.HasPendingPreferences = true; state.VerticalOffset = 73; state.Section = "profile";
            var source = new Source { Search = (offset, from, _) => Task.FromResult((from is not null && offset == 0 ? new List<AniMeido.Contracts.Models.Anime> { Item(4) } : [], from is not null ? 1 : 0)) };
            var model = fixture.Recommendation(source, state).ViewModel;
            await model.LoadAsync();
            model.SelectedItem = model.Items.Single(item => item.Anime.ID == 1);
            await model.ToggleFollowingAsync(model.SelectedItem, CancellationToken.None);
            await model.LoadMoreAsync();
            Assert.Equal(new[] { 2, 3, 4 }, model.Items.Select(item => item.Anime.ID));
            Assert.Equal(model.Items.Select(item => item.Anime.ID), state.Snapshot!.Items.Select(item => item.Anime.ID));
            Assert.Equal(2, model.SelectedItem!.Anime.ID);
            Assert.Equal(73, state.VerticalOffset); Assert.Equal("profile", state.Section); Assert.True(state.HasPendingPreferences);
        });

    [Fact]
    public Task RatingInDetailsIsExcludedWhenReturningToTheRetainedRecommendationPage()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var state = State(); state.SelectedAnimeId = 2; state.HasPendingPreferences = true; state.SkippedIds.Add(3);
            var feature = new RecommendationFeature(RecommendationFeatureKind.Tag, "旅行", "旅行");
            state.Profile = [new(feature, 2, RecommendationAdjustment.Like, [])];
            var feed = fixture.Recommendation(new Source(), state);
            var details = fixture.Details(new Source());
            try
            {
                await AttachAsync(root, feed); await feed.PendingActivation;
                feed.ShowSection("profile"); state.VerticalOffset = 73;
                await DetachAsync(root, feed);
                await details.OnNavigatedToAsync(2); await AttachAsync(root, details); await details.PendingActivation;
                Invoke((Button)details.FindName("PersonalArchiveButton"));
                var field = typeof(AnimeDetailPage).GetField("_dialog", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var deadline = DateTime.UtcNow.AddSeconds(5);
                while (field.GetValue(details) is null && DateTime.UtcNow < deadline) await Task.Delay(10);
                var dialog = Assert.IsType<ContentDialog>(field.GetValue(details)); await Task.Delay(20);
                Assert.IsType<StackPanel>(dialog.Content).Children.OfType<NumberBox>().Single().Value = 8.5;
                Invoke(Find<Button>(dialog, b => b.Name == "PrimaryButton")); await details.PendingOperation;
                await DetachAsync(root, details);
                await AttachAsync(root, feed); await feed.PendingActivation;
                Assert.Equal(1, Assert.Single(feed.ViewModel.Items).Anime.ID);
                Assert.Equal(new[] { 1, 3 }, state.Snapshot!.Items.Select(item => item.Anime.ID));
                Assert.Equal("profile", state.Section); Assert.Equal(73, state.VerticalOffset);
                Assert.True(state.HasPendingPreferences); Assert.Contains(3, state.SkippedIds);
                Assert.Equal(RecommendationAdjustment.Like, Assert.Single(feed.ViewModel.Profile).Adjustment);
            }
            finally
            {
                await DetachAsync(root, feed); await DetachAsync(root, details);
                await feed.PendingActivation; await feed.PendingTags; await feed.PendingPrefetch; await details.PendingOperation;
            }
        });

    [Fact]
    public Task ACancelledMemoryFilterCannotPublishOverTheNextVisitAndKeepsContinuationState()
        => UnoHeadlessTestHost.RunAsync(async _ =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var state = State(); state.Snapshot = state.Snapshot! with { HasMore = true };
            state.Section = "profile"; state.VerticalOffset = 73; state.HasPendingPreferences = true;
            var source = new Source(); var page = fixture.Recommendation(source, state); var model = page.ViewModel;
            using var oldVisit = new CancellationTokenSource();
            Task oldLoad;
            using (var blocker = await LockDatabaseAsync(fixture))
            {
                oldLoad = model.LoadAsync(oldVisit.Token);
                await Task.Delay(20); oldVisit.Cancel(); model.Suspend();
                state.Snapshot = state.Snapshot with { Items = [state.Snapshot.Items[2]] };
                state.SelectedAnimeId = 3;
            }
            await oldLoad; await model.LoadAsync();
            Assert.Equal(3, Assert.Single(model.Items).Anime.ID); Assert.Equal(3, model.SelectedItem!.Anime.ID);
            Assert.True(model.HasMoreRecommendations); Assert.True(state.HasPendingPreferences);
            Assert.Equal(73, state.VerticalOffset); Assert.Equal("profile", state.Section);
            Assert.Equal(0, source.DetailCalls); Assert.Equal(0, source.TagCalls); Assert.Equal(0, source.ScheduleCalls);
        });
}
