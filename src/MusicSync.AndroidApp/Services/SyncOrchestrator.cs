using MusicSync.Shared;

namespace MusicSync.AndroidApp.Services;

/// <summary>
/// Miejsce, do którego trafiają pobrane utwory (na Androidzie: MediaStore, <c>Music/MusicSync/{folder}</c>).
/// Abstrakcja pozwala testować orkiestrator bez Androida.
/// </summary>
public interface ITrackLibrary
{
    /// <summary>Czy w bibliotece jest już utwór o tej nazwie i rozmiarze (wtedy nie pobieramy go drugi raz).</summary>
    Task<bool> ContainsAsync(string? folderName, string fileName, long sizeBytes, CancellationToken cancellationToken = default);

    /// <summary>Zapisuje pobrany plik; zwraca <c>false</c>, gdy biblioteka uznała go za duplikat.</summary>
    Task<bool> SaveAsync(Stream content, string? folderName, string fileName, string mimeType, CancellationToken cancellationToken = default);
}

/// <summary>Etap zadania widziany przez telefon.</summary>
public enum SyncJobPhase
{
    /// <summary>Serwer PC pobiera utwory; telefon odpytuje status.</summary>
    Processing,

    /// <summary>Serwer skończył; telefon pobiera gotowe pliki do biblioteki.</summary>
    Transferring,

    /// <summary>Wszystkie pliki z serwera są w bibliotece (pobrane albo już były).</summary>
    Completed,

    /// <summary>Koniec z problemami: zadanie na serwerze nie powiodło się albo część plików się nie zapisała.</summary>
    Failed
}

/// <summary>Niezmienny obraz zadania do wyświetlenia na liście.</summary>
public sealed record SyncJobSnapshot(
    Guid JobId,
    string Url,
    DownloadEngine Engine,
    string? FolderName,
    SyncJobPhase Phase,
    JobStatus? ServerStatus,
    int TotalFiles,
    int ReadyFiles,
    int SavedFiles,
    int SkippedFiles,
    int FailedFiles,
    string LastMessage)
{
    public bool IsActive => Phase is SyncJobPhase.Processing or SyncJobPhase.Transferring;

    /// <summary>Postęp 0–1: najpierw praca serwera, potem przeniesienie plików na telefon (po połowie).</summary>
    public double Progress
    {
        get
        {
            if (!IsActive)
            {
                return 1.0;
            }

            if (Phase == SyncJobPhase.Processing)
            {
                return TotalFiles > 0 ? 0.5 * Math.Clamp((double)ReadyFiles / TotalFiles, 0, 1) : 0;
            }

            var handled = SavedFiles + SkippedFiles + FailedFiles;
            return TotalFiles > 0 ? 0.5 + (0.5 * Math.Clamp((double)handled / TotalFiles, 0, 1)) : 0.5;
        }
    }
}

/// <summary>Ustawienia orkiestratora.</summary>
public sealed class SyncOrchestratorOptions
{
    /// <summary>Odstęp między odpytaniami statusu (zakres planu: 2–3 s).</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(2.5);

    /// <summary>Folder na pliki tymczasowe pobierania (cache aplikacji; nie biblioteka użytkownika).</summary>
    public required string TempDirectory { get; init; }

    /// <summary>Ponawianie pobierania jednego pliku po zerwanym połączeniu (wznowienie od offsetu przez Range).</summary>
    public RetryPolicy DownloadRetry { get; init; } = new();
}

/// <summary>
/// Zleca zadania na serwerze PC, odpytuje ich status co kilka sekund i, gdy serwer skończy, pobiera
/// gotowe pliki (z weryfikacją SHA-256) do biblioteki przez <see cref="ITrackLibrary"/>. Utwory, które
/// już są w bibliotece (ta sama nazwa i rozmiar), są pomijane bez pobierania.
/// Jedna pętla odpytywania na raz; kończy się sama, gdy nie ma aktywnych zadań.
/// </summary>
public sealed class SyncOrchestrator
{
    private readonly ISyncApiClient _client;
    private readonly ITrackLibrary _library;
    private readonly SyncOrchestratorOptions _options;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly ISyncForegroundService _foregroundService;
    private readonly Lock _gate = new();
    private readonly Lock _foregroundLock = new();
    private readonly List<JobState> _jobs = [];
    private Task? _loop;
    private int _loopGeneration;
    private bool _foregroundActive;
    private SyncNotificationState? _lastForegroundState;

    public SyncOrchestrator(
        ISyncApiClient client,
        ITrackLibrary library,
        SyncOrchestratorOptions options,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        ISyncForegroundService? foregroundService = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _library = library ?? throw new ArgumentNullException(nameof(library));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _delay = delay ?? Task.Delay;
        _foregroundService = foregroundService ?? NullSyncForegroundService.Instance;
    }

    /// <summary>Zmiana listy lub stanu któregoś zadania (wywoływane z wątku tła).</summary>
    public event EventHandler? Changed;

    /// <summary>Czy trwa praca, przy której ekran ma nie gasnąć (odpytywanie lub transfer).</summary>
    public bool HasActiveJobs
    {
        get
        {
            lock (_gate)
            {
                return _jobs.Exists(job => job.IsActive);
            }
        }
    }

    public IReadOnlyList<SyncJobSnapshot> Jobs
    {
        get
        {
            lock (_gate)
            {
                return _jobs.Select(job => job.ToSnapshot()).ToList();
            }
        }
    }

    /// <summary>Zleca zadanie na serwerze PC i dodaje je na początek listy.</summary>
    public async Task<SyncJobSnapshot> StartJobAsync(
        string url,
        DownloadEngine engine,
        string? folderName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        var folder = string.IsNullOrWhiteSpace(folderName) ? null : folderName.Trim();

        var jobId = await _client
            .CreateJobAsync(new CreateJobRequest(url.Trim(), engine, "mp3", folder), cancellationToken)
            .ConfigureAwait(false);

        var job = new JobState(jobId, url.Trim(), engine, folder);
        lock (_gate)
        {
            _jobs.Insert(0, job);
        }

        SyncForeground();
        OnChanged();
        return job.ToSnapshot();
    }

    /// <summary>
    /// Uruchamia pętlę odpytywania, jeśli nie działa. Pętla kończy się, gdy nie ma aktywnych zadań;
    /// kolejne <see cref="StartJobAsync"/> + <see cref="EnsurePolling"/> uruchamia ją ponownie.
    /// </summary>
    public Task EnsurePolling(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            // Pętla zeruje _loop pod tym samym zamkiem, pod którym stwierdza brak aktywnych zadań,
            // więc zadanie dodane tuż przed jej końcem nie zostanie bez odpytywania.
            if (_loop is null)
            {
                var generation = ++_loopGeneration;
                _loop = Task.Run(() => RunLoopAsync(generation, cancellationToken), CancellationToken.None);
            }

            return _loop;
        }
    }

    /// <summary>Jedno odpytanie wszystkich aktywnych zadań i transfer plików tych, które serwer skończył.</summary>
    public async Task PollOnceAsync(CancellationToken cancellationToken = default)
    {
        List<JobState> active;
        lock (_gate)
        {
            active = _jobs.Where(job => job.IsActive).ToList();
        }

        foreach (var job in active)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await PollJobAsync(job, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task RunLoopAsync(int generation, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested && !TryFinishLoop(generation))
            {
                await PollOnceAsync(cancellationToken).ConfigureAwait(false);
                if (TryFinishLoop(generation))
                {
                    return;
                }

                await _delay(_options.PollInterval, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            lock (_gate)
            {
                // Przy anulowaniu lub nieoczekiwanym błędzie też zwalniamy miejsce, żeby EnsurePolling mógł
                // ruszyć od nowa - ale tylko wtedy, gdy _loop to wciąż ta pętla (nie nowsza).
                if (_loopGeneration == generation)
                {
                    _loop = null;
                }
            }

            SyncForeground();
        }
    }

    private bool TryFinishLoop(int generation)
    {
        lock (_gate)
        {
            if (_jobs.Exists(job => job.IsActive))
            {
                return false;
            }

            if (_loopGeneration == generation)
            {
                _loop = null;
            }

            return true;
        }
    }

    private async Task PollJobAsync(JobState job, CancellationToken cancellationToken)
    {
        JobStatusResponse status;
        try
        {
            status = await _client.GetJobStatusAsync(job.JobId, cancellationToken).ConfigureAwait(false);
        }
        catch (SyncApiException ex) when (ex.Kind == SyncApiErrorKind.NotFound)
        {
            // Serwer nie zna zadania (np. restart serwera - zadania są w pamięci). Dalsze odpytywanie nic nie da.
            Update(job, j =>
            {
                j.Phase = SyncJobPhase.Failed;
                j.LastMessage = "Serwer PC nie zna już tego zadania (np. po restarcie serwera). Zleć je ponownie.";
            });
            return;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Chwilowy brak sieci lub błąd serwera: zostawiamy zadanie aktywne i spróbujemy przy kolejnym odpytaniu.
            Update(job, j => j.LastMessage = $"Brak połączenia z serwerem PC, ponawiam... ({ex.Message})");
            return;
        }

        Update(job, j =>
        {
            j.ServerStatus = status.Status;
            j.TotalFiles = Math.Max(status.TotalFiles, status.Files.Count);
            j.ReadyFiles = status.ReadyFiles;
            j.LastMessage = status.LastMessage;
        });

        if (status.Status is JobStatus.Queued or JobStatus.Running)
        {
            return;
        }

        // Serwer skończył (także częściowo lub z błędem): pliki z listy są kompletne i można je pobrać.
        Update(job, j =>
        {
            j.Phase = SyncJobPhase.Transferring;
            j.TotalFiles = status.Files.Count;
        });

        foreach (var file in status.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await TransferFileAsync(job, file, cancellationToken).ConfigureAwait(false);
        }

        // Każdy plik z listy serwera jest w bibliotece (zapisany albo już był): zadanie na PC nie jest
        // już potrzebne. Przy błędzie choć jednego pliku zostaje na PC (usunie je sprzątanie serwera).
        bool allFilesInLibrary;
        lock (_gate)
        {
            allFilesInLibrary = job.FailedFiles == 0 && status.Files.All(file => job.IsHandled(file.FileName));
        }

        var cleanupNote = allFilesInLibrary
            ? await DeleteServerJobAsync(job.JobId, cancellationToken).ConfigureAwait(false)
            : string.Empty;

        Update(job, j =>
        {
            var problems = j.FailedFiles > 0 || status.Status != JobStatus.Completed || status.Files.Count == 0;
            j.Phase = problems ? SyncJobPhase.Failed : SyncJobPhase.Completed;
            j.LastMessage = DescribeResult(j, status) + cleanupNote;
        });
    }

    /// <summary>Usuwa zadanie i jego pliki z PC; zwraca dopisek do podsumowania, gdy się nie udało.</summary>
    private async Task<string> DeleteServerJobAsync(Guid jobId, CancellationToken cancellationToken)
    {
        try
        {
            await _client.DeleteJobAsync(jobId, cancellationToken).ConfigureAwait(false);
            return string.Empty;
        }
        catch (SyncApiException ex) when (ex.Kind == SyncApiErrorKind.NotFound)
        {
            // Już usunięte (np. przez sprzątanie serwera) — cel osiągnięty.
            return string.Empty;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return $" Pliki zostały na PC (nie udało się ich usunąć: {ex.Message}); serwer usunie je sam po czasie.";
        }
    }

    private async Task TransferFileAsync(JobState job, TrackFileDto file, CancellationToken cancellationToken)
    {
        if (job.IsHandled(file.FileName))
        {
            return;
        }

        try
        {
            if (await _library.ContainsAsync(job.FolderName, file.FileName, file.SizeBytes, cancellationToken).ConfigureAwait(false))
            {
                Update(job, j =>
                {
                    j.MarkHandled(file.FileName);
                    j.SkippedFiles++;
                    j.LastMessage = $"Już w bibliotece: {file.FileName}";
                });
                return;
            }

            Update(job, j => j.LastMessage = $"Pobieram: {file.FileName}");

            Directory.CreateDirectory(_options.TempDirectory);
            var tempPath = Path.Combine(_options.TempDirectory, $"{job.JobId:N}-{Guid.NewGuid():N}.part");
            try
            {
                bool saved;
                await using (var temp = new FileStream(tempPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
                {
                    await DownloadWithRetryAsync(job, file, temp, cancellationToken).ConfigureAwait(false);
                    temp.Seek(0, SeekOrigin.Begin);
                    saved = await _library.SaveAsync(temp, job.FolderName, file.FileName, GetMimeType(file.FileName), cancellationToken)
                        .ConfigureAwait(false);
                }

                Update(job, j =>
                {
                    j.MarkHandled(file.FileName);
                    if (saved)
                    {
                        j.SavedFiles++;
                        j.LastMessage = $"Zapisano: {file.FileName}";
                    }
                    else
                    {
                        j.SkippedFiles++;
                        j.LastMessage = $"Już w bibliotece: {file.FileName}";
                    }
                });
            }
            finally
            {
                TryDelete(tempPath);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Jeden uszkodzony plik nie zatrzymuje reszty playlisty (ponowienia są już za nami).
            var error = $"{file.FileName}: {ex.Message}";
            Update(job, j =>
            {
                j.MarkHandled(file.FileName);
                j.FailedFiles++;
                j.FirstFileError ??= error;
                j.LastMessage = $"Nie udało się zapisać {error}";
            });
        }
    }

    /// <summary>
    /// Pobiera plik do <paramref name="temp"/>, ponawiając przejściowe błędy z wykładniczym odstępem.
    /// Po zerwanym połączeniu plik tymczasowy zostaje, więc kolejna próba wznawia pobieranie od jego
    /// długości (nagłówek Range w <see cref="ISyncApiClient.DownloadFileAsync"/>). Przy niezgodnej sumie
    /// SHA-256 plik jest czyszczony i pobierany od zera.
    /// </summary>
    private async Task DownloadWithRetryAsync(JobState job, TrackFileDto file, FileStream temp, CancellationToken cancellationToken)
    {
        var retry = _options.DownloadRetry;
        var maxAttempts = Math.Max(1, retry.MaxAttempts);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await _client.DownloadFileAsync(job.JobId, file.FileName, temp, file.Sha256, null, cancellationToken)
                    .ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (RetryPolicy.IsTransient(ex) && !cancellationToken.IsCancellationRequested)
            {
                if (attempt >= maxAttempts)
                {
                    throw new FileTransferException($"nie udało się pobrać po {maxAttempts} próbach ({ex.Message})", ex);
                }

                if (ex is SyncApiException { Kind: SyncApiErrorKind.ChecksumMismatch })
                {
                    temp.SetLength(0);
                }

                var delay = retry.GetDelay(attempt);
                Update(job, j => j.LastMessage =
                    $"Przerwane pobieranie {file.FileName}, ponawiam za {delay.TotalSeconds:0.#} s (próba {attempt + 1}/{maxAttempts}).");
                await _delay(delay, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private sealed class FileTransferException(string message, Exception innerException) : Exception(message, innerException);

    private static string DescribeResult(JobState job, JobStatusResponse status)
    {
        if (status.Files.Count == 0)
        {
            return string.IsNullOrWhiteSpace(status.LastMessage)
                ? "Serwer PC nie przygotował żadnego pliku."
                : $"Serwer PC nie przygotował żadnego pliku: {status.LastMessage}";
        }

        var summary = $"Zapisano {job.SavedFiles}, już było {job.SkippedFiles}";
        if (job.FailedFiles > 0)
        {
            summary += $", błędy {job.FailedFiles}";
        }

        summary += $" (z {status.Files.Count}).";
        if (job.FirstFileError is { } firstError)
        {
            summary += job.FailedFiles > 1
                ? $" Pierwszy błąd: {firstError}."
                : $" Błąd: {firstError}.";
        }

        return status.Status == JobStatus.Completed
            ? summary
            : $"{summary} Serwer PC nie pobrał wszystkich utworów: {status.LastMessage}";
    }

    private static string GetMimeType(string fileName) =>
        Path.GetExtension(fileName).ToLowerInvariant() switch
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

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // Plik tymczasowy w cache aplikacji; system i tak go kiedyś usunie.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private void Update(JobState job, Action<JobState> change)
    {
        lock (_gate)
        {
            change(job);
        }

        SyncForeground();
        OnChanged();
    }

    private void SyncForeground()
    {
        lock (_foregroundLock)
        {
            SyncNotificationState? nextState;
            var shouldStop = false;

            lock (_gate)
            {
                var snapshots = _jobs.Select(job => job.ToSnapshot()).ToList();
                nextState = SyncNotificationFormatter.Format(snapshots);
                if (nextState is null)
                {
                    if (!_foregroundActive)
                    {
                        return;
                    }

                    _foregroundActive = false;
                    _lastForegroundState = null;
                    shouldStop = true;
                }
                else
                {
                    if (_foregroundActive && Equals(_lastForegroundState, nextState))
                    {
                        return;
                    }

                    _foregroundActive = true;
                    _lastForegroundState = nextState;
                }
            }

            try
            {
                if (shouldStop)
                {
                    _foregroundService.Stop();
                }
                else if (nextState is not null)
                {
                    _foregroundService.StartOrUpdate(nextState);
                }
            }
            catch (Exception ex)
            {
                // Awaria powiadomienia lub ForegroundService (np. ograniczenia OEM) nie przerywa pobierania.
                System.Diagnostics.Debug.WriteLine($"SyncForegroundService error: {ex.Message}");
            }
        }
    }

    private void OnChanged() => Changed?.Invoke(this, EventArgs.Empty);

    private sealed class JobState(Guid jobId, string url, DownloadEngine engine, string? folderName)
    {
        private readonly HashSet<string> _handled = new(StringComparer.Ordinal);

        public Guid JobId { get; } = jobId;
        public string Url { get; } = url;
        public DownloadEngine Engine { get; } = engine;
        public string? FolderName { get; } = folderName;
        public SyncJobPhase Phase { get; set; } = SyncJobPhase.Processing;
        public JobStatus? ServerStatus { get; set; }
        public int TotalFiles { get; set; }
        public int ReadyFiles { get; set; }
        public int SavedFiles { get; set; }
        public int SkippedFiles { get; set; }
        public int FailedFiles { get; set; }
        public string LastMessage { get; set; } = "Zlecono zadanie na serwerze PC.";

        /// <summary>Pierwszy błąd zapisu pliku — pokazywany w podsumowaniu zadania.</summary>
        public string? FirstFileError { get; set; }

        public bool IsActive => Phase is SyncJobPhase.Processing or SyncJobPhase.Transferring;

        public bool IsHandled(string fileName)
        {
            lock (_handled)
            {
                return _handled.Contains(fileName);
            }
        }

        public void MarkHandled(string fileName)
        {
            lock (_handled)
            {
                _handled.Add(fileName);
            }
        }

        public SyncJobSnapshot ToSnapshot() => new(
            JobId, Url, Engine, FolderName, Phase, ServerStatus, TotalFiles, ReadyFiles,
            SavedFiles, SkippedFiles, FailedFiles, LastMessage);
    }
}
