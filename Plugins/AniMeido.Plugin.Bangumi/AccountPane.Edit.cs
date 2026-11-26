using System.Net;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AniMeido.Plugin.Bangumi;

public sealed partial class AccountPane
{
    private async Task<Tokens> CurrentTokensAsync()
    {
        var tokens=_store!.Load() ?? throw new InvalidDataException();
        if(tokens.Expires<=DateTimeOffset.UtcNow.AddMinutes(1))
        {
            tokens=await _account!.RefreshAsync(tokens,_lifetime.Token);
            _store.Save(tokens);
        }
        return tokens;
    }

    private async Task<Tokens> ConfirmedTokensAsync(CancellationToken ct)
    {
        var tokens=await CurrentTokensAsync();
        await _account!.VerifyOwnerAsync(tokens,_profile?.AccountId??0,ct);
        return tokens;
    }

    private ContentDialog Dialog(string title,object body,string close="取消") => new()
    {
        XamlRoot=XamlRoot,Title=title,Content=body,CloseButtonText=close,DefaultButton=ContentDialogButton.Close
    };
    private static ScrollViewer Form(Panel panel)=>new(){Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    private static ComboBox Choice(string header,object items,int index)=>new(){Header=header,ItemsSource=items,SelectedIndex=index,HorizontalAlignment=HorizontalAlignment.Stretch};
    private static bool ExpectedAccountFailure(Exception e)=>e is InvalidDataException or System.Runtime.InteropServices.COMException or HttpRequestException or IOException or InvalidOperationException or
        ArgumentException or JsonException or FormatException or KeyNotFoundException or OperationCanceledException or RelayAuthorizationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException;
    private static string Failure(Exception e,bool writing) => e switch
    {
        HttpRequestException {StatusCode:HttpStatusCode.Forbidden}=>"Bangumi 没有允许这项操作，请检查收藏权限。",
        HttpRequestException {StatusCode:HttpStatusCode.Unauthorized}=>"授权已失效，请返回账号页重新连接。",
        HttpRequestException {StatusCode:HttpStatusCode.TooManyRequests}=>"请求过于频繁，请稍后再试。",
        RelayAuthorizationException r=>r.Message,
        OperationCanceledException when !writing=>"读取超时，请重试。",
        _ when writing=>"未能确认保存结果。请先重新读取 Bangumi 记录，不要重复提交。",
        _=>"读取失败，请检查网络后重试。"
    };

    private async void EditClick(object sender,RoutedEventArgs args)
    {
        if(sender is not FrameworkElement {DataContext:CollectionItem item} || _operation!=null || !_browsing) return;
        using var op=CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _operation=op;
        bool writing=false, reload=false;
        Library.IsHitTestVisible=false;
        try
        {
            var mark=item.Mark;
            var state=Choice("收藏状态",AccountClient.CollectionFilters.Skip(1).ToArray(),mark.Type-1);
            var rating=Choice("我的评分",new[]{"无评分"}.Concat(Enumerable.Range(1,10).Select(i=>$"{i} 分")).ToArray(),mark.Rate);
            var comment=new TextBox{Header="短评",Text=mark.Comment,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap};
            var tags=new TextBox{Header="标签（空格分隔）",Text=string.Join(" ",mark.Tags)};
            var privacy=new CheckBox{Content="仅自己可见",IsChecked=mark.Private};
            var editor=Dialog(item.Title,Form(new StackPanel{Spacing=8,Children={state,rating,comment,tags,privacy}}));
            editor.PrimaryButtonText="保存到 Bangumi"; editor.SecondaryButtonText="分集";
            var result=await editor.ShowAsync();
            if(result==ContentDialogResult.None) return;
            if(result==ContentDialogResult.Secondary){await EpisodesDialogAsync(item,op.Token); return;}
            var next=new RemoteMark(state.SelectedIndex+1,rating.SelectedIndex,comment.Text,
                tags.Text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries),privacy.IsChecked==true);
            var tokens=await ConfirmedTokensAsync(op.Token);
            writing=reload=true;
            await _account!.EditAsync(tokens,item.Id,mark,next,op.Token);
        }
        catch(Exception e) when(ExpectedAccountFailure(e))
        {
            if(!_lifetime.IsCancellationRequested) await Dialog("收藏",Failure(e,writing),"关闭").ShowAsync();
        }
        finally
        {
            _operation=null;
            Library.IsHitTestVisible=true;
            if(reload && !_lifetime.IsCancellationRequested && _browsing) await LoadShelfAsync();
        }
    }

    private async Task EpisodesDialogAsync(CollectionItem item,CancellationToken ct)
    {
        int offset=0;
        var history=new Stack<int>();
        while(!ct.IsCancellationRequested)
        {
            var page=await _account!.EpisodesAsync(await CurrentTokensAsync(),item.Id,offset,ct);
            if(page.Items.Length==0){await Dialog("分集","没有可显示的分集。","返回").ShowAsync();return;}
            string[] states=["未收藏","想看","看过","抛弃"];
            var episodes=Choice("选择分集",page.Items.Select(x=>x.Label).ToArray(),0);
            var status=Choice("分集标记",states,page.Items[0].Type);
            episodes.SelectionChanged+=(_,_)=>{if(episodes.SelectedIndex>=0)status.SelectedIndex=page.Items[episodes.SelectedIndex].Type;};
            var previous=new Button{Content="上一页",IsEnabled=history.Count!=0};
            var next=new Button{Content="下一页",IsEnabled=page.HasNext};
            var dialog=Dialog(item.Title,Form(new StackPanel{Spacing=10,Children={episodes,status,
                new StackPanel{Orientation=Orientation.Horizontal,Spacing=8,Children={previous,next}}}}),"返回");
            dialog.PrimaryButtonText="保存分集标记";
            int move=0;
            previous.Click+=(_,_)=>{move=-1;dialog.Hide();};
            next.Click+=(_,_)=>{move=1;dialog.Hide();};
            var result=await dialog.ShowAsync();
            if(move<0){offset=history.Pop();continue;}
            if(move>0){history.Push(offset);offset+=page.Items.Length;continue;}
            if(result!=ContentDialogResult.Primary)return;
            var selected=page.Items[episodes.SelectedIndex];
            if(status.SelectedIndex==selected.Type)return;
            var token=await ConfirmedTokensAsync(ct);
            try {await _account.SetEpisodeAsync(token,selected.Id,status.SelectedIndex,ct);}
            catch(Exception e) when(ExpectedAccountFailure(e) && !ct.IsCancellationRequested)
            {await Dialog("分集",Failure(e,true),"关闭").ShowAsync();}
            return;
        }
    }
}
