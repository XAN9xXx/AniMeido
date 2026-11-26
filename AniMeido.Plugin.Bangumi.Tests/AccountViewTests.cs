using Xunit;

namespace AniMeido.Plugin.Bangumi;

public sealed class AccountViewTests
{
    [Fact]
    public void ConnectedShowsIdentityInsteadOfAnotherConnectButton()
    {
        var view = AccountView.For(new Profile("昵称", "123", null), true, false, false, false);
        Assert.Equal("已连接", view.Status);
        Assert.False(view.Connect);
        Assert.False(view.RetryIdentity);
        Assert.True(view.Manage);
        Assert.Equal("昵称", view.Name);
        Assert.Equal("@123", view.Handle);
    }

    [Theory]
    [InlineData(true, false, "已取消连接。")]
    [InlineData(true, true, "已取消读取。")]
    [InlineData(false, true, "读取 Bangumi 账号资料超时，可重试。")]
    [InlineData(false, false, "连接 Bangumi 超时，请重试。")]
    public void CancellationHasAnActionableReason(bool userCancelled,bool readingIdentity,string expected)
        => Assert.Equal(expected,AccountView.Interrupted(userCancelled,readingIdentity));

    [Theory]
    [InlineData(false, false, false, false, "未连接", true, false, false)]
    [InlineData(true, true, false, false, "读取中", false, false, false)]
    [InlineData(false, true, true, false, "等待授权", false, false, true)]
    [InlineData(true, false, false, true, "需要重新连接", true, true, false)]
    [InlineData(true, false, false, false, "身份待确认", false, true, false)]
    public void ActionsReflectTheCurrentOperation(bool credentials, bool busy, bool login, bool rejected,
        string status, bool connect, bool manage, bool cancel)
    {
        var view = AccountView.For(null, credentials, busy, login, rejected);
        Assert.Equal(status=="身份待确认",view.RetryIdentity);
        Assert.Equal((status,connect,manage,cancel), (view.Status,view.Connect,view.Manage,view.Cancel));
    }
}
