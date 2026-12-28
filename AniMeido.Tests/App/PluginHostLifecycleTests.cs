using AniMeido.App.Services;
using AniMeido.Contracts.Playback;
using AniMeido.Contracts.PersonalAnime;
using AniMeido.PluginProtocol;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Diagnostics;
using System.IO.Pipes;
using System.Reflection;
using System.Text.Json;

namespace AniMeido.Tests;

public sealed class PluginHostLifecycleTests
{
    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(-1, false)]
    public void ExitClassifier_DistinguishesNormalWindowClose(
        int exitCode,
        bool expected)
        => Assert.Equal(
            expected,
            PluginHostExitClassifier.IsNormal(exitCode));

    [Fact]
    public void ManifestSnapshot_ContainsOnlyRequestedPlugin()
    {
        var manifest = new PluginManifest
        {
            PluginId = "AniMeido.Plugin.Player",
            DisplayName = "在线播放器",
            Contributions = new PluginContributions
            {
                Commands =
                [
                    new PluginCommandContribution
                    {
                        Id = "open",
                        Title = "打开播放器",
                        Icon = "\uE768",
                    },
                ],
                Navigation =
                [
                    new PluginNavigationContribution
                    {
                        Command = "open",
                    },
                ],
                Settings =
                [
                    new PluginSettingsContribution
                    {
                        Id = "player.settings",
                        Title = "播放源",
                        Icon = "\uE713",
                    },
                ],
                Capabilities =
                [
                    PluginHostProtocol.AnimePlaybackCapability,
                ],
            },
        };

        var snapshot = PluginHostSession.CreateManifestSnapshot(manifest);

        var command = Assert.Single(snapshot.NavigationCommands);
        Assert.Equal(manifest.PluginId, command.PluginId);
        var settings = Assert.Single(snapshot.Settings);
        Assert.Equal(manifest.PluginId, settings.PluginId);
        Assert.Contains(
            PluginHostProtocol.AnimePlaybackCapability,
            snapshot.Capabilities);
        Assert.Empty(snapshot.Failures);
    }

    [Fact]
    public async Task PersonalAnimeCallback_RequiresDeclaredCapability()
    {
        var gateway = new RecordingPersonalAnimeGateway();
        var target = new PersonalAnimeCallbackRpcTarget(
            gateway,
            new PluginManifest { PluginId = "sample.plugin" });
        var request = CreateCallbackRequest(
            nameof(PersonalAnimeCallbackRpcTarget.QuerySelectionAsync),
            new PersonalAnimeSelectionQuery());

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            target.DispatchAsync(request, CancellationToken.None));
        Assert.Equal(0, gateway.QueryCount);

        var writeRequest = CreateCallbackRequest(
            nameof(PersonalAnimeCallbackRpcTarget.ApplyChangesAsync),
            new PersonalAnimeChangeSet("sample.plugin", []));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            target.DispatchAsync(writeRequest, CancellationToken.None));
        Assert.Equal(0, gateway.ApplyCount);
    }

    [Fact]
    public async Task PersonalAnimeCallback_PropagatesTokenAndRequiresExactWriteSource()
    {
        var gateway = new RecordingPersonalAnimeGateway();
        var target = new PersonalAnimeCallbackRpcTarget(
            gateway,
            new PluginManifest
            {
                PluginId = "sample.plugin",
                Contributions = new PluginContributions
                {
                    Capabilities = [
                        PluginHostProtocol.PersonalAnimeDataCapability,
                    ],
                },
            });
        using var cancellation = new CancellationTokenSource();
        var queryRequest = CreateCallbackRequest(
            nameof(PersonalAnimeCallbackRpcTarget.QuerySelectionAsync),
            new PersonalAnimeSelectionQuery());

        await target.DispatchAsync(queryRequest, cancellation.Token);

        Assert.Equal(cancellation.Token, gateway.LastCancellationToken);
        var contextRequest = CreateCallbackRequest(
            nameof(PersonalAnimeCallbackRpcTarget.BuildContextAsync),
            new PersonalAnimeContextRequest(
                "test",
                [],
                PersonalAnimeDataCategory.None));
        await target.DispatchAsync(contextRequest, cancellation.Token);
        Assert.Equal(cancellation.Token, gateway.LastCancellationToken);
        var mismatchedWrite = CreateCallbackRequest(
            nameof(PersonalAnimeCallbackRpcTarget.ApplyChangesAsync),
            new PersonalAnimeChangeSet("SAMPLE.PLUGIN", []));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            target.DispatchAsync(mismatchedWrite, CancellationToken.None));
        Assert.Equal(0, gateway.ApplyCount);

        var matchingWrite = CreateCallbackRequest(
            nameof(PersonalAnimeCallbackRpcTarget.ApplyChangesAsync),
            new PersonalAnimeChangeSet("sample.plugin", []));
        await target.DispatchAsync(matchingWrite, cancellation.Token);
        Assert.Equal(1, gateway.ApplyCount);
        Assert.Equal(cancellation.Token, gateway.LastCancellationToken);
    }

    [Theory]
    [InlineData(nameof(IPersonalAnimeDataGateway.QuerySelectionAsync))]
    [InlineData(nameof(IPersonalAnimeDataGateway.BuildContextAsync))]
    [InlineData(nameof(IPersonalAnimeDataGateway.ApplyChangesAsync))]
    public async Task CallbackCancellation_DrainsReadsButNeverReplaysAnUnconfirmedWrite(string firstMethod)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var name = $"AniMeido.Callback.{Guid.NewGuid():N}";
        using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var peer = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await Task.WhenAll(pipe.WaitForConnectionAsync(budget.Token), peer.ConnectAsync(budget.Token));

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var methods = new List<string>();
        var server = new JsonPipeRpcServer(pipe, async (request, token) =>
        {
            methods.Add(request.Method);
            if (methods.Count == 1)
            {
                started.SetResult();
                await release.Task.WaitAsync(token);
                if (firstMethod == nameof(IPersonalAnimeDataGateway.BuildContextAsync))
                    throw new InvalidOperationException("迟到的业务错误");
                return Array.Empty<PersonalAnimeSelectionItem>();
            }
            return new PersonalAnimeChangeApplyResult([]);
        }, shouldStopAfterResponse: () => methods.Count == 2).RunAsync(budget.Token);

        using var rpc = new JsonPipeRpcClient(peer);
        var assembly = Assembly.LoadFrom(AppDataRootsTests.BuildOutput("AniMeido.PluginHost"));
        var type = assembly.GetType("AniMeido.PluginHost.HostedPersonalAnimeDataGateway", throwOnError: true)!;
        var gateway = (IPersonalAnimeDataGateway)Activator.CreateInstance(type, rpc)!;
        var changes = new PersonalAnimeChangeSet("fixture.plugin", []);
        try
        {
            using var active = new CancellationTokenSource();
            Task pending = firstMethod switch
            {
                nameof(IPersonalAnimeDataGateway.QuerySelectionAsync) => gateway.QuerySelectionAsync(new(), active.Token),
                nameof(IPersonalAnimeDataGateway.BuildContextAsync) =>
                    gateway.BuildContextAsync(new("test", [], PersonalAnimeDataCategory.None), active.Token),
                _ => gateway.ApplyChangesAsync(changes, active.Token),
            };
            await started.Task.WaitAsync(budget.Token);

            using var queued = new CancellationTokenSource();
            var abandoned = gateway.QuerySelectionAsync(new(), queued.Token);
            queued.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => abandoned.WaitAsync(TimeSpan.FromSeconds(2)));

            active.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(2)));
            if (firstMethod == nameof(IPersonalAnimeDataGateway.ApplyChangesAsync))
            {
                Assert.False(rpc.IsUsable);
                Assert.Equal([firstMethod], methods);
                return;
            }

            Assert.True(rpc.IsUsable);
            var next = gateway.ApplyChangesAsync(changes, budget.Token);
            release.SetResult();
            Assert.Empty((await next.WaitAsync(budget.Token)).Results);
            await server.WaitAsync(budget.Token);
            Assert.Equal([firstMethod, nameof(IPersonalAnimeDataGateway.ApplyChangesAsync)], methods);
        }
        finally
        {
            budget.Cancel();
            await ObserveSessionTeardownAsync(server);
        }
    }

    [Fact]
    [Trait("Category", "Mechanism")]
    public async Task Session_CompletedCallbackServerInvalidatesAnOtherwiseLiveSession()
    {
        await using var child = await WaitingChildProcess.StartAsync();
        await using var session = CreateSession();
        using var rpc = new JsonPipeRpcClient(new MemoryStream());
        var callback = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            SetSessionField(session, "_process", child.Process);
            SetSessionField(session, "_rpc", rpc);
            SetSessionField(session, "_callbackServerTask", callback.Task);
            SetSessionField(session, "_acceptingWork", 1);
            Assert.True(session.IsRunning);
            callback.SetResult();
            Assert.False(session.IsRunning);
        }
        finally
        {
            SetSessionField(session, "_process", null);
            SetSessionField(session, "_rpc", null);
        }
    }

    [Fact]
    public async Task TeardownBudget_DefersCancellationSourceDisposalUntilTaskEnds()
    {
        using var cancellation = new CancellationTokenSource();
        var taskCompletion = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using var budget = new CancellationTokenSource();
        budget.Cancel();

        cancellation.Cancel();
        var result = await PluginHostTaskTeardown.AwaitAfterCancellationAsync(
            cancellation,
            taskCompletion.Task,
            budget.Token);

        try
        {
            Assert.False(result.Completed);
            using (cancellation.Token.Register(static () => { }))
            {
            }

            taskCompletion.SetResult();
            await result.DeferredCleanup.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Throws<ObjectDisposedException>(() =>
                cancellation.Token.Register(static () => { }));
        }
        finally
        {
            taskCompletion.TrySetResult();
            await Task.WhenAny(result.DeferredCleanup).WaitAsync(TimeSpan.FromSeconds(5));
            await result.DeferredCleanup.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        }
    }

    [Fact]
    public async Task TeardownBudget_ObservesDeferredFaults()
    {
        using var cancellation = new CancellationTokenSource();
        var taskCompletion = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var observed = new TaskCompletionSource<Exception>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using var budget = new CancellationTokenSource();
        budget.Cancel();

        cancellation.Cancel();
        var result = await PluginHostTaskTeardown.AwaitAfterCancellationAsync(
            cancellation,
            taskCompletion.Task,
            budget.Token,
            observed.SetResult);

        taskCompletion.SetException(new InvalidOperationException("fixture"));
        await result.DeferredCleanup.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsType<InvalidOperationException>(
            await observed.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Theory]
    [InlineData("_progressPump", "progress pump")]
    [InlineData("_callbackServer", "callback server")]
    [Trait("Category", "Mechanism")]
    public async Task Session_CancellationAfterEntryForcesCleanupAndObservesLateBackgroundFailure(
        string operation, string name)
    {
        var reported = new TaskCompletionSource<RecordedLog>(TaskCreationOptions.RunContinuationsAsynchronously);
        var logger = new RecordingLogger(onWrite: entry =>
        {
            if (entry.Exception is not null)
            {
                reported.TrySetResult(entry);
            }
        });
        await using var session = CreateSession(logger);
        using var caller = new CancellationTokenSource();
        using var background = new CancellationTokenSource();
        var running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        SetSessionField(session, operation + "Cancellation", background);
        SetSessionField(session, operation + "Task", running.Task);
        try
        {
            var stopping = session.StopAsync(caller.Token);
            Assert.True(background.IsCancellationRequested);
            Assert.False(stopping.IsCompleted);
            caller.Cancel();
            await stopping.WaitAsync(TimeSpan.FromSeconds(5));

            var warning = Assert.Single(logger.Entries);
            Assert.Equal(LogLevel.Warning, warning.Level);
            Assert.Equal("PluginHost fixture.plugin exceeded the graceful stop budget; forced cleanup completed.",
                warning.Message);
            Assert.Null(GetSessionDeferredCleanup(session));
            Assert.True(background.Token.IsCancellationRequested);

            var failure = new IOException("late failure");
            running.SetException(failure);
            var log = await reported.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(LogLevel.Debug, log.Level);
            Assert.Same(failure, log.Exception);
            Assert.Equal($"PluginHost fixture.plugin {name} ended during stop.", log.Message);
        }
        finally
        {
            running.TrySetResult();
        }
    }

    [Fact]
    [Trait("Category", "Mechanism")]
    public async Task Session_CancelsBothWorkersBeforeWaitingAndDisposesTheirTokensAfterCompletion()
    {
        var logger = new RecordingLogger<PluginHostSession>();
        await using var session = CreateSession(logger);
        using var pump = new CancellationTokenSource();
        using var server = new CancellationTokenSource();
        var progress = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callback = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        SetSessionField(session, "_progressPumpCancellation", pump);
        SetSessionField(session, "_progressPumpTask", progress.Task);
        SetSessionField(session, "_callbackServerCancellation", server);
        SetSessionField(session, "_callbackServerTask", callback.Task);
        try
        {
            var stopping = session.StopAsync();
            Assert.True(pump.Token.IsCancellationRequested);
            Assert.True(server.Token.IsCancellationRequested);
            Assert.False(stopping.IsCompleted);

            progress.SetCanceled(pump.Token);
            var failure = new IOException("server failed");
            callback.SetException(failure);
            await stopping.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Throws<ObjectDisposedException>(() => pump.Token);
            Assert.Throws<ObjectDisposedException>(() => server.Token);
            var log = Assert.Single(logger.Entries);
            Assert.Same(failure, log.Exception);
            Assert.Equal(LogLevel.Debug, log.Level);
            Assert.Equal("PluginHost fixture.plugin callback server ended during stop.", log.Message);
        }
        finally
        {
            progress.TrySetResult();
            callback.TrySetResult();
        }
    }

    [Theory]
    [InlineData("_progressPumpCancellation")]
    [InlineData("_callbackServerCancellation")]
    [Trait("Category", "Mechanism")]
    public async Task Session_CleansUpWorkersThatDidNotFinishStarting(string field)
    {
        await using var session = CreateSession();
        using var cancellation = new CancellationTokenSource();
        SetSessionField(session, field, cancellation);

        await session.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(cancellation.IsCancellationRequested);
        Assert.Throws<ObjectDisposedException>(() => cancellation.Token);
        Assert.Null(GetSessionField(session, field));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Category", "Mechanism")]
    public async Task Session_ReentrantStartupCancellationSharesThePublishedShutdown(bool dispose)
    {
        await using var session = CreateSession();
        using var startup = new CancellationTokenSource();
        SetSessionField(session, "_startupCancellation", startup);
        Task Close() => dispose ? session.DisposeAsync().AsTask() : session.StopAsync();

        Task? reentered = null;
        using var registration = startup.Token.Register(() => reentered = Close());
        var gate = GetSessionGate(session);
        await gate.WaitAsync();
        Task first;
        try
        {
            first = Close();
            Assert.Same(first, reentered);
            Assert.Same(first, Close());
            Assert.False(first.IsCompleted);
        }
        finally
        {
            SetSessionField(session, "_startupCancellation", null);
            gate.Release();
        }

        await first.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(session.IsRunning);
        await AssertAdmissionAfterShutdownAsync(session, dispose);
    }

    [Fact]
    [Trait("Category", "Mechanism")]
    // 持有私有生命周期门，确保 Stop 尚未结束时 Start 被拒绝，而非依赖调度时序。
    public async Task Session_StartIsRejectedWhileStopOwnsLifecycle()
    {
        await using var session = CreateSession();
        var gate = GetSessionGate(session);
        var ownsGate = false;
        try
        {
            await gate.WaitAsync();
            ownsGate = true;
            var stopping = session.StopAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                session.StartAsync().WaitAsync(TimeSpan.FromSeconds(5)));
            gate.Release();
            ownsGate = false;
            await stopping.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            if (ownsGate)
            {
                gate.Release();
            }
        }
    }

    [Fact]
    [Trait("Category", "Mechanism")]
    // 持有私有生命周期门，把两次启动固定在排队阶段以验证独立取消。
    public async Task Session_QueuedStartsCancelIndependentlyBeforeGateOwnership()
    {
        await using var session = CreateSession();
        var gate = GetSessionGate(session);
        var ownsGate = false;
        using var firstCancellation = new CancellationTokenSource();
        using var secondCancellation = new CancellationTokenSource();
        try
        {
            await gate.WaitAsync();
            ownsGate = true;
            var first = session.StartAsync(firstCancellation.Token);
            var second = session.StartAsync(secondCancellation.Token);
            firstCancellation.Cancel();
            secondCancellation.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                first.WaitAsync(TimeSpan.FromSeconds(5)));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                second.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        finally
        {
            if (ownsGate)
            {
                gate.Release();
            }
        }
    }

    [Theory]
    [InlineData(false, "stop")]
    [InlineData(true, "disposal")]
    [Trait("Category", "Mechanism")]
    public async Task Session_TimeoutDefersCleanupWithoutReopeningAdmission(bool dispose, string operation)
    {
        var session = CreateSession();
        Task Close() => dispose ? session.DisposeAsync().AsTask() : session.StopAsync();

        var gate = GetSessionGate(session);
        try
        {
            await gate.WaitAsync();
            Task deferred;
            try
            {
                var closing = Close();
                var failure = await Assert.ThrowsAsync<TimeoutException>(() =>
                    closing.WaitAsync(TimeSpan.FromSeconds(7)));
                Assert.True(closing.IsFaulted);
                Assert.Equal($"PluginHost {operation} exceeded its 5 second budget.", failure.Message);
                Assert.Same(closing, Close());
                Assert.False(session.IsRunning);
                if (dispose)
                {
                    await Assert.ThrowsAsync<ObjectDisposedException>(() => session.StartAsync().WaitAsync(TimeSpan.FromSeconds(5)));
                }
                else
                {
                    await Assert.ThrowsAsync<InvalidOperationException>(() => session.StartAsync().WaitAsync(TimeSpan.FromSeconds(5)));
                }

                deferred = Assert.IsAssignableFrom<Task>(GetSessionDeferredCleanup(session));
                Assert.False(deferred.IsCompleted);
            }
            finally
            {
                gate.Release();
            }

            await deferred.WaitAsync(TimeSpan.FromSeconds(5));
            await AssertAdmissionAfterShutdownAsync(session, dispose);
        }
        finally
        {
            // Dispose 超时后仍会返回最初的失败任务。
            await ObserveSessionTeardownAsync(session.DisposeAsync().AsTask());
        }
    }

    [Fact]
    [Trait("Category", "Mechanism")]
    public async Task Session_CancelledStopKeepsItsTokenAndDisposeQueuesBehindCleanup()
    {
        await using var session = CreateSession();
        using var cancellation = new CancellationTokenSource();
        var gate = GetSessionGate(session);
        await gate.WaitAsync();
        Task deferred;
        Task disposing;
        try
        {
            var stop = session.StopAsync(cancellation.Token);
            Assert.Same(stop, session.StopAsync());
            cancellation.Cancel();
            var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                stop.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(cancellation.Token, failure.CancellationToken);
            Assert.True(stop.IsCanceled);
            Assert.Same(stop, session.StopAsync());
            await Assert.ThrowsAsync<InvalidOperationException>(() => session.StartAsync().WaitAsync(TimeSpan.FromSeconds(5)));
            deferred = Assert.IsAssignableFrom<Task>(GetSessionDeferredCleanup(session));
            disposing = session.DisposeAsync().AsTask();
            Assert.Same(disposing, session.DisposeAsync().AsTask());
            Assert.False(deferred.IsCompleted);
            Assert.False(disposing.IsCompleted);
        }
        finally
        {
            gate.Release();
        }

        await Task.WhenAll(deferred, disposing).WaitAsync(TimeSpan.FromSeconds(5));
        await AssertAdmissionAfterShutdownAsync(session, disposed: true);
    }

    [Fact]
    [Trait("Category", "Mechanism")]
    public async Task Session_OnlyDeferredCleanupReportsFailureAfterStopWasCancelled()
    {
        var reported = new TaskCompletionSource<RecordedLog>(TaskCreationOptions.RunContinuationsAsynchronously);
        var logger = new RecordingLogger(onWrite: entry => reported.TrySetResult(entry));
        using var pump = new CancellationTokenSource();
        var failure = new InvalidOperationException("pump cancellation failed");
        using var registration = pump.Token.Register(() => throw failure);
        await using var session = CreateSession(logger);
        SetSessionField(session, "_progressPumpCancellation", pump);
        var gate = GetSessionGate(session);
        await gate.WaitAsync();
        Task deferred;
        try
        {
            var stop = session.StopAsync(new CancellationToken(canceled: true));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stop.WaitAsync(TimeSpan.FromSeconds(5)));
            deferred = Assert.IsAssignableFrom<Task>(GetSessionDeferredCleanup(session));
            Assert.Empty(logger.Entries);
        }
        finally
        {
            gate.Release();
        }

        var fault = await Assert.ThrowsAsync<AggregateException>(() => deferred.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Same(failure, Assert.Single(fault.InnerExceptions));
        var log = await reported.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Same(log, Assert.Single(logger.Entries));
        Assert.Equal(LogLevel.Error, log.Level);
        Assert.Same(fault, log.Exception);
        Assert.Equal("Deferred PluginHost fixture.plugin cleanup faulted.", log.Message);
    }

    private static async Task AssertAdmissionAfterShutdownAsync(PluginHostSession session, bool disposed)
    {
        if (disposed)
        {
            await Assert.ThrowsAsync<ObjectDisposedException>(() => session.StartAsync().WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Throws<ObjectDisposedException>(() => { _ = session.StopAsync(); });
        }
        else
        {
            // 缺少宿主程序只会在通过生命周期检查后才报告。
            await Assert.ThrowsAsync<FileNotFoundException>(() => session.StartAsync().WaitAsync(TimeSpan.FromSeconds(5)));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [Trait("Category", "Mechanism")]
    // 在生命周期门内模拟停止预算已用尽，子进程由测试自己的 stdin 门闩控制。
    public async Task Session_KeepsOwnershipUntilAnUnconfirmedProcessActuallyExits(
        int disposed)
    {
        await using var child = await WaitingChildProcess.StartAsync();
        var session = CreateSession();
        using var sessionProcess = Process.GetProcessById(child.Process.Id);
        using var pipe = new NamedPipeServerStream(
            $"AniMeido.N077.Command.{Guid.NewGuid():N}", PipeDirection.InOut);
        using var callbackPipe = new NamedPipeServerStream(
            $"AniMeido.N077.Callback.{Guid.NewGuid():N}", PipeDirection.InOut);
        var pipeHandle = pipe.SafePipeHandle;
        var callbackHandle = callbackPipe.SafePipeHandle;
        var exitNotifications = 0;
        session.Exited += (_, _) => Interlocked.Increment(ref exitNotifications);
        Task? queuedExit = null;
        Task? processExit = null;
        try
        {
            var gate = GetSessionGate(session);
            TimeoutException failure;
            await gate.WaitAsync();
            try
            {
                SetSessionField(session, "_process", sessionProcess);
                SetSessionField(session, "_pipe", pipe);
                SetSessionField(session, "_callbackPipe", callbackPipe);
                SetSessionField(session, "_disposed", disposed);
                queuedExit = Assert.IsAssignableFrom<Task>(typeof(PluginHostSession)
                    .GetMethod("HandleProcessExitedAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(session, [sessionProcess]));
                Assert.False(queuedExit.IsCompleted);

                var invocation = Assert.Throws<TargetInvocationException>(() =>
                    typeof(PluginHostSession)
                        .GetMethod("CleanupConnection", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(session, null));
                failure = Assert.IsType<TimeoutException>(invocation.InnerException);
                Assert.Contains(child.Process.Id.ToString(), failure.Message);
                Assert.Contains(session.PluginId, failure.Message);
                Assert.Same(sessionProcess, GetSessionField(session, "_process"));
                processExit = Assert.IsAssignableFrom<Task>(
                    GetSessionField(session, "_processExitTask"));
                Assert.False(processExit.IsCompleted);
                Assert.Null(GetSessionField(session, "_pipe"));
                Assert.Null(GetSessionField(session, "_callbackPipe"));
                Assert.True(pipeHandle.IsClosed);
                Assert.True(callbackHandle.IsClosed);
            }
            finally
            {
                gate.Release();
            }

            await queuedExit.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(0, Volatile.Read(ref exitNotifications));
            var first = disposed == 0
                ? session.StopAsync()
                : session.DisposeAsync().AsTask();
            var second = disposed == 0
                ? session.StopAsync()
                : session.DisposeAsync().AsTask();
            Assert.Same(first, second);
            Assert.Same(failure, await Assert.ThrowsAsync<TimeoutException>(() =>
                first.WaitAsync(TimeSpan.FromSeconds(5))));
            Assert.False(child.Process.HasExited);
            Assert.False(processExit.IsCompleted);
            Assert.Same(sessionProcess, GetSessionField(session, "_process"));

            await child.ReleaseAsync();
            await processExit.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Null(GetSessionField(session, "_process"));
            Assert.Equal(0, Volatile.Read(ref exitNotifications));
        }
        finally
        {
            await child.DisposeAsync();
            if (queuedExit is not null)
                await ObserveSessionTeardownAsync(queuedExit);
            if (processExit is not null)
                await ObserveSessionTeardownAsync(processExit);
            await ObserveSessionTeardownAsync(session.DisposeAsync().AsTask());
        }
    }

    private static object? GetSessionField(PluginHostSession session, string name)
        => typeof(PluginHostSession)
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(session);

    private static void SetSessionField(PluginHostSession session, string name, object? value)
        => typeof(PluginHostSession)
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(session, value);

    private static async Task ObserveSessionTeardownAsync(Task operation)
    {
        try
        {
            await operation.WaitAsync(TimeSpan.FromSeconds(5));
        }
#pragma warning disable CA1031 // Assertions own failures; cleanup observes every registered task.
        catch (Exception) when (operation.IsCompleted)
        {
        }
#pragma warning restore CA1031
    }

    private sealed class WaitingChildProcess : IAsyncDisposable
    {
        private readonly Task<string> _errors;
        private Task? _disposeTask;

        private WaitingChildProcess(Process process)
        {
            Process = process;
            _errors = process.StandardError.ReadToEndAsync();
        }

        public Process Process { get; }

        public static async Task<WaitingChildProcess> StartAsync()
        {
            var start = new ProcessStartInfo("pwsh")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            start.ArgumentList.Add("-NoProfile");
            start.ArgumentList.Add("-NonInteractive");
            start.ArgumentList.Add("-Command");
            start.ArgumentList.Add(
                "[Console]::Out.WriteLine('ready'); [Console]::Out.Flush(); [void][Console]::In.ReadLine()");
            var child = new WaitingChildProcess(
                System.Diagnostics.Process.Start(start)
                    ?? throw new InvalidOperationException("The test child process did not start."));
            try
            {
                Assert.Equal("ready", await child.Process.StandardOutput.ReadLineAsync()
                    .WaitAsync(TimeSpan.FromSeconds(5)));
                return child;
            }
            catch
            {
                await child.DisposeAsync();
                throw;
            }
        }

        public async Task ReleaseAsync()
        {
            if (!Process.HasExited)
            {
                await Process.StandardInput.WriteLineAsync("exit");
                await Process.StandardInput.FlushAsync();
            }

            await Process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }

        public ValueTask DisposeAsync()
            => new(_disposeTask ??= DisposeCoreAsync());

        private async Task DisposeCoreAsync()
        {
            try
            {
                try
                {
                    await ReleaseAsync();
                }
                catch (IOException) when (Process.HasExited)
                {
                }
                catch (TimeoutException)
                {
                    if (!Process.HasExited)
                    {
                        Process.Kill(entireProcessTree: true);
                    }

                    await Process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                }

                await _errors.WaitAsync(TimeSpan.FromSeconds(5));
            }
            finally
            {
                Process.Dispose();
            }
        }
    }

    private static PluginHostSession CreateSession(ILogger? logger = null)
        => new(
            new HostedPluginDescriptor(
                "fixture",
                new PluginManifest
                {
                    PluginId = "fixture.plugin",
                    DisplayName = "Fixture",
                }),
            "missing-host.exe",
            new NoOpPlaybackProgressSink(),
            new RecordingPersonalAnimeGateway(),
            logger ?? NullLogger.Instance);

    private static SemaphoreSlim GetSessionGate(PluginHostSession session)
        => (SemaphoreSlim)typeof(PluginHostSession)
            .GetField("_gate", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(session)!;

    private static Task? GetSessionDeferredCleanup(PluginHostSession session)
        => (Task?)typeof(PluginHostSession)
            .GetField(
                "_deferredCleanupTask",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(session);

    private static JsonPipeRpcRequest CreateCallbackRequest<T>(
        string method,
        T argument)
        => new(
            1,
            method,
            [JsonSerializer.SerializeToElement(argument)]);

    private sealed class RecordingPersonalAnimeGateway
        : IPersonalAnimeDataGateway
    {
        public int QueryCount { get; private set; }

        public int ApplyCount { get; private set; }

        public CancellationToken LastCancellationToken { get; private set; }

        public Task<IReadOnlyList<PersonalAnimeSelectionItem>>
            QuerySelectionAsync(
                PersonalAnimeSelectionQuery query,
                CancellationToken cancellationToken = default)
        {
            _ = query;
            QueryCount++;
            LastCancellationToken = cancellationToken;
            return Task.FromResult<IReadOnlyList<PersonalAnimeSelectionItem>>(
                []);
        }

        public Task<PersonalAnimeContextSnapshot> BuildContextAsync(
            PersonalAnimeContextRequest request,
            CancellationToken cancellationToken = default)
        {
            _ = request;
            LastCancellationToken = cancellationToken;
            return Task.FromResult(new PersonalAnimeContextSnapshot(
                "snapshot",
                "test",
                PersonalAnimeDataCategory.None,
                DateTimeOffset.UnixEpoch,
                [],
                [],
                []));
        }

        public Task<PersonalAnimeChangeApplyResult> ApplyChangesAsync(
            PersonalAnimeChangeSet changeSet,
            CancellationToken cancellationToken = default)
        {
            _ = changeSet;
            ApplyCount++;
            LastCancellationToken = cancellationToken;
            return Task.FromResult(new PersonalAnimeChangeApplyResult([]));
        }
    }

    private sealed class NoOpPlaybackProgressSink : IAnimePlaybackProgressSink
    {
        public Task RecordAsync(
            AnimePlaybackProgress progress,
            CancellationToken cancellationToken = default)
        {
            _ = progress;
            _ = cancellationToken;
            return Task.CompletedTask;
        }
    }
}
