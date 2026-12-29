using AniMeido.Plugin.Base.Views.Controls;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using VirtualKey = Windows.System.VirtualKey;

namespace AniMeido.App.Controls;

/// <summary>把当前一次操作的原点交给同窗弹层或详情页。不能用打开后的鼠标位置推断来源。</summary>
internal sealed class DesktopInvocation : DependencyObject
{
    private static readonly DependencyProperty PendingProperty = DependencyProperty.RegisterAttached(
        "Pending", typeof(DesktopInvocation), typeof(DesktopInvocation), new PropertyMetadata(null));

    private static readonly DependencyProperty PopupOwnerProperty = DependencyProperty.RegisterAttached(
        "PopupOwner", typeof(Control), typeof(DesktopInvocation), new PropertyMetadata(null));

    private readonly WeakReference<FrameworkElement> _source;
    private readonly Point _point;
    private bool _expiring;
    private static bool Enabled => Application.Current.Resources.TryGetValue("DesktopMotionEnabled", out var on) && on is true;

    private DesktopInvocation(FrameworkElement source, Point point) => (_source, _point) = (new(source), point);

    internal static void Attach(FrameworkElement host)
    {
        host.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnPress), true);
        host.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(OnRelease), true);
        host.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(OnCancel), true);
        host.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(OnRelease), true);
        host.AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnKey), true);
        host.AddHandler(UIElement.KeyUpEvent, new KeyEventHandler(OnKeyUp), true);
    }

    internal static void Detach(FrameworkElement host)
    {
        host.RemoveHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnPress));
        host.RemoveHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(OnRelease));
        host.RemoveHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(OnCancel));
        host.RemoveHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(OnRelease));
        host.RemoveHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnKey));
        host.RemoveHandler(UIElement.KeyUpEvent, new KeyEventHandler(OnKeyUp));
    }

    internal static FrameworkElement? Source(object original)
    {
        // 标签也可能带有默认的文本右键菜单。左键的归属仍是外面的筛选按钮。
        FrameworkElement? context = null;
        for (var node = original as DependencyObject; node != null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is not FrameworkElement element) continue;
            if (element is ButtonBase or ComboBox or MenuFlyoutItem or AnimeCard or ListViewItem or GridViewItem) return element;
            if (element.ContextFlyout != null) context ??= element;
        }
        return context;
    }

    private static void OnPress(object sender, PointerRoutedEventArgs args)
    {
        if (((FrameworkElement)sender).XamlRoot?.Content is not { } root) return;
        root.ClearValue(PendingProperty);
        if (Enabled && Source(args.OriginalSource) is { } source)
            root.SetValue(PendingProperty, new DesktopInvocation(source, args.GetCurrentPoint(root).Position));
    }

    private static void OnRelease(object sender, PointerRoutedEventArgs args)
    {
        if (((FrameworkElement)sender).XamlRoot?.Content is { } root && root.GetValue(PendingProperty) is DesktopInvocation origin)
            Expire(root, origin);
    }

    private static void OnCancel(object sender, PointerRoutedEventArgs args)
        => ((FrameworkElement)sender).XamlRoot?.Content?.ClearValue(PendingProperty);

    private static void OnKey(object sender, KeyRoutedEventArgs args)
    {
        if (((FrameworkElement)sender).XamlRoot?.Content is not { } root) return;
        root.ClearValue(PendingProperty);
        if (!Enabled || args.Key is not (VirtualKey.Space or VirtualKey.Enter or VirtualKey.Application or VirtualKey.F4)
            || Source(args.OriginalSource) is not { } source) return;
        var origin = new DesktopInvocation(source, Center(source, root));
        root.SetValue(PendingProperty, origin);
        // 空格在松手时才触发。按住几帧后仍应以焦点为中心。
        if (args.Key != VirtualKey.Space) Expire(root, origin);
    }

    private static void OnKeyUp(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Space && ((FrameworkElement)sender).XamlRoot?.Content is { } root
            && root.GetValue(PendingProperty) is DesktopInvocation origin)
            Expire(root, origin);
    }

    private static void Expire(UIElement root, DesktopInvocation origin)
    {
        if (origin._expiring) return;
        origin._expiring = true;
        // 给这次 Click 排入的弹层一次加载机会，不能把旧坐标借给下一次后台提示。
        root.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (root.GetValue(PendingProperty) == origin) root.ClearValue(PendingProperty);
        });
    }

    private static Point Center(FrameworkElement source, UIElement root)
        => source.TransformToVisual(root).TransformPoint(new Point(source.ActualWidth / 2, source.ActualHeight / 2));

    // 独立弹层不在输入控件的可视树里。来自别处的触点不能作为它的展开原点。
    internal static void SetPopupOwner(FrameworkElement presenter, Control owner)
        => presenter.SetValue(PopupOwnerProperty, owner);

    internal static Point? Take(FrameworkElement presenter, Control? owner = null)
    {
        if (presenter.XamlRoot?.Content is not { } root) return null;
        owner ??= (Control?)presenter.GetValue(PopupOwnerProperty);
        if (TakeContact(presenter) is { } contact && (owner == null || owner == contact.Source)) return contact.Point;
        return owner == null ? null : Center(owner, root);
    }

    internal static (FrameworkElement Source, Point Point)? TakeContact(FrameworkElement host)
    {
        if (host.XamlRoot?.Content is not { } root) return null;
        var origin = root.GetValue(PendingProperty) as DesktopInvocation;
        root.ClearValue(PendingProperty);
        return origin != null && origin._source.TryGetTarget(out var source) ? (source, origin._point) : null;
    }
}
