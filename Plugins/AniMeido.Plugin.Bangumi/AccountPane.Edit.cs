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
        StartTask("动画收藏 / 编辑收藏",sender as Control);
        try
        {
            var mark=item.Mark;
            var state=Choice("收藏状态",AccountClient.CollectionFilters.Skip(1).ToArray(),mark.Type-1);
            var rating=Choice("我的评分",new[]{"无评分"}.Concat(Enumerable.Range(1,10).Select(i=>$"{i} 分")).ToArray(),mark.Rate);
            var comment=new TextBox{Header="短评",Text=mark.Comment,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap};
            var tags=new TextBox{Header="标签（空格分隔）",Text=string.Join(" ",mark.Tags)};
            var privacy=new CheckBox{Content="仅自己可见",IsChecked=mark.Private};
            var fields=new Grid{ColumnSpacing=12};
            fields.ColumnDefinitions.Add(new ColumnDefinition());fields.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(rating,1);fields.Children.Add(state);fields.Children.Add(rating);
            var editor=Step(item.Title,new StackPanel{Spacing=14,Children={fields,comment,tags,privacy}},"返回收藏");
            editor.PrimaryButtonText="保存到 Bangumi";editor.SecondaryButtonText="分集标记";
            RemoteMark Draft()=>new(state.SelectedIndex+1,rating.SelectedIndex,comment.Text,
                tags.Text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries),privacy.IsChecked==true);
            void Changed()=>editor.IsPrimaryButtonEnabled=mark.HasEdits(Draft());
            state.SelectionChanged+=(_,_)=>Changed();rating.SelectionChanged+=(_,_)=>Changed();
            comment.TextChanged+=(_,_)=>Changed();tags.TextChanged+=(_,_)=>Changed();privacy.Click+=(_,_)=>Changed();
            Changed();
            while(true)
            {
                var result=await editor.ShowAsync();
                op.Token.ThrowIfCancellationRequested();
                if(result==ContentDialogResult.Primary)break;
                if(result==ContentDialogResult.Secondary)
                {
                    _taskName="动画收藏 / 分集标记";StepContext.Text=_taskName;
                    await EpisodesDialogAsync(item,op.Token);
                    _taskName="动画收藏 / 编辑收藏";StepContext.Text=_taskName;
                    continue;
                }
                if(!mark.HasEdits(Draft()))return;
                var discard=new ContentDialog{XamlRoot=XamlRoot,Title="放弃未保存的修改？",
                    CloseButtonText="继续编辑",PrimaryButtonText="放弃修改",DefaultButton=ContentDialogButton.Close};
                if(await discard.ShowAsync()==ContentDialogResult.Primary)return;
            }
            var next=Draft();
            var tokens=await ConfirmedTokensAsync(op.Token);
            writing=reload=true;
            await _account!.EditAsync(tokens,item.Id,mark,next,op.Token);
            _message=$"已保存《{item.Title}》。";
        }
        catch(Exception e) when(ExpectedAccountFailure(e))
        {
            if(!_lifetime.IsCancellationRequested) await Step("收藏",Failure(e,writing),"关闭").ShowAsync();
        }
        finally
        {
            _operation=null;
            FinishTask();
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
            if(page.Items.Length==0){await Step("分集","没有可显示的分集。","返回").ShowAsync();return;}
            string[] states=["未收藏","想看","看过","抛弃"];
            var episodes=new ListView{SelectionMode=ListViewSelectionMode.Single,
                ItemsSource=page.Items.Select(x=>$"{x.Label}　　{states[x.Type]}").ToArray(),SelectedIndex=0};
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(episodes,"分集及当前标记");
            var status=Choice("分集标记",states,page.Items[0].Type);
            episodes.SelectionChanged+=(_,_)=>{if(episodes.SelectedIndex>=0)status.SelectedIndex=page.Items[episodes.SelectedIndex].Type;};
            var previous=new Button{Content="上一页",IsEnabled=history.Count!=0};
            var next=new Button{Content="下一页",IsEnabled=page.HasNext};
            var dialog=Step(item.Title,new StackPanel{Spacing=10,Children={episodes,status,
                new StackPanel{Orientation=Orientation.Horizontal,Spacing=8,Children={previous,next}}}},"返回");
            dialog.PrimaryButtonText="保存分集标记";dialog.IsPrimaryButtonEnabled=false;
            status.SelectionChanged+=(_,_)=>dialog.IsPrimaryButtonEnabled=episodes.SelectedIndex>=0 && status.SelectedIndex!=page.Items[episodes.SelectedIndex].Type;
            episodes.SelectionChanged+=(_,_)=>dialog.IsPrimaryButtonEnabled=false;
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
            {await Step("分集",Failure(e,true),"关闭").ShowAsync();}
            return;
        }
    }
}
