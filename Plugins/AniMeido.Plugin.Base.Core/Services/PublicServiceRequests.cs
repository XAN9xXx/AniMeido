using System.Net;
using AniMeido.Plugin.Base.Exceptions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AniMeido.Plugin.Base.Services;

/// <summary>一个公共服务地址的发送资格、冷却和 HTTP 读取。</summary>
public sealed class PublicServiceRequests
{
    private readonly HttpClient _http;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly TimeSpan _attemptTimeout;
    private readonly SemaphoreSlim _sending;
    private readonly SemaphoreSlim _queries = new(2, 2);
    private readonly object _cooldownSync = new();
    private DateTimeOffset _notBefore;
    // 公网入口按 IP 允许每秒 10 次、突发 20 次。给同一出口的其他请求留些余量。
    private static readonly TimeSpan SendInterval = TimeSpan.FromMilliseconds(110);
    private const int Burst = 12;
    private TimeSpan _debt;
    private long _lastSend;

    internal PublicServiceRequests(HttpClient http, TimeSpan? attemptTimeout = null,
        TimeProvider? time = null, ILogger? logger = null, int maxConcurrency = 4)
    {
        _http = http;
        _time = time ?? TimeProvider.System;
        _lastSend = _time.GetTimestamp();
        _logger = logger ?? NullLogger.Instance;
        _attemptTimeout = attemptTimeout ?? TimeSpan.FromSeconds(10);
        _sending = new SemaphoreSlim(maxConcurrency, maxConcurrency);
    }

    internal async Task<T> ReadAsync<T>(string path,
        Func<HttpResponseMessage, CancellationToken, Task<T>> read,
        CancellationToken ct, ServiceReadBudget? budget = null, HttpMethod? method = null)
    {
        budget ??= new();
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await ReadOnceAsync(path, read, ct, budget, method).ConfigureAwait(false);
            }
            catch (MetadataServiceException ex) when (ex.IsRateLimited && attempt == 0)
            {
                // 下一次发送重新取得资格；长冷却会由同一预算立即结束本次读取。
            }
        }
    }

    internal async Task<T> ReadOnceAsync<T>(string path,
        Func<HttpResponseMessage, CancellationToken, Task<T>> read,
        CancellationToken ct, ServiceReadBudget budget, HttpMethod? method = null)
    {
        // 资料 API 对所有列表共用两个并发名额。单部详情不占名额，图片走独立的绝对地址。
        var metadata = path.StartsWith("/v1/", StringComparison.Ordinal);
        var query = metadata && IsListQuery(path);
        if (query) await _queries.WaitAsync(ct).ConfigureAwait(false);
        var sending = false;
        try
        {
            await AcquireAsync(budget, metadata, ct).ConfigureAwait(false);
            sending = true;
            using var timeout = new CancellationTokenSource(_attemptTimeout, _time);
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            var token = cancellation.Token;
            using var request = new HttpRequestMessage(method ?? HttpMethod.Get, path);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                ObserveRateLimit(response);
                throw MetadataServiceException.RateLimited();
            }
            var result = await read(response, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return result;
        }
        finally
        {
            if (sending) _sending.Release();
            if (query) _queries.Release();
        }
    }

    private static bool IsListQuery(ReadOnlySpan<char> path)
    {
        int query = path.IndexOf('?');
        if (query >= 0) path = path[..query];
        return path is "/v1/works/airing" or "/v1/vocab" or "/v1/brief" or "/v1/search" or "/v1/search/brief"
            || path.StartsWith("/v1/mapping/", StringComparison.Ordinal)
            || path.EndsWith("/works", StringComparison.Ordinal)
            || path.EndsWith("/albums", StringComparison.Ordinal)
            || path.EndsWith("/series", StringComparison.Ordinal);
    }

    internal void ObserveRateLimit(HttpResponseMessage response)
    {
        var now = _time.GetUtcNow();
        var retry = response.Headers.RetryAfter;
        var delay = retry?.Delta ?? (retry?.Date is { } date ? date - now : TimeSpan.FromSeconds(2));
        if (delay < TimeSpan.Zero)
            delay = TimeSpan.Zero;
        // 极大的合法秒数也保留为冷却，避免日期加法溢出。
        var until = delay > DateTimeOffset.MaxValue - now ? DateTimeOffset.MaxValue : now + delay;
        bool report;
        lock (_cooldownSync)
        {
            report = now >= _notBefore;
            if (until > _notBefore)
                _notBefore = until;
        }
        if (report)
            _logger.LogWarning("Public service {Service} rate limited requests; cooling down until {Until}.",
                _http.BaseAddress?.Authority ?? response.RequestMessage?.RequestUri?.Authority, until);
    }

    private TimeSpan CooldownRemaining()
    {
        lock (_cooldownSync)
        {
            var remaining = _notBefore - _time.GetUtcNow();
            return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
        }
    }

    // 只在取得发送资格时计次。排队期间取消、命中缓存都不消费额度。
    private TimeSpan ReserveMetadataSend()
    {
        var now = _time.GetTimestamp();
        var elapsed = _time.GetElapsedTime(_lastSend, now);
        var debt = (_debt > elapsed ? _debt - elapsed : TimeSpan.Zero) + SendInterval;
        var wait = debt - SendInterval * Burst;
        if (wait > TimeSpan.Zero)
            return TimeSpan.FromMilliseconds(Math.Ceiling(wait.TotalMilliseconds));
        _lastSend = now;
        _debt = debt;
        return TimeSpan.Zero;
    }

    private async Task AcquireAsync(ServiceReadBudget budget, bool metadata, CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var delay = CooldownRemaining();
            if (delay > TimeSpan.Zero)
            {
                if (delay > budget.Remaining)
                    throw MetadataServiceException.RateLimited();
                var started = _time.GetTimestamp();
                try
                {
                    await Task.Delay(delay, _time, ct).ConfigureAwait(false);
                }
                finally
                {
                    budget.Spend(_time.GetElapsedTime(started));
                }
                continue;
            }

            await _sending.WaitAsync(ct).ConfigureAwait(false);
            lock (_cooldownSync)
            {
                if (_time.GetUtcNow() >= _notBefore)
                {
                    delay = metadata ? ReserveMetadataSend() : TimeSpan.Zero;
                    if (delay == TimeSpan.Zero) return;
                }
            }
            _sending.Release();
            // 本机限速在 HTTP 超时和服务端 429 重试预算之外；醒来后还要复查共享冷却。
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, _time, ct).ConfigureAwait(false);
        }
    }
}

internal sealed class ServiceReadBudget
{
    internal TimeSpan Remaining { get; private set; } = TimeSpan.FromSeconds(30);
    internal void Spend(TimeSpan elapsed) => Remaining = TimeSpan.FromTicks(Math.Max(0, (Remaining - elapsed).Ticks));
}
