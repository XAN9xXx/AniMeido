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
                    var archive = _library.Archive;
                    var rows = await archive.GetArchiveListAsync();
                    var stats = await archive.GetStatisticsAsync();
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
                        PrimaryButtonText = rows.Count == 0 ? "" : "打开档案", IsPrimaryButtonEnabled = false, CloseButtonText = "关闭" };
                    list.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = list.SelectedItem != null;
                    if (await dialog.ShowAsync() != ContentDialogResult.Primary || list.SelectedItem is not ArchiveListItem selected) return;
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
            var entries = await archive.GetEntriesAsync(id);
            var body = new StackPanel { Spacing = 10 };
            body.Children.Add(Label("作品笔记", 18));
            body.Children.Add(Label(string.IsNullOrWhiteSpace(record?.SummaryNote) ? "暂无笔记" : record.SummaryNote));
            body.Children.Add(Label($"观看感想　{entries.Count}", 18));
            var entryList = new ListView { ItemsSource = entries, DisplayMemberPath = nameof(ArchiveEntry.Body),
                IsItemClickEnabled = true, SelectionMode = ListViewSelectionMode.None, MaxHeight = XamlRoot!.Size.Height * .28 };
            body.Children.Add(entryList);
            var view = new ContentDialog { XamlRoot = XamlRoot, Title = title, Content = new ScrollViewer { Content = body,
                MaxHeight = XamlRoot!.Size.Height * .55 }, PrimaryButtonText = "编辑笔记", SecondaryButtonText = "写感想", CloseButtonText = "返回" };
            ArchiveEntry? editing = null;
            entryList.ItemClick += (_, e) => { editing = (ArchiveEntry)e.ClickedItem; view.Hide(); };
            var action = await view.ShowAsync();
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
            edit.IsPrimaryButtonEnabled = note || !string.IsNullOrWhiteSpace(editor.Text);
            editor.TextChanged += (_, _) => edit.IsPrimaryButtonEnabled = note || !string.IsNullOrWhiteSpace(editor.Text);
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
}
