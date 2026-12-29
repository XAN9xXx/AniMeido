using AniMeido.Plugin.Base.Models;

namespace AniMeido.Plugin.Base.Services;

internal readonly record struct TasteVector(double Like, double Neutral, double Dislike)
{
    private const double PriorPerAttitude = 0.5;
    internal const double PriorMass = 3 * PriorPerAttitude;

    internal double Net => Like - Dislike;

    internal TasteVector? Smoothed(int groups) => groups == 0 ? null :
        (this + new TasteVector(PriorPerAttitude, PriorPerAttitude, PriorPerAttitude)) * (1 / (groups + PriorMass));

    internal static TasteVector From(WorkAttitude attitude) => attitude switch
    {
        WorkAttitude.Like => new(1, 0, 0),
        WorkAttitude.Neutral => new(0, 1, 0),
        WorkAttitude.Dislike => new(0, 0, 1),
        _ => throw new ArgumentOutOfRangeException(nameof(attitude)),
    };

    public static TasteVector operator +(TasteVector a, TasteVector b) =>
        new(a.Like + b.Like, a.Neutral + b.Neutral, a.Dislike + b.Dislike);

    public static TasteVector operator -(TasteVector a, TasteVector b) =>
        new(a.Like - b.Like, a.Neutral - b.Neutral, a.Dislike - b.Dislike);

    public static TasteVector operator *(TasteVector a, double scale) =>
        new(a.Like * scale, a.Neutral * scale, a.Dislike * scale);

    internal double Dot(TasteVector b) => Like * b.Like + Neutral * b.Neutral + Dislike * b.Dislike;
}

internal readonly record struct TastePrediction(
    TasteVector? Raw, TasteVector? Estimate, double Mass, double EffectiveGroups,
    double Delta, int Direction, double Familiarity, double Interest, double RatingLift = 0);
