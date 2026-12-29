using System.Globalization;

namespace AniMeido.Plugin.Base.Models;

internal readonly struct ArchiveScreenshotDisplay(AnimeScreenshot item)
{
    internal string EpisodeText => item.EpisodeNumber is { } episode ? $"第 {episode} 集" : "未设置";
    internal string PositionText => Position?.ToString(@"hh\:mm\:ss", CultureInfo.CurrentCulture) ?? "未记录";
    internal string SizeText => $"{item.Width} × {item.Height}";

    internal string NoteText
    {
        get
        {
            var note = EditorNote;
            return string.IsNullOrWhiteSpace(note) ? "尚未添加备注" : note;
        }
    }

    private TimeSpan? Position => item.PlaybackPositionSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : null;

    internal string EditorNote
    {
        get
        {
            if (item.EpisodeNumber is null)
                return item.ContextNote;

            // 早期截图把集数和进度重复写进备注。只有完全吻合时才隐藏，保留用户在后面追加的文字。
            var generated = EpisodeText;
            if (Position is { } position)
            {
                generated += " · " + (position.TotalHours >= 1
                    ? position.ToString(@"h\:mm\:ss")
                    : position.ToString(@"m\:ss"));
            }

            return string.Equals(item.ContextNote, generated, StringComparison.Ordinal)
                ? string.Empty : item.ContextNote;
        }
    }
}
