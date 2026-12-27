using AniMeido.App.Services;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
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
    [InlineData("Paper", "Light")]
    [InlineData("Fluent11", "Light")]
    [InlineData("Fluent10", "Light")]
    [InlineData("Paper", "Dark")]
    [InlineData("Fluent11", "Dark")]
    [InlineData("Fluent10", "Dark")]
    public Task ManualWatchShowsAllNumberFieldLabelsInTheCurrentTextColor(string style, string appearance)
        => WithThemeAsync(style, true, async (root, fixture) =>
        {
            await new ArchiveService(fixture.Factory).UpsertArchiveAsync(1, "作品1", 6, "原笔记");
            var page = fixture.Archives(new Source());
            await AttachAsync(root, page);
            try
            {
                await page.PendingActivation;
                await page.PendingRead;
                Invoke((Button)page.FindName("AddManualWatchButton"));
                var dialog = await DialogAsync(root);
                try
                {
                    var labels = Descendants(dialog).OfType<NumberBox>()
                        .Select(number => Find<TextBlock>(number, t => Equals(t.Text, number.Header))).ToArray();
                    Assert.Equal(["起始集", "结束集", "观看分钟数（可选）"], labels.Select(t => t.Text));
                    var expected = ((SolidColorBrush)Application.Current.Resources["DesktopTextBrush"]).Color;
                    Assert.All(labels, label =>
                    {
                        Assert.True(label.ActualWidth > 0 && label.ActualHeight > 0);
                        Assert.Equal(expected, Assert.IsType<SolidColorBrush>(label.Foreground).Color);
                    });
                }
                finally { dialog.Hide(); }
            }
            finally { await DetachAsync(root, page); await page.PendingOperation; }
        }, appearance);

    [Theory]
    [InlineData("Paper", "Light", "日期")]
    [InlineData("Fluent10", "Light", "时间")]
    [InlineData("Fluent11", "Light", "评分")]
    [InlineData("Fluent11", "Dark", "日期")]
    [InlineData("Paper", "Dark", "时间")]
    [InlineData("Fluent10", "Dark", "评分")]
    public Task NestedPickerSurfaceFollowsTheAppRatherThanTheSystem(string style, string appearance, string kind)
        => WithThemeAsync(style, false, async (root, _) =>
        {
            Control field = kind switch
            {
                "日期" => new CalendarDatePicker { Date = DateTimeOffset.Now },
                "时间" => new TimePicker { Time = TimeSpan.FromHours(14), ClockIdentifier = "24HourClock" },
                _ => new NumberBox { Value = 8, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact },
            };
            var dialog = new ContentDialog
            {
                XamlRoot = root.XamlRoot, Title = kind, CloseButtonText = "取消",
                Content = new StackPanel { Children = { new TextBox(), field } },
            };
            var showing = dialog.ShowAsync();
            try
            {
                await DialogAsync(root);
                if (field is CalendarDatePicker or TimePicker)
                {
                    var button = field is TimePicker ? Find<Button>(field, _ => true) : field;
                    var expected = ((SolidColorBrush)Application.Current.Resources["DesktopFieldBrush"]).Color;
                    Assert.Equal(expected, Assert.IsType<SolidColorBrush>(button.Background).Color);
                }
                Click(root, field is NumberBox ? Find<TextBox>(field, _ => true) : field);
                FrameworkElement? child = null;
                await WaitForAsync(() => (child = VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot)
                    .FirstOrDefault(p => p.IsOpen && p.Child != dialog)?.Child as FrameworkElement)
                    is { IsLoaded: true, ActualWidth: > 0, ActualHeight: > 0 });
                // TimePicker 原生滚轮要在弹层布局后才开始绘制。
                if (field is TimePicker) await Task.Delay(245);
                // 子弹层不在对话框的可视树里。直接检查画面，不能只看父控件的主题属性。
                using var frame = new RenderTargetBitmap();
                await frame.RenderAsync(child!);
                var pixels = (await frame.GetPixelsAsync()).ToArray();
                var background = ((SolidColorBrush)Application.Current.Resources["DesktopOverlayBrush"]).Color;
                int matching = 0;
                for (var i = 0; i < pixels.Length; i += 4)
                    if (pixels[i + 3] > 180 && Math.Abs(pixels[i + 1] - background.G) < 50) matching++;
                var ratio = (double)matching / (frame.PixelWidth * frame.PixelHeight);
                Assert.True(ratio > .5, $"{style} {appearance} {kind}：匹配弹层底色的像素占比 {ratio:P1}");
            }
            finally
            {
                new DesktopTestMouse(root).Key(VirtualKey.Escape);
                dialog.Hide();
                await showing;
            }
        }, appearance);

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

    private static Task WithThemeAsync(string style, bool motion, Func<Grid, Fixture, Task> check, string? appearance = null)
        => UnoHeadlessTestHost.RunAsync(async root =>
        {
            await using var fixture = await Fixture.CreateAsync();
            var store = new DesktopSettingsStore(fixture);
            await store.SaveAsync(new DesktopSettings { VisualStyle = style, ThemeSetting = appearance, ShowPlanReminders = true });
            await using var theme = new ThemeService(store, null, () => motion);
            await theme.InitializeThemeAsync(root);
            await check(root, fixture);
        });
}
