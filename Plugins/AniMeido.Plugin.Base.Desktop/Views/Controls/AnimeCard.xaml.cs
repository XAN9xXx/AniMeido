using AniMeido.Contracts.DragDrop;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.ViewModels;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System.Diagnostics;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;

namespace AniMeido.Plugin.Base.Views.Controls;

public enum AnimeCardDisplayMode { Poster, Compact, Detailed }

public sealed class AnimeCardClickedEventArgs(Anime anime) : EventArgs
{
    public Anime Anime { get; } = anime;
}

public sealed class AnimeCardTrackingActionEventArgs(Anime anime, AnimeTrackingStatus status) : EventArgs
{
    public Anime Anime { get; } = anime;
    public AnimeTrackingStatus Status { get; } = status;
}

public sealed partial class AnimeCard : UserControl
{
    internal const double PosterWidth = 172;
    internal const double RecommendationCoverWidth = 124;
    private const double DetailedCoverWidth = 130;
    private static readonly IReadOnlyDictionary<AnimeTrackingStatus, string> StatusLabels =
        TrackingActionDescriptor.CreateDefaults().ToDictionary(action => action.Status, action => action.ActiveLabel);
    private bool _pointerOver;
    private bool _keyboardFocus;
    private bool _pressed;
    private bool _clickCandidate;
    private bool _dragging;
    private Point _pressPoint;
    private Anime? _pressedAnime;
    private string? _motionStyle;
    private Point _pressOrigin;
    private double _retargetMs;
    private double _pressProgress;
    private long _pressSample;

    public event EventHandler<AnimeCardClickedEventArgs>? CardClicked;
    public event EventHandler<AnimeCardTrackingActionEventArgs>? TrackingActionRequested;

    internal ImageSource? DisplayedCover => CoverImage.Source;

    internal IEnumerable<FrameworkElement> CoverBadges()
    {
        yield return StatusBadge;
        yield return WeekdayBadge;
        yield return MediaFormatBadge;
        yield return ScoreBadge;
        yield return NotYetAiredBadge;
    }

    internal (Rect Cover, Point Grip, double Scale) DragOrigin(UIElement layer)
    {
        var grip = TransformToVisual(layer).TransformPoint(_pressPoint);
        var cover = PaperCardPose.Bounds(CoverHost, layer);
        // 浮起时继承按压尺寸，Esc 时回到已经回弹的原图。
        var scale = (CardSurface.RenderTransform as ScaleTransform)?.ScaleX ?? 1;
        if (scale < 1)
            cover = PaperCardPose.ScaleFrom(cover, PaperCardPose.Bounds(CardSurface, layer), CardSurface.RenderTransformOrigin, 1 / scale);
        return (cover, grip, scale);
    }

    internal const double ReleaseMilliseconds = 110;

    internal PaperCardPose? MeasurePaperCard(UIElement relativeTo)
    {
        var title = DisplayMode == AnimeCardDisplayMode.Detailed ? DetailedTitle : TitleText;
        if (!IsLoaded || CardSurface.ActualWidth <= 0 || CardSurface.ActualHeight <= 0
            || CoverHost.ActualWidth <= 0 || CoverHost.ActualHeight <= 0 || title.ActualWidth <= 0 || title.ActualHeight <= 0)
            return null;
        return new(PaperCardPose.Bounds(CardSurface, relativeTo), PaperCardPose.Bounds(CoverHost, relativeTo),
            PaperCardPose.Bounds(title, relativeTo), title.FontSize)
        {
            PressScale = (CardSurface.RenderTransform as ScaleTransform)?.ScaleX ?? 1,
            PressOrigin = CardSurface.RenderTransformOrigin,
        };
    }

    public static readonly DependencyProperty AnimeProperty = DependencyProperty.Register(
        nameof(Anime), typeof(Anime), typeof(AnimeCard), new PropertyMetadata(null, OnAnimeChanged));
    public Anime? Anime { get => (Anime?)GetValue(AnimeProperty); set => SetValue(AnimeProperty, value); }

    public static readonly DependencyProperty DisplayModeProperty = DependencyProperty.Register(
        nameof(DisplayMode), typeof(AnimeCardDisplayMode), typeof(AnimeCard),
        new PropertyMetadata(AnimeCardDisplayMode.Poster, OnAppearanceChanged));
    public AnimeCardDisplayMode DisplayMode { get => (AnimeCardDisplayMode)GetValue(DisplayModeProperty); set => SetValue(DisplayModeProperty, value); }

    public static readonly DependencyProperty CardWidthProperty = DependencyProperty.Register(
        nameof(CardWidth), typeof(double), typeof(AnimeCard), new PropertyMetadata(PosterWidth, OnCardWidthChanged));
    public double CardWidth { get => (double)GetValue(CardWidthProperty); set => SetValue(CardWidthProperty, value); }

    public static readonly DependencyProperty TrackingStatusProperty = DependencyProperty.Register(
        nameof(TrackingStatus), typeof(AnimeTrackingStatus), typeof(AnimeCard), new PropertyMetadata(AnimeTrackingStatus.None, OnPresentationChanged));
    public AnimeTrackingStatus TrackingStatus { get => (AnimeTrackingStatus)GetValue(TrackingStatusProperty); set => SetValue(TrackingStatusProperty, value); }

    public static readonly DependencyProperty ShowQuickActionsProperty = RegisterFlag(nameof(ShowQuickActions));
    public bool ShowQuickActions { get => (bool)GetValue(ShowQuickActionsProperty); set => SetValue(ShowQuickActionsProperty, value); }
    public static readonly DependencyProperty IsSelectedProperty = RegisterFlag(nameof(IsSelected));
    public bool IsSelected { get => (bool)GetValue(IsSelectedProperty); set => SetValue(IsSelectedProperty, value); }
    public static readonly DependencyProperty ShowWatchActionProperty = RegisterFlag(nameof(ShowWatchAction), true);
    public bool ShowWatchAction { get => (bool)GetValue(ShowWatchActionProperty); set => SetValue(ShowWatchActionProperty, value); }
    public static readonly DependencyProperty IsTrackingActionPendingProperty = RegisterFlag(nameof(IsTrackingActionPending));
    public bool IsTrackingActionPending { get => (bool)GetValue(IsTrackingActionPendingProperty); set => SetValue(IsTrackingActionPendingProperty, value); }
    public static readonly DependencyProperty ShowMediaFormatBadgeProperty = RegisterFlag(nameof(ShowMediaFormatBadge));
    public bool ShowMediaFormatBadge { get => (bool)GetValue(ShowMediaFormatBadgeProperty); set => SetValue(ShowMediaFormatBadgeProperty, value); }
    public static readonly DependencyProperty ShowSeasonDateProperty = RegisterFlag(nameof(ShowSeasonDate));
    public bool ShowSeasonDate { get => (bool)GetValue(ShowSeasonDateProperty); set => SetValue(ShowSeasonDateProperty, value); }
    public static readonly DependencyProperty ShowWeekdayBadgeProperty = RegisterFlag(nameof(ShowWeekdayBadge));
    public bool ShowWeekdayBadge { get => (bool)GetValue(ShowWeekdayBadgeProperty); set => SetValue(ShowWeekdayBadgeProperty, value); }
    public static readonly DependencyProperty ShowNotYetAiredBadgeProperty = RegisterFlag(nameof(ShowNotYetAiredBadge));
    public bool ShowNotYetAiredBadge { get => (bool)GetValue(ShowNotYetAiredBadgeProperty); set => SetValue(ShowNotYetAiredBadgeProperty, value); }
    public static readonly DependencyProperty WeekdayTextProperty = DependencyProperty.Register(
        nameof(WeekdayText), typeof(string), typeof(AnimeCard), new PropertyMetadata(null, OnPresentationChanged));
    public string? WeekdayText { get => (string?)GetValue(WeekdayTextProperty); set => SetValue(WeekdayTextProperty, value); }

    public AnimeCard()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        CoverHost.SizeChanged += (_, _) => CoverClip.Rect = new Rect(0, 0, CoverHost.ActualWidth, CoverHost.ActualHeight);
        PointerEntered += (_, args) =>
        {
            if (_dragging) return;
            if (ShowQuickActions && _actionsProgress == 0)
                _actionSide = Math.Clamp(2 * args.GetCurrentPoint(CoverHost).Position.X / Math.Max(1, CoverHost.ActualWidth) - 1, -1, 1);
            _pointerOver = true;
            FollowPointer(args);
            RefreshInteraction();
        };
        PointerExited += (_, _) => LeavePointer();
        PointerPressed += OnPointerPressed;
        PointerReleased += OnPointerReleased;
        PointerMoved += OnPointerMoved;
        PointerCanceled += (_, _) => { _light?.Hide(); ResetPress(); RefreshInteraction(); };
        PointerCaptureLost += (_, _) => { ResetPress(); RefreshInteraction(); };
        GotFocus += OnFocusChanged;
        LostFocus += OnFocusChanged;
        KeyDown += OnKeyDown;
        DragStarting += OnDragStarting;
        DropCompleted += (_, _) => _dragging = false;
        AddHandler(DragOverEvent, new DragEventHandler(OnDragOver), true);
        UpdateContent();
    }

    private static DependencyProperty RegisterFlag(string name, bool value = false)
        => DependencyProperty.Register(name, typeof(bool), typeof(AnimeCard), new PropertyMetadata(value, OnPresentationChanged));

    private static void OnAnimeChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var card = (AnimeCard)sender;
        var recycled = !ReferenceEquals(args.OldValue, args.NewValue);
        if (recycled) card.ClearInteraction();
        card.UpdateContent();
        if (recycled) DesktopSurfaceMotion.Stop(card.CardSurface);
        card.ConfigureCover();
    }

    private static void OnAppearanceChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var card = (AnimeCard)sender;
        if (card.DisplayMode == AnimeCardDisplayMode.Detailed && !card._hasDetails)
        {
            card._hasDetails = card.FindName(nameof(DetailedHost)) is Grid;
            card.UpdateDetailContent();
        }
        card.RefreshAppearance();
        card.ConfigureCover();
    }

    private static void OnCardWidthChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var card = (AnimeCard)sender;
        card.RefreshAppearance();
        card.ConfigureCover();
    }

    private double? _posterColumnWidth;
    private double CoverWidth => DisplayMode == AnimeCardDisplayMode.Detailed ? DetailedCoverWidth
        : _posterColumnWidth ?? (CardWidth > 0 ? CardWidth : PosterWidth);

    // 取最靠近常规宽度的列数。仅在列间留空，并向下取整到物理像素，避免右边缘被裁。
    internal static (int Columns, double Width) PosterColumns(double available, double gap, double scale, int shelfCount = 0)
    {
        var columns = Math.Max(1, (int)Math.Round((available + gap) / (PosterWidth + gap)));
        var space = available - (columns - 1) * gap;
        // 横排仍有内容时露出下一张的开头，不能只切掉末张的几个字。
        if (shelfCount > columns) space -= Math.Clamp(space - columns * 144, 0, gap + 36);
        return (columns, Math.Max(1, Math.Floor(space * scale / columns) / scale));
    }

    // 拖动窗口时只更新几何。图片加载器会按实际像素变化决定是否需要更大的位图。
    internal void FitPosterToColumn(double width)
    {
        if (_posterColumnWidth == width) return;
        _posterColumnWidth = width;
        ApplyCoverSize();
    }

    private void ApplyCoverSize()
    {
        var width = CoverWidth;
        CardSurface.Width = DisplayMode == AnimeCardDisplayMode.Detailed ? double.NaN : width;
        CoverHost.Width = width;
        CoverHost.Height = DesktopAnimeCardPresentation.CompactCoverHeightFor(width);
    }

    private static void OnPresentationChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
        => ((AnimeCard)sender).UpdateContent();

    private bool _hasQuickActions;
    private bool _hasRetryOverlay;
    private int? _retryingCover;
    private bool _hasDetails;

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        DesktopPresentationPreferences.AppearanceChanged -= OnThemeChanged;
        DesktopPresentationPreferences.AppearanceChanged += OnThemeChanged;
        RefreshAppearance();
        ConfigureCover();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        DesktopPresentationPreferences.AppearanceChanged -= OnThemeChanged;
        ClearInteraction();
        _retryingCover = null;
        if (_hasRetryOverlay) RetryRing.IsActive = false;
    }

    private void OnThemeChanged(object? sender, EventArgs args)
    {
        _light?.Hide(immediately: true);
        FinishQuickActions(_showActions);
        StopPressMotion();
        RefreshAppearance();
    }

    public void RefreshAppearance()
    {
        if (IsLoaded) ApplyAppearance();
    }

    internal void ApplyAppearance()
    {
        var resources = Application.Current.Resources;
        _motionStyle = resources["DesktopSectionMotionStyle"] as string;
        _lightEnabled = resources.TryGetValue("DesktopMotionEnabled", out var motion) && motion is true;
        var font = (FontFamily)resources["DesktopUiFontFamily"];
        var serif = font.Source.Contains("DesktopSerif", StringComparison.Ordinal);
        var compact = DisplayMode == AnimeCardDisplayMode.Compact;
        var detailed = DisplayMode == AnimeCardDisplayMode.Detailed;
        var dataSize = (double)resources["DesktopDataTextSize"];
        var radius = (CornerRadius)resources["DesktopCoverRadius"];
        var paper = (bool)resources["DesktopUseSegmentedChoices"];
        FontFamily = font;
        Foreground = (Brush)resources["DesktopTextBrush"];
        TitleText.FontFamily = AirDateText.FontFamily = ScoreText.FontFamily =
            StatusText.FontFamily = WeekdayTextBlock.FontFamily = MediaFormatText.FontFamily = font;
        CardSurface.CornerRadius = detailed ? (CornerRadius)resources["DesktopControlRadius"] : radius;
        CardSurface.BorderThickness = detailed ? (Thickness)resources["DesktopCardBorderThickness"] : new Thickness(0);
        ApplyCoverSize();
        CardSurface.MinHeight = detailed ? 196 : 0;
        ContentLayout.ColumnDefinitions[0].Width = new GridLength(detailed ? DetailedCoverWidth : 0);
        Grid.SetColumnSpan(CoverHost, detailed ? 1 : 2);
        // 评分、已看遮罩和快捷操作都要裁在同一张海报内；选中底块和焦点框仍在外面。
        CoverHost.CornerRadius = CoverFrame.CornerRadius = CoverEdge.CornerRadius = radius;
        CoverSelection.CornerRadius = new CornerRadius(radius.TopLeft + 4);
        CoverSelection.Margin = paper ? new Thickness(-4) : new Thickness(0);
        CoverSelection.Background = paper ? (Brush)resources["DesktopSelectedBrush"] : null;
        CaptionHost.Visibility = detailed ? Visibility.Collapsed : Visibility.Visible;
        CaptionHost.Padding = compact ? new Thickness(2, 6, 2, 0) : new Thickness(2, 8, 2, 0);
        TitleText.FontSize = compact ? 13 : 14;
        TitleText.LineHeight = Math.Ceiling(TitleText.FontSize * 1.4);
        TitleText.FontWeight = compact || serif ? FontWeights.Normal : FontWeights.SemiBold;
        AirDateText.FontSize = ScoreText.FontSize = dataSize;
        AirDateText.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        if (_hasDetails)
        {
            DetailedHost.Visibility = Visible(detailed);
            DetailedTitle.FontFamily = DetailedMetadata.FontFamily = DetailedStatus.FontFamily = DetailedScore.FontFamily = font;
            DetailedTitle.FontWeight = TitleText.FontWeight;
            DetailedMetadata.FontSize = DetailedStatus.FontSize = dataSize;
            DescriptionText.FontFamily = (FontFamily)resources["DesktopReadingFontFamily"];
            DescriptionText.FontSize = (double)resources["DesktopBodySize"];
            DescriptionText.LineHeight = Math.Ceiling(DescriptionText.FontSize * 1.45);
        }
        if (_hasRetryOverlay) ApplyRetryAccent();
        UpdateBadgeColors();
        RefreshInteraction();
    }

    private void UpdateContent()
    {
        if (TitleText is null) return;
        var anime = Anime;
        TitleText.Text = anime?.Title ?? string.Empty;
        AirDateText.Text = anime?.AirDate is not { } date ? string.Empty : ShowSeasonDate
            ? AnimeCardPresentation.FormatSeasonDate(date) : date.ToString();
        ScoreText.Text = DesktopAnimeCardPresentation.FormatScore(anime?.Score);
        if (_hasDetails) UpdateDetailContent();
        AutomationProperties.SetName(this, anime?.Title ?? string.Empty);

        var label = StatusLabels.GetValueOrDefault(TrackingStatus);
        var hasStatus = TrackingStatus is not (AnimeTrackingStatus.None or AnimeTrackingStatus.Blocked) && label is not null;
        StatusText.Text = hasStatus ? label! : string.Empty;
        StatusBadge.Visibility = Visible(hasStatus);
        CompletedDim.Visibility = Visible(TrackingStatus == AnimeTrackingStatus.Completed);
        var weekday = WeekdayText;
        if (string.IsNullOrEmpty(weekday) && ShowWeekdayBadge && anime?.AirDate is { } airDate
            && airDate.DayOfWeek == DateTime.Now.DayOfWeek)
            weekday = AnimeListPresentation.GetWeekdayName(airDate.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)airDate.DayOfWeek) + "放送";
        WeekdayTextBlock.Text = weekday ?? string.Empty;
        WeekdayBadge.Visibility = Visible(!string.IsNullOrEmpty(weekday));
        var format = ShowMediaFormatBadge && anime is not null ? AnimeReleaseClassifier.GetMediaFormatBadgeText(anime.MediaFormat) : null;
        MediaFormatText.Text = format ?? string.Empty;
        MediaFormatBadge.Visibility = Visible(!string.IsNullOrEmpty(format));
        if (ShowQuickActions)
        {
            if (!_hasQuickActions) _hasQuickActions = FindName(nameof(QuickActions)) is Grid;
            WatchActionButton.Content = TrackingStatus == AnimeTrackingStatus.Watching ? "追番中 ✓" : "追番";
            FollowActionButton.Content = TrackingStatus == AnimeTrackingStatus.Following ? "关注中 ✓" : "关注";
            WatchActionButton.Visibility = Visible(ShowWatchAction);
            Grid.SetColumn(FollowActionButton, ShowWatchAction ? 1 : 0);
            Grid.SetColumnSpan(FollowActionButton, ShowWatchAction ? 1 : 2);
        }
        if (IsLoaded) UpdateBadgeColors();
        RefreshInteraction();
    }

    private void UpdateDetailContent()
    {
        var anime = Anime;
        DetailedTitle.Text = TitleText.Text;
        DetailedScore.Text = ScoreText.Text;
        DetailedScore.Visibility = Visible(DetailedScore.Text.Length != 0);
        DescriptionText.Text = anime?.Description ?? string.Empty;
        DetailedMetadata.Text = anime is null ? string.Empty
            : $"{AnimeReleaseClassifier.GetMediaFormatText(anime.MediaFormat)}  {anime.AirDate}";
        DetailedStatus.Text = MineBrowse.StatusLabel(TrackingStatus);
        DetailedStatus.Visibility = Visible(TrackingStatus != AnimeTrackingStatus.None);
    }

    private void UpdateBadgeColors()
    {
        var resources = Application.Current.Resources;
        var high = Anime?.Score is { } score && AnimeCardPresentation.IsHighScore(score);
        ScoreBadge.Background = high ? (Brush)resources["DesktopAccentBrush"] : new SolidColorBrush(Colors.Black) { Opacity = .65 };
        ScoreText.Foreground = (Brush)resources[DesktopAnimeCardPresentation.ScoreForegroundResource(high)];
        StatusBadge.Background = TrackingStatus == AnimeTrackingStatus.Watching ? (Brush)resources["DesktopAccentBrush"]
            : TrackingStatus == AnimeTrackingStatus.Following ? (Brush)resources["DesktopFollowingBrush"]
            : new SolidColorBrush(Colors.Black) { Opacity = .65 };
        StatusText.Foreground = TrackingStatus == AnimeTrackingStatus.Watching ? (Brush)resources["DesktopOnAccentBrush"]
            : TrackingStatus == AnimeTrackingStatus.Following ? new SolidColorBrush(Windows.UI.Color.FromArgb(255, 42, 29, 0))
            : new SolidColorBrush(Colors.White);
        if (_hasQuickActions) WatchActionButton.Style = (Style)resources[TrackingStatus == AnimeTrackingStatus.Watching
            ? "DesktopButtonStyle" : "DesktopAccentButtonStyle"];
    }

    private void RefreshInteraction()
    {
        if (TitleText is null) return;
        UpdateQuickActions();
        if (!IsLoaded) return;
        var resources = Application.Current.Resources;
        var paper = (bool)resources["DesktopUseSegmentedChoices"];
        CoverSelection.Visibility = Visible(IsSelected && paper);
        CoverEdge.BorderThickness = new Thickness(IsSelected && !paper ? 2 : 1);
        CoverEdge.BorderBrush = (Brush)resources[IsSelected && !paper ? "DesktopAccentBrush" : "DesktopLineBrush"];
        var detailed = DisplayMode == AnimeCardDisplayMode.Detailed;
        var key = _pressed ? "DesktopCardPressedBrush" : _pointerOver ? "DesktopCardHoverBrush" : "DesktopCardBrush";
        // 使用既有主题色；焦点、标签等更新时保持当前底色，不重新播放整卡背景过渡。
        var background = detailed || _pressed || _pointerOver ? (Brush)resources[key] : null;
        DesktopSurfaceMotion.Apply(CardSurface, background, _pointerOver, _pressed);
    }

    // 只动内容。卡片本身的命中面积不随按压、回弹或快速二次按压变化。
    private void AnimatePress(Point? contact = null)
    {
        if (!IsLoaded || !_pressed && _pressProgress == 0
            || !Application.Current.Resources.TryGetValue("DesktopMotionEnabled", out var motion) || motion is not true) return;
        if (contact is { } point)
        {
            var pivot = CardSurface.RenderTransformOrigin;
            var scale = (CardSurface.RenderTransform as ScaleTransform)?.ScaleX ?? 1;
            // GetCurrentPoint 读到的是当前缩放下的局部坐标。还原到静止位置再换支点。
            double Axis(double value, double size, double from)
                => Math.Clamp(from + (value / Math.Max(1, size) - from) * scale, 0, 1);
            _pressOrigin = new Point(Axis(point.X, CardSurface.ActualWidth, pivot.X), Axis(point.Y, CardSurface.ActualHeight, pivot.Y));
            _retargetMs = scale < 1 && pivot != _pressOrigin ? 56 : 0;
            if (_retargetMs == 0) CardSurface.RenderTransformOrigin = _pressOrigin;
        }
        if (_pressSample != 0) return;
        _pressSample = Stopwatch.GetTimestamp();
        CardSurface.RenderTransform ??= new ScaleTransform();
        CompositionTarget.Rendering += OnPressRendering;
    }

    private void OnPressRendering(object? sender, object args)
    {
        if (_pressSample == 0) return;
        var now = Stopwatch.GetTimestamp();
        var ms = Math.Min(32, Stopwatch.GetElapsedTime(_pressSample, now).TotalMilliseconds);
        _pressSample = now;
        if (_pressed && _retargetMs > 0)
        {
            var from = CardSurface.RenderTransformOrigin;
            var step = Math.Min(1, ms / _retargetMs);
            CardSurface.RenderTransformOrigin = new Point(from.X + (_pressOrigin.X - from.X) * step, from.Y + (_pressOrigin.Y - from.Y) * step);
            _retargetMs -= ms;
        }
        var (duration, depth) = _motionStyle switch
        {
            "Fluent10" => (54, .014),
            "Fluent11" => (68, .021),
            _ => (80, .025),
        };
        _pressProgress = Math.Clamp(_pressProgress + (_pressed ? ms / duration : -ms / ReleaseMilliseconds), 0, 1);
        var t = _pressProgress;
        var scale = (ScaleTransform)CardSurface.RenderTransform;
        var limit = 8 / Math.Max(CardSurface.ActualWidth, CardSurface.ActualHeight);
        scale.ScaleX = scale.ScaleY = 1 - Math.Min(depth, limit) * t * t * (3 - 2 * t);
        _light?.Invalidate();
        if (t == 0 || t == 1 && _retargetMs <= 0) StopPressMotion(hold: t == 1);
    }

    private void StopPressMotion(bool hold = false)
    {
        if (_pressSample != 0) CompositionTarget.Rendering -= OnPressRendering;
        _pressSample = 0;
        if (hold) return;
        _pressProgress = _retargetMs = 0;
        if (CardSurface.RenderTransform == null) return;
        CardSurface.ClearValue(RenderTransformProperty);
        CardSurface.RenderTransformOrigin = new Point(.5, .5);
    }

    private static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    private void ConfigureCover()
    {
        if (Anime is { } anime)
            ManagedImageLoader.ConfigureCover(CoverImage, anime.ID, anime.CoverURL, CoverWidth, OnCoverStateChanged, cardPresentation: true);
        else
        {
            ManagedImageLoader.Cancel(CoverImage);
            _retryingCover = null;
            if (_hasRetryOverlay)
            {
                RetryRing.IsActive = false;
                RetryOverlay.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void OnCoverStateChanged(ManagedImageLoadState state)
    {
        if (!_hasRetryOverlay)
        {
            // 整屏第一次取图时不为每张卡片生成进度环。失败后才需要重试按钮和重试反馈。
            if (state != ManagedImageLoadState.Failed) return;
            _hasRetryOverlay = FindName(nameof(RetryOverlay)) is Grid;
            ApplyRetryAccent();
        }
        var retrying = state == ManagedImageLoadState.Loading && _retryingCover is int id && Anime?.ID == id;
        if (!retrying) _retryingCover = null;
        var failed = state == ManagedImageLoadState.Failed;
        RetryOverlay.Visibility = Visible(retrying || failed);
        RetryRing.IsActive = retrying && IsLoaded;
        RetryRing.Visibility = Visible(retrying);
        RetryButton.Visibility = Visible(failed);
    }

    private void ApplyRetryAccent() => RetryRing.Foreground = (Brush)Application.Current.Resources["DesktopAccentBrush"];

    private void OnRetryClick(object sender, RoutedEventArgs args)
    {
        ResetPress();
        _retryingCover = Anime?.ID;
        ManagedImageLoader.Retry(CoverImage);
    }

    private void OnWatchClick(object sender, RoutedEventArgs args) => RequestTracking(AnimeTrackingStatus.Watching, args);
    private void OnFollowClick(object sender, RoutedEventArgs args) => RequestTracking(AnimeTrackingStatus.Following, args);

    private void RequestTracking(AnimeTrackingStatus status, RoutedEventArgs args)
    {
        ResetPress();
        if (!IsTrackingActionPending && Anime is { } anime)
            TrackingActionRequested?.Invoke(this, new AnimeCardTrackingActionEventArgs(anime, status));
    }

    private void OnFocusChanged(object sender, RoutedEventArgs args)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            // Uno 可能到 DragStarting 后才派发按下前的 GotFocus；不能在源卡上重开操作条。
            if (_dragging || !IsLoaded) return;
            _keyboardFocus = XamlRoot is { } root && FocusManager.GetFocusedElement(root)
                is Control { FocusState: FocusState.Keyboard } focused && BelongsToCard(focused);
            RefreshInteraction();
        });
    }

    private bool BelongsToCard(DependencyObject element)
    {
        for (DependencyObject? current = element; current is not null; current = VisualTreeHelper.GetParent(current))
            if (ReferenceEquals(current, this)) return true;
        return false;
    }

    private bool IsActionSource(object? source)
    {
        for (var current = source as DependencyObject; current is not null && !ReferenceEquals(current, this);
             current = VisualTreeHelper.GetParent(current))
            if (current is Button) return true;
        return false;
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs args)
    {
        var point = args.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed || IsActionSource(args.OriginalSource)) return;
        _pressed = _clickCandidate = true;
        _pressedAnime = Anime;
        _pressPoint = point.Position;
        AnimatePress(args.GetCurrentPoint(CardSurface).Position);
        RefreshInteraction();
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs args)
    {
        FollowPointer(args);
        if (!_pressed) return;
        var position = args.GetCurrentPoint(this).Position;
        if (Math.Abs(position.X - _pressPoint.X) >= 8 || Math.Abs(position.Y - _pressPoint.Y) >= 8)
            _clickCandidate = false;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs args)
    {
        var open = _clickCandidate && ReferenceEquals(_pressedAnime, Anime) && !IsActionSource(args.OriginalSource);
        var anime = _pressedAnime;
        ResetPress();
        RefreshInteraction();
        if (open && anime is not null) InvokeCard(anime);
    }

    private void LeavePointer()
    {
        _pointerOver = false;
        _light?.Hide();
        ResetPress();
        RefreshInteraction();
    }

    private void InvokeCard(Anime anime)
    {
        CardClicked?.Invoke(this, new AnimeCardClickedEventArgs(anime));
        // 旧页转入下层会先失去命中，Uno 不再给它派发移出。原地选片则仍应保留悬停。
        if (!_pointerOver || !IsLoaded) return;
        for (DependencyObject? node = this; node != null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is not UIElement { IsHitTestVisible: false }) continue;
            LeavePointer();
            break;
        }
    }

    private void ClearInteraction(bool pickup = false)
    {
        _light?.Hide(immediately: !pickup);
        _dragging = pickup;
        _pointerOver = _keyboardFocus = _pressed = _clickCandidate = false;
        _pressedAnime = null;
        FinishQuickActions(false);
        // 制作抓取图还要跨一次调度，原卡从当前按压位置回弹，不能提前跳回原尺寸。
        if (pickup) AnimatePress();
        else StopPressMotion();
    }

    private void ResetPress()
    {
        _pressed = _clickCandidate = false;
        _pressedAnime = null;
        AnimatePress();
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key is not (VirtualKey.Enter or VirtualKey.Space) || XamlRoot is not { } root
            || !ReferenceEquals(FocusManager.GetFocusedElement(root), this) || Anime is not { } anime) return;
        args.Handled = true;
        InvokeCard(anime);
    }

    private async void OnDragStarting(UIElement sender, DragStartingEventArgs args)
    {
        ClearInteraction(pickup: Anime != null);
        RefreshInteraction();
        if (Anime is not { } anime) { args.Cancel = true; return; }
        var payload = new AnimeCardDragPayload
        {
            AnimeId = anime.ID, Title = anime.Title, CoverImageUrl = anime.CoverURL,
            Summary = PersonalAnimeDataSource.IsUnavailable(anime) ? "资料不可用" : anime.Description,
            SeasonYear = anime.SeasonYear, SeasonMonth = anime.SeasonMonth, Source = "AnimeCardBody",
        };
        args.Data.SetText(AnimeCardDragPayloadSerializer.Serialize(payload));
        args.Data.RequestedOperation = args.AllowedOperations = DataPackageOperation.Copy;
        // Uno 分别取两次 deferral 会由先完成的一方放行。抓取图与本次落区共用一次。
        var zones = DragDropService.TrackCardDrag(this, args);
        var deferral = args.GetDeferral();
        try
        {
            await AnimeCardDragTokenVisualFactory.TryApplyDragTokenAsync(args, anime);
            await zones;
        }
        finally
        {
            if (args.Cancel) _dragging = false;
            deferral.Complete();
        }
    }

    private void OnDragOver(object sender, DragEventArgs args)
    {
        if (!args.DataView.Contains(StandardDataFormats.Text)) return;
        args.AcceptedOperation = DataPackageOperation.Copy;
        args.Handled = true;
        args.DragUIOverride.IsCaptionVisible = args.DragUIOverride.IsGlyphVisible = false;
        args.DragUIOverride.IsContentVisible = true;
    }
}
