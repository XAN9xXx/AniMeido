namespace AniMeido.Plugin.Bangumi;

internal sealed record AccountView(string Status, bool Connect, bool Manage, bool Cancel, bool RetryIdentity, string Name, string Handle)
{
    internal static string Interrupted(bool userCancelled,bool readingIdentity) => userCancelled ? (readingIdentity?"已取消读取。":"已取消连接。") :
        readingIdentity ? "读取 Bangumi 账号资料超时，可重试。" : "连接 Bangumi 超时，请重试。";

    public static AccountView For(Profile? profile, bool credentials, bool busy, bool login, bool rejected)
    {
        var status = busy ? (login ? "等待授权" : "读取中")
            : rejected ? "需要重新连接" : profile is not null ? "已连接" : credentials ? "身份待确认" : "未连接";
        return new(status, !busy && (!credentials || rejected), !busy && credentials, busy && login,
            !busy && !rejected && credentials && profile is null, profile?.Name ?? "", profile is null ? "" : "@" + profile.Username);
    }
}
