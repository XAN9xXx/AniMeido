using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.ViewModels;

namespace AniMeido.Tests;

public sealed class RatingPresentationTests
{
    private static RatingPresentation Present(params MetadataRating[] ratings)
        => RatingPresentation.From(new(ratings, null, new(2026, 10, 21), [], []));

    [Fact]
    public void RowsKeepSourceOrderOriginalScalesPrecisionAndVotes()
    {
        var presentation = Present(
            new("ann", 7.12, 41), new("kitsu", 7.58, 336), new("anilist", 71, 15936, "2026-10-06"),
            new("mal", 7.52, 55184), new("bangumi", 7.5, 9114));

        Assert.Equal("7.4", presentation.Score);
        Assert.Empty(presentation.SampleNotice);
        Assert.Equal(
        [
            new RatingSourceRow("Bangumi", "7.5", "10", "9,114"),
            new RatingSourceRow("MyAnimeList", "7.52", "10", "55,184"),
            new RatingSourceRow("AniList", "71", "100", "15,936"),
            new RatingSourceRow("Kitsu", "7.58", "10", "336"),
            new RatingSourceRow("Anime News Network", "7.12", "10", "41"),
        ], presentation.Rows);
    }

    [Fact]
    public void UnavailableSourcesAreOmittedButSmallValidSamplesRemainVisible()
    {
        var presentation = Present(
            new("bangumi", 7.5, 49), new("anilist", 99, 900, "2026-10-05"),
            new("anilist", 98, 800), new("anilist", 99, 900, "2026-10-22"), new("anilist", 99, 900, "invalid"),
            new("mal", null, 1000), new("kitsu", 8, 0), new("ann", 8, null));

        Assert.Equal(new RatingSourceRow("Bangumi", "7.5", "10", "49"), Assert.Single(presentation.Rows));
        Assert.Equal("—", presentation.Score);
        Assert.Empty(presentation.SampleNotice);
    }

    [Fact]
    public void MissingRatingsHaveNoPlatformRowsOrSampleNotice()
    {
        var presentation = Present();
        Assert.Empty(presentation.Rows);
        Assert.Equal("—", presentation.Score);
        Assert.Empty(presentation.SampleNotice);
    }
}
