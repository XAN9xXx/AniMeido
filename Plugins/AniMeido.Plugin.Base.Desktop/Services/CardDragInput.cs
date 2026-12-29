using AniMeido.Plugin.Base.Views.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace AniMeido.Plugin.Base.Services;

// 卡片发起的一次手势。接收端开始异步写入时，源端应立即交还输入，不等保存或动画结束。
internal sealed class CardDragInput : IDisposable
{
    private readonly UIElement _root;
    private readonly Action _cancel;
    private readonly Action _returnToSource;
    private readonly long? _sourceChange;
    private DragStartingEventArgs? _starting;
    private TaskCompletionSource? _released;

    internal AnimeCard Source { get; }
    internal DataPackageView? Data { get; private set; }
    internal bool HasDeferredRefresh => _released is not null;
    internal Task Released => (_released ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;

    internal CardDragInput(AnimeCard source, UIElement root, DragStartingEventArgs args,
        bool watchRecycling, Action cancel, Action returnToSource)
    {
        Source = source;
        _root = root;
        _starting = args;
        _cancel = cancel;
        _returnToSource = returnToSource;
        source.DropCompleted += OnCompleted;
        source.Unloaded += OnUnloaded;
        root.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(OnReleased), true);
        root.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(OnReleased), true);
        root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnKeyDown), true);

        // 虚拟列表可直接给原控件换作品，不一定触发 Unloaded。
        if (watchRecycling && source.Anime is { ID: var id })
            _sourceChange = source.RegisterPropertyChangedCallback(AnimeCard.AnimeProperty, (_, _) =>
            {
                if (source.Anime?.ID != id) cancel();
            });
    }

    internal void DragOver(DataPackageView data)
    {
        _starting = null;
        Data = data;
    }

    private void OnReleased(object sender, PointerRoutedEventArgs args)
    {
        // 制作拖拽图的 deferral 尚未完成时松手，Uno 不再派发 Drop。
        if (_starting is not null) _cancel();
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key != VirtualKey.Escape) return;
        args.Handled = true;
        _returnToSource();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args) => _cancel();
    private void OnCompleted(UIElement sender, DropCompletedEventArgs args) => _returnToSource();

    public void Dispose()
    {
        if (_starting is not null) _starting.Cancel = true;
        if (_sourceChange is { } token)
            Source.UnregisterPropertyChangedCallback(AnimeCard.AnimeProperty, token);
        Source.DropCompleted -= OnCompleted;
        Source.Unloaded -= OnUnloaded;
        _root.RemoveHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(OnReleased));
        _root.RemoveHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(OnReleased));
        _root.RemoveHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnKeyDown));
        _released?.TrySetResult();
    }
}
