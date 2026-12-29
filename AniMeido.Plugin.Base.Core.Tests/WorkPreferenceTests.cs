using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;

public sealed class WorkPreferenceTests
{
    [Theory]
    [InlineData(0d, 0.5)]
    [InlineData(7d, 7d)]
    [InlineData(6d, 8d)]
    [InlineData(6.1, null)]
    [InlineData(7.50001, null)]
    [InlineData(null, 10.5)]
    [InlineData(null, double.NaN)]
    [InlineData(double.PositiveInfinity, null)]
    public void InvalidRatingScaleIsRejected(double? like, double? dislike)
    {
        Assert.ThrowsAny<ArgumentException>(() =>
            new PreferenceHabits(LikeFrom: like, DislikeThrough: dislike).Validate());
    }

    [Fact]
    public void EveryHalfPointIncludingBothEndpointsCanBeAThreshold()
    {
        for (var step = 1; step <= 20; step++)
        {
            new PreferenceHabits(LikeFrom: step / 2d).Validate();
            new PreferenceHabits(DislikeThrough: step / 2d).Validate();
        }
    }

    [Fact]
    public void UnsetAttitudeIsDifferentFromNeutral()
    {
        Assert.NotEqual(default(WorkPreference), new WorkPreference(WorkAttitude.Neutral));
        Assert.ThrowsAny<ArgumentException>(() => new WorkPreference((WorkAttitude)3).Validate());
        Assert.ThrowsAny<ArgumentException>(() => new PreferenceHabits((CompletionHabit)4).Validate());
    }

    [Theory]
    [InlineData(CompletionHabit.Reference, null, true)]
    [InlineData(CompletionHabit.UsuallyLike, WorkAttitude.Like, true)]
    [InlineData(CompletionHabit.Ignore, null, false)]
    public void CompletionIsOnlyInterpretedForCompletedWorks(
        CompletionHabit habit, WorkAttitude? expected, bool contributes)
    {
        var habits = new PreferenceHabits(habit);
        var completed = WorkPreferenceEvaluator.Evaluate(AnimeTrackingStatus.Completed, null, habits, default);
        Assert.Equal(expected, completed.Attitude);
        Assert.Equal(contributes, completed.Signal is not null);
        var watching = WorkPreferenceEvaluator.Evaluate(AnimeTrackingStatus.Watching, null, habits, default);
        Assert.Null(watching.Attitude);
        Assert.Equal(RecommendationEvidenceSource.Watching, watching.Signal?.Source);
        var dropped = WorkPreferenceEvaluator.Evaluate(AnimeTrackingStatus.Dropped, null, habits, default);
        Assert.Null(dropped.Attitude);
        Assert.Null(dropped.Signal);
    }

    [Theory]
    [InlineData(8, WorkAttitude.Like)]
    [InlineData(7.5, null)]
    [InlineData(6.5, null)]
    [InlineData(6, WorkAttitude.Dislike)]
    public void PersonalRatingScaleOverridesCompletionWithoutInventingNeutral(double rating, WorkAttitude? expected)
    {
        var result = WorkPreferenceEvaluator.Evaluate(AnimeTrackingStatus.Completed, rating,
            new(CompletionHabit.UsuallyLike, 8, 6), default);
        Assert.Equal(expected, result.Attitude);
        Assert.Equal((int?)expected, result.Signal is null ? null : Math.Sign(result.Signal.Weight));
    }

    [Fact]
    public void UnsetOrOneSidedThresholdDoesNotClassifyTheOtherSide()
    {
        var unratedScale = WorkPreferenceEvaluator.Evaluate(AnimeTrackingStatus.Completed, 5.5, default, default);
        Assert.Null(unratedScale.Attitude);
        Assert.Null(unratedScale.Signal);
        var likeOnly = WorkPreferenceEvaluator.Evaluate(AnimeTrackingStatus.Completed, 5, new(LikeFrom: 8), default);
        Assert.Null(likeOnly.Attitude);
        Assert.Null(likeOnly.Signal);
        var dislikeOnly = WorkPreferenceEvaluator.Evaluate(AnimeTrackingStatus.Completed, 7, new(DislikeThrough: 4), default);
        Assert.Null(dislikeOnly.Attitude);
        Assert.Null(dislikeOnly.Signal);
    }

    [Fact]
    public void ExclusionSuppressesLearningWithoutErasingTheUsersAttitude()
    {
        var habits = new PreferenceHabits(CompletionHabit.UsuallyLike, LikeFrom: 7);
        var opinion = new WorkPreference(WorkAttitude.Dislike, ExcludeFromLearning: true);
        var result = WorkPreferenceEvaluator.Evaluate(AnimeTrackingStatus.Completed, 9, habits, opinion);
        Assert.Equal(WorkAttitude.Dislike, result.Attitude);
        Assert.Null(result.Signal);
        var restored = WorkPreferenceEvaluator.Evaluate(AnimeTrackingStatus.Completed, 9, habits,
            opinion with { ExcludeFromLearning = false });
        Assert.True(restored.Signal?.Weight < 0);
        Assert.Equal(RecommendationEvidenceSource.ExplicitAttitude, restored.Signal?.Source);
    }

    [Theory]
    [InlineData(AnimeTrackingStatus.Blocked, WorkAttitude.Like, false, 0, 0)]
    [InlineData(AnimeTrackingStatus.NotInterested, WorkAttitude.Dislike, false, 0, 0)]
    [InlineData(AnimeTrackingStatus.Completed, WorkAttitude.Like, true, 0, 0)]
    [InlineData(AnimeTrackingStatus.Completed, WorkAttitude.Neutral, false, 1, 0)]
    [InlineData(AnimeTrackingStatus.Dropped, WorkAttitude.Like, false, 1, 3)]
    [InlineData(AnimeTrackingStatus.Watching, WorkAttitude.Dislike, false, 1, -3)]
    public void ExplicitOpinionMayBeRetainedWithoutBecomingASignal(
        AnimeTrackingStatus status, WorkAttitude attitude, bool excluded, int labels, double weight)
    {
        var preference = new WorkPreference(attitude, excluded);
        var interpreted = WorkPreferenceEvaluator.Evaluate(status, 9, default, preference);
        var history = new PersonalTasteModel(
            [new TasteObservation(42, [new(RecommendationFeatureKind.Tag, "SF", "科幻")], preference, status, Rating: 9)],
            DateTimeOffset.UnixEpoch);

        Assert.Equal(attitude, interpreted.Attitude);
        Assert.Equal(labels, history.Labels);
        Assert.Equal(labels, history.UsableLabels);
        if (weight == 0)
            Assert.Null(interpreted.Signal);
        else
        {
            Assert.Equal(RecommendationEvidenceSource.ExplicitAttitude, interpreted.Signal?.Source);
            Assert.Equal(weight, interpreted.Signal?.Weight);
        }
    }

    [Fact]
    public void GenreUsesTheViewersOwnScaleWhenChoosingFromCompletions()
    {
        var context = new TodayThemeContext(new(2026, 12, 20),
            Enumerable.Range(1, 5).ToDictionary(i => i, _ => AnimeTrackingStatus.Completed), null);
        var ratings = new Dictionary<int, double> { [1] = 1, [2] = 2, [3] = 3, [4] = 10, [5] = 9 };
        var choices = new PreferenceSnapshot(default, new Dictionary<int, WorkPreference>
        {
            [4] = new(ExcludeFromLearning: true), [5] = new(ExcludeFromLearning: true),
        });
        var sample = TodayThemeService.SelectGenreSeeds(context, ratings, choices);
        Assert.False(sample.FromHighRatings);
        Assert.Equal(3, Assert.Single(sample.AnimeIds));
        var manual = TodayThemeService.SelectGenreSeeds(context, ratings, choices with { Habits = new(LikeFrom: 4) });
        Assert.Empty(manual.AnimeIds);
    }

    [Fact]
    public void CompletionEvidenceLearnsOnlyFromIndependentUsableOpinions()
    {
        var works = new Dictionary<int, WorkPreference>
        {
            [1] = new(WorkAttitude.Like),
            [2] = new(WorkAttitude.Neutral),
            [3] = new(WorkAttitude.Dislike, true),
            [4] = new(WorkAttitude.Like),
        };
        var baseline = PersonalTasteModel.CompletionWeight([], works);
        Assert.Equal(baseline, PersonalTasteModel.CompletionWeight([3, 5], works));
        var positive = PersonalTasteModel.CompletionWeight([1, 4], works);
        Assert.True(positive > baseline);
        Assert.True(PersonalTasteModel.CompletionWeight([2], works) < baseline);
        Assert.Equal(positive, PersonalTasteModel.CompletionWeight([1, 4, 5], works));
    }

    [Fact]
    public void TodayUsesTheSameEligibilityForPersonalGenreSeeds()
    {
        var context = new TodayThemeContext(new(2026, 12, 20),
            Enumerable.Range(1, 5).ToDictionary(i => i, _ => AnimeTrackingStatus.Completed), null);
        var prefs = new PreferenceSnapshot(new(CompletionHabit.Ignore, 8, 4),
            new Dictionary<int, WorkPreference>
            {
                [1] = new(WorkAttitude.Neutral),
                [2] = new(WorkAttitude.Dislike),
                [3] = new(WorkAttitude.Like, true),
                [4] = new(WorkAttitude.Like),
            });
        var seeds = TodayThemeService.SelectGenreSeeds(context,
            new Dictionary<int, double> { [1] = 10, [2] = 9, [3] = 9, [4] = 2 }, prefs);
        Assert.Equal(4, Assert.Single(seeds.AnimeIds));
    }
}
