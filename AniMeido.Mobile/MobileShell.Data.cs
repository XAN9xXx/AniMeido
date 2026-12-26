using AniMeido.Plugin.Base.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AniMeido.Mobile;

public sealed partial class MobileShell
{
    private async Task DataMessageAsync(string title, string details) =>
        await new ContentDialog { XamlRoot = XamlRoot, Title = title, Content = details, CloseButtonText = "关闭" }.ShowAsync();

    private async void OpenDataManagement(object sender, RoutedEventArgs e)
    {
        if (_markOpen || _library == null || Activity is not MainActivity host) return;
        _markOpen = true;
        var file = Path.Combine(host.CacheDir!.AbsolutePath, $"{Guid.NewGuid():N}.zip");
        bool restored = false;
        try
        {
            var choice = await new ContentDialog { XamlRoot = XamlRoot, Title = "数据管理",
                Content = "备份本机追番、评分、看番习惯、作品偏好、档案、图片和补番计划。设备配对凭证不在备份中。",
                PrimaryButtonText = "导出备份", SecondaryButtonText = "从备份恢复", CloseButtonText = "取消" }.ShowAsync();
            if (choice == ContentDialogResult.None) return;
            bool create = choice == ContentDialogResult.Primary;
            if (create)
            {
                SetBusy(PageBusy, true);
                await _library.ExportPortableAsync(file);
                SetBusy(PageBusy, false);
            }
            var uri = await host.PickBackupAsync(create);
            if (uri == null) return;
            var resolver = host.ContentResolver!;
            SetBusy(PageBusy, true);
            if (create)
            {
                await Task.Run(async () =>
                {
                    await using var output = resolver.OpenOutputStream(uri, "wt") ?? throw new IOException();
                    await using var source = File.OpenRead(file);
                    await source.CopyToAsync(output);
                });
                SetBusy(PageBusy, false);
                await DataMessageAsync("备份已导出", "已写入所选文件。");
            }
            else
            {
                await Task.Run(async () =>
                {
                    await using var input = resolver.OpenInputStream(uri) ?? throw new IOException();
                    await using var destination = File.Create(file);
                    await MobileLibrary.CopyLimitedAsync(input, destination, MobileLibrary.MaxPortableBytes);
                });
                var info = await MobileLibrary.PreviewPortableAsync(file);
                SetBusy(PageBusy, false);
                var confirm = new ContentDialog { XamlRoot = XamlRoot, Title = "确认合并到本机？",
                    Content = $"标记 {info.Marks}　档案 {info.Archives}　感想 {info.Entries}　图片 {info.Images}\n计划 {info.Plans}　提醒 {info.Reminders}　作品偏好 {info.WorkPreferences}\n\n"
                        + (info.HasHabits ? "将使用备份中的看番习惯。" : "")
                        + "同一条记录以备份为准。本机独有的记录保留，设备配对不变。",
                    PrimaryButtonText = "确认恢复", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Close };
                if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
                SetBusy(PageBusy, true);
                await _library.RestorePortableAsync(file);
                restored = true;
                await PlanAlarms.RestoreAsync(host, _library);
                await RenderAsync();
                await DataMessageAsync("恢复完成", "记录已合并到本机。");
            }
        }
        catch (ArchiveBundleRollbackException ex) { await DataMessageAsync("恢复中断，请保留本机备份", ex.Message); }
        catch (Exception ex) when (CanRetry(ex) || ex is InvalidDataException or ArgumentException or FormatException
            or Java.Lang.RuntimeException or Java.IO.IOException or NotSupportedException)
        {
            await DataMessageAsync(restored ? "数据已恢复" : "操作未完成",
                restored ? "请重新打开应用以刷新书架和提醒。" : "请检查文件格式、大小、可用空间和文件访问权限，再重试。");
        }
        finally { SetBusy(PageBusy, false); _markOpen = false; File.Delete(file); }
    }
}
