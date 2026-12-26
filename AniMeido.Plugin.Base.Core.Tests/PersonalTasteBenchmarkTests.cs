using System.Text.Json;

namespace AniMeido.Tests;

public sealed class PersonalTasteBenchmarkTests
{
    private static JsonElement Run(string json) =>
        JsonSerializer.Deserialize<JsonElement>(PersonalTasteBenchmark.Evaluate(json));

    private static int[] Order(JsonElement result, string name) =>
        result.GetProperty(name).EnumerateArray().Select(x => x.GetInt32()).ToArray();

    [Fact]
    public void FixedPoolReproducesTheCombinationCounterexampleAndItsShortlist()
    {
        var result = Run("""
            {"history":[
              {"id":1,"tags":["A","X"],"attitude":1},{"id":2,"tags":["A","X"],"attitude":1},
              {"id":3,"tags":["B","Y"],"attitude":1},{"id":4,"tags":["B","Y"],"attitude":1},
              {"id":5,"tags":["A","Y"],"attitude":-1},{"id":6,"tags":["A","Y"],"attitude":-1},
              {"id":7,"tags":["B","X"],"attitude":-1},{"id":8,"tags":["B","X"],"attitude":-1}],
             "pool":[{"id":11,"tags":["A","Y"]},{"id":10,"tags":["B","Y"]},
                     {"id":9,"tags":["B","X"]},{"id":12,"tags":["A","X"]}]}
            """);
        Assert.True(result.GetProperty("enabled").GetBoolean());
        Assert.Equal([9, 10, 11, 12], Order(result, "single"));
        Assert.Equal([10, 12, 9, 11], Order(result, "current"));
        Assert.Empty(Order(result, "singlePage"));
        Assert.Equal([10, 12], Order(result, "currentPage"));
        Assert.Equal([-1, 1, -1, 1], Order(result, "direction"));
    }

    [Fact]
    public void NewScaleCanPreferFourOverTwoWithoutInventingExplicitLabels()
    {
        var result = Run("""
            {"history":[{"id":1,"tags":["A"],"rating":2},{"id":2,"tags":["B"],"rating":4}],
             "pool":[{"id":3,"tags":["A"]},{"id":4,"tags":["B"]},{"id":5,"tags":["C"]}]}
            """);
        Assert.Equal([5, 4, 3], Order(result, "legacy"));
        Assert.Empty(Order(result, "legacyPage"));
        Assert.Equal([4, 5, 3], Order(result, "current"));
        Assert.Equal([4], Order(result, "currentPage"));
        Assert.Equal(JsonValueKind.Null, result.GetProperty("prior").ValueKind);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("completion").ValueKind);
        Assert.False(result.GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public void AWeakMatchCannotOverrideABigQualityGapEvenWithoutReferenceScores()
    {
        var result = Run("""
            {"history":[{"id":1,"tags":["A"],"rating":9},{"id":2,"tags":["B"],"rating":8},
                        {"id":3,"tags":["C"],"rating":6},{"id":4,"tags":["D"],"rating":5}],
             "pool":[{"id":5,"tags":["A"],"quality":6},{"id":6,"tags":["B"],"quality":8.5},
                     {"id":7,"tags":["A"]}]}
            """);
        Assert.Equal([6, 7, 5], Order(result, "current"));
        Assert.Equal([6, 7, 5], Order(result, "currentPage"));
    }

    [Fact]
    public void RelativeToPublicRatingsTheLessHighlyScoredGenreCanBeThePersonalFavourite()
    {
        // A 的 9 分只跟大众持平，B 的 8 分比大众高两分。只在分数接近时交换名次。
        var result = Run("""
            {"history":[{"id":1,"tags":["A"],"rating":9,"quality":9},
                        {"id":2,"tags":["B"],"rating":8,"quality":6},
                        {"id":3,"tags":["C"],"rating":5,"quality":5},
                        {"id":4,"tags":["D"],"rating":4,"quality":4}],
             "pool":[{"id":5,"tags":["A"],"quality":8.05},{"id":6,"tags":["B"],"quality":8},
                     {"id":7,"tags":["A"],"quality":9.5}]}
            """);
        Assert.Equal([7, 5, 6], Order(result, "previous"));
        Assert.Equal([7, 5, 6], Order(result, "qualityPage"));
        Assert.Equal([7, 6, 5], Order(result, "current"));
        Assert.Equal([7, 6, 5], Order(result, "currentPage"));
        Assert.Equal(JsonValueKind.Null, result.GetProperty("prior").ValueKind);
    }

    [Fact]
    public void CompletionsAloneDoNotPushACommonGenreAheadOfBetterWorks()
    {
        var result = Run("""
            {"history":[{"id":1,"tags":["A"]},{"id":2,"tags":["A"]},{"id":3,"tags":["B"]}],
             "pool":[{"id":4,"tags":["A"],"quality":5},{"id":5,"tags":["B"],"quality":9}]}
            """);
        Assert.Equal([5, 4], Order(result, "currentPage"));
        Assert.Equal(JsonValueKind.Null, result.GetProperty("completion").ValueKind);
    }

    [Theory]
    [InlineData(7.9, 9)]
    [InlineData(6.0, 8)]
    public void DiversityReplacesOnlyCloseScoresOutsideOfExploration(double other, int fourth)
    {
        var result = Run($$"""
            {"history":[{"id":1,"tags":["A"]},{"id":2,"tags":["B"]}],
             "pool":[{"id":5,"tags":["A"],"quality":8.3},{"id":6,"tags":["A"],"quality":8.2},
                     {"id":7,"tags":["A"],"quality":8.1},{"id":8,"tags":["A"],"quality":8},
                     {"id":9,"tags":["B"],"quality":{{JsonSerializer.Serialize(other)}} }]}
            """);
        Assert.Equal(8, Order(result, "current")[3]);
        Assert.Equal(fourth, Order(result, "currentPage")[3]);
    }

    [Fact]
    public void CompletionUsesOnlyParticipatingRatedAttitudesAndPreservesTheMiddleClass()
    {
        var result = Run("""
            {"history":[{"id":1,"tags":["A"],"attitude":0},{"id":2,"tags":["A"],"completed":false,"attitude":-1},
                        {"id":3,"tags":["A"],"exclude":true,"attitude":1},{"id":4,"tags":["A"]}],
             "pool":[{"id":5,"tags":["A"]}]}
            """);
        Assert.Equal(1.5 / 2.5, result.GetProperty("completion")[1].GetDouble(), 10);
        Assert.Equal(1.5 / 3.5, result.GetProperty("prior")[2].GetDouble(), 10);
        Assert.Equal(0, result.GetProperty("direction")[0].GetInt32());
    }

    [Fact]
    public void LabelsCannotSlipIntoCandidateInputAndAGroupCannotAppearTwice()
    {
        Assert.Throws<JsonException>(() => Run("""{"history":[],"pool":[{"id":1,"tags":[],"rating":8}]}"""));
        Assert.Throws<ArgumentException>(() => Run("""
            {"history":[{"id":3,"tags":["A"]}],"pool":[{"id":3,"tags":["B"]}]}
            """));
        Assert.Throws<ArgumentException>(() => Run("""
            {"history":[],"pool":[{"id":3,"tags":[]},{"id":3,"tags":[]}]}
            """));
    }
}
