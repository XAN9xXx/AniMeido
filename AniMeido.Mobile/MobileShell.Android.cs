using Android.App;
using Android.Graphics.Drawables;
using Android.Views;
using AndroidX.RecyclerView.Widget;
using Android.Widget;
using AniMeido.Contracts.Models;
using Google.Android.Material.BottomNavigation;
using Google.Android.Material.BottomSheet;
using Microsoft.UI.Xaml;
using SearchView = Android.Widget.SearchView;

namespace AniMeido.Mobile;

public sealed partial class MobileShell
{
    private static readonly string[] Tabs = ["放送日历", "今天", "我的番剧", "搜索"];
    private RecyclerView _posterView = null!;
    private NativePosters _posters = null!;
    private GridLayoutManager _grid = null!;
    private BottomNavigationView? _nav;
    private static Activity Activity => (Activity)Uno.UI.ContextHelper.Current!;
    private static int Dp(int value) => (int)Math.Round(value * Activity.Resources!.DisplayMetrics!.Density);

    private void InstallAndroidControls()
    {
        _posters = new NativePosters(Activity, _http, MarkName, OpenNativeDetailAsync, PickAsync, () => RenderAsync(true));
        _grid = new GridLayoutManager(Activity, 2);
        _grid.SetSpanSizeLookup(new NativePosters.Spans(_posters, _grid));
        _posterView = new RecyclerView(Activity);
        _posterView.SetPadding(Dp(PosterLayout.ListInset), Dp(8), Dp(PosterLayout.ListInset), Dp(16));
        _posterView.SetClipToPadding(false);
        _posterView.SetLayoutManager(_grid);
        _posterView.SetItemAnimator(null);
        _posterView.SetAdapter(_posters);
        PosterHost.Content = _posterView;
        PageBody.SizeChanged += (_, e) => SizePosterGrid(e.NewSize.Width);
        SizePosterGrid(PageBody.ActualWidth);
        PageBusy.Content = new NativeLoadingView(Activity, "正在加载");
        DetailBusy.Content = new NativeLoadingView(Activity, "正在读取详情");

        _nav = new BottomNavigationView(Activity) { ItemHorizontalTranslationEnabled = false,
            LabelVisibilityMode = Google.Android.Material.Navigation.NavigationBarView.LabelVisibilityLabeled };
        _nav.ItemTextAppearanceActive = _nav.ItemTextAppearanceInactive;
        // The Uno safe-area grid already ends above Android's navigation buttons.
        _nav.SetOnApplyWindowInsetsListener(new HostOwnsInsets());
        _nav.SetPadding(0, 0, 0, 0);
        int[] icons = [Android.Resource.Drawable.IcMenuMonth, Android.Resource.Drawable.IcMenuToday, Android.Resource.Drawable.IcMenuAgenda,
            Android.Resource.Drawable.IcMenuSearch];
        for (var i = 0; i < Tabs.Length; i++)
            _nav.Menu.Add(0, i + 1, i, Tabs[i])!.SetIcon(icons[i]);
        SetNavigationSelection();
        _nav.ItemSelected += async (_, e) =>
        {
            e.Handled = true;
            var page = Tabs[e.Item.ItemId - 1];
            if (_page != page) await GoAsync(page);
        };
        NavigationBar.Content = _nav;

        var shelfSearch = SearchField("在我的番剧中搜索");
        shelfSearch.QueryTextChange += (_, e) =>
        {
            _shelfQuery = e.NewText ?? "";
            if (_page != "我的番剧" || _shelf.Count == 0 || _work != null) return;
            ApplyShelfFilter();
            _grid.ScrollToPositionWithOffset(0, 0);
        };
        shelfSearch.QueryTextSubmit += (_, e) => { e.Handled = true; DismissKeyboard(shelfSearch); };
        ShelfSearchBar.Content = shelfSearch;
        var search = SearchField("搜索作品名称");
        search.QueryTextSubmit += async (_, e) =>
        {
            e.Handled = true;
            DismissKeyboard(search);
            await SearchAsync(e.Query ?? "");
        };
        search.QueryTextChange += async (_, e) =>
        {
            if (string.IsNullOrEmpty(e.NewText) && _keyword.Length > 0 && _page == "搜索")
                await SearchAsync("");
        };
        SearchBar.Content = search;
    }

    private static SearchView SearchField(string hint)
    {
        var search = new SearchView(Activity);
        search.SetIconifiedByDefault(false);
        search.SetQueryHint(hint);
        search.SetImeOptions(Android.Views.InputMethods.ImeAction.Search);
        var shape = new GradientDrawable();
        shape.SetColor(Android.Graphics.Color.Rgb(43, 41, 48)); shape.SetCornerRadius(Dp(26));
        search.Background = shape;
        return search;
    }

    private static void DismissKeyboard(SearchView search)
    {
        search.ClearFocus();
        var ime = Activity.GetSystemService(Android.Content.Context.InputMethodService) as Android.Views.InputMethods.InputMethodManager;
        ime?.HideSoftInputFromWindow(search.WindowToken, 0);
    }

    private void SizePosterGrid(double width)
    {
        if (width < 1) return;
        var columns = PosterLayout.Columns(width, Activity.Resources!.Configuration!.FontScale);
        if (_grid.SpanCount != columns) _grid.SpanCount = columns;
        var cardWidth = (width - 2 * PosterLayout.ListInset) / columns - 2 * PosterLayout.CardInset;
        _posters.ThumbnailWidth = Dp(Math.Max(1, (int)Math.Ceiling(cardWidth)));
    }

    private static void SetBusy(Microsoft.UI.Xaml.Controls.ContentPresenter host, bool active)
    {
        ((NativeLoadingView)host.Content).Show(active ? new MobileLoadingRun() : null);
        host.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
    }

    private sealed class HostOwnsInsets : Java.Lang.Object, View.IOnApplyWindowInsetsListener
    {
        public WindowInsets OnApplyWindowInsets(View? view, WindowInsets? insets) => insets!;
    }

    private void SetNavigationSelection() =>
        _nav?.Menu.FindItem(Array.IndexOf(Tabs, _page) + 1)?.SetChecked(true);

    private void HideNativeBars(bool hide)
    {
        PosterHost.Opacity = NavigationBar.Opacity = ShelfSearchBar.Opacity = SearchBar.Opacity = hide ? 0 : 1;
    }

    private static async Task<AnimeTrackingStatus?> PickNativeAsync(string title, AnimeTrackingStatus current)
    {
        using var sheet = new BottomSheetDialog(Activity);
        var selected = (AnimeTrackingStatus?)null;
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var scroll = new Android.Widget.ScrollView(sheet.Context);
        var group = new RadioGroup(sheet.Context) { Orientation = Android.Widget.Orientation.Vertical };
        group.SetPadding(Dp(20), Dp(16), Dp(20), Dp(24));
        var heading = new TextView(sheet.Context) { Text = title, TextSize = 20 };
        group.AddView(heading);
        foreach (var (value, name) in Choices)
        {
            if (value == AnimeTrackingStatus.None && value == current) continue;
            var option = new Android.Widget.RadioButton(sheet.Context) { Text = name, Checked = value == current };
            option.SetMinHeight(Dp(48));
            option.Click += (_, _) => { selected = value; sheet.Dismiss(); };
            group.AddView(option);
        }
        scroll.AddView(group);
        sheet.SetContentView(scroll);
        sheet.DismissEvent += (_, _) => closed.TrySetResult();
        sheet.Show();
        await closed.Task;
        return selected;
    }
}
