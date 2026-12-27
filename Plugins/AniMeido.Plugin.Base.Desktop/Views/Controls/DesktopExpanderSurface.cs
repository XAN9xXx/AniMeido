using AniMeido.Plugin.Base.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System.Diagnostics;
using Windows.Foundation;

namespace AniMeido.Plugin.Base.Views.Controls;

/// <summary>只改变折叠区占用的高度，内部始终按完整宽高布局，避免正文随动效反复换行。</summary>
public sealed class DesktopExpanderSurface : Border
{
    public static readonly DependencyProperty IsOpenProperty = DependencyProperty.Register(
        nameof(IsOpen), typeof(bool), typeof(DesktopExpanderSurface),
        new PropertyMetadata(false, (sender, _) => ((DesktopExpanderSurface)sender).ChangeState()));

    private readonly RectangleGeometry _clip = new();
    private double _progress, _from, _duration, _elapsed, _contentHeight;
    private long _sample;

    public DesktopExpanderSurface()
    {
        Visibility = Visibility.Collapsed;
        Unloaded += (_, _) => Finish();
        GettingFocus += (_, args) =>
        {
            if (_sample != 0) args.TryCancel();
        };
    }

    public bool IsOpen { get => (bool)GetValue(IsOpenProperty); set => SetValue(IsOpenProperty, value); }

    protected override Size MeasureOverride(Size availableSize)
    {
        var full = base.MeasureOverride(availableSize);
        _contentHeight = full.Height;
        return new Size(full.Width, full.Height * _progress);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (_sample == 0) return base.ArrangeOverride(finalSize);
        var up = Grid.GetRow(this) == 0;
        Child.Arrange(new Rect(0, up ? finalSize.Height - _contentHeight : 0, finalSize.Width, _contentHeight));
        _clip.Rect = new Rect(0, 0, finalSize.Width, finalSize.Height);
        return finalSize;
    }

    private void ChangeState()
    {
        var resources = Application.Current.Resources;
        if (!IsLoaded || _progress == (IsOpen ? 1 : 0) || resources["DesktopMotionEnabled"] is not true)
        {
            Finish();
            return;
        }

        _from = _progress;
        resources.TryGetValue("DesktopSectionMotionStyle", out var style);
        _duration = style switch { "Fluent10" => 140, "Paper" => 180, _ => 160 };
        if (_sample == 0)
        {
            CompositionTarget.Rendering += OnRendering;
            DesktopPresentationPreferences.AppearanceChanged += OnAppearanceChanged;
        }
        _sample = Stopwatch.GetTimestamp();
        _elapsed = 0;
        IsHitTestVisible = false;
        Clip = _clip;
        Visibility = Visibility.Visible;
        InvalidateMeasure();
        if (!IsOpen) ReturnFocusToHeader();
    }

    private void ReturnFocusToHeader()
    {
        if (XamlRoot is not { } root || FocusManager.GetFocusedElement(root) is not UIElement focused) return;
        for (DependencyObject? node = focused; node != null; node = VisualTreeHelper.GetParent(node))
        {
            if (node != this) continue;
            if (Parent is Grid panel && panel.FindName("ExpanderHeader") is Control header)
                header.Focus(focused.FocusState);
            return;
        }
    }

    private void OnRendering(object? sender, object args)
    {
        if (_sample == 0) return;
        var now = Stopwatch.GetTimestamp();
        var step = Stopwatch.GetElapsedTime(_sample, now).TotalMilliseconds;
        _sample = now;
        // 首次生成、测量正文的耗时不应吃掉半段展开；后续帧仍按实际时间推进。
        _elapsed += IsOpen && _elapsed == 0 ? Math.Min(step, 20) : step;
        var t = _elapsed / _duration;
        if (t >= 1)
        {
            Finish();
            return;
        }
        var target = IsOpen ? 1 : 0;
        _progress = target + (_from - target) * (1 - t) * (1 - t);
        InvalidateMeasure();
    }

    private void OnAppearanceChanged(object? sender, EventArgs args) => Finish();

    internal void Finish()
    {
        if (_sample != 0)
        {
            _sample = 0;
            CompositionTarget.Rendering -= OnRendering;
            DesktopPresentationPreferences.AppearanceChanged -= OnAppearanceChanged;
            Clip = null;
            IsHitTestVisible = true;
        }
        _progress = IsOpen ? 1 : 0;
        Visibility = IsOpen ? Visibility.Visible : Visibility.Collapsed;
        InvalidateMeasure();
    }
}
