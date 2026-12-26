using System.Text.Json;
using AniMeido.Plugin.Base.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace AniMeido.Plugin.Base.Views;

public sealed partial class FeedbackSettingsPage : Page
{
    private readonly HttpClient _http;
    private readonly Controls.DesktopSectionMotion _stepMotion = new();
    private FeedbackAttachment? _image, _log;
    private FeedbackSubmission? _draft;
    private bool _busy;
    internal Task PendingOperation { get; private set; } = Task.CompletedTask;
    internal Func<FileOpenPicker, Task<string?>> ShowPickerAsync { get; set; }
        = async picker => (await picker.PickSingleFileAsync())?.Path;

    public FeedbackSettingsPage() : this(FeedbackSubmission.Client) { }

    internal FeedbackSettingsPage(HttpClient http)
    {
        _http = http;
        InitializeComponent();
        ReviewHeading.Text = http.BaseAddress?.IsLoopback == true ? "确认发送到本机收件箱" : "确认发送给 AniMeido 开发者";
    }

    private Task<string?> PickAsync(bool log)
    {
        var picker = new FileOpenPicker();
        if (log) picker.FileTypeFilter.Add("*");
        else foreach (var ext in FeedbackAttachment.ImageExtensions) picker.FileTypeFilter.Add(ext);
        return ShowPickerAsync(picker);
    }

    private void OnChooseImage(object sender, RoutedEventArgs e) => PendingOperation = ChooseAsync(false);
    private void OnChooseLog(object sender, RoutedEventArgs e) => PendingOperation = ChooseAsync(true);
    private async Task ChooseAsync(bool log)
    {
        if (_busy) return;
        _busy = true;
        SetAttachmentActions(false);
        try
        {
            string? path;
            try { path = await PickAsync(log); }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or InvalidOperationException or System.Runtime.InteropServices.COMException)
            { Message("文件选择窗口暂时无法打开，请重试。"); return; }
            if (path is null || !IsLoaded) return;
            var file = await FeedbackAttachment.ReadAsync(path, log);
            if (!IsLoaded) return;
            if (log) _log = file; else _image = file;
            UpdateFiles();
            Status.IsOpen = false;
        }
        catch (InvalidDataException error) { Message(error.Message); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        { Message("未能读取附件，请重新选择。"); }
        finally { SetAttachmentActions(true); _busy = false; }
    }

    private void SetAttachmentActions(bool enabled)
        => AddImage.IsEnabled = AddLog.IsEnabled = RemoveImage.IsEnabled = RemoveLog.IsEnabled = ReviewButton.IsEnabled = enabled;

    private void UpdateFiles()
    {
        ImageName.Text = _image?.Name ?? "";
        LogName.Text = _log?.Name ?? "";
        ImageRow.Visibility = _image is null ? Visibility.Collapsed : Visibility.Visible;
        LogRow.Visibility = _log is null ? Visibility.Collapsed : Visibility.Visible;
    }
    private void OnRemoveImage(object sender, RoutedEventArgs e) { _image = null; UpdateFiles(); }
    private void OnRemoveLog(object sender, RoutedEventArgs e) { _log = null; UpdateFiles(); }

    private void OnReview(object sender, RoutedEventArgs e)
    {
        var description = DescriptionBox.Text.Trim();
        if (description.Length == 0) { Message("请先填写描述。"); return; }
        var category = CategoryBox.SelectedIndex == 1 ? "idea" : "problem";
        var files = new[] { _image, _log }.OfType<FeedbackAttachment>().ToArray();
        // 返回修改但没有更改内容时，保留原请求编号，回执丢失也不会重收一份。
        if (_draft is null || _draft.Description != description || _draft.Category != category || !_draft.Attachments.SequenceEqual(files))
            _draft = new(Guid.NewGuid(), category, description, files);
        ReviewCategory.Text = category == "idea" ? "功能建议" : "遇到问题";
        ReviewDescription.Text = description;
        ReviewFiles.Text = files.Length == 0 ? "附件：无" : "附件：" + string.Join("、", files.Select(f => f.Name));
        LogPreview.Text = _log?.ReadLog() ?? "";
        LogPreview.Visibility = _log is null ? Visibility.Collapsed : Visibility.Visible;
        ShowStep(ReviewPanel);
    }
    private void OnEdit(object sender, RoutedEventArgs e) => ShowStep(Editor);

    private void ShowStep(StackPanel step)
    {
        if (step.Visibility == Visibility.Visible) return;
        Editor.Visibility = step == Editor ? Visibility.Visible : Visibility.Collapsed;
        ReviewPanel.Visibility = step == ReviewPanel ? Visibility.Visible : Visibility.Collapsed;
        SuccessPanel.Visibility = step == SuccessPanel ? Visibility.Visible : Visibility.Collapsed;
        Status.IsOpen = false;
        if (!IsLoaded) return;
        FeedbackScroll.ChangeView(null, 0, null, disableAnimation: true);
        _stepMotion.Play(step, backward: step == Editor);
        // 长预览若围绕整段正文的中心缩放，首帧会把确认标题推到视口下方。
        if (step.RenderTransform != null) step.RenderTransformOrigin = new(.5, 0);
    }

    private void OnSend(object sender, RoutedEventArgs e)
    {
        if (!_busy && _draft is not null && ReviewPanel.Visibility == Visibility.Visible)
            PendingOperation = SendAsync(_draft);
    }
    private async Task SendAsync(FeedbackSubmission draft)
    {
        _busy = true;
        SendButton.IsEnabled = EditButton.IsEnabled = false;
        Status.IsOpen = false;
        try
        {
            ReceiptBox.Text = await draft.SendAsync(_http);
            ShowStep(SuccessPanel);
            Message("已收到反馈。", InfoBarSeverity.Success);
        }
        catch (InvalidDataException error) { Message(error.Message); }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or JsonException)
        { Message("没有收到反馈编号，请用当前内容重试。"); }
        finally { SendButton.IsEnabled = EditButton.IsEnabled = true; _busy = false; }
    }
    private void OnNew(object sender, RoutedEventArgs e)
    {
        _draft = null;
        _image = _log = null;
        UpdateFiles();
        CategoryBox.SelectedIndex = 0;
        DescriptionBox.Text = ReviewDescription.Text = ReviewFiles.Text = LogPreview.Text = ReceiptBox.Text = "";
        ShowStep(Editor);
    }
    private void Message(string text, InfoBarSeverity severity = InfoBarSeverity.Warning)
    {
        Status.Message = text;
        Status.Severity = severity;
        Status.IsOpen = true;
    }
}
