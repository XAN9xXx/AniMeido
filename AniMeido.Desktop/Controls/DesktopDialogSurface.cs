using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.Views.Controls;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System.Diagnostics;
using System.Numerics;
using Windows.Foundation;
using VirtualKey = Windows.System.VirtualKey;

namespace AniMeido.App.Controls;

/// <summary>只移动模板中的正文，遮罩和正文共用当前弹窗的淡入淡出。</summary>
public sealed class DesktopDialogSurface : Border
{
    private ContentDialog? _dialog;
    private UIElement? _layer;
    private ContentDialogButtonClickEventArgs? _dismiss;
    private ContentDialogClosingEventArgs? _closing;
    private ContentDialogClosingDeferral? _deferral;
    private DispatcherQueueTimer? _timer;
    private long _start;
    private double _from, _duration, _elapsed;
    private string? _style;
    private Point? _origin;
    private Vector2 _travel;

    public DesktopDialogSurface()
    {
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        // 对话框在 KeyDown 就取消，数字框却到 KeyUp 才还原编辑值。按住期间一直留在子层。
        KeyDown += (_, args) =>
        {
            if (ActiveSpinner(args) != null) args.Handled = true;
        };
        AddHandler(KeyUpEvent, new KeyEventHandler((_, args) =>
        {
            if (ActiveSpinner(args) is { } spinner) spinner.IsOpen = false;
        }), handledEventsToo: true);
    }

    private Popup? ActiveSpinner(KeyRoutedEventArgs args)
    {
        if (args.Key != VirtualKey.Escape) return null;
        for (var node = args.OriginalSource as DependencyObject; node != null && node != this; node = VisualTreeHelper.GetParent(node))
            if (node is NumberBox { SpinButtonPlacementMode: NumberBoxSpinButtonPlacementMode.Compact } number)
                return number.FindName("UpDownPopup") is Popup { IsOpen: true } popup ? popup : null;
        return null;
    }

    private static bool MotionEnabled => Application.Current.Resources.TryGetValue("DesktopMotionEnabled", out var value)
        && value is true;

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        var parent = VisualTreeHelper.GetParent(this);
        while (parent != null && parent is not ContentDialog) parent = VisualTreeHelper.GetParent(parent);
        if (parent is not ContentDialog dialog) return;
        _dialog = dialog;
        _layer = FindLayer(dialog) ?? this;
        var click = DesktopInvocation.Take(this);
        _origin = DesktopDialogAnchor.Take(dialog) ?? click;
        DesktopInvocation.Attach(this);
        dialog.CloseButtonClick += OnDismiss;
        dialog.Closing += OnClosing;
        if (MotionEnabled)
        {
            if (_origin != null) LayoutUpdated += OnPlaced;
            Start();
        }
    }

    private void OnPlaced(object? sender, object args)
    {
        if (_origin is not { } point || ActualWidth <= 0 || ActualHeight <= 0 || XamlRoot?.Content is not { } root) return;
        LayoutUpdated -= OnPlaced;
        // 模板以正文中心缩放。用最终排版的中心，而非窗口中心，兼顾编辑器和窄窗。
        var center = TransformToVisual(root).TransformPoint(new Point(ActualWidth / 2, ActualHeight / 2));
        var distance = new Vector2((float)(point.X - center.X), (float)(point.Y - center.Y));
        var limit = _style switch { "Paper" => 21, "Fluent10" => 10, _ => 16 };
        _travel = distance * Math.Min(.1f, limit / Math.Max(1, distance.Length()));
        if (_timer != null) Apply(_layer!.Opacity);
    }

    private static UIElement? FindLayer(ContentDialog dialog)
    {
        // Uno 的 GetParent 跳过了画遮罩的独占面板，返回所有弹窗共用的根。不能淡出整棵树。
        var root = VisualTreeHelper.GetParent(dialog);
        if (root == null) return null;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (VisualTreeHelper.GetChild(root, i) is Panel { Children.Count: 1 } panel && panel.Children[0] == dialog)
                return panel;
        return null;
    }

    private void OnDismiss(ContentDialog sender, ContentDialogButtonClickEventArgs args) => _dismiss = args;

    private void OnClosing(ContentDialog sender, ContentDialogClosingEventArgs args)
    {
        // 只延迟用户点关闭或按 Esc。确认结果要立即交给保存逻辑，页面或窗口卸载的 Hide 也不能等。
        var dismiss = _dismiss;
        _dismiss = null;
        if (dismiss is not { Cancel: false } || args.Result != ContentDialogResult.None || args.Cancel
            || _deferral != null || !MotionEnabled) return;
        _closing = args;
        _deferral = args.GetDeferral();
        Start();
    }

    private void Start()
    {
        Application.Current.Resources.TryGetValue("DesktopSectionMotionStyle", out var style);
        _style = style as string;
        _from = _closing == null ? .06 : _layer!.Opacity;
        _duration = _closing == null ? (_style == "Paper" ? 185 : 165) : Math.Max(35, 110 * _from);
        _elapsed = 0;
        _start = Stopwatch.GetTimestamp();
        RenderTransform ??= new CompositeTransform();
        Apply(_from);
        if (_timer != null) return;
        // 最小化时可能停绘，也必须按时归还关闭 deferral。
        _timer = DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(16);
        _timer.Tick += OnTick;
        DesktopPresentationPreferences.AppearanceChanged += OnAppearanceChanged;
        _timer.Start();
    }

    private void OnTick(DispatcherQueueTimer sender, object args)
    {
        if (sender != _timer) return;
        var now = Stopwatch.GetTimestamp();
        // 首次弹出要同时构造编辑器。一次慢布局不能耗尽整个入场。
        _elapsed += Math.Min(32, Stopwatch.GetElapsedTime(_start, now).TotalMilliseconds);
        _start = now;
        var t = _elapsed / _duration;
        if (t >= 1 || _closing?.Cancel == true)
        {
            Finish();
            return;
        }

        var eased = t * t * (3 - 2 * t);
        Apply(_closing == null ? _from + (1 - _from) * eased : _from * (1 - eased));
    }

    private void Apply(double progress)
    {
        _layer!.Opacity = progress;
        var pose = (CompositeTransform)RenderTransform;
        if (_origin != null)
        {
            // 取消时沿同一条短路径退回；不借用关闭按钮或最新指针的位置。
            var remaining = 1 - progress;
            pose.TranslateX = _travel.X * remaining;
            pose.TranslateY = _travel.Y * remaining;
            pose.ScaleX = pose.ScaleY = 1 - remaining * (_style switch { "Paper" => .042, "Fluent10" => .026, _ => .034 });
            return;
        }
        pose.TranslateX = _style == "Paper" ? 14 * (1 - progress) : 0;
        pose.TranslateY = _style == "Fluent11" ? 12 * (1 - progress) : 0;
        pose.ScaleX = pose.ScaleY = _style == "Fluent10" ? 1 - .035 * (1 - progress) : 1;
    }

    private void OnAppearanceChanged(object? sender, EventArgs args) => Finish();

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (_dialog != null)
        {
            DesktopInvocation.Detach(this);
            _dialog.CloseButtonClick -= OnDismiss;
            _dialog.Closing -= OnClosing;
        }
        _dismiss = null;
        Finish();
        _origin = null;
        _travel = default;
        _dialog = null;
        _layer = null;
    }

    private void Finish()
    {
        LayoutUpdated -= OnPlaced;
        if (_timer == null) return;
        _timer.Stop();
        _timer.Tick -= OnTick;
        _timer = null;
        DesktopPresentationPreferences.AppearanceChanged -= OnAppearanceChanged;
        _layer!.ClearValue(OpacityProperty);
        ClearValue(RenderTransformProperty);
        var pending = _deferral;
        _closing = null;
        _deferral = null;
        pending?.Complete();
    }
}
