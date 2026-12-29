using AniMeido.Contracts.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using System.Collections.Frozen;

namespace AniMeido.Plugin.Base.ViewModels
{
    /// <summary>“我的番剧”的分区定义共用，每页的选中状态和计数独立。</summary>
    public sealed partial class TrackingStatusSection : ObservableObject
    {
        private sealed record Definition(AnimeTrackingStatus Status, string Label, string Glyph,
            string EmptyMessage, bool IsHidden = false);

        private static readonly Definition[] Defaults =
        [
            new(AnimeTrackingStatus.Watching, "追番中", "\uE768", "暂无追番标记"),
            new(AnimeTrackingStatus.PlanToWatch, "补番中", "\uE916", "暂无补番标记"),
            new(AnimeTrackingStatus.Following, "关注", "\uEB51", "暂无关注标记"),
            new(AnimeTrackingStatus.Completed, "已看完", "\uE73E", "暂无已看完标记"),
            new(AnimeTrackingStatus.Dropped, "弃番", "\uE74D", "暂无弃番标记"),
            new(AnimeTrackingStatus.NotInterested, "不感兴趣", "\uE711", "暂无不感兴趣标记", IsHidden: true),
            new(AnimeTrackingStatus.Blocked, "屏蔽", "\uE78B", "暂无屏蔽标记", IsHidden: true),
        ];

        private static readonly FrozenDictionary<AnimeTrackingStatus, string> Labels =
            Defaults.ToFrozenDictionary(section => section.Status, section => section.Label);

        private readonly Definition _definition;

        private TrackingStatusSection(Definition definition) => _definition = definition;

        public AnimeTrackingStatus Status => _definition.Status;
        public string Label => _definition.Label;
        public string Glyph => _definition.Glyph;
        public string EmptyMessage => _definition.EmptyMessage;
        internal bool IsHidden => _definition.IsHidden;

        /// <summary>左侧导航中当前选中的状态。</summary>
        [ObservableProperty]
        private bool _isSelected;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(Header))]
        [NotifyPropertyChangedFor(nameof(HasItems))]
        private int _count;

        public string Header => $"{Label} ({Count})";

        public bool HasItems => Count > 0;

        internal static string LabelFor(AnimeTrackingStatus status) => Labels.GetValueOrDefault(status, "");

        public static IReadOnlyList<TrackingStatusSection> CreateDefaults()
            => Defaults.Select(section => new TrackingStatusSection(section)).ToArray();
    }
}
