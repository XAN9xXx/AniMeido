using AniMeido.App.Controls;
using AniMeido.App.Services;
using AniMeido.Plugin.Base.Views.Controls;
using AniMeido.Plugin.Base.Views;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;
using System.Diagnostics;

namespace AniMeido.App;

// 临界阻尼的解析解：中途改目标也沿用当前速度，不按帧数递推。
internal readonly record struct DampedAxis(double Value, double Velocity)
{
    public DampedAxis Advance(double ms, double target, double rate)
    {
        var offset = Value - target;
        var slope = Velocity + rate * offset;
        var decay = Math.Exp(-rate * ms);
        return new(target + (offset + slope * ms) * decay, (Velocity - rate * slope * ms) * decay);
    }
}

// Fluent 的位移（或缩放）与混合分别收敛。先让旧文字退干净，再让新内容减速到位。
internal readonly record struct FluentTravel
{
    private DampedAxis Move { get; init; }
    private DampedAxis Fade { get; init; }
    public double Movement => Move.Value;
    // 海报比正文多走几百像素，把平方曲线中段的一部分路程摊给后半程，折返仍沿用同一条曲线。
    public double PosterProgress => Movement * Movement * (1 - Movement * (1 - Movement));
    public double Opacity => Fade.Value;
    public (double Foreground, double Veil) Blend
    {
        get
        {
            // 两层同时改变透明度，直接用快轴会在第一帧抹去约七成旧图。随位移起步，再让两层交接。
            var incoming = Movement >= .998 ? 1 : Movement * Opacity;
            return Mix(incoming);
        }
    }

    internal static (double Foreground, double Veil) Mix(double incoming)
    {
        var old = 1 - incoming;
        return (incoming, 1 - old * old * old);
    }

    public FluentTravel Advance(double ms, bool opening)
    {
        var target = opening ? 1 : 0;
        return new() { Move = Move.Advance(ms, target, .030), Fade = Fade.Advance(ms, target, .050) };
    }
}

public sealed partial class MainWindow
{
    private Storyboard? _pageMotion;
    private DesktopPageLoadSurface? _waitingSurface;
    private FrameworkElement? _movingContent;
    private Frame CurrentFrame => _navigation.ActiveFrame ?? ContentFrame;
    private Frame? _outgoing;
    private Page? _arranging;
    private DispatcherQueueTimer? _deadline;
    private AnimeDetailPage? _expanding;
    private (FrameworkElement Source, Point Point)? _posterContact;
    private DesktopPosterTravel? _poster;
    private bool _alreadyVisible;
    private Frame? _sidebarLayer;
    private long _sidebarStart;
    private long _sidebarSample;
    private PaperTravel _paperTravel;
    private FluentTravel _fluentTravel;
    private CompositeTransform? _fluentTransform;
    private DesktopNavigationKind _layerKind;
    private bool _opacityOnly;
    private readonly WeakReference<Page?> _lastTopLevel = new(null);
    private bool _sidebarFromTopLevel;

    // 只在这些内置业务页之间延后卸载，不改变设置页和外部插件的生命周期。
    private static bool IsBusinessPage(object? page) => page is TodayPage or CurrentSeasonPage or PastSeasonPage
        or SeasonGuidePage or GlobalSearchPage or TagSearchResultPage or PersonSearchResultPage
        or ManagementPage or RecommendationPage or AnimeDetailPage or ArchivePage;

    private Page? RetainedTopLevel()
        => _sidebarFromTopLevel && (_arranging != null || _sidebarLayer != null)
            && _outgoing is { IsLoaded: true, Content: Page { IsLoaded: true } page } ? page : null;

    // Fluent 的卡片在完全透明时已经能命中。按画面实际占比交还输入，不能让看不见的卡片先接住按下。
    private bool CanHitForeground(Frame frame)
        => _theme.CurrentAppearance.VisualStyle == DesktopVisualStyle.Paper || frame.Opacity >= .5;

    private void OnFrameGettingFocus(UIElement sender, GettingFocusEventArgs args)
    {
        if (_outgoing != null && !sender.IsHitTestVisible) args.TryCancel();
    }

    private void MoveFocusOffOutgoingPage()
    {
        if (_outgoing == null || RootGrid.XamlRoot is not { } root) return;
        for (var p = FocusManager.GetFocusedElement(root) as DependencyObject; p != null; p = VisualTreeHelper.GetParent(p))
        {
            if (p != _outgoing) continue;
            _markedItem?.Focus(FocusState.Programmatic);
            return;
        }
    }

    private Frame MountPage(Frame active, Page page, DesktopNavigationKind kind)
    {
        var other = ReferenceEquals(active, ContentFrame) ? AlternateFrame : ContentFrame;
        if (kind == DesktopNavigationKind.Back && page is PastSeasonPage && ReferenceEquals(other.Content, page)
            && _expanding is { } detail && ReferenceEquals(active.Content, detail) && detail.TryFoldOpeningCard())
        {
            // 返回栈已经选中原列表。只让正在展开的纸面原路折回，不重挂列表或重建整张详情。
            _alreadyVisible = true;
            _outgoing = active;
            active.IsHitTestVisible = other.IsHitTestVisible = false;
            SetDeadline(650, FinishRetainedPage);
            return other;
        }
        var businessPair = IsBusinessPage(active.Content) && IsBusinessPage(page);
        var foldPage = kind == DesktopNavigationKind.Back && _fluentTransform != null
            && businessPair && ReferenceEquals(other.Content, page);
        if (_sidebarLayer is { } layer && (foldPage ||
            kind == DesktopNavigationKind.TopLevel && ReferenceEquals(RetainedTopLevel(), page)))
        {
            // 逻辑目标立即切换，实际上下层不交换。收回期间不能点穿尚未移开的上层。
            CancelSignals();
            _outgoing = active;
            active.IsHitTestVisible = false;
            other.IsHitTestVisible = other == layer && CanHitForeground(layer);
            _sidebarSample = Stopwatch.GetTimestamp();
            SetDeadline(400, FinishSidebar);
            return other;
        }
        var stillCovered = _outgoing is not null && (active.Opacity < .5 || _expanding != null && ReferenceEquals(active.Content, _expanding));
        if (_sidebarLayer is { } sheet)
        {
            // 改去第三页时保留占画面较多的那层；收回途中活动页在下层。
            var coversMost = _fluentTransform != null ? sheet.Opacity >= .5 : sheet.Clip.Rect.Width >= sheet.ActualWidth / 2;
            stillCovered = sheet == active ? !coversMost : coversMost;
        }
        CancelSignals();
        StopAnimation();
        _outgoing = null;
        // 快速连跳时，仍占据画面的可能是两跳前的页面；它也要在业务页范围内。
        var source = stillCovered && !ReferenceEquals(other.Content, page) ? other : active;
        bool retain = active.Content is Page && active.IsLoaded
            && (_theme.CurrentAppearance.VisualStyle == DesktopVisualStyle.Paper
                || kind == DesktopNavigationKind.TopLevel
                || businessPair && (source == active || IsBusinessPage(source.Content)))
            && Application.Current.Resources.TryGetValue("DesktopMotionEnabled", out var enabled) && enabled is true;
        // 快速返回尚在下层的实例时，直接恢复它，不卸载、重挂。
        _alreadyVisible = ReferenceEquals(other.Content, page) && stillCovered;
        if (_alreadyVisible) retain = false;
        var sourceIsTopLevel = source == active
            ? _lastTopLevel.TryGetTarget(out var top) && ReferenceEquals(source.Content, top)
            : _sidebarFromTopLevel;
        _sidebarFromTopLevel = retain && sourceIsTopLevel && kind == DesktopNavigationKind.TopLevel;
        var next = retain ? (ReferenceEquals(source, active) ? other : active)
            : ReferenceEquals(other.Content, page) ? other : active;
        var lower = ReferenceEquals(next, active) ? other : active;
        if (retain && kind == DesktopNavigationKind.Back && page is PastSeasonPage catalog && lower.Content is AnimeDetailPage)
            catalog.DeferPaperReturn(true);
        if (!ReferenceEquals(next.Content, page)) next.Content = page;
        next.Visibility = Visibility.Visible;
        next.IsEnabled = true;
        next.IsHitTestVisible = !retain;
        next.Opacity = retain ? 0 : 1;
        Canvas.SetZIndex(next, 2);
        Canvas.SetZIndex(lower, 0);
        if (retain)
        {
            lower.Opacity = 1;
            // 禁用整个 Frame 会让仍然可见的按钮和卡片在点击瞬间变灰。
            lower.IsHitTestVisible = false;
            lower.IsEnabled = true;
            _outgoing = lower;
        }
        else Empty(lower);
        return next;
    }

    private static void Empty(Frame frame)
    {
        frame.Visibility = Visibility.Collapsed;
        frame.Content = null;
        frame.Opacity = 1;
        frame.IsHitTestVisible = frame.IsEnabled = true;
    }

    private void OnWorkspaceSizeChanged(object sender, SizeChangedEventArgs args)
        => WorkspaceClip.Rect = new Rect(0, 0, args.NewSize.Width, args.NewSize.Height);

    private void StartPageMotion()
    {
        // 从详情返回后导航方向是 Back，仍以原顶层实例为准。弱引用不延长页面寿命。
        if (_navigation.LastNavigationKind == DesktopNavigationKind.TopLevel && CurrentFrame.Content is Page top)
            _lastTopLevel.SetTarget(top);
        if (_alreadyVisible || _sidebarLayer != null) return;
        if (_outgoing is not null && CurrentFrame.Content is Page incoming)
        {
            if (incoming is AnimeDetailPage && _navigation.LastNavigationKind == DesktopNavigationKind.Forward)
                _posterContact = DesktopInvocation.TakeContact(PageHost);
            _arranging = incoming;
            incoming.LayoutUpdated += OnIncomingLayout;
            if (incoming is IDesktopLoadingPage loading)
            {
                _waitingSurface = loading.LoadSurface;
                _waitingSurface.Ready += OnPageContentReady;
            }
            // 冷启动首轮模板可能比网络请求还慢。先给布局兜底，排过版后再计正文等待时间。
            SetDeadline(_waitingSurface != null ? 550 : 180, () => EnterRetainedPage(timedOut: true));
            return;
        }
        if (!_navigation.IsFirstNavigationCompleted || !CurrentFrame.IsLoaded
            || !Application.Current.Resources.TryGetValue("DesktopFluentPageMotionEnabled", out var enabled) || enabled is not true)
            return;

        // 加载页先显示自己的提示。只在本次导航等待正文，页内刷新不会重播入场。
        if (CurrentFrame.Content is IDesktopLoadingPage page)
        {
            _waitingSurface = page.LoadSurface;
            _waitingSurface.Ready += OnPageContentReady;
            OnPageContentReady(_waitingSurface, EventArgs.Empty);
        }
        else PlayPageMotion(CurrentFrame);
    }

    private void OnIncomingLayout(object? sender, object args) => EnterRetainedPage(timedOut: false);

    private void EnterRetainedPage(bool timedOut)
    {
        if (_arranging is not { } page || !ReferenceEquals(page, CurrentFrame.Content)) return;
        if (!timedOut && (!page.IsLoaded || page.ActualWidth <= 0 || page.ActualHeight <= 0)) return;
        var paper = _theme.CurrentAppearance.VisualStyle == DesktopVisualStyle.Paper;
        var card = page as AnimeDetailPage;
        var expanding = paper && card?.IsPaperCardOpening == true && _outgoing?.Content is PastSeasonPage;
        var shrinking = paper && page is PastSeasonPage { IsPaperCardReturning: true }
            && _navigation.LastNavigationKind == DesktopNavigationKind.Back && _outgoing?.Content is AnimeDetailPage;
        if (!timedOut && !expanding && !shrinking && _waitingSurface is { ReadyTarget: null })
        {
            // 只等一次，后续布局不延长等待；慢请求仍会正常显示占位。
            page.LayoutUpdated -= OnIncomingLayout;
            SetDeadline(180, () => EnterRetainedPage(timedOut: true));
            return;
        }
        StopDeadline();
        page.LayoutUpdated -= OnIncomingLayout;
        _arranging = null;
        if (expanding || shrinking || _waitingSurface?.ReadyTarget is not null) StopWaiting();
        if (!timedOut && !expanding && card != null && _outgoing?.Content is Page from && _posterContact is { } contact)
            _poster = DesktopPosterTravel.TryStart(PosterTravelLayer, from, contact.Source, contact.Point, card);
        _posterContact = null;
        CurrentFrame.IsHitTestVisible = paper && !shrinking;
        if (expanding)
        {
            // 详情自己的纸面从原卡铺开，不叠加第二次入场。
            _expanding = card;
            card!.PaperCardExpanded += OnCardExpanded;
            CurrentFrame.Opacity = 1;
            SetDeadline(850, FinishRetainedPage);
        }
        else if (shrinking)
        {
            // 此刻列表仍被等大的纸面遮住，两张封面和标题重合。只退去详情的其余正文。
            PlayPageMotion(CurrentFrame, paperHandoff: true);
        }
        else RevealRetainedPage(CurrentFrame, paper, timedOut && _waitingSurface != null);
    }

    private void RevealRetainedPage(Frame frame, bool paper, bool timedOut)
    {
        _sidebarLayer = frame;
        _layerKind = _navigation.LastNavigationKind;
        _opacityOnly = !paper && timedOut && _layerKind != DesktopNavigationKind.TopLevel;
        if (paper) _paperTravel = PaperTravel.Start;
        if (paper && _layerKind == DesktopNavigationKind.TopLevel)
        {
            // 纸面后的正文已经排好，只移动可见边界；两页不做半透明混合。
            frame.Clip = new RectangleGeometry { Rect = new Rect(0, 0, 0, frame.ActualHeight) };
            frame.Background = (Brush)Application.Current.Resources["DesktopPageBrush"];
            frame.Opacity = 1;
            PaperEdge.Opacity = 0;
            PaperEdge.Visibility = Visibility.Visible;
        }
        else
        {
            _fluentTravel = default;
            PageVeil.Visibility = Visibility.Visible;
            frame.RenderTransformOrigin = _poster?.Pivot ?? new Point(.5, .5);
            frame.RenderTransform = _fluentTransform = new CompositeTransform();
            ApplyRetainedFrame(frame, _fluentTransform);
        }
        _sidebarSample = _sidebarStart = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnSidebarRendering;
        // 窗口最小化时帧回调可能暂停，旧页仍要按时释放。
        SetDeadline(400, FinishSidebar);
    }

    private void ApplyRetainedFrame(Frame frame, CompositeTransform transform)
    {
        bool paper = _theme.CurrentAppearance.VisualStyle == DesktopVisualStyle.Paper;
        var progress = paper ? _paperTravel.Coverage : _fluentTravel.Movement;
        if (_poster != null)
        {
            var style = _theme.CurrentAppearance.VisualStyle;
            var (depth, lift) = style switch
            {
                DesktopVisualStyle.Fluent10 => (.06, 0),
                DesktopVisualStyle.Fluent11 => (.045, 14),
                _ => (.08, 8),
            };
            transform.ScaleX = transform.ScaleY = 1 - depth * (1 - progress);
            _poster.Draw(paper ? progress : _fluentTravel.PosterProgress, lift);
        }
        else if (!_opacityOnly) PositionPage(transform, _layerKind, 1 - progress);
        // 先用同色底纸收淡旧文字，再让新一页接手。保留下层的真实背景、透明度及控件状态。
        (frame.Opacity, PageVeil.Opacity) = paper ? FluentTravel.Mix(progress) : _fluentTravel.Blend;
        if (!paper && frame == CurrentFrame) frame.IsHitTestVisible = CanHitForeground(frame);
    }

    private void PositionPage(CompositeTransform transform, DesktopNavigationKind kind, double remaining)
    {
        var style = _theme.CurrentAppearance.VisualStyle;
        var back = kind == DesktopNavigationKind.Back;
        if (style == DesktopVisualStyle.Paper)
            transform.TranslateX = (back ? -32 : 32) * remaining;
        else if (style == DesktopVisualStyle.Fluent10)
            transform.ScaleX = transform.ScaleY = 1 + (back ? .06 : -.06) * remaining;
        else if (kind == DesktopNavigationKind.TopLevel) transform.TranslateY = 38 * remaining;
        else transform.TranslateX = (back ? -58 : 58) * remaining;
    }

    private void OnSidebarRendering(object? sender, object args)
    {
        if (_sidebarLayer is not { } frame) return;
        var now = Stopwatch.GetTimestamp();
        bool opening = frame == CurrentFrame;
        var elapsed = Stopwatch.GetElapsedTime(_sidebarSample, now).TotalMilliseconds;
        _sidebarSample = now;
        // 模板或首批封面占住 UI 线程时，不把几帧的路程一次性补完。
        // 只在被限步时延后兜底；没有帧回调的最小化窗口仍能按时释放旧页。
        var maxStep = _fluentTransform == null ? 32 : 20;
        if (elapsed > maxStep)
        {
            elapsed = maxStep;
            _deadline?.Stop();
            _deadline?.Start();
        }
        if (_theme.CurrentAppearance.VisualStyle != DesktopVisualStyle.Paper)
        {
            _fluentTravel = _fluentTravel.Advance(elapsed, opening);
            // 收回到不足半个透明度色阶就可以交还操作，不必等看不见的位移走完。
            if (opening ? _fluentTravel.Movement >= .998 : _fluentTravel.Opacity <= .0019)
                FinishSidebar();
            else ApplyRetainedFrame(frame, _fluentTransform!);
            return;
        }
        _paperTravel = _paperTravel.Advance(elapsed, opening);
        var width = _paperTravel.Coverage;
        if (opening ? width >= 1 : width <= 0) { FinishSidebar(); return; }
        if (_fluentTransform is { } slide)
        {
            ApplyRetainedFrame(frame, slide);
            return;
        }
        var edge = frame.ActualWidth * width;
        frame.Clip.Rect = new Rect(0, 0, edge, frame.ActualHeight);
        PaperEdgeOffset.X = edge;
        var fade = Math.Min(1, Math.Min(edge, frame.ActualWidth - edge) / PaperEdge.Width);
        PaperEdge.Opacity = (RootGrid.ActualTheme == ElementTheme.Dark ? .50 : .15) * fade;
    }

    private void FinishSidebar()
    {
        StopAnimation();
        FinishRetainedPage();
    }

    private void OnCardExpanded(object? sender, EventArgs args) => FinishRetainedPage();

    private void SetDeadline(int milliseconds, Action elapsed)
    {
        StopDeadline();
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(milliseconds);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => { if (ReferenceEquals(_deadline, timer)) elapsed(); };
        _deadline = timer;
        timer.Start();
    }

    private void StopDeadline() { _deadline?.Stop(); _deadline = null; }

    private void FinishRetainedPage()
    {
        StopDeadline();
        CurrentFrame.IsHitTestVisible = true;
        if (_expanding is { } card) card.PaperCardExpanded -= OnCardExpanded;
        _expanding = null;
        if (_outgoing is { } frame) Empty(frame);
        _outgoing = null;
        _sidebarFromTopLevel = false;
        if (CurrentFrame.Content is PastSeasonPage list) list.DeferPaperReturn(false);
    }

    private void OnPageContentReady(object? sender, EventArgs args)
    {
        if (_waitingSurface is not { ReadyTarget: { } target } surface || !ReferenceEquals(surface, sender)
            || CurrentFrame.Content is not IDesktopLoadingPage page || !ReferenceEquals(surface, page.LoadSurface)) return;
        if (_arranging is not null) { EnterRetainedPage(timedOut: false); return; }
        StopWaiting();
        if (_outgoing is not null) return; // 新正文已包含在加载页的淡入中。
        PlayPageMotion(target);
    }

    private void PlayPageMotion(FrameworkElement target, bool paperHandoff = false)
    {
        var style = _theme.CurrentAppearance.VisualStyle;
        var kind = _navigation.LastNavigationKind;
        var transform = new CompositeTransform();
        var paper = style == DesktopVisualStyle.Paper;
        if (!paperHandoff && (!paper || kind != DesktopNavigationKind.TopLevel)) PositionPage(transform, kind, 1);

        // Uno 在下一个时钟周期才应用第一个关键帧，先设好起点以免新页先闪现在终点。
        _movingContent = target;
        target.RenderTransformOrigin = new Point(.5, .5);
        target.RenderTransform = transform;
        target.Opacity = 0;
        var slide = new Storyboard();
        var duration = paperHandoff ? 90 : paper ? 320 : kind == DesktopNavigationKind.TopLevel ? 280 : 260;
        var end = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(duration));
        Track(transform, nameof(CompositeTransform.TranslateX), transform.TranslateX, 0);
        Track(transform, nameof(CompositeTransform.TranslateY), transform.TranslateY, 0);
        Track(transform, nameof(CompositeTransform.ScaleX), transform.ScaleX, 1);
        Track(transform, nameof(CompositeTransform.ScaleY), transform.ScaleY, 1);
        if (paperHandoff && _outgoing?.Content is AnimeDetailPage detail)
        {
            // 两张重合的封面之间不能淡入底纸。只收走详情正文，结束时再一次交给纸卡。
            foreach (var element in detail.PaperBody)
                Track(element, nameof(UIElement.Opacity), element.Opacity, 0);
        }
        else Track(target, nameof(UIElement.Opacity), 0, 1);
        _pageMotion = slide;
        slide.Completed += (_, _) =>
        {
            if (!ReferenceEquals(_pageMotion, slide)) return;
            StopAnimation();
            FinishRetainedPage();
        };
        slide.Begin();

        void Track(DependencyObject target, string property, double from, double to)
        {
            if (from == to) return;
            var track = new DoubleAnimationUsingKeyFrames();
            track.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.Zero), Value = from });
            track.KeyFrames.Add(new SplineDoubleKeyFrame
            {
                KeyTime = end, Value = to,
                KeySpline = new KeySpline { ControlPoint1 = paper ? new Point(.25, .06) : new Point(.12, .68),
                    ControlPoint2 = paper ? new Point(.15, 1) : new Point(.18, 1) },
            });
            Storyboard.SetTarget(track, target);
            Storyboard.SetTargetProperty(track, property);
            slide.Children.Add(track);
        }
    }

    private void StopWaiting()
    {
        if (_waitingSurface is { } surface) surface.Ready -= OnPageContentReady;
        _waitingSurface = null;
    }

    private void CancelSignals()
    {
        _posterContact = null;
        StopWaiting();
        StopDeadline();
        if (_arranging is { } page) page.LayoutUpdated -= OnIncomingLayout;
        _arranging = null;
        if (_expanding is { } card) card.PaperCardExpanded -= OnCardExpanded;
        _expanding = null;
    }

    private void StopPageMotion()
    {
        StopSelectionMarker();
        CancelSignals();
        StopAnimation();
        CurrentFrame.Opacity = 1;
        FinishRetainedPage();
    }

    private void StopAnimation()
    {
        if (_sidebarLayer is { } frame)
        {
            CompositionTarget.Rendering -= OnSidebarRendering;
            _sidebarLayer = null;
            if (_fluentTransform != null)
            {
                if (_poster != null)
                {
                    _poster.Stop();
                    _poster = null;
                    frame.RenderTransformOrigin = new Point(.5, .5);
                }
                _fluentTransform = null;
                PageVeil.Visibility = Visibility.Collapsed;
                frame.ClearValue(UIElement.RenderTransformProperty);
                frame.Opacity = 1;
            }
            else
            {
                PaperEdge.Visibility = Visibility.Collapsed;
                frame.ClearValue(UIElement.ClipProperty);
                frame.ClearValue(Control.BackgroundProperty);
            }
        }
        if (_pageMotion is not { } slide || _movingContent is not { } target) return;
        _pageMotion = null;
        _movingContent = null;
        slide.Stop();
        target.ClearValue(UIElement.RenderTransformProperty);
        target.ClearValue(UIElement.OpacityProperty);
    }
}
