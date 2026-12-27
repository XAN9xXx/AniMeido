using AniMeido.App.Services;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Views;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Reflection;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTodayRecommendationPageTests;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
[Trait("Category", "Mechanism")]
public sealed class PreferenceEditorTests
{
    [Fact]
    public Task HabitsRequireSeparateRatingRangesAndApplyAtNextRefresh()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var preferences = new PreferenceService(fixture.Factory);
            var state = State();
            var page = fixture.Recommendation(new Source(), state);
            try
            {
                await AttachAsync(root, page);
                await page.PendingActivation;
                page.ShowSection("profile");
                var edit = (Button)page.FindName("PreferenceHabitsButton");
                Invoke(edit);
                var dialog = await OpenDialogAsync(page);
                var completion = Find<ComboBox>(dialog, box => box.Name == "Completion");
                var like = Find<ComboBox>(dialog, box => box.Name == "LikeFrom");
                var dislike = Find<ComboBox>(dialog, box => box.Name == "DislikeThrough");
                completion.SelectedItem = "通常代表喜欢";
                like.SelectedIndex = 15;
                dislike.SelectedIndex = 15;
                Assert.False(dialog.IsPrimaryButtonEnabled);
                dislike.SelectedIndex = 9;
                Assert.True(dialog.IsPrimaryButtonEnabled);
                Assert.Equal(default(PreferenceHabits), await preferences.GetHabitsAsync());
                Invoke(Find<Button>(dialog, button => button.Name == "PrimaryButton"));
                await page.PendingOperation;
                var expected = new PreferenceHabits(CompletionHabit.UsuallyLike, 7.5, 4.5);
                Assert.Equal(expected, await preferences.GetHabitsAsync());
                Assert.True(state.HasPendingPreferences);

                Invoke(edit);
                dialog = await OpenDialogAsync(page);
                Assert.Equal(15, Find<ComboBox>(dialog, box => box.Name == "LikeFrom").SelectedIndex);
                Find<ComboBox>(dialog, box => box.Name == "LikeFrom").SelectedIndex = 0;
                dialog.Hide();
                await page.PendingOperation;
                Assert.Equal(expected, await preferences.GetHabitsAsync());
            }
            finally
            {
                await DetachAsync(root, page);
                await page.PendingOperation;
                await page.PendingTags;
            }
        });

    [Fact]
    public Task WorkFeedbackIsIndependentOfMarkAndRatingAndCanBeCleared()
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var archive = new ArchiveService(fixture.Factory);
            var tracking = new TrackingService(fixture.Factory);
            await archive.SetPersonalRatingAsync(1, "作品1", 8);
            await tracking.SetStatusAsync(1, AnimeTrackingStatus.Completed);
            var page = fixture.Details(new Source());
            try
            {
                await page.OnNavigatedToAsync(1);
                await AttachAsync(root, page);
                await page.PendingActivation;
                var edit = (Button)page.FindName("WorkPreferenceButton");
                Invoke(edit);
                var dialog = await OpenDialogAsync(page);
                var attitude = Find<ComboBox>(dialog, box => box.Name == "Attitude");
                Assert.Equal("未设置", attitude.SelectedItem);
                attitude.SelectedItem = "无感";
                Find<CheckBox>(dialog, _ => true).IsChecked = false;
                Invoke(Find<Button>(dialog, button => button.Name == "PrimaryButton"));
                await page.PendingOperation;
                Assert.Equal(new WorkPreference(WorkAttitude.Neutral, true), await archive.Preferences.GetWorkAsync(1));

                Invoke(edit);
                dialog = await OpenDialogAsync(page);
                attitude = Find<ComboBox>(dialog, box => box.Name == "Attitude");
                Assert.Equal("无感", attitude.SelectedItem);
                Assert.False(Find<CheckBox>(dialog, _ => true).IsChecked);
                attitude.SelectedItem = "未设置";
                Find<CheckBox>(dialog, _ => true).IsChecked = true;
                Invoke(Find<Button>(dialog, button => button.Name == "PrimaryButton"));
                await page.PendingOperation;
                Assert.Equal(default(WorkPreference), await archive.Preferences.GetWorkAsync(1));
                Assert.Equal(8, (await archive.GetArchiveAsync(1))!.PersonalRating);
                Assert.Equal(AnimeTrackingStatus.Completed, await tracking.GetStatusAsync(1));
            }
            finally
            {
                await DetachAsync(root, page);
                await page.PendingOperation;
            }
        });

    [Theory]
    [InlineData("PersonalArchiveButton")]
    [InlineData("WorkPreferenceButton")]
    [InlineData("PreferenceHabitsButton")]
    public Task AsyncEditorsRememberTheirTriggerEvenWithoutAPendingPointer(string name)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var settings = new DesktopSettingsStore(fixture);
            await settings.SaveAsync(new DesktopSettings { VisualStyle = "Fluent11" });
            await using var theme = new ThemeService(settings, null, () => true);
            await theme.InitializeThemeAsync(root);
            Page page = name == "PreferenceHabitsButton"
                ? fixture.Recommendation(new Source(), State()) : fixture.Details(new Source());
            ContentDialog? dialog = null;
            try
            {
                if (page is AnimeDetailPage details) await details.OnNavigatedToAsync(1);
                await AttachAsync(root, page);
                if (page is RecommendationPage recommendation)
                {
                    await recommendation.PendingActivation;
                    recommendation.ShowSection("profile");
                }
                else await ((AnimeDetailPage)page).PendingActivation;
                root.UpdateLayout();
                var button = (Button)page.FindName(name);
                // 延迟创建的面板已测量并不代表按钮已 Loaded。等到可交互再模拟键盘调用。
                await UnoVisualEvidence.WaitForAsync(() => button.IsLoaded);
                Assert.True(button.ActualWidth > 0);
                var center = button.TransformToVisual(root).TransformPoint(new(button.ActualWidth / 2, button.ActualHeight / 2));
                // Invoke 只发出按钮动作，不依赖仍存在的 PointerReleased 或最新的光标。
                Invoke(button);
                dialog = await OpenDialogAsync(page);
                dialog.UpdateLayout();
                var body = Find<Border>(dialog, part => part.Name == "Container");
                var pose = Assert.IsType<CompositeTransform>(body.RenderTransform);
                Assert.InRange(pose.ScaleX, .94, .99999);
                Assert.Equal(Math.Sign(center.X - root.ActualWidth / 2), Math.Sign(pose.TranslateX));
            }
            finally
            {
                dialog?.Hide();
                await DetachAsync(root, page);
                if (page is RecommendationPage recommendation)
                {
                    await recommendation.PendingOperation;
                    await recommendation.PendingTags;
                }
                else await ((AnimeDetailPage)page).PendingOperation;
            }
        });

    private static async Task<ContentDialog> OpenDialogAsync(Page page)
    {
        var field = page.GetType().GetField("_dialog", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (field.GetValue(page) is not ContentDialog { IsLoaded: true } && DateTime.UtcNow < deadline)
            await Task.Delay(10);
        return Assert.IsAssignableFrom<ContentDialog>(field.GetValue(page));
    }
}
