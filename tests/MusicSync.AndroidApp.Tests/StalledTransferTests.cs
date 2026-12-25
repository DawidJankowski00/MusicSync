using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using MusicSync.AndroidApp.Services;
using MusicSync.AndroidApp.Tests.AppUpdate;

namespace MusicSync.AndroidApp.Tests;

/// <summary>A connection that goes silent in the middle of a file ends after a time limit instead of hanging.</summary>
public sealed class StalledTransferTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(400);

    // Far above the limit, so a test that hangs ends as failed.
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task A_silent_PC_gives_a_temporary_network_error_and_the_next_attempt_resumes_the_file()
    {
        var content = RandomNumberGenerator.GetBytes(60_000);
        using var server = new RawServer(content, silentAfter: 25_000);
        var client = CreateClient(server);
        using var destination = new MemoryStream();
        var job = Guid.NewGuid();

        var error = await Assert.ThrowsAsync<SyncApiException>(() =>
            client.DownloadFileAsync(job, "A - Long.mp3", destination).WaitAsync(TestTimeout));

        Assert.Equal(SyncApiErrorKind.NetworkError, error.Kind);
        Assert.True(RetryPolicy.IsTransient(error));
        Assert.Equal(25_000, destination.Length);

        var sha = await client.DownloadFileAsync(job, "A - Long.mp3", destination).WaitAsync(TestTimeout);

        Assert.Equal([0, 25_000], server.Offsets);
        Assert.Equal(content, destination.ToArray());
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(content)), sha);
    }

    [Fact]
    public async Task A_slow_transfer_that_keeps_sending_is_not_stopped()
    {
        var content = RandomNumberGenerator.GetBytes(12_000);
        using var server = new RawServer(content, chunk: 1_000, pause: TimeSpan.FromMilliseconds(100));
        using var destination = new MemoryStream();
        var started = DateTime.UtcNow;

        await CreateClient(server).DownloadFileAsync(Guid.NewGuid(), "A - Slow.mp3", destination).WaitAsync(TestTimeout);

        Assert.Equal(content, destination.ToArray());
        Assert.True(DateTime.UtcNow - started > Limit * 2);
    }

    [Fact]
    public async Task Cancelling_a_silent_transfer_is_still_a_cancellation()
    {
        using var server = new RawServer(new byte[60_000], silentAfter: 25_000);
        var client = new SyncApiClient(new HttpClient(), new SyncApiClientOptions { BaseUrl = server.Address })
        {
            StallTimeout = TimeSpan.FromMinutes(5)
        };
        using var cancel = new CancellationTokenSource(Limit);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.DownloadFileAsync(Guid.NewGuid(), "A - Long.mp3", new MemoryStream(), cancellationToken: cancel.Token)
                .WaitAsync(TestTimeout));
    }

    [Fact]
    public async Task The_limit_works_for_a_stream_that_ignores_the_cancellation_like_the_one_of_Android()
    {
        await Assert.ThrowsAsync<TimeoutException>(() =>
            new DeafStream().ReadWithLimitAsync(new byte[10], Limit, CancellationToken.None).WaitAsync(TestTimeout + Limit));

        using var cancel = new CancellationTokenSource(Limit);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new DeafStream().ReadWithLimitAsync(new byte[10], TimeSpan.FromMinutes(5), cancel.Token).WaitAsync(TestTimeout));
    }

    [Fact]
    public async Task A_response_whose_closing_hangs_does_not_hold_the_error_back()
    {
        // Seen on Android 16: the limit was reached, but disposing the response waited for the blocked read.
        var handler = new FakeHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new DeafStream()) });
        var client = new SyncApiClient(new HttpClient(handler), new SyncApiClientOptions { BaseUrl = "http://pc.test" }) { StallTimeout = Limit };

        var error = await Assert.ThrowsAsync<SyncApiException>(() =>
            Task.Run(() => client.DownloadFileAsync(Guid.NewGuid(), "A - Long.mp3", new MemoryStream())).WaitAsync(TestTimeout));

        Assert.Equal(SyncApiErrorKind.NetworkError, error.Kind);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_silent_app_update_download_ends_as_a_network_error(bool silentInChecksums)
    {
        using var temp = new TempDirectory();
        var release = new FakeRelease();
        var handler = new FakeHttpHandler(request =>
        {
            var isChecksums = request.RequestUri!.ToString() == FakeRelease.SumsUrl;
            HttpContent content = isChecksums == silentInChecksums
                ? new StreamContent(new DeafStream())
                : new StringContent($"{release.Sha256}  MusicSync.apk\n");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        });
        var downloader = new AppUpdateDownloader(new HttpClient(handler), temp.Path) { StallTimeout = Limit };

        var result = await Task.Run(() => downloader.DownloadAsync(release.ToRelease())).WaitAsync(TestTimeout);

        Assert.Equal(AppUpdateDownloadStatus.NetworkError, result.Status);
        Assert.Empty(temp.Files);
    }

    private static SyncApiClient CreateClient(RawServer server) =>
        new(new HttpClient(), new SyncApiClientOptions { BaseUrl = server.Address }) { StallTimeout = Limit };

    /// <summary>Like Android's response stream: a read ignores the cancellation, and closing waits for the blocked read.</summary>
    private sealed class DeafStream : MemoryStream
    {
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Thread.Sleep(TestTimeout + TestTimeout);
            }
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            new(new TaskCompletionSource<int>().Task);
    }

    /// <summary>A small HTTP server on a real socket: Range, sending in parts, and going silent once with the connection open.</summary>
    private sealed class RawServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly byte[] _content;
        private readonly int _chunk;
        private readonly TimeSpan _pause;
        private int? _silentAfter;

        public RawServer(byte[] content, int? silentAfter = null, int chunk = int.MaxValue, TimeSpan pause = default)
        {
            (_content, _silentAfter, _chunk, _pause) = (content, silentAfter, chunk, pause);
            _listener.Start();
            _ = AcceptAsync();
        }

        public string Address => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";

        public List<int> Offsets { get; } = [];

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Dispose();
        }

        private async Task AcceptAsync()
        {
            try
            {
                while (true)
                {
                    _ = ServeAsync(await _listener.AcceptTcpClientAsync(_stop.Token));
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
            {
            }
        }

        private async Task ServeAsync(TcpClient connection)
        {
            using (connection)
            {
                try
                {
                    var stream = connection.GetStream();
                    using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                    var offset = 0;
                    while (await reader.ReadLineAsync(_stop.Token) is { Length: > 0 } line)
                    {
                        if (line.StartsWith("Range: bytes=", StringComparison.OrdinalIgnoreCase))
                        {
                            offset = int.Parse(line["Range: bytes=".Length..].TrimEnd('-'), CultureInfo.InvariantCulture);
                        }
                    }

                    Offsets.Add(offset);
                    var status = offset == 0
                        ? "200 OK"
                        : $"206 Partial Content\r\nContent-Range: bytes {offset}-{_content.Length - 1}/{_content.Length}";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 {status}\r\nContent-Length: {_content.Length - offset}\r\nConnection: close\r\n\r\n"), _stop.Token);

                    var end = _silentAfter ?? _content.Length;
                    while (offset < end)
                    {
                        var count = Math.Min(_chunk, end - offset);
                        await stream.WriteAsync(_content.AsMemory(offset, count), _stop.Token);
                        offset += count;
                        await Task.Delay(_pause, _stop.Token);
                    }

                    if (_silentAfter is not null)
                    {
                        _silentAfter = null;
                        await Task.Delay(Timeout.Infinite, _stop.Token);
                    }
                }
                catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException)
                {
                }
            }
        }
    }
}
