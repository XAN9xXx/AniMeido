using AniMeido.Plugin.Base.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AniMeido.Mobile;

public sealed partial class MobileShell
{
    private async void OpenArchiveLibrary(object sender, RoutedEventArgs e) => await BrowseArchiveAsync(null, "");
    private async void OpenWorkArchive(object sender, RoutedEventArgs e)
    {
        if (_work is {} work) await BrowseArchiveAsync(work.ID, work.Title);
    }

    private async Task BrowseArchiveAsync(int? start, string title)
    {
        if (_markOpen || _library == null) return;
        _markOpen = true;
        try
        {
            do
            {
                int id;
                if (start is {} workId) id = workId;
                else
                {
                    var rows = await _library.ArchiveQueries.LoadArchivesAsync();
                    var stats = await _library.ArchiveQueries.LoadStatisticsAsync();
                    var search = new TextBox { PlaceholderText = "搜索作品档案" };
                    var list = new ListView { ItemsSource = rows, DisplayMemberPath = nameof(ArchiveListItem.Title),
                        SelectionMode = ListViewSelectionMode.Single, MaxHeight = Math.Max(120, XamlRoot!.Size.Height * .35) };
                    search.TextChanged += (_, _) => list.ItemsSource = rows.Where(r => r.Title.Contains(search.Text.Trim(),
                        StringComparison.OrdinalIgnoreCase)).ToList();
                    var body = new StackPanel { Spacing = 8 };
                    body.Children.Add(Label($"档案 {stats.ArchiveCount}　评分 {stats.RatedCount}　感想 {stats.EntryCount}　图片 {stats.ScreenshotCount}"));
                    if (rows.Count == 0) body.Children.Add(Label("还没有作品档案。可从作品详情写下第一条感想。"));
                    else { body.Children.Add(search); body.Children.Add(list); }
                    var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = "档案馆", Content = body,
                        SecondaryButtonText = "图片", PrimaryButtonText = rows.Count == 0 ? "" : "打开档案", IsPrimaryButtonEnabled = false, CloseButtonText = "关闭" };
                    list.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = list.SelectedItem != null;
                    var result = await dialog.ShowAsync();
                    if (result == ContentDialogResult.Secondary) { await BrowsePicturesAsync(null, ""); continue; }
                    if (result != ContentDialogResult.Primary || list.SelectedItem is not ArchiveListItem selected) return;
                    id = selected.Archive.AnimeId; title = selected.Title;
                }
                await EditArchiveAsync(id, title);
            } while (start == null);
        }
        catch (Exception ex) when (CanRetry(ex))
        {
            await new ContentDialog { XamlRoot = XamlRoot, Title = "未能读取或保存作品档案", CloseButtonText = "关闭" }.ShowAsync();
        }
        finally { _markOpen = false; }
    }

    private async Task EditArchiveAsync(int id, string title)
    {
        var archive = _library!.Archive;
        while (true)
        {
            var record = await archive.GetArchiveAsync(id);
            var entries = await _library.ArchiveQueries.LoadEntriesAsync(id);
            var body = new StackPanel { Spacing = 10 };
            body.Children.Add(Label("作品笔记", 18));
            body.Children.Add(Label(string.IsNullOrWhiteSpace(record?.SummaryNote) ? "暂无笔记" : record.SummaryNote));
            body.Children.Add(Label($"观看感想　{entries.Count}", 18));
            var entryList = new ListView { ItemsSource = entries, DisplayMemberPath = nameof(ArchiveEntry.Body),
                IsItemClickEnabled = true, SelectionMode = ListViewSelectionMode.None, MaxHeight = XamlRoot!.Size.Height * .28 };
            body.Children.Add(entryList);
            var pictures = new Button { Content = "作品图片", MinHeight = 48 };
            body.Children.Add(pictures);
            bool openPictures = false;
            var view = new ContentDialog { XamlRoot = XamlRoot, Title = title, Content = new ScrollViewer { Content = body,
                MaxHeight = XamlRoot!.Size.Height * .55 }, PrimaryButtonText = "编辑笔记", SecondaryButtonText = "写感想", CloseButtonText = "返回" };
            ArchiveEntry? editing = null;
            entryList.ItemClick += (_, e) => { editing = (ArchiveEntry)e.ClickedItem; view.Hide(); };
            pictures.Click += (_, _) => { openPictures = true; view.Hide(); };
            var action = await view.ShowAsync();
            if (openPictures) { await BrowsePicturesAsync(id, title); continue; }
            if (action == ContentDialogResult.None && editing == null) return;
            bool note = action == ContentDialogResult.Primary;
            var editor = new TextBox { Text = note ? record?.SummaryNote ?? "" : editing?.Body ?? "",
                AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 100, MaxHeight = XamlRoot!.Size.Height * .32 };
            var episode = new NumberBox { Header = "集数（可留空）", Value = editing?.EpisodeNumber ?? double.NaN, Minimum = 1 };
            var fields = new StackPanel { Spacing = 6 };
            if (!note) fields.Children.Add(episode);
            fields.Children.Add(editor);
            var edit = new ContentDialog { XamlRoot = XamlRoot, Title = note ? "作品笔记" : "观看感想", Content = fields,
                PrimaryButtonText = "保存", CloseButtonText = "取消" };
            void Check() => edit.IsPrimaryButtonEnabled = note || (!string.IsNullOrWhiteSpace(editor.Text)
                && (double.IsNaN(episode.Value) || episode.Value is >= 1 and <= int.MaxValue && episode.Value == Math.Truncate(episode.Value)));
            Check();
            editor.TextChanged += (_, _) => Check();
            episode.ValueChanged += (_, _) => Check();
            if (await edit.ShowAsync() != ContentDialogResult.Primary) continue;
            int? number = double.IsNaN(episode.Value) ? null : (int)episode.Value;
            if (note)
            {
                if (editor.Text.Trim() != (record?.SummaryNote ?? "")) await archive.SetSummaryNoteAsync(id, title, editor.Text);
            }
            else if (editing == null) await archive.AddEntryForWorkAsync(id, title, number, editor.Text);
            else await archive.UpdateEntryAsync(editing.EntryId, editing.OccurredAt, number, editor.Text);
        }
    }
    private async Task BrowsePicturesAsync(int? work, string title)
    {
        var library = _library!;
        while (true)
        {
            var images = await library.ArchiveQueries.LoadPicturesAsync(work);
            var list = new ListView
            {
                ItemsSource = images.Select(p =>
                    $"{ArchiveScreenshotText.Title(p.AnimeTitle)}　{ArchiveScreenshotText.Caption(p.ContextNote, p.CapturedAt)}").ToArray(),
                MaxHeight = XamlRoot!.Size.Height * .45,
            };
            var gallery = new ContentDialog { XamlRoot = XamlRoot, Title = work == null ? "档案图片" : title,
                Content = images.Count == 0 ? Label("暂无图片。可从手机相册分享图片到 AniMeido。") : list,
                PrimaryButtonText = images.Count > 0 ? "查看图片" : "", IsPrimaryButtonEnabled = false, CloseButtonText = "返回" };
            list.SelectionChanged += (_, _) => gallery.IsPrimaryButtonEnabled = list.SelectedIndex >= 0;
            if (await gallery.ShowAsync() != ContentDialogResult.Primary || list.SelectedIndex < 0) return;
            var selected = images[list.SelectedIndex];
            var picture = new Image { MaxHeight = XamlRoot!.Size.Height * .46, Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform };
            if (library.IsPrivatePicture(selected.FilePath) && File.Exists(selected.FilePath))
            {
                using var file = File.OpenRead(selected.FilePath);
                using var stream = file.AsRandomAccessStream();
                var bitmap = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage { DecodePixelWidth = 720 };
                await bitmap.SetSourceAsync(stream);
                picture.Source = bitmap;
            }
            var view = new ContentDialog { XamlRoot = XamlRoot, Title = ArchiveScreenshotText.Title(selected.AnimeTitle),
                Content = picture.Source == null ? Label("找不到此图片文件") : picture, PrimaryButtonText = "关联作品", CloseButtonText = "返回" };
            if (await view.ShowAsync() != ContentDialogResult.Primary) continue;
            var options = (await library.ReadAsync(default)).Select(r => (r.Work.ID, r.Work.Title))
                .Concat((await library.ArchiveQueries.LoadArchivesAsync()).Select(r => (r.Archive.AnimeId, r.Title)))
                .DistinctBy(r => r.Item1).OrderBy(r => r.Title).ToArray();
            var choices = new ListView { ItemsSource = options.Select(o => o.Title).ToArray(), MaxHeight = XamlRoot!.Size.Height * .46 };
            var link = new ContentDialog { XamlRoot = XamlRoot, Title = "关联到作品",
                Content = options.Length == 0 ? Label("先标记一部作品，或从作品详情建立档案。") : choices,
                PrimaryButtonText = "保存", IsPrimaryButtonEnabled = false, CloseButtonText = "取消" };
            choices.SelectionChanged += (_, _) => link.IsPrimaryButtonEnabled = choices.SelectedIndex >= 0;
            if (await link.ShowAsync() == ContentDialogResult.Primary && choices.SelectedIndex >= 0)
            {
                var target = options[choices.SelectedIndex];
                await library.Archive.LinkSharedPictureAsync(selected.ScreenshotId, target.Item1, target.Title);
            }
        }
    }
}
