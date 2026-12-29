using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AniMeido.App.Services;
using AniMeido.Updates;
using AniMeido.Updates.Install;

namespace AniMeido.Tests;

internal sealed class InstalledUpdateFixture : IDisposable
{
    private readonly MockAppDataPaths _paths = new();
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly InstalledAppContext _context;
    public string Root { get; }
    public InstallStateStore Store { get; }
    public InstalledUpdateService Service { get; }
    public IHttpClientFactory ClientFactory => new Factory(this);
    internal InstalledAppContext Context => _context;
    public byte[] ManifestBytes { get; }
    public byte[] Signature { get; set; }
    public byte[] PackageBytes { get; }
    public List<(string Uri, long? From)> Requests { get; } = [];
    public List<SynchronizationContext?> ClientContexts { get; } = [];
    public List<SynchronizationContext?> RequestContexts { get; } = [];
    public Func<HttpRequestMessage, HttpResponseMessage>? Response { get; set; }

    public InstalledUpdateFixture(string channel = "stable", string version = "2.3.0",
        string currentVersion = "2.2.0", string minimum = "2.2.0", TimeSpan? lockTimeout = null)
    {
        Root = Path.Combine(_paths.RootDirectory, "install");
        AddVersion(currentVersion);
        Store = new InstallStateStore(Root);
        Store.Write(new InstallState { Current = currentVersion, CurrentHealthy = true });
        _context = new InstalledAppContext(InstallLayout.ExecutablePath(Root, currentVersion), lockTimeout);
        using var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var output = archive.CreateEntry(InstallLayout.AppFileName, CompressionLevel.NoCompression).Open();
            output.Write(new byte[200_000]); // 大于下载器缓冲区，保证取消测试留下一部分。
        }
        PackageBytes = zip.ToArray();
        ManifestBytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = 1, channel, version, releaseDate = "2026-10-04", minUpdatableFrom = minimum, notes = "test notes",
            package = new
            {
                urls = new[] { $"https://dl.animeido.com/updates/win-x64/{channel}/test.zip" },
                size = PackageBytes.Length, sha256 = Convert.ToHexString(SHA256.HashData(PackageBytes)),
            },
        });
        Signature = Encoding.ASCII.GetBytes(Convert.ToBase64String(_key.SignData(ManifestBytes,
            HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));
        Service = CreateService(_ => false);
    }

    public string AddVersion(string version)
    {
        var directory = InstallLayout.VersionDirectory(Root, version);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, InstallLayout.AppFileName), "never executed");
        return directory;
    }

    public void SetStartupCleanup(Task task) => _context.StartupCleanup = task;

    public InstalledUpdateService CreateService(Func<ProcessStartInfo, bool> start, InstalledAppContext? context = null)
        => new(ClientFactory, context ?? _context, [Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo())], start);

    private HttpResponseMessage Respond(HttpRequestMessage request)
    {
        RequestContexts.Add(SynchronizationContext.Current);
        var uri = request.RequestUri!.AbsoluteUri;
        var offset = request.Headers.Range?.Ranges.First().From;
        Requests.Add((uri, offset));
        if (Response is not null)
            return Response(request);
        var bytes = uri.EndsWith(".sig", StringComparison.Ordinal) ? Signature
            : uri.EndsWith(".json", StringComparison.Ordinal) ? ManifestBytes : PackageBytes;
        var content = new ByteArrayContent(bytes, (int)(offset ?? 0), bytes.Length - (int)(offset ?? 0));
        if (offset is { } from)
            content.Headers.ContentRange = new ContentRangeHeaderValue(from, bytes.Length - 1, bytes.Length);
        return new HttpResponseMessage(offset is null ? HttpStatusCode.OK : HttpStatusCode.PartialContent)
            { RequestMessage = request, Content = content };
    }

    private sealed class Factory(InstalledUpdateFixture fixture) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
        {
            Assert.Equal(InstalledUpdateService.HttpClientName, name);
            fixture.ClientContexts.Add(SynchronizationContext.Current);
            return new HttpClient(new Handler(fixture));
        }
    }

    private sealed class Handler(InstalledUpdateFixture fixture) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(fixture.Respond(request));
        }
    }

    public void Dispose()
    {
        _key.Dispose();
        _paths.Dispose();
    }
}
