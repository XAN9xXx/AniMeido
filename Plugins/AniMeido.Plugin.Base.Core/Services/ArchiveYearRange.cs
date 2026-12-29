using Microsoft.Data.Sqlite;

namespace AniMeido.Plugin.Base.Services;

// 查询以本地日历年为准。分别取两个年初的时区偏移，按 UTC 的左闭右开区间筛选。
internal readonly struct ArchiveYearRange
{
    private readonly string? _start;
    private readonly string? _end;

    internal ArchiveYearRange(int? year)
    {
        if (year is not { } value) return;
        _start = YearStart(value);
        _end = YearStart(value + 1);
    }

    private static string YearStart(int year)
    {
        var localDate = new DateTime(year, 1, 1);
        return new DateTimeOffset(localDate, TimeZoneInfo.Local.GetUtcOffset(localDate))
            .ToUniversalTime().ToString("O");
    }

    internal void BindTo(SqliteCommand command)
    {
        command.Parameters.AddWithValue("@start", _start is null ? DBNull.Value : _start);
        command.Parameters.AddWithValue("@end", _end is null ? DBNull.Value : _end);
    }
}
