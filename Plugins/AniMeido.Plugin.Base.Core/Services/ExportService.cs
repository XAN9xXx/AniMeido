using AniMeido.Contracts.Models;
using System.Text.Json;
using AniMeido.Plugin.Base.Models;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace AniMeido.Plugin.Base.Services
{
    /// <summary>
    /// 个人数据 JSON 导出/导入服务。
    /// 导出内容：追番状态、拖放配置、标签及行动中心数据。
    /// 不包含：缓存数据（可重新拉取）。
    /// </summary>
    public partial class ExportService
    {
        private readonly SqliteConnectionFactory _dbFactory;
        private readonly PublicIdMigrationService? _migration;
        private readonly TrackingService? _tracking;
        private readonly ILogger<ExportService>? _logger;
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        };
        private static readonly JsonSerializerOptions ConfigJsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        };

        private const int PublicIdSchemaVersion = 6;
        public const int SchemaVersion = 7;
        private static readonly IReadOnlyDictionary<string, string[]> PersonalDataTableColumns =
            new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["anime_plans"] =
                [
                    "AnimeId", "TitleSnapshot", "Priority", "TargetStartDate",
                    "SortOrder", "CreatedAt", "UpdatedAt", "StartedAt",
                    "ArchivedAt",
                ],
                ["plan_reminders"] =
                [
                    "ReminderId", "AnimeId", "Kind", "RelativeDays",
                    "TimeOfDay", "AbsoluteAt", "ScheduledFor", "State",
                    "CatchUpSentAt", "HandledAt",
                ],
                ["anime_progress"] =
                [
                    "AnimeId", "CurrentEpisode", "PositionSeconds",
                    "DurationSeconds", "LastWatchedAt",
                ],
                ["episode_progress"] =
                [
                    "AnimeId", "EpisodeNumber", "PositionSeconds",
                    "DurationSeconds", "IsCompleted", "LastWatchedAt",
                ],
                ["watch_sessions"] =
                [
                    "EventId", "AnimeId", "EpisodeNumber", "PositionSeconds",
                    "DurationSeconds", "IsCompleted", "ObservedAt",
                ],
                ["smart_lists"] =
                [
                    "Id", "Name", "SchemaVersion", "RuleJson", "SortJson",
                    "CreatedAt", "UpdatedAt",
                ],
                ["anime_archives"] =
                [
                    "AnimeId", "TitleSnapshot", "PersonalRating",
                    "SummaryNote", "CreatedAt", "UpdatedAt",
                ],
                ["archive_entries"] =
                [
                    "EntryId", "AnimeId", "OccurredAt", "EpisodeNumber",
                    "Body", "CreatedAt", "UpdatedAt",
                ],
                ["personal_tags"] =
                [
                    "TagId", "Name",
                ],
                ["anime_personal_tags"] =
                [
                    "AnimeId", "TagId",
                ],
                ["manual_watch_events"] =
                [
                    "EventId", "AnimeId", "TitleSnapshot", "OccurredAt",
                    "EpisodeFrom", "EpisodeTo", "DurationMinutes", "Note",
                    "CreatedAt",
                ],
                ["tracking_events"] =
                [
                    "EventId", "AnimeId", "PreviousStatus", "NewStatus",
                    "ChangedAt",
                ],
                ["recommendation_feature_preferences"] =
                [
                    "FeatureKind", "FeatureKey", "DisplayName",
                    "Adjustment", "UpdatedAt", "Invalid",
                ],
                ["recommendation_hidden_anime"] =
                [
                    "AnimeId", "TitleSnapshot", "HiddenAt",
                ],
                ["preference_habits"] = ["Id", "Completion", "LikeFrom", "DislikeThrough"],
                ["work_preferences"] = ["AnimeId", "Attitude", "ExcludeFromLearning"],
            };



        public ExportService(SqliteConnectionFactory dbFactory,
            PublicIdMigrationService? migration = null,
            TrackingService? tracking = null,
            ILogger<ExportService>? logger = null)
        {
            _dbFactory = dbFactory;
            _migration = migration;
            _tracking = tracking;
            _logger = logger;
        }


        public async Task<string> ExportAsync()
        {
            using var connection = await _dbFactory.OpenAsync();
            using var transaction = connection.BeginTransaction(deferred: true);
            return await ExportSnapshotAsync(connection, transaction);
        }

        internal async Task<ArchiveBundleSnapshot> ExportBundleSnapshotAsync(CancellationToken ct)
        {
            using var connection = await _dbFactory.OpenAsync(ct);
            using var transaction = connection.BeginTransaction(deferred: true);
            var json = await ExportSnapshotAsync(connection, transaction);
            var screenshots = await ArchiveService.ReadScreenshotsAsync(connection, transaction, null, null, ct);
            var tags = await ArchiveService.ReadScreenshotTagsAsync(connection, transaction, ct);
            return new ArchiveBundleSnapshot(json, screenshots, tags);
        }

        internal static async Task<string> ExportSnapshotAsync(
            SqliteConnection connection, SqliteTransaction transaction)
        {
            var appVersion = System.Reflection.Assembly.GetEntryAssembly()?.GetName()?.Version;
            var versionStr = appVersion != null
                ? $"v{appVersion.Major}.{appVersion.Minor}.{appVersion.Build}"
                : "unknown";

            var tracking = await TrackingService.GetAllTrackingAsync(connection, transaction);
            var config = await PersonalFeatureStateStore.LoadDragZoneConfigAsync(connection, transaction);
            var p4Tables = await ExportP4TablesAsync(connection, transaction);

            var export = new ExportData
            {
                SchemaVersion = SchemaVersion,
                IdSpace = "animeido-public",
                LegacyAnimeRefs = await ExportLegacyRefsAsync(connection, transaction),
                VocabularyNames = (await MetadataTagAvailability.ReadNamesAsync(connection, transaction, default))?.ToList(),
                ExportedAt = DateTime.UtcNow.ToString("O"),
                AppVersion = versionStr,
                Tracking = tracking.Select(t => new TrackingEntry
                {
                    AnimeId = t.AnimeId,
                    Status = t.Status,
                    UpdatedAt = t.UpdatedAt,
                }).ToList(),
                DragZones = config,
                SavedTags = (await SavedTagService.GetSavedTagStatesAsync(connection, transaction)).Select(t => new SavedTagEntry { TagName = t.Name, Invalid = t.Invalid }).ToList(),
                P4Tables = p4Tables,
            };

            ValidateRecords(export);
            var json = JsonSerializer.Serialize(export, JsonOptions);
            ValidateJsonSize(json);
            return json;
        }


        /// <summary>
        /// 从 JSON 字符串导入追番数据。
        /// 使用单连接+单事务，失败时自动回滚，避免半导入状态。
        /// </summary>
        /// <returns>
        /// (导入的追番数, 配置项数, 标签收藏数, 行动中心记录数)
        /// </returns>
        /// <exception cref="InvalidDataException">当 SchemaVersion 不兼容或数据校验不通过时抛出。</exception>
        public async Task<(
            int trackingCount,
            int configCount,
            int tagCount,
            int actionCenterCount)> ImportAsync(string json)
        {
            using var operation = _dbFactory.Access.BeginWrite();
            var export = (await PrepareImportAsync(json)).Data;
            return await ImportPreparedAsync(export);
        }

        internal async Task<(
            int trackingCount,
            int configCount,
            int tagCount,
            int actionCenterCount)> ImportPreparedAsync(
            ExportData export,
            Func<SqliteConnection, SqliteTransaction, Task>? importScreenshots = null,
            CancellationToken cancellationToken = default)
        {
            using var operation = _dbFactory.Access.BeginWrite();
            using var connection = await _dbFactory.OpenAsync();
            using var transaction = connection.BeginTransaction();

            Dictionary<int, AnimeTrackingStatus?> previousPlans;
            var changed = new Dictionary<int, (AnimeTrackingStatus Status, string Time)>();
            int trackingCount = 0, configCount = 0, tagCount = 0, actionCenterCount = 0;
            try
            {
                await ImportLegacyRefsAsync(connection, transaction, export);
                previousPlans = await ReadPlanStatusesAsync(connection, transaction, cancellationToken);
                foreach (var entry in export.Tracking)
                {
                    if (entry.AnimeId == 0) continue;
                    if (!IsValidTrackingStatus(entry.Status)) continue;

                    var normalizedTime = NormalizeTimestamp(entry.UpdatedAt);
                    using var cmd = connection.CreateCommand();
                    cmd.Transaction = transaction;
                    cmd.CommandText = """
                        INSERT INTO tracking (AnimeID, Status, UpdatedAt)
                        VALUES (@id, @status, @time)
                        ON CONFLICT(AnimeID) DO UPDATE SET
                            Status = excluded.Status, UpdatedAt = excluded.UpdatedAt
                        """;
                    cmd.Parameters.AddWithValue("@id", entry.AnimeId);
                    cmd.Parameters.AddWithValue("@status", (int)entry.Status);
                    cmd.Parameters.AddWithValue("@time", normalizedTime);
                    await cmd.ExecuteNonQueryAsync();
                    changed[entry.AnimeId] = (entry.Status, normalizedTime);
                    trackingCount++;
                }

                if (export.DragZones is { Count: > 0 })
                {
                    var validZones = export.DragZones
                        .Where(IsValidDragZone)
                        .Take(MaxDragZones)
                        .ToList();
                    if (validZones.Count > 0)
                    {
                        var zonesJson = JsonSerializer.Serialize(validZones, ConfigJsonOptions);
                        using var cmd = connection.CreateCommand();
                        cmd.Transaction = transaction;
                        cmd.CommandText = "INSERT INTO config (Key, Value) VALUES ('drag_zones', @value) ON CONFLICT(Key) DO UPDATE SET Value = excluded.Value";
                        cmd.Parameters.AddWithValue("@value", zonesJson);
                        await cmd.ExecuteNonQueryAsync();
                        configCount = validZones.Count;
                    }
                }

                var seenTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (export.SavedTags is { Count: > 0 })
                {
                    foreach (var st in export.SavedTags)
                    {
                        var tagName = st.TagName?.Trim() ?? "";
                        if (tagName.Length == 0 || tagName.Length > MaxTagLength) continue;
                        if (!seenTags.Add(tagName)) continue;

                        using var cmd = connection.CreateCommand();
                        cmd.Transaction = transaction;
                        cmd.CommandText = "INSERT INTO saved_tags (TagName,Invalid) VALUES (@tag,@invalid) ON CONFLICT(TagName) DO NOTHING";
                        cmd.Parameters.AddWithValue("@tag", tagName);
                        cmd.Parameters.AddWithValue("@invalid", st.Invalid ? 1 : 0);
                        await cmd.ExecuteNonQueryAsync();
                        tagCount++;
                    }
                }

                if (export.P4Tables is not null)
                {
                    actionCenterCount = await ImportP4TablesAsync(
                        connection,
                        transaction,
                        export.P4Tables);
                }

                // 完整档案中的已归档计划必须原样保留；只有单独导入标记时才重新激活旧计划。
                var importedPlans = export.P4Tables?.GetValueOrDefault("anime_plans")?
                    .Select(row => MigrationInput.Id(row.GetValueOrDefault("AnimeId"))).ToHashSet() ?? [];
                foreach (var (id, (status, time)) in changed)
                {
                    var hadPlan = previousPlans.TryGetValue(id, out var previous);
                    if (!hadPlan && !importedPlans.Contains(id)) continue;
                    if (status == AnimeTrackingStatus.PlanToWatch && importedPlans.Contains(id)) continue;
                    await TrackingService.SynchronizePlanAsync(
                        connection, transaction, id, previous, status, time, cancellationToken);
                }

                if (importScreenshots is not null)
                    await importScreenshots(connection, transaction);

                cancellationToken.ThrowIfCancellationRequested();
                transaction.Commit();
            }
            catch
            {
                transaction.Rollback();
                throw;
            }

            if (_tracking is not null)
            {
                foreach (var (id, change) in changed)
                {
                    if (change.Status == AnimeTrackingStatus.PlanToWatch || !previousPlans.ContainsKey(id)) continue;
                    try
                    {
                        await _tracking.CancelPlanNotificationsAsync(id);
                    }
#pragma warning disable CA1031 // 数据已提交；通知故障不能使外层误删已登记的截图。
                    catch (Exception ex)
                    {
                        _logger?.LogWarning(ex, "Failed to cancel imported plan notifications for {AnimeId}", id);
                    }
#pragma warning restore CA1031
                }
            }
            return (trackingCount, configCount, tagCount, actionCenterCount);
        }

        private static async Task<Dictionary<int, AnimeTrackingStatus?>> ReadPlanStatusesAsync(
            SqliteConnection connection, SqliteTransaction transaction, CancellationToken ct)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "SELECT p.AnimeId, t.Status FROM anime_plans p LEFT JOIN tracking t ON p.AnimeId = t.AnimeId";
            var result = new Dictionary<int, AnimeTrackingStatus?>();
            using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                result.Add(reader.GetInt32(0), reader.IsDBNull(1) ? null : (AnimeTrackingStatus)reader.GetInt32(1));
            return result;
        }

        /// <summary>
        /// 仅预览导入数据，不实际写入。与 ImportAsync 共用同一套校验逻辑。
        /// </summary>
        public static ExportData? Preview(string json)
        {
            try
            {
                return ParseAndValidate(json);
            }
            catch (InvalidDataException)
            {
                return null;
            }
            catch (JsonException)
            {
                return null;
            }
        }


        private const int MaxDragZones = 20;
        private const int MaxTagLength = 100;
        private const int MaxTrackingRecords = 10000;
        private const int MaxP4Records = 100000;
        private const int MaxJsonDepth = 32;

        private static void ValidateJsonSize(string json)
        {
            if (json.Length > 10 * 1024 * 1024)
                throw new InvalidDataException("档案数据超过 10 MB 上限。");
        }

        private static ExportData ParseAndValidate(string json)
        {
            ValidateJsonSize(json);
            var options = new JsonSerializerOptions(JsonOptions)
            {
                MaxDepth = MaxJsonDepth,
                AllowTrailingCommas = false,
            };

            ExportData? export;
            try
            {
                export = JsonSerializer.Deserialize<ExportData>(json, options);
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

        private static void ValidateRecords(ExportData export)
        {
            if (export.Tracking.Any(t => t is null) || export.LegacyAnimeRefs?.Any(r => r is null) == true
                || export.P4Tables?.Values.Any(rows => rows is null || rows.Any(row => row is null)) == true
                || export.SavedTags?.Any(tag => tag is null) == true || export.DragZones?.Any(zone => zone is null) == true)
                throw new InvalidDataException("备份包含空记录。");
            if (export.SchemaVersion <= 0 || export.SchemaVersion > SchemaVersion)
                throw new InvalidDataException(
                    $"不支持的导出文件版本：{export.SchemaVersion}。当前版本：{SchemaVersion}。");
            if (export.SchemaVersion >= PublicIdSchemaVersion && export.IdSpace != "animeido-public")
                throw new InvalidDataException("v6 及以后的导出文件必须声明 animeido-public ID 空间。");
            foreach (var reference in export.LegacyAnimeRefs ?? [])
                if (reference.LegacyBangumiId <= 0 || reference.LocalId != -reference.LegacyBangumiId
                    || reference.Reason is not ("not_found" or "deactivated" or "conflict"))
                    throw new InvalidDataException("旧条目引用登记无效。");
            var legacyIds = (export.LegacyAnimeRefs ?? []).Select(r => r.LocalId).ToHashSet();
            if (legacyIds.Count != (export.LegacyAnimeRefs?.Count ?? 0))
                throw new InvalidDataException("旧条目引用登记重复。");
            if (export.SchemaVersion >= PublicIdSchemaVersion)
            {
                var workIds = export.Tracking.Select(t => t.AnimeId).Concat(
                    (export.P4Tables ?? []).Where(t => PersonalRecordReader.WorkTables.Contains(t.Key))
                    .SelectMany(t => t.Value).Select(r => r.TryGetValue("AnimeId", out var id) ? MigrationInput.Id(id) : 0));
                if (workIds.Any(id => id < 0 && !legacyIds.Contains(id)))
                    throw new InvalidDataException("负数作品 ID 缺少旧条目引用登记。");
            }

            if (export.Tracking.Count > MaxTrackingRecords)
                throw new InvalidDataException(
                    $"追番记录数量 {export.Tracking.Count} 超过上限 {MaxTrackingRecords}。");

            var p4RecordCount =
                export.P4Tables?.Values.Sum(rows => rows.Count) ?? 0;
            if (p4RecordCount > MaxP4Records)
                throw new InvalidDataException(
                    $"行动中心记录数量 {p4RecordCount} 超过上限 {MaxP4Records}。");

            ValidatePreferences(export);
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

        private static async Task<Dictionary<string, List<Dictionary<string, string?>>>>
            ExportP4TablesAsync(SqliteConnection connection, SqliteTransaction transaction)
        {
            var result = new Dictionary<
                string,
                List<Dictionary<string, string?>>>(StringComparer.Ordinal);
            foreach (var table in PersonalDataTableColumns)
            {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText =
                    $"SELECT {string.Join(", ", table.Value)} FROM {table.Key}";
                var rows = new List<Dictionary<string, string?>>();
                using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var row = new Dictionary<string, string?>(
                        StringComparer.Ordinal);
                    for (var index = 0; index < table.Value.Length; index++)
                    {
                        row[table.Value[index]] = reader.IsDBNull(index)
                            ? null
                            : Convert.ToString(
                                reader.GetValue(index),
                                CultureInfo.InvariantCulture);
                    }

                    rows.Add(row);
                }

                result[table.Key] = rows;
            }

            return result;
        }

        private static async Task<int> ImportP4TablesAsync(
            Microsoft.Data.Sqlite.SqliteConnection connection,
            Microsoft.Data.Sqlite.SqliteTransaction transaction,
            IReadOnlyDictionary<
                string,
                List<Dictionary<string, string?>>> tables)
        {
            var importedCount = 0;
            var tagIds = new Dictionary<long, long>();
            foreach (var table in PersonalDataTableColumns)
            {
                if (!tables.TryGetValue(table.Key, out var rows)
                    || rows.Count == 0)
                {
                    continue;
                }

                var primaryKeyColumns = new SortedDictionary<int, string>();
                using (var schemaCommand = connection.CreateCommand())
                {
                    schemaCommand.Transaction = transaction;
                    schemaCommand.CommandText = $"PRAGMA table_info({table.Key})";
                    using var reader = await schemaCommand.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        var ordinal = reader.GetInt32(5);
                        if (ordinal > 0)
                            primaryKeyColumns.Add(ordinal, reader.GetString(1));
                    }
                }
                var primaryKeys = primaryKeyColumns.Values.ToArray();
                if (primaryKeys.Length == 0)
                    throw new InvalidOperationException($"表 {table.Key} 没有主键，无法导入。");
                if (primaryKeys.Any(column => !table.Value.Contains(column, StringComparer.Ordinal)))
                    throw new InvalidOperationException($"表 {table.Key} 的主键列不全在导入白名单中，无法导入。");

                if (table.Key == "personal_tags")
                {
                    foreach (var row in rows)
                    {
                        if (!row.TryGetValue("TagId", out var importedId)
                            || !long.TryParse(importedId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var tagId)
                            || !row.TryGetValue("Name", out var name) || name is null)
                        {
                            throw new InvalidDataException("导入的个人标签缺少有效 ID 或名称。");
                        }

                        using var tagCommand = connection.CreateCommand();
                        tagCommand.Transaction = transaction;
                        tagCommand.CommandText = "SELECT TagId FROM personal_tags WHERE Name = @name COLLATE NOCASE";
                        tagCommand.Parameters.AddWithValue("@name", name);
                        var localId = await tagCommand.ExecuteScalarAsync();
                        if (localId is null)
                        {
                            tagCommand.CommandText = "INSERT INTO personal_tags(Name) VALUES(@name) RETURNING TagId";
                            localId = await tagCommand.ExecuteScalarAsync();
                        }
                        tagIds[tagId] = Convert.ToInt64(localId, CultureInfo.InvariantCulture);
                        importedCount++;
                    }
                    continue;
                }

                var updates = table.Value.Except(primaryKeys, StringComparer.Ordinal)
                    .Select(column => $"{column} = excluded.{column}")
                    .ToArray();
                var conflictAction = updates.Length == 0
                    ? "DO NOTHING"
                    : $"DO UPDATE SET {string.Join(", ", updates)}";
                var parameterNames = table.Value
                    .Select((_, index) => $"@value{index}")
                    .ToArray();
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = $"""
                    INSERT INTO {table.Key}
                        ({string.Join(", ", table.Value)})
                    VALUES
                        ({string.Join(", ", parameterNames)})
                    ON CONFLICT({string.Join(", ", primaryKeys)}) {conflictAction}
                    """;
                foreach (var parameterName in parameterNames)
                {
                    command.Parameters.Add(
                        new Microsoft.Data.Sqlite.SqliteParameter(
                            parameterName,
                            DBNull.Value));
                }

                foreach (var row in rows)
                {
                    for (var index = 0; index < table.Value.Length; index++)
                    {
                        row.TryGetValue(table.Value[index], out var value);
                        if (table.Value[index] == "TagId")
                        {
                            if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var importedId)
                                || !tagIds.TryGetValue(importedId, out var localId))
                            {
                                throw new InvalidDataException("导入的标签关联引用了不存在的个人标签。");
                            }
                            command.Parameters[index].Value = localId;
                        }
                        else
                        {
                            command.Parameters[index].Value = value ?? (table.Value[index] == "Invalid" ? "0" : (object)DBNull.Value);
                        }
                    }

                    await command.ExecuteNonQueryAsync();
                    // 计数表示处理的导入记录，重复标签或关联也按输入记录计数。
                    importedCount++;
                }
            }

            return importedCount;
        }

        private static bool IsValidTrackingStatus(AnimeTrackingStatus status)
        {
            if (!Enum.IsDefined(typeof(AnimeTrackingStatus), status))
                return false;
            return status != AnimeTrackingStatus.None;
        }

        private static bool IsValidDragZone(DragZoneConfig zone)
        {
            if (zone.XPercent < 0 || zone.XPercent > 1) return false;
            if (zone.YPercent < 0 || zone.YPercent > 1) return false;
            if (zone.WidthPercent < 0.08 || zone.WidthPercent > 0.6) return false;
            if (zone.HeightPercent < 0.08 || zone.HeightPercent > 0.6) return false;
            if (zone.XPercent + zone.WidthPercent > 1) return false;
            if (zone.YPercent + zone.HeightPercent > 1) return false;
            if (!Enum.IsDefined(typeof(DragAction), zone.Action)) return false;
            return true;
        }

        /// <summary>归一化时间戳。非法或空字符串使用当前 UTC 时间。</summary>
        private static string NormalizeTimestamp(string? timestamp)
        {
            if (string.IsNullOrWhiteSpace(timestamp))
                return DateTime.UtcNow.ToString("O");

            if (DateTime.TryParse(timestamp, out var dt))
                return dt.ToString("O");

            return DateTime.UtcNow.ToString("O");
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
        public Dictionary<string, List<Dictionary<string, string?>>>? P4Tables
        {
            get;
            set;
        }
    }

    public class TrackingEntry
    {
        public int AnimeId { get; set; }
        public AniMeido.Contracts.Models.AnimeTrackingStatus Status { get; set; }
        public string UpdatedAt { get; set; } = "";
    }

    public class SavedTagEntry
    {
        public string TagName { get; set; } = "";
        public bool Invalid { get; set; }
    }
}
