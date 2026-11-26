namespace AniMeido.Plugin.Bangumi;

internal sealed record AccountView(string Status, bool Connect, bool Manage, bool Cancel, string Name, string Handle)
{
    public static AccountView For(Profile? profile, bool credentials, bool busy, bool login, bool rejected)
    {
        var status = busy ? (login ? "等待授权" : "读取中")
            : rejected ? "需要重新连接" : profile is not null ? "已连接" : credentials ? "身份待确认" : "未连接";
        return new(status, !busy && (!credentials || rejected), !busy && credentials, busy && login,
            profile?.Name ?? "", profile is null ? "" : "@" + profile.Username);
    }
}
