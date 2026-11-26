using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace AniMeido.Plugin.Bangumi;

public sealed partial class AccountPane : UserControl
{
    private readonly CancellationTokenSource _lifetime=new();
    private CancellationTokenSource? _operation;
    private static readonly HttpClient Http = CreateHttp();
    private readonly AccountClient? _account;
    private readonly TokenStore? _store;
    private Profile? _profile;
    private bool _hasCredentials, _rejected, _login;
    private string _message = "";

    internal AniMeido.Contracts.PersonalAnime.IPersonalAnimeDataGateway? PersonalData { private get; set; }
    private bool _transferBusy, _identityBusy, _shelfBusy;

    public AccountPane()
    {
        InitializeComponent();
        CollectionFilter.ItemsSource=AccountClient.CollectionFilters;
        CollectionFilter.SelectedIndex=0;
        _account=new AccountClient(Http);
        _store=new TokenStore(Path.Combine(AccountDirectory,"account.bin"));
        Render();
        Loaded+=OnLoaded;
    }

    // 旧独立实例保留原目录；普通安装的 Local 已经含有 AniMeido 这一层。
    private static string AccountDirectory=>AppDataRoots.IsIsolated
        ? Path.Combine(AppDataRoots.Local,"AniMeido","Bangumi") : Path.Combine(AppDataRoots.Local,"Bangumi");

    private static HttpClient CreateHttp()
    {
        var client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false})
            {Timeout=TimeSpan.FromSeconds(12),MaxResponseContentBufferSize=32768};
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("AniMeido-Bangumi","0.1"));
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("(https://github.com/XAN9xXx/AniMeido)"));
        return client;
    }

    private async void OnLoaded(object sender, RoutedEventArgs args)
    {
        Loaded-=OnLoaded;
        await RunAsync(false);
    }

    private async void RetryIdentityClick(object sender, RoutedEventArgs args) => await RunAsync(false);
    private async void ConnectClick(object sender, RoutedEventArgs args) => await RunAsync(true);
    private void CancelClick(object sender, RoutedEventArgs args) => _operation?.Cancel();
    internal void Stop(){_lifetime.Cancel();_step?.Hide();}

    private async void DisconnectClick(object sender,RoutedEventArgs args)
    {
        try
        {
            var confirm=new ContentDialog{XamlRoot=XamlRoot,Title="断开此设备的连接？",Content="不会删除本地记录或 Bangumi 收藏。",
                PrimaryButtonText="断开连接",CloseButtonText="保留连接",DefaultButton=ContentDialogButton.Close};
            if(await confirm.ShowAsync()!=ContentDialogResult.Primary || _lifetime.IsCancellationRequested)return;
            _store!.Clear();
            _hasCredentials=_rejected=false;
            SetProfile(null);
            _message="";
        }
        catch (Exception ex) when(ex is IOException or UnauthorizedAccessException)
        { _message="未能清除本机授权，请重试。"; }
        Render();
    }

    private void SetProfile(Profile? value)
    {
        _profile=value;
        Portrait.ProfilePicture=value?.Avatar is { } uri ? new BitmapImage(uri) : null;
        Portrait.DisplayName=value?.Name ?? "";
    }

    private void Render()
    {
        var view=AccountView.For(_profile,_hasCredentials,_operation!=null,_login,_rejected);
        ConnectionStatus.Text=_profile!=null && !_rejected && !_login?"已连接":view.Status;
        Nickname.Text=_profile!=null?view.Name:_hasCredentials?"Bangumi 账号":"尚未连接账号";
        Handle.Text=view.Handle;
        Handle.Visibility=Show(_profile!=null);
        Portrait.Visibility=Show(_profile!=null || _account!=null);
        RetryIdentityAction.Visibility=Show(view.RetryIdentity);
        ConnectAction.Visibility=Show(view.Connect && _account!=null);
        ConnectAction.Content=_rejected ? "重新连接 Bangumi" : "连接 Bangumi";
        AccountTab.IsChecked=!_browsing && !_showTransfer;
        BrowseAction.IsChecked=_browsing;TransferAction.IsChecked=_showTransfer;
        AccountTab.IsEnabled=_operation==null;
        BrowseAction.IsEnabled=_profile!=null && !_rejected && _operation==null;
        TransferAction.IsEnabled=BrowseAction.IsEnabled && PersonalData!=null && _profile!.AccountId>0;
        ProfileScroll.Visibility=Show(!_taskSurface && !_browsing && !_showTransfer);
        Library.Visibility=Show(!_taskSurface && _browsing);
        StepPage.Visibility=Show(_taskSurface);
        TransferHub.Visibility=Show(!_taskSurface && _showTransfer);
        ManageAction.Visibility=Show(view.Manage);
        CancelAction.Visibility=Show(view.Cancel || _identityBusy || _shelfBusy || (_transferBusy && _step==null));
        CancelAction.Content=_login?"取消连接":"取消读取";
        Notice.Text=_message;
        Notice.Visibility=Show(_message.Length!=0 && _step==null);
    }

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private async Task RunAsync(bool login)
    {
        if(_operation!=null || _lifetime.IsCancellationRequested || _store is null || _account is null) return;
        using var op=CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        bool readingIdentity=!login;
        _identityBusy=!login;
        _operation=op; _login=login;
        _message=login ? "请在浏览器中完成授权。" : "";
        Render();
        try
        {
            Tokens? tokens;
            if(login)
            {
                tokens=await _account.ConnectAsync(uri=>Process.Start(new ProcessStartInfo(uri.AbsoluteUri){UseShellExecute=true}),op.Token);
                op.Token.ThrowIfCancellationRequested();
                _store.Save(tokens);
                SetProfile(null);
                _rejected=false;
            }
            else tokens=_store.Load();
            _hasCredentials=tokens!=null;
            if(tokens is null) return;
            _login=false;readingIdentity=_identityBusy=true;
            _message="";
            Render();
            if(tokens.Expires<=DateTimeOffset.UtcNow.AddMinutes(1))
            {
                tokens=await _account.RefreshAsync(tokens,op.Token);
                op.Token.ThrowIfCancellationRequested();
                _store.Save(tokens);
            }
            var profile=await _account.IdentityAsync(tokens,op.Token);
            op.Token.ThrowIfCancellationRequested();
            SetProfile(profile);
            _rejected=false;
            _message="";
        }
        catch(OperationCanceledException) when(!_lifetime.IsCancellationRequested) { _message=AccountView.Interrupted(op.IsCancellationRequested,readingIdentity); }
        catch(OperationCanceledException) { /* 窗口已关闭。 */ }
        catch(RelayAuthorizationException ex) { _message=ex.Message; }
        catch(HttpRequestException ex) when(ex.StatusCode==HttpStatusCode.Unauthorized)
        { _rejected=true; _message="Bangumi 未接受当前身份，请重新连接。"; }
        catch(Exception ex) when (ex is InvalidDataException or HttpRequestException or IOException or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception or System.Text.Json.JsonException or KeyNotFoundException
            or InvalidOperationException or FormatException or ArgumentException or System.Net.Sockets.SocketException)
        { _message="未能完成连接，请检查网络和授权服务后重试。"; }
        finally { _operation=null; _identityBusy=false; if(!_lifetime.IsCancellationRequested) Render(); }
    }
}
