using AniMeido.Contracts.DragDrop;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using System.Reflection;
using Windows.ApplicationModel.DataTransfer;
using Windows.ApplicationModel.DataTransfer.DragDrop.Core;
using Xunit;

namespace AniMeido.Desktop.Tests;

// 离屏环境没有系统拖放循环。一次手势共用一个数据包，只在这里构造 Uno 的内部事件。
internal sealed class DesktopTestDrag(DesktopTestMouse mouse, FrameworkElement host)
{
    private readonly DataPackageView _data = CreateData();

    internal DragEventArgs At(double x, double y = 20)
    {
        PointerRoutedEventArgs? pointer = null;
        PointerEventHandler capture = (_, args) => pointer = args;
        host.AddHandler(UIElement.PointerMovedEvent, capture, handledEventsToo: true);
        try { mouse.MoveTo(host, x, y); }
        finally { host.RemoveHandler(UIElement.PointerMovedEvent, capture); }

        var info = Create<CoreDragInfo>(Assert.IsType<PointerRoutedEventArgs>(pointer), _data, DataPackageOperation.Copy, null!);
        return Create<DragEventArgs>(host, info, Create<DragUIOverride>(new CoreDragUIOverride()));
    }

    private static DataPackageView CreateData()
    {
        var data = new DataPackage();
        data.SetText(AnimeCardDragPayloadSerializer.Serialize(new AnimeCardDragPayload { AnimeId = 42, Title = "合成作品" }));
        return data.GetView();
    }

    private static T Create<T>(params object[] args) => (T)Activator.CreateInstance(typeof(T),
        BindingFlags.Instance | BindingFlags.NonPublic, null, args, null)!;
}
