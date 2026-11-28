using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Widget;
using AndroidX.RecyclerView.Widget;
using AniMeido.Contracts.Models;
using Google.Android.Material.Button;
using Orientation = Android.Widget.Orientation;
using Color = Android.Graphics.Color;
using View = Android.Views.View;

namespace AniMeido.Mobile;

internal sealed class NativePosters(Context context, HttpClient http, Func<int, string> markName,
    Func<Anime, View, byte[]?, Task> open, Func<Anime, Task> pick, Func<Task> nextPage) : RecyclerView.Adapter
{
    private readonly List<Anime> _items = [];
    private sealed record Thumbnail(Bitmap Bitmap, byte[] Bytes);
    private readonly ThumbnailCache<Thumbnail> _cache = new(24 * 1024 * 1024);
    private readonly SemaphoreSlim _decoders = new(3);
    private MobileLoadingRun? _footerRun;
    internal int ThumbnailWidth { get; set; }
    private bool _more, _busy, _retry;
    public override int ItemCount => _items.Count + (_more ? 1 : 0);
    public override int GetItemViewType(int position) => position == _items.Count ? 1 : 0;
    private int Dp(int value) => (int)Math.Round(value * context.Resources!.DisplayMetrics!.Density);

    internal void Display(PosterItems items, bool more, bool append)
    {
        int old = _items.Count;
        if (append)
        {
            if (_more) { _more = false; NotifyItemRemoved(old); }
            for (int i = old; i < items.Count; i++) _items.Add(items[i]);
            if (items.Count > old) NotifyItemRangeInserted(old, items.Count - old);
            _more = more;
            if (_more) NotifyItemInserted(items.Count);
        }
        else
        {
            _items.Clear(); _items.AddRange(items); _more = more; _busy = _retry = false; _footerRun = null;
            NotifyDataSetChanged();
        }
    }

    internal void UpdateShelfRows(IReadOnlyDictionary<int, Anime> replacements)
    {
        for (int i = 0; i < _items.Count; i++)
        {
            if (!replacements.TryGetValue(_items[i].ID, out var work)) continue;
            _items[i] = work;
            NotifyItemChanged(i);
        }
    }

    internal void SetFooter(bool busy, bool retry = false)
    {
        _busy = busy; _retry = retry;
        _footerRun = busy ? _footerRun ?? new MobileLoadingRun() : null;
        if (_more) NotifyItemChanged(_items.Count);
    }

    internal bool IsShowing(int id, View image)
    {
        View? child = image;
        while (child?.Parent is View parent)
        {
            if (parent is RecyclerView list) return list.GetChildViewHolder(child) is Card card && card.Work?.ID == id;
            child = parent;
        }
        return false;
    }

    internal void RefreshMark(int id)
    {
        var index = _items.FindIndex(w => w.ID == id);
        if (index >= 0) NotifyItemChanged(index);
    }

    internal sealed class Spans(NativePosters adapter, GridLayoutManager layout) : GridLayoutManager.SpanSizeLookup
    {
        public override int GetSpanSize(int position) => adapter.GetItemViewType(position) == 1 ? layout.SpanCount : 1;
    }

    private sealed class ArtView(Context c) : ImageView(c)
    {
        protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec)
        {
            int w = MeasureSpec.GetSize(widthMeasureSpec);
            SetMeasuredDimension(w, PosterLayout.HeightForWidth(w));
        }
    }

    private sealed class Card(View root, ImageView art, TextView title, MaterialButton mark) : RecyclerView.ViewHolder(root)
    {
        internal readonly ImageView Art = art;
        internal readonly TextView Title = title;
        internal readonly MaterialButton Mark = mark;
        internal Anime? Work;
        internal CancellationTokenSource? Load;
        internal string? ImageKey;
        internal byte[]? Preview;
    }
    private sealed class Footer(View root, MaterialButton button, NativeLoadingView progress) : RecyclerView.ViewHolder(root)
    {
        internal readonly MaterialButton Button = button;
        internal readonly NativeLoadingView Progress = progress;
    }

    public override RecyclerView.ViewHolder OnCreateViewHolder(ViewGroup parent, int type)
    {
        if (type == 1)
        {
            var footer = new FrameLayout(context) { LayoutParameters = new RecyclerView.LayoutParams(-1, Dp(56)) };
            var button = new MaterialButton(context);
            var progress = new NativeLoadingView(context, "正在加载更多作品");
            footer.AddView(button, new FrameLayout.LayoutParams(-2, Dp(48), GravityFlags.Center));
            footer.AddView(progress, new FrameLayout.LayoutParams(Dp(32), Dp(32), GravityFlags.Center));
            button.Click += async (_, _) => { if (!_busy) await nextPage(); };
            return new Footer(footer, button, progress);
        }
        var root = new LinearLayout(context) { Orientation = Orientation.Vertical,
            LayoutParameters = new RecyclerView.LayoutParams(-1, -2) };
        root.SetPadding(Dp(PosterLayout.CardInset), 0, Dp(PosterLayout.CardInset), Dp(18));
        var body = new LinearLayout(context) { Orientation = Orientation.Vertical, Focusable = true };
        var bg = new GradientDrawable();
        bg.SetColor(Color.Rgb(43, 41, 48)); bg.SetCornerRadius(Dp(12));
        var art = new ArtView(context) { Background = bg, ClipToOutline = true };
        art.SetScaleType(ImageView.ScaleType.CenterCrop);
        body.AddView(art, -1, -2);
        var title = new TextView(context) { TextSize = 16, Ellipsize = Android.Text.TextUtils.TruncateAt.End };
        title.SetLines(2); title.SetPadding(0, Dp(8), 0, Dp(2));
        body.AddView(title, -1, -2);
        root.AddView(body, -1, -2);
        var mark = new MaterialButton(context, null, Resource.Attribute.materialButtonOutlinedStyle);
        mark.SetMinHeight(Dp(48));
        mark.SetPadding(Dp(14), 0, Dp(14), 0);
        root.AddView(mark, -2, -2);
        var card = new Card(root, art, title, mark);
        body.Click += async (_, _) => { if (card.Work is {} w) await open(w, art, card.Preview); };
        mark.Click += async (_, _) => { if (card.Work is {} w) await pick(w); };
        return card;
    }

    public override void OnBindViewHolder(RecyclerView.ViewHolder holder, int position)
    {
        if (holder is Footer f)
        {
            f.Button.Text = _retry ? "重试加载更多" : "加载更多";
            f.Button.Visibility = _busy ? ViewStates.Gone : ViewStates.Visible;
            f.Progress.Show(_footerRun);
            f.Progress.Visibility = _busy ? ViewStates.Visible : ViewStates.Gone;
            return;
        }
        var card = (Card)holder;
        var work = card.Work = _items[position];
        card.Title.Text = work.Title; card.Mark.Text = markName(work.ID);
        card.Mark.ContentDescription = $"{card.Mark.Text}，{work.Title}";
        var key = work.CoverURL?.Replace("?size=large", "?size=small", StringComparison.Ordinal);
        if (key == card.ImageKey) return;
        ClearArt(card);
        if (!Uri.TryCreate(key, UriKind.Absolute, out var uri)) return;
        card.ImageKey = key;
        if (_cache.Get(key!) is {} bmp) SetThumbnail(card, bmp);
        else _ = LoadAsync(card, uri, key!);
    }

    private async Task LoadAsync(Card card, Uri uri, string key)
    {
        var load = card.Load = new CancellationTokenSource();
        var ct = load.Token;
        var width = Math.Max(1, ThumbnailWidth);
        try
        {
            await _decoders.WaitAsync(ct);
            try
            {
                ct.ThrowIfCancellationRequested();
                if (_cache.Get(key) is {} warm) { SetThumbnail(card, warm); return; }
                var bitmap = await Task.Run(async () =>
                {
                    var data = await http.GetByteArrayAsync(uri, ct).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    using var options = new BitmapFactory.Options { InJustDecodeBounds = true };
                    BitmapFactory.DecodeByteArray(data, 0, data.Length, options);
                    int sample = 1;
                    while (options.OutWidth / (2 * sample) >= width || options.OutHeight / (2 * sample) >= width * 2) sample *= 2;
                    options.InJustDecodeBounds = false; options.InSampleSize = sample;
                    ct.ThrowIfCancellationRequested();
                    return BitmapFactory.DecodeByteArray(data, 0, data.Length, options) is {} pixels ? new Thumbnail(pixels, data) : null;
                }, ct);
                if (bitmap == null) return;
                if (ct.IsCancellationRequested) { bitmap.Bitmap.Dispose(); return; }
                _cache.Put(key, bitmap, bitmap.Bitmap.AllocationByteCount + bitmap.Bytes.Length);
                SetThumbnail(card, bitmap);
            }
            finally { _decoders.Release(); }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is HttpRequestException or IOException or Java.IO.IOException)
        { Android.Util.Log.Debug("AniMeido", $"缩略图：{ex.GetType().Name}"); }
        finally { if (card.Load == load) card.Load = null; load.Dispose(); }
    }

    private static void SetThumbnail(Card card, Thumbnail image)
    {
        card.Preview = image.Bytes;
        card.Art.SetImageBitmap(image.Bitmap);
    }

    private static void ClearArt(Card card)
    {
        card.Load?.Cancel(); card.ImageKey = null; card.Preview = null; card.Art.SetImageDrawable(null);
    }

    public override void OnViewRecycled(Java.Lang.Object holder)
    {
        if (holder is Card card) { ClearArt(card); card.Work = null; }
        if (holder is Footer footer) footer.Progress.Show(null);
        base.OnViewRecycled(holder);
    }
}
