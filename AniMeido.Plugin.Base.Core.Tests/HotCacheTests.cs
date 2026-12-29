using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;

public sealed class HotCacheTests
{
    private static readonly TimeSpan Retention = TimeSpan.FromDays(30);

    [Fact]
    public void AReadPromotesItsKeyButARejectedExpiredReadDoesNot()
    {
        var hot = new HotCache(Retention);
        var fresh = DateTime.UtcNow.AddHours(1);
        hot.Store("promoted", "first", fresh);
        hot.Store("expired", "offline", DateTime.UtcNow.AddDays(-1));
        for (var i = 0; i < 510; i++) hot.Store($"other-{i}", "value", fresh);

        Assert.Equal("first", hot.Read("promoted", allowExpired: false));
        Assert.Null(hot.Read("expired", allowExpired: false));
        hot.Store("new", "new", fresh);

        Assert.Equal("first", hot.Read("promoted", allowExpired: false));
        Assert.Null(hot.Read("expired", allowExpired: true));
        Assert.Equal("value", hot.Read("other-0", allowExpired: false));
    }

    [Fact]
    public void ExpiryTrimIncludesTheCutoffButPreservesNewerReplacements()
    {
        var hot = new HotCache(Retention);
        var cutoff = DateTime.UtcNow.AddDays(-1);
        hot.Store("at", "old", cutoff);
        hot.Store("after", "retained", cutoff.AddTicks(1));
        hot.Store("updated", "stale", cutoff);
        hot.Store("updated", "replacement", DateTime.UtcNow.AddDays(1));

        hot.Trim(cutoff);

        Assert.Null(hot.Read("at", allowExpired: true));
        Assert.Equal("retained", hot.Read("after", allowExpired: true));
        Assert.Null(hot.Read("after", allowExpired: false));
        Assert.Equal("replacement", hot.Read("updated", allowExpired: false));
    }

    [Fact]
    public void MatchingRemovalChecksBothKeyAndObservedValueOrdinally()
    {
        var hot = new HotCache(Retention);
        var fresh = DateTime.UtcNow.AddDays(1);
        hot.Store("Key", "Value", fresh);
        hot.Store("key", "other", fresh);

        hot.Remove("Key", "value");
        Assert.Equal("Value", hot.Read("Key", allowExpired: false));
        hot.Remove("Key", "Value");
        Assert.Null(hot.Read("Key", allowExpired: false));
        Assert.Equal("other", hot.Read("key", allowExpired: false));
        hot.Clear();
        Assert.Null(hot.Read("key", allowExpired: true));
    }

    [Fact]
    public void ByteBudgetIncludesKeysAndAnOversizedReplacementCannotLeaveStaleData()
    {
        var hot = new HotCache(Retention);
        var fresh = DateTime.UtcNow.AddHours(1);
        var fits = new string('界', 4 * 1024 * 1024 - 1);
        hot.Store("A", fits, fresh);
        Assert.Same(fits, hot.Read("A", allowExpired: false));
        hot.Store("AB", "old", fresh);
        Assert.Null(hot.Read("A", allowExpired: false));

        hot.Store("AB", fits, fresh);
        Assert.Null(hot.Read("AB", allowExpired: false));
        hot.Store("B", fits, fresh);
        hot.Clear();
        hot.Store("C", fits, fresh);
        Assert.Same(fits, hot.Read("C", allowExpired: false));
    }
}
