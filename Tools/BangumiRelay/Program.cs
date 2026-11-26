using AniMeido.BangumiRelay;

var id = Environment.GetEnvironmentVariable("BANGUMI_CLIENT_ID");
var credentials = Environment.GetEnvironmentVariable("CREDENTIALS_DIRECTORY");
var workerKey = credentials is null ? Environment.GetEnvironmentVariable("BANGUMI_WORKER_KEY")
    : File.ReadAllText(Path.Combine(credentials, "worker-key")).TrimEnd('\r','\n');
if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(workerKey))
    throw new InvalidOperationException("缺少应用 ID 或出站 Worker 调用凭据。");
using var upstream = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
{
    Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 16384
};
upstream.DefaultRequestHeaders.UserAgent.ParseAdd("AniMeido-Bangumi/0.1 (https://github.com/XAN9xXx/AniMeido)");
await using var relay = Relay.Build(id, workerKey, upstream, 18766);
await relay.RunAsync();
