using System.Net;
using System.Security.Cryptography;
using System.Text;
using MusicSync.AndroidApp.Services;

namespace MusicSync.AndroidApp.Tests.AppUpdate;

/// <summary>Fałszywy serwer HTTP: odpowiedź zależna od adresu, z zapisem zapytań.</summary>
internal sealed class FakeHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<HttpRequestMessage> Requests { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Requests.Add(request);
        return Task.FromResult(respond(request));
    }
}

/// <summary>Fałszywe wydanie: odpowiedź releases/latest, MusicSync.apk i SHA256SUMS.txt pod stałymi adresami.</summary>
internal sealed class FakeRelease
{
    public const string ApiBase = "http://releases.test";
    public const string LatestUrl = ApiBase + "/repos/DawidJankowski00/MusicSync/releases/latest";
    public const string ApkUrl = "http://releases.test/download/MusicSync.apk";
    public const string SumsUrl = "http://releases.test/download/SHA256SUMS.txt";

    public string Tag { get; set; } = "v1.2.0";
    public bool Prerelease { get; set; }
    public byte[] Apk { get; set; } = Encoding.UTF8.GetBytes(new string('A', 50_000));
    public long? DeclaredApkSize { get; set; }
    public string? SumsOverride { get; set; }
    public HttpStatusCode LatestStatus { get; set; } = HttpStatusCode.OK;
    public HttpStatusCode ApkStatus { get; set; } = HttpStatusCode.OK;
    public bool ApkThrows { get; set; }
    public int? ApkBreaksAfterBytes { get; set; }

    public string Sha256 => Convert.ToHexStringLower(SHA256.HashData(Apk));

    public string LatestJson() => $$"""
        {
          "tag_name": "{{Tag}}",
          "draft": false,
          "prerelease": {{(Prerelease ? "true" : "false")}},
          "assets": [
            { "name": "PcServer-win-x64.zip", "size": 1000, "browser_download_url": "http://releases.test/download/PcServer-win-x64.zip" },
            { "name": "MusicSync.apk", "size": {{DeclaredApkSize ?? Apk.Length}}, "browser_download_url": "{{ApkUrl}}" },
            { "name": "SHA256SUMS.txt", "size": 200, "browser_download_url": "{{SumsUrl}}" }
          ]
        }
        """;

    public FakeHttpHandler CreateHandler() => new(request =>
    {
        var url = request.RequestUri!.ToString();
        return url switch
        {
            LatestUrl when LatestStatus != HttpStatusCode.OK => new HttpResponseMessage(LatestStatus),
            LatestUrl => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(LatestJson()) },
            SumsUrl => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(SumsOverride ?? $"{new string('0', 64)}  PcServer-win-x64.zip\n{Sha256}  MusicSync.apk\n")
            },
            ApkUrl when ApkThrows => throw new HttpRequestException("Connection reset."),
            ApkUrl when ApkStatus != HttpStatusCode.OK => new HttpResponseMessage(ApkStatus),
            ApkUrl when ApkBreaksAfterBytes is { } limit => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new BreakingStream(Apk, limit))
            },
            ApkUrl => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Apk) },
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        };
    });

    public AppUpdateRelease ToRelease() =>
        ((GitHubReleasesClient.ParseLatest(LatestJson())).Release)!;
}

/// <summary>Strumień, który po <paramref name="limit"/> bajtach zrywa połączenie (jak utrata sieci w połowie pobierania).</summary>
internal sealed class BreakingStream(byte[] data, int limit) : MemoryStream(data)
{
    public override int Read(byte[] buffer, int offset, int count)
    {
        if (Position >= limit)
        {
            throw new IOException("Connection reset during the download.");
        }

        return base.Read(buffer, offset, (int)Math.Min(count, limit - Position));
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        Task.FromResult(Read(buffer, offset, count));

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var array = new byte[buffer.Length];
        var read = Read(array, 0, array.Length);
        array.AsSpan(0, read).CopyTo(buffer.Span);
        return ValueTask.FromResult(read);
    }
}

internal sealed class FakeInstaller : IAppUpdateInstaller
{
    public List<string> Installed { get; } = [];
    public AppInstallStart Result { get; set; } = AppInstallStart.InstallerOpened;

    public event Action<AppInstallSessionOutcome>? InstallCompleted;

    public AppInstallStart Install(string apkPath)
    {
        Installed.Add(apkPath);
        return Result;
    }

    public void RaiseInstallCompleted(AppInstallSessionOutcome outcome) =>
        InstallCompleted?.Invoke(outcome);
}

internal sealed class FakeSignatureReader : IAppSignatureReader
{
    public IReadOnlyList<string> InstalledDigests { get; set; } = ["aabbccdd"];
    public IReadOnlyList<string> ApkDigests { get; set; } = ["aabbccdd"];
    public bool ThrowOnRead { get; set; }

    public IReadOnlyList<string> GetInstalledSignerDigests() =>
        ThrowOnRead ? throw new InvalidOperationException("Cannot read installed signers.") : InstalledDigests;

    public IReadOnlyList<string> GetApkSignerDigests(string apkPath) =>
        ThrowOnRead ? throw new InvalidOperationException("Cannot read APK signers.") : ApkDigests;
}

internal sealed class FakeNotifier : IAppUpdateNotifier
{
    public List<AppVersion> Notified { get; } = [];

    public void NotifyUpdateAvailable(AppVersion version) => Notified.Add(version);
}

internal sealed class MemoryStateStore : IAppUpdateStateStore
{
    public AppUpdateState State { get; set; } = new();

    public AppUpdateState Load() => State;

    public void Save(AppUpdateState state) => State = state;
}

/// <summary>Katalog tymczasowy na pobrane pliki, usuwany po teście.</summary>
internal sealed class TempDirectory : IDisposable
{
    public TempDirectory()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "musicsync-appupdate-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string[] Files => Directory.GetFiles(Path);

    public void Dispose()
    {
        if (Directory.Exists(Path))
        {
            Directory.Delete(Path, recursive: true);
        }
    }
}

/// <summary>Usługa złożona z fałszywego serwera wydań, instalatora i magazynu.</summary>
internal sealed class AppUpdateHarness : IDisposable
{
    public AppUpdateHarness(string installedVersion = "1.0.0")
    {
        Handler = Release.CreateHandler();
        var http = new HttpClient(new DelegatingProxy(this));
        Service = new AppUpdateService(
            new GitHubReleasesClient(http, FakeRelease.ApiBase),
            new AppUpdateDownloader(http, Directory.Path),
            Installer,
            Store,
            Notifier,
            installedVersion,
            SignatureReader);
    }

    public FakeRelease Release { get; } = new();
    public FakeHttpHandler Handler { get; private set; }
    public FakeInstaller Installer { get; } = new();
    public FakeSignatureReader SignatureReader { get; } = new();
    public FakeNotifier Notifier { get; } = new();
    public MemoryStateStore Store { get; } = new();
    public TempDirectory Directory { get; } = new();
    public AppUpdateService Service { get; }
    public Exception? NetworkFailure { get; set; }

    public int RequestsTo(string url) => Handler.Requests.Count(r => r.RequestUri!.ToString() == url);

    public void Dispose() => Directory.Dispose();

    /// <summary>Odpowiada aktualnym stanem <see cref="Release"/> (test może go zmienić po zbudowaniu usługi).</summary>
    private sealed class DelegatingProxy(AppUpdateHarness owner) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (owner.NetworkFailure is { } failure)
            {
                owner.Handler.Requests.Add(request);
                throw failure;
            }

            var handler = owner.Release.CreateHandler();
            using var invoker = new HttpMessageInvoker(handler);
            var response = await invoker.SendAsync(request, cancellationToken);
            owner.Handler.Requests.AddRange(handler.Requests);
            return response;
        }
    }
}
