using AniMeido.Plugin.Base.Services;
using AniMeido.Plugin.Base.ViewModels;
using AniMeido.Plugin.Base.Views.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Collections.Specialized;
using System.Diagnostics;

namespace AniMeido.Plugin.Base.Views;

public sealed partial class ManagementPage
{
    private const double ArrivalOpacity = .12;
    private readonly HashSet<MineEntry> _arriving = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<FrameworkElement, (MineEntry Entry, long Start, Border? Backdrop)> _fadingCards = [];

    private void OnCardsChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (InitialPosters.Visibility == Visibility.Visible) UpdateInitialPosters();
        if (args.Action != NotifyCollectionChangedAction.Replace ||
            args.OldItems?[0] is not MineEntry { IsPending: true } old ||
            args.NewItems?[0] is not MineEntry { CanOpen: true } next || old.Anime.ID != next.Anime.ID ||
            Application.Current.Resources["DesktopMotionEnabled"] is not true) return;

        // 只记录空位变成实卡的这一轮。生成过的卡片滚回视口、切布局、更新标记时不重播。
        if (_arriving.Count == 0)
        {
            SectionBody.LayoutUpdated += OnCardsArranged;
            SectionBody.InvalidateArrange();
        }
        _arriving.Add(next);
    }

    private void OnCardsArranged(object? sender, object args)
    {
        SectionBody.LayoutUpdated -= OnCardsArranged;
        ListViewBase view = GridSelected ? MineGrid : MineList;
        if (view.ItemsPanelRoot is { } panel && Application.Current.Resources["DesktopMotionEnabled"] is true)
        {
            void FadeIn(FrameworkElement target, MineEntry entry, Border? backdrop = null)
            {
                if (_fadingCards.Count == 0)
                {
                    CompositionTarget.Rendering += OnCardFrame;
                    DesktopPresentationPreferences.AppearanceChanged += OnArrivalThemeChanged;
                }
                if (backdrop != null) backdrop.Visibility = Visibility.Visible;
                target.Opacity = ArrivalOpacity;
                _fadingCards[target] = (entry, 0, backdrop);
            }

            foreach (var item in panel.Children.OfType<ContentControl>())
            {
                if (item.Content is not MineEntry entry || !_arriving.Contains(entry)
                    || item.ContentTemplateRoot is not FrameworkElement root) continue;
                if (view == MineGrid)
                {
                    // 空位已被实卡替换，本地图片还要几帧才能解码。淡入时接住原来的底色。
                    if (root is Grid slot && slot.Children.OfType<AnimeCard>().FirstOrDefault() is { } poster)
                        FadeIn(poster, entry, root.FindName("ArrivalBackdrop") as Border);
                }
                else
                {
                    // 行底色、边框和原本已有的状态不参与淡入，否则深色主题会先闪黑。
                    if (root.FindName("RowCover") is Image cover) FadeIn(cover, entry);
                    if (root.FindName("RowCaption") is StackPanel caption) FadeIn(caption, entry);
                }
            }
        }
        _arriving.Clear();
    }

    private void OnCardFrame(object? sender, object args)
    {
        var now = Stopwatch.GetTimestamp();
        foreach (var (root, (entry, start, backdrop)) in _fadingCards)
        {
            // 首批卡片可能还在挂载，不让这段时间吃掉淡入。
            if (start == 0)
            {
                _fadingCards[root] = (entry, now, backdrop);
                continue;
            }
            var t = Stopwatch.GetElapsedTime(start, now).TotalMilliseconds / 175;
            if (t >= 1 || !root.IsLoaded || !ReferenceEquals(root.DataContext, entry))
            {
                EndArrival(root, backdrop);
                _fadingCards.Remove(root);
            }
            else root.Opacity = ArrivalOpacity + (1 - ArrivalOpacity) * t * t * (3 - 2 * t);
        }
        if (_fadingCards.Count == 0) StopCardArrivals();
    }

    private void OnArrivalThemeChanged(object? sender, EventArgs args) => StopCardArrivals();

    private static void EndArrival(FrameworkElement target, Border? backdrop)
    {
        target.ClearValue(OpacityProperty);
        if (backdrop != null) backdrop.Visibility = Visibility.Collapsed;
    }

    private void StopCardArrivals()
    {
        SectionBody.LayoutUpdated -= OnCardsArranged;
        CompositionTarget.Rendering -= OnCardFrame;
        DesktopPresentationPreferences.AppearanceChanged -= OnArrivalThemeChanged;
        foreach (var (root, state) in _fadingCards) EndArrival(root, state.Backdrop);
        _fadingCards.Clear();
        _arriving.Clear();
    }
}
