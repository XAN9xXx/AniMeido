using System.Diagnostics;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using Xunit.Abstractions;

namespace AniMeido.Tests;

public sealed class PersonalTasteModelTests(ITestOutputHelper output)
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch.AddDays(100);
    private static readonly RecommendationFeature[] SciencePolitics = Tags("科幻", "政治");
    private static readonly RecommendationFeature[] SchoolLife = Tags("校园", "日常");
    private static readonly RecommendationFeature[] ScienceLife = Tags("科幻", "日常");
    private static readonly RecommendationFeature[] SchoolPolitics = Tags("校园", "政治");

    private static RecommendationFeature[] Tags(params string[] names) => names
        .Select(t => new RecommendationFeature(RecommendationFeatureKind.Tag, t, t)).ToArray();

    private static TasteObservation Work(int id, WorkAttitude? attitude, RecommendationFeature[] tags) =>
        new(id, tags, new(attitude), AnimeTrackingStatus.Completed);

    private static TasteObservation[] Combinations(int count, bool conflicting = false)
    {
        var pairs = new[] { SciencePolitics, SchoolLife, ScienceLife, SchoolPolitics };
        return pairs.SelectMany((pair, index) => Enumerable.Range(0, count).Select(i =>
            Work(index * count + i + 1, (conflicting ? i % 2 == 0 : index < 2)
                ? WorkAttitude.Like : WorkAttitude.Dislike, pair))).ToArray();
    }

    [Fact]
    public void EqualLikeCountsDoNotMeanNeutralAndDislikeAreInterchangeable()
    {
        var rows = Combinations(2).Where(x => x.AnimeId is 1 or 2 or 5 or 6).ToArray();
        var mixed = new PersonalTasteModel(rows, Now).Completion;
        var neutral = new PersonalTasteModel(rows.Select(x => x.AnimeId < 5 ? x :
            x with { Preference = new(WorkAttitude.Neutral) }), Now).Completion;
        Assert.Equal(2.5 / 5.5, mixed.Distribution!.Value.Like, 10);
        Assert.Equal(mixed.Distribution.Value.Like, neutral.Distribution!.Value.Like);
        Assert.Equal(2.5 / 5.5, neutral.Distribution.Value.Neutral, 10);
        Assert.Equal(0, mixed.Hint, 10);
        Assert.Equal(2.0 / 5.5, neutral.Hint, 10);
    }

    [Fact]
    public void HabitIsNotAStatementAndItsRepeatedUseCannotCreateConfidence()
    {
        var rows = Enumerable.Range(1, 100).Select(id => Work(id, null, SciencePolitics)).ToArray();
        var preferred = new PersonalTasteModel(rows, Now, new(CompletionHabit.UsuallyLike));
        var prediction = preferred.Predict(SciencePolitics);
        Assert.Null(preferred.Completion.Distribution);
        Assert.Equal((0d, 1d), preferred.Completion.LikeRange);
        Assert.Null(prediction.Estimate);
        Assert.Equal(1.0 / 3, prediction.Familiarity, 10);
        Assert.Equal(0, new PersonalTasteModel(rows, Now).Predict(SciencePolitics).Familiarity);
        var exception = Work(101, WorkAttitude.Dislike, SciencePolitics) with { SeriesId = 7 };
        var series = rows.Select(x => x with { SeriesId = 7 }).Append(exception);
        var model = new PersonalTasteModel(series, Now, new(CompletionHabit.UsuallyLike));
        Assert.Equal(-1.0 / 3, model.Predict(SciencePolitics).Familiarity, 10);
        Assert.Equal(1, model.Completion.Labeled);
        Assert.Equal((0d, 100d / 101), model.Completion.LikeRange);
    }

    [Fact]
    public void MissingMetadataAndExcludedRecordsHaveDifferentDenominators()
    {
        var first = Work(1, WorkAttitude.Dislike, ScienceLife);
        TasteObservation[] rows = [first, Work(2, WorkAttitude.Like, []),
            Work(3, WorkAttitude.Like, SciencePolitics) with { Preference = new(WorkAttitude.Like, true), LastViewed = Now },
            Work(4, WorkAttitude.Like, SciencePolitics) with { Status = AnimeTrackingStatus.Blocked },
            Work(5, null, SciencePolitics) with { Rating = 9 }];
        var m = new PersonalTasteModel(rows, Now, new(LikeFrom: 8));
        Assert.Equal((3, 2, 2), (m.Completion.Total, m.Completion.Labeled, m.Completion.Groups));
        Assert.Equal(1, m.UsableLabels);
        Assert.Equal(0, m.Predict(SciencePolitics).Interest);
        Assert.Equal(new PersonalTasteModel([first], Now).Baseline, m.Baseline);
        Assert.Throws<ArgumentException>(() => new PersonalTasteModel([first, first], Now));
    }

    [Fact]
    public void ScoresAndRecencySupportDiscoveryButDoNotWriteBackAttitudes()
    {
        var r = Work(1, null, SciencePolitics) with { Rating = 7, LastViewed = Now.AddDays(-14) };
        var habits = new PreferenceHabits(CompletionHabit.UsuallyLike, 8, 4);
        var m = new PersonalTasteModel([r], Now, habits);
        var a = m.Predict(SciencePolitics);
        Assert.Null(a.Estimate);
        Assert.Equal(0, a.Familiarity);
        Assert.Equal(1.0 / 3, a.Interest, 10);
        Assert.Equal(0, new PersonalTasteModel([r], Now.AddDays(-15), habits).Predict(SciencePolitics).Interest);
        var neutral = r with { Rating = 9, Preference = new(WorkAttitude.Neutral) };
        var b = new PersonalTasteModel([neutral], Now, habits).Predict(SciencePolitics);
        Assert.Equal(0, b.Familiarity);
        Assert.Equal(0, b.Interest);
        var higher = Work(2, null, SchoolLife) with { Rating = 8 };
        var relative = new PersonalTasteModel([r, higher], Now);
        Assert.True(relative.Predict(SciencePolitics).Familiarity < 0);
        Assert.True(relative.Predict(SchoolLife).Familiarity > 0);
        Assert.Null(relative.Baseline);
    }

    [Fact]
    public void PublicScoreCorrectionUsesOneVotePerSeriesAndIsIndependentOfRatingScaleOffset()
    {
        var a = Work(1, null, Tags("科幻")) with { Rating = 8, PublicScore = 8, SeriesId = 1 };
        var b = Work(2, null, Tags("校园")) with { Rating = 7, PublicScore = 5 };
        var model = new PersonalTasteModel([a, b], Now);
        var lift = model.Predict(Tags("校园")).RatingLift;
        Assert.Equal(1d / 17, lift, 10);
        Assert.Equal(-lift, model.Predict(Tags("科幻")).RatingLift, 10);
        Assert.Equal(lift / Math.Sqrt(2), model.Predict(Tags("校园", "新题材")).RatingLift, 10);
        Assert.Equal(0, model.Predict(Tags("校园")).Familiarity);
        Assert.Null(model.Baseline);
        var repeated = Enumerable.Range(3, 10).Select(i => a with { AnimeId = i });
        var shifted = new PersonalTasteModel(repeated.Append(b).Select(w =>
            w with { Rating = w.Rating - 3 }).Reverse(), Now);
        Assert.Equal(lift, shifted.Predict(Tags(" 校园 ", "校园", "日本")).RatingLift, 10);
        Assert.Equal(0, model.Predict(Tags("新题材")).RatingLift);
        Assert.Equal(0, new PersonalTasteModel([a, b with { Rating = 8 }], Now).Predict(b.Features).RatingLift);
    }

    [Fact]
    public void RepeatedInterestInAPeriodDoesNotTurnSavesIntoLikes()
    {
        var following = Enumerable.Range(1, 6).Select(i => Work(i, null, SchoolLife) with
        {
            Status = AnimeTrackingStatus.Following, PremiereYear = 2000,
        }).ToArray();
        var model = new PersonalTasteModel(following, Now);
        var years = Assert.IsType<Dictionary<int, double>>(model.Ranking.Basis.PremiereEffects);
        Assert.Equal(.12, years[2000], 10);
        Assert.Equal(years[1998], years[2002], 10);
        Assert.True(years[2003] < years[2000]);
        Assert.DoesNotContain(2010, years.Keys);
        Assert.Null(model.Ranking.Basis.RatingEffects);
        Assert.Null(model.Baseline);
        Assert.Equal(0, model.Completion.Total);
        Assert.Equal(0, model.Labels);
        Assert.Equal(0, model.Predict(SchoolLife).Familiarity);

        var done = following.Select(x => x with { Status = AnimeTrackingStatus.Completed });
        var watched = new PersonalTasteModel(done, Now);
        Assert.Equal(.18, watched.Ranking.Basis.PremiereEffects![2000], 10);
        Assert.Null(new PersonalTasteModel(done, Now, new(Completion: CompletionHabit.Ignore))
            .Ranking.Basis.PremiereEffects);
    }

    [Fact]
    public void PremiereInterestUsesDistinctSeriesAndRespectsCorrections()
    {
        var a = Work(1, null, SchoolLife) with { SeriesId = 4, PremiereYear = 2000 };
        var b = a with { AnimeId = 2, SeriesId = 5 };
        var c = a with { AnimeId = 3, SeriesId = 6 };
        var repeat = a with { AnimeId = 4, PremiereYear = 2014 };
        var expected = new PersonalTasteModel([a, b, c], Now).Ranking.Basis.PremiereEffects;
        Assert.NotNull(expected);
        var expanded = new PersonalTasteModel([repeat, c, a, b], Now);
        Assert.Equal(expected, expanded.Ranking.Basis.PremiereEffects);
        Assert.Null(new PersonalTasteModel([a, b, c, repeat with { Preference = new(WorkAttitude.Neutral) }], Now)
            .Ranking.Basis.PremiereEffects);
        foreach (var skip in new[]
        {
            c with { SeriesId = 5 }, c with { PremiereYear = null }, c with { PremiereYear = 0 },
            c with { Preference = new(ExcludeFromLearning: true) },
            c with { Preference = new(WorkAttitude.Neutral) },
            c with { Preference = new(WorkAttitude.Dislike) }, c with { Rating = 3 },
            c with { Status = AnimeTrackingStatus.Blocked }, c with { Status = AnimeTrackingStatus.NotInterested },
            c with { Status = AnimeTrackingStatus.Dropped }, c with { Status = AnimeTrackingStatus.Following },
        })
            Assert.Null(new PersonalTasteModel([a, b, skip], Now).Ranking.Basis.PremiereEffects);
    }

    [Fact]
    public void PremiereEffectsUseLocalResidualsAndGiveOneSeriesOneVote()
    {
        var a = Work(1, null, Tags("科幻")) with { Rating = 8, PublicScore = 7, SeriesId = 7, PremiereYear = 2000 };
        var b = Work(2, null, Tags("科幻")) with { Rating = 6, PublicScore = 7, PremiereYear = 2010 };
        var model = new PersonalTasteModel([a, b], Now);
        var effects = model.Ranking.Basis.PremiereEffects!;
        Assert.Equal(1d / 17, effects[2000], 10);
        Assert.Equal(-1d / 17, effects[2010], 10);
        Assert.Equal(1d / 33, effects[1995], 10);
        Assert.Equal(0, effects.GetValueOrDefault(2005), 10);
        Assert.DoesNotContain(1990, effects.Keys);
        Assert.DoesNotContain(2020, effects.Keys);
        var repeated = Enumerable.Range(3, 10).Select(i => a with { AnimeId = i, Rating = 6 });
        var shifted = new PersonalTasteModel(repeated.Append(b with { Rating = 4 }), Now);
        Assert.Equal(effects[2000], shifted.Ranking.Basis.PremiereEffects![2000], 10);
        Assert.Null(model.Baseline);

        // 题材已经解释的分差不再重复赋给首播年份。
        var different = new PersonalTasteModel([a, b with { Features = Tags("校园") }], Now);
        Assert.Equal((1 - 1d / 17) / 17, different.Ranking.Basis.PremiereEffects![2000], 10);
    }

    [Fact]
    public void PremiereEffectsNeedComparableLearningExamples()
    {
        var a = Work(1, null, SciencePolitics) with { Rating = 9, PublicScore = 7, SeriesId = 7, PremiereYear = 2000 };
        var b = Work(2, null, SchoolLife) with { Rating = 5, PublicScore = 6, PremiereYear = 2010 };
        foreach (var invalid in new[]
        {
            a with { Preference = new(ExcludeFromLearning: true) },
            a with { Preference = new(WorkAttitude.Neutral) },
            a with { Preference = new(WorkAttitude.Dislike) },
            a with { Preference = new(WorkAttitude.Like) },
            a with { PremiereYear = null }, a with { PremiereYear = 2010 },
            a with { Rating = 5 }, a with { PublicScore = null },
        })
            Assert.Null(new PersonalTasteModel([invalid, b], Now).Ranking.Basis.PremiereEffects);

        Assert.Null(new PersonalTasteModel([a, b with { SeriesId = 7 }], Now).Ranking.Basis.PremiereEffects);
        Assert.Null(new PersonalTasteModel([a, b], Now, new PreferenceHabits(LikeFrom: 8)).Ranking.Basis.PremiereEffects);
        var sibling = a with { AnimeId = 3, Preference = new(WorkAttitude.Neutral) };
        Assert.Null(new PersonalTasteModel([a, sibling, b], Now).Ranking.Basis.PremiereEffects);
    }

    [Fact]
    public void APreferenceOrLearningRestrictionNeverBecomesASecondNumericVote()
    {
        var a = Work(1, null, Tags("科幻")) with { Rating = 9, PublicScore = 6, SeriesId = 10 };
        var b = Work(2, null, Tags("校园")) with { Rating = 5, PublicScore = 7 };
        var c = Work(3, null, Tags("音乐")) with { Rating = 7, PublicScore = 7 };
        var excluded = new PersonalTasteModel([b, c], Now);
        foreach (var skip in new[]
        {
            a with { Status = AnimeTrackingStatus.Blocked },
            a with { Status = AnimeTrackingStatus.NotInterested },
            a with { Preference = new(ExcludeFromLearning: true) },
            a with { Preference = new(WorkAttitude.Dislike) },
            a with { Preference = new(WorkAttitude.Neutral) },
            a with { Preference = new(WorkAttitude.Like) },
            a with { PublicScore = null },
        })
        {
            var model = new PersonalTasteModel([skip, b, c], Now);
            Assert.Equal(0, model.Predict(a.Features).RatingLift);
            Assert.Equal(excluded.Predict(c.Features).RatingLift, model.Predict(c.Features).RatingLift, 10);
        }
        var sibling = a with { AnimeId = 4, Preference = new(WorkAttitude.Neutral) };
        var series = new PersonalTasteModel([a, b, c, sibling], Now);
        Assert.Equal(0, series.Predict(a.Features).RatingLift);
        Assert.Equal(0, series.Predict(a.Features).Familiarity);
        var custom = new PersonalTasteModel([a, b, c], Now, new(LikeFrom: 8));
        Assert.Equal(0, custom.Predict(a.Features).RatingLift);
        Assert.True(custom.Predict(a.Features).Familiarity > 0);
    }

    [Fact]
    public void RestoredRankingMatchesFoldedTagsButExplainsWithTheFirstOriginalLabel()
    {
        var wide = RecommendationFeature.FromTag("Ｉｄｏｌ");
        var narrow = RecommendationFeature.FromTag("idol");
        var music = RecommendationFeature.FromTag("音乐");
        Assert.NotEqual(wide.Key, narrow.Key);
        var model = new PersonalTasteModel(
            [Work(1, WorkAttitude.Like, [narrow, music]), Work(2, WorkAttitude.Dislike, ScienceLife)], Now);
        var restored = new TasteRanking(model.Ranking.Basis);
        Assert.Equal(model.Completion.Distribution, restored.Baseline);
        Assert.Equal(new TasteVector(1.5 / 3.5, .5 / 3.5, 1.5 / 3.5), restored.Baseline);
        Assert.Equal(model.Predict([narrow, music]), restored.Predict([wide, narrow, music]));

        var pair = restored.Example([wide, narrow, music]);
        Assert.True(pair.HasValue);
        Assert.Same(wide, pair.Value.First);
        Assert.Same(music, pair.Value.Second);
        Assert.Null(restored.Example([wide, narrow]));
    }

    [Fact]
    public void RatingLiftUsesOnlyDistinctContentAndCountsUnknownTagsInTheLength()
    {
        var ranking = new TasteRanking(new TasteBasis([], 0, new() { ["IDOL"] = 3, ["音乐"] = 6 }));
        var result = ranking.Predict([
            .. Tags(" idol ", "ＩＤＯＬ", "日本", "ＯＶＡ", "未知"),
            RecommendationFeature.FromTag("音乐") with { IsAttribute = true },
            new(RecommendationFeatureKind.Studio, "studio", "音乐"),
        ]);
        Assert.Equal(3 / Math.Sqrt(2), result.RatingLift, 12);
        Assert.Null(result.Estimate);
    }

    [Fact]
    public void NoFrequencyBoostForRepeatingASeasonOrAddingGenericAttributes()
    {
        var rows = Combinations(2);
        rows[0] = rows[0] with { SeriesId = 3 };
        var extra = Enumerable.Range(50, 9).Select(id => rows[0] with { AnimeId = id });
        var a = new PersonalTasteModel(rows, Now);
        var b = new PersonalTasteModel(rows.Concat(extra).Reverse(), Now);
        var x = a.Predict(SciencePolitics);
        var y = b.Predict([.. SciencePolitics, .. Tags(" 科幻 ", "日本", "TV", "漫画改"),
            new(RecommendationFeatureKind.Studio, "校园", "校园")]);
        Assert.Equal(8, b.Completion.Groups);
        Assert.Equal(x.Delta, y.Delta, 10);
        Assert.Equal(x.Mass, y.Mass, 10);
        Assert.Equal(x.EffectiveGroups, y.EffectiveGroups, 10);
        Assert.Equal(0.35, y.Familiarity, 10);
        Assert.Equal(0.6210526315789473, y.Estimate!.Value.Like, 10);
        Assert.Equal(1, y.Direction);
        Assert.Equal(-1, b.Predict(ScienceLife).Direction);
        Assert.Equal(b.Baseline, b.Predict(Tags("日本", "ＴＶ")).Estimate);
    }

    [Fact]
    public void NeutralShiftSurvivesZeroNetDirectionButTinyOverlapAndSingleSupportDoNot()
    {
        var rows = Enumerable.Range(1, 8).Select(i => Work(i, i <= 4 ? WorkAttitude.Neutral :
            i % 2 == 0 ? WorkAttitude.Like : WorkAttitude.Dislike, i <= 4 ? SciencePolitics : SchoolLife));
        var m = new PersonalTasteModel(rows, Now);
        var n = m.Predict(SciencePolitics);
        Assert.Equal(0, n.Direction);
        Assert.True(n.Estimate!.Value.Neutral > m.Baseline!.Value.Neutral);
        var rare = m.Predict([.. SciencePolitics, .. Tags(Enumerable.Range(1, 80).Select(i => $"额外{i}").ToArray())]);
        Assert.True(rare.Mass is > 0 and < 1);
        Assert.Equal(m.Baseline, rare.Estimate);
        var one = new PersonalTasteModel(Combinations(2).Skip(1), Now);
        Assert.Equal(one.Baseline, one.Predict(SciencePolitics).Estimate);
    }

    [Theory]
    [InlineData(2, false, 0.46960549996575185, 0.6297577854671282)]
    [InlineData(2, true, 0.8470900867107892, 0.6297577854671282)]
    [InlineData(4, false, 0.2583791784676018, 0.2583791784676018)]
    [InlineData(4, true, 0.6878770242988635, 0.5638200183654727)]
    public void HeldOutWorksMatchThreeWayReferenceError(int count, bool conflicting, double raw, double guarded)
    {
        var rows = Combinations(count, conflicting);
        double rawError = 0, guardedError = 0;
        foreach (var target in rows)
        {
            var model = new PersonalTasteModel(rows.Where(x => x.AnimeId != target.AnimeId), Now);
            var q = model.Predict(target.Features);
            var expected = target.Preference.Attitude!.Value;
            double Loss(TasteVector p) => Math.Pow(p.Like - (expected == WorkAttitude.Like ? 1 : 0), 2)
                + Math.Pow(p.Dislike - (expected == WorkAttitude.Dislike ? 1 : 0), 2) + p.Neutral * p.Neutral;
            rawError += Loss(q.Raw!.Value);
            guardedError += Loss(q.Estimate!.Value);
        }
        Assert.Equal(raw, rawError / rows.Length, 10);
        Assert.Equal(guarded, guardedError / rows.Length, 10);
    }

    private static RecommendationCandidate Candidate(int id, RecommendationFeature[] tags) =>
        new(new Anime(id, $"候选{id}", null, [], new(2026, 1, 1), null, "", 2026, 1, Score: 8), tags);

    [Fact]
    public void CombinationRecallRequiresImprovementOnUnseenGroups()
    {
        var coherent = new PersonalTasteModel(Combinations(4), Now);
        var contradictory = new PersonalTasteModel(Combinations(4, conflicting: true), Now);
        Assert.True(coherent.Ranking.HasCombinations);
        Assert.False(contradictory.Ranking.HasCombinations);
        // 给每一部配一个独有题材，训练样本能自我解释，却无法迁移。
        var isolated = new PersonalTasteModel(Combinations(4).Select(x =>
            x with { Features = Tags($"仅有{x.AnimeId}") }), Now);
        Assert.False(isolated.Ranking.HasCombinations);
        var seasons = new PersonalTasteModel(Combinations(4).Select(x =>
            x with { SeriesId = (x.AnimeId - 1) / 4 }), Now);
        Assert.False(seasons.Ranking.HasCombinations);
    }

    [Fact]
    public void ImprovingAverageThreeWayErrorCannotExcusePromotingAllTheDislikes()
    {
        // 在这 16 部独立作品上，分组留出后的三态误差从 0.704 降到 0.642。
        // 但仅有的三次稳定正向提升，全落在用户明确不喜欢的作品上。
        int[] opinions = [1, -1, 1, 0, 0, 0, 0, 0, 0, -1, 1, 1, 1, 1, -1, 1];
        var rows = Combinations(4).Select((row, i) => row with
        {
            Preference = new((WorkAttitude)opinions[i]),
        }).ToArray();
        int promoted = 0;
        double baselineLoss = 0, modelLoss = 0;
        for (int fold = 0; fold < 8; fold++)
        {
            var training = new PersonalTasteModel(rows.Where((_, i) => i % 8 != fold), Now);
            foreach (var target in rows.Where((_, i) => i % 8 == fold))
            {
                var q = training.Predict(target.Features);
                var truth = TasteVector.From(target.Preference.Attitude!.Value);
                double Loss(TasteVector estimate) => (truth - estimate).Dot(truth - estimate);
                baselineLoss += Loss(training.Baseline!.Value);
                modelLoss += Loss(q.Estimate!.Value);
                if (q.Direction <= 0) continue;
                promoted++;
                Assert.Equal(WorkAttitude.Dislike, target.Preference.Attitude);
            }
        }
        Assert.Equal(3, promoted);
        Assert.True(modelLoss < baselineLoss);
        Assert.False(new PersonalTasteModel(rows, Now).Ranking.HasCombinations);
    }

    [Fact]
    public void RefusalAndOptOutDoNotContributeRecentInterest()
    {
        TasteObservation[] rows = [
            new(2, SciencePolitics, Status: AnimeTrackingStatus.Blocked),
            new(3, SciencePolitics, Status: AnimeTrackingStatus.NotInterested, LastViewed: Now),
            new(4, SciencePolitics, Rating: 8),
            new(5, SciencePolitics, new(WorkAttitude.Neutral)),
            new(6, SciencePolitics, new(ExcludeFromLearning: true), LastViewed: Now)
        ];
        var m = new PersonalTasteModel(rows, Now);
        Assert.Equal(0, m.Predict(SciencePolitics).Interest);
        Assert.Equal(1, m.UsableLabels);
    }

    [Fact]
    [Trait("Category", "Performance")]
    public void AFixedPoolMatchesIndependentPredictionsRegardlessOfCandidateOrder()
    {
        var rows = Combinations(100);
        var model = new PersonalTasteModel(rows, Now);
        var pool = Enumerable.Range(1, 400).Select(i => Candidate(1000 + i, (i % 5) switch
        {
            0 => Tags("其他"),
            1 => SciencePolitics,
            2 => SchoolLife,
            3 => SchoolPolitics,
            _ => ScienceLife,
        })).ToArray();
        var expected = model.Ranking.PredictPool(pool.Reverse()).Reverse().ToArray();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var start = Stopwatch.GetTimestamp();
        var actual = model.Ranking.PredictPool(pool).ToArray();
        var duration = Stopwatch.GetElapsedTime(start);
        var bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Assert.Equal(pool.Length, actual.Length);
        Assert.Equal(expected, actual);
        foreach (var (candidate, prediction) in actual.DistinctBy(x => x.Candidate.Anime.ID % 5))
            Assert.Equal(model.Predict(candidate.Features), prediction);
        output.WriteLine("400 部历史 × 400 部候选，单轮批量预测 {0:F2} ms，分配 {1:N0} 字节。", duration.TotalMilliseconds, bytes);
    }

    [Fact]
    [Trait("Category", "Performance")]
    public void LargeInterleavedHistoryRefitsGroupsAndRanksARealWindowDeterministically()
    {
        // ID 每四项重复一次。如果每隔固定步长留一部，32 个留出项可能只覆盖一种组合。
        var topics = new[] { SciencePolitics, SchoolLife, ScienceLife, SchoolPolitics };
        var history = Enumerable.Range(0, 1280).Select(i => Work(i + 1,
            i % 4 < 2 ? WorkAttitude.Like : WorkAttitude.Dislike,
            [.. topics[i % 4], .. Tags("背景", $"旁支{i % 7}", $"风格{i % 9}")])).ToArray();
        var pool = Enumerable.Range(0, 30).Select(i => Candidate(2000 + i,
            [.. topics[i % 4], .. Tags("背景", $"旁支{i % 7}", $"风格{i % 9}")])).ToArray();
        var date = new DateOnly(2026, 12, 1);
        int[] Evaluate(IEnumerable<TasteObservation> rows, RecommendationCandidate[] batch)
        {
            var m = new PersonalTasteModel(rows, Now);
            Assert.True(m.Ranking.HasCombinations);
            return RecommendationScorer.Personalized(m.Ranking).TopByScore([], batch, date)
                .Select(x => x.Anime.ID).ToArray();
        }
        var expected = Evaluate(history.Reverse(), pool.Reverse().ToArray());
        var times = new List<double>();
        var bytes = new List<long>();
        for (int i = 0; i < 5; i++)
        {
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            var actual = Evaluate(history, pool);
            times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            bytes.Add(GC.GetAllocatedBytesForCurrentThread() - allocated);
            Assert.Equal(expected, actual);
            Assert.Equal(20, actual.Length);
            Assert.All(actual.Take(16), id => Assert.True(id % 4 < 2));
        }
        output.WriteLine("1280 部历史 × 30 部候选，建模、留组检验和排序中位 {0:F2} ms，分配 {1:N0} 字节。",
            times.Order().ElementAt(2), bytes.Order().ElementAt(2));
    }

    [Fact]
    public void EvenManyUnusualRatingsHaveBoundedInfluenceAndDoNotChangeDisplayedQuality()
    {
        var rows = Enumerable.Range(1, 200).Select(i => i % 2 == 0
            ? Work(i, null, Tags("校园")) with { Rating = 10, PublicScore = 4 }
            : Work(i, null, Tags("科幻")) with { Rating = 2, PublicScore = 9 });
        var model = new PersonalTasteModel(rows, Now);
        var pool = new[] { Candidate(201, Tags("科幻")), Candidate(202, Tags("校园")) };
        var result = RecommendationScorer.Personalized(model.Ranking).TopByScore([], pool, new(2026, 12, 1));
        Assert.Equal([202, 201], result.Select(i => i.Anime.ID));
        Assert.Equal([8.75, 7.25], result.Select(i => i.Score));
        Assert.All(result, item => Assert.Equal(8, item.Anime.Score));
    }

    [Fact]
    public void ProductionRankingBeatsSingleTagAndPublicBaselinesOnTheSamePool()
    {
        var rows = Combinations(2);
        var seeds = rows.Select(r =>
        {
            var signal = WorkPreferenceEvaluator.Evaluate(r.Status, r.Rating, default, r.Preference).Signal!;
            return new RecommendationSeed(r.AnimeId, $"样本{r.AnimeId}", signal.Weight, [signal]);
        }).ToArray();
        var current = RecommendationScorer.BuildProfile(seeds, rows.ToDictionary(r => r.AnimeId, r => r.Features), []);
        var date = new DateOnly(2026, 12, 1);
        RecommendationCandidate[] pool = [Candidate(101, ScienceLife), Candidate(102, SciencePolitics),
            Candidate(103, SchoolPolitics), Candidate(104, SchoolLife)];
        var standard = RecommendationScorer.FeatureBaseline.RankPage(current, pool, date);
        var all = RecommendationScorer.FeatureBaseline.TopByScore(current, pool, date);
        var model = new PersonalTasteModel(rows, Now);
        int[] Rank(RecommendationCandidate[] items, IReadOnlyList<RecommendationFeatureProfile> profile)
            => RecommendationScorer.Personalized(model.Ranking).TopByScore(profile, items, date)
                .Select(x => x.Anime.ID).ToArray();
        var ranked = Rank(pool, current);
        Assert.Empty(standard);
        Assert.Equal([101, 102, 103, 104], all.Select(x => x.Anime.ID));
        Assert.Equal([102, 104, 101, 103], ranked);
        Assert.Equal(ranked, Rank(pool.Reverse().ToArray(), current));
        var filtered = RecommendationScorer.Personalized(model.Ranking).RankPage(current, pool, date);
        Assert.Equal([102, 104], filtered.Select(x => x.Anime.ID));
        output.WriteLine("同池 4 部，单项正匹配返回 {0}；关闭正匹配过滤 {1}；组合模型 {2}。",
            standard.Count, string.Join(",", all.Select(x => x.Anime.ID)), string.Join(",", ranked));
        var reduce = new RecommendationFeaturePreference(RecommendationFeatureKind.Tag, "科幻", "科幻",
            RecommendationAdjustment.Reduce, Now);
        var controlled = RecommendationScorer.BuildProfile(seeds, rows.ToDictionary(r => r.AnimeId, r => r.Features), [reduce]);
        Assert.Equal([104, 103, 102, 101], Rank([.. pool, pool[0]], controlled));
    }
}
