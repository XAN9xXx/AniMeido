using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AniMeido.Plugin.Bangumi;

public sealed partial class AccountPane
{
    private static SyncBook OpenBook(Profile profile)=>new(AccountDirectory,profile.AccountId);

    private async Task<bool> PickEpisodesAsync(TransferService service,Profile profile,TransferPreview preview,CancellationToken ct)
    {
        var row=preview.Row;
        var progress=await service.ProgressAsync(row,ct);
        if(progress<=0){await Dialog(row.Title,"本地没有播放集数记录。","返回").ShowAsync();return false;}
        int offset=0;
        var history=new Stack<int>();
        while(!ct.IsCancellationRequested)
        {
            var page=await _account!.EpisodesAsync(await CurrentTokensAsync(),row.Subject,offset,ct,true);
            ct.ThrowIfCancellationRequested();
            var panel=new StackPanel{Spacing=6};
            panel.Children.Add(Line($"本地播放到第 {progress} 集。只勾选你实际看完的正片。"));
            var choices=page.Items.Where(e=>e.CanMarkWatched(progress)).Select(ep=>(ep,box:new CheckBox{Content=ep.Label})).ToArray();
            foreach(var (_,box) in choices)panel.Children.Add(box);
            if(choices.Length==0)panel.Children.Add(Line("这一页没有可标为看过的集数。"));
            var prev=new Button{Content="上一页",IsEnabled=history.Count!=0};
            var next=new Button{Content="下一页",IsEnabled=page.HasNext};
            panel.Children.Add(new StackPanel{Orientation=Orientation.Horizontal,Spacing=8,Children={prev,next}});
            var dialog=Dialog(row.Title,Form(panel),"返回");
            dialog.PrimaryButtonText="将勾选分集标为看过";dialog.IsPrimaryButtonEnabled=false;
            foreach(var (_,box) in choices)box.Click+=(_,_)=>dialog.IsPrimaryButtonEnabled=choices.Any(c=>c.box.IsChecked==true);
            int nav=0;
            prev.Click+=(_,_)=>{nav=-1;dialog.Hide();};next.Click+=(_,_)=>{nav=1;dialog.Hide();};
            var result=await dialog.ShowAsync();ct.ThrowIfCancellationRequested();
            if(nav<0){offset=history.Pop();continue;}
            if(nav>0){history.Push(offset);offset+=page.Items.Length;continue;}
            if(result!=ContentDialogResult.Primary)return false;
            var chosen=choices.Where(c=>c.box.IsChecked==true).Select(c=>c.ep).ToArray();
            _transferBusy=false;_message="正在保存分集标记…";Render();
            try{await service.ApplyEpisodesAsync(await ConfirmedTokensAsync(ct),profile.Username,preview,progress,offset,chosen,ct);}
            catch(PreviewChangedException){throw;}
            catch(HttpRequestException e) when(TransferService.Refused(e)){throw;}
            catch(Exception e) when(e is not OutOfMemoryException && !ct.IsCancellationRequested)
            {
                await Dialog("分集","未能确认保存结果。请重新核对分集，不会自动重试。","返回").ShowAsync();
                return false;
            }
            finally{_transferBusy=true;}
            return true;
        }
        return false;
    }

    private async void PendingClick(object sender,RoutedEventArgs args)
    {
        if(_operation!=null || PersonalData==null || _profile is not {AccountId:>0} profile)return;
        using var op=CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _operation=op;_transferBusy=true;_message="";Render();
        try
        {
            var book=OpenBook(profile);
            var entries=book.Pending;
            if(entries.Length==0){_message="没有需要核对的写入。";return;}
            var pick=Choice("选择记录",entries.Select(x=>$"{x.Action}：《{x.Title}》").ToArray(),0);
            var select=Dialog("待核对的写入",pick,"关闭");select.PrimaryButtonText="读取当前结果";
            if(await select.ShowAsync()!=ContentDialogResult.Primary)return;
            var e=entries[pick.SelectedIndex];
            var svc=new TransferService(PersonalData,_account!,new MappingClient(Http),book);
            var preview=await svc.PreviewAsync(await CurrentTokensAsync(),profile.Username,new(e.Id,e.Subject,e.Title,e.Air),op.Token);
            await ReviewPendingAsync(book,e,preview,op.Token);
        }
        catch(Exception e) when(e is not OutOfMemoryException){_message=Failure(e,false);}
        finally{_operation=null;_transferBusy=false;if(!_lifetime.IsCancellationRequested)Render();}
    }

    private async Task ReviewPendingAsync(SyncBook book,PendingTransfer entry,TransferPreview p,CancellationToken ct)
    {
        var panel=new StackPanel{Spacing=8,Children={Line("上次写入没有收到完整确认。"),Line(entry.Expected),
            Line($"当前本地：{LocalLabel(p.Local.Status)}，{ScoreLabel(p.Local.Rating)}"),
            Line(p.Remote==null?"当前 Bangumi：未收藏":$"当前 Bangumi：{AccountClient.CollectionFilters[p.Remote.Type]}，{ScoreLabel(p.Remote.Rate)}")}};
        if(entry.Action=="分集")
        {
            var page=await _account!.EpisodesAsync(await CurrentTokensAsync(),entry.Subject,entry.Offset,ct,true);
            string[] states=["未收藏","想看","看过","抛弃"];
            foreach(var e in page.Items)panel.Children.Add(Line($"{e.Label}：{states[e.Type]}"));
        }
        ct.ThrowIfCancellationRequested();
        var review=Dialog(entry.Title,Form(panel),"保留待核对");
        review.PrimaryButtonText="已核对，移出列表";
        if(await review.ShowAsync()==ContentDialogResult.Primary){ct.ThrowIfCancellationRequested();book.Finish(entry.Id);}
    }
}
