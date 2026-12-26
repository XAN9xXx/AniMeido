namespace AniMeido.Plugin.Base.Views.Controls;

// 侧栏的纸边和番剧库的卡片共用一条可折返的曲线。位置是展开比例，速度按毫秒计。
public readonly record struct PaperTravel
{
    private const double PageSpeed = 1d / 320;
    private const double ExpandSpeed = 1d / 360;
    private const double FoldSpeed = 1d / 295;
    private double Position { get; init; }
    internal double Speed { get; private init; }
    public double Coverage => Position * Position * (3 - 2 * Position);

    public static PaperTravel Start => new() { Speed = PageSpeed };
    public PaperTravel Advance(double elapsedMs, bool opening)
        => Move(elapsedMs, opening ? PageSpeed : -PageSpeed, PageSpeed / 12);

    internal static PaperTravel Card(bool closing)
        => closing ? new() { Position = 1, Speed = -FoldSpeed } : new() { Speed = ExpandSpeed };
    internal PaperTravel AdvanceCard(double elapsedMs, bool closing)
        => Move(elapsedMs, closing ? -FoldSpeed : ExpandSpeed, ExpandSpeed / 12);

    private PaperTravel Move(double elapsedMs, double target, double acceleration)
    {
        // 从展开全速到停稳用 12 ms，最远再走 6 ms。一次回调跨过转向点时也积分剩下的时间。
        var turn = Math.Min(elapsedMs, Math.Abs(target - Speed) / acceleration);
        var speed = Speed + Math.Clamp(target - Speed, -turn * acceleration, turn * acceleration);
        var distance = (Speed + speed) * .5 * turn + target * (elapsedMs - turn);
        return new() { Position = Math.Clamp(Position + distance, 0, 1), Speed = speed };
    }
}
