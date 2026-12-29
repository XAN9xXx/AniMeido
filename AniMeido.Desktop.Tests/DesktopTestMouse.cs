using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Input.Preview.Injection;
using Xunit;

namespace AniMeido.Desktop.Tests;

internal sealed class DesktopTestMouse(Grid root, uint moveMilliseconds = 0, bool includePopups = false)
{
    // Popup 是独立的可视树，绑定页面根的注入器命不中其内容。
    private readonly InputInjector _mouse = Assert.IsType<InputInjector>(
        includePopups ? InputInjector.TryCreate() : InputInjector.TryCreate(root));
    private int _x;
    private int _y;

    internal void MoveTo(FrameworkElement target, double? x = null, double? y = null)
    {
        var point = target.TransformToVisual(root).TransformPoint(
            new Point(x ?? target.ActualWidth / 2, y ?? target.ActualHeight / 2));
        MoveBy((int)point.X - _x, (int)point.Y - _y);
    }

    internal void MoveBy(int dx, int dy)
    {
        _mouse.InjectMouseInput([new()
        {
            MouseOptions = InjectedInputMouseOptions.Move, DeltaX = dx, DeltaY = dy,
            TimeOffsetInMilliseconds = moveMilliseconds,
        }]);
        _x += dx;
        _y += dy;
    }

    internal void Click(FrameworkElement target, double? x = null, double? y = null)
    {
        MoveTo(target, x, y);
        _mouse.InjectMouseInput([
            new() { MouseOptions = InjectedInputMouseOptions.LeftDown },
            new() { MouseOptions = InjectedInputMouseOptions.LeftUp, TimeOffsetInMilliseconds = 30 },
        ]);
    }

    internal void Press() => _mouse.InjectMouseInput([new() { MouseOptions = InjectedInputMouseOptions.LeftDown }]);

    internal void RightClick(FrameworkElement target, double x, double y)
    {
        MoveTo(target, x, y);
        _mouse.InjectMouseInput([
            new() { MouseOptions = InjectedInputMouseOptions.RightDown },
            new() { MouseOptions = InjectedInputMouseOptions.RightUp, TimeOffsetInMilliseconds = 30 },
        ]);
    }

    internal void Release() => _mouse.InjectMouseInput([new() { MouseOptions = InjectedInputMouseOptions.LeftUp }]);

    internal void DragAcross(FrameworkElement target, double fromX, double toX)
    {
        MoveTo(target, fromX);
        Press();
        try
        {
            MoveTo(target, (fromX + toX) / 2);
            MoveTo(target, toX);
        }
        finally { Release(); }
    }

    // Uno 的离屏注入器用 DeltaY 传轮值。滚动方向由 Wheel / HWheel 区分。
    internal void Wheel(int delta, uint elapsed = 25, bool horizontal = false)
        => _mouse.InjectMouseInput([new()
        {
            MouseOptions = horizontal ? InjectedInputMouseOptions.HWheel : InjectedInputMouseOptions.Wheel,
            DeltaX = horizontal ? delta : 0, DeltaY = delta, TimeOffsetInMilliseconds = elapsed,
        }]);

    internal void KeyDown(VirtualKey key)
        => _mouse.InjectKeyboardInput([new() { VirtualKey = (ushort)key }]);

    internal void KeyUp(VirtualKey key)
        => _mouse.InjectKeyboardInput([new() { VirtualKey = (ushort)key, KeyOptions = InjectedInputKeyOptions.KeyUp }]);

    internal void Key(VirtualKey key) => _mouse.InjectKeyboardInput([
        new() { VirtualKey = (ushort)key },
        new() { VirtualKey = (ushort)key, KeyOptions = InjectedInputKeyOptions.KeyUp },
    ]);
}
