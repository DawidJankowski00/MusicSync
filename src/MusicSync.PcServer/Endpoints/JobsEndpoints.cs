using MusicSync.PcServer.Services;
using MusicSync.Shared;

namespace MusicSync.PcServer.Endpoints;

/// <summary>
/// Endpointy REST zarządzania zadaniami pobierania i strumieniowania gotowych plików audio.
/// </summary>
public static class JobsEndpoints
{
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

            var normalized = new CreateJobRequest(
                request.Url.Trim(),
                request.Engine,
                request.AudioFormat.Trim().ToLowerInvariant(),
                string.IsNullOrWhiteSpace(request.FolderName) ? null : request.FolderName.Trim());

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
