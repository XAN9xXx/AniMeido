using System.Collections.Frozen;
using AniMeido.Contracts.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AniMeido.Plugin.Base.ViewModels
{
    /// <summary>
    /// 描述详情页中的一个关注状态操作。
    /// </summary>
    public sealed partial class TrackingActionDescriptor(
        AnimeTrackingStatus status,
        string label,
        string activeLabel,
        string glyph,
        bool ongoingOnly = false,
        bool catchUpOnly = false) : ObservableObject
    {
        public AnimeTrackingStatus Status { get; } = status;

        public string Label { get; } = label;

        public string ActiveLabel { get; } = activeLabel;

        public string Glyph { get; } = glyph;

        /// <summary>
        /// 仅当作品尚未完结时可用，即本季在播或尚未开播。
        /// 不以“本季”为判据：未上映的作品同样属于可追范围。
        /// </summary>
        public bool OngoingOnly { get; } = ongoingOnly;

        /// <summary>仅当作品属于往季时可用。</summary>
        public bool CatchUpOnly { get; } = catchUpOnly;

        [ObservableProperty]
        private bool _isSelected;

        [ObservableProperty]
        private bool _isVisible = !(ongoingOnly || catchUpOnly);

        public void UpdateAvailability(bool allowsOngoing, bool allowsCatchUp)
        {
            IsVisible = (!OngoingOnly || allowsOngoing) &&
                (!CatchUpOnly || allowsCatchUp);
        }

        private sealed record Definition(AnimeTrackingStatus Status, string Label, string ActiveLabel,
            string Glyph, bool OngoingOnly = false, bool CatchUpOnly = false)
        {
            internal string CheckedLabel { get; } = ActiveLabel + " ✓";
        }

        private static readonly Definition[] Defaults =
        [
            new(AnimeTrackingStatus.Watching, "追番", "追番中", "\uE8FB", OngoingOnly: true),
            new(AnimeTrackingStatus.PlanToWatch, "补番", "补番中", "\uE1D4", CatchUpOnly: true),
            new(AnimeTrackingStatus.NotInterested, "不感兴趣", "不感兴趣", "\uE711"),
            new(AnimeTrackingStatus.Following, "关注", "关注中", "\uE1CE"),
            new(AnimeTrackingStatus.Completed, "已看完", "已看完", "\uE930"),
            new(AnimeTrackingStatus.Dropped, "弃番", "已弃番", "\uE74C"),
            new(AnimeTrackingStatus.Blocked, "屏蔽", "已屏蔽", "\uE76C"),
        ];

        private static readonly FrozenDictionary<AnimeTrackingStatus, Definition> ByStatus =
            Defaults.ToFrozenDictionary(action => action.Status);

        internal static string? ActiveLabelFor(AnimeTrackingStatus status) => ByStatus.GetValueOrDefault(status)?.ActiveLabel;

        internal static string ToggleLabel(AnimeTrackingStatus target, AnimeTrackingStatus? current)
        {
            var action = ByStatus[target];
            return current == target ? action.CheckedLabel : action.Label;
        }

        // 保存中只变淡，不禁用；否则点击后焦点会被挤走。
        internal static double ActionOpacity(bool saving) => saving ? .55 : 1;

        // 卡片共用不可变的文案；每个详情页独立维护选中和可见状态。
        public static IReadOnlyList<TrackingActionDescriptor> CreateDefaults()
            => Defaults.Select(action => new TrackingActionDescriptor(
                action.Status, action.Label, action.ActiveLabel, action.Glyph, action.OngoingOnly, action.CatchUpOnly))
                .ToArray();
    }
}
