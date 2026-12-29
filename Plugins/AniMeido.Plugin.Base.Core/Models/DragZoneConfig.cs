using System.Text.Json.Serialization;

namespace AniMeido.Plugin.Base.Models
{
    public enum DragAction
    {
        None = 0,
        Watching = 1,
        PlanToWatch = 2,
        NotInterested = 3,
        Following = 4,
        Completed = 5,
        Dropped = 6,
        Blocked = 7,
    }

    public class DragZoneConfig
    {
        public const int MaxCount = 20;
        internal const double MinExtent = 0.08;
        internal const double MaxExtent = 0.60;

        public DragZoneConfig() : this(Guid.NewGuid().ToString("N")[..8]) { }

        // 缺少 ID 的旧记录由整组统一补号，不能每次读取都视为新建。
        [JsonConstructor]
        internal DragZoneConfig(string? id) => Id = id ?? string.Empty;

        public string Id { get; set; }

        public string Label { get; set; } = "新区域";

        /// <summary>距左侧位置百分比 (0.0 ~ 1.0)。</summary>
        public double XPercent { get; set; }

        /// <summary>距顶部位置百分比 (0.0 ~ 1.0)。</summary>
        public double YPercent { get; set; }

        /// <summary>宽度占比 (0.0 ~ 1.0)。</summary>
        public double WidthPercent { get; set; } = 0.25;

        /// <summary>高度占比 (0.0 ~ 1.0)。</summary>
        public double HeightPercent { get; set; } = 0.25;

        public DragAction Action { get; set; } = DragAction.None;

        internal static void EnsureUniqueIds(List<DragZoneConfig> zones)
        {
            // 预留后面仍有效的 ID。旧配置只读不回写，多次读取也要得到相同的修复结果。
            var reserved = zones.Select(zone => zone.Id).ToHashSet(StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var next = 1;
            foreach (var zone in zones)
            {
                if (!string.IsNullOrWhiteSpace(zone.Id) && seen.Add(zone.Id)) continue;
                do { zone.Id = $"zone-{next++}"; } while (!reserved.Add(zone.Id));
            }
        }

        public static List<DragZoneConfig> GetDefaults() => new()
        {
            new() { Id = "tl", Label = "左上角", XPercent = 0.0, YPercent = 0.0, WidthPercent = 0.25, HeightPercent = 0.25, Action = DragAction.NotInterested },
            new() { Id = "tr", Label = "右上角", XPercent = 0.75, YPercent = 0.0, WidthPercent = 0.25, HeightPercent = 0.25, Action = DragAction.Watching },
            new() { Id = "bl", Label = "左下角", XPercent = 0.0, YPercent = 0.75, WidthPercent = 0.25, HeightPercent = 0.25, Action = DragAction.None },
            new() { Id = "br", Label = "右下角", XPercent = 0.75, YPercent = 0.75, WidthPercent = 0.25, HeightPercent = 0.25, Action = DragAction.None },
        };
    }
}
