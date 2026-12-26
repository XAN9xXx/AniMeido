using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using Microsoft.UI.Xaml.Controls;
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

    private static async Task<ContentDialog> OpenDialogAsync(Page page)
    {
        var field = page.GetType().GetField("_dialog", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (field.GetValue(page) is not ContentDialog { IsLoaded: true } && DateTime.UtcNow < deadline)
            await Task.Delay(10);
        return Assert.IsAssignableFrom<ContentDialog>(field.GetValue(page));
    }
}
