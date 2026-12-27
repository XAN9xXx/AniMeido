using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace AniMeido.App.Controls;

public sealed class DesktopChoicePopupMotion : DependencyObject
{
    private static readonly DependencyProperty OwnerProperty = DependencyProperty.RegisterAttached(
        "Owner", typeof(Control), typeof(DesktopChoicePopupMotion), new PropertyMetadata(null));

    internal static Control? OwnerOf(FrameworkElement surface) => (Control?)surface.GetValue(OwnerProperty);

    public static readonly DependencyProperty EnableProperty = DependencyProperty.RegisterAttached(
        "Enable", typeof(bool), typeof(DesktopChoicePopupMotion), new PropertyMetadata(false, OnEnableChanged));

    public static bool GetEnable(DependencyObject element) => (bool)element.GetValue(EnableProperty);
    public static void SetEnable(DependencyObject element, bool value) => element.SetValue(EnableProperty, value);

    private static void OnEnableChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not Control owner) return;
        owner.Loaded -= OnLoaded;
        if (args.NewValue is not true) return;
        owner.Loaded += OnLoaded;
        if (owner.IsLoaded) Connect(owner);
    }

    private static void OnLoaded(object sender, RoutedEventArgs args) => Connect((Control)sender);

    private static void Connect(Control owner)
    {
        var name = owner is ComboBox ? "Popup" : "SuggestionsPopup";
        if (owner.FindName(name) is not Popup { Child: FrameworkElement surface } popup
            || DesktopFlyoutMotion.GetEnable(surface)) return;

        PrepareOpening(owner, popup, surface);
        surface.SetValue(OwnerProperty, owner);
        if (owner is not ComboBox combo)
        {
            DesktopFlyoutMotion.SetEnable(surface, true);
            return;
        }

        // Uno 默认让选中行盖在输入框上；暖纸的展开箭头和选项需要同时可见。
        TranslateTransform? offset = null;
        surface.Loaded += (_, _) =>
        {
            Position();
            if (!TryRevealSelection(combo, surface)) surface.LayoutUpdated += OnFirstLayout;
        };
        surface.SizeChanged += (_, _) => Position();
        surface.Unloaded += (_, _) =>
        {
            surface.LayoutUpdated -= OnFirstLayout;
            if (offset is null) return;
            if (surface.RenderTransform == offset) surface.ClearValue(UIElement.RenderTransformProperty);
            offset.Y = 0;
        };
        // 先定好上开或下开，再把触点换算到弹层内。
        DesktopFlyoutMotion.SetEnable(surface, true);

        void OnFirstLayout(object? sender, object args)
        {
            surface.LayoutUpdated -= OnFirstLayout;
            TryRevealSelection(combo, surface);
        }

        void Position()
        {
            if (!surface.IsLoaded || surface.ActualHeight <= 0 || combo.XamlRoot is not { } root) return;
            if (Application.Current.Resources["DesktopUseSegmentedChoices"] is not true) return;
            if (surface.RenderTransform is not null && surface.RenderTransform != offset) return;
            offset ??= new TranslateTransform();
            const double gap = 4;
            var field = combo.TransformToVisual(root.Content).TransformPoint(default).Y;
            var below = field + combo.ActualHeight + gap;
            var above = field - gap - surface.ActualHeight;
            var current = surface.TransformToVisual(root.Content).TransformPoint(default).Y - offset.Y;
            // 两边都放不下时保留原生定位和选中项的滚动位置。
            var target = below + surface.ActualHeight <= root.Size.Height ? below : above >= 0 ? above : current;
            offset.Y = target - current;
            surface.RenderTransform = offset;
        }
    }

    private static void PrepareOpening(Control owner, Popup popup, FrameworkElement surface)
    {
        // Skia 在 Loaded 前就可能合成占位行或上次的选项，盖住输入框。
        // 只隐藏这次准备中的弹层，不改变后续原生定位和输入。
        var hidden = false;
        ComboBoxItem? pending = null;
        popup.RegisterPropertyChangedCallback(Popup.IsOpenProperty, (_, _) =>
        {
            if (!popup.IsOpen) { Finish(); return; }
            if (surface.IsLoaded) return;
            if (surface.Opacity == 1 && surface.ReadLocalValue(UIElement.OpacityProperty) == DependencyProperty.UnsetValue)
            {
                hidden = true;
                surface.Opacity = 0;
            }
            // 显式创建的选项已拿到焦点，但尚未挂到弹层，Esc 也就传不到列表。
            if (owner is ComboBox { SelectedItem: ComboBoxItem item })
            {
                pending = item;
                item.KeyDown += OnPendingKeyDown;
            }
        });
        surface.Loaded += (_, _) => Finish();

        void OnPendingKeyDown(object sender, KeyRoutedEventArgs args)
        {
            if (args.Key != VirtualKey.Escape || owner is not ComboBox { IsDropDownOpen: true } combo) return;
            args.Handled = true;
            combo.IsDropDownOpen = false;
        }

        void Finish()
        {
            if (pending != null) pending.KeyDown -= OnPendingKeyDown;
            pending = null;
            if (!hidden) return;
            hidden = false;
            surface.ClearValue(UIElement.OpacityProperty);
        }
    }

    private static bool TryRevealSelection(ComboBox combo, FrameworkElement surface)
    {
        if (surface is not Border { Child: ScrollViewer view } || combo.SelectedIndex < 0 || combo.Items.Count == 0)
            return true;

        // 首次 Loaded 可能只有占位行。至多等一次布局，不干预用户随后的滚动。
        if (view.ViewportHeight <= 0 || view.ScrollableHeight <= 0) return false;

        // 长下拉会保留取消前的滚动位置，当前项有时还没被创建。桌面选项等高，
        // 只在当前项不完整可见时将它移回视口。
        var row = view.ExtentHeight / combo.Items.Count;
        var top = row * combo.SelectedIndex;
        if (top < view.VerticalOffset || top + row > view.VerticalOffset + view.ViewportHeight)
        {
            var offset = Math.Clamp(top - (view.ViewportHeight - row) / 2, 0, view.ScrollableHeight);
            view.ChangeView(null, offset, null, disableAnimation: true);
        }
        return true;
    }
}
