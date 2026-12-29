namespace AniMeido.Plugin.Base.Models;

internal static class ArchiveScreenshotText
{
    public static string Title(string? animeTitle)
        => string.IsNullOrWhiteSpace(animeTitle) ? "未关联作品" : animeTitle;

    public static string Caption(string contextNote, DateTimeOffset capturedAt)
        => string.IsNullOrWhiteSpace(contextNote) ? capturedAt.ToLocalTime().ToString("yyyy/MM/dd HH:mm") : contextNote;
}
