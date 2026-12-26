using AniMeido.Contracts.DragDrop;
using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Views.Controls;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;
using System.Numerics;

namespace AniMeido.Plugin.Base.Services
{
    /// <summary>
    /// 拖放标记服务：管理 Zone 构建、标记状态路由与标准拖放协调。
    ///
    /// == 拖拽系统说明 ==
    ///
    /// [数据事实]
    ///   AnimeCardDragPayload — 跨窗口/跨区域的统一拖拽数据格式。
    ///   所有拖拽事件的数据来源均为 AnimeCardDragPayload JSON（StandardDataFormats.Text）。
    ///
    /// [Drag Source]
    ///   AnimeCard 本体标准拖拽（CanDrag=True, OnBodyDragStarting）— 唯一入口。
    ///
    /// [主窗口拖拽接收]
    ///   AnimeCardDropHost (Shell 级 fallback) → DragDropService.HandleStandardDragOver/DropAsync
    ///   → BuildAndShowZones → zone DragOver/Drop 事件 → TrackingService.SetStatusAsync
    /// </summary>
    public sealed class DragDropService
    {
        // 高频拖拽日志开关——Debug 模式下关闭以避免卡顿
        private const bool VerboseDragLog = false;

        private readonly TrackingService _tracking;
        private readonly PersonalFeatureStateStore _featureState;
        private readonly ILogger<DragDropService> _logger;

        private List<DragZoneConfig> _dragZones = DragZoneConfig.GetDefaults();
        private Task _zonesReady = Task.CompletedTask;
        private int _zoneRequest;
        private DragTarget[]? _targets;
        private CatalogDragPreview? _preview;
        private readonly Dictionary<string, ZoneVisual> _overlayZones = new();

        private UIElement? _standardPageRoot;
        private Panel? _standardOverlay;
        private DragAction[] _standardExcludeActions = Array.Empty<DragAction>();
        private string? _standardCurrentZoneId;

        private static readonly DependencyProperty DragHostProperty = DependencyProperty.RegisterAttached(
            "DragHost", typeof(DragDropService), typeof(DragDropService), new PropertyMetadata(null));
        private FrameworkElement? _source;
        private long? _sourceChange;
        private UIElement? _inputRoot;
        private DragStartingEventArgs? _starting;
        private DataPackageView? _currentData;
        private WeakReference<DataPackageView>? _endedData;
        private TaskCompletionSource? _released;
        internal bool HasDeferredRefresh => _released != null;

        public DragDropService(
            TrackingService tracking,
            PersonalFeatureStateStore featureState,
            ILogger<DragDropService> logger)
        {
            _tracking = tracking;
            _featureState = featureState;
            _logger = logger;
        }

        public Task ReloadConfigAsync() => _zonesReady = LoadPageZonesAsync(++_zoneRequest);

        private async Task LoadPageZonesAsync(int request)
        {
            try
            {
                var zones = await _featureState.LoadDragZoneConfigAsync();
                if (request == _zoneRequest) _dragZones = zones;
            }
#pragma warning disable CA1031 // 沿用上次可用的区域，设置读取失败不影响作品列表。
            catch (Exception error) { _logger.LogWarning(error, "暂时无法更新拖放标记区域。"); }
#pragma warning restore CA1031
        }

        public void BuildAndShowZones(UIElement overlay, params DragAction[] excludeActions)
        {
            _preview?.Stop();
            ClearZonesFrom(overlay);
            if (overlay is not Canvas { ActualWidth: > 0, ActualHeight: > 0 } canvas) return;

            var width = canvas.ActualWidth;
            var height = canvas.ActualHeight;
            _targets = _dragZones.Where(c => c.Action != DragAction.None && !excludeActions.Contains(c.Action))
                .Select(c => new DragTarget(c.Id, c.Action, new Rect(width * c.XPercent, height * c.YPercent,
                    width * c.WidthPercent, height * c.HeightPercent))).ToArray();

            // 只为本页发起的拖动接管海报。外部拖放仍用标准提示。
            if (_source is AnimeCard card && ActiveHost?.Feedback is { } feedback)
            {
                _preview = new CatalogDragPreview(feedback, card, _targets, () => _preview = null);
                return;
            }

            foreach (var config in _targets)
            {
                var label = new TextBlock
                {
                    Text = GetActionLabel(config.Action),
                    FontSize = 16,
                    FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                    Foreground = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255)),
                };

                // 提示文字：拖放时才显示（如"释放以标记为追番"）
                var hint = new TextBlock
                {
                    Text = GetActionHint(config.Action),
                    FontSize = 12,
                    Foreground = new SolidColorBrush(Color.FromArgb(200, 220, 210, 240)),
                    Visibility = Visibility.Collapsed,
                    Margin = new Thickness(0, 4, 0, 0),
                };

                var innerStack = new StackPanel
                {
                    Spacing = 0,
                    Children = { label, hint },
                };

                var inner = new Border
                {
                    Child = innerStack,
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(18, 14, 18, 14),
                    Background = new SolidColorBrush(Color.FromArgb(160, 0x44, 0x88, 0xFF)),
                    Opacity = 0.75,
                };

                var zone = new Border
                {
                    Child = inner,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                    Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)),
                    AllowDrop = true,
                    Tag = config.Id,
                };

#pragma warning disable CA1031 // zone 内异常不应影响拖放流程
                zone.DragOver += (s, args) =>
                {
                    if (args.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text))
                    {
                        args.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
                    }
                    else
                    {
                        args.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.None;
                    }
                };
                zone.DragLeave += (s, args) =>
                {
                    // hover 视觉由 HandleStandardDragOver 统一管理
                };
                zone.Drop += async (s, args) =>
                {
                    await HandleStandardDropAsync(args, overlay);
                };
#pragma warning restore CA1031

                zone.Width = config.Bounds.Width;
                zone.Height = config.Bounds.Height;
                Canvas.SetLeft(zone, config.Bounds.X);
                Canvas.SetTop(zone, config.Bounds.Y);
                canvas.Children.Add(zone);
                _overlayZones[config.Id] = new ZoneVisual(zone, inner, hint);
            }
        }

        /// <summary>
        /// 当移除 zone 时调用（服务不再管理 overlay 的孩子，由页面清理）。
        /// </summary>
        public void ClearZonesFrom(UIElement overlay)
        {
            _targets = null;
            foreach (var kv in _overlayZones)
            {
                if (overlay is Panel p) p.Children.Remove(kv.Value.Root);
            }
            _overlayZones.Clear();
        }

        public static AnimeTrackingStatus DragActionToStatus(DragAction action) => action switch
        {
            DragAction.Watching => AnimeTrackingStatus.Watching,
            DragAction.PlanToWatch => AnimeTrackingStatus.PlanToWatch,
            DragAction.NotInterested => AnimeTrackingStatus.NotInterested,
            DragAction.Following => AnimeTrackingStatus.Following,
            DragAction.Completed => AnimeTrackingStatus.Completed,
            DragAction.Dropped => AnimeTrackingStatus.Dropped,
            DragAction.Blocked => AnimeTrackingStatus.Blocked,
            _ => AnimeTrackingStatus.None
        };

        public static string GetActionLabel(DragAction action) => action switch
        {
            DragAction.Watching => "追番",
            DragAction.PlanToWatch => "补番",
            DragAction.NotInterested => "不感兴趣",
            DragAction.Following => "关注",
            DragAction.Completed => "已看完",
            DragAction.Dropped => "已弃番",
            DragAction.Blocked => "屏蔽",
            _ => "禁用"
        };

        /// <summary>
        /// 获取拖放提示文字（用于 DropZone 悬停时的第二行提示）。
        /// 纯视觉提示，不参与业务逻辑。
        /// </summary>
        public static string GetActionHint(DragAction action) => action switch
        {
            DragAction.Watching => "释放以标记为追番",
            DragAction.PlanToWatch => "释放以标记为补番",
            DragAction.NotInterested => "释放以设为不感兴趣",
            DragAction.Following => "释放以加入关注",
            DragAction.Completed => "释放以标记为已看完",
            DragAction.Dropped => "释放以标记为已弃番",
            DragAction.Blocked => "释放以加入屏蔽",
            _ => "释放至此区域"
        };

        public static void HandleZoneDragOver(object sender, DragEventArgs e)
        {
            e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
            if (sender is Border zone && zone.Tag is string id)
            {
                // Zone 的可视反馈由页面自己的事件来处理
            }
        }

        /// <summary>
        /// 供 AnimeCardDropHost 调用的外部 Drop 路由。
        /// 根据坐标判断是否命中有效 Zone，命中则执行业务逻辑。
        /// </summary>
        /// <param name="dropPoint">相对于 overlay 的坐标。</param>
        /// <returns>是否命中有效 Zone 并执行业务。</returns>
        public async Task<bool> HandleExternalDrop(Point dropPoint, AnimeCardDragPayload payload)
        {
            System.Diagnostics.Debug.WriteLine($"[DragDropService] HandleExternalDrop called: pos=({dropPoint.X:F0},{dropPoint.Y:F0}), payload={payload.AnimeId}");

            var owner = _standardPageRoot;
            var result = await HandleDropAsync(
                () => MarkAsync(payload, TargetAt(dropPoint)),
                message => ShowDropFailureAsync(owner, message));
            if (!result)
                System.Diagnostics.Debug.WriteLine("[DragDropService] HandleExternalDrop no valid target, ignored");
            return result;
        }

        /// <summary>
        /// 设置当前页面的标准拖放上下文。页面在 Loaded 时调用。
        /// </summary>
        public void SetActiveDropContext(UIElement pageRoot, Panel overlay, params DragAction[] excludeActions)
        {
            if (_standardOverlay != null) CancelStandardDrag();
            _standardPageRoot = pageRoot;
            _standardOverlay = overlay;
            _standardExcludeActions = excludeActions ?? Array.Empty<DragAction>();

            System.Diagnostics.Debug.WriteLine($"[DragDropService] ActiveDropContext set: page={pageRoot.GetType().Name}, overlay={overlay.Name}");
        }

        /// <summary>
        /// 清理当前页面的标准拖放上下文。页面在 Unloaded 时调用。
        /// </summary>
        public void ClearActiveDropContext(UIElement pageRoot)
        {
            if (!ReferenceEquals(_standardPageRoot, pageRoot))
                return;

            CancelStandardDrag();
            _standardPageRoot = null;
            _standardOverlay = null;
            _standardExcludeActions = Array.Empty<DragAction>();
            System.Diagnostics.Debug.WriteLine("[DragDropService] ActiveDropContext cleared");
        }

        // DragStarting 和 DropCompleted 不冒泡，只接管当前页内发起的卡片拖动。
        internal static Task TrackCardDrag(FrameworkElement source, DragStartingEventArgs args)
        {
            for (DependencyObject? node = source; node != null; node = VisualTreeHelper.GetParent(node))
            {
                if (node.GetValue(DragHostProperty) is not DragDropService service) continue;
                if (!ReferenceEquals(node, service._standardPageRoot)) break;
                service.WatchSource(source, args);
                return service._zonesReady;
            }
            return Task.CompletedTask;
        }

        internal bool IsDraggingFrom(Panel overlay) => _source is AnimeCard && _standardOverlay == overlay;

        private void WatchSource(FrameworkElement source, DragStartingEventArgs args)
        {
            if (source.XamlRoot?.Content is not { } root) return;
            if (_source != null || _preview != null) CancelStandardDrag();
            _starting = args;
            _source = source;
            _inputRoot = root;
            source.DropCompleted += OnSourceCompleted;
            source.Unloaded += OnSourceUnloaded;
            root.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(OnSourceReleased), true);
            root.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(OnSourceReleased), true);
            root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnDragKeyDown), true);

            // Uno 在拖动中换接收元素时会跳过一次 DragOver。首个落点就使用同一块透明画布，
            // 否则只移动两次便松手时，第二个位置既没有反馈，也收不到 Drop。
            if (source is AnimeCard { Anime.ID: var id } card && ActiveHost is { Feedback: not null, Overlay: { } canvas })
            {
                // 虚拟列表可直接给原控件换作品，不一定触发 Unloaded。
                _sourceChange = card.RegisterPropertyChangedCallback(AnimeCard.AnimeProperty, (_, _) =>
                {
                    if (card.Anime?.ID != id) CancelStandardDrag();
                });
                canvas.Visibility = Visibility.Visible;
                canvas.UpdateLayout();
            }
        }

        private void OnSourceReleased(object sender, PointerRoutedEventArgs args)
        {
            // 制作拖拽图的 deferral 尚未完成时松手，Uno 不再派发 Drop；不能等迟到的 DragOver 建遮罩。
            if (_starting != null) CancelStandardDrag();
        }

        private void OnDragKeyDown(object sender, KeyRoutedEventArgs args)
        {
            if (args.Key != VirtualKey.Escape) return;
            args.Handled = true;
            ReturnToSource();
        }

        private void OnSourceUnloaded(object sender, RoutedEventArgs args) => CancelStandardDrag();

        private void OnSourceCompleted(UIElement sender, DropCompletedEventArgs args) => ReturnToSource();

        private void StopWatchingSource()
        {
            if (_starting != null) _starting.Cancel = true;
            if (_currentData != null) _endedData = new(_currentData);
            _starting = null;
            _currentData = null;
            if (_source != null && _inputRoot != null)
            {
                if (_sourceChange is { } token)
                {
                    _source.UnregisterPropertyChangedCallback(AnimeCard.AnimeProperty, token);
                    _sourceChange = null;
                }
                _source.DropCompleted -= OnSourceCompleted;
                _source.Unloaded -= OnSourceUnloaded;
                _inputRoot.RemoveHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(OnSourceReleased));
                _inputRoot.RemoveHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(OnSourceReleased));
                _inputRoot.RemoveHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnDragKeyDown));
                _source = null;
                _inputRoot = null;
                _released?.TrySetResult();
                _released = null;
            }
        }

        private bool HasEnded(DragEventArgs args)
            => _endedData?.TryGetTarget(out var data) == true && ReferenceEquals(data, args.DataView);

        /// <summary>
        /// 处理标准拖拽的 DragOver。由 AnimeCardDropHost 或页面调用。
        /// 根据坐标构建/显示 DropZone、管理高亮、更新 DragVisual 位置和 Zone 提示文字。
        /// </summary>
        /// <param name="e">DragEventArgs，用于 GetPosition 获取 overlay 坐标。</param>
        public void HandleStandardDragOver(DragEventArgs e, UIElement? _)
        {
            if (HasEnded(e)) return;
            _starting = null;
            if (_source != null) _currentData = e.DataView;
            if (_standardOverlay != null && _targets == null)
            {
                if (_standardOverlay.Visibility != Visibility.Visible)
                {
                    _standardOverlay.Visibility = Visibility.Visible;
                    _standardOverlay.UpdateLayout();
                }
                BuildAndShowZones(_standardOverlay, _standardExcludeActions);
            }

            if (_standardOverlay == null || _targets == null) return;
            var overlayPt = e.GetPosition(_standardOverlay);
            var target = TargetAt(overlayPt);
            e.DragUIOverride.IsContentVisible = _preview == null;
            e.DragUIOverride.IsCaptionVisible = false;
            e.DragUIOverride.IsGlyphVisible = false;

            if (_preview != null)
            {
                _standardCurrentZoneId = target?.Id;
                _preview.Move(overlayPt, target);
                return;
            }

            var hitZoneId = target?.Id;

            if (hitZoneId != null)
            {
                if (hitZoneId != _standardCurrentZoneId)
                {
                    if (_standardCurrentZoneId != null && _overlayZones.TryGetValue(_standardCurrentZoneId, out var oldZone))
                        UnhighlightZone(oldZone);

                    if (_overlayZones.TryGetValue(hitZoneId, out var newZone))
                    {
                        HighlightZone(newZone);
                    }

                    ShowTailPreview(hitZoneId, overlayPt);
                    _standardCurrentZoneId = hitZoneId;
                }
                else
                {
                    UpdateTailPreviewPosition(overlayPt);
                }
            }
            else
            {
                if (_standardCurrentZoneId != null
                    && _overlayZones.TryGetValue(_standardCurrentZoneId, out var oldZone))
                {
                    UnhighlightZone(oldZone);
                }

                HideTailPreview();
                _standardCurrentZoneId = null;
            }
        }

        public Task<bool> HandleStandardDropAsync(DragEventArgs e, UIElement? fallbackOwner)
        {
            if (HasEnded(e)) return Task.FromResult(false);
            // 本页的 Drop 可能还在异步保存；仅未交给本页处理的操作由源端完成事件收尾。
            if (ReferenceEquals(_currentData, e.DataView)) StopWatchingSource();
            var owner = _standardPageRoot ?? fallbackOwner;
            return HandleDropAsync(
                () => HandleStandardDropCoreAsync(e),
                message => ShowDropFailureAsync(owner, message));
        }

        private async Task<bool> HandleStandardDropCoreAsync(DragEventArgs e)
        {
            var host = ActiveHost;
            var targets = _targets;
            var preview = _preview;
            var saved = DragAction.None;
            try
            {
                if (targets == null || _standardOverlay == null || !e.DataView.Contains(StandardDataFormats.Text))
                    return false;

                // 松手的坐标可能比最后一次 DragOver 更新。先确定落点，再读数据和保存。
                var point = e.GetPosition(_standardOverlay);
                var target = TargetAt(point);
                if (target == null) return false;
                if (preview != null)
                {
                    preview.Release(point, target);
                    _standardOverlay.Visibility = Visibility.Collapsed;
                }

                var text = await e.DataView.GetTextAsync();
                if (targets != _targets || string.IsNullOrEmpty(text)
                    || AnimeCardDragPayloadSerializer.Deserialize(text) is not { } payload) return false;
                if (await MarkAsync(payload, target)) saved = target.Action;
                return saved != DragAction.None;
            }
            finally
            {
                // 写入可能跨过切页或下一次拖动。旧任务不能收走新拖动的反馈。
                if (targets == _targets)
                {
                    ClearDragInput();
                    preview?.Finish(saved != DragAction.None);
                }

                if (saved != DragAction.None && host?.Feedback is { } feedback)
                    _ = RefreshAfterMarkAsync(host, feedback, saved);
            }
        }

        private async Task RefreshAfterMarkAsync(DragHost host, CatalogDragFeedback feedback, DragAction action)
        {
            // 刷新搜索结果或屏蔽列表可能卸载正在拖的卡片。只等手势结束，不等回收动画。
            while (!feedback.RefreshWhileDragging && _source != null && ReferenceEquals(ActiveHost, host))
                await (_released ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
            if (!_pageDragHosts.Contains(host)) return;
            try { await feedback.Marked(action); }
#pragma warning disable CA1031 // 标记已经保存，刷新失败不能再报告为写入失败。
            catch (Exception error) { _logger.LogWarning(error, "标记已保存，列表状态暂时未刷新。"); }
#pragma warning restore CA1031
        }

        private async Task<bool> MarkAsync(AnimeCardDragPayload payload, DragTarget? target)
        {
            if (target == null) return false;
            var status = DragActionToStatus(target.Action);
            if (status == AnimeTrackingStatus.None) return false;
            await _tracking.SetStatusAsync(payload.AnimeId, status);
            return true;
        }

        private DragTarget? TargetAt(Point pointer)
        {
            // 新建的区域还没经过布局，首个 DragOver 就可能已到落点。预览与松手都用本轮配置的矩形。
            if (_targets == null) return null;
            foreach (var target in _targets)
                if (target.Bounds.Contains(pointer)) return target;
            return null;
        }

        /// <summary>高亮 DropZone（不改变尺寸）。</summary>
        private static void HighlightZone(ZoneVisual zone)
        {
            zone.Inner.Background = new SolidColorBrush(Color.FromArgb(240, 0x77, 0xBB, 0xFF));
            zone.Inner.Opacity = 1.0;
            zone.HintText.Visibility = Visibility.Visible;
        }

        private static void UnhighlightZone(ZoneVisual zone)
        {
            zone.Inner.Background = new SolidColorBrush(Color.FromArgb(160, 0x44, 0x88, 0xFF));
            zone.Inner.Opacity = 0.75;
            zone.HintText.Visibility = Visibility.Collapsed;
        }

        // 展开尾条（进入 DropZone 时从标准圆形 DragToken 后方伸出）
        private FrameworkElement? _dragTokenTailPreview;
        private string? _dragTokenTailZoneId;
        private bool _dragTokenTailExpanded;
        private Border? _dragTokenTailPill;
        private TextBlock? _dragTokenTailHintLabel;

        private Visual? _dragTokenTailRootVisual;   // Offset 跟随光标
        private Visual? _dragTokenTailPillVisual;   // Scale.X + Opacity 展开
        private Visual? _dragTokenTailHintVisual;   // Opacity 展开

        private const double TailExpandedWidth = 230;
        private const double TailHeight = 52;
        private const double DragTokenRadius = 36;
        private const double TailStartOverlap = 4;
        private const double TailVerticalOffset = 26;

        private void EnsureTailPreviewCreated(Canvas canvas, string hintText)
        {
            if (_dragTokenTailPreview != null)
                return;

            _dragTokenTailHintLabel = new TextBlock
            {
                Text = hintText,
                FontSize = 15,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255)),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
                Opacity = 0,
            };

            _dragTokenTailPill = new Border
            {
                Child = _dragTokenTailHintLabel,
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

            var root = new Grid
            {
                Width = TailExpandedWidth,
                Height = TailHeight,
                IsHitTestVisible = false,
                Children = { _dragTokenTailPill },
            };

            Canvas.SetLeft(root, 0);
            Canvas.SetTop(root, 0);
            Canvas.SetZIndex(root, 9999);
            canvas.Children.Add(root);
            _dragTokenTailPreview = root;
            DesktopPresentationPreferences.AppearanceChanged += OnTailAppearanceChanged;

            _dragTokenTailRootVisual = ElementCompositionPreview.GetElementVisual(root);
            _dragTokenTailRootVisual.Offset = Vector3.Zero;

            _dragTokenTailPillVisual = ElementCompositionPreview.GetElementVisual(_dragTokenTailPill);
            _dragTokenTailPillVisual.CenterPoint = new Vector3(0f, (float)TailHeight / 2f, 0f);
            _dragTokenTailPillVisual.Scale = new Vector3(0f, 1f, 1f);
            _dragTokenTailPillVisual.Opacity = 0f;

            _dragTokenTailHintVisual = ElementCompositionPreview.GetElementVisual(_dragTokenTailHintLabel);
            _dragTokenTailHintVisual.Opacity = 0f;

            _dragTokenTailExpanded = false;
        }

        /// <summary>使用 Composition Visual.Offset 立即更新尾条位置。</summary>
        private void UpdateTailPreviewPosition(Point overlayPointerPos)
        {
            if (_dragTokenTailRootVisual == null || _dragTokenTailPillVisual == null || _dragTokenTailPill == null
                || _dragTokenTailHintLabel == null
                || _standardOverlay is not { ActualWidth: > 0, ActualHeight: > 0 } overlay) return;

            // 在右半边朝左展开，文字留在圆形拖拽图之外，不能只把整条平移回窗口内。
            var leftward = overlayPointerPos.X > overlay.ActualWidth / 2;
            if (leftward != (_dragTokenTailHintLabel.HorizontalAlignment == HorizontalAlignment.Right))
            {
                _dragTokenTailHintLabel.HorizontalAlignment = leftward ? HorizontalAlignment.Right : HorizontalAlignment.Left;
                _dragTokenTailPill.Padding = leftward ? new Thickness(18, 0, 76, 0) : new Thickness(76, 0, 18, 0);
                _dragTokenTailPillVisual.CenterPoint = new Vector3(leftward ? (float)TailExpandedWidth : 0, (float)TailHeight / 2, 0);
            }
            const double overlap = DragTokenRadius - TailStartOverlap;
            var x = overlayPointerPos.X - (leftward ? TailExpandedWidth - overlap : overlap);
            _dragTokenTailRootVisual.Offset = new Vector3(
                (float)Math.Clamp(x, 0, Math.Max(0, overlay.ActualWidth - TailExpandedWidth)),
                (float)Math.Clamp(overlayPointerPos.Y - TailVerticalOffset, 0, Math.Max(0, overlay.ActualHeight - TailHeight)),
                0);
        }

        private static bool MotionEnabled => Application.Current.Resources.TryGetValue("DesktopMotionEnabled", out var enabled)
            && enabled is true;

        private void OnTailAppearanceChanged(object? sender, EventArgs args)
        {
            if (_dragTokenTailExpanded && !MotionEnabled) SetTailState(expanded: true);
        }

        private void SetTailState(bool expanded)
        {
            if (_dragTokenTailPillVisual == null || _dragTokenTailHintVisual == null) return;
            _dragTokenTailPillVisual.StopAnimation("Scale.X");
            _dragTokenTailPillVisual.StopAnimation("Opacity");
            _dragTokenTailHintVisual.StopAnimation("Opacity");
            _dragTokenTailPillVisual.Scale = expanded ? Vector3.One : new Vector3(0, 1, 1);
            _dragTokenTailPillVisual.Opacity = _dragTokenTailHintVisual.Opacity = expanded ? 1 : 0;
        }

        private void ExpandTailPreview()
        {
            if (_dragTokenTailPillVisual == null || _dragTokenTailHintVisual == null)
                return;

            var animate = MotionEnabled;
            SetTailState(expanded: !animate);
            if (!animate) return;
            var compositor = _dragTokenTailPillVisual.Compositor;

            var easing = compositor.CreateCubicBezierEasingFunction(
                new Vector2(0.2f, 0.0f),
                new Vector2(0.0f, 1.0f));

            var scaleAnim = compositor.CreateScalarKeyFrameAnimation();
            scaleAnim.InsertKeyFrame(0f, 0f);
            scaleAnim.InsertKeyFrame(1f, 1f, easing);
            scaleAnim.Duration = TimeSpan.FromMilliseconds(110);

            var pillOpacity = compositor.CreateScalarKeyFrameAnimation();
            pillOpacity.InsertKeyFrame(0f, 0f);
            pillOpacity.InsertKeyFrame(1f, 1f);
            pillOpacity.Duration = TimeSpan.FromMilliseconds(70);

            var hintOpacity = compositor.CreateScalarKeyFrameAnimation();
            hintOpacity.InsertKeyFrame(0f, 0f);
            hintOpacity.InsertKeyFrame(1f, 1f);
            hintOpacity.Duration = TimeSpan.FromMilliseconds(110);

            _dragTokenTailPillVisual.StartAnimation("Scale.X", scaleAnim);
            _dragTokenTailPillVisual.StartAnimation("Opacity", pillOpacity);
            _dragTokenTailHintVisual.StartAnimation("Opacity", hintOpacity);
        }

        /// <summary>显示并展开尾条（或 zone 切换时重置并重播动画）。</summary>
        private void ShowTailPreview(string zoneId, Point overlayPointerPos)
        {
            if (_standardOverlay is not Canvas canvas)
                return;

            var cfg = _dragZones.Find(c => c.Id == zoneId);
            var hintText = cfg != null ? GetActionHint(cfg.Action) : "释放以标记";

            EnsureTailPreviewCreated(canvas, hintText);

            // zone 切换时更新文案并重置 Composition 状态
            if (_dragTokenTailZoneId != zoneId)
            {
                if (_dragTokenTailHintLabel != null)
                    _dragTokenTailHintLabel.Text = hintText;

                _dragTokenTailExpanded = false;
            }

            if (_dragTokenTailPreview != null)
                _dragTokenTailPreview.Visibility = Visibility.Visible;

            UpdateTailPreviewPosition(overlayPointerPos);

            _dragTokenTailZoneId = zoneId;

            if (!_dragTokenTailExpanded)
            {
                _dragTokenTailExpanded = true;
                ExpandTailPreview();
            }
        }

        private void HideTailPreview()
        {
            if (_dragTokenTailPreview != null)
                _dragTokenTailPreview.Visibility = Visibility.Collapsed;

            SetTailState(expanded: false);
            _dragTokenTailZoneId = null;
            _dragTokenTailExpanded = false;
        }

        private void RemoveTailPreview()
        {
            if (_dragTokenTailPreview == null) return;
            DesktopPresentationPreferences.AppearanceChanged -= OnTailAppearanceChanged;
            HideTailPreview();
            if (_standardOverlay is Panel panel)
                panel.Children.Remove(_dragTokenTailPreview);

            _dragTokenTailPreview = null;
            _dragTokenTailPill = null;
            _dragTokenTailHintLabel = null;
            _dragTokenTailRootVisual = null;
            _dragTokenTailPillVisual = null;
            _dragTokenTailHintVisual = null;
            _dragTokenTailZoneId = null;
            _dragTokenTailExpanded = false;
        }

        /// <summary>
        /// 取消标准拖拽并清理 DropZone 覆盖层、高亮、提示文字和拖拽状态。
        /// </summary>
        public void CancelStandardDrag()
        {
            ClearDragInput();
            _preview?.Stop();
        }

        private void ReturnToSource()
        {
            ClearDragInput();
            _preview?.Finish(saved: false);
        }

        private void ClearDragInput()
        {
            StopWatchingSource();
            HideAllZoneHints();
            RemoveTailPreview();

            if (_standardOverlay != null)
            {
                ClearZonesFrom(_standardOverlay);
                _standardOverlay.Visibility = Visibility.Collapsed;
            }

            _standardCurrentZoneId = null;
            System.Diagnostics.Debug.WriteLine("[DragDropService] CancelStandardDrag - zones hidden, state cleared");
        }

        /// <summary>
        /// 在主窗口视觉树销毁前释放全部 WinUI 拖放资源。
        /// 页面稍后收到 Unloaded 时，其租约释放将安全地成为无操作。
        /// </summary>
        public void PrepareForWindowClose()
        {
            CancelStandardDrag();

            _standardPageRoot = null;
            _standardOverlay = null;
            _standardExcludeActions = Array.Empty<DragAction>();
            foreach (var entry in _pageDragHosts.ToList()) RemoveHost(entry);
        }

        /// <summary>
        /// 隐藏所有 Zone 的提示文字。在取消拖拽或切换 Zone 时调用。
        /// </summary>
        private void HideAllZoneHints()
        {
            foreach (var kv in _overlayZones)
            {
                kv.Value.HintText.Visibility = Visibility.Collapsed;
            }
        }

        // 两个页面在转场中可能同时挂载。按最近挂载的顺序保留各自的覆盖层与排除项。
        private sealed record DragHost(UIElement Root, Panel? Overlay, DragAction[] Excluded,
            StandardDragHostLease? Lease, CatalogDragFeedback? Feedback = null);
        private readonly List<DragHost> _pageDragHosts = new();
        private DragHost? ActiveHost => _pageDragHosts.FindLast(host => host.Root == _standardPageRoot && host.Overlay == _standardOverlay);

        /// <summary>
        /// 一次性附加页面拖放上下文和标准拖放事件。
        /// 返回的租约可重复释放，页面无需分别维护注册状态。
        /// </summary>
        public IDisposable AttachStandardDragHost(
            UIElement host,
            Panel overlay,
            params DragAction[] excludeActions)
            => AttachStandardDragHost(host, overlay, null, excludeActions);

        internal IDisposable AttachStandardDragHost(UIElement host, Panel overlay, CatalogDragFeedback? feedback,
            params DragAction[] excludeActions)
        {
            var lease = new StandardDragHostLease(this);
            RegisterHost(new(host, overlay, excludeActions, lease, feedback));
            SetActiveDropContext(host, overlay, excludeActions);
            if (feedback != null) _ = ReloadConfigAsync();
            return lease;
        }

        /// <summary>
        /// 在 BasePlugin 页面根元素上注册标准拖拽宿主。
        /// 使用 AddHandler(handledEventsToo=true) 确保不被子控件拦截。
        /// 页面在 Loaded 时调用。
        /// </summary>
        public void RegisterStandardDragHost(UIElement host)
        {
            if (host != null) RegisterHost(new(host, null, [], null));
        }

        private void RegisterHost(DragHost entry)
        {
            var host = entry.Root;
            var previous = _pageDragHosts.Find(item => ReferenceEquals(item.Root, host));
            if (previous != null)
            {
                // 同根换租约不重复订阅；旧租约稍后释放也不能摘掉新宿主。
                if (entry.Lease == null) return;
                _pageDragHosts.Remove(previous);
            }
            else
            {
                host.SetValue(DragHostProperty, this);
                host.AllowDrop = true;
                host.AddHandler(UIElement.DragOverEvent, new DragEventHandler(OnPageDragOver), true);
                host.AddHandler(UIElement.DropEvent, new DragEventHandler(OnPageDrop), true);
            }
            _pageDragHosts.Add(entry);
        }

        /// <summary>
        /// 注销页面级标准拖拽宿主。页面在 Unloaded 时调用。
        /// </summary>
        public void UnregisterStandardDragHost(UIElement host)
            => RemoveHost(_pageDragHosts.Find(item => ReferenceEquals(item.Root, host)));

        private void RemoveHost(DragHost? entry)
        {
            if (entry == null) return;
            var host = entry.Root;
            host.ClearValue(DragHostProperty);
            host.RemoveHandler(UIElement.DragOverEvent, new DragEventHandler(OnPageDragOver));
            host.RemoveHandler(UIElement.DropEvent, new DragEventHandler(OnPageDrop));
            _pageDragHosts.Remove(entry);
            if (!ReferenceEquals(_standardPageRoot, host)) return;

            ClearActiveDropContext(host);
            // 反向收回上层时，原页没有卸载，不会再触发 Loaded。
            var retained = _pageDragHosts.FindLast(item => item.Overlay is { IsLoaded: true }
                && item.Root is FrameworkElement { IsLoaded: true, IsHitTestVisible: true, Visibility: Visibility.Visible }
                && item.Root is not Control { IsEnabled: false });
            if (retained?.Overlay is { } overlay)
                SetActiveDropContext(retained.Root, overlay, retained.Excluded);
        }

        private sealed class StandardDragHostLease(DragDropService owner) : IDisposable
        {
            private DragDropService? _owner = owner;

            public void Dispose()
            {
                var current = Interlocked.Exchange(ref _owner, null);
                if (current != null)
                    current.RemoveHost(current._pageDragHosts.Find(item => ReferenceEquals(item.Lease, this)));
            }
        }

        private void OnPageDragOver(object sender, DragEventArgs e)
        {
            if (e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text))
            {
                HandleStandardDragOver(e, _standardOverlay ?? sender as UIElement);

                e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
                e.Handled = true;
                e.DragUIOverride.IsCaptionVisible = false;
                e.DragUIOverride.IsGlyphVisible = false;
            }
        }

        private async void OnPageDrop(object sender, DragEventArgs e)
        {
            System.Diagnostics.Debug.WriteLine($"[DragDropService] Page standard drag host Drop triggered, sender = {sender?.GetType().Name}");

            await HandleStandardDropAsync(e, _standardOverlay ?? sender as UIElement);
        }

        internal async Task<bool> HandleDropAsync(
            Func<Task<bool>> dropAsync,
            Func<string, Task> showFailureAsync)
        {
            string message;
            try
            {
                return await dropAsync();
            }
            catch (PersonalDataBusyException ex)
            {
                message = ex.Message;
            }
#pragma warning disable CA1031 // 这是拖放事件的最终异常边界，不能向 async void 入口继续传播。
            catch (Exception ex)
            {
                _logger.LogError(ex, "拖放操作未完成。");
                message = "拖放未完成，请刷新后确认状态，再重试。";
            }

            try
            {
                await showFailureAsync(message);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "无法显示拖放失败提示。");
            }
#pragma warning restore CA1031
            return false;
        }

        private static async Task ShowDropFailureAsync(UIElement? owner, string message)
        {
            if (owner is not FrameworkElement { IsLoaded: true, XamlRoot: { } root })
            {
                return;
            }

            var dialog = new ContentDialog
            {
                XamlRoot = root,
                Title = "拖放未完成",
                Content = message,
                CloseButtonText = "知道了",
            };
            await dialog.ShowAsync();
        }
    }

    internal sealed record CatalogDragFeedback(Canvas Layer, FrameworkElement Body,
        Func<DragAction, Task> Marked, IEnumerable<AnimeCard>? Cards = null, bool RefreshWhileDragging = false,
        IReadOnlyList<FrameworkElement>? FilterGroups = null);
    internal sealed record DragTarget(string Id, DragAction Action, Rect Bounds);

    internal sealed record ZoneVisual(
        Border Root,
        Border Inner,
        TextBlock HintText);
}
