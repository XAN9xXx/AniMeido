using Android.Animation;

namespace AniMeido.Mobile;

public sealed partial class MobileShell
{
    private int _tabVersion;
    private bool _tabExiting;
    private ValueAnimator? _pageMotion;
    private float _contentAlpha = 1;
    internal static bool MotionEnabled => OperatingSystem.IsAndroidVersionAtLeast(26)
        ? ValueAnimator.AreAnimatorsEnabled()
        : Android.Provider.Settings.Global.GetFloat(Activity.ContentResolver, "animator_duration_scale", 1f) > 0;

    // 不移动文字的基线。新旧内容分两段在原位交接，底部导航不参与淡出。
    private void SetContentAlpha(float alpha)
    {
        _contentAlpha = alpha;
        ListScroll.Opacity = PageTopBar.Opacity = CalendarTools.Opacity = ShelfFilters.Opacity = EmptySearch.Opacity = alpha;
        _posterView.Alpha = alpha;
    }

    private void EnterBody()
    {
        if (!_tabExiting) _ = FadeContentAsync(_contentAlpha < 1 ? _contentAlpha : .55f, 1, 245);
    }

    private async Task FadeContentAsync(float from, float to, int milliseconds)
    {
        var previous = _pageMotion;
        _pageMotion = null;
        previous?.Cancel();
        if (!MotionEnabled || Math.Abs(from - to) < .001f) { SetContentAlpha(to); return; }
        using var animator = ValueAnimator.OfFloat(from, to)!;
        _pageMotion = animator;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        animator.Update += (_, _) =>
        {
            if (_pageMotion == animator) SetContentAlpha(from + (to - from) * animator.AnimatedFraction);
        };
        animator.AnimationEnd += (_, _) => done.TrySetResult();
        animator.SetDuration(milliseconds);
        SetContentAlpha(from);
        animator.Start();
        await done.Task;
        if (_pageMotion == animator) { _pageMotion = null; SetContentAlpha(to); }
    }
}
