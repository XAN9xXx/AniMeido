using System.Globalization;

namespace AniMeido.Plugin.Base.ViewModels;

/// <summary>海报、紧凑和详细卡片共用的封面比例、评分和日期文字。</summary>
internal static class AnimeCardPresentation
{
    internal static double CoverHeightFor(double width) => Math.Round(width * 3 / 2);

    internal static bool IsHighScore(double score) => score >= 7.5;

    internal static string ScoreForegroundResource(bool highScore)
        => highScore ? "DesktopOnAccentBrush" : "SystemControlForegroundChromeWhiteBrush";

    internal static string FormatScore(double? score) => score is > 0
        ? score.Value.ToString("F1", CultureInfo.InvariantCulture)
        : string.Empty;

    internal static string FormatSeasonDate(DateOnly date)
        => $"{date.Month}月{date.Day}日 · {AnimeListPresentation.GetWeekdayName(date)}";
}
