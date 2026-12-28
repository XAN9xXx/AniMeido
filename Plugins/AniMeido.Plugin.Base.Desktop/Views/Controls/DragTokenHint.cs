using AniMeido.Plugin.Base.Services;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using System.Numerics;
using Windows.Foundation;
using Windows.UI;

namespace AniMeido.Plugin.Base.Views.Controls;

// 一次标准拖放共用一个提示条。进入不同落区时重播展开动画，同一区内只移动。
internal sealed class DragTokenHint : IDisposable
{
    private readonly Canvas _overlay;
    private readonly Grid _root;
    private readonly Border _pill;
    private readonly TextBlock _label;
    private readonly Visual _rootVisual;
    private readonly Visual _pillVisual;
    private readonly Visual _labelVisual;

    private const double TailExpandedWidth = 230;
    private const double TailHeight = 52;
    private const double DragTokenRadius = 36;
    private const double TailStartOverlap = 4;
    private const double TailVerticalOffset = 26;

    internal DragTokenHint(Canvas overlay)
    {
        _overlay = overlay;
        _label = new TextBlock
        {
            FontSize = 15,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255)),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Opacity = 0,
        };

        _pill = new Border
        {
            Child = _label,
            Padding = new Thickness(76, 0, 18, 0),
            Width = TailExpandedWidth,
            Height = TailHeight,
            CornerRadius = new CornerRadius(TailHeight / 2),
            Background = new SolidColorBrush(Color.FromArgb(210, 0x22, 0x66, 0xDD)),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Opacity = 0,
        };

        _root = new Grid
        {
            Width = TailExpandedWidth,
            Height = TailHeight,
            IsHitTestVisible = false,
            Children = { _pill },
        };

        Canvas.SetLeft(_root, 0);
        Canvas.SetTop(_root, 0);
        Canvas.SetZIndex(_root, 9999);
        overlay.Children.Add(_root);

        _rootVisual = ElementCompositionPreview.GetElementVisual(_root);
        _rootVisual.Offset = Vector3.Zero;
        _pillVisual = ElementCompositionPreview.GetElementVisual(_pill);
        _pillVisual.CenterPoint = new Vector3(0, (float)TailHeight / 2, 0);
        _labelVisual = ElementCompositionPreview.GetElementVisual(_label);
        DesktopPresentationPreferences.AppearanceChanged += OnAppearanceChanged;
    }

    internal void Show(string text, Point position)
    {
        _label.Text = text;
        _root.Visibility = Visibility.Visible;
        Move(position);
        Expand();
    }

    internal void Hide()
    {
        _root.Visibility = Visibility.Collapsed;
        SetState(expanded: false);
    }

    public void Dispose()
    {
        DesktopPresentationPreferences.AppearanceChanged -= OnAppearanceChanged;
        Hide();
        _overlay.Children.Remove(_root);
    }

    internal void Move(Point position)
    {
        if (_overlay is not { ActualWidth: > 0, ActualHeight: > 0 }) return;

        // 在右半边朝左展开，文字留在圆形拖拽图之外，不能只把整条平移回窗口内。
        var leftward = position.X > _overlay.ActualWidth / 2;
        if (leftward != (_label.HorizontalAlignment == HorizontalAlignment.Right))
        {
            _label.HorizontalAlignment = leftward ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            _pill.Padding = leftward ? new Thickness(18, 0, 76, 0) : new Thickness(76, 0, 18, 0);
            _pillVisual.CenterPoint = new Vector3(leftward ? (float)TailExpandedWidth : 0, (float)TailHeight / 2, 0);
        }
        const double overlap = DragTokenRadius - TailStartOverlap;
        var x = position.X - (leftward ? TailExpandedWidth - overlap : overlap);
        _rootVisual.Offset = new Vector3(
            (float)Math.Clamp(x, 0, Math.Max(0, _overlay.ActualWidth - TailExpandedWidth)),
            (float)Math.Clamp(position.Y - TailVerticalOffset, 0, Math.Max(0, _overlay.ActualHeight - TailHeight)),
            0);
    }

    private static bool MotionEnabled => Application.Current.Resources.TryGetValue("DesktopMotionEnabled", out var enabled)
        && enabled is true;

    private void OnAppearanceChanged(object? sender, EventArgs args)
    {
        if (_root.Visibility == Visibility.Visible && !MotionEnabled) SetState(expanded: true);
    }

    private void SetState(bool expanded)
    {
        _pillVisual.StopAnimation("Scale.X");
        _pillVisual.StopAnimation("Opacity");
        _labelVisual.StopAnimation("Opacity");
        _pillVisual.Scale = expanded ? Vector3.One : new Vector3(0, 1, 1);
        _pillVisual.Opacity = _labelVisual.Opacity = expanded ? 1 : 0;
    }

    private void Expand()
    {
        var animate = MotionEnabled;
        SetState(expanded: !animate);
        if (!animate) return;
        var compositor = _pillVisual.Compositor;

        var easing = compositor.CreateCubicBezierEasingFunction(
            new Vector2(0.2f, 0.0f),
            new Vector2(0.0f, 1.0f));

        var scaleAnim = compositor.CreateScalarKeyFrameAnimation();
        scaleAnim.InsertKeyFrame(0f, 0f);
        scaleAnim.InsertKeyFrame(1f, 1f, easing);
        scaleAnim.Duration = TimeSpan.FromMilliseconds(110);

        _pillVisual.StartAnimation("Scale.X", scaleAnim);
        FadeIn(_pillVisual, 70);
        FadeIn(_labelVisual, 110);

        void FadeIn(Visual visual, int milliseconds)
        {
            var opacity = compositor.CreateScalarKeyFrameAnimation();
            opacity.InsertKeyFrame(0f, 0f);
            opacity.InsertKeyFrame(1f, 1f);
            opacity.Duration = TimeSpan.FromMilliseconds(milliseconds);
            visual.StartAnimation("Opacity", opacity);
        }
    }
}
