using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;

namespace AniMeido.Tests;

public sealed class DragActionDefinitionTests
{
    [Theory]
    [InlineData(DragAction.Watching, AnimeTrackingStatus.Watching, "追番", "已追番")]
    [InlineData(DragAction.PlanToWatch, AnimeTrackingStatus.PlanToWatch, "补番", "已加入补番")]
    [InlineData(DragAction.NotInterested, AnimeTrackingStatus.NotInterested, "不感兴趣", "已设为不感兴趣")]
    [InlineData(DragAction.Following, AnimeTrackingStatus.Following, "关注", "已关注")]
    [InlineData(DragAction.Completed, AnimeTrackingStatus.Completed, "已看完", "已标记看完")]
    [InlineData(DragAction.Dropped, AnimeTrackingStatus.Dropped, "已弃番", "已弃番")]
    [InlineData(DragAction.Blocked, AnimeTrackingStatus.Blocked, "屏蔽", "已屏蔽")]
    public void EachZoneDescribesTheMarkThatWillActuallyBeSaved(
        DragAction action, AnimeTrackingStatus expected, string label, string saved)
    {
        var zone = DragActionDefinition.For(action);

        Assert.Equal(expected, zone.Status);
        Assert.Equal(label, zone.Label);
        Assert.Equal(saved, zone.Confirmation);
        Assert.StartsWith("释放", zone.Hint);
        Assert.StartsWith("松开", zone.Prompt);
        Assert.NotEmpty(zone.Glyph);
    }

    [Theory]
    [InlineData(DragAction.None)]
    [InlineData((DragAction)99)]
    public void DisabledAndUnknownActionsOfferNoMark(DragAction action)
    {
        var zone = DragActionDefinition.For(action);

        Assert.Equal(AnimeTrackingStatus.None, zone.Status);
        Assert.Equal("禁用", zone.Label);
        Assert.Empty(zone.Glyph);
    }
}
