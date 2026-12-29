using System.Text.Json;

namespace AniMeido.Plugin.Base.Services;

internal sealed class PublicIdStatusReader(PublicServiceRequests requests, string version, ServiceReadBudget budget)
{
    internal sealed record WorkStatus(int Id, string? Status, int? MergedInto);

    // 旧条目映射和当前作品状态必须来自同一版本。收齐两组结果后才允许调用方写入。
    internal async Task<(IReadOnlyList<BangumiIdMapping> Mappings, IReadOnlyList<WorkStatus> Works)> ReadAsync(
        IEnumerable<int> legacyIds, IEnumerable<int> candidateIds, CancellationToken ct)
    {
        var mappings = await FetchAsync<BangumiIdMapping>("/v1/mapping/work?source=bangumi&ids=",
            legacyIds, item => item.OriginalId, ct).ConfigureAwait(false);
        var works = await FetchAsync<WorkStatus>("/v1/works?ids=",
            candidateIds.Where(id => id > 0), item => item.Id, ct).ConfigureAwait(false);

        // 作品的普通 status 是放送状态，不是映射状态。
        if (mappings.Any(mapping => !mapping.IsValid)
            || works.Any(work => work.Status == "merged" && (work.MergedInto is not > 0 || work.MergedInto == work.Id)))
            throw new InvalidDataException("资料检查响应中的状态或目标无效。");

        return (mappings, works);
    }

    private async Task<List<T>> FetchAsync<T>(
        string prefix, IEnumerable<int> ids, Func<T, int> identity, CancellationToken ct)
    {
        var result = new List<T>();
        foreach (var batch in PublicIdBatch.Split(ids))
        {
            var page = await requests.ReadAsync(prefix + batch.Query, async (response, attemptToken) =>
            {
                response.EnsureSuccessStatusCode();
                if (!response.Headers.TryGetValues("X-Data-Version", out var values)
                    || values.SingleOrDefault() != version)
                    throw new InvalidDataException("资料版本在检查期间变化，请在下个版本或启动时重试。");

                return JsonSerializer.Deserialize<PublicIdPage<T>>(
                    await response.Content.ReadAsStringAsync(attemptToken).ConfigureAwait(false),
                    PublicIdMigrationService.JsonOptions);
            }, ct, budget).ConfigureAwait(false);
            if (page is null || !batch.Covers(page.Items, identity))
                throw new InvalidDataException("资料检查响应未覆盖全部请求 ID。");

            result.AddRange(page.Items);
        }
        return result;
    }
}
