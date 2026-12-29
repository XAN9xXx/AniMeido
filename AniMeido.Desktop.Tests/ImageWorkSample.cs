using AniMeido.Plugin.Base.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Diagnostics;

namespace AniMeido.Desktop.Tests;

internal sealed class ImageWorkSample : IDisposable
{
    private readonly Process _process = Process.GetCurrentProcess();
    private readonly Stopwatch _elapsed = Stopwatch.StartNew();
    private readonly long _allocated = GC.GetTotalAllocatedBytes(precise: false);
    private readonly int _gen2 = GC.CollectionCount(2);
    private readonly TimeSpan _cpu;
    internal ImageWorkSample() => _cpu = _process.TotalProcessorTime;
    public override string ToString()
    {
        _process.Refresh();
        return $"observeMs={_elapsed.Elapsed.TotalMilliseconds:F1}; cpuMs={(_process.TotalProcessorTime - _cpu).TotalMilliseconds:F1}; allocatedBytes={GC.GetTotalAllocatedBytes(precise: false) - _allocated}; gen2={GC.CollectionCount(2) - _gen2}";
    }
    public void Dispose() => _process.Dispose();
}

internal sealed class ImageReloadTrace : IDisposable
{
    private readonly Image _image;
    private readonly long _callback;
    private readonly List<double> _actualWidths = [];
    internal List<int> Widths { get; } = [];
    internal int Opened { get; private set; }
    internal int Loaded { get; private set; }
    internal int Unloaded { get; private set; }
    internal ImageReloadTrace(Image image)
    {
        _image = image;
        _callback = image.RegisterPropertyChangedCallback(Image.SourceProperty, (_, _) =>
        {
            // 占位图也按尺寸解码；这里只统计实际内容的重载次数。
            if (image.Source is BitmapImage { DecodePixelWidth: > 0 } bitmap &&
                bitmap.UriSource != ImageCacheHelper.PlaceholderUri)
            {
                Widths.Add(bitmap.DecodePixelWidth);
                bitmap.ImageOpened += (_, _) => Opened++;
            }
        });
        image.Loaded += OnLoaded;
        image.Unloaded += OnUnloaded;
        image.SizeChanged += OnSizeChanged;
    }
    private void OnLoaded(object sender, RoutedEventArgs args) => Loaded++;
    private void OnUnloaded(object sender, RoutedEventArgs args) => Unloaded++;
    private void OnSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (_actualWidths.Count < 30) _actualWidths.Add(_image.ActualWidth);
    }
    public override string ToString() => $"sources={Widths.Count}; opened={Opened}; loaded={Loaded}; unloaded={Unloaded}; decodeWidths=[{string.Join(",", Widths.Take(30))}]; actualWidths=[{string.Join(",", _actualWidths)}]";
    public void Dispose()
    {
        _image.UnregisterPropertyChangedCallback(Image.SourceProperty, _callback);
        _image.Loaded -= OnLoaded;
        _image.Unloaded -= OnUnloaded;
        _image.SizeChanged -= OnSizeChanged;
    }
}
