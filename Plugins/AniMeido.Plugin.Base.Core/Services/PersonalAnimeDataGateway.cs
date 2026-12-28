using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using AniMeido.Contracts.Notifications;
using AniMeido.Contracts.PersonalAnime;
using AniMeido.Plugin.Base.Models;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AniMeido.Plugin.Base.Services;

public sealed class PersonalAnimeDataGateway : IPersonalAnimeDataGateway
{
    private readonly PersonalAnimeContextReader _context;
    private readonly SqliteConnectionFactory _dbFactory;
    private readonly ActionCenterService _actionCenter;
    private readonly PlanReminderCoordinator _reminders;
    private readonly IAppNotificationService _notifications;
    private readonly ILogger<PersonalAnimeDataGateway> _logger;

    public PersonalAnimeDataGateway(
        SqliteConnectionFactory dbFactory,
        IAnimeDataSource dataSource,
        TrackingService tracking,
        ActionCenterService actionCenter,
        ArchiveService archive,
        SavedTagService savedTags,
        BrowseHistoryService browseHistory,
        RecommendationService recommendations,
        PlanReminderCoordinator reminders,
        IAppNotificationService notifications,
        ILogger<PersonalAnimeDataGateway>? logger = null)
    {
        _dbFactory = dbFactory;
        _context = new(dataSource, tracking, actionCenter, archive, savedTags, browseHistory, recommendations);
        _actionCenter = actionCenter;
        _reminders = reminders;
        _notifications = notifications;
        _logger = logger ?? NullLogger<PersonalAnimeDataGateway>.Instance;
    }

    public Task<IReadOnlyList<PersonalAnimeSelectionItem>> QuerySelectionAsync(
        PersonalAnimeSelectionQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return PersonalAnimeSelectionReader.ReadAsync(_dbFactory, query, cancellationToken);
    }

    public Task<PersonalAnimeContextSnapshot> BuildContextAsync(
        PersonalAnimeContextRequest request,
        CancellationToken cancellationToken = default)
        => _context.ReadAsync(request, cancellationToken);

    public async Task<PersonalAnimeChangeApplyResult> ApplyChangesAsync(
        PersonalAnimeChangeSet changeSet,
        CancellationToken cancellationToken = default)
    {
        PersonalAnimeChangeRules.ValidateBatch(changeSet);
        var results = new List<PersonalAnimeChangeResult>();
        foreach (var change in changeSet.Changes)
        {
            try
            {
                results.Add(await ApplyChangeAsync(
                    changeSet.SourceId,
                    change,
                    cancellationToken));
            }
            catch (Exception ex) when (
                ex is ArgumentException
                or InvalidOperationException
                or SqliteException)
            {
                if (ex is SqliteException)
                    _logger.LogError(ex, "Personal change {ChangeId} failed", change.ChangeId);

                results.Add(new PersonalAnimeChangeResult(
                    change.ChangeId,
                    false,
                    false,
                    ex.Message));
            }
        }

        return new PersonalAnimeChangeApplyResult(results);
    }

    private async Task<PersonalAnimeChangeResult> ApplyChangeAsync(
        string sourceId,
        PersonalAnimeChange change,
        CancellationToken cancellationToken)
    {
        using var operation = _dbFactory.Access.BeginWrite();
        PersonalAnimeChangeRules.ValidateItem(change);
        var payload = JsonSerializer.Serialize(change);
        var hash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
        await using var connection = await _dbFactory.OpenAsync(
            cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(
            cancellationToken);
        await using (var existing = connection.CreateCommand())
        {
            existing.Transaction = (SqliteTransaction)transaction;
            existing.CommandText = """
                SELECT PayloadHash FROM external_change_receipts
                WHERE ChangeId = @id
                """;
            existing.Parameters.AddWithValue("@id", change.ChangeId);
            var existingHash = await existing.ExecuteScalarAsync(
                cancellationToken) as string;
            if (existingHash is not null)
            {
                await transaction.RollbackAsync(cancellationToken);
                if (!string.Equals(existingHash, hash, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        "相同变更 ID 对应了不同内容，已拒绝执行。");
                }

                return new PersonalAnimeChangeResult(
                    change.ChangeId,
                    true,
                    true,
                    "该变更已经应用。");
            }
        }

        // 命中过往回执的重试不再核对旧值。首次写入必须在同一个写事务内比较，不能沿用插件的网络请求前快照。
        if (change.Expected is { } expected && !await MatchesPreviewAsync(
            connection, (SqliteTransaction)transaction, change, expected, cancellationToken))
        {
            await transaction.RollbackAsync(cancellationToken);
            return new PersonalAnimeChangeResult(change.ChangeId, false, false, "预览后本地记录已变化，请重新核对。")
            {
                PreviewChanged = true,
            };
        }

        await ApplyDomainChangeAsync(
            connection,
            (SqliteTransaction)transaction,
            change,
            cancellationToken);
        await using (var receipt = connection.CreateCommand())
        {
            receipt.Transaction = (SqliteTransaction)transaction;
            receipt.CommandText = """
                INSERT INTO external_change_receipts(
                    ChangeId, SourceId, PayloadHash, Result, AppliedAt)
                VALUES(@id, @source, @hash, 'Applied', @now)
                """;
            receipt.Parameters.AddWithValue("@id", change.ChangeId);
            receipt.Parameters.AddWithValue("@source", sourceId.Trim());
            receipt.Parameters.AddWithValue("@hash", hash);
            receipt.Parameters.AddWithValue(
                "@now",
                DateTimeOffset.UtcNow.ToString("O"));
            await receipt.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        var message = await CompleteCommittedChangeAsync(change);

        return new PersonalAnimeChangeResult(
            change.ChangeId,
            true,
            false,
            message);
    }

    private static async Task<bool> MatchesPreviewAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        PersonalAnimeChange change,
        PersonalAnimeExpectation expected,
        CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("@id", change.AnimeId);
        // 标量子查询将无记录和字段为 NULL 统一为“尚未设置”。IS 允许两侧同时为 NULL。
        switch (change.Kind)
        {
            case PersonalAnimeChangeKind.SetTrackingStatus:
                command.CommandText = "SELECT (SELECT Status FROM tracking WHERE AnimeId = @id) IS @expected";
                command.Parameters.AddWithValue("@expected", (object?)(int?)expected.TrackingStatus ?? DBNull.Value);
                break;
            case PersonalAnimeChangeKind.SetPersonalRating:
                command.CommandText = "SELECT (SELECT PersonalRating FROM anime_archives WHERE AnimeId = @id) IS @expected";
                command.Parameters.AddWithValue("@expected", (object?)expected.Rating ?? DBNull.Value);
                break;
            default:
                throw new ArgumentException("仅标记或评分变更支持预览核对。", nameof(change));
        }
        return await command.ExecuteScalarAsync(cancellationToken) is 1L;
    }

    private async Task<string> CompleteCommittedChangeAsync(PersonalAnimeChange change)
    {
        try
        {
            // 主体与回执已经提交；取消只影响提交前，不能丢失成功结果。
            if (change.Kind == PersonalAnimeChangeKind.UpsertPlan)
            {
                var plan = await _actionCenter.GetPlanAsync(change.AnimeId, CancellationToken.None);
                if (plan is not null)
                    await _reminders.RescheduleAnimeAsync(plan, CancellationToken.None);
            }
            else if (change.Kind == PersonalAnimeChangeKind.SetTrackingStatus
                && change.TrackingStatus != AnimeTrackingStatus.PlanToWatch)
            {
                await _notifications.CancelGroupAsync(
                    PlanReminderCoordinator.GetNotificationGroup(change.AnimeId), CancellationToken.None);
            }
            return "变更已应用。";
        }
#pragma warning disable CA1031 // 数据与回执已生效；提醒后处理失败只降级提示，保留原始异常供诊断。
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Personal change {ChangeId} committed; notification follow-up failed", change.ChangeId);
            return "修改已保存，但提醒暂未更新。请稍后在计划中检查提醒。";
        }
#pragma warning restore CA1031
    }

    private static async Task ApplyDomainChangeAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        PersonalAnimeChange change,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow.ToString("O");
        switch (change.Kind)
        {
            case PersonalAnimeChangeKind.SetTrackingStatus:
                await TrackingService.SetStatusInTransactionAsync(
                    connection,
                    transaction,
                    change.AnimeId,
                    change.TrackingStatus!.Value,
                    now,
                    recordEvent: true,
                    recordOnlyOnChange: true,
                    eventId: change.ChangeId,
                    cancellationToken: cancellationToken);
                break;
            case PersonalAnimeChangeKind.UpsertPlan:
                await ActionCenterService.UpsertPlanInTransactionAsync(
                    connection,
                    transaction,
                    change.AnimeId,
                    change.Title,
                    (AnimePlanPriority)change.PlanPriority!.Value,
                    change.PlanTargetStartDate,
                    sortOrder: 0,
                    preserveSortOrder: true,
                    now: now,
                    cancellationToken: cancellationToken);
                break;
            case PersonalAnimeChangeKind.SetPersonalRating:
                await ArchiveService.UpsertArchiveInTransactionAsync(connection,transaction,change.AnimeId,change.Title,
                    rating:change.Rating,summary:"",now:now,preserveRating:false,preserveSummary:true,cancellationToken:cancellationToken);
                break;
            case PersonalAnimeChangeKind.ReplaceArchiveSummary:
                await ArchiveService.UpsertArchiveInTransactionAsync(
                    connection,
                    transaction,
                    change.AnimeId,
                    change.Title,
                    rating: null,
                    summary: change.Text!,
                    now: now,
                    preserveRating: true,
                    preserveSummary: false,
                    cancellationToken: cancellationToken);
                break;
            case PersonalAnimeChangeKind.AppendArchiveEntry:
                await ArchiveService
                    .EnsureArchiveAndAddEntryInTransactionAsync(
                        connection,
                        transaction,
                        change.ChangeId,
                        change.AnimeId,
                        change.Title,
                        (change.OccurredAt ?? DateTimeOffset.UtcNow)
                            .ToUniversalTime(),
                        change.EpisodeNumber,
                        change.Text!,
                        now,
                        cancellationToken: cancellationToken);
                break;
            default:
                throw new InvalidOperationException("不支持的变更类型。");
        }
    }
}
