using AniMeido.App.Services;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI.Input.Preview.Injection;
using Xunit;
using static AniMeido.Desktop.Tests.DesktopTodayRecommendationPageTests;
using static AniMeido.Desktop.Tests.UnoVisualEvidence;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class DesktopDialogPickerEscapeTests
{
    [Theory]
    [InlineData("Fluent11", true)]
    [InlineData("Fluent10", true)]
    [InlineData("Paper", true)]
    [InlineData("Paper", false)]
    public Task RatingPopupEscapesBeforeTheArchiveEditorAndLeavesDraftFieldsIntact(string style, bool motion)
        => WithThemeAsync(style, motion, async (root, fixture) =>
        {
            var page = fixture.Details(new Source());
            await page.OnNavigatedToAsync(1);
            await AttachAsync(root, page);
            try
            {
                await page.PendingActivation;
                Invoke((Button)page.FindName("PersonalArchiveButton"));
                var dialog = await DialogAsync(root);
                var fields = Assert.IsType<StackPanel>(dialog.Content).Children;
                var note = fields.OfType<TextBox>().Last();
                note.Text = "尚未保存的概要";
                Assert.True(note.Focus(FocusState.Keyboard));
                var rating = fields.OfType<NumberBox>().Single();
                rating.Value = 8.5;
                await EscapeChildAsync(root, dialog, rating);
                Assert.True(note.Focus(FocusState.Keyboard));
                await EscapeChildAsync(root, dialog, rating, hold: true);
                Assert.Equal("尚未保存的概要", note.Text);
                Assert.Equal(8.5, rating.Value);
                Invoke(Find<Button>(dialog, button => button.Name == "PrimaryButton"));
                await page.PendingOperation;
                var saved = await new ArchiveService(fixture.Factory).GetArchiveAsync(1);
                Assert.Equal("尚未保存的概要", saved?.SummaryNote);
                Assert.Equal(8.5, saved?.PersonalRating);
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Fact]
    public Task ArchiveRatingWithoutSpinnerPopupStillCancelsOnTheFirstEscape()
        => WithThemeAsync("Fluent11", true, async (root, fixture) =>
        {
            var archive = new ArchiveService(fixture.Factory);
            await archive.UpsertArchiveAsync(1, "作品1", 6, "原笔记");
            var page = fixture.Archives(new Source());
            await AttachAsync(root, page);
            try
            {
                await page.PendingActivation;
                await page.PendingRead;
                Invoke(Find<Button>(page, b => Equals(b.Content, "编辑档案")));
                var dialog = await DialogAsync(root);
                var number = Assert.IsType<StackPanel>(dialog.Content).Children.OfType<NumberBox>().Single();
                Assert.NotEqual(NumberBoxSpinButtonPlacementMode.Compact, number.SpinButtonPlacementMode);
                number.Value = 9;
                Click(root, Find<TextBox>(number, _ => true));
                new DesktopTestMouse(root).Key(VirtualKey.Escape);
                await WaitForAsync(() => !dialog.IsLoaded);
                Assert.Equal(6, (await archive.GetArchiveAsync(1))!.PersonalRating);
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Theory]
    [InlineData(false, "排序")]
    [InlineData(false, "目标日期")]
    [InlineData(true, "提前天数")]
    [InlineData(true, "提醒时间")]
    public Task FirstEscapeClosesOnlyTheActivePlanField(bool reminder, string field)
        => WithThemeAsync("Fluent11", true, async (root, fixture) =>
        {
            var action = new ActionCenterService(fixture.Factory);
            await action.UpsertPlanAsync(1, "计划1", AnimePlanPriority.Normal, DateOnly.FromDateTime(DateTime.Today.AddDays(5)), 10);
            var page = fixture.Today(new Source());
            await AttachAsync(root, page);
            try
            {
                await page.PendingActivation;
                await page.ViewModel.Theme.PendingLoad;
                if (reminder)
                {
                    var button = Find<DropDownButton>(page, b => Equals(b.Content, "提醒"));
                    var menu = Assert.IsType<MenuFlyout>(button.Flyout);
                    menu.ShowAt(button);
                    var add = menu.Items.OfType<MenuFlyoutItem>().Single(b => b.Text == "添加提醒");
                    await WaitForAsync(() => add.IsLoaded && add.ActualHeight > 0);
                    Click(root, add);
                }
                else Invoke(Find<Button>(page, b => Equals(b.Content, "调整计划")));
                var dialog = await DialogAsync(root);
                var fields = Assert.IsType<StackPanel>(dialog.Content).Children;
                var number = fields.OfType<NumberBox>().Single();
                number.Value = 3;
                await EscapeChildAsync(root, dialog, field switch
                {
                    "目标日期" => fields.OfType<CalendarDatePicker>().Single(),
                    "提醒时间" => fields.OfType<TimePicker>().Single(),
                    _ => number,
                });
                Assert.Equal(3, number.Value);
                new DesktopTestMouse(root).Key(VirtualKey.Escape);
                await WaitForAsync(() => !dialog.IsLoaded);
                await page.PendingOperation;
                Assert.Equal(10, (await action.GetPlanAsync(1))!.SortOrder);
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        });

    [Theory]
    [InlineData("Fluent11", "作品偏好", true)]
    [InlineData("Fluent10", "看番习惯", true)]
    [InlineData("Paper", "设备同步", true)]
    [InlineData("Paper", "作品偏好", false)]
    public Task SharedEditorsUseDesktopMotionAndCancelTheInnerChoiceBeforeTheDialog(string style, string title, bool motion)
        => WithThemeAsync(style, motion, async (root, fixture) =>
        {
            if (title == "作品偏好")
            {
                var page = fixture.Details(new Source());
                await page.OnNavigatedToAsync(1);
                await AttachAsync(root, page);
                try
                {
                    await page.PendingActivation;
                    await CheckAsync((Button)page.FindName("WorkPreferenceButton"));
                }
                finally { await DetachAsync(root, page); await page.PendingOperation; }
            }
            else if (title == "看番习惯")
            {
                var page = fixture.Recommendation(new Source(), State());
                await AttachAsync(root, page);
                try
                {
                    await page.PendingActivation;
                    page.ShowSection("profile");
                    await CheckAsync((Button)page.FindName("PreferenceHabitsButton"));
                }
                finally { await DetachAsync(root, page); await page.PendingOperation; await page.PendingTags; }
            }
            else
            {
                var page = fixture.DataSettings();
                await AttachAsync(root, page);
                try
                {
                    await page.PendingActivation;
                    await CheckAsync(Find<Button>(page, b => Equals(b.Content, "配对与同步")));
                }
                finally { await DetachAsync(root, page); }
            }

            async Task CheckAsync(Button open)
            {
                Invoke(open);
                var dialog = await OpeningDialogAsync(root);
                try
                {
                    Assert.Equal(title, dialog.Title);
                    var layer = Descendants(VisualTreeHelper.GetParent(dialog)).OfType<Panel>()
                        .Single(p => p.Children.Contains(dialog));
                    Assert.True(motion ? layer.Opacity is > 0 and < 1 : layer.Opacity == 1,
                        $"{title} 首帧透明度 {layer.Opacity}");
                    await WaitForAsync(() => layer.Opacity == 1);
                    if (title != "设备同步")
                    {
                        var choice = Find<ComboBox>(dialog, _ => true);
                        await EscapeChildAsync(root, dialog, choice);
                        // 原生下拉层关闭后，组合框会在下一次调度才同步展开状态。
                        await WaitForAsync(() => !choice.IsDropDownOpen);
                    }
                    new DesktopTestMouse(root).Key(VirtualKey.Escape);
                    if (motion) Assert.True(dialog.IsLoaded);
                    await WaitForAsync(() => !dialog.IsLoaded);
                    Assert.Equal(1, layer.Opacity);
                }
                finally { if (dialog.IsLoaded) dialog.Hide(); }
            }
        });

    private static async Task EscapeChildAsync(Grid root, ContentDialog dialog, Control field, bool hold = false)
    {
        var attempts = 0;
        dialog.Closing += (_, _) => attempts++;
        var editor = field is NumberBox ? Find<TextBox>(field, _ => true) : field;
        Click(root, editor);
        Popup? nested = null;
        await WaitForAsync(() => (nested = VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot)
            .FirstOrDefault(p => p.IsOpen && p.Child != dialog)) is not null);
        if (field is NumberBox number)
        {
            var input = Assert.IsType<TextBox>(editor);
            var saved = number.Value;
            var original = input.Text;
            input.Text = "7";
            Assert.NotEqual(original, input.Text);
            Assert.Equal(saved, number.Value);

            // 同一次按住会重复发出 KeyDown；NumberBox 到 KeyUp 才撤销未确认的文字。
            if (hold)
            {
                var keyboard = Assert.IsType<InputInjector>(InputInjector.TryCreate());
                keyboard.InjectKeyboardInput([
                    new() { VirtualKey = (ushort)VirtualKey.Escape },
                    new() { VirtualKey = (ushort)VirtualKey.Escape },
                    new() { VirtualKey = (ushort)VirtualKey.Escape },
                    new() { VirtualKey = (ushort)VirtualKey.Escape, KeyOptions = InjectedInputKeyOptions.KeyUp },
                ]);
            }
            else new DesktopTestMouse(root).Key(VirtualKey.Escape);
            Assert.Equal(0, attempts);
            Assert.Equal(saved, number.Value);
            Assert.Equal(original, input.Text);
            Assert.Same(input, FocusManager.GetFocusedElement(root.XamlRoot!));
        }
        else new DesktopTestMouse(root).Key(VirtualKey.Escape);
        await WaitForAsync(() => !nested!.IsOpen);
        Assert.Equal(0, attempts);
        Assert.True(dialog.IsLoaded);
    }

    private static async Task<ContentDialog> OpeningDialogAsync(Grid root)
    {
        ContentDialog? dialog = null;
        await WaitForAsync(() => (dialog = VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot)
            .Select(p => p.Child).OfType<ContentDialog>().SingleOrDefault()) is { IsLoaded: true });
        return dialog!;
    }

    private static async Task<ContentDialog> DialogAsync(Grid root)
    {
        var dialog = await OpeningDialogAsync(root);
        var body = Find<Border>(dialog, b => b.Name == "Container");
        await WaitForAsync(() => body.RenderTransform is null && body.ActualHeight > 0);
        return dialog;
    }

    private static void Click(Grid root, FrameworkElement target)
    {
        var point = target.TransformToVisual(root).TransformPoint(new(target.ActualWidth / 2, Math.Max(1, target.ActualHeight - 16)));
        var input = Assert.IsType<InputInjector>(InputInjector.TryCreate());
        input.InjectMouseInput([
            new() { MouseOptions = InjectedInputMouseOptions.Move, DeltaX = (int)point.X, DeltaY = (int)point.Y },
            new() { MouseOptions = InjectedInputMouseOptions.LeftDown },
            new() { MouseOptions = InjectedInputMouseOptions.LeftUp, TimeOffsetInMilliseconds = 30 },
        ]);
    }

    private static Task WithThemeAsync(string style, bool motion, Func<Grid, Fixture, Task> check)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            await store.SaveAsync(new DesktopSettings { VisualStyle = style, ShowPlanReminders = true });
            await using var theme = new ThemeService(store, null, () => motion);
            await theme.InitializeThemeAsync(root);
            await check(root, fixture);
        });
}
