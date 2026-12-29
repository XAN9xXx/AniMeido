using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;

public sealed partial class MetadataDataSourceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PersonalDetail_ReleasesLocalReadBeforeWaitingForRemoteResponse(bool failRequest)
    {
        await RunProductionMigrationAsync();
        var response = new PausedResponse(_ => failRequest
            ? throw new HttpRequestException("Synthetic remote failure.")
            : Raw(DetailJson));
        using var handler = new StubHandler(response.SendAsync);
        using var client = Client(handler);
        using var requestCancellation = new CancellationTokenSource();
        var personal = new PersonalAnimeDataSource(Source(client), DbFactory);
        var detail = personal.GetAnimeDetailAsync(42, requestCancellation.Token);
        Exception? primaryFailure = null;

        try
        {
            await response.WaitForRequestAsync();
            using (var import = DbFactory.Access.BeginExclusive())
            {
                Assert.True(import.WaitForDrainAsync(default).IsCompletedSuccessfully,
                    "远端响应尚未返回时，本地读取连接应已释放，不应阻塞导入排空。");
                Assert.False(detail.IsCompleted);
            }

            response.Release();
            if (failRequest)
            {
                await Assert.ThrowsAsync<AniMeido.Plugin.Base.Exceptions.MetadataServiceException>(() => detail.WaitAsync(ResponseBudget));
            }
            else
            {
                var anime = Assert.IsType<AniMeido.Contracts.Models.Anime>(await detail.WaitAsync(ResponseBudget));
                Assert.Equal(42, anime.ID);
                Assert.Equal("中文名", anime.Title);
            }
        }
#pragma warning disable CA1031 // 保留主失败；清理也超时时将两者一起报告。
        catch (Exception ex)
        {
            primaryFailure = ex;
            throw;
        }
#pragma warning restore CA1031
        finally
        {
            response.Release();
            requestCancellation.Cancel();
            await WaitForObservedCompletionAsync(detail, ResponseBudget, primaryFailure);
        }
    }
}
