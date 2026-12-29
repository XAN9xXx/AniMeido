using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using System.Globalization;
using System.Text.Json;

namespace AniMeido.Plugin.Base.Services;

/// <summary>只处理备份文档，不访问个人库、不做旧 ID 换算，也不决定与本机记录怎样合并。</summary>
internal static class PersonalBackupFormat
{
    internal const int CurrentVersion = 7;
    internal const string PublicIdSpace = "animeido-public";
    private const int MaxTrackingRecords = 10_000;
    private const int MaxP4Records = 100_000;
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };
    private static readonly JsonSerializerOptions ReadOptions = new(WriteOptions)
    {
        MaxDepth = 32,
        AllowTrailingCommas = false,
    };

    internal static bool UsesPublicIds(ExportData export) => export.SchemaVersion >= 6;

    internal static string Write(ExportData export)
    {
        ValidateRecords(export);
        var json = JsonSerializer.Serialize(export, WriteOptions);
        ValidateJsonSize(json);
        return json;
    }

    internal static ExportData Read(string json)
    {
        ValidateJsonSize(json);
        ExportData? export;
        try
        {
            export = JsonSerializer.Deserialize<ExportData>(json, ReadOptions);
        }
        catch (JsonException ex) when (ex.Path is null && ex.StackTrace?.Contains("MaxDepth") == true)
        {
            throw new InvalidDataException("导入文件 JSON 嵌套过深。");
        }

        if (export?.Tracking == null)
            throw new InvalidDataException("导入文件格式无效");

        ValidateRecords(export);
        return export;
    }

    private static void ValidateJsonSize(string json)
    {
        if (json.Length > 10 * 1024 * 1024)
            throw new InvalidDataException("档案数据超过 10 MB 上限。");
    }

    private static void ValidateRecords(ExportData export)
    {
        if (export.Tracking.Any(t => t is null) || export.LegacyAnimeRefs?.Any(r => r is null) == true
            || export.P4Tables?.Values.Any(rows => rows is null || rows.Any(row => row is null)) == true
            || export.SavedTags?.Any(tag => tag is null) == true || export.DragZones?.Any(zone => zone is null) == true)
            throw new InvalidDataException("备份包含空记录。");
        if (export.SchemaVersion <= 0 || export.SchemaVersion > CurrentVersion)
            throw new InvalidDataException(
                $"不支持的导出文件版本：{export.SchemaVersion}。当前版本：{CurrentVersion}。");
        if (UsesPublicIds(export) && export.IdSpace != PublicIdSpace)
            throw new InvalidDataException($"v6 及以后的导出文件必须声明 {PublicIdSpace} ID 空间。");

        ValidateLegacyReferences(export);
        ValidateRecordCounts(export);
        ValidatePreferences(export);
        foreach (var archive in export.P4Tables?.GetValueOrDefault("anime_archives") ?? [])
        {
            if (archive.GetValueOrDefault("PersonalRating") is not { } value) continue;
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var score)
                || !PersonalRatingScale.IsHalfPoint(score))
                throw new InvalidDataException("备份中的个人评分无效。");
        }
    }

    private static void ValidateLegacyReferences(ExportData export)
    {
        var references = export.LegacyAnimeRefs ?? [];
        foreach (var reference in references)
        {
            if (reference.LegacyBangumiId <= 0 || reference.LocalId != -reference.LegacyBangumiId
                || reference.Reason is not ("not_found" or "deactivated" or "conflict"))
                throw new InvalidDataException("旧条目引用登记无效。");
        }

        var legacyIds = references.Select(r => r.LocalId).ToHashSet();
        if (legacyIds.Count != references.Count)
            throw new InvalidDataException("旧条目引用登记重复。");
        if (!UsesPublicIds(export)) return;

        var tableIds = (export.P4Tables ?? [])
            .Where(t => PersonalRecordReader.WorkTables.Contains(t.Key))
            .SelectMany(t => t.Value)
            .Select(row => row.TryGetValue("AnimeId", out var id) ? MigrationInput.Id(id) : 0);
        var workIds = export.Tracking.Select(t => t.AnimeId).Concat(tableIds);
        if (workIds.Any(id => id < 0 && !legacyIds.Contains(id)))
            throw new InvalidDataException("负数作品 ID 缺少旧条目引用登记。");
    }

    private static void ValidateRecordCounts(ExportData export)
    {
        if (export.Tracking.Count > MaxTrackingRecords)
            throw new InvalidDataException(
                $"追番记录数量 {export.Tracking.Count} 超过上限 {MaxTrackingRecords}。");

        var p4RecordCount =
            export.P4Tables?.Values.Sum(rows => rows.Count) ?? 0;
        if (p4RecordCount > MaxP4Records)
            throw new InvalidDataException(
                $"行动中心记录数量 {p4RecordCount} 超过上限 {MaxP4Records}。");
    }

    private static void ValidatePreferences(ExportData export)
    {
        var habits = export.P4Tables?.GetValueOrDefault("preference_habits");
        var works = export.P4Tables?.GetValueOrDefault("work_preferences");
        if (habits is not { Count: > 0 } && works is not { Count: > 0 }) return;
        if (export.SchemaVersion < 7)
            throw new InvalidDataException("此版本的备份不应包含作品态度或评分习惯。");
        if (habits is { Count: > 1 })
            throw new InvalidDataException("备份包含多份评分习惯。");
        if (habits is [var row])
        {
            if (row.GetValueOrDefault("Id") != "1"
                || !int.TryParse(row.GetValueOrDefault("Completion"), NumberStyles.None, CultureInfo.InvariantCulture, out var completion))
                throw new InvalidDataException("看完习惯无效。");
            try
            {
                new PreferenceHabits((CompletionHabit)completion,
                    Threshold(row.GetValueOrDefault("LikeFrom")),
                    Threshold(row.GetValueOrDefault("DislikeThrough"))).Validate();
            }
            catch (ArgumentException ex)
            {
                throw new InvalidDataException("备份中的评分习惯无效。", ex);
            }
        }
        HashSet<int> ids = [];
        foreach (var work in works ?? [])
        {
            int id = MigrationInput.Id(work.GetValueOrDefault("AnimeId"));
            string? attitude = work.GetValueOrDefault("Attitude");
            string? exclude = work.GetValueOrDefault("ExcludeFromLearning");
            if (id == 0 || !ids.Add(id) || attitude is not (null or "-1" or "0" or "1")
                || exclude is not ("0" or "1") || (attitude is null && exclude == "0"))
                throw new InvalidDataException("备份中的作品态度或偏好设置无效。");
        }

        static double? Threshold(string? value)
        {
            if (value is null) return null;
            return double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var score)
                ? score : throw new InvalidDataException("评分分界无效。");
        }
    }
}

public class ExportData
{
    public int SchemaVersion { get; set; }
    public string? IdSpace { get; set; }
    public List<LegacyAnimeReference>? LegacyAnimeRefs { get; set; }
    public List<string>? VocabularyNames { get; set; }
    public string ExportedAt { get; set; } = "";
    public string AppVersion { get; set; } = "";
    public List<TrackingEntry> Tracking { get; set; } = new();
    public List<DragZoneConfig>? DragZones { get; set; }
    public List<SavedTagEntry>? SavedTags { get; set; }
    public Dictionary<string, List<Dictionary<string, string?>>>? P4Tables { get; set; }
}

public class TrackingEntry
{
    public int AnimeId { get; set; }
    public AnimeTrackingStatus Status { get; set; }
    public string UpdatedAt { get; set; } = "";
}

public class SavedTagEntry
{
    public string TagName { get; set; } = "";
    public bool Invalid { get; set; }
}
