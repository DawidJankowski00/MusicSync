using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MusicSync.PcServer.Auth;
using MusicSync.PcServer.Endpoints.Health;
using MusicSync.PcServer.Services;

namespace MusicSync.PcServer.Tests.Tools;

/// <summary>
/// Testy aktualizacji narzędzi w tle (<see cref="ToolUpdateService"/> i endpointy <c>/api/tools/update*</c>):
/// niezależność od rozłączenia klienta, brak dublowania równoległych żądań i raportowanie błędów.
/// </summary>
public sealed class ToolUpdateBackgroundTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "musicsync-toolupdate-tests-" + Guid.NewGuid().ToString("N"));

    private string ToolsDir => Path.Combine(_root, "tools");
    private string WorkDir => Path.Combine(_root, "work");

    public ToolUpdateBackgroundTests()
    {
        Directory.CreateDirectory(ToolsDir);
        Directory.CreateDirectory(WorkDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task GetStatus_requires_api_key_and_starts_idle()
    {
        await using var factory = new ToolUpdateServerFactory(ToolsDir, WorkDir, new BlockingToolProcessRunner());

        using var anonClient = factory.CreateClient();
        using var unauthResp = await anonClient.GetAsync("/api/tools/update/status");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthResp.StatusCode);

        using var authClient = CreateAuthorizedClient(factory);
        using var resp = await authClient.GetAsync("/api/tools/update/status");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        Assert.Equal("idle", doc.RootElement.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("succeeded").ValueKind);
    }

    [Fact]
    public async Task Client_disconnect_or_request_abort_does_not_cancel_background_ytDlp_or_pip()
    {
        var ytDlpStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseYtDlp = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pipStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releasePip = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var runner = new BlockingToolProcessRunner
        {
            OnRunAsync = async (_, args, ct) =>
            {
                if (args.SequenceEqual(["-U"]))
                {
                    ytDlpStarted.TrySetResult();
                    await releaseYtDlp.Task.WaitAsync(TimeSpan.FromSeconds(15), ct);
                    return new ToolProcessOutput(0, "yt-dlp updated", string.Empty);
                }

                if (args.SequenceEqual(["install", "-U", "spotdl"]))
                {
                    pipStarted.TrySetResult();
                    await releasePip.Task.WaitAsync(TimeSpan.FromSeconds(15), ct);
                    return new ToolProcessOutput(0, "Successfully installed spotdl", string.Empty);
                }

                return new ToolProcessOutput(0, "1.0.0", string.Empty);
            }
        };

        await using var factory = new ToolUpdateServerFactory(ToolsDir, WorkDir, runner);

        // 1. Zlecamy aktualizację z bezpiecznym limitem czasu żądania (5 s vs 15 s blokady yt-dlp) — odpowiedź 202
        //    wraca od razu, zanim yt-dlp skończy, a następnie jawnie zrywamy połączenie klienta po starcie yt-dlp w tle.
        using (var postClient = CreateAuthorizedClient(factory))
        using (var postCts = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
        {
            using var postResp = await postClient.PostAsync("/api/tools/update", content: null, postCts.Token);
            Assert.Equal(HttpStatusCode.Accepted, postResp.StatusCode);
            using var postDoc = JsonDocument.Parse(await postResp.Content.ReadAsStringAsync(postCts.Token));
            Assert.Equal("running", postDoc.RootElement.GetProperty("state").GetString());

            await ytDlpStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(postCts.IsCancellationRequested);
            Assert.False(releaseYtDlp.Task.IsCompleted);
            postCts.Cancel();
        }

        // 2. Odblokowujemy yt-dlp oraz pip po zamknięciu połączenia klienta — oba muszą dokończyć się bez anulowania.
        releaseYtDlp.TrySetResult();
        await pipStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        releasePip.TrySetResult();

        using var statusClient = CreateAuthorizedClient(factory);
        var completedDoc = await WaitForCompletedStatusAsync(statusClient);
        using (completedDoc)
        {
            Assert.True(completedDoc.RootElement.GetProperty("succeeded").GetBoolean());
            Assert.True(completedDoc.RootElement.GetProperty("ytDlp").GetProperty("succeeded").GetBoolean());
            Assert.True(completedDoc.RootElement.GetProperty("spotDl").GetProperty("succeeded").GetBoolean());
            Assert.Equal(JsonValueKind.Null, completedDoc.RootElement.GetProperty("errorMessage").ValueKind);
        }

        Assert.Contains(runner.ObservedTokens, entry => entry.Args == "-U" && !entry.WasCanceled);
        Assert.Contains(runner.ObservedTokens, entry => entry.Args == "install -U spotdl" && !entry.WasCanceled);
    }

    [Fact]
    public async Task Duplicate_and_concurrent_PostToolsUpdate_requests_do_not_start_second_update()
    {
        var ytDlpStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseYtDlp = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var runner = new BlockingToolProcessRunner
        {
            OnRunAsync = async (_, args, ct) =>
            {
                if (args.SequenceEqual(["-U"]))
                {
                    ytDlpStarted.TrySetResult();
                    await releaseYtDlp.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                    return new ToolProcessOutput(0, "yt-dlp updated", string.Empty);
                }

                return new ToolProcessOutput(0, "ok", string.Empty);
            }
        };

        await using var factory = new ToolUpdateServerFactory(ToolsDir, WorkDir, runner);
        using var client = CreateAuthorizedClient(factory);

        using var firstResp = await client.PostAsync("/api/tools/update", content: null);
        Assert.Equal(HttpStatusCode.Accepted, firstResp.StatusCode);

        await ytDlpStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // 5 równoległych żądań w trakcie działania aktualizacji nie może uruchomić drugiej aktualizacji.
        var duplicateTasks = Enumerable.Range(0, 5)
            .Select(_ => client.PostAsync("/api/tools/update", content: null))
            .ToArray();

        var duplicateResponses = await Task.WhenAll(duplicateTasks);
        foreach (var resp in duplicateResponses)
        {
            using (resp)
            {
                Assert.Equal(HttpStatusCode.Accepted, resp.StatusCode);
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                Assert.Equal("running", doc.RootElement.GetProperty("state").GetString());
            }
        }

        releaseYtDlp.TrySetResult();
        using var completedDoc = await WaitForCompletedStatusAsync(client);
        Assert.True(completedDoc.RootElement.GetProperty("succeeded").GetBoolean());

        // Chwila na ewentualne błędne drugie przejście pętli BackgroundService przy sabotażu deduplikacji.
        await Task.Delay(100);

        Assert.Equal(1, runner.CountMatching(["-U"]));
        Assert.Equal(1, runner.CountMatching(["install", "-U", "spotdl"]));
    }

    [Fact]
    public async Task Failed_tool_update_is_reported_in_status_with_error_message_and_allows_retry()
    {
        var shouldFailPip = true;
        var runner = new BlockingToolProcessRunner
        {
            OnRunAsync = (_, args, _) =>
            {
                if (args.SequenceEqual(["install", "-U", "spotdl"]) && shouldFailPip)
                {
                    return Task.FromResult(new ToolProcessOutput(1, string.Empty, "Brak uprawnień pip"));
                }

                return Task.FromResult(new ToolProcessOutput(0, "ok", string.Empty));
            }
        };

        await using var factory = new ToolUpdateServerFactory(ToolsDir, WorkDir, runner);
        using var client = CreateAuthorizedClient(factory);

        using (var firstPost = await client.PostAsync("/api/tools/update", content: null))
        {
            Assert.Equal(HttpStatusCode.Accepted, firstPost.StatusCode);
        }

        using (var failedDoc = await WaitForCompletedStatusAsync(client))
        {
            Assert.False(failedDoc.RootElement.GetProperty("succeeded").GetBoolean());
            Assert.True(failedDoc.RootElement.GetProperty("ytDlp").GetProperty("succeeded").GetBoolean());
            Assert.False(failedDoc.RootElement.GetProperty("spotDl").GetProperty("succeeded").GetBoolean());
            var errorMessage = failedDoc.RootElement.GetProperty("errorMessage").GetString();
            Assert.Contains("spotDL", errorMessage, StringComparison.Ordinal);
            Assert.Contains("Brak uprawnień pip", errorMessage, StringComparison.Ordinal);
        }

        // Po nieudanej próbie ponowne żądanie powinno uruchomić kolejną aktualizację i zakończyć się sukcesem.
        shouldFailPip = false;
        using (var retryPost = await client.PostAsync("/api/tools/update", content: null))
        {
            Assert.Equal(HttpStatusCode.Accepted, retryPost.StatusCode);
        }

        using var retryDoc = await WaitForCompletedStatusAsync(client);
        Assert.True(retryDoc.RootElement.GetProperty("succeeded").GetBoolean());
        Assert.Equal(2, runner.CountMatching(["-U"]));
        Assert.Equal(2, runner.CountMatching(["install", "-U", "spotdl"]));
    }

    private static HttpClient CreateAuthorizedClient(WebApplicationFactory<Program> factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(ApiKeyMiddleware.HeaderName, "test-api-key-ms22");
        return client;
    }

    private static async Task<JsonDocument> WaitForCompletedStatusAsync(HttpClient client)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            using var resp = await client.GetAsync("/api/tools/update/status");
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);

            var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            if (doc.RootElement.GetProperty("state").GetString() == "completed")
            {
                return doc;
            }

            doc.Dispose();
            await Task.Delay(20);
        }

        throw new TimeoutException("ToolUpdateService did not complete within 5s.");
    }

    private sealed class ToolUpdateServerFactory(
        string toolsDir,
        string workDir,
        BlockingToolProcessRunner processRunner)
        : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Server:ApiKey"] = "test-api-key-ms22",
                    ["Server:WorkDirectory"] = workDir,
                    ["Tools:SearchPath"] = "false",
                    ["Tools:DownloadMissingOnStartup"] = "false",
                    ["Tools:SpotDlStandaloneDownload"] = "false",
                    ["Tools:ToolsDirectory"] = toolsDir,
                    ["Tools:AutoUpdate:Enabled"] = "false"
                }));

            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IEngineAvailabilityProbe>();
                services.AddSingleton<IEngineAvailabilityProbe>(new FixedEngineProbe());

                services.RemoveAll<IToolProcessRunner>();
                services.AddSingleton<IToolProcessRunner>(processRunner);
            });
        }
    }

    private sealed class FixedEngineProbe : IEngineAvailabilityProbe
    {
        public Task<EngineAvailability> GetAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new EngineAvailability(SpotDl: true, SpotifyDirect: false));
    }

    private sealed class BlockingToolProcessRunner : IToolProcessRunner
    {
        private readonly Lock _gate = new();
        private readonly List<(string FileName, IReadOnlyList<string> Arguments)> _invocations = [];
        private readonly List<(string Args, bool WasCanceled)> _observedTokens = [];

        public Func<string, IReadOnlyList<string>, CancellationToken, Task<ToolProcessOutput>>? OnRunAsync { get; init; }

        public IReadOnlyList<(string Args, bool WasCanceled)> ObservedTokens
        {
            get
            {
                lock (_gate)
                {
                    return _observedTokens.ToList();
                }
            }
        }

        public int CountMatching(IReadOnlyList<string> expectedArgs)
        {
            lock (_gate)
            {
                return _invocations.Count(entry => entry.Arguments.SequenceEqual(expectedArgs));
            }
        }

        public async Task<ToolProcessOutput> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            string? workingDirectory = null,
            CancellationToken cancellationToken = default)
        {
            var argsCopy = arguments.ToArray();
            lock (_gate)
            {
                _invocations.Add((fileName, argsCopy));
            }

            var output = OnRunAsync is not null
                ? await OnRunAsync(fileName, argsCopy, cancellationToken).ConfigureAwait(false)
                : new ToolProcessOutput(0, "updated", string.Empty);

            lock (_gate)
            {
                _observedTokens.Add((string.Join(' ', argsCopy), cancellationToken.IsCancellationRequested));
            }

            return output;
        }
    }
}
