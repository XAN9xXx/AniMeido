using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;

namespace AniMeido.Plugin.Base.Views;

public sealed partial class DragZoneSettingsPage : Page
{
    private readonly PersonalFeatureStateStore _store;
    private readonly ILogger<DragZoneSettingsPage> _logger;
    private List<DragZoneConfig> _dragZones = DragZoneConfig.GetDefaults();
    private readonly Dictionary<string, Border> _visuals = [];
    private bool _applying;
    private bool _hasUnsavedChanges;
    private int _visit;
    private int _revision;
    private InputActivationListener? _activation;
    private Gesture? _gesture;
    private bool _suppressTap;
    private Task _save = Task.CompletedTask;
    internal Task PendingActivation { get; private set; } = Task.CompletedTask;
    internal Task PendingOperation => _save;

    public DragZoneSettingsPage(PersonalFeatureStateStore featureState, ILogger<DragZoneSettingsPage> logger)
    {
        _store = featureState; _logger = logger;
        InitializeComponent();
        PreviewFrame.Content = new DragZonePreviewPage();
        // 显式释放捕获不一定触发 PointerCaptureLost，松手也可能只送到预览外的元素。
        AddHandler(PointerReleasedEvent, new PointerEventHandler(OnPointerReleased), true);
        Loaded += (_, _) =>
        {
            DesktopPresentationPreferences.AppearanceChanged += RefreshZoneAppearance;
            // 切换窗口时焦点可能仍在预览控件上，不能只依赖 LostFocus 和 PointerCaptureLost。
            if (XamlRoot?.ContentIslandEnvironment is { } environment)
            {
                _activation = InputActivationListener.GetForWindowId(environment.AppWindowId);
                if (_activation is not null) _activation.InputActivationChanged += OnWindowActivationChanged;
            }
            PendingActivation = LoadAsync();
        };
        Unloaded += (_, _) =>
        {
            DesktopPresentationPreferences.AppearanceChanged -= RefreshZoneAppearance;
            if (_activation is not null) _activation.InputActivationChanged -= OnWindowActivationChanged;
            _activation = null;
            ++_visit;
            CancelGesture();
        };
        ActualThemeChanged += OnAppearanceChanged;
    }
    private async Task LoadAsync()
    {
        var visit = ++_visit;
        var revision = _revision;
        await _save;
        if (_hasUnsavedChanges)
        {
            if (IsLoaded && visit == _visit) { Rebuild(); Feedback("设置尚未保存，请重试。", true); RetrySave.Visibility = Visibility.Visible; }
            return;
        }
        try
        {
            var zones = await _store.LoadDragZoneConfigAsync();
            if (!IsLoaded || visit != _visit || revision != _revision) return;
            _dragZones = zones; Rebuild();
        }
        catch (Exception error) when (error is Microsoft.Data.Sqlite.SqliteException or IOException
            or InvalidOperationException or System.Text.Json.JsonException)
        { _logger.LogWarning(error, "Drag zones failed to load"); if (visit == _visit) Feedback("读取设置失败，请重新打开本页。", true); }
    }
    private void Feedback(string message, bool error = false)
    { ZoneStatus.Message = message; ZoneStatus.Severity = error ? InfoBarSeverity.Error : InfoBarSeverity.Success; ZoneStatus.IsOpen = true; }

    private void Rebuild()
    {
        _applying = true;
        try
        {
            foreach (var visual in _visuals.Values) PreviewCanvas.Children.Remove(visual);
            _visuals.Clear();
            foreach (var zone in _dragZones)
            {
                var label = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(8), IsHitTestVisible = false };
                var visual = new Border { Child = label, Tag = zone.Id, BorderThickness = new(2),
                    IsTabStop = true };
                ApplyZonePalette(visual, zone.Action);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(visual, $"{zone.Label}，用方向键移动，Shift 加方向键调整大小，回车切换动作");
                visual.PointerPressed += OnZonePressed; visual.PointerMoved += OnZoneMoved;
                visual.PointerCanceled += OnCaptureEnded;
                visual.PointerCaptureLost += OnCaptureEnded;
                visual.LostFocus += (_, _) => { if (_gesture?.Visual == visual) CancelGesture(); };
                visual.Tapped += (_, _) => { if (_suppressTap) { _suppressTap = false; return; } Cycle(zone.Id); };
                visual.KeyDown += OnZoneKeyDown;
                _visuals.Add(zone.Id, visual); PreviewCanvas.Children.Add(visual);
            }
            ZoneConfigList.ItemsSource = _dragZones.Select(zone => new ZoneRow(zone.Id, zone.Label, zone.Action)).ToArray();
            AddZoneButton.IsEnabled = _dragZones.Count < DragZoneConfig.MaxCount;
            AddZoneButton.Content = AddZoneButton.IsEnabled ? "添加区域" : $"最多添加 {DragZoneConfig.MaxCount} 个区域";
            PositionZones();
        }
        finally { _applying = false; }
    }
    private void OnPreviewSizeChanged(object sender, SizeChangedEventArgs args)
    {
        PreviewBorder.Height = Math.Clamp(args.NewSize.Width * 9 / 16, 200, 400);
        PositionZones();
    }
    private void PositionZones()
    {
        foreach (var saved in _dragZones)
        {
            if (!_visuals.TryGetValue(saved.Id, out var visual)) continue;
            var zone = _gesture is { } gesture && gesture.Zone == saved ? gesture.Preview : saved;
            visual.Width = PreviewCanvas.ActualWidth * zone.WidthPercent;
            visual.Height = PreviewCanvas.ActualHeight * zone.HeightPercent;
            Canvas.SetLeft(visual, PreviewCanvas.ActualWidth * zone.XPercent);
            Canvas.SetTop(visual, PreviewCanvas.ActualHeight * zone.YPercent);
        }
    }
    private void OnAppearanceChanged(FrameworkElement sender, object args) => RefreshZoneAppearance(sender, EventArgs.Empty);

    private void RefreshZoneAppearance(object? sender, EventArgs args)
    {
        foreach (var zone in _dragZones)
            if (_visuals.TryGetValue(zone.Id, out var visual)) ApplyZonePalette(visual, zone.Action);
    }

    private void ApplyZonePalette(Border visual, DragAction action)
    {
        visual.CornerRadius = (CornerRadius)Application.Current.Resources["DesktopControlRadius"];
        var dark = ActualTheme == ElementTheme.Dark;
        action = ZoneRow.Actions[ZoneRow.IndexOf(action)];
        var (fill, edge) = DragZonePalette.For(action, dark);
        visual.Background = Paint(fill);
        visual.BorderBrush = Paint(edge);
        var label = (TextBlock)visual.Child;
        label.Text = DragActionDefinition.For(action).Label;
        label.Foreground = action == DragAction.None
            ? Paint(dark ? 0xC2C0B9u : 0x595952u)
            : new SolidColorBrush(dark ? Colors.White : Colors.Black);
    }

    private static SolidColorBrush Paint(uint rgb)
        => new(Windows.UI.Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));

    private void UpdateZoneAction(DragZoneConfig zone)
    {
        if (_visuals.TryGetValue(zone.Id, out var visual)) ApplyZonePalette(visual, zone.Action);
    }
    private void OnZonePressed(object sender, PointerRoutedEventArgs args)
    {
        if (sender is not Border { Tag: string id } visual || !args.GetCurrentPoint(visual).Properties.IsLeftButtonPressed) return;
        if (_dragZones.FirstOrDefault(z => z.Id == id) is not { } zone) return;
        if (_gesture is { HasCapture: true }) return;
        CancelGesture();
        visual.Focus(FocusState.Pointer);
        _suppressTap = false;
        var grip = DragZoneGrip.HitTest(args.GetCurrentPoint(visual).Position, visual.ActualWidth, visual.ActualHeight);
        if (!visual.CapturePointer(args.Pointer)) return;
        _gesture = new(zone, visual, args.Pointer.PointerId, args.GetCurrentPoint(PreviewCanvas).Position, grip);
        args.Handled = true;
    }
    private void OnZoneMoved(object sender, PointerRoutedEventArgs args)
    {
        if (_gesture is not { } gesture || gesture.PointerId != args.Pointer.PointerId || gesture.Visual != sender) return;
        if (!gesture.HasCapture) { CancelGesture(); return; }
        if (PreviewCanvas.ActualWidth <= 0 || PreviewCanvas.ActualHeight <= 0) return;
        var point = args.GetCurrentPoint(PreviewCanvas).Position;
        var dx = point.X - gesture.Start.X;
        var dy = point.Y - gesture.Start.Y;
        if (Math.Abs(dx) + Math.Abs(dy) < 3) return;

        _suppressTap = true;
        gesture.Grip.Apply(gesture.Zone, gesture.Preview, dx / PreviewCanvas.ActualWidth, dy / PreviewCanvas.ActualHeight);
        PositionZones();
        args.Handled = true;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs args)
    {
        if (_gesture is not { } gesture || gesture.PointerId != args.Pointer.PointerId) return;
        if (!gesture.HasCapture) { CancelGesture(); return; }
        _gesture = null;
        gesture.Visual.ReleasePointerCapture(args.Pointer);
        if (_suppressTap)
        {
            var zone = gesture.Zone;
            var preview = gesture.Preview;
            (zone.XPercent, zone.YPercent) = (preview.XPercent, preview.YPercent);
            (zone.WidthPercent, zone.HeightPercent) = (preview.WidthPercent, preview.HeightPercent);
            _ = QueueSaveAsync();
        }
        args.Handled = true;
    }

    private void OnCaptureEnded(object sender, PointerRoutedEventArgs args)
    {
        if (_gesture is { } gesture && gesture.Visual == sender && gesture.PointerId == args.Pointer.PointerId)
            CancelGesture();
    }

    private void OnWindowActivationChanged(InputActivationListener sender, InputActivationListenerActivationChangedEventArgs args)
    {
        if (sender.State == InputActivationState.Deactivated) CancelGesture();
    }

    private void CancelGesture()
    {
        if (_gesture is not { } gesture) return;
        _gesture = null;
        _suppressTap = true;
        if (gesture.HasCapture) gesture.Visual.ReleasePointerCaptures();
        PositionZones();
    }

    private void OnZoneKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (sender is not Border { Tag: string id } || _dragZones.FirstOrDefault(z => z.Id == id) is not { } zone) return;
        if (_gesture is { HasCapture: false }) CancelGesture();
        if (args.Key is VirtualKey.Enter or VirtualKey.Space) { Cycle(id); args.Handled = true; return; }
        if (args.Key == VirtualKey.Delete) { DeleteZone(id); args.Handled = true; return; }
        var dx = args.Key == VirtualKey.Left ? -0.01 : args.Key == VirtualKey.Right ? 0.01 : 0;
        var dy = args.Key == VirtualKey.Up ? -0.01 : args.Key == VirtualKey.Down ? 0.01 : 0;
        if (dx == 0 && dy == 0) return;
        var resize = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        var grip = resize ? DragZoneGrip.Resize : DragZoneGrip.Move;
        grip.Apply(zone, zone, dx, dy);
        PositionZones();
        _ = QueueSaveAsync();
        args.Handled = true;
    }

    private void Cycle(string id)
    {
        if (_dragZones.FirstOrDefault(z => z.Id == id) is not { } zone) return;
        SetAction(zone, (ZoneRow.IndexOf(zone.Action) + 1) % ZoneRow.Actions.Length);
    }
    private void OnConfigChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_applying || !IsLoaded || sender is not ComboBox { DataContext: ZoneRow row } combo || combo.SelectedIndex < 0) return;
        if (_dragZones.FirstOrDefault(z => z.Id == row.Id) is { } zone)
            SetAction(zone, combo.SelectedIndex);
    }
    private void SetAction(DragZoneConfig zone, int index)
    {
        if (ZoneRow.IndexOf(zone.Action) == index) return;
        zone.Action = ZoneRow.Actions[index];
        UpdateZoneAction(zone);
        if (ZoneConfigList.ItemsSource is ZoneRow[] rows && rows.FirstOrDefault(r => r.Id == zone.Id) is { } row)
            row.ActionIndex = index;
        _ = QueueSaveAsync();
    }
    private void OnAddZone(object sender, RoutedEventArgs e)
    {
        if (_dragZones.Count >= DragZoneConfig.MaxCount) return;
        _dragZones.Add(new() { Label = $"区域 {_dragZones.Count + 1}", XPercent = 0.3, YPercent = 0.3 });
        DragZoneConfig.EnsureUniqueIds(_dragZones);
        Rebuild();
        _ = QueueSaveAsync();
    }
    private void OnDeleteZone(object sender, RoutedEventArgs e)
    { if (sender is Button { DataContext: ZoneRow row }) DeleteZone(row.Id); }
    private void DeleteZone(string id)
    { if (_dragZones.Count <= 1) return; _dragZones.RemoveAll(z => z.Id == id); Rebuild(); _ = QueueSaveAsync(); }
    private void OnResetDragZones(object sender, RoutedEventArgs e)
    { CancelGesture(); _dragZones = DragZoneConfig.GetDefaults(); Rebuild(); _ = QueueSaveAsync(); }
    private void OnRetrySave(object sender, RoutedEventArgs e) => _ = QueueSaveAsync();
    private Task QueueSaveAsync()
    {
        _hasUnsavedChanges = true;
        var revision = ++_revision; var snapshot = _dragZones.Select(Clone).ToList(); var previous = _save;
        _save = SaveAsync();
        DesktopUiWork.Track(_save);
        return _save;
        async Task SaveAsync()
        {
            await previous;
            if (revision != _revision) return;
            try
            {
                await _store.SaveDragZoneConfigAsync(snapshot);
                if (revision == _revision) _hasUnsavedChanges = false;
                if (IsLoaded && revision == _revision) { ZoneStatus.IsOpen = false; RetrySave.Visibility = Visibility.Collapsed; }
            }
            catch (Exception error) when (error is Microsoft.Data.Sqlite.SqliteException or IOException or InvalidOperationException)
            {
                _logger.LogError(error, "Drag zone settings save failed");
                if (IsLoaded && revision == _revision) { Feedback("设置尚未保存，请重试。", true); RetrySave.Visibility = Visibility.Visible; }
            }
        }
    }
    private static DragZoneConfig Clone(DragZoneConfig zone) => new() { Id = zone.Id, Label = zone.Label, Action = zone.Action,
        XPercent = zone.XPercent, YPercent = zone.YPercent, WidthPercent = zone.WidthPercent, HeightPercent = zone.HeightPercent };

    private sealed record Gesture(DragZoneConfig Zone, Border Visual, uint PointerId, Point Start, DragZoneGrip Grip)
    {
        // 保存键盘编辑或其他区域时不能顺带持久化尚未松手的预览。
        internal DragZoneConfig Preview { get; } = Clone(Zone);
        internal bool HasCapture => Visual.PointerCaptures?.Any(pointer => pointer.PointerId == PointerId) == true;
    }
}

internal sealed class ZoneRow(string id, string label, DragAction action) : ObservableObject
{
    internal static readonly DragAction[] Actions = DragDropService.CatalogActions.ToArray();
    private static readonly string[] Labels = Actions.Select(action => DragActionDefinition.For(action).Label).ToArray();

    // 老配置可能包含“补番”。实际落区不接受它，编辑器按禁用显示，用户改选前保留原值。
    internal static int IndexOf(DragAction action) => Math.Max(0, Array.IndexOf(Actions, action));

    public IReadOnlyList<string> ActionLabels => Labels;
    public string Id { get; } = id;
    public string Label { get; } = label;
    private int _action = IndexOf(action);
    public int ActionIndex { get => _action; set => SetProperty(ref _action, value); }
}
