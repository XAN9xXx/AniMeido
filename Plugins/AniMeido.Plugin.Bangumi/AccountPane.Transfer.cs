using AniMeido.Contracts.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AniMeido.Plugin.Bangumi;

public sealed partial class AccountPane
{
    private static string ScoreLabel(double? value)=>value is null or 0?"无评分":$"{value:0.#} 分";
    private static TextBlock Line(string text)=>new(){Text=text,TextWrapping=TextWrapping.Wrap};
    private async void ImportClick(object sender,RoutedEventArgs e)=>await TransferAsync(true);
    private async void PushClick(object sender,RoutedEventArgs e)=>await TransferAsync(false);

    private async Task TransferAsync(bool import)
    {
        if(_operation!=null || PersonalData==null || _profile is not {AccountId:>0} profile)return;
        using var op=CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _operation=op;_transferBusy=true;
        string direction=import?"从 Bangumi 导入":"推送到 Bangumi";
        StartTask(direction,import?ImportEntry:PushEntry);
        bool writing=false;
        int applied=0;
        try
        {
            var book=OpenBook(profile);
            var service=new TransferService(PersonalData,_account!,new MappingClient(Http),book);
            int cursor=0;
            var back=new Stack<int>();
            string? receipt=null;
            while(!op.IsCancellationRequested)
            {
                _message="正在核对收藏…";Render();
                var page=await service.PageAsync(import,await CurrentTokensAsync(),profile.Username,cursor,op.Token);
                op.Token.ThrowIfCancellationRequested();
                TransferRow? row=null;
                var previous=new Button{Content="上一页",IsEnabled=back.Count>0};
                var next=new Button{Content="下一页",IsEnabled=page.Next.HasValue};
                var panel=new StackPanel{Spacing=8};
                if(receipt!=null){panel.Children.Add(Line(receipt));receipt=null;}
                if(page.Rows.Length==0)panel.Children.Add(Line("这一页没有可核对的作品。"));
                if(page.Skipped!=0)panel.Children.Add(Line($"跳过 {page.Skipped} 部：没有唯一对应作品，或标记不参与同步。"));
                var choose=Step("选择要核对的作品",panel,"结束");
                foreach(var item in page.Rows)
                    panel.Children.Add(EntryButton(item.Title,()=>{row=item;choose.Hide();}));
                panel.Children.Add(new StackPanel{Orientation=Orientation.Horizontal,Spacing=8,Children={previous,Line($"第 {back.Count+1} 页"),next}});
                int nav=0;
                previous.Click+=(_,_)=>{nav=-1;choose.Hide();};next.Click+=(_,_)=>{nav=1;choose.Hide();};
                await choose.ShowAsync();
                op.Token.ThrowIfCancellationRequested();
                if(nav<0){cursor=back.Pop();continue;}
                if(nav>0){back.Push(cursor);cursor=page.Next!.Value;continue;}
                if(row==null)break;
                var preview=await service.PreviewAsync(await CurrentTokensAsync(),profile.Username,row,op.Token);
                var pending=book.Pending.FirstOrDefault(x=>x.Id==row.Id);
                if(pending!=null){await ReviewPendingAsync(book,pending,preview,op.Token);continue;}
                var selection = import ? await ConfirmImportAsync(preview) : await ConfirmPushAsync(preview);
                if(selection==null)continue;
                op.Token.ThrowIfCancellationRequested();
                if(selection.Episodes)
                {
                    if(await PickEpisodesAsync(service,profile,preview,op.Token)){applied++;receipt=$"已保存《{row.Title}》的分集标记。";}
                    continue;
                }
                var tokens=await ConfirmedTokensAsync(op.Token);
                writing=true;_transferBusy=false;_message="正在保存已确认的变更…";Render();
                await service.ApplyAsync(import,tokens,profile.Username,preview,selection,op.Token);
                writing=false;_transferBusy=true;applied++;
                receipt=$"已保存《{row.Title}》。";
            }
            _message=applied==0?"":$"已确认并保存 {applied} 部作品。";
        }
        catch(PreviewChangedException e){_message=e.Message;}
        catch(HttpRequestException e) when(TransferService.Refused(e)){_message=Failure(e,writing);}
        catch(OperationCanceledException) when(op.IsCancellationRequested && !writing){_message="已取消读取。";}
        catch(Exception e) when(e is not OutOfMemoryException)
        {
            _message=writing?"保存结果未完全确认。请重新核对两端的状态和评分；不会自动重试。":Failure(e,false);
        }
        finally{_operation=null;_transferBusy=false;FinishTask();}
    }

    private async Task<TransferChoice?> ConfirmImportAsync(TransferPreview preview)
    {
        if (preview.Remote is not { } remote)
        {
            await Step("导入收藏", "Bangumi 上已没有这条收藏。").ShowAsync();
            return null;
        }

        var plan = new ImportPlan(preview.Local, remote);
        var options = TransferRules.LocalStates;
        int suggested = plan.SuggestedStatus is { } status ? options.IndexOf(status) : -1;
        var mapping = Choice("本地标记", options.Select(s => TransferRules.LocalLabel(s)).ToArray(), suggested);
        var state = new CheckBox { Content = "导入标记", IsChecked = plan.SelectStatus };
        var score = new CheckBox
        {
            Content = $"本地评分改为 {ScoreLabel(remote.Rate)}",
            IsEnabled = plan.CanSetScore,
            IsChecked = plan.SelectScore,
        };
        var panel = new StackPanel { Spacing = 8, Children = { Comparison(preview, true), mapping } };
        if (suggested < 0)
            panel.Children.Add(Line("这个状态没有唯一对应，请手动选择，或只导入评分。"));
        panel.Children.Add(state);
        panel.Children.Add(score);
        var dialog = Step(preview.Row.Title, panel);
        dialog.PrimaryButtonText = "确认写入本地";

        AnimeTrackingStatus? Selected() => mapping.SelectedIndex >= 0 ? options[mapping.SelectedIndex] : null;
        void Update() => dialog.IsPrimaryButtonEnabled =
            ImportPlan.CanConfirm(state.IsChecked == true, score.IsChecked == true, Selected());

        mapping.SelectionChanged += (_, _) =>
        {
            state.IsChecked = mapping.SelectedIndex >= 0;
            Update();
        };
        state.Click += (_, _) => Update();
        score.Click += (_, _) => Update();
        Update();

        return await dialog.ShowAsync() == ContentDialogResult.Primary
            ? new(state.IsChecked == true, score.IsChecked == true, Selected(), null)
            : null;
    }

    private async Task<TransferChoice?> ConfirmPushAsync(TransferPreview preview)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var plan = PushPlan.For(preview, today);
        var panel = new StackPanel { Spacing = 8, Children = { Comparison(preview, false) } };
        panel.Children.Add(Line(preview.Remote switch
        {
            null => "将在 Bangumi 新建收藏，仅自己可见。",
            { Private: true } => "保留「仅自己可见」。",
            _ => "保留公开状态。",
        }));

        var state = new CheckBox();
        var score = new CheckBox();
        var note = Line("");
        var dialog = Step(preview.Row.Title, panel);
        dialog.PrimaryButtonText = "确认写入 Bangumi";
        if (preview.Remote != null)
            dialog.SecondaryButtonText = "核对分集";

        void Update() => dialog.IsPrimaryButtonEnabled =
            plan.CanConfirm(state.IsChecked == true, score.IsChecked == true);

        void Refresh()
        {
            state.Content = plan.Target is { } target
                ? $"Bangumi 状态改为「{AccountClient.CollectionFilters[target]}」"
                : "选择目标状态";
            score.Content = $"Bangumi 评分改为 {ScoreLabel(plan.Rate)}";
            state.IsEnabled = plan.CanSetStatus;
            score.IsEnabled = plan.CanSetScore;
            state.IsChecked = state.IsEnabled && !plan.Fields.Conflict;
            score.IsChecked = score.IsEnabled && !plan.Fields.Conflict;
            note.Text = plan.Fields.Conflict ? "Bangumi 记录在上次同步后改过。只有勾选的字段会被覆盖。"
                : !plan.Fields.Status && !plan.Fields.Score ? "没有需要推送的变化。" : "";
            Update();
        }

        if (plan.NeedsMapping)
        {
            var options = PushPlan.WatchingTargets;
            var mapping = Choice("开播日期不明，请选目标状态",
                options.Select(type => AccountClient.CollectionFilters[type]).ToArray(), -1);
            panel.Children.Add(mapping);
            mapping.SelectionChanged += (_, _) =>
            {
                int? chosen = mapping.SelectedIndex >= 0 ? options[mapping.SelectedIndex] : null;
                plan = PushPlan.For(preview, today, chosen);
                Refresh();
            };
        }
        panel.Children.Add(state);
        panel.Children.Add(score);
        panel.Children.Add(note);
        state.Click += (_, _) => Update();
        score.Click += (_, _) => Update();
        Refresh();

        return await dialog.ShowAsync() switch
        {
            ContentDialogResult.Primary => new(state.IsChecked == true, score.IsChecked == true, null, plan.Target),
            ContentDialogResult.Secondary => new(false, false, null, null, Episodes: true),
            _ => null,
        };
    }
}
