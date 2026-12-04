using System.Text.RegularExpressions;
using MusicSync.PcServer.Services;
using MusicSync.Shared;

namespace MusicSync.PcServer.Endpoints;

/// <summary>
/// Endpointy REST zarządzania zadaniami pobierania i strumieniowania gotowych plików audio.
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
    /// Rejestruje endpointy <c>/api/jobs</c>. W żądaniu <c>POST /api/jobs</c> z podanym <c>trackIds</c>
    /// pole <c>url</c> jest walidowane jako adres <c>http(s)://</c> kontekstu zadania, natomiast serwer
    /// pobiera wyłącznie wskazane identyfikatory Spotify bez weryfikacji ich przynależności do playlisty
    /// z <c>url</c> (telefon wyznacza <c>trackIds</c> ze snapshotu playlisty).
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
                return Results.BadRequest(new { error = "Nieprawidłowa nazwa pliku." });
            }

            var workingDir = queue.GetJobWorkingDirectory(id);
            if (workingDir is null)
            {
                return Results.NotFound();
            }

            if (!JobsPathGuard.TryResolveSafeFilePath(workingDir, name!, out var fullPath))
            {
                return Results.BadRequest(new { error = "Nieprawidłowa ścieżka pliku." });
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
                    error = "Nie można usunąć katalogu zadania (plik jest w użyciu). Spróbuj ponownie."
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
            errors["url"] = ["Pole 'url' musi być poprawnym adresem http:// lub https://."];
        }

        if (!Enum.IsDefined(request.Engine))
        {
            errors["engine"] = ["Nieobsługiwany silnik pobierania."];
        }

        if (string.IsNullOrWhiteSpace(request.AudioFormat) ||
            !AllowedAudioFormats.Contains(request.AudioFormat.Trim()))
        {
            errors["audioFormat"] = ["Nieobsługiwany format audio (dozwolone: mp3, m4a, flac, opus, ogg, wav, aac)."];
        }

        if (request.TrackIds is { } trackIds)
        {
            if (trackIds.Count == 0)
            {
                errors["trackIds"] = ["Lista 'trackIds' nie może być pusta; pomiń pole lub przekaż null, aby pobrać całą playlistę."];
            }
            else if (trackIds.Count > MaxTrackIds)
            {
                errors["trackIds"] = [$"Lista 'trackIds' może zawierać maksymalnie {MaxTrackIds} utworów w jednym zadaniu."];
            }
            else if (trackIds.Any(id => string.IsNullOrWhiteSpace(id) || !SpotifyTrackIdRegex().IsMatch(id.Trim())))
            {
                errors["trackIds"] = ["Każdy identyfikator w 'trackIds' musi być poprawnym 22-znakowym Spotify ID (litery i cyfry)."];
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
