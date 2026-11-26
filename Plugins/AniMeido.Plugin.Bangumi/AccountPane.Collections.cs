using System.Net;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AniMeido.Plugin.Bangumi;

public sealed partial class AccountPane
{
    private bool _browsing;
    private readonly Stack<int> _previousOffsets=new();
    private int _offset, _nextOffset;

    private async void BrowseClick(object sender,RoutedEventArgs args)
    {
        if (_profile==null || _operation!=null) return;
        CollectionFilter.SelectedIndex=0;
        _previousOffsets.Clear();
        _offset=0;
        _browsing=true;
        ProfileScroll.Visibility=Visibility.Collapsed;
        Library.Visibility=Visibility.Visible;
        await LoadShelfAsync();
    }

    private void LeaveLibraryClick(object sender,RoutedEventArgs args)
    {
        _browsing=false;
        _operation?.Cancel();
        Library.Visibility=Visibility.Collapsed;
        CollectionBusy.IsActive=false;
        ShelfItems.ItemsSource=null;
        ProfileScroll.Visibility=Visibility.Visible;
        Render();
    }

    private async void FilterChanged(object sender,SelectionChangedEventArgs args)
    {
        if (!_browsing || _operation!=null) return;
        _previousOffsets.Clear();
        _offset=0;
        await LoadShelfAsync();
    }

    private async void PreviousClick(object sender,RoutedEventArgs args)
    {
        if (_operation!=null || !_previousOffsets.TryPop(out var offset)) return;
        _offset=offset;
        await LoadShelfAsync();
    }

    private async void NextClick(object sender,RoutedEventArgs args)
    {
        if (_operation!=null || _nextOffset<=_offset) return;
        _previousOffsets.Push(_offset);
        _offset=_nextOffset;
        await LoadShelfAsync();
    }

    private async void RetryClick(object sender,RoutedEventArgs args) => await LoadShelfAsync();

    private async Task LoadShelfAsync()
    {
        if (!_browsing || _operation!=null || _profile is not { } profile || _store==null || _account==null) return;
        using var op=CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _operation=op;
        _nextOffset=0;
        CollectionFilter.IsEnabled=PreviousPage.IsEnabled=NextPage.IsEnabled=false;
        CollectionState.Visibility=Visibility.Visible;
        CollectionBusy.Visibility=Visibility.Visible;
        CollectionBusy.IsActive=true;
        RetryCollection.Visibility=Visibility.Collapsed;
        CollectionNotice.Text="正在读取收藏…";
        CollectionCount.Text="";
        PageNumber.Text=$"第 {_previousOffsets.Count+1} 页";
        ShelfItems.ItemsSource=null;
        try
        {
            var tokens=await CurrentTokensAsync();
            op.Token.ThrowIfCancellationRequested();
            var page=await _account.CollectionsAsync(tokens,profile.Username,CollectionFilter.SelectedIndex,_offset,op.Token);
            op.Token.ThrowIfCancellationRequested();
            if (page.HasNext) _nextOffset=_offset+page.Items.Length;
            ShelfItems.ItemsSource=page.Items;
            Bookshelf.ChangeView(null,0,null,true);
            CollectionCount.Text=$"共 {page.Total} 部";
            CollectionState.Visibility=Show(page.Items.Length==0);
            CollectionNotice.Text=_offset==0 ? "这个分类还没有动画收藏。" : "这一页没有更多收藏。";
        }
        catch(OperationCanceledException) when(op.IsCancellationRequested) { }
        catch(HttpRequestException e) when(e.StatusCode==HttpStatusCode.Unauthorized)
        {
            _rejected=true;
            _message="请重新连接 Bangumi。";
            CollectionNotice.Text="登录已失效，请返回账号页重新连接。";
        }
        catch(HttpRequestException e) when(e.StatusCode==HttpStatusCode.Forbidden)
        { CollectionNotice.Text="当前授权不能读取收藏，请检查 Bangumi 应用的收藏读取权限。"; }
        catch(RelayAuthorizationException e) { CollectionNotice.Text=e.Message; RetryCollection.Visibility=Visibility.Visible; }
        catch(Exception e) when(e is InvalidDataException or HttpRequestException or IOException or JsonException or InvalidOperationException
            or FormatException or KeyNotFoundException or OperationCanceledException or ArgumentException
            or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            CollectionNotice.Text=e is HttpRequestException {StatusCode:HttpStatusCode.TooManyRequests}
                ? "请求过于频繁，请稍后重试。" : "暂时无法读取收藏。";
            RetryCollection.Visibility=Visibility.Visible;
        }
        finally
        {
            _operation=null;
            if (!_lifetime.IsCancellationRequested)
            {
                CollectionBusy.IsActive=false;
                CollectionBusy.Visibility=Visibility.Collapsed;
                CollectionFilter.IsEnabled=!_rejected;
                PreviousPage.IsEnabled=!_rejected && _previousOffsets.Count!=0;
                NextPage.IsEnabled=!_rejected && _nextOffset>_offset;
                Render();
            }
        }
    }
}
