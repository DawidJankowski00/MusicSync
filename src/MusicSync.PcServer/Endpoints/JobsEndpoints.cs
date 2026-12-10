using System.Text.RegularExpressions;
using MusicSync.PcServer.Services;
using MusicSync.Shared;

using MusicSync.PcServer.Localization;
using MusicSync.PcServer.Resources;

namespace MusicSync.PcServer.Endpoints;

/// <summary>
/// REST endpoints that manage download jobs and stream finished audio files.
/// </summary>
public static partial class JobsEndpoints
{
    public const int MaxTrackIds = 200;

    [GeneratedRegex(@"^[A-Za-z0-9]{22}$", RegexOptions.CultureInvariant)]
    private static partial Regex SpotifyTrackIdRegex();

    private static readonly HashSet<string> AllowedAudioFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        "mp3",
        "m4a",
        "flac",
        "opus",
        "ogg",
        "wav",
        "aac"
    };

    /// <summary>
    /// Registers the <c>/api/jobs</c> endpoints. In a <c>POST /api/jobs</c> request with <c>trackIds</c>
    /// the <c>url</c> field is validated as the job's <c>http(s)://</c> context address, while the server
    /// downloads only the given Spotify IDs without checking that they belong to the playlist
    /// at <c>url</c> (the phone takes <c>trackIds</c> from the playlist snapshot).
    /// </summary>
    public static IEndpointRouteBuilder MapJobsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/jobs", async (
            CreateJobRequest request,
            JobQueueService queue,
            CancellationToken cancellationToken) =>
        {
            var errors = ValidateCreateJobRequest(request);
            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }

            var normalizedTrackIds = request.TrackIds?
                .Select(id => id.Trim())
                .Distinct(StringComparer.Ordinal)
                .ToList();

            var normalized = new CreateJobRequest(
                request.Url.Trim(),
                request.Engine,
                request.AudioFormat.Trim().ToLowerInvariant(),
                string.IsNullOrWhiteSpace(request.FolderName) ? null : request.FolderName.Trim(),
                normalizedTrackIds);

            var jobId = await queue.EnqueueAsync(normalized, cancellationToken).ConfigureAwait(false);
            return Results.Accepted($"/api/jobs/{jobId:D}", new { jobId });
        });

        endpoints.MapGet("/api/jobs/{id:guid}", (Guid id, JobQueueService queue) =>
        {
            var status = queue.GetJob(id);
            return status is null ? Results.NotFound() : Results.Ok(status);
        });

        endpoints.MapGet("/api/jobs/{id:guid}/files/{*name}", (
            Guid id,
            string? name,
            JobQueueService queue) =>
        {
            if (!JobsPathGuard.IsSafeFileName(name))
            {
                return Results.BadRequest(new { error = ServerMessages.InvalidFileName });
            }

            var workingDir = queue.GetJobWorkingDirectory(id);
            if (workingDir is null)
            {
                return Results.NotFound();
            }

            if (!JobsPathGuard.TryResolveSafeFilePath(workingDir, name!, out var fullPath))
            {
                return Results.BadRequest(new { error = ServerMessages.InvalidFilePath });
            }

            if (!File.Exists(fullPath))
            {
                return Results.NotFound();
            }

            return Results.File(
                fullPath,
                contentType: GetAudioContentType(fullPath),
                fileDownloadName: Path.GetFileName(fullPath),
                enableRangeProcessing: true);
        });

        endpoints.MapDelete("/api/jobs/{id:guid}", (Guid id, JobQueueService queue) =>
        {
            try
            {
                return queue.DeleteJob(id)
                    ? Results.NoContent()
                    : Results.NotFound();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Results.Conflict(new
                {
                    error = ServerMessages.JobFolderInUse
                });
            }
        });

        return endpoints;
    }

    private static Dictionary<string, string[]> ValidateCreateJobRequest(CreateJobRequest request)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);

        if (string.IsNullOrWhiteSpace(request.Url) ||
            !Uri.TryCreate(request.Url.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            errors["url"] = [ServerMessages.UrlMustBeHttp];
        }

        if (!Enum.IsDefined(request.Engine))
        {
            errors["engine"] = [ServerMessages.UnsupportedEngine];
        }

        if (string.IsNullOrWhiteSpace(request.AudioFormat) ||
            !AllowedAudioFormats.Contains(request.AudioFormat.Trim()))
        {
            errors["audioFormat"] = [ServerMessages.UnsupportedAudioFormat];
        }

        if (request.TrackIds is { } trackIds)
        {
            if (trackIds.Count == 0)
            {
                errors["trackIds"] = [ServerMessages.TrackIdsEmpty];
            }
            else if (trackIds.Count > MaxTrackIds)
            {
                errors["trackIds"] = [ServerCulture.Format(ServerMessages.TrackIdsTooMany, MaxTrackIds)];
            }
            else if (trackIds.Any(id => string.IsNullOrWhiteSpace(id) || !SpotifyTrackIdRegex().IsMatch(id.Trim())))
            {
                errors["trackIds"] = [ServerMessages.TrackIdsInvalid];
            }
        }

        return errors;
    }

    private static string GetAudioContentType(string filePath) =>
        Path.GetExtension(filePath).ToLowerInvariant() switch
        {
            ".mp3" => "audio/mpeg",
            ".m4a" => "audio/mp4",
            ".aac" => "audio/aac",
            ".flac" => "audio/flac",
            ".opus" => "audio/opus",
            ".ogg" => "audio/ogg",
            ".wav" => "audio/wav",
            _ => "application/octet-stream"
        };
}
