using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MusicSync.AndroidApp.Services;
using MusicSync.Shared;

namespace MusicSync.AndroidApp.Tests;

/// <summary>
/// Ponawianie pobierania i usuwanie zadania na PC, na prawdziwym <see cref="SyncApiClient"/> i handlerze HTTP,
/// który udaje serwer PC i potrafi zerwać połączenie w środku pliku.
/// </summary>
public sealed class RetryDownloadTests : IDisposable
{
    private const string ApiKey = "test-key";
    private const string PlaylistUrl = "https://open.spotify.com/playlist/6XrnWzz8pX8GdbAyceGoQC";

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "musicsync-retry-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FakePcServer _server = new();
    private readonly RecordingLibrary _library = new();
    private readonly List<TimeSpan> _delays = [];

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Connection_dropped_mid_file_is_resumed_from_the_offset_and_the_file_is_saved_whole()
    {
        var content = CreateContent(100_000);
        _server.AddFile("A - Long.mp3", content);
        _server.DropAfter("A - Long.mp3", 40_000);
        var (orchestrator, jobId) = await StartCompletedJobAsync();

        await orchestrator.PollOnceAsync();

        var requests = _server.FileRequests("A - Long.mp3");
        Assert.Equal([null, 40_000L], requests.Select(r => r.RangeFrom));
        var saved = Assert.Single(_library.Saved);
        Assert.Equal(content, saved.Bytes);
        Assert.Equal([TimeSpan.FromSeconds(1)], _delays);
        var snapshot = Assert.Single(orchestrator.Jobs);
        Assert.Equal(SyncJobPhase.Completed, snapshot.Phase);
        Assert.Equal("Saved 1, already present 0 (of 1).", snapshot.LastMessage);
        Assert.Equal([jobId], _server.DeletedJobs);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_tempDir));
    }

    [Fact]
    public async Task Every_retry_waits_longer_and_resumes_where_the_previous_attempt_stopped()
    {
        var content = CreateContent(90_000);
        _server.AddFile("A - Flaky.mp3", content);
        _server.DropAfter("A - Flaky.mp3", 20_000, 30_000, 25_000);
        var (orchestrator, _) = await StartCompletedJobAsync(maxAttempts: 5);

        await orchestrator.PollOnceAsync();

        Assert.Equal([null, 20_000L, 50_000L, 75_000L], _server.FileRequests("A - Flaky.mp3").Select(r => r.RangeFrom));
        Assert.Equal([TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)], _delays);
        Assert.Equal(content, Assert.Single(_library.Saved).Bytes);
    }

    [Fact]
    public async Task Exhausted_retries_fail_the_file_with_a_readable_error_and_keep_the_job_on_the_PC()
    {
        _server.AddFile("A - 1.mp3", CreateContent(10_000));
        _server.AddFile("B - Dead.mp3", CreateContent(50_000));
        _server.DropAfter("B - Dead.mp3", 1_000, 1_000, 1_000);
        var (orchestrator, _) = await StartCompletedJobAsync(maxAttempts: 3);

        await orchestrator.PollOnceAsync();

        Assert.Equal(3, _server.FileRequests("B - Dead.mp3").Count);
        Assert.Equal([TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)], _delays);
        Assert.Equal(["A - 1.mp3"], _library.Saved.Select(s => s.FileName));
        var snapshot = Assert.Single(orchestrator.Jobs);
        Assert.Equal(SyncJobPhase.Failed, snapshot.Phase);
        Assert.Equal(1, snapshot.FailedFiles);
        Assert.StartsWith("Saved 1, already present 0, errors 1 (of 2). Error: B - Dead.mp3: could not download after 3 attempts (", snapshot.LastMessage, StringComparison.Ordinal);
        Assert.Contains("Przerwano połączenie", snapshot.LastMessage, StringComparison.Ordinal);
        Assert.Empty(_server.DeletedJobs);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_tempDir));
    }

    [Fact]
    public async Task Missing_file_on_the_server_is_not_retried()
    {
        _server.AddFile("A - 1.mp3", CreateContent(1_000));
        _server.Missing.Add("A - 1.mp3");
        var (orchestrator, _) = await StartCompletedJobAsync();

        await orchestrator.PollOnceAsync();

        Assert.Single(_server.FileRequests("A - 1.mp3"));
        Assert.Empty(_delays);
        Assert.Equal(1, Assert.Single(orchestrator.Jobs).FailedFiles);
        Assert.Empty(_server.DeletedJobs);
    }

    [Fact]
    public async Task Corrupted_download_is_retried_from_the_start_not_resumed()
    {
        var content = CreateContent(30_000);
        _server.AddFile("A - 1.mp3", content);
        _server.CorruptOnce.Add("A - 1.mp3");
        var (orchestrator, _) = await StartCompletedJobAsync();

        await orchestrator.PollOnceAsync();

        Assert.Equal([null, null], _server.FileRequests("A - 1.mp3").Select(r => r.RangeFrom));
        Assert.Equal(content, Assert.Single(_library.Saved).Bytes);
    }

    [Fact]
    public async Task Job_is_deleted_on_the_PC_only_when_every_listed_file_is_in_the_library()
    {
        _server.AddFile("A - New.mp3", CreateContent(5_000));
        _server.AddFile("B - Old.mp3", CreateContent(6_000));
        _library.Existing.Add("B - Old.mp3");
        var (orchestrator, jobId) = await StartCompletedJobAsync();

        await orchestrator.PollOnceAsync();

        Assert.Equal([jobId], _server.DeletedJobs);
        Assert.Equal("Saved 1, already present 1 (of 2).", Assert.Single(orchestrator.Jobs).LastMessage);
    }

    [Fact]
    public async Task Job_is_not_deleted_while_the_server_is_still_working()
    {
        _server.AddFile("A - 1.mp3", CreateContent(5_000));
        _server.Status = JobStatus.Running;
        var (orchestrator, _) = await StartCompletedJobAsync();

        await orchestrator.PollOnceAsync();

        Assert.Empty(_server.DeletedJobs);
        Assert.Empty(_library.Saved);
    }

    [Fact]
    public async Task Failed_delete_is_reported_but_does_not_fail_the_saved_job()
    {
        _server.AddFile("A - 1.mp3", CreateContent(5_000));
        _server.DeleteStatus = HttpStatusCode.Conflict;
        var (orchestrator, _) = await StartCompletedJobAsync();

        await orchestrator.PollOnceAsync();

        var snapshot = Assert.Single(orchestrator.Jobs);
        Assert.Equal(SyncJobPhase.Completed, snapshot.Phase);
        Assert.StartsWith("Saved 1, already present 0 (of 1). Files remained on PC", snapshot.LastMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void Retry_delays_grow_exponentially_up_to_the_limit()
    {
        var policy = new RetryPolicy
        {
            InitialDelay = TimeSpan.FromSeconds(1),
            Multiplier = 2,
            MaxDelay = TimeSpan.FromSeconds(5)
        };

        Assert.Equal(
            [1, 2, 4, 5, 5],
            Enumerable.Range(1, 5).Select(attempt => policy.GetDelay(attempt).TotalSeconds));
        Assert.True(RetryPolicy.IsTransient(new SyncApiException(SyncApiErrorKind.NetworkError, "x")));
        Assert.True(RetryPolicy.IsTransient(new SyncApiException(SyncApiErrorKind.ServerError, "x")));
        Assert.True(RetryPolicy.IsTransient(new SyncApiException(SyncApiErrorKind.ChecksumMismatch, "x")));
        Assert.False(RetryPolicy.IsTransient(new SyncApiException(SyncApiErrorKind.NotFound, "x")));
        Assert.False(RetryPolicy.IsTransient(new SyncApiException(SyncApiErrorKind.Unauthorized, "x")));
        Assert.False(RetryPolicy.IsTransient(new IOException("dysk pełny")));
    }

    private async Task<(SyncOrchestrator Orchestrator, Guid JobId)> StartCompletedJobAsync(int maxAttempts = 3)
    {
        var client = new SyncApiClient(new HttpClient(_server));
        client.Configure("http://10.0.2.2:5000", ApiKey);
        var orchestrator = new SyncOrchestrator(
            client,
            _library,
            new SyncOrchestratorOptions
            {
                TempDirectory = _tempDir,
                DownloadRetry = new RetryPolicy { MaxAttempts = maxAttempts }
            },
            (delay, _) =>
            {
                _delays.Add(delay);
                return Task.CompletedTask;
            });

        var job = await orchestrator.StartJobAsync(PlaylistUrl, DownloadEngine.SpotDl, "Mix");
        return (orchestrator, job.JobId);
    }

    private static byte[] CreateContent(int length)
    {
        var bytes = new byte[length];
        new Random(length).NextBytes(bytes);
        return bytes;
    }

    /// <summary>Serwer PC w pamięci: zadania, pliki z obsługą Range i zrywaniem połączenia, DELETE.</summary>
    private sealed class FakePcServer : HttpMessageHandler
    {
        private readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Queue<int>> _drops = new(StringComparer.Ordinal);
        private readonly ConcurrentQueue<(string FileName, long? RangeFrom)> _fileRequests = new();
        private Guid _jobId;

        public JobStatus Status { get; set; } = JobStatus.Completed;
        public HashSet<string> Missing { get; } = [];
        public HashSet<string> CorruptOnce { get; } = [];
        public HttpStatusCode DeleteStatus { get; set; } = HttpStatusCode.NoContent;
        public List<Guid> DeletedJobs { get; } = [];

        public void AddFile(string fileName, byte[] content) => _files[fileName] = content;

        /// <summary>Kolejne żądania pliku zrywają połączenie po podanej liczbie bajtów treści.</summary>
        public void DropAfter(string fileName, params int[] bytes) => _drops[fileName] = new Queue<int>(bytes);

        public List<(string FileName, long? RangeFrom)> FileRequests(string fileName) =>
            _fileRequests.Where(r => r.FileName == fileName).ToList();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(ApiKey, request.Headers.GetValues("X-Api-Key").Single());
            var segments = request.RequestUri!.AbsolutePath.Trim('/').Split('/');

            if (request.Method == HttpMethod.Post && segments is ["api", "jobs"])
            {
                _jobId = Guid.NewGuid();
                return Json(HttpStatusCode.Accepted, new { jobId = _jobId });
            }

            if (request.Method == HttpMethod.Get && segments is ["api", "jobs", _])
            {
                var files = _files
                    .Select(pair => new TrackFileDto(pair.Key, pair.Value.LongLength, Convert.ToHexStringLower(SHA256.HashData(pair.Value))))
                    .ToList();
                var status = new JobStatusResponse(_jobId, Status, files.Count, files.Count, "done", Status == JobStatus.Running ? [] : files);
                return Json(HttpStatusCode.OK, status);
            }

            if (request.Method == HttpMethod.Delete && segments is ["api", "jobs", var deleteId])
            {
                if (DeleteStatus == HttpStatusCode.NoContent)
                {
                    DeletedJobs.Add(Guid.Parse(deleteId));
                }

                return Task.FromResult(new HttpResponseMessage(DeleteStatus) { Content = new StringContent("{}") });
            }

            if (request.Method == HttpMethod.Get && segments is ["api", "jobs", _, "files", var escapedName])
            {
                return Task.FromResult(ServeFile(Uri.UnescapeDataString(escapedName), request.Headers.Range));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        private HttpResponseMessage ServeFile(string fileName, RangeHeaderValue? range)
        {
            var from = range?.Ranges.Single().From;
            _fileRequests.Enqueue((fileName, from));

            if (Missing.Contains(fileName) || !_files.TryGetValue(fileName, out var content))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{}") };
            }

            var offset = (int)(from ?? 0);
            var body = content.AsSpan(offset).ToArray();
            if (CorruptOnce.Remove(fileName))
            {
                body = (byte[])body.Clone();
                body[^1] ^= 0xFF;
            }

            Stream stream = _drops.TryGetValue(fileName, out var drops) && drops.TryDequeue(out var dropAfter)
                ? new DroppingStream(body, dropAfter)
                : new MemoryStream(body);

            var response = new HttpResponseMessage(from is null ? HttpStatusCode.OK : HttpStatusCode.PartialContent)
            {
                Content = new StreamContent(stream)
            };
            response.Content.Headers.ContentLength = body.Length;
            if (from is not null)
            {
                response.Content.Headers.ContentRange = new ContentRangeHeaderValue(offset, content.Length - 1, content.Length);
            }

            return response;
        }

        private static Task<HttpResponseMessage> Json(HttpStatusCode code, object value) =>
            Task.FromResult(new HttpResponseMessage(code)
            {
                Content = new StringContent(JsonSerializer.Serialize(value, MusicSyncJson.Options), Encoding.UTF8, "application/json")
            });
    }

    /// <summary>Treść odpowiedzi, która po <c>dropAfter</c> bajtach zachowuje się jak zerwane połączenie.</summary>
    private sealed class DroppingStream(byte[] data, int dropAfter) : Stream
    {
        private int _position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var remaining = Math.Min(dropAfter, data.Length) - _position;
            if (remaining <= 0)
            {
                throw new IOException("Connection reset by peer (test).");
            }

            var count = Math.Min(buffer.Length, remaining);
            data.AsSpan(_position, count).CopyTo(buffer);
            _position += count;
            return count;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Read(buffer.Span));

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            Task.FromResult(Read(buffer.AsSpan(offset, count)));

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class RecordingLibrary : ITrackLibrary
    {
        public HashSet<string> Existing { get; } = [];
        public List<(string FileName, byte[] Bytes)> Saved { get; } = [];

        public Task<bool> ContainsAsync(string? folderName, string fileName, long sizeBytes, CancellationToken cancellationToken = default) =>
            Task.FromResult(Existing.Contains(fileName));

        public async Task<bool> SaveAsync(Stream content, string? folderName, string fileName, string mimeType, CancellationToken cancellationToken = default)
        {
            using var copy = new MemoryStream();
            await content.CopyToAsync(copy, cancellationToken);
            Saved.Add((fileName, copy.ToArray()));
            return true;
        }
    }
}
