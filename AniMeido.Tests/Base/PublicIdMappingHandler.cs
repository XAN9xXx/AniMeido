using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;

namespace AniMeido.Tests;

internal sealed class PublicIdMappingHandler : HttpMessageHandler
{
    internal ConcurrentQueue<string> Paths { get; } = new();
    internal Func<int, (int? Id, string Status)> Work { get; set; } = id => (id + 100, "active");
    internal Func<int, (int? Id, string Status)> Participant { get; set; } = id => (id + 1000, "active");
    internal bool RejectAll { get; set; }
    internal bool FailAllRequests { get; set; }
    internal int FailOnMappingBatch { get; set; }
    internal bool SwitchVersionOnSecondBatch { get; set; }
    internal bool OmitResult { get; set; }
    private int _batch;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Assert.False(RejectAll, "Unexpected network request");
        var path = request.RequestUri!.PathAndQuery; Paths.Enqueue(path);
        if (FailAllRequests) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        object body; var version = "20261019.2";
        if (request.RequestUri.AbsolutePath.StartsWith("/v1/mapping/", StringComparison.Ordinal))
        {
            _batch++;
            if (_batch == FailOnMappingBatch) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            if (SwitchVersionOnSecondBatch && _batch == 2) version = "20261020.1";
            var ids = Query(path, "ids").Split(',').Select(int.Parse).ToList();
            Assert.InRange(ids.Count, 1, 100); Assert.Equal("bangumi", Query(path, "source"));
            if (OmitResult) ids.RemoveAt(0);
            body = new { items = ids.Select(id =>
            {
                var mapped = request.RequestUri.AbsolutePath.EndsWith("/work", StringComparison.Ordinal) ? Work(id) : Participant(id);
                return new { sourceId = id.ToString(), publicId = mapped.Id, status = mapped.Status };
            }).ToList() };
        }
        else
        {
            var category = Query(path, "category");
            var (code, name) = category switch
            {
                "tag" => ("sci-fi", "科幻"), "format" => ("tv", "TV"), "country" => ("JP", "日本"),
                "source_type" => ("manga", "漫画改编"), _ => throw new InvalidOperationException(category),
            };
            body = new { items = new[] { new { category, code, nameZh = name } } };
        }
        var result = new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
        result.Headers.Add("X-Data-Version", version);
        return Task.FromResult(result);
    }

    internal static string Query(string path, string key) => new Uri("https://fixture" + path).Query.TrimStart('?').Split('&')
        .Select(p => p.Split('=', 2)).Single(p => p[0] == key)[1];
}
