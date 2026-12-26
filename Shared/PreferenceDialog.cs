using AniMeido.Plugin.Base.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AniMeido.Shared;

internal abstract class PreferenceDialog : ContentDialog
{
    protected StackPanel Fields { get; } = new() { Spacing = 12 };

    protected PreferenceDialog(XamlRoot root, string title)
    {
        XamlRoot = root;
        Title = title;
        PrimaryButtonText = "保存";
        CloseButtonText = "取消";
        Content = new ScrollViewer
        {
            Content = Fields,
            MaxHeight = Math.Max(120, root.Size.Height * 0.6),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
    }

    protected ComboBox Choice(string name, string header, string[] items, int index)
    {
        var box = new ComboBox
        {
            Name = name, Header = header, ItemsSource = items, SelectedIndex = index,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        Fields.Children.Add(box);
        return box;
    }

    protected TextBlock Hint(string text)
    {
        var label = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        Fields.Children.Add(label);
        return label;
    }
}

internal sealed class PreferenceHabitsDialog : PreferenceDialog
{
    private static readonly string[] Ratings = ["未设置", .. Enumerable.Range(1, 20).Select(i => $"{i / 2d:0.#} 分")];
    private static readonly CompletionHabit[] Completions = [CompletionHabit.Reference, CompletionHabit.UsuallyLike, CompletionHabit.Ignore];

    internal PreferenceHabits Value { get; private set; }

    internal PreferenceHabitsDialog(XamlRoot root, PreferenceHabits current) : base(root, "看番习惯")
    {
        var completion = Choice("Completion", "没打分时，看完意味着什么？",
            ["仅作参考", "通常代表喜欢", "不用看完推测喜好"], Array.IndexOf(Completions, current.Completion));
        var like = Choice("LikeFrom", "打多少分及以上算喜欢？", Ratings, RatingIndex(current.LikeFrom));
        var dislike = Choice("DislikeThrough", "打多少分及以下算不喜欢？", Ratings, RatingIndex(current.DislikeThrough));
        var hint = Hint("");
        completion.SelectionChanged += (_, _) => Update();
        like.SelectionChanged += (_, _) => Update();
        dislike.SelectionChanged += (_, _) => Update();
        Update();

        void Update()
        {
            IsPrimaryButtonEnabled = false;
            if (completion.SelectedIndex < 0 || like.SelectedIndex < 0 || dislike.SelectedIndex < 0) return;
            var selection = new PreferenceHabits(Completions[completion.SelectedIndex], Rating(like), Rating(dislike));
            try { selection.Validate(); }
            catch (ArgumentException error)
            {
                hint.Text = error.Message;
                return;
            }
            Value = selection;
            hint.Text = "下次生成推荐时生效。你在作品详情里选过的感受优先。";
            IsPrimaryButtonEnabled = selection != current;
        }
    }

    private static int RatingIndex(double? rating) => (int)((rating ?? 0) * 2);
    private static double? Rating(ComboBox box) => box.SelectedIndex == 0 ? null : box.SelectedIndex / 2d;
}

internal sealed class WorkPreferenceDialog : PreferenceDialog
{
    private static readonly WorkAttitude?[] Attitudes = [null, WorkAttitude.Like, WorkAttitude.Neutral, WorkAttitude.Dislike];
    internal WorkPreference Value { get; private set; }

    internal WorkPreferenceDialog(XamlRoot root, string title, WorkPreference current) : base(root, "作品偏好")
    {
        Hint($"《{title}》");
        var attitude = Choice("Attitude", "你对整部作品的感受", ["未设置", "喜欢", "无感", "不喜欢"],
            Array.IndexOf(Attitudes, current.Attitude));
        Hint("未设置时参考评分和看番习惯。选“无感”后，不再推测你喜欢或不喜欢这部。");
        var include = new CheckBox { Content = "用这部推测口味", IsChecked = !current.ExcludeFromLearning };
        Fields.Children.Add(include);
        Hint("如果只是为了某个角色才看完，可以取消勾选。评分、标记和感受都会保留。");
        attitude.SelectionChanged += (_, _) => Update();
        include.Checked += (_, _) => Update();
        include.Unchecked += (_, _) => Update();
        Update();

        void Update()
        {
            IsPrimaryButtonEnabled = false;
            if (attitude.SelectedIndex < 0) return;
            Value = new WorkPreference(Attitudes[attitude.SelectedIndex], include.IsChecked != true);
            IsPrimaryButtonEnabled = Value != current;
        }
    }
}
