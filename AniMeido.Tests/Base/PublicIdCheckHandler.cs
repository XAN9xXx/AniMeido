using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;

namespace AniMeido.Tests;

internal sealed class PublicIdCheckHandler : HttpMessageHandler
{
    internal ConcurrentQueue<string> Paths { get; } = [];
    internal string Version { get; set; } = "v1";
    internal bool Fail { get; set; }
    internal int FailOnRequest { get; set; }
    internal Func<int, (string Status, int? Target)> Mapping { get; set; } = id => ("active", id + 100);
    internal Func<int, (string? Status, int? Target)> Work { get; set; } = id => (id % 2 == 0 ? "airing" : "finished", null);
    internal Func<int, HttpResponseMessage>? Detail { get; set; }
    internal HttpClient Client() => new(this, false) { BaseAddress = new Uri("https://fixture.invalid") };
    internal static int[] Ids(string path) => path.Split("ids=", StringSplitOptions.None)[1].Split(',').Select(int.Parse).ToArray();
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var path = request.RequestUri!.PathAndQuery; Paths.Enqueue(path);
        if (Fail || Paths.Count == FailOnRequest) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        if (request.RequestUri.AbsolutePath.StartsWith("/v1/works/", StringComparison.Ordinal) && Detail is not null)
            return Task.FromResult(Detail(int.Parse(request.RequestUri.AbsolutePath.Split('/')[^1])));
        object body = request.Method == HttpMethod.Head ? new { items = Array.Empty<object>() } : new
        {
            items = Ids(path).Select(id =>
            {
                if (path.Contains("mapping", StringComparison.Ordinal)) { var (status, target) = Mapping(id); return (object)new { sourceId = id.ToString(), status, publicId = target }; }
                var work = Work(id); return new { id, status = work.Status, mergedInto = work.Target };
            }).ToList(),
        };
        return Task.FromResult(Reply(body));
    }
    internal HttpResponseMessage Reply(object body, HttpStatusCode status = HttpStatusCode.OK)
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
        response.Headers.Add("X-Data-Version", Version); return response;
    }
}
