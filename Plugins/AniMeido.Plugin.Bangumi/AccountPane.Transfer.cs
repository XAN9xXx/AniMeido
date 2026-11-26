using AniMeido.Contracts.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AniMeido.Plugin.Bangumi;

public sealed partial class AccountPane
{
    private static readonly AnimeTrackingStatus[] ImportStates=[AnimeTrackingStatus.Following,AnimeTrackingStatus.Watching,
        AnimeTrackingStatus.PlanToWatch,AnimeTrackingStatus.Completed,AnimeTrackingStatus.Dropped];
    private static string LocalLabel(AnimeTrackingStatus? s)=>TransferRules.LocalLabel(s);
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
        bool writing=false;
        int applied=0;
        try
        {
            var book=OpenBook(profile);
            var service=new TransferService(PersonalData,_account!,new MappingClient(Http),book);
            int cursor=0;
            var back=new Stack<int>();
            while(!op.IsCancellationRequested)
            {
                _message="正在核对收藏…";Render();
                var page=await service.PageAsync(import,await CurrentTokensAsync(),profile.Username,cursor,op.Token);
                op.Token.ThrowIfCancellationRequested();
                var titles=page.Rows.Select(r=>$"{r.Title}  (#{r.Subject})").ToArray();
                var pick=Choice("选择作品",titles,titles.Length==0?-1:0);
                var previous=new Button{Content="上一页",IsEnabled=back.Count>0};
                var next=new Button{Content="下一页",IsEnabled=page.Next.HasValue};
                var panel=new StackPanel{Spacing=8,Children={Line($"第 {back.Count+1} 页"),pick}};
                if(titles.Length==0)panel.Children.Add(Line("这一页没有可核对的作品。"));
                if(page.Skipped!=0)panel.Children.Add(Line($"跳过 {page.Skipped} 部：没有唯一对应作品，或标记不参与同步。"));
                panel.Children.Add(new StackPanel{Orientation=Orientation.Horizontal,Spacing=8,Children={previous,next}});
                var choose=Dialog(direction,Form(panel),"结束");
                choose.PrimaryButtonText="核对这部作品";choose.IsPrimaryButtonEnabled=titles.Length>0;
                int nav=0;
                previous.Click+=(_,_)=>{nav=-1;choose.Hide();};next.Click+=(_,_)=>{nav=1;choose.Hide();};
                var result=await choose.ShowAsync();
                op.Token.ThrowIfCancellationRequested();
                if(nav<0){cursor=back.Pop();continue;}
                if(nav>0){back.Push(cursor);cursor=page.Next!.Value;continue;}
                if(result!=ContentDialogResult.Primary)break;
                var row=page.Rows[pick.SelectedIndex];
                var preview=await service.PreviewAsync(await CurrentTokensAsync(),profile.Username,row,op.Token);
                var pending=book.Pending.FirstOrDefault(x=>x.Id==row.Id);
                if(pending!=null){await ReviewPendingAsync(book,pending,preview,op.Token);continue;}
                var selection=await ConfirmTransferAsync(import,preview);
                if(selection==null)continue;
                op.Token.ThrowIfCancellationRequested();
                if(selection.Episodes)
                {
                    if(await PickEpisodesAsync(service,profile,preview,op.Token))applied++;
                    continue;
                }
                var tokens=await ConfirmedTokensAsync(op.Token);
                writing=true;_transferBusy=false;_message="正在保存已确认的变更…";Render();
                await service.ApplyAsync(import,tokens,profile.Username,preview,selection,op.Token);
                writing=false;_transferBusy=true;applied++;
                var done=Dialog(direction,$"已保存《{row.Title}》。","结束");
                done.PrimaryButtonText="继续核对";
                if(await done.ShowAsync()!=ContentDialogResult.Primary)break;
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
        finally{_operation=null;_transferBusy=false;if(!_lifetime.IsCancellationRequested)Render();}
    }
    private async Task<TransferChoice?> ConfirmTransferAsync(bool import,TransferPreview p)
    {
        var remote=p.Remote;var local=p.Local;
        if(import && remote==null){await Dialog("导入收藏","Bangumi 上已没有这条收藏。","返回").ShowAsync();return null;}
        var panel=new StackPanel{Spacing=8};
        string br=remote==null?"尚无收藏":AccountClient.CollectionFilters[remote.Type];
        panel.Children.Add(Line($"本地：{LocalLabel(local.Status)}，{ScoreLabel(local.Rating)}"));
        panel.Children.Add(Line($"Bangumi：{br}，{ScoreLabel(remote?.Rate)}"));
        var state=new CheckBox();var score=new CheckBox();ComboBox? mapping=null;
        bool unknownDate=false;
        int? push=TransferRules.RemoteType(local.Status,p.Row.Air,DateOnly.FromDateTime(DateTime.Today));
        if(import)
        {
            int suggested=remote!.Type switch{2=>3,5=>4,_=>-1};
            state.Content="导入标记";state.IsChecked=local.Status==null && suggested>=0;
            score.Content=$"本地评分改为 {ScoreLabel(remote.Rate)}";score.IsEnabled=(local.Rating??0)!=remote.Rate;
            score.IsChecked=score.IsEnabled && !local.Rating.HasValue;
            mapping=Choice("本地标记",ImportStates.Select(s=>LocalLabel(s)).ToArray(),suggested);
            panel.Children.Add(mapping);
            if(suggested<0)panel.Children.Add(Line("这个状态没有唯一对应，请手动选择，或只导入评分。"));
        }
        else
        {
            if(remote==null)panel.Children.Add(Line("将在 Bangumi 新建收藏，仅自己可见。"));
            else panel.Children.Add(Line(remote.Private?"保留「仅自己可见」。":"保留公开状态。"));
            unknownDate=push==null && local.Status==AnimeTrackingStatus.Watching;
            if(unknownDate)
            {
                mapping=Choice("开播日期不明，请选目标状态",new[]{"想看","在看"},-1);
                panel.Children.Add(mapping);
            }
        }
        panel.Children.Add(state);panel.Children.Add(score);
        var note=Line("");panel.Children.Add(note);
        var dialog=Dialog(p.Row.Title,Form(panel),"返回");
        dialog.PrimaryButtonText=import?"确认写入本地":"确认写入 Bangumi";
        if(!import && remote!=null)dialog.SecondaryButtonText="核对分集";
        bool configuring=false;
        void Update()
        {
            if(configuring)return;
            if(import)
                dialog.IsPrimaryButtonEnabled=(state.IsChecked==true || score.IsChecked==true) &&
                    (state.IsChecked!=true || mapping!.SelectedIndex>=0);
            else dialog.IsPrimaryButtonEnabled=(score.IsChecked==true || state.IsChecked==true) &&
                    (remote!=null||state.IsChecked==true) && push.HasValue;
        }
        void RefreshPush()
        {
            configuring=true;
            if(unknownDate)push=mapping!.SelectedIndex switch{0=>1,1=>3,_=>null};
            var fields=TransferRules.Push(local,push??0,p.Last,remote?.Type,remote?.Rate);
            state.Content=push.HasValue?$"Bangumi 状态改为「{AccountClient.CollectionFilters[push.Value]}」":"选择目标状态";
            score.Content=$"Bangumi 评分改为 {ScoreLabel(TransferRules.Score(local.Rating))}";
            state.IsEnabled=push.HasValue&&fields.Status;
            score.IsEnabled=push.HasValue&&fields.Score;
            state.IsChecked=state.IsEnabled&&!fields.Conflict;score.IsChecked=score.IsEnabled&&!fields.Conflict;
            note.Text=fields.Conflict?"Bangumi 记录在上次同步后改过。只有勾选的字段会被覆盖。":
                !fields.Status&&!fields.Score?"没有需要推送的变化。":"";
            configuring=false;Update();
        }
        if(!import)RefreshPush();
        if(mapping!=null)mapping.SelectionChanged+=(_,_)=>{if(import){state.IsChecked=mapping.SelectedIndex>=0;Update();}else RefreshPush();};
        state.Click+=(_,_)=>Update();score.Click+=(_,_)=>Update();Update();
        var result=await dialog.ShowAsync();
        if(result==ContentDialogResult.Secondary)return new(false,false,null,null,true);
        if(result!=ContentDialogResult.Primary)return null;
        return new(state.IsChecked==true,score.IsChecked==true,import&&mapping!.SelectedIndex>=0?ImportStates[mapping.SelectedIndex]:null,push);
    }
}
