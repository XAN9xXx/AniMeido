using AniMeido.App.Services;
using AniMeido.Contracts.Playback;
using AniMeido.PluginProtocol;
using System.Reflection;
using System.Text.Json;

namespace AniMeido.Tests;

// Host 是独立可执行项目。只在夹具装配时跨程序集，调用始终走本次构建的 RPC 入口。
internal sealed class InProcessPluginHost : IAsyncDisposable
{
    internal const string Callback = "AniMeido.Handshake.Callback";
    private readonly IAsyncDisposable _catalog;
    internal IAnimePlaybackProgressReporter Reporter { get; }
    internal Func<JsonPipeRpcRequest, Task<object?>> Dispatch { get; }

    internal InProcessPluginHost()
    {
        Reporter = (IAnimePlaybackProgressReporter)Create("PlaybackProgressEventQueue");
        // 只测试未激活的清单和宿主自身的队列，不提供 UI 线程或个人数据通道。
        _catalog = (IAsyncDisposable)Create("PluginRuntimeCatalog", null, Reporter, null);
        var target = Create("PluginHostRpcTarget", _catalog, Callback);
        Dispatch = Bind<Func<JsonPipeRpcRequest, Task<object?>>>(target, "DispatchAsync");
    }

    internal static object Create(string name, params object?[] args)
    {
        var type = TestBuild.LoadAssembly("AniMeido.PluginHost")
            .GetType("AniMeido.PluginHost." + name, throwOnError: true)!;
        return Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null, args, culture: null)!;
    }

    internal static T Bind<T>(object instance, string name) where T : Delegate
        => instance.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.Public)!.CreateDelegate<T>(instance);

    internal Task<object?> CallAsync(string method, params JsonElement[] arguments)
        => Dispatch(new JsonPipeRpcRequest(1, method, arguments)).WaitAsync(TimeSpan.FromSeconds(5));

    internal async Task<PluginHostSnapshot> InitializeAsync(params HostedPluginDescriptor[] plugins)
        => Assert.IsType<PluginHostSnapshot>(await CallAsync(PluginHostRpcTargetNames.InitializeAsync,
            JsonSerializer.SerializeToElement(plugins)));

    internal async Task<HostedPlaybackProgressEvent[]> PendingAsync()
        => Assert.IsType<HostedPlaybackProgressEvent[]>(await CallAsync(PluginHostRpcTargetNames.GetPlaybackProgressEventsAsync));

    internal Task AcknowledgeAsync(long sequence)
        => CallAsync(PluginHostRpcTargetNames.AcknowledgePlaybackProgressEventsAsync,
            JsonSerializer.SerializeToElement(sequence));

    public ValueTask DisposeAsync() => _catalog.DisposeAsync();
}
