using System.Text.Json;

namespace AniMeido.Tests;

public sealed class RecommendationRecallBenchmarkTests
{
    [Fact]
    public async Task ReplayWindowKeepsTheRealSourcesDiscoveriesAndEntryOrder()
    {
        var catalog = Enumerable.Range(1, 56).Select(id => new
        {
            id, tags = new[] { "A" }, studios = new[] { 101 }, year = 2020,
            quality = id <= 46 ? 8 : 7.45, votes = id <= 46 ? 1200 : 200,
            prequels = id == 2 ? new[] { 1 } : Array.Empty<int>(),
        });
        var history = new[] { new { id = 1, rating = (int?)null, following = true } };
        async Task<JsonElement> Run(int[]? replayWindow = null) =>
            JsonSerializer.Deserialize<JsonElement>(await RecommendationRecallBenchmark.EvaluateAsync(
                JsonSerializer.Serialize(new { catalog, history, replayWindow })));
        static int[] Ids(JsonElement result, string key) =>
            result.GetProperty(key).EnumerateArray().Select(v => v.GetInt32()).ToArray();

        var current = await Run();
        Assert.True(current.GetProperty("tagSources").GetProperty("A").GetDouble() > 0);
        var original = Ids(current, "entryPage");
        Assert.Contains(original, id => id > 46);
        Assert.NotEqual(2, original[0]);
        var window = Ids(current, "window");
        var replay = await Run(window.Reverse().ToArray());
        Assert.Equal(original, Ids(replay, "entryPage"));
        var extra = Ids(current, "found").Except(window).First();
        Assert.Equal([extra], Ids(await Run([extra]), "entryPage"));
    }

    [Fact]
    public async Task ReplayWindowRejectsUnretrievedOrRepeatedTitlesAndExcessDetails()
    {
        var catalog = Enumerable.Range(1, 42).Select(id => new
        {
            id, tags = new[] { id == 42 ? "B" : "A" }, studios = Array.Empty<int>(), year = 2020, quality = 8,
        });
        var history = new[] { new { id = 1, rating = 8 } };
        Task<string> Run(int[] replayWindow) => RecommendationRecallBenchmark.EvaluateAsync(
            JsonSerializer.Serialize(new { catalog, history, replayWindow }));
        await Assert.ThrowsAsync<JsonException>(() => Run([1]));
        await Assert.ThrowsAsync<JsonException>(() => Run([42]));
        await Assert.ThrowsAsync<JsonException>(() => Run([2, 2]));
        await Assert.ThrowsAsync<JsonException>(() => Run(Enumerable.Range(2, 31).ToArray()));
    }

    [Theory]
    [InlineData(false, 8.1, 2)]
    [InlineData(true, 8.1, 3)]
    [InlineData(true, 8.25, 2)]
    [InlineData(true, 8.5, 2)]
    public async Task EntryComparisonUsesOnlyCompletionsAndTheSameDetails(bool following, double score, int first)
    {
        var catalog = Enumerable.Range(1, 3).Select(id => new
        {
            id, tags = new[] { "A" }, studios = Array.Empty<int>(), year = 2020,
            quality = id == 2 ? score : 8, prequels = id == 2 ? new[] { 1 } : Array.Empty<int>(),
        });
        var history = new[] { new { id = 1, rating = (double?)null, following } };
        var result = JsonSerializer.Deserialize<JsonElement>(await RecommendationRecallBenchmark.EvaluateAsync(
            JsonSerializer.Serialize(new { catalog, history })));

        Assert.Equal(2, result.GetProperty("page")[0].GetInt32());
        Assert.Equal(first, result.GetProperty("entryPage")[0].GetInt32());
        Assert.True(result.GetProperty("samePool").GetBoolean());
        Assert.Equal(2, result.GetProperty("withoutNominationPage")[0].GetInt32());
        Assert.Equal(2, result.GetProperty("priorDetails").GetInt32());
        Assert.Equal(2, result.GetProperty("priorQueries").GetInt32());
        Assert.Equal([2, 3], result.GetProperty("entryPage").EnumerateArray().Select(w => w.GetInt32()).Order());
        Assert.Equal(2, result.GetProperty("details").GetInt32());
        Assert.Equal(2, result.GetProperty("queries").GetInt32());

        var batches = JsonSerializer.Deserialize<JsonElement>(await RecommendationRecallBenchmark.EvaluateAsync(
            JsonSerializer.Serialize(new { catalog, history, batches = 2 })));
        Assert.Equal(first, batches.GetProperty("reuse")[0].GetProperty("page")[0].GetInt32());
        Assert.Equal(first, batches.GetProperty("restart")[0].GetProperty("page")[0].GetInt32());
    }

    [Theory]
    [InlineData(2000, 6, true)]
    [InlineData(2015, 6, true)]
    [InlineData(2000, 1, false)]
    public async Task RepeatedSavesCanPromoteEitherAnOlderOrALaterEra(int year, int n, bool changed)
    {
        var catalog = Enumerable.Range(1, n + 40).Select(id => new
        {
            id, tags = new[] { "A" }, studios = Array.Empty<int>(),
            year = id <= n || id > n + 30 ? year : year == 2000 ? 2015 : 2000, quality = id > n + 30 ? 7.95 : 8d,
        });
        var history = Enumerable.Range(1, n).Select(id => new { id, rating = (double?)null, following = true });
        var result = JsonSerializer.Deserialize<JsonElement>(await RecommendationRecallBenchmark.EvaluateAsync(
            JsonSerializer.Serialize(new { catalog, history })));
        Assert.DoesNotContain(result.GetProperty("ratingYearsWindow").EnumerateArray(), x => x.GetInt32() > n + 30);
        var eras = result.GetProperty("yearEffects");
        if (changed)
            Assert.True(eras.GetProperty(year.ToString()).GetDouble() > 0);
        else
            Assert.Equal(JsonValueKind.Null, eras.ValueKind);
        Assert.Equal(changed, result.GetProperty("window").EnumerateArray().Any(x => x.GetInt32() > n + 30));
        Assert.Equal(changed, result.GetProperty("page").EnumerateArray().Any(x => x.GetInt32() > n + 30));
    }

    [Fact]
    public async Task BatchReplayComparesCursorReuseWithExcludingOnlyTheLastTwenty()
    {
        var catalog = Enumerable.Range(1, 66).Select(id => new
        {
            id, tags = new[] { "A" }, studios = Array.Empty<int>(), year = 2020, quality = 8,
        });
        var history = new[] { new { id = 1, rating = 9 } };
        var result = JsonSerializer.Deserialize<JsonElement>(await RecommendationRecallBenchmark.EvaluateAsync(
            JsonSerializer.Serialize(new { catalog, history, batches = 4 })));
        static int[] Ids(JsonElement batch) => batch.GetProperty("page").EnumerateArray().Select(i => i.GetInt32()).ToArray();
        var prior = result.GetProperty("restart").EnumerateArray().ToArray();
        var current = result.GetProperty("reuse").EnumerateArray().ToArray();
        Assert.Equal(Ids(prior[0]), Ids(current[0]));
        Assert.Equal(Ids(prior[0]), Ids(prior[2]));
        Assert.Equal([20, 20, 20, 5], current.Select(b => Ids(b).Length));
        Assert.Equal(Enumerable.Range(2, 65), current.SelectMany(Ids).Order());
        Assert.Equal(65, current.Sum(b => b.GetProperty("details").GetInt32()));
        Assert.Equal(5, current.Sum(b => b.GetProperty("queries").GetInt32()));
    }

    [Fact]
    public async Task CalendarReplayHonorsTheThreeYearBoundaryDownToTheDay()
    {
        var catalog = Enumerable.Range(1, 32).Select(id => new
        {
            id, tags = new[] { "A" }, studios = Array.Empty<int>(), year = 2023,
            airDate = id == 32 ? "2023-12-20" : "2023-12-19", quality = id == 32 ? 7 : 8,
        });
        async Task<int[]> Read(string asOf)
        {
            var history = new[] { new { id = 1, rating = 8 } };
            var result = JsonSerializer.Deserialize<JsonElement>(await RecommendationRecallBenchmark.EvaluateAsync(
                JsonSerializer.Serialize(new { catalog, history, asOf })));
            return result.GetProperty("window").EnumerateArray().Select(i => i.GetInt32()).ToArray();
        }
        Assert.Contains(32, await Read("2026-12-20"));
        Assert.DoesNotContain(32, await Read("2026-12-21"));
    }

    [Fact]
    public async Task SharedCastCanRetrieveATitleWithNoSharedTagsOrStudio()
    {
        var catalog = Enumerable.Range(1, 3).Select(id => new
        {
            id, tags = Array.Empty<string>(), studios = Array.Empty<int>(), year = 2018,
            actors = new[] { id < 3 ? 17 : 18 }, quality = 7,
        });
        var history = new[] { new { id = 1, rating = 8.5 } };
        var result = JsonSerializer.Deserialize<JsonElement>(await RecommendationRecallBenchmark.EvaluateAsync(
            JsonSerializer.Serialize(new { catalog, history })));
        Assert.Equal(2, Assert.Single(result.GetProperty("page").EnumerateArray()).GetInt32());
    }

    [Theory]
    [InlineData(7.8, 20, 19)]
    [InlineData(7.6, 10, 10)]
    public async Task KnownTagAffinityHelpsDecideWhichTitlesReceiveDetails(
        double qualityA, int detailsA, int displayedA)
    {
        // 两个来源各有 20 部。用户一贯给 A 更高的相对评价，但摘要只能弥补有限的口碑差距。
        var catalog = Enumerable.Range(1, 52).Select(id => new
        {
            id, tags = new[] { id <= 4 || id is >= 13 and <= 32 ? "A" : id is >= 7 and <= 12 ? "C" : "B" },
            studios = Array.Empty<int>(), year = 2020,
            quality = id <= 12 ? (id is 5 or 6 ? 8d : 7d) : id <= 32 ? qualityA : 7.9,
        });
        var history = Enumerable.Range(1, 12).Select(id => new { id, rating = id <= 4 ? 9 : id <= 6 ? 7 : 5 });
        var result = JsonSerializer.Deserialize<JsonElement>(await RecommendationRecallBenchmark.EvaluateAsync(
            JsonSerializer.Serialize(new { catalog, history })));

        static int CountA(JsonElement response, string stage) =>
            response.GetProperty(stage).EnumerateArray().Count(i => i.GetInt32() is >= 13 and <= 32);
        Assert.Equal(30, result.GetProperty("details").GetInt32());
        Assert.Equal(30, result.GetProperty("priorDetails").GetInt32());
        Assert.Equal(30, result.GetProperty("ratingYearsDetails").GetInt32());
        Assert.True(result.GetProperty("samePool").GetBoolean());
        Assert.Equal(result.GetProperty("queries").GetInt32(), result.GetProperty("priorQueries").GetInt32());
        Assert.Equal(result.GetProperty("queries").GetInt32(), result.GetProperty("ratingYearsQueries").GetInt32());
        Assert.Equal(10, CountA(result, "qualityWindow"));
        Assert.Equal(10, CountA(result, "withoutNominationWindow"));
        Assert.Equal(10, CountA(result, "withoutNominationPage"));
        Assert.Equal(detailsA, CountA(result, "window"));
        Assert.Equal(displayedA, CountA(result, "page")); // 即使 A 进满 20 部，近作仍给 B 留一个换口味的位置。
    }

    [Fact]
    public async Task FollowedTitlesCanSupplyAnEntranceWithoutBecomingRatedCompletions()
    {
        // A：一条关注（+1）与一个低分（−1.5）抵消。换成看完（+2）才够作入口。
        // C：只有一条未评分的关注，仍然可以找相似作。
        var catalog = Enumerable.Range(1, 7).Select(id => new
        {
            id, tags = new[] { id is 1 or 2 or 5 ? "A" : id is 3 or 6 ? "B" : "C" },
            studios = Array.Empty<int>(), year = 2019, quality = 7,
        });
        async Task<int[]> Window(bool following)
        {
            var history = new[]
            {
                new { id = 1, rating = (int?)null, following },
                new { id = 2, rating = (int?)5, following = false },
                new { id = 3, rating = (int?)8, following = false },
                new { id = 4, rating = (int?)null, following = true },
            };
            var result = JsonSerializer.Deserialize<JsonElement>(await RecommendationRecallBenchmark.EvaluateAsync(
                JsonSerializer.Serialize(new { catalog, history })));
            return result.GetProperty("window").EnumerateArray().Select(i => i.GetInt32()).ToArray();
        }

        Assert.Equal(new[] { 6, 7 }, await Window(true));
        Assert.Equal(new[] { 5, 6, 7 }, await Window(false));
    }

    [Fact]
    public async Task AHighlyRatedTitleCanReachThePageEvenThroughAWeakerSource()
    {
        // 高频题材 A 命中 40 部；题材 B 只有一部，但分数高。两路均有正向历史。
        var titles = Enumerable.Range(1, 47).Select(id => new
        {
            id,
            tags = new[] { id is 3 or 47 ? "B" : id is 4 or 5 or 6 ? "C" : "A" },
            studios = Array.Empty<int>(),
            year = id % 2 == 0 ? 2020 : 2010,
            quality = id == 47 ? 9.5 : 7.0,
        }).ToArray();
        var history = new[] { 10, 9, 8, 6, 5, 4 }.Select((rating, i) => new { id = i + 1, rating });
        async Task<JsonElement> Run(bool reverse)
        {
            var data = JsonSerializer.Serialize(new { catalog = reverse ? titles.Reverse() : titles, history });
            return JsonSerializer.Deserialize<JsonElement>(await RecommendationRecallBenchmark.EvaluateAsync(data));
        }

        var result = await Run(false);
        static int[] Ids(JsonElement r, string name) =>
            r.GetProperty(name).EnumerateArray().Select(i => i.GetInt32()).ToArray();
        Assert.Contains(47, Ids(result, "previousFound"));
        Assert.Contains(47, Ids(result, "found"));
        Assert.DoesNotContain(47, Ids(result, "previousWindow"));
        Assert.Equal(30, Ids(result, "window").Distinct().Count());
        Assert.Equal(30, result.GetProperty("details").GetInt32());
        Assert.DoesNotContain(Ids(result, "found"), i => i <= 6);
        Assert.Contains(47, Ids(result, "window"));
        Assert.Equal(47, Ids(result, "page")[0]);
        Assert.Equal(Ids(result, "page"), Ids(await Run(true), "page"));
    }

    [Fact]
    public async Task WishCountsCannotBuyTheFourQuieterNominationSlots()
    {
        async Task<JsonElement> Run(long? wishes, double quality = 7.7, long votes = 250, int year = 2020,
            string platform = "mal")
        {
            var history = new[] { new { id = 1, rating = (int?)null, following = true },
                new { id = 2, rating = (int?)null, following = true } };
            var catalog = Enumerable.Range(1, 62).Select(id => new
            {
                id, tags = new[] { id == 1 || id is >= 3 and <= 32 ? "A" : "B" },
                studios = Array.Empty<int>(), year,
                quality = id == 62 ? quality : id is >= 23 and <= 32 or > 52 ? 7.75 : 8,
                votes = id == 62 ? votes : id is >= 23 and <= 32 or > 52 ? 250 : 1000,
                wishes = id == 62 ? wishes : 50,
                wishPlatform = id == 62 ? platform : "mal",
            });
            return JsonSerializer.Deserialize<JsonElement>(await RecommendationRecallBenchmark.EvaluateAsync(
                JsonSerializer.Serialize(new { catalog, history })));
        }

        static int[] Ids(JsonElement result, string key) =>
            result.GetProperty(key).EnumerateArray().Select(v => v.GetInt32()).ToArray();
        var missing = await Run(null);
        var near = await Run(300);
        var regular = await Run(300, 7.96);
        var far = await Run(3000, 7.87);
        var popular = await Run(3000, votes: 1000);
        var biggerAudience = await Run(85, 7.96, votes: 625);
        var barelyRated = await Run(12, 7.96, votes: 1);
        var older = await Run(3000, 7.96, year: 2010);
        var differentPlatform = await Run(3000, 7.96, platform: "bangumi");
        Assert.Equal(Ids(missing, "found"), Ids(near, "found"));
        Assert.DoesNotContain(62, Ids(missing, "window"));
        Assert.DoesNotContain(62, Ids(popular, "discoveries"));
        // 接近常规门槛时可直接争取常规位，把四个探索位留给其他作品。
        Assert.Equal(5, Ids(regular, "discoveries").Length);
        foreach (var page in new[] { far, biggerAudience, barelyRated, older, differentPlatform })
            Assert.Equal(4, Ids(page, "discoveries").Length);
        Assert.DoesNotContain(62, Ids(near, "window"));
        Assert.Equal(4, Ids(near, "discoveries").Length);
        Assert.Equal(Ids(missing, "page").Take(10), Ids(near, "page").Take(10));
        Assert.Equal(30, near.GetProperty("details").GetInt32());
        Assert.Equal(4, near.GetProperty("queries").GetInt32());
    }

    [Fact]
    public async Task WishInterestSeparatesOtherwiseEqualAdmissionsOutsideOfExploration()
    {
        var history = new[] { new { id = 1, rating = (int?)null, following = true },
            new { id = 2, rating = (int?)null, following = true } };
        var catalog = Enumerable.Range(1, 42).Select(id => new
        {
            id, tags = new[] { id == 1 || id is >= 3 and <= 22 ? "A" : "B" },
            studios = Array.Empty<int>(), year = 2020,
            quality = 8, votes = 500, wishes = id == 42 ? 200 : 50,
        });
        var result = JsonSerializer.Deserialize<JsonElement>(await RecommendationRecallBenchmark.EvaluateAsync(
            JsonSerializer.Serialize(new { catalog, history })));
        Assert.Contains(42, result.GetProperty("window").EnumerateArray().Select(v => v.GetInt32()));
        Assert.Empty(result.GetProperty("discoveries").EnumerateArray());
    }

    [Fact]
    public async Task DiscoveryUsesReferenceVotesWithoutChangingTheBlindPoolOrDetailBudget()
    {
        async Task<int[]> Page(int votes)
        {
            var catalog = Enumerable.Range(1, 86).Select(id => new
            {
                id, tags = new[] { id is 4 or 5 or 6 ? "C" : id == 3 || id > 46 ? "B" : "A" },
                studios = Array.Empty<int>(), year = 2020, quality = id is >= 37 and <= 46 ? 7.45 : 8,
                votes = id is >= 37 and <= 46 ? votes : 1200,
            });
            var history = new[] { 10, 9, 9, 5, 4, 3 }.Select((rating, i) => new { id = i + 1, rating });
            var result = JsonSerializer.Deserialize<JsonElement>(await RecommendationRecallBenchmark.EvaluateAsync(
                JsonSerializer.Serialize(new { catalog, history })));
            Assert.Equal(30, result.GetProperty("details").GetInt32());
            var ids = result.GetProperty("page").EnumerateArray().Select(i => i.GetInt32()).ToArray();
            Assert.Equal(20, ids.Distinct().Count());
            Assert.DoesNotContain(ids, i => i <= 6);
            return ids;
        }

        var usual = await Page(1200);
        var discovery = await Page(200);
        Assert.Equal(usual.Take(10), discovery.Take(10));
        Assert.DoesNotContain(usual, i => i is >= 37 and <= 46);
        Assert.Equal(4, discovery.Count(i => i is >= 37 and <= 46));
        Assert.Equal(usual, await Page(0));
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public async Task QuieterWithinOneTagDoesNotMeanQuieterThanTheWorkItWouldReplace(bool alsoA, int swaps)
    {
        // B 的后排比 B 的头部冷门，但仍比 A 更热门。只有 B 单独提供了多样性位置时能替换那一部。
        var catalog = Enumerable.Range(1, 86).Select(id => new
        {
            id, tags = alsoA && id > 46 ? ["A", "B"] : new[] { id is 4 or 5 or 6 ? "C" : id == 3 || id > 46 ? "B" : "A" },
            studios = Array.Empty<int>(), year = 2020,
            quality = id <= 46 ? 8 : id <= 76 ? 7.9 : 7.45,
            votes = id <= 46 ? 1000 : id <= 76 ? 6000 : 2000,
        });
        var history = new[] { 10, 9, 9, 5, 4, 3 }.Select((rating, i) => new { id = i + 1, rating });
        var result = JsonSerializer.Deserialize<JsonElement>(await RecommendationRecallBenchmark.EvaluateAsync(
            JsonSerializer.Serialize(new { catalog, history })));
        Assert.Contains(result.GetProperty("window").EnumerateArray(), x => x.GetInt32() > 76);
        Assert.Equal(swaps, result.GetProperty("page").EnumerateArray().Count(x => x.GetInt32() > 76));
    }

    [Fact]
    public async Task PreviousSourcesAreNotRecomputedFromTodaysRetrievedPool()
    {
        // 只有六个题材入口。F 净分 1.05；G 两个 9 分和一个 5 分，净分 0.45，正贡献合计 2.1。
        int[] ratings = [10, 10, 10, 10, 10, 9, 9, 9, 6, 6, 6, 6, 6, 6, 6, 5, 3, 3, 3, 3];
        string[] tags = ["A", "B", "C", "D", "E", "F", "G", "G", "N", "N", "N", "N", "N", "N", "N", "G", "N", "N", "N", "N", "F", "G"];
        var json = JsonSerializer.Serialize(new
        {
            catalog = tags.Select((name, i) => new
            {
                id = i + 1, tags = new[] { name }, studios = Array.Empty<int>(), year = 2020, quality = 7,
            }),
            history = ratings.Select((rating, i) => new { id = i + 1, rating }),
        });
        var result = JsonSerializer.Deserialize<JsonElement>(await RecommendationRecallBenchmark.EvaluateAsync(json));
        Assert.Equal(21, Assert.Single(result.GetProperty("previousFound").EnumerateArray()).GetInt32());
        Assert.Equal(22, Assert.Single(result.GetProperty("found").EnumerateArray()).GetInt32());
        Assert.Equal(22, Assert.Single(result.GetProperty("sourceWindow").EnumerateArray()).GetInt32());
    }

    [Theory]
    [InlineData(2000, 2010, 5)]
    [InlineData(2010, 2000, 6)]
    [InlineData(0, 0, 5)]
    public async Task PremierePreferenceComesFromTheViewerRatherThanFavoringNewerWorks(
        int preferred, int other, int expected)
    {
        int[] years = [preferred, other, preferred, other, 2000, 2010];
        var json = JsonSerializer.Serialize(new
        {
            catalog = years.Select((year, i) => new
            {
                id = i + 1, tags = new[] { i is 2 or 3 ? "B" : "A" }, studios = Array.Empty<int>(), year, quality = 7,
            }),
            history = new[] { 10, 8, 5, 3 }.Select((rating, i) => new { id = i + 1, rating }),
        });
        var result = JsonSerializer.Deserialize<JsonElement>(await RecommendationRecallBenchmark.EvaluateAsync(json));
        Assert.Equal(5, result.GetProperty("previousPage")[0].GetInt32());
        Assert.Equal(expected, result.GetProperty("page")[0].GetInt32());
    }

    [Fact]
    public async Task TheCatalogModelsSkippingSeenWorksBeforeTruncatingATagPage()
    {
        // A 的前 20 部都已看过。B 自己足够凑满一页，不会触发额外请求。
        var catalog = Enumerable.Range(1, 62).Select(id => new
        {
            id, tags = new[] { id <= 20 || id == 22 ? "A" : "B" }, studios = Array.Empty<int>(),
            year = id <= 22 || id % 2 == 0 ? 2010 : 2020, quality = id == 22 ? 7 : 8,
        });
        var history = Enumerable.Range(1, 21).Select(id => new { id, rating = 8 });
        var result = JsonSerializer.Deserialize<JsonElement>(await RecommendationRecallBenchmark.EvaluateAsync(
            JsonSerializer.Serialize(new { catalog, history })));
        Assert.DoesNotContain(result.GetProperty("previousFound").EnumerateArray(), x => x.GetInt32() == 22);
        Assert.Contains(result.GetProperty("found").EnumerateArray(), x => x.GetInt32() == 22);
        Assert.Equal(4, result.GetProperty("queries").GetInt32());
    }

    [Fact]
    public async Task FixedPoolIgnoresRetrievalAndDoesNotOfferHistory()
    {
        var json = JsonSerializer.Serialize(new
        {
            catalog = Enumerable.Range(1, 31).Select(id => new
            {
                id, tags = new[] { "A" }, studios = Array.Empty<int>(), year = 2010, quality = id / 10.0,
            }),
            history = new[] { new { id = 31, rating = 1 } },
            rankOnly = true,
        });
        var result = JsonSerializer.Deserialize<JsonElement>(await RecommendationRecallBenchmark.EvaluateAsync(json));
        foreach (var key in new[] { "previous", "current" })
            Assert.Equal(Enumerable.Range(11, 20).Reverse(), result.GetProperty(key).EnumerateArray().Select(x => x.GetInt32()));
        Assert.False(result.TryGetProperty("found", out _));
    }

    [Fact]
    public async Task HeldOutAnswersCannotEnterTheCatalog()
    {
        await Assert.ThrowsAsync<JsonException>(() => RecommendationRecallBenchmark.EvaluateAsync("""
            {"catalog":[{"id":1,"tags":["A"],"studios":[],"year":2010,"quality":7,"rating":9}],"history":[]}
            """));
    }
}
