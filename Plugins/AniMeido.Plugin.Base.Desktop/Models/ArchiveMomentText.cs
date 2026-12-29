namespace AniMeido.Plugin.Base.Models;

internal static class ArchiveMomentText
{
    public static string Date(DateTimeOffset occurredAt) => occurredAt.ToLocalTime().ToString("M月d日");

    public static string Preview(string body) => body.Replace('\r', ' ').Replace('\n', ' ').Trim();
}
