using AniMeido.Plugin.Base.Models;
using Microsoft.Data.Sqlite;
using System.Globalization;

namespace AniMeido.Plugin.Base.Services;

internal static class ArchiveRows
{
    internal static ArchiveEntry Entry(SqliteDataReader reader) => new(
        reader.GetString(0),
        reader.GetInt32(1),
        Timestamp(reader.GetString(2)),
        reader.IsDBNull(3) ? null : reader.GetInt32(3),
        reader.GetString(4),
        Timestamp(reader.GetString(5)),
        Timestamp(reader.GetString(6)));

    internal static AnimeArchive Archive(SqliteDataReader reader) => new(
        reader.GetInt32(0),
        reader.GetString(1),
        reader.IsDBNull(2) ? null : reader.GetDouble(2),
        reader.GetString(3),
        Timestamp(reader.GetString(4)),
        Timestamp(reader.GetString(5)));

    internal static DateTimeOffset Timestamp(string value)
        => DateTimeOffset.Parse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind);
}
