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
        private readonly PlanReminderCoordinator? _reminders;
        private readonly ILogger<ExportService>? _logger;
        private static readonly JsonSerializerOptions VocabularyJsonOptions = new()
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        };
        private static readonly JsonSerializerOptions ConfigJsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        };

        private const int MaxTagLength = 100;
        public const int SchemaVersion = PersonalBackupFormat.CurrentVersion;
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
            PlanReminderCoordinator? reminders = null,
            ILogger<ExportService>? logger = null)
        {
            _dbFactory = dbFactory;
            _migration = migration;
            _reminders = reminders;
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
                IdSpace = PersonalBackupFormat.PublicIdSpace,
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

            return PersonalBackupFormat.Write(export);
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
            var changes = new Dictionary<int, (AnimeTrackingStatus Status, string Time)>();
            HashSet<PendingSchedule> before = [], after = [];
            HashSet<int> archived;
            int trackingCount, configCount, tagCount, actionCenterCount;

            using (var connection = await _dbFactory.OpenAsync(cancellationToken))
            using (var transaction = connection.BeginTransaction())
            {
                await ImportLegacyRefsAsync(connection, transaction, export);
                var previousPlans = await ReadPlanStatusesAsync(connection, transaction, cancellationToken);
                if (_reminders is not null)
                    before = await ReadPendingSchedulesAsync(connection, transaction, cancellationToken);

                trackingCount = await ImportTrackingAsync(connection, transaction, export.Tracking, changes, cancellationToken);
                configCount = await ImportDragZonesAsync(connection, transaction, export.DragZones, cancellationToken);
                tagCount = await ImportSavedTagsAsync(connection, transaction, export.SavedTags, cancellationToken);
                actionCenterCount = export.P4Tables is null ? 0
                    : await ImportP4TablesAsync(connection, transaction, export.P4Tables);
                archived = await SynchronizePlansAsync(connection, transaction, previousPlans, changes,
                    export.P4Tables?.GetValueOrDefault("anime_plans"), cancellationToken);
                if (importScreenshots is not null)
                    await importScreenshots(connection, transaction);

                if (_reminders is not null)
                    after = await ReadPendingSchedulesAsync(connection, transaction, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                transaction.Commit();
            }

            if (_reminders is not null)
            {
                try
                {
                    await _reminders.ReconcileImportAsync(archived, before, after);
                }
#pragma warning disable CA1031 // 数据已提交；通知故障不能使外层误删已登记的截图。
                catch (Exception ex)
                {
                    _logger?.LogWarning(ex, "Failed to reconcile plan notifications after import.");
                }
#pragma warning restore CA1031
            }
            return (trackingCount, configCount, tagCount, actionCenterCount);
        }

        private static async Task<int> ImportTrackingAsync(
            SqliteConnection connection, SqliteTransaction transaction, List<TrackingEntry> entries,
            Dictionary<int, (AnimeTrackingStatus Status, string Time)> changes, CancellationToken ct)
        {
            var count = 0;
            foreach (var entry in entries)
            {
                if (entry.AnimeId == 0 || !IsValidTrackingStatus(entry.Status)) continue;
                var time = NormalizeTimestamp(entry.UpdatedAt);
                await TrackingService.UpsertStatusAsync(connection, transaction, entry.AnimeId, entry.Status, time, ct);
                changes[entry.AnimeId] = (entry.Status, time);
                count++;
            }
            return count;
        }

        private static async Task<int> ImportDragZonesAsync(
            SqliteConnection connection, SqliteTransaction transaction, List<DragZoneConfig>? zones, CancellationToken ct)
        {
            var valid = zones?.Where(IsValidDragZone).Take(DragZoneConfig.MaxCount).ToList();
            if (valid is not { Count: > 0 }) return 0;
            DragZoneConfig.EnsureUniqueIds(valid);

            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO config (Key, Value) VALUES ('drag_zones', @value)
                ON CONFLICT(Key) DO UPDATE SET Value = excluded.Value
                """;
            command.Parameters.AddWithValue("@value", JsonSerializer.Serialize(valid, ConfigJsonOptions));
            await command.ExecuteNonQueryAsync(ct);
            return valid.Count;
        }

        private static async Task<int> ImportSavedTagsAsync(
            SqliteConnection connection, SqliteTransaction transaction, List<SavedTagEntry>? tags, CancellationToken ct)
        {
            if (tags is not { Count: > 0 }) return 0;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var tag in tags)
            {
                var name = tag.TagName?.Trim();
                if (name is not { Length: > 0 and <= MaxTagLength } || !seen.Add(name)) continue;

                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO saved_tags (TagName, Invalid) VALUES (@tag, @invalid)
                    ON CONFLICT(TagName) DO NOTHING
                    """;
                command.Parameters.AddWithValue("@tag", name);
                command.Parameters.AddWithValue("@invalid", tag.Invalid ? 1 : 0);
                await command.ExecuteNonQueryAsync(ct);
            }
            return seen.Count;
        }

        private static async Task<HashSet<int>> SynchronizePlansAsync(
            SqliteConnection connection, SqliteTransaction transaction,
            Dictionary<int, AnimeTrackingStatus?> previousPlans,
            Dictionary<int, (AnimeTrackingStatus Status, string Time)> changes,
            List<Dictionary<string, string?>>? plans, CancellationToken ct)
        {
            // 完整档案中的已归档计划必须原样保留；只有单独导入标记时才重新激活旧计划。
            var imported = plans?.Select(row => MigrationInput.Id(row.GetValueOrDefault("AnimeId"))).ToHashSet() ?? [];
            var archived = new HashSet<int>();
            foreach (var (id, (status, time)) in changes)
            {
                var hadPlan = previousPlans.TryGetValue(id, out var previous);
                if (!hadPlan && !imported.Contains(id)) continue;
                if (status == AnimeTrackingStatus.PlanToWatch && imported.Contains(id)) continue;
                if (hadPlan && status != AnimeTrackingStatus.PlanToWatch) archived.Add(id);
                await TrackingService.SynchronizePlanAsync(connection, transaction, id, previous, status, time, ct);
            }
            return archived;
        }

        private static async Task<HashSet<PendingSchedule>> ReadPendingSchedulesAsync(
            SqliteConnection connection, SqliteTransaction transaction, CancellationToken ct)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT r.AnimeId, r.ReminderId, r.ScheduledFor
                FROM plan_reminders r JOIN anime_plans p ON p.AnimeId = r.AnimeId
                WHERE p.ArchivedAt IS NULL AND r.State = @pending
                """;
            command.Parameters.AddWithValue("@pending", (int)PlanReminderState.Pending);
            var result = new HashSet<PendingSchedule>();
            using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                result.Add(new(reader.GetInt32(0), reader.GetString(1), reader.GetString(2)));
            return result;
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
                return PersonalBackupFormat.Read(json);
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
            if (zone.WidthPercent is < DragZoneConfig.MinExtent or > DragZoneConfig.MaxExtent) return false;
            if (zone.HeightPercent is < DragZoneConfig.MinExtent or > DragZoneConfig.MaxExtent) return false;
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
}
