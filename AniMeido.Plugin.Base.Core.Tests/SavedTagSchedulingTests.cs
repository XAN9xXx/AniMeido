using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;

public sealed class SavedTagSchedulingTests : IAsyncLifetime
{
    private readonly PersonalDatabaseFixture _database = new();
    private SqliteConnectionFactory Factory => _database.Factory;

    public Task InitializeAsync() => _database.InitializeAsync();

    public Task DisposeAsync() => _database.DisposeAsync();

    public enum SavedTagOperationKind
    {
        GetAll,
        GetStates,
        IsSaved,
        Save,
        Remove,
    }

    [Theory]
    [InlineData(SavedTagOperationKind.GetAll)]
    [InlineData(SavedTagOperationKind.GetStates)]
    [InlineData(SavedTagOperationKind.IsSaved)]
    [InlineData(SavedTagOperationKind.Save)]
    [InlineData(SavedTagOperationKind.Remove)]
    [Trait("Category", "Mechanism")]
    public async Task SavedTagOperation_ReturnsWhileSqliteIsLocked_AndFinishesWithoutTheCallingContext(
        SavedTagOperationKind kind)
    {
        await SeedTagsAsync();
        var tags = new SavedTagService(Factory);

        switch (kind)
        {
            case SavedTagOperationKind.GetAll:
                Assert.Equal(new[] { "Alpha", "beta", "invalid", "z'quoted" },
                    await _database.AssertNonBlockingAsync(() => tags.GetAllSavedTagsAsync()));
                break;
            case SavedTagOperationKind.GetStates:
                Assert.Equal(new[]
                {
                    new SavedTagState("Alpha", false),
                    new SavedTagState("beta", false),
                    new SavedTagState("invalid", true),
                    new SavedTagState("z'quoted", false),
                }, await _database.AssertNonBlockingAsync(() => tags.GetSavedTagStatesAsync()));
                break;
            case SavedTagOperationKind.IsSaved:
                Assert.True(await _database.AssertNonBlockingAsync(() => tags.IsTagSavedAsync("z'quoted")));
                break;
            case SavedTagOperationKind.Save:
                await _database.AssertAdmittedWriteAsync(() => tags.SaveTagAsync("new-tag"));
                Assert.Equal(new[] { "Alpha", "beta", "invalid", "new-tag", "z'quoted" },
                    await tags.GetAllSavedTagsAsync());
                break;
            case SavedTagOperationKind.Remove:
                await _database.AssertAdmittedWriteAsync(() => tags.RemoveTagAsync("beta"));
                Assert.Equal(new[] { "Alpha", "invalid", "z'quoted" }, await tags.GetAllSavedTagsAsync());
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }

    [Fact]
    public async Task SavedTagOperations_KeepCountComparisonDuplicateInvalidStateAndSequentialWrites()
    {
        await SeedTagsAsync();
        var tags = new SavedTagService(Factory);

        Assert.True(await tags.IsTagSavedAsync("z'quoted"));
        Assert.True(await tags.IsTagSavedAsync("invalid"));
        Assert.False(await tags.IsTagSavedAsync("missing"));
        Assert.False(await tags.IsTagSavedAsync("alpha"));

        await tags.SaveTagAsync("invalid");
        var invalid = Assert.Single(await tags.GetSavedTagStatesAsync(), tag => tag.Name == "invalid");
        Assert.True(invalid.Invalid);
        Assert.Equal("invalid", invalid.Name);

        await tags.SaveTagAsync("new-tag");
        await tags.SaveTagAsync("new-tag");
        await tags.RemoveTagAsync("beta");
        await tags.RemoveTagAsync("missing");

        Assert.Equal(new[] { "Alpha", "invalid", "new-tag", "z'quoted" }, await tags.GetAllSavedTagsAsync());
        Assert.False(await tags.IsTagSavedAsync("beta"));
        Assert.True(await tags.IsTagSavedAsync("new-tag"));
    }

    private async Task SeedTagsAsync()
    {
        using var connection = await Factory.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO saved_tags(TagName, Invalid) VALUES
              ('beta',0), ('Alpha',0), ('invalid',1), ('z''quoted',0)
            """;
        await command.ExecuteNonQueryAsync();
    }

}
