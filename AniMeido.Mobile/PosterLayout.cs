namespace AniMeido.Mobile;

internal static class PosterLayout
{
    // 卡片两侧各留 6 dp，列表两侧再各留 10 dp。
    internal const int ListInset = 10, CardInset = 6;
    internal static int Columns(double listWidth, double fontScale)
    {
        double room = Math.Max(0, listWidth - ListInset * 2);
        double scale = Math.Max(1, fontScale);
        int roomy = (int)(room / (156 * scale + CardInset * 2));
        if (roomy < 2 && room >= 2 * (132 * scale + CardInset * 2)) return 2;
        return Math.Max(1, roomy);
    }

    internal static (double Scale, double X, double Y) FitDetail(double width, double height, double targetWidth, double targetHeight)
    {
        double scale = Math.Min(targetWidth / width, targetHeight / height);
        return (scale, (targetWidth - width * scale) / 2, (targetHeight - height * scale) / 2);
    }

    internal static int HeightForWidth(int width) => (width * 3 + 1) / 2;
}

internal readonly record struct PosterCard(double X, double Y, double Width, double Height)
{
    private bool HasArea => Width > 0 && Height > 0;

    internal static PosterCard Open(PosterCard? origin, double width, double height)
        => origin is { HasArea: true } card
            ? card
            : new(width * .3, height * .3, Math.Max(1, width * .4), Math.Max(1, height * .4));

    // 列表可能已重排或回收。按当前卡片宽度等比缩放，找不到时回到打开位置。
    internal (double Scale, double X, double Y) ReturnTarget(PosterCard? live, double frameWidth)
    {
        var target = live is { HasArea: true } card ? card : this;
        return (target.Width / frameWidth, target.X, target.Y);
    }
}
