using AniMeido.Contracts.Models;
using AniMeido.Plugin.Base.Models;
using AniMeido.Plugin.Base.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Net;
using Windows.ApplicationModel.DataTransfer;

namespace AniMeido.Shared;

internal sealed class SyncDestination
{
    internal static SyncDestination Cloud { get; } = new("https://api.animeido.com:38443/personal-sync/v1/", "cloud-v1");
    internal static SyncDestination Usb { get; } = new("http://127.0.0.1:18768/", null);
    internal static SyncDestination ForWindows(bool isolated, string? optIn) => isolated && optIn == "1" ? Usb : Cloud;

    internal Uri Address { get; }
    private readonly string? _folder;
    private SyncDestination(string address, string? folder) => (Address, _folder) = (new Uri(address), folder);

    // 旧 USB 安装的凭证和同步基线就在根目录。切到公网时从新目录配对，不搬运任何旧身份。
    internal string DirectoryFor(string root) => _folder == null ? root : Path.Combine(root, _folder);
}

internal sealed class PersonalSyncDialog : ContentDialog, IDisposable
{
    private readonly SqliteConnectionFactory _db;
    private readonly TrackingService? _tracking;
    private readonly MetadataDataSource? _catalog;
    private readonly string _directory, _platform;
    private readonly SyncCredentialFile _secret;
    private readonly HttpClient _http;
    internal Task PendingAction { get; private set; } = Task.CompletedTask;
    private DevicePairing? _pairing;
    private readonly StackPanel _body = new() { Spacing = 10 };
    private readonly TextBlock _message = Text("");
    private readonly ProgressRing _progress = new() { Width = 24, Height = 24, Visibility = Visibility.Collapsed };
    private readonly Dictionary<(int, SyncField), bool> _choices = [];
    private readonly Dictionary<int, string> _titles = [];
    private DeviceSyncPreview? _preview;
    private bool _busy, _disposed;
    public bool Applied { get; private set; }

    internal PersonalSyncDialog(XamlRoot root, SqliteConnectionFactory db, MetadataDataSource? catalog,
        string directory, string platform, SyncDestination destination, Func<byte[], byte[]> protect,
        Func<byte[], byte[]> unprotect, HttpMessageHandler? transport = null, TrackingService? tracking = null)
    {
        _http = new HttpClient(transport ?? new HttpClientHandler { AllowAutoRedirect = false, UseProxy = !destination.Address.IsLoopback })
            { BaseAddress = destination.Address, Timeout = TimeSpan.FromSeconds(15) };
        XamlRoot = root; _db = db; _catalog = catalog; _platform = platform;
        _tracking = tracking;
        _directory = destination.DirectoryFor(directory);
        _secret = new(Path.Combine(_directory, "connection"), protect, unprotect);
        Title = "设备同步"; CloseButtonText = "关闭";
        var outer = new StackPanel { Spacing = 10 };
        outer.Children.Add(_progress);
        outer.Children.Add(_message);
        outer.Children.Add(new ScrollViewer { Content = _body, MaxHeight = Math.Max(150, root.Size.Height * .58),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = outer;
        Closing += (_, e) => { if (_busy) e.Cancel = true; };
        try { _pairing = new(_http, _secret); Home(); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { Recover("本机连接凭证无法读取。可以移除这份凭证后重新配对。"); }
    }

    private static TextBlock Text(string value) => new() { Text = value, TextWrapping = TextWrapping.Wrap };
    private Button Action(string label, Func<Task> run)
    {
        var button = new Button { Content = label, MinHeight = 44 };
        button.Click += async (_, _) => await (PendingAction = RunAsync(run));
        _body.Children.Add(button);
        return button;
    }
    private Task Show(Action draw) { draw(); return Task.CompletedTask; }
    private void Reset(string message = "")
    {
        _body.Children.Clear();
        Notice(message);
    }
    private void Notice(string message)
    {
        _message.Text = message;
        _message.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }
    private async Task RunAsync(Func<Task> action)
    {
        if (_busy || _disposed) return;
        _busy = true; _body.IsHitTestVisible = false; _progress.IsActive = true; _progress.Visibility = Visibility.Visible;
        try { await action(); }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
        { Recover("这台设备已失去访问权限，请移除本机连接后重新配对。"); }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
        { Notice("请求过多，请稍后再试。"); }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.ServiceUnavailable)
        { Notice("同步服务暂时不可用，请稍后再试。"); }
        catch (HttpRequestException) { Notice("未能连接同步服务，请检查网络后重试。"); }
        catch (OperationCanceledException) { Notice("连接超时，请检查网络后重试。"); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        { Notice(ex.Message); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { Notice("这次操作没有完成。请检查连接与本机存储后重试。"); }
        finally { _busy = false; _body.IsHitTestVisible = true; _progress.IsActive = false; _progress.Visibility = Visibility.Collapsed; }
    }

    private void Recover(string message)
    {
        Reset(message);
        Action("移除本机连接", () => Show(() => Confirm("只移除本机凭证，保留追番标记、评分和个人偏好。", "移除", () =>
        {
            _secret.Clear(); _pairing = new(_http, _secret); Home(); return Task.CompletedTask;
        }, () => Recover(message))));
    }
    private void Confirm(string question, string label, Func<Task> apply, Action back)
    {
        Reset(question);
        Action(label, apply);
        Action("取消", () => Show(back));
    }
    private void Home(string message = "")
    {
        _preview = null; _choices.Clear();
        Reset(message);
        _body.Children.Add(Text("配对时，同步服务会登记设备名。确认同步后会上传标记、评分及手动设置的个人偏好。服务端能读取这些记录。"));
        if (_pairing!.Connected)
        {
            _body.Children.Add(Text("已配对"));
            Action("预览同步内容", PreviewAsync);
            Action("连接新设备", ShowInviteAsync);
            Action("管理设备", DevicesAsync);
            Action("断开本机", () => Show(() => Confirm("断开这台设备？本机书架、评分和个人偏好会保留。如果这是最后一台已配对设备，服务器会删除同步空间和其中的记录。", "断开连接",
                async () => { await _pairing.DisconnectAsync(); Home("已断开。"); }, () => Home())));
        }
        else
        {
            var name = new TextBox { Header = "这台设备的名称", Text = _platform, MaxLength = 40 };
            _body.Children.Add(name);
            Action("连接新设备", async () =>
            {
                await _pairing.CreateAsync(Name());
                Home(); // 即使取码失败，重试时也沿用刚保存的设备身份。
                await ShowInviteAsync();
            });
            Action("输入配对码", () => Show(() => Join(Name())));
            string Name() => string.IsNullOrWhiteSpace(name.Text) ? _platform : name.Text.Trim();
        }
    }
    private async Task ShowInviteAsync()
    {
        var code = await _pairing!.InviteAsync();
        Reset("在另一台设备上输入这 6 位数字。5 分钟内有效，只能用一次。");
        var display = Text(string.Join(" ", code.Chunk(3).Select(c => new string(c))));
        display.IsTextSelectionEnabled = true;
        display.FontSize = 26;
        _body.Children.Add(display);
        Action("复制配对码", () => Show(() => { var data = new DataPackage(); data.SetText(code); Clipboard.SetContent(data); Notice("已复制配对码。"); }));
        Back();
    }

    private void Join(string name)
    {
        Reset();
        var input = new TextBox { Header = "另一台设备的 6 位配对码", MaxLength = 12,
            InputScope = new Microsoft.UI.Xaml.Input.InputScope { Names = { new Microsoft.UI.Xaml.Input.InputScopeName
                { NameValue = Microsoft.UI.Xaml.Input.InputScopeNameValue.Number } } } };
        _body.Children.Add(input);
        Action("连接", async () => { await _pairing!.JoinAsync(input.Text, name); Home("已连接。书架尚未同步。"); });
        Back();
    }
    private void Back() => Action("返回", () => Show(() => Home()));
    private async Task DevicesAsync()
    {
        var devices = await _pairing!.DevicesAsync();
        Reset();
        foreach (var device in devices)
        {
            var label = $"{device.Name}（{device.Id[..6]}）";
            if (device.Current) _body.Children.Add(Text($"{label}　这台设备"));
            else Action($"撤销 {label}", () => Show(() => Confirm($"撤销「{label}」的访问权限？该设备将无法继续同步。", "撤销访问",
                async () => { await _pairing.RevokeAsync(device.Id); await DevicesAsync(); }, () => Home())));
        }
        Back();
    }

    private async Task PreviewAsync()
    {
        _preview = await DeviceSyncClient.PreviewAsync(_http, _db, _pairing!.HistoryDirectory(_directory));
        _choices.Clear();
        await PageAsync(0);
    }
    private async Task PageAsync(int page)
    {
        var preview = _preview!;
        const int size = 8;
        var rows = preview.Rows.Skip(page * size).Take(size).ToArray();
        var missing = rows.Where(x => !x.IsHabit).Select(x => x.AnimeId).Distinct().Where(id => !_titles.ContainsKey(id)).ToArray();
        if (_catalog != null && missing.Length != 0)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try
            {
                foreach (var work in await _catalog.GetWorkSummariesAsync(missing, timeout.Token))
                    _titles[work.ID] = work.Title;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or AniMeido.Plugin.Base.Exceptions.MetadataServiceException)
            { /* 查不到作品名也可以继续同步。 */ }
        }
        int total = preview.Rows.Count, conflicts = preview.Rows.Count(x => x.Conflict);
        var summary = total == 0 ? "可同步的标记、评分和个人偏好已一致。" : $"共 {total} 项变化，{conflicts} 项需要选择。";
        if (preview.LocalOnlyCount > 0)
            summary += $"有 {preview.LocalOnlyCount} 部旧作品尚未匹配，相关记录只保留在本机。";
        Reset(summary);
        var confirm = new Button { Content = total == 0 ? "确认一致" : "确认同步", MinHeight = 44, IsEnabled = _choices.Count == conflicts };
        foreach (var row in rows)
        {
            var title = Text(row.IsHabit ? "个人习惯" : _titles.GetValueOrDefault(row.AnimeId) ?? $"作品 {row.AnimeId}");
            title.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold; _body.Children.Add(title);
            var text = new SyncDifferencePresentation(row);
            _body.Children.Add(Text(text.Comparison));
            if (text.Outcome is { } outcome)
                _body.Children.Add(Text(outcome));
            else
            {
                var key = (row.AnimeId, row.Field);
                var choice = new ComboBox { PlaceholderText = "选择要保留的值", Items = { text.LocalOption, text.RemoteOption },
                    SelectedIndex = _choices.TryGetValue(key, out var remote) ? remote ? 1 : 0 : -1 };
                choice.SelectionChanged += (_, _) =>
                {
                    if (choice.SelectedIndex < 0) return;
                    _choices[key] = choice.SelectedIndex == 1;
                    confirm.IsEnabled = _choices.Count == conflicts;
                };
                _body.Children.Add(choice);
            }
        }
        if (page > 0) Action("上一页", () => PageAsync(page - 1));
        if ((page + 1) * size < total) Action("下一页", () => PageAsync(page + 1));
        _body.Children.Add(Text("确认后会上传全部可同步的标记、评分和个人偏好（看完习惯、评分分界、整体态度和是否用于推测口味），包括没有变化的作品。不上传推断出的画像。"));
        _body.Children.Add(confirm);
        confirm.Click += async (_, _) => await (PendingAction = RunAsync(async () =>
        {
            // 写入开始后，无论结果如何都不重用这份预览。
            var decisions = new Dictionary<(int, SyncField), bool>(_choices);
            preview.ValidateHabitChoices(decisions);
            Home();
            await DeviceSyncClient.ConfirmAsync(_http, _db, preview, decisions, tracking: _tracking);
            Applied = true; Home("同步完成。");
        }));
        Action("取消", () => Show(() => Home()));

    }

    public new void Dispose() { _disposed = true; _http.Dispose(); base.Dispose(); }
}

internal sealed class SyncDifferencePresentation
{
    private readonly string _local;
    private readonly string _remote;

    public string Comparison { get; }
    public string? Outcome { get; }
    public string LocalOption => $"保留本机：{_local}";
    public string RemoteOption => $"采用同步空间：{_remote}";

    public SyncDifferencePresentation(SyncDifference row)
    {
        var field = row.Field switch
        {
            SyncField.Mark => "标记",
            SyncField.Rating => "评分",
            SyncField.Attitude => "整体态度",
            SyncField.ExcludeFromLearning => "用这部推测口味",
            SyncField.Completion => "看完习惯",
            SyncField.LikeFrom => "喜欢的最低分",
            SyncField.DislikeThrough => "不喜欢的最高分",
            _ => throw new InvalidOperationException("请升级应用后重新预览。")
        };

        _local = Value(row.Field, row.Local);
        _remote = Value(row.Field, row.Remote);
        Comparison = $"{field}　　本机：{_local}　　同步空间：{_remote}";
        if (!row.Conflict)
            Outcome = row.Proposed == null ? $"将清除{field}" : $"同步后：{Value(row.Field, row.Proposed)}";
    }

    private static string Value(SyncField field, double? value) => value == null ? "未设置" : field switch
    {
        SyncField.Rating or SyncField.LikeFrom or SyncField.DislikeThrough => $"{value:0.#} 分",
        SyncField.Attitude => (WorkAttitude)(int)value switch
        {
            WorkAttitude.Like => "喜欢", WorkAttitude.Dislike => "不喜欢", _ => "无感"
        },
        SyncField.ExcludeFromLearning => value == 1 ? "否" : "是",
        SyncField.Completion => (CompletionHabit)(int)value switch
        {
            CompletionHabit.UsuallyLike => "看完通常代表喜欢", CompletionHabit.Ignore => "不据此推测", _ => "仅作参考"
        },
        SyncField.Mark => (AnimeTrackingStatus)(int)value switch
        {
            AnimeTrackingStatus.Watching => "追番",
            AnimeTrackingStatus.PlanToWatch => "补番",
            AnimeTrackingStatus.NotInterested => "不感兴趣",
            AnimeTrackingStatus.Following => "关注",
            AnimeTrackingStatus.Completed => "看完",
            AnimeTrackingStatus.Dropped => "弃坑",
            AnimeTrackingStatus.Blocked => "屏蔽",
            _ => "未知标记",
        },
        _ => throw new InvalidOperationException("请升级应用后重新预览。")
    };
}
