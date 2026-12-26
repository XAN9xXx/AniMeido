using System.Diagnostics;
using AniMeido.Plugin.Base.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace AniMeido.App.Services;

internal sealed class DesktopToastPresenter : IDisposable
{
    private readonly Grid _root;
    private readonly Grid _layer;
    private readonly StackPanel _functional;
    private readonly StackPanel _errors;
    private readonly ScrollView _functionalViewport;
    private readonly ScrollView _errorViewport;
    private readonly Dictionary<string, Toast> _messages = [];
    private readonly List<Toast> _moving = [];
    private long _lastFrame;

    private sealed class Toast(Border card, StackPanel stack, bool error)
    {
        public Border Card { get; } = card;
        public StackPanel Slot { get; } = new() { Children = { card } };
        public StackPanel Stack { get; } = stack;
        public bool Error { get; } = error;
        public DispatcherQueueTimer? Timer { get; set; }
        public bool Leaving { get; set; }
        public double Progress { get; set; }
    }

    public DesktopToastPresenter(Grid root)
    {
        _root = root;
        _functional = new StackPanel();
        _errors = new StackPanel();
        _functionalViewport = CreateViewport(_functional, VerticalAlignment.Top);
        _errorViewport = CreateViewport(_errors, VerticalAlignment.Bottom);
        _layer = new Grid { Margin = new Thickness(DesktopToastLayout.OuterMargin) };
        Grid.SetRowSpan(_layer, Math.Max(1, root.RowDefinitions.Count));
        Grid.SetColumnSpan(_layer, Math.Max(1, root.ColumnDefinitions.Count));
        _layer.Children.Add(_functionalViewport);
        _layer.Children.Add(_errorViewport);
        root.Children.Add(_layer);
        root.SizeChanged += OnRootSizeChanged;
        UpdateMaximumStackHeights();
    }

    public void Show(string message, bool error, DesktopVisualStyle style, ResourceDictionary resources,
        Func<Task<bool>>? retry = null)
    {
        var key = (error ? "error:" : "functional:") + message;
        if (_messages.ContainsKey(key))
            return;
        var text = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 14,
            Foreground = (Brush)resources["DesktopTextBrush"], FontFamily = (FontFamily)resources["DesktopUiFontFamily"],
            VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetLiveSetting(text, error ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite);
        var close = new Button { Content = "×", Style = (Style)resources["DesktopSubtleButtonStyle"],
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0), Padding = new Thickness(error ? 6 : 2),
            MinWidth = error ? 28 : 24, MinHeight = error ? 28 : 24, VerticalAlignment = VerticalAlignment.Center,
            FontSize = error ? 18 : 14, Foreground = (Brush)resources["DesktopMutedBrush"] };
        AutomationProperties.SetName(close, "关闭提示");
        var content = new Grid { ColumnSpacing = error ? 12 : 4 };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var closeColumn = 1;
        if (error && retry is not null)
        {
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var retryButton = new Button { Content = "重试", Padding = new Thickness(12, 6, 12, 6),
                MinWidth = 64, VerticalAlignment = VerticalAlignment.Center,
                FontFamily = (FontFamily)resources["DesktopUiFontFamily"] };
            Grid.SetColumn(retryButton, 1);
            content.Children.Add(retryButton);
            retryButton.Click += async (_, _) =>
            {
                if (!_messages.TryGetValue(key, out var current) || current.Card.Child != content) return;
                retryButton.IsEnabled = false;
                try
                {
                    if (await retry() && _messages.GetValueOrDefault(key) == current)
                        Dismiss(message, error);
                }
                finally
                {
                    retryButton.IsEnabled = true;
                }
            };
            closeColumn = 2;
        }
        Grid.SetColumn(close, closeColumn);
        content.Children.Add(text);
        content.Children.Add(close);
        var border = new Border { Child = content,
            HorizontalAlignment = error ? HorizontalAlignment.Stretch : HorizontalAlignment.Right,
            Padding = error ? new Thickness(16, 12, 12, 12) : new Thickness(10, 5, 6, 5),
            Background = (Brush)resources["DesktopOverlayBrush"], BorderBrush = (Brush)resources["DesktopLineBrush"],
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(style switch
            {
                DesktopVisualStyle.Fluent10 => 0, DesktopVisualStyle.Paper => 12, _ => 8,
            }) };
        var target = error ? _errors : _functional;
        var toast = new Toast(border, target, error);
        _messages.Add(key, toast);
        if (error)
            target.Children.Add(toast.Slot);
        else
        {
            target.Children.Insert(0, toast.Slot);
            UpdateFunctionalMaximumHeight();
        }
        (error ? _errorViewport : _functionalViewport).Visibility = Visibility.Visible;
        border.Loaded += ScrollToNewMessage;
        close.Click += (_, _) => Remove(key, toast);
        Transition(toast);
        if (!error)
        {
            var timer = _root.DispatcherQueue.CreateTimer();
            var lifetime = new DesktopToastLifetime(TimeSpan.FromSeconds(4), TimeProvider.System);
            timer.IsRepeating = false;
            timer.Tick += (_, _) => RefreshTimer();
            border.PointerEntered += (_, _) => { lifetime.SetPointerOver(true); RefreshTimer(); };
            border.PointerExited += (_, _) => { lifetime.SetPointerOver(false); RefreshTimer(); };
            border.GotFocus += (_, _) => { lifetime.SetFocusInside(true); RefreshTimer(); };
            border.LostFocus += (_, _) => { lifetime.SetFocusInside(false); RefreshTimer(); };
            toast.Timer = timer;
            RefreshTimer();

            void RefreshTimer()
            {
                timer.Stop();
                if (toast.Timer is null || lifetime.IsPaused)
                    return;
                var remaining = lifetime.Remaining;
                if (remaining == TimeSpan.Zero)
                {
                    Remove(key, toast);
                    return;
                }
                timer.Interval = remaining;
                timer.Start();
            }
        }

        void ScrollToNewMessage(object sender, RoutedEventArgs args)
        {
            border.Loaded -= ScrollToNewMessage;
            if (!error)
                _functionalViewport.ScrollTo(0, 0, new ScrollingScrollOptions(ScrollingAnimationMode.Disabled));
            else if (toast.Progress == 1)
                ScrollToLatestError();
        }
    }

    public void Dismiss(string message, bool error)
    {
        var key = (error ? "error:" : "functional:") + message;
        if (_messages.TryGetValue(key, out var toast))
            Remove(key, toast);
    }

    public void Dispose()
    {
        _root.SizeChanged -= OnRootSizeChanged;
        Settle();
        _errorViewport.LayoutUpdated -= OnErrorExpanded;
        foreach (var toast in _messages.Values)
        {
            toast.Timer?.Stop();
            toast.Timer = null;
        }
        _messages.Clear();
        _root.Children.Remove(_layer);
    }

    private static ScrollView CreateViewport(StackPanel content, VerticalAlignment alignment)
        => new()
        {
            Content = content, MaxWidth = 380,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = alignment,
            Background = null, Visibility = Visibility.Collapsed,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            ContentOrientation = ScrollingContentOrientation.Vertical,
            HorizontalScrollMode = ScrollingScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollingScrollBarVisibility.Hidden,
            VerticalScrollMode = ScrollingScrollMode.Auto, VerticalScrollBarVisibility = ScrollingScrollBarVisibility.Auto,
        };

    private void OnRootSizeChanged(object sender, SizeChangedEventArgs args) => UpdateMaximumStackHeights();

    private void UpdateMaximumStackHeights()
    {
        UpdateFunctionalMaximumHeight();
        _errorViewport.MaxHeight = DesktopToastLayout.StackMaximumHeight(_root.ActualHeight);
    }

    private void UpdateFunctionalMaximumHeight()
        => _functionalViewport.MaxHeight = DesktopToastLayout.FunctionalMaximumHeight(_root.ActualHeight, _functional.Children.Count);

    private void Remove(string key, Toast toast)
    {
        if (_messages.GetValueOrDefault(key) != toast) return;
        _messages.Remove(key);
        toast.Timer?.Stop();
        toast.Timer = null;
        toast.Card.IsHitTestVisible = false;
        foreach (var button in ((Grid)toast.Card.Child).Children.OfType<Button>())
            button.IsTabStop = false;
        toast.Leaving = true;
        Transition(toast);
    }

    private void Transition(Toast toast)
    {
        if (!_root.IsLoaded || !Application.Current.Resources.TryGetValue("DesktopMotionEnabled", out var enabled)
            || enabled is not true || toast is { Leaving: true, Progress: 0 })
        {
            _moving.Remove(toast);
            Finish(toast);
            StopIfIdle();
            return;
        }
        if (_moving.Contains(toast)) return; // 入场中关闭，从当前进度折返。
        if (_moving.Count == 0)
        {
            _lastFrame = Stopwatch.GetTimestamp();
            CompositionTarget.Rendering += OnRendering;
            DesktopPresentationPreferences.AppearanceChanged += OnAppearanceChanged;
            _layer.Unloaded += OnUnloaded;
        }
        _moving.Add(toast);
        toast.Slot.Clip = new RectangleGeometry();
        if (!toast.Error) toast.Card.RenderTransform = new TranslateTransform();
        Draw(toast);
    }

    private void OnRendering(object? sender, object args)
    {
        var now = Stopwatch.GetTimestamp();
        var step = Math.Min(32, Stopwatch.GetElapsedTime(_lastFrame, now).TotalMilliseconds);
        _lastFrame = now;
        for (var i = _moving.Count - 1; i >= 0; i--)
        {
            var toast = _moving[i];
            toast.Progress = Math.Clamp(toast.Progress + step / (toast.Leaving ? -130 : 180), 0, 1);
            if (toast.Progress is > 0 and < 1) Draw(toast);
            else
            {
                _moving.RemoveAt(i);
                Finish(toast);
            }
        }
        StopIfIdle();
    }

    private static void Draw(Toast toast)
    {
        // 外层只改变占位和裁剪，内层始终按自然高度排版。间距也随卡片一起收放。
        var t = toast.Progress;
        var amount = t * t * (3 - 2 * t);
        var height = toast.Card.ActualHeight * amount;
        toast.Slot.Height = height;
        toast.Slot.Margin = Gap(toast, amount);
        ((RectangleGeometry)toast.Slot.Clip).Rect = new(0, 0, toast.Slot.ActualWidth, height);
        if (toast.Card.RenderTransform is TranslateTransform offset)
            offset.Y = height - toast.Card.ActualHeight;
        toast.Card.Opacity = amount;
    }

    private static Thickness Gap(Toast toast, double amount)
    {
        var children = toast.Stack.Children;
        if (toast.Slot == (toast.Error ? children[0] : children[^1])) return default;
        return toast.Error ? new(0, 10 * amount, 0, 0) : new(0, 0, 0, 10 * amount);
    }

    private void Finish(Toast toast)
    {
        if (!toast.Leaving)
        {
            toast.Progress = 1;
            toast.Slot.ClearValue(FrameworkElement.HeightProperty);
            toast.Slot.Clip = null;
            toast.Slot.Margin = Gap(toast, 1);
            toast.Card.ClearValue(UIElement.RenderTransformProperty);
            toast.Card.Opacity = 1;
            if (toast.Error && toast.Card.IsLoaded && _layer.IsLoaded && toast.Stack.Children[^1] == toast.Slot)
            {
                // Loaded 时占位还没展开。等滚动区得到实际高度后再显示最新错误。
                _errorViewport.LayoutUpdated -= OnErrorExpanded;
                _errorViewport.LayoutUpdated += OnErrorExpanded;
            }
            return;
        }
        var children = toast.Stack.Children;
        children.Remove(toast.Slot);
        if (!toast.Error) UpdateFunctionalMaximumHeight();
        if (children.Count == 0)
            (toast.Error ? _errorViewport : _functionalViewport).Visibility = Visibility.Collapsed;
        else
            ((FrameworkElement)(toast.Error ? children[0] : children[^1])).Margin = default;
    }

    private void OnErrorExpanded(object? sender, object args)
    {
        _errorViewport.LayoutUpdated -= OnErrorExpanded;
        if (_errorViewport.IsLoaded) ScrollToLatestError();
    }

    private void ScrollToLatestError()
        => _errorViewport.ScrollTo(0, _errorViewport.ScrollableHeight, new ScrollingScrollOptions(ScrollingAnimationMode.Disabled));

    private void OnAppearanceChanged(object? sender, EventArgs args) => Settle();
    private void OnUnloaded(object sender, RoutedEventArgs args) => Settle();

    private void Settle()
    {
        foreach (var toast in _moving) Finish(toast);
        _moving.Clear();
        StopIfIdle();
    }

    private void StopIfIdle()
    {
        if (_moving.Count > 0) return;
        CompositionTarget.Rendering -= OnRendering;
        DesktopPresentationPreferences.AppearanceChanged -= OnAppearanceChanged;
        _layer.Unloaded -= OnUnloaded;
    }
}
