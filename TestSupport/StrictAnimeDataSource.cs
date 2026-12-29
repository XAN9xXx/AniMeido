using AniMeido.Contracts;
using AniMeido.Contracts.Models;
using System.Runtime.CompilerServices;

namespace AniMeido.Tests;

// 测试只覆写场景允许的请求。未声明的调用不能默认返回空列表，否则多余的请求会被掩盖。
internal abstract class StrictAnimeDataSource : IAnimeDataSource
{
    private int _unexpectedCalls;

    public int UnexpectedCalls => _unexpectedCalls;

    public virtual Task<List<Anime>> GetAnimeBySeasonAsync(int year, Season season, CancellationToken ct)
        => throw Unexpected();

    public virtual Task<List<Anime>> GetCurrentBroadcastScheduleAsync(CancellationToken ct)
        => throw Unexpected();

    public virtual Task<Anime?> GetAnimeDetailAsync(int animeID, CancellationToken ct)
        => throw Unexpected();

    public virtual Task<List<Studio>> GetStudioAsync(int animeID, CancellationToken ct)
        => throw Unexpected();

    public virtual Task<List<Tag>> GetTagsAsync(int animeID, CancellationToken ct)
        => throw Unexpected();

    public virtual Task<List<VoiceActor>> GetCVsAsync(int animeID, CancellationToken ct)
        => throw Unexpected();

    public virtual Task<List<CharacterRole>> GetCharacterRolesAsync(int animeID, CancellationToken ct)
        => throw Unexpected();

    public virtual Task<(List<Anime> Results, int Total)> SearchByTagAsync(
        string tag, int offset, string sort, CancellationToken ct, string? airDateFrom = null, string? airDateTo = null)
        => throw Unexpected();

    public virtual Task<List<PersonWork>> GetPersonWorksAsync(int personId, CancellationToken ct)
        => throw Unexpected();

    public virtual Task<(List<Anime> Results, int Total, int NextOffset)> SearchByKeywordAsync(
        string keyword, int offset, CancellationToken ct)
        => throw Unexpected();

    private NotSupportedException Unexpected([CallerMemberName] string operation = "")
    {
        Interlocked.Increment(ref _unexpectedCalls);
        return new NotSupportedException($"{GetType().Name} 未预期调用 {operation}。");
    }
}
