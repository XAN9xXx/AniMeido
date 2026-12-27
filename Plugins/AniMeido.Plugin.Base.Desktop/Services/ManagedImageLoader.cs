using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;

namespace AniMeido.Plugin.Base.Services;

internal enum ManagedImageLoadState
{
    Loading,
    Loaded,
    Failed,
}

/// <summary>
/// Binds image cache requests to a WinUI Image lifetime without retaining
/// recycled or unloaded controls.
/// </summary>
internal static class ManagedImageLoader
{
    private static readonly ConditionalWeakTable<Image, ImageState> States = new();

    internal static int? DisplayedCoverId(Image image)
        => States.TryGetValue(image, out var state) ? state.DisplayedCoverId : null;

    public static void ConfigureCover(
        Image image,
        int animeId,
        string? url,
        double logicalWidth,
        Action<ManagedImageLoadState>? stateChanged = null,
        bool cardPresentation = false)
        => GetState(image).Configure(new ImageRequest(
            ImageRequestKind.Cover,
            animeId,
            url,
            logicalWidth,
            stateChanged,
            CardPresentation: cardPresentation));

    public static void ConfigureAvatar(
        Image image,
        string? url,
        double logicalWidth,
        Action<ManagedImageLoadState>? stateChanged = null)
        => GetState(image).Configure(new ImageRequest(
            ImageRequestKind.Avatar,
            0,
            url,
            logicalWidth,
            stateChanged));

    public static void ConfigureLocal(
        Image image,
        string? filePath,
        double logicalWidth,
        bool releaseOffscreenPixels = false)
        => GetState(image).Configure(new ImageRequest(
            ImageRequestKind.Local,
            0,
            filePath,
            logicalWidth,
            null,
            releaseOffscreenPixels));

    public static void Cancel(Image image, bool clearSource = true)
    {
        if (States.TryGetValue(image, out var state))
            state.Cancel(clearSource);
    }

    public static void Retry(Image image)
    {
        if (States.TryGetValue(image, out var state))
            state.Retry();
    }

    internal static int CalculateDecodePixelWidth(
        double logicalWidth,
        double actualWidth,
        double rasterizationScale)
    {
        var width = actualWidth > 0 ? actualWidth : logicalWidth;
        var scale = rasterizationScale > 0 ? rasterizationScale : 1;
        return Math.Max(1, (int)Math.Ceiling(width * scale));
    }

    private static ImageState GetState(Image image)
        => States.GetValue(image, static value => new ImageState(value));

    private enum ImageRequestKind
    {
        Cover,
        Avatar,
        Local,
    }

    private sealed record ImageRequest(
        ImageRequestKind Kind,
        int AnimeId,
        string? Source,
        double LogicalWidth,
        Action<ManagedImageLoadState>? StateChanged,
        bool ReleaseOffscreenPixels = false,
        bool CardPresentation = false);

    private sealed class ImageState
    {
        private readonly Image _image;
        private CancellationTokenSource? _cancellation;
        private ImageRequest? _request;
        private int _version;
        private int _decodePixelWidth;
        private bool _showingManagedImage;
        private bool _decodeRetryUsed;
        private BitmapImage? _managedBitmap;
        private Storyboard? _coverFade;
        private bool _revealOnOpen;
        private bool _imageOpened;
        private bool _resizeQueued;
        private XamlRoot? _xamlRoot;
        private FrameworkElement? _viewport;
        private double _rasterizationScale;

        internal int? DisplayedCoverId => _showingManagedImage && _request is { Kind: ImageRequestKind.Cover } cover
            && ReferenceEquals(_image.Source, _managedBitmap) ? cover.AnimeId : null;

        public ImageState(Image image)
        {
            _image = image;
            _image.Loaded += OnLoaded;
            _image.Unloaded += OnUnloaded;
            _image.SizeChanged += OnSizeChanged;
        }

        public void Configure(ImageRequest request)
        {
            if (_request == request)
                return;

            CancelCurrent();
            _request = request;
            UpdatePresentationSubscriptions();
            _decodeRetryUsed = false;
            // 虚拟列表先绑定数据再挂入视口。此时清掉上一项，等 Loaded 区分缓存命中和缺图。
            if (!_image.IsLoaded && request.Kind is (ImageRequestKind.Cover or ImageRequestKind.Avatar)
                && !string.IsNullOrWhiteSpace(request.Source))
            {
                ClearImage();
                return;
            }
            // 已有磁盘缓存时直接挂到 Image，让 WinUI 加载；不先切一遍占位图。
            // 换作品仍立即替换 Source，不把上一部作品的封面留到异步请求完成。
            if (_image.IsLoaded && GetExistingLocalPath(request) is { } path)
            {
                ShowLocalImage(path, request);
                Report(request, ManagedImageLoadState.Loaded);
                return;
            }
            if (request.CardPresentation && !string.IsNullOrWhiteSpace(request.Source))
                ClearImage();
            else
                ShowPlaceholder();
            if (_image.IsLoaded)
                Start();
        }

        public void Cancel(bool clearSource)
        {
            CancelCurrent();
            _request = null;
            UpdatePresentationSubscriptions();
            if (clearSource)
                ClearImage();
        }

        public void Retry()
        {
            if (_request is null || !_image.IsLoaded)
                return;

            if (_request.Kind == ImageRequestKind.Cover)
                ImageCacheHelper.InvalidateCover(_request.AnimeId);
            else if (_request.Kind == ImageRequestKind.Avatar
                && !string.IsNullOrWhiteSpace(_request.Source))
            {
                ImageCacheHelper.InvalidateAvatar(_request.Source);
            }

            _decodeRetryUsed = false;
            ShowPlaceholder();
            Start();
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            UpdatePresentationSubscriptions();
            Start();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            // 跨浮层迁移可能交错触发事件；不取消已经重新进入可视树的请求。
            if (_image.IsLoaded) return;
            UpdatePresentationSubscriptions();
            CancelCurrent();
            // 仅保留这个控件已成功显示的同一图片，不新建缓存，也不保留失败/在途图片。
            if (_imageOpened && _showingManagedImage && ReferenceEquals(_image.Source, _managedBitmap))
                return;
            ClearImage();
        }

        private void ClearImage()
        {
            _showingManagedImage = false;
            SetManagedBitmap(null);
            _imageOpened = false;
            _image.Source = null;
        }

        private void OnImageOpened(object sender, RoutedEventArgs e)
        {
            // 图片始终先赋给 Image.Source。未收到事件也能显示，只是不复用或播放入场。
            if (_showingManagedImage && ReferenceEquals(sender, _managedBitmap)
                && _managedBitmap is { PixelWidth: > 0, PixelHeight: > 0 }
                && ReferenceEquals(_image.Source, _managedBitmap))
            {
                _imageOpened = true;
                if (_revealOnOpen) RevealDownloadedCover();
            }
        }

        private void OnSizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdatePresentationSubscriptions();
            QueueResize();
        }

        private void UpdatePresentationSubscriptions()
        {
            var active = _image.IsLoaded && _request is { Kind: ImageRequestKind.Cover or ImageRequestKind.Avatar };
            var root = active ? _image.XamlRoot : null;
            if (!ReferenceEquals(root, _xamlRoot))
            {
                if (_xamlRoot is not null) _xamlRoot.Changed -= OnXamlRootChanged;
                _xamlRoot = root;
                _rasterizationScale = root?.RasterizationScale ?? 1;
                if (root is not null) root.Changed += OnXamlRootChanged;
            }

            var viewport = active && !HasExplicitWidth(_image)
                && _image.Parent is FrameworkElement parent && HasExplicitWidth(parent) ? parent : null;
            if (!ReferenceEquals(viewport, _viewport))
            {
                if (_viewport is not null) _viewport.SizeChanged -= OnSizeChanged;
                _viewport = viewport;
                if (viewport is not null) viewport.SizeChanged += OnSizeChanged;
            }
        }

        private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
        {
            if (!ReferenceEquals(sender, _xamlRoot) || sender.RasterizationScale == _rasterizationScale) return;
            _rasterizationScale = sender.RasterizationScale;
            QueueResize();
        }

        private static bool HasExplicitWidth(FrameworkElement element)
            => double.IsFinite(element.Width) && element.Width > 0;

        private void QueueResize()
        {
            if (_resizeQueued || !_image.IsLoaded || !_showingManagedImage || _request is null)
                return;

            // 一轮布局可能连续报告多个尺寸，只按最终尺寸重建一次解码源。
            _resizeQueued = true;
            if (!_image.DispatcherQueue.TryEnqueue(
                Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
                ResizeCurrentImage))
            {
                _resizeQueued = false;
            }
        }

        private void ResizeCurrentImage()
        {
            _resizeQueued = false;
            if (!_image.IsLoaded || !_showingManagedImage || _request is null)
                return;

            var desired = GetDecodePixelWidth(_request);
            if (Math.Abs(desired - _decodePixelWidth) < 32)
                return;

            var path = GetExistingLocalPath(_request);
            if (path is not null)
                ShowLocalImage(path, _request);
        }

        private void Start()
        {
            if (_request is null || !_image.IsLoaded)
                return;

            if (_showingManagedImage && _managedBitmap is not null
                && ReferenceEquals(_image.Source, _managedBitmap)
                && Math.Abs(GetDecodePixelWidth(_request) - _decodePixelWidth) < 32)
            {
                Report(_request, ManagedImageLoadState.Loaded);
                return;
            }
            CancelCurrent();
            _cancellation = new CancellationTokenSource();
            var version = ++_version;
            _ = LoadAsync(_request, version, _cancellation);
        }

        private async Task LoadAsync(
            ImageRequest request,
            int version,
            CancellationTokenSource cancellation)
        {
            var cancellationToken = cancellation.Token;
            try
            {
                if (string.IsNullOrWhiteSpace(request.Source))
                {
                    if (_image.Source is null) ShowPlaceholder();
                    Report(request, ManagedImageLoadState.Failed);
                    return;
                }

                string? localPath = GetExistingLocalPath(request);
                var download = localPath is null && request.Kind != ImageRequestKind.Local;
                if (download)
                {
                    // 卡片已经有与空位衔接的底色。不要为每个正在下载的封面解码一遍缺图插画。
                    if (_image.Source is null && !request.CardPresentation) ShowPlaceholder();
                    Report(request, ManagedImageLoadState.Loading);
                    var succeeded = request.Kind == ImageRequestKind.Cover
                        ? await ImageCacheHelper.CacheImageAsync(request.AnimeId, request.Source, cancellationToken)
                        : await ImageCacheHelper.CacheAvatarAsync(request.Source, cancellationToken);
                    if (succeeded)
                        localPath = GetExistingLocalPath(request);
                }

                if (!IsCurrent(request, version, cancellationToken))
                    return;

                if (localPath is null || !File.Exists(localPath))
                {
                    ShowPlaceholder();
                    Report(request, ManagedImageLoadState.Failed);
                    return;
                }

                ShowLocalImage(localPath, request, reveal: download && request.CardPresentation);
                Report(request, ManagedImageLoadState.Loaded);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
#pragma warning disable CA1031 // 控件事件启动的加载任务在此观察异常；图片失败不终止页面。
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceWarning("Image presentation failed: {0}", ex);
                if (IsCurrent(request, version, cancellationToken))
                {
                    ShowPlaceholder();
                    Report(request, ManagedImageLoadState.Failed);
                }
            }
#pragma warning restore CA1031
            finally
            {
                if (ReferenceEquals(_cancellation, cancellation))
                    _cancellation = null;
                cancellation.Dispose();
            }
        }

        private bool IsCurrent(ImageRequest request, int version, CancellationToken cancellationToken)
            => !cancellationToken.IsCancellationRequested
                && version == _version
                && _image.IsLoaded
                && ReferenceEquals(request, _request);

        private void OnImageFailed(object sender, ExceptionRoutedEventArgs e)
        {
            if (!_showingManagedImage || _request is null || !ReferenceEquals(sender, _managedBitmap))
                return;

            _showingManagedImage = false;
            if (!_decodeRetryUsed && _request.Kind != ImageRequestKind.Local)
            {
                _decodeRetryUsed = true;
                if (_request.Kind == ImageRequestKind.Cover)
                    ImageCacheHelper.InvalidateCover(_request.AnimeId);
                else
                    ImageCacheHelper.InvalidateAvatar(_request.Source!);
                ShowPlaceholder();
                Start();
                return;
            }

            ShowPlaceholder();
            Report(_request, ManagedImageLoadState.Failed);
        }

        private void ShowLocalImage(string path, ImageRequest request, bool reveal = false)
        {
            _decodePixelWidth = GetDecodePixelWidth(request);
            _showingManagedImage = true;
            _imageOpened = false;
            var bitmap = new BitmapImage { DecodePixelWidth = _decodePixelWidth };
            // 共享解码画面会跳过 Uno 的离屏释放队列；磁盘缓存仍由图片下载器复用。
            if (request.Kind is ImageRequestKind.Cover or ImageRequestKind.Avatar || request.ReleaseOffscreenPixels)
                bitmap.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            SetManagedBitmap(bitmap);
            _revealOnOpen = reveal;
            _image.Source = bitmap;
            bitmap.UriSource = new Uri(path);
        }

        private void SetManagedBitmap(BitmapImage? bitmap)
        {
            StopCoverFade();
            if (_managedBitmap is not null)
            {
                _managedBitmap.ImageOpened -= OnImageOpened;
                _managedBitmap.ImageFailed -= OnImageFailed;
            }

            _managedBitmap = bitmap;
            if (bitmap is not null)
            {
                bitmap.ImageOpened += OnImageOpened;
                bitmap.ImageFailed += OnImageFailed;
            }
        }

        private void RevealDownloadedCover()
        {
            _revealOnOpen = false;
            if (!_image.IsLoaded
                || !Application.Current.Resources.TryGetValue("DesktopMotionEnabled", out var motion) || motion is not true)
                return;

            // 标题、徽标和已缓存的图不等下载。只让这张刚画得出来的图从原底色显现。
            var opacity = new DoubleAnimation
            {
                From = .06, To = 1, Duration = TimeSpan.FromMilliseconds(175),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
            };
            Storyboard.SetTarget(opacity, _image);
            Storyboard.SetTargetProperty(opacity, nameof(UIElement.Opacity));
            var fade = new Storyboard();
            fade.Children.Add(opacity);
            fade.Completed += (_, _) => { if (_coverFade == fade) StopCoverFade(); };
            _coverFade = fade;
            DesktopPresentationPreferences.AppearanceChanged += OnAppearanceChanged;
            fade.Begin();
        }

        private void OnAppearanceChanged(object? sender, EventArgs args) => StopCoverFade();

        private void StopCoverFade()
        {
            _revealOnOpen = false;
            if (_coverFade is not { } fade) return;
            _coverFade = null;
            DesktopPresentationPreferences.AppearanceChanged -= OnAppearanceChanged;
            fade.Stop();
        }

        private void ShowPlaceholder()
        {
            _showingManagedImage = false;
            SetManagedBitmap(null);
            _imageOpened = false;
            if (_request is { } request)
                _image.Source = new BitmapImage
                {
                    DecodePixelWidth = Math.Min(1024, GetDecodePixelWidth(request)),
                    UriSource = ImageCacheHelper.PlaceholderUri,
                };
        }

        private string? GetExistingLocalPath(ImageRequest request)
        {
            var path = request.Kind switch
            {
                ImageRequestKind.Cover when ImageCacheHelper.HasLocalCache(request.AnimeId)
                    => ImageCacheHelper.GetLocalPath(request.AnimeId),
                ImageRequestKind.Avatar when ImageCacheHelper.HasAvatarCache(request.Source!)
                    => ImageCacheHelper.GetAvatarLocalPath(request.Source!),
                ImageRequestKind.Local => request.Source,
                _ => null,
            };
            return !string.IsNullOrWhiteSpace(path) && File.Exists(path) ? path : null;
        }

        private int GetDecodePixelWidth(ImageRequest request)
        {
            var width = _image.ActualWidth;
            // UniformToFill 的 ActualWidth 随解码结果和空图变化；视口宽度由调用方或显式 Width 提供。
            if (request.Kind is ImageRequestKind.Cover or ImageRequestKind.Avatar)
                width = HasExplicitWidth(_image) ? _image.Width
                    : _image.Parent is FrameworkElement parent && HasExplicitWidth(parent) ? parent.Width
                    : request.LogicalWidth;
            return CalculateDecodePixelWidth(
                request.LogicalWidth,
                width,
                _image.XamlRoot?.RasterizationScale ?? 1);
        }

        private static void Report(
            ImageRequest request,
            ManagedImageLoadState state)
            => request.StateChanged?.Invoke(state);

        private void CancelCurrent()
        {
            StopCoverFade();
            _version++;
            var cancellation = _cancellation;
            _cancellation = null;
            cancellation?.Cancel();
        }
    }
}
