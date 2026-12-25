using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MusicSync.AndroidApp.Localization;
using MusicSync.AndroidApp.Resources.Strings;
using MusicSync.Shared;

namespace MusicSync.AndroidApp.Services;

/// <summary>
/// Kind of error raised by <see cref="SyncApiClient"/>.
/// </summary>
public enum SyncApiErrorKind
{
    InvalidConfiguration,
    NetworkError,
    Unauthorized,
    NotFound,
    ServerError,
    InvalidResponse,
    ChecksumMismatch
}

/// <summary>
/// Readable exception of the HTTP communication layer with the PC server; its message is in the app's language.
/// </summary>
public sealed class SyncApiException : Exception
{
    public SyncApiException(
        SyncApiErrorKind kind,
        string message,
        HttpStatusCode? statusCode = null,
        string? expectedSha256 = null,
        string? actualSha256 = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        Kind = kind;
        StatusCode = statusCode;
        ExpectedSha256 = expectedSha256;
        ActualSha256 = actualSha256;
    }

    public SyncApiErrorKind Kind { get; }
    public HttpStatusCode? StatusCode { get; }
    public string? ExpectedSha256 { get; }
    public string? ActualSha256 { get; }
}

/// <summary>
/// Initial settings of the PC server HTTP client.
/// </summary>
public sealed class SyncApiClientOptions
{
    public string BaseUrl { get; set; } = string.Empty;
    public string ApiKey { get; set; } = string.Empty;
}

/// <summary>
/// Kontrakt klienta REST API serwera PC.
/// </summary>
public interface ISyncApiClient
{
    void Configure(string baseUrl, string apiKey);
    Task<HealthResponse> GetHealthAsync(CancellationToken cancellationToken = default);
    Task<Guid> CreateJobAsync(CreateJobRequest request, CancellationToken cancellationToken = default);
    Task<JobStatusResponse> GetJobStatusAsync(Guid jobId, CancellationToken cancellationToken = default);
    Task DeleteJobAsync(Guid jobId, CancellationToken cancellationToken = default);
    Task<string> UpdateToolsAsync(CancellationToken cancellationToken = default);
    Task<string> GetToolsUpdateStatusAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("GetToolsUpdateStatusAsync is not implemented.");
    Task<PlaylistSnapshotPoll> GetPlaylistSnapshotAsync(string playlistUrl, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("GetPlaylistSnapshotAsync is not implemented.");
    Task<string> DownloadFileAsync(
        Guid jobId,
        string fileName,
        Stream destination,
        string? expectedSha256 = null,
        IProgress<long>? bytesDownloadedProgress = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// HTTP client that talks to the MusicSync PC server (X-Api-Key, Range, SHA-256 verification, Accept-Language).
/// </summary>
public sealed class SyncApiClient : ISyncApiClient
{
    public const string ApiKeyHeaderName = "X-Api-Key";
    private const int CopyBufferSize = 81920;

    private readonly HttpClient _httpClient;
    private readonly Lock _configGate = new();
    private Uri? _baseUri;
    private string _apiKey = string.Empty;

    /// <summary>A file transfer that gets no data for this long ends with <see cref="SyncApiErrorKind.NetworkError"/>.</summary>
    public TimeSpan StallTimeout { get; init; } = StalledRead.DefaultLimit;

    private sealed record CreateJobAcceptedResponse(Guid JobId);

    public SyncApiClient(HttpClient httpClient, SyncApiClientOptions? options = null)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));

        if (!string.IsNullOrWhiteSpace(options?.BaseUrl))
        {
            Configure(options.BaseUrl, options.ApiKey);
        }
        else if (httpClient.BaseAddress is not null)
        {
            Configure(httpClient.BaseAddress.ToString(), options?.ApiKey ?? string.Empty);
        }
        else if (!string.IsNullOrEmpty(options?.ApiKey))
        {
            _apiKey = options.ApiKey;
        }
    }

    public void Configure(string baseUrl, string apiKey)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            throw new SyncApiException(
                SyncApiErrorKind.InvalidConfiguration,
                ApiClient.ServerAddressEmpty);
        }

        var trimmed = baseUrl.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var parsed) ||
            (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
        {
            throw new SyncApiException(
                SyncApiErrorKind.InvalidConfiguration,
                Text.Format(ApiClient.ServerAddressInvalid, baseUrl));
        }

        var normalized = parsed.AbsoluteUri.EndsWith('/')
            ? parsed
            : new Uri(parsed.AbsoluteUri + "/", UriKind.Absolute);

        lock (_configGate)
        {
            _baseUri = normalized;
            _apiKey = apiKey?.Trim() ?? string.Empty;
        }
    }

    public async Task<HealthResponse> GetHealthAsync(CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(HttpMethod.Get, "api/health", includeApiKey: false);
        using var response = await SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

        return await ReadJsonAsync<HealthResponse>(response, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Guid> CreateJobAsync(CreateJobRequest requestBody, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requestBody);

        using var request = CreateRequest(HttpMethod.Post, "api/jobs", includeApiKey: true);
        request.Content = JsonContent.Create(requestBody, options: MusicSyncJson.Options);

        using var response = await SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

        var accepted = await ReadJsonAsync<CreateJobAcceptedResponse>(response, cancellationToken).ConfigureAwait(false);
        if (accepted.JobId == Guid.Empty)
        {
            throw new SyncApiException(
                SyncApiErrorKind.InvalidResponse,
                ApiClient.EmptyJobId);
        }

        return accepted.JobId;
    }

    public async Task<JobStatusResponse> GetJobStatusAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(HttpMethod.Get, $"api/jobs/{jobId:D}", includeApiKey: true);
        using var response = await SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

        return await ReadJsonAsync<JobStatusResponse>(response, cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteJobAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(HttpMethod.Delete, $"api/jobs/{jobId:D}", includeApiKey: true);
        using var response = await SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
    }

    public async Task<string> UpdateToolsAsync(CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(HttpMethod.Post, "api/tools/update", includeApiKey: true);
        using var response = await SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(body) ? "OK" : body.Trim();
    }

    public async Task<string> GetToolsUpdateStatusAsync(CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(HttpMethod.Get, "api/tools/update/status", includeApiKey: true);
        using var response = await SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(body) ? "{}" : body.Trim();
    }

    /// <summary>
    /// One request for playlist contents (GET /api/playlists/snapshot). Reading on the PC usually takes longer
    /// than the request timeout, so the server answers 202 with Retry-After until the contents are ready — then
    /// the result has <see cref="PlaylistSnapshotPoll.Snapshot"/> = null and says after how long to ask again.
    /// 400 and 502 (e.g. a private playlist) give a <see cref="SyncApiException"/> with the reason from the server.
    /// </summary>
    public async Task<PlaylistSnapshotPoll> GetPlaylistSnapshotAsync(string playlistUrl, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(playlistUrl);

        using var request = CreateRequest(
            HttpMethod.Get,
            "api/playlists/snapshot?url=" + Uri.EscapeDataString(playlistUrl.Trim()),
            includeApiKey: true);
        using var response = await SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken)
            .ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.Accepted)
        {
            return PlaylistSnapshotPoll.Pending(ReadRetryAfter(response));
        }

        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.BadGateway)
        {
            var reason = await ReadErrorFieldAsync(response, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(reason))
            {
                throw new SyncApiException(SyncApiErrorKind.ServerError, reason, response.StatusCode);
            }
        }

        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        var snapshot = await ReadJsonAsync<PlaylistSnapshotResponse>(response, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(snapshot.Url) || snapshot.Tracks is null)
        {
            throw new SyncApiException(
                SyncApiErrorKind.InvalidResponse,
                ApiClient.IncompleteSnapshot,
                response.StatusCode);
        }

        return PlaylistSnapshotPoll.Ready(snapshot);
    }

    private static TimeSpan ReadRetryAfter(HttpResponseMessage response)
    {
        var retryAfter = response.Headers.RetryAfter;
        var delay = retryAfter?.Delta
                    ?? (retryAfter?.Date is { } date ? date - DateTimeOffset.UtcNow : (TimeSpan?)null)
                    ?? PlaylistSnapshotPoll.DefaultRetryAfter;
        if (delay < PlaylistSnapshotPoll.MinRetryAfter)
        {
            return PlaylistSnapshotPoll.MinRetryAfter;
        }

        return delay > PlaylistSnapshotPoll.MaxRetryAfter ? PlaylistSnapshotPoll.MaxRetryAfter : delay;
    }

    private static async Task<string?> ReadErrorFieldAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("error", out var error) &&
                error.ValueKind == JsonValueKind.String)
            {
                var text = error.GetString()?.Trim();
                return string.IsNullOrEmpty(text) ? null : text.Length <= 300 ? text : text[..300];
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    public async Task<string> DownloadFileAsync(
        Guid jobId,
        string fileName,
        Stream destination,
        string? expectedSha256 = null,
        IProgress<long>? bytesDownloadedProgress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentNullException.ThrowIfNull(destination);

        if (!destination.CanWrite)
        {
            throw new ArgumentException("Destination stream must be writable.", nameof(destination));
        }

        var canResume = destination.CanSeek && destination.CanRead;
        var resumeOffset = canResume ? destination.Length : 0L;

        if (!canResume && destination.CanSeek && destination.Length > 0)
        {
            // A write-only stream does not allow reading the existing prefix to verify the SHA-256 of the whole file.
            destination.SetLength(0);
            destination.Seek(0, SeekOrigin.Begin);
        }

        var relativePath = $"api/jobs/{jobId:D}/files/{Uri.EscapeDataString(fileName)}";
        var response = await SendFileGetAsync(relativePath, resumeOffset, cancellationToken).ConfigureAwait(false);

        string? incrementalSha256 = null;
        var bodyFinished = false;
        try
        {
            var alreadyComplete = resumeOffset > 0 &&
                                  response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable &&
                                  response.Content.Headers.ContentRange?.Length == resumeOffset;

            if (!alreadyComplete && resumeOffset > 0 && response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                // The local partial file is larger than or does not match the server file — download from the start.
                response.Dispose();
                destination.SetLength(0);
                destination.Seek(0, SeekOrigin.Begin);
                resumeOffset = 0;
                response = await SendFileGetAsync(relativePath, 0, cancellationToken).ConfigureAwait(false);
            }

            if (!alreadyComplete)
            {
                await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

                if (resumeOffset > 0 && response.StatusCode == HttpStatusCode.OK)
                {
                    // The server ignored Range and sent the whole file — start from the beginning.
                    destination.SetLength(0);
                    destination.Seek(0, SeekOrigin.Begin);
                    resumeOffset = 0;
                }
                else if (resumeOffset > 0)
                {
                    destination.Seek(resumeOffset, SeekOrigin.Begin);
                }

                incrementalSha256 = await CopyResponseToDestinationAsync(
                    response,
                    destination,
                    resumeOffset,
                    bytesDownloadedProgress,
                    StallTimeout,
                    cancellationToken).ConfigureAwait(false);
            }

            bodyFinished = true;
        }
        finally
        {
            StalledRead.Release(response, bodyFinished);
        }

        var actualSha256 = await ComputeFinalSha256Async(
            destination,
            incrementalSha256,
            cancellationToken).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(expectedSha256))
        {
            VerifySha256OrThrow(fileName, expectedSha256, actualSha256);
        }

        return actualSha256;
    }

    private async Task<HttpResponseMessage> SendFileGetAsync(
        string relativePath,
        long resumeOffset,
        CancellationToken cancellationToken)
    {
        using var request = CreateRequest(HttpMethod.Get, relativePath, includeApiKey: true);
        if (resumeOffset > 0)
        {
            request.Headers.Range = new RangeHeaderValue(resumeOffset, null);
        }

        return await SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>The app's UI language as sent in <c>Accept-Language</c>: <c>pl</c> or <c>en</c>.</summary>
    internal static string RequestLanguage() =>
        string.Equals(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName, "pl", StringComparison.OrdinalIgnoreCase)
            ? "pl"
            : "en";

    private HttpRequestMessage CreateRequest(HttpMethod method, string relativePath, bool includeApiKey)
    {
        Uri baseUri;
        string apiKey;

        lock (_configGate)
        {
            if (_baseUri is null)
            {
                throw new SyncApiException(
                    SyncApiErrorKind.InvalidConfiguration,
                    ApiClient.ServerAddressNotSet);
            }

            baseUri = _baseUri;
            apiKey = _apiKey;
        }

        var requestUri = new Uri(baseUri, relativePath);
        var request = new HttpRequestMessage(method, requestUri);

        // The server writes its texts for the phone (errors, job and playlist messages) in the app's language.
        request.Headers.AcceptLanguage.Add(new StringWithQualityHeaderValue(RequestLanguage()));

        if (includeApiKey && !string.IsNullOrEmpty(apiKey))
        {
            request.Headers.TryAddWithoutValidation(ApiKeyHeaderName, apiKey);
        }

        return request;
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        HttpCompletionOption completionOption,
        CancellationToken cancellationToken)
    {
        try
        {
            return await _httpClient.SendAsync(request, completionOption, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new SyncApiException(
                SyncApiErrorKind.NetworkError,
                Text.Format(ApiClient.CannotConnect, ex.Message),
                innerException: ex);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new SyncApiException(
                SyncApiErrorKind.NetworkError,
                ApiClient.Timeout,
                innerException: ex);
        }
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var bodySnippet = await ReadErrorSnippetAsync(response, cancellationToken).ConfigureAwait(false);

        throw response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => new SyncApiException(
                SyncApiErrorKind.Unauthorized,
                ApiClient.Unauthorized,
                HttpStatusCode.Unauthorized),
            HttpStatusCode.NotFound => new SyncApiException(
                SyncApiErrorKind.NotFound,
                ApiClient.NotFound,
                HttpStatusCode.NotFound),
            _ => new SyncApiException(
                SyncApiErrorKind.ServerError,
                string.IsNullOrWhiteSpace(bodySnippet)
                    ? Text.Format(ApiClient.ServerError, (int)response.StatusCode)
                    : Text.Format(ApiClient.ServerErrorWithBody, (int)response.StatusCode, bodySnippet),
                response.StatusCode)
        };
    }

    private static async Task<T> ReadJsonAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var value = await response.Content.ReadFromJsonAsync<T>(MusicSyncJson.Options, cancellationToken)
                .ConfigureAwait(false);
            return value ?? throw new SyncApiException(
                SyncApiErrorKind.InvalidResponse,
                ApiClient.EmptyJson);
        }
        catch (JsonException ex)
        {
            throw new SyncApiException(
                SyncApiErrorKind.InvalidResponse,
                Text.Format(ApiClient.InvalidJson, ex.Message),
                response.StatusCode,
                innerException: ex);
        }
        catch (NotSupportedException ex)
        {
            throw new SyncApiException(
                SyncApiErrorKind.InvalidResponse,
                Text.Format(ApiClient.UnsupportedResponse, ex.Message),
                response.StatusCode,
                innerException: ex);
        }
    }

    private static async Task<string?> ReadErrorSnippetAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(body))
            {
                return null;
            }

            var trimmed = body.Trim();
            return trimmed.Length <= 200 ? trimmed : trimmed[..200];
        }
        catch
        {
            return null;
        }
    }

    private static bool IsNetworkStreamException(Exception ex, CancellationToken cancellationToken) =>
        ex is HttpRequestException or IOException ||
        (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested);

    private static async Task<string?> CopyResponseToDestinationAsync(
        HttpResponseMessage response,
        Stream destination,
        long initialBytes,
        IProgress<long>? progress,
        TimeSpan stallTimeout,
        CancellationToken cancellationToken)
    {
        Stream source;
        try
        {
            source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsNetworkStreamException(ex, cancellationToken))
        {
            throw new SyncApiException(
                SyncApiErrorKind.NetworkError,
                Text.Format(ApiClient.ConnectionLost, ex.Message),
                innerException: ex);
        }

        // The stream is disposed with the response (StalledRead.Release).
        using var incremental = destination.CanSeek && destination.CanRead
            ? null
            : IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        var buffer = new byte[CopyBufferSize];
        var totalBytes = initialBytes;

        while (true)
        {
            int bytesRead;
            try
            {
                bytesRead = await source.ReadWithLimitAsync(buffer, stallTimeout, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException ex)
            {
                throw new SyncApiException(SyncApiErrorKind.NetworkError, ApiClient.Timeout, innerException: ex);
            }
            catch (Exception ex) when (IsNetworkStreamException(ex, cancellationToken))
            {
                throw new SyncApiException(
                    SyncApiErrorKind.NetworkError,
                    Text.Format(ApiClient.ConnectionLost, ex.Message),
                    innerException: ex);
            }

            if (bytesRead == 0)
            {
                break;
            }

            await destination.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false);
            incremental?.AppendData(buffer, 0, bytesRead);
            totalBytes += bytesRead;
            progress?.Report(totalBytes);
        }

        await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
        return incremental is null ? null : Convert.ToHexStringLower(incremental.GetHashAndReset());
    }

    private static async Task<string> ComputeFinalSha256Async(
        Stream destination,
        string? incrementalSha256,
        CancellationToken cancellationToken)
    {
        if (destination.CanSeek && destination.CanRead)
        {
            destination.Seek(0, SeekOrigin.Begin);
            var hash = await SHA256.HashDataAsync(destination, cancellationToken).ConfigureAwait(false);
            destination.Seek(0, SeekOrigin.End);
            return Convert.ToHexStringLower(hash);
        }

        return incrementalSha256
            ?? throw new InvalidOperationException("Destination stream must be seekable and readable to verify SHA-256.");
    }

    private static void VerifySha256OrThrow(string fileName, string expectedSha256, string actualSha256)
    {
        var normalizedExpected = expectedSha256.Trim().ToLowerInvariant();
        var expectedBytes = Encoding.ASCII.GetBytes(normalizedExpected);
        var actualBytes = Encoding.ASCII.GetBytes(actualSha256);

        if (expectedBytes.Length != actualBytes.Length ||
            !CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes))
        {
            throw new SyncApiException(
                SyncApiErrorKind.ChecksumMismatch,
                Text.Format(ApiClient.ChecksumMismatch, fileName),
                expectedSha256: normalizedExpected,
                actualSha256: actualSha256);
        }
    }
}

/// <summary>
/// Result of one playlist contents request: ready contents, or "read in progress, ask again after <see cref="RetryAfter"/>".
/// </summary>
public sealed record PlaylistSnapshotPoll(PlaylistSnapshotResponse? Snapshot, TimeSpan RetryAfter)
{
    public static readonly TimeSpan DefaultRetryAfter = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan MinRetryAfter = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan MaxRetryAfter = TimeSpan.FromSeconds(60);

    public bool IsReady => Snapshot is not null;

    public static PlaylistSnapshotPoll Ready(PlaylistSnapshotResponse snapshot) =>
        new(snapshot ?? throw new ArgumentNullException(nameof(snapshot)), TimeSpan.Zero);

    public static PlaylistSnapshotPoll Pending(TimeSpan retryAfter) => new(null, retryAfter);
}
