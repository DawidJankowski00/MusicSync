using System.Text;
using MusicSync.AndroidApp.Media;
using MusicSync.Shared;

namespace MusicSync.AndroidApp.Services;

/// <summary>
/// Wiersz utworu audio wykryty w <c>MediaStore</c> pod <c>Music/MusicSync/</c>.
/// </summary>
public sealed record MediaStoreAudioRow(
    long MediaStoreId,
    string RelativePath,
    string FileName,
    long SizeBytes,
    string? Title = null,
    string? Artist = null,
    string? Album = null,
    int? DurationSeconds = null);

/// <summary>
/// Zaplanowane przeniesienie utworu ze starego folderu playlisty do <c>Music/MusicSync/All/</c> (zmiana <c>RELATIVE_PATH</c> bez kopiowania).
/// </summary>
public sealed record MigrationMoveAction(
    long MediaStoreId,
    string SourceFolder,
    string SourceFileName,
    string TargetFileName,
    long SizeBytes,
    string TrackId,
    string Title,
    List<string> Artists,
    string? Album,
    int? DurationSeconds);

/// <summary>
/// Zaplanowane usunięcie duplikatu ze starego folderu playlisty, gdy ten sam utwór jest już w bibliotece <c>All/</c>.
/// </summary>
public sealed record MigrationDuplicateDeleteAction(
    long MediaStoreId,
    string SourceFolder,
    string SourceFileName,
    string KeptLibraryFileName,
    string KeptTrackId);

/// <summary>
/// Playlista do utworzenia/odświeżenia jako plik <c>.m3u8</c> oraz wpis w <see cref="LibraryIndex"/>.
/// </summary>
public sealed record MigrationPlaylistPlan(
    string FolderName,
    string PlaylistUrl,
    List<string> TrackIds);

/// <summary>
/// Pełny, deterministyczny plan migracji starych folderów playlist do wspólnej biblioteki <c>Music/MusicSync/All</c>.
/// </summary>
public sealed record LibraryMigrationPlanResult(
    IReadOnlyList<MigrationMoveAction> Moves,
    IReadOnlyList<MigrationDuplicateDeleteAction> DuplicateDeletes,
    IReadOnlyList<MigrationPlaylistPlan> Playlists)
{
    public bool HasWork => Moves.Count > 0 || DuplicateDeletes.Count > 0 || Playlists.Count > 0;
}

/// <summary>
/// Planuje przeniesienie dotychczasowych folderów playlist z <c>Music/MusicSync/{folder}/</c>
/// do wspólnej biblioteki <c>Music/MusicSync/All/</c> wraz z deduplikacją oraz odzyskiwaniem po przerwaniu w połowie.
/// </summary>
public static class LibraryMigrationPlan
{
    public const string LegacyTrackIdPrefix = "legacy:";
    public const string LegacyPlaylistUrlPrefix = "legacy-folder:";

    private const string UnknownTag = "<unknown>";

    public static string BuildLegacyTrackId(string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        return LegacyTrackIdPrefix + fileName.Trim().ToLowerInvariant();
    }

    public static bool IsLegacyTrackId(string? trackId) =>
        !string.IsNullOrWhiteSpace(trackId) &&
        trackId.Trim().StartsWith(LegacyTrackIdPrefix, StringComparison.OrdinalIgnoreCase);

    public static string BuildLegacyPlaylistUrl(string folderName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folderName);
        return LegacyPlaylistUrlPrefix + Uri.EscapeDataString(folderName.Trim());
    }

    public static bool IsLegacyPlaylistUrl(string? url) =>
        !string.IsNullOrWhiteSpace(url) &&
        url.Trim().StartsWith(LegacyPlaylistUrlPrefix, StringComparison.OrdinalIgnoreCase);

    public static bool IsLibrarySubfolder(string? subfolder) =>
        string.Equals(subfolder?.Trim(), LibraryIndex.DefaultLibrarySubfolder, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Zwraca bezpośredni podfolder w <c>Music/MusicSync/&lt;folder&gt;/</c> albo <c>null</c> dla katalogu głównego
    /// lub ścieżek spoza <c>Music/MusicSync</c>.
    /// </summary>
    public static string? ExtractMusicSyncSubfolder(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return null;
        }

        var normalized = relativePath.Trim().Replace('\\', '/').Trim('/');
        var prefix = MediaStoreNames.LibraryFolder + "/";
        if (!normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var remainder = normalized[prefix.Length..].Trim('/');
        if (string.IsNullOrWhiteSpace(remainder))
        {
            return null;
        }

        var slashIndex = remainder.IndexOf('/');
        var subfolder = (slashIndex >= 0 ? remainder[..slashIndex] : remainder).Trim();
        return string.IsNullOrEmpty(subfolder) ? null : subfolder;
    }

    public static LibraryMigrationPlanResult Build(
        IReadOnlyList<MediaStoreAudioRow> allMusicSyncRows,
        LibraryIndex existingIndex)
    {
        ArgumentNullException.ThrowIfNull(allMusicSyncRows);
        ArgumentNullException.ThrowIfNull(existingIndex);

        var takenLibraryFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var actualAllFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var trackByFileName = new Dictionary<string, LibraryTrackEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in existingIndex.Tracks.Values)
        {
            // Nazw z samego dziennika nie dodajemy do zajętych (takenLibraryFileNames): gdyby poprzednie uruchomienie
            // padło przed przeniesieniem, ponowny start nie może dopisywać „ (2)” do nieprzeniesionego pliku.
            trackByFileName.TryAdd(entry.FileName, entry);
        }

        var canonicalByFileAndSize = new Dictionary<(string FileName, long SizeBytes), (string FileName, string TrackId)>(
            new FileAndSizeComparer());

        var legacyByFolder = new Dictionary<string, List<MediaStoreAudioRow>>(StringComparer.OrdinalIgnoreCase);

        foreach (var row in allMusicSyncRows)
        {
            if (row is null || string.IsNullOrWhiteSpace(row.FileName))
            {
                continue;
            }

            var subfolder = ExtractMusicSyncSubfolder(row.RelativePath);
            if (subfolder is null)
            {
                continue;
            }

            var trimmedName = row.FileName.Trim();
            if (IsLibrarySubfolder(subfolder))
            {
                takenLibraryFileNames.Add(trimmedName);
                actualAllFileNames.Add(trimmedName);
                var existingTrackId = trackByFileName.TryGetValue(trimmedName, out var existingEntry)
                    ? existingEntry.TrackId
                    : BuildLegacyTrackId(trimmedName);

                if (row.SizeBytes > 0)
                {
                    canonicalByFileAndSize.TryAdd((trimmedName, row.SizeBytes), (trimmedName, existingTrackId));
                }

                continue;
            }

            if (!legacyByFolder.TryGetValue(subfolder, out var list))
            {
                legacyByFolder[subfolder] = list = [];
            }

            list.Add(row);
        }

        var moves = new List<MigrationMoveAction>();
        var duplicateDeletes = new List<MigrationDuplicateDeleteAction>();
        var playlists = new List<MigrationPlaylistPlan>();
        var plannedPlaylistUrls = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (folderName, rows) in legacyByFolder.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
        {
            var playlistUrl = BuildLegacyPlaylistUrl(folderName);
            plannedPlaylistUrls.Add(playlistUrl);

            var trackIds = new List<string>();
            var playlistTrackSet = new HashSet<string>(StringComparer.Ordinal);

            // Przy wznowieniu po przerwaniu zachowujemy wyłącznie utwory, które fizycznie trafiły już do All/;
            // pliki pozostałe jeszcze w starym folderze zostaną dodane w pętli poniżej bez duplikowania wpisów.
            var existingPlaylist = existingIndex.FindPlaylistByUrl(playlistUrl);
            if (existingPlaylist is not null)
            {
                foreach (var previousId in existingPlaylist.TrackIds)
                {
                    if (!string.IsNullOrWhiteSpace(previousId) &&
                        existingIndex.TryGetTrack(previousId, out var previousTrack) &&
                        previousTrack is not null &&
                        actualAllFileNames.Contains(previousTrack.FileName) &&
                        playlistTrackSet.Add(previousId))
                    {
                        trackIds.Add(previousId);
                    }
                }
            }

            foreach (var row in rows
                         .OrderBy(r => r.FileName, StringComparer.OrdinalIgnoreCase)
                         .ThenBy(r => r.MediaStoreId))
            {
                var sourceFileName = row.FileName.Trim();
                if (row.SizeBytes > 0 &&
                    canonicalByFileAndSize.TryGetValue((sourceFileName, row.SizeBytes), out var canonical))
                {
                    duplicateDeletes.Add(new MigrationDuplicateDeleteAction(
                        row.MediaStoreId,
                        folderName,
                        sourceFileName,
                        canonical.FileName,
                        canonical.TrackId));

                    if (playlistTrackSet.Add(canonical.TrackId))
                    {
                        trackIds.Add(canonical.TrackId);
                    }

                    continue;
                }

                var targetFileName = AllocateUniqueLibraryFileName(sourceFileName, takenLibraryFileNames);
                var trackId = trackByFileName.TryGetValue(targetFileName, out var indexedTrack)
                    ? indexedTrack.TrackId
                    : BuildLegacyTrackId(targetFileName);

                var (artists, title) = ParseArtistAndTitle(row);
                var album = string.IsNullOrWhiteSpace(row.Album) || IsUnknown(row.Album) ? null : row.Album.Trim();
                var duration = row.DurationSeconds is >= 0 ? row.DurationSeconds : null;

                moves.Add(new MigrationMoveAction(
                    row.MediaStoreId,
                    folderName,
                    sourceFileName,
                    targetFileName,
                    row.SizeBytes,
                    trackId,
                    title,
                    artists,
                    album,
                    duration));

                if (row.SizeBytes > 0)
                {
                    canonicalByFileAndSize.TryAdd((sourceFileName, row.SizeBytes), (targetFileName, trackId));
                    canonicalByFileAndSize.TryAdd((targetFileName, row.SizeBytes), (targetFileName, trackId));
                }

                if (playlistTrackSet.Add(trackId))
                {
                    trackIds.Add(trackId);
                }
            }

            if (trackIds.Count > 0)
            {
                playlists.Add(new MigrationPlaylistPlan(folderName, playlistUrl, trackIds));
            }
        }

        // Gdy poprzedni przebieg zdążył przenieść wszystkie pliki do All/ i zapisać dziennik, ale padł przed
        // zapisem .m3u8 (FileName == null), dokończ utworzenie pliku .m3u8.
        foreach (var existing in existingIndex.Playlists)
        {
            if (IsLegacyPlaylistUrl(existing.Url) &&
                string.IsNullOrWhiteSpace(existing.FileName) &&
                plannedPlaylistUrls.Add(existing.Url))
            {
                var verifiedIds = existing.TrackIds
                    .Where(id => existingIndex.TryGetTrack(id, out var entry) &&
                                 entry is not null &&
                                 actualAllFileNames.Contains(entry.FileName))
                    .ToList();
                if (verifiedIds.Count > 0)
                {
                    playlists.Add(new MigrationPlaylistPlan(existing.Name, existing.Url, verifiedIds));
                }
            }
        }

        return new LibraryMigrationPlanResult(moves, duplicateDeletes, playlists);
    }

    internal static (List<string> Artists, string Title) ParseArtistAndTitle(MediaStoreAudioRow row)
    {
        var stem = Path.GetFileNameWithoutExtension(row.FileName)?.Trim() ?? string.Empty;
        var (stemArtists, stemTitle) = SplitArtistAndTitleFromStem(stem);

        var hasRealArtist = !string.IsNullOrWhiteSpace(row.Artist) && !IsUnknown(row.Artist);
        var hasRealTitle = !string.IsNullOrWhiteSpace(row.Title) && !IsUnknown(row.Title);

        var artists = hasRealArtist
            ? SplitArtists(row.Artist!)
            : stemArtists;

        // Gdy plik nie ma tagów ID3, Android MediaStore wpisuje jako TITLE całą nazwę pliku (bez rozszerzenia),
        // co po doklejeniu wykonawcy z nazwy pliku dublowałoby go w #EXTINF („Artysta - Artysta - Tytuł”).
        string title;
        if (hasRealTitle &&
            !(!hasRealArtist &&
              stemArtists.Count > 0 &&
              !string.IsNullOrWhiteSpace(stemTitle) &&
              string.Equals(row.Title!.Trim(), stem, StringComparison.OrdinalIgnoreCase)))
        {
            title = row.Title!.Trim();
        }
        else
        {
            title = stemTitle;
        }

        if (string.IsNullOrWhiteSpace(title))
        {
            title = string.IsNullOrWhiteSpace(stem) ? row.FileName.Trim() : stem;
        }

        return (artists, title);
    }

    private static (List<string> Artists, string Title) SplitArtistAndTitleFromStem(string stem)
    {
        if (string.IsNullOrWhiteSpace(stem))
        {
            return ([], string.Empty);
        }

        var separatorIndex = stem.IndexOf(" - ", StringComparison.Ordinal);
        if (separatorIndex <= 0)
        {
            return ([], stem.Trim());
        }

        var rawArtists = stem[..separatorIndex].Trim();
        var title = stem[(separatorIndex + 3)..].Trim();
        return (SplitArtists(rawArtists), title);
    }

    private static List<string> SplitArtists(string raw) =>
        raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(a => !string.IsNullOrWhiteSpace(a) && !IsUnknown(a))
            .ToList();

    private static bool IsUnknown(string? value) =>
        string.Equals(value?.Trim(), UnknownTag, StringComparison.OrdinalIgnoreCase);

    private static string AllocateUniqueLibraryFileName(string sourceFileName, HashSet<string> taken)
    {
        var safeName = MediaStoreNames.SanitizeFileName(sourceFileName);
        if (taken.Add(safeName))
        {
            return safeName;
        }

        var ext = Path.GetExtension(safeName);
        var stem = Path.GetFileNameWithoutExtension(safeName);
        var counter = 2;
        while (true)
        {
            var candidate = $"{stem} ({counter}){ext}";
            if (taken.Add(candidate))
            {
                return candidate;
            }

            counter++;
        }
    }

    private sealed class FileAndSizeComparer : IEqualityComparer<(string FileName, long SizeBytes)>
    {
        public bool Equals((string FileName, long SizeBytes) x, (string FileName, long SizeBytes) y) =>
            x.SizeBytes == y.SizeBytes &&
            string.Equals(x.FileName, y.FileName, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string FileName, long SizeBytes) obj) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.FileName), obj.SizeBytes);
    }
}

/// <summary>
/// Abstrakcja operacji MediaStore potrzebnych do przeniesienia starych folderów (testowalna bez Androida).
/// </summary>
public interface ILibraryMigrationMediaStore
{
    Task<IReadOnlyList<MediaStoreAudioRow>> QueryMusicSyncAudioAsync(CancellationToken cancellationToken = default);

    Task<string> MoveAudioToLibraryAsync(
        long mediaStoreId,
        string targetFileName,
        CancellationToken cancellationToken = default);

    Task<bool> DeleteAudioAsync(long mediaStoreId, CancellationToken cancellationToken = default);

    Task<string> WritePlaylistAsync(
        string fileName,
        string content,
        CancellationToken cancellationToken = default);
}

public sealed record LibraryMigrationReport(
    bool HadWork,
    int MovedCount,
    int DeduplicatedCount,
    int PlaylistsWritten,
    IReadOnlyList<string> Errors);

/// <summary>
/// Wykonuje migrację starych folderów w bezpiecznej kolejności (dziennik w <see cref="LibraryIndex"/> przed
/// przeniesieniem → przeniesienie <c>RELATIVE_PATH</c> → zapis <c>.m3u8</c> → finalizacja indeksu → usunięcie
/// duplikatów), dzięki czemu przerwanie w połowie nie gubi plików i jest bezpiecznie wznawialne.
/// </summary>
public static class LibraryMigrationRunner
{
    public static async Task<LibraryMigrationReport> RunAsync(
        ILibraryMigrationMediaStore mediaStore,
        ILibraryIndexStore indexStore,
        TimeProvider? timeProvider = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mediaStore);
        ArgumentNullException.ThrowIfNull(indexStore);
        var time = timeProvider ?? TimeProvider.System;

        var index = await indexStore.LoadAsync(cancellationToken).ConfigureAwait(false);
        var rows = await mediaStore.QueryMusicSyncAudioAsync(cancellationToken).ConfigureAwait(false);
        var plan = LibraryMigrationPlan.Build(rows, index);

        if (!plan.HasWork)
        {
            return new LibraryMigrationReport(false, 0, 0, 0, []);
        }

        // Upewniamy się, że pliki już leżące w All/ (wskazane przez deduplikację) mają swój wpis w indeksie.
        var allRowsByFile = rows
            .Where(r => LibraryMigrationPlan.IsLibrarySubfolder(LibraryMigrationPlan.ExtractMusicSyncSubfolder(r.RelativePath)))
            .GroupBy(r => r.FileName.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        foreach (var dup in plan.DuplicateDeletes)
        {
            if (!index.ContainsTrack(dup.KeptTrackId) &&
                allRowsByFile.TryGetValue(dup.KeptLibraryFileName, out var allRow))
            {
                var (artists, title) = LibraryMigrationPlan.ParseArtistAndTitle(allRow);
                index.UpsertTrack(new LibraryTrackEntry(
                    dup.KeptTrackId,
                    allRow.FileName.Trim(),
                    title,
                    artists,
                    allRow.Album,
                    allRow.DurationSeconds,
                    allRow.SizeBytes,
                    AddedAtUtc: time.GetUtcNow()));
            }
        }

        var preExistingTrackIds = new HashSet<string>(index.Tracks.Keys, StringComparer.Ordinal);
        var preExistingPlaylistUrls = new HashSet<string>(
            index.Playlists.Select(p => p.Url),
            StringComparer.Ordinal);

        // Krok 1 (dziennik przed przeniesieniem): zapisujemy planowane utwory i playlisty, żeby po przerwaniu
        // kolejny start znał wszystkie wcześniej przeniesione utwory tej playlisty.
        foreach (var move in plan.Moves)
        {
            if (!index.ContainsTrack(move.TrackId))
            {
                index.UpsertTrack(new LibraryTrackEntry(
                    move.TrackId,
                    move.TargetFileName,
                    move.Title,
                    move.Artists,
                    move.Album,
                    move.DurationSeconds,
                    move.SizeBytes,
                    AddedAtUtc: time.GetUtcNow()));
            }
        }

        foreach (var playlist in plan.Playlists)
        {
            var existing = index.FindPlaylistByUrl(playlist.PlaylistUrl);
            index.UpsertPlaylist(new SyncedPlaylistEntry(
                playlist.PlaylistUrl,
                playlist.FolderName,
                playlist.TrackIds,
                LastSyncedAtUtc: existing?.LastSyncedAtUtc,
                LastAddedCount: playlist.TrackIds.Count,
                LastRemovedCount: 0,
                FileName: existing?.FileName));
        }

        await indexStore.SaveAsync(index, cancellationToken).ConfigureAwait(false);

        var errors = new List<string>();
        var movedCount = 0;
        var failedTrackIds = new HashSet<string>(StringComparer.Ordinal);

        // Krok 2: przenosimy unikalne pliki przez zmianę RELATIVE_PATH (bez kopiowania bajtów).
        foreach (var move in plan.Moves)
        {
            try
            {
                var actualFileName = await mediaStore
                    .MoveAudioToLibraryAsync(move.MediaStoreId, move.TargetFileName, cancellationToken)
                    .ConfigureAwait(false);

                if (index.TryGetTrack(move.TrackId, out var stored) &&
                    stored is not null &&
                    !string.Equals(stored.FileName, actualFileName, StringComparison.Ordinal))
                {
                    index.UpsertTrack(stored with { FileName = actualFileName });
                }

                movedCount++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                failedTrackIds.Add(move.TrackId);
                if (!preExistingTrackIds.Contains(move.TrackId))
                {
                    // Plik został tylko wpisany do dziennika przed ruchem i nie trafił do All/ — nie zostawiamy sieroty w indeksie.
                    index.RemoveTrack(move.TrackId);
                }

                errors.Add($"Nie udało się przenieść '{move.SourceFolder}/{move.SourceFileName}': {ex.Message}");
            }
        }

        // Krok 3: zapisujemy .m3u8 dla każdej zmigrowanej playlisty (tylko dla plików, które faktycznie są w All/).
        var playlistsWritten = 0;
        foreach (var playlist in plan.Playlists)
        {
            var availableTrackIds = playlist.TrackIds
                .Where(id => !failedTrackIds.Contains(id) && index.ContainsTrack(id))
                .ToList();

            if (availableTrackIds.Count == 0)
            {
                if (!preExistingPlaylistUrls.Contains(playlist.PlaylistUrl))
                {
                    index.RemovePlaylist(playlist.PlaylistUrl);
                }

                continue;
            }

            try
            {
                var existing = index.FindPlaylistByUrl(playlist.PlaylistUrl);
                var targetFileName = !string.IsNullOrWhiteSpace(existing?.FileName)
                    ? existing.FileName!
                    : M3uWriter.ResolvePlaylistFileName(index, playlist.PlaylistUrl, playlist.FolderName);

                var m3uContent = M3uWriter.FormatForPlaylist(index, availableTrackIds);
                var actualPlaylistFile = await mediaStore
                    .WritePlaylistAsync(targetFileName, m3uContent, cancellationToken)
                    .ConfigureAwait(false);

                index.UpsertPlaylist(new SyncedPlaylistEntry(
                    playlist.PlaylistUrl,
                    playlist.FolderName,
                    availableTrackIds,
                    LastSyncedAtUtc: time.GetUtcNow(),
                    LastAddedCount: availableTrackIds.Count,
                    LastRemovedCount: 0,
                    FileName: actualPlaylistFile));

                playlistsWritten++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                errors.Add($"Nie udało się zapisać playlisty '{playlist.FolderName}': {ex.Message}");
            }
        }

        await indexStore.SaveAsync(index, cancellationToken).ConfigureAwait(false);

        // Krok 4: usuwamy nadmiarowe kopie dopiero po pewnym zapisie oryginału w All/ i aktualizacji indeksu/.m3u8.
        var deduplicatedCount = 0;
        foreach (var dup in plan.DuplicateDeletes)
        {
            if (failedTrackIds.Contains(dup.KeptTrackId))
            {
                continue;
            }

            try
            {
                if (await mediaStore.DeleteAudioAsync(dup.MediaStoreId, cancellationToken).ConfigureAwait(false))
                {
                    deduplicatedCount++;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                errors.Add($"Nie udało się usunąć duplikatu '{dup.SourceFolder}/{dup.SourceFileName}': {ex.Message}");
            }
        }

        return new LibraryMigrationReport(
            HadWork: true,
            MovedCount: movedCount,
            DeduplicatedCount: deduplicatedCount,
            PlaylistsWritten: playlistsWritten,
            Errors: errors);
    }
}

public sealed record LegacyTrackReconcileResult(IReadOnlyDictionary<string, string> MatchedLegacyToSpotifyIds);

/// <summary>
/// Przy pierwszej aktualizacji playlisty podmienia tymczasowe <c>legacy:…</c> w <see cref="LibraryIndex"/>
/// na prawdziwe Spotify <c>trackId</c>, dopasowując utwory jednoznacznie po wykonawcy i tytule.
/// </summary>
public static class LegacyTrackMatcher
{
    public static LegacyTrackReconcileResult ReconcileWithSnapshot(
        LibraryIndex index,
        PlaylistSnapshotResponse snapshot)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(snapshot);

        var matched = new Dictionary<string, string>(StringComparer.Ordinal);
        var legacyTracks = index.Tracks.Values
            .Where(t => LibraryMigrationPlan.IsLegacyTrackId(t.TrackId))
            .ToList();

        if (legacyTracks.Count == 0 || snapshot.Tracks.Count == 0)
        {
            return new LegacyTrackReconcileResult(matched);
        }

        var snapshotLookup = BuildSnapshotLookup(snapshot.Tracks);

        foreach (var legacy in legacyTracks)
        {
            PlaylistTrackDto? matchedDto = null;
            foreach (var key in BuildLegacyLookupKeys(legacy))
            {
                if (snapshotLookup.TryGetValue(key, out var candidate) && candidate is not null)
                {
                    matchedDto = candidate;
                    break;
                }
            }

            if (matchedDto is null)
            {
                continue;
            }

            // Nie zamieniamy ręcznie/poprzednio zapisanego prawdziwego wpisu tym samym ID,
            // ale podmieniamy referencje w playlistach, jeśli nie ma konfliktu.
            matched[legacy.TrackId] = matchedDto.TrackId;

            if (!index.ContainsTrack(matchedDto.TrackId))
            {
                index.RemoveTrack(legacy.TrackId);
                index.UpsertTrack(new LibraryTrackEntry(
                    matchedDto.TrackId,
                    legacy.FileName,
                    matchedDto.Title,
                    matchedDto.Artists.Count > 0 ? [.. matchedDto.Artists] : [.. legacy.Artists],
                    matchedDto.Album ?? legacy.Album,
                    matchedDto.DurationSeconds ?? legacy.DurationSeconds,
                    legacy.SizeBytes,
                    legacy.Sha256,
                    legacy.AddedAtUtc));
            }

            ReplaceTrackIdInAllPlaylists(index, legacy.TrackId, matchedDto.TrackId);
        }

        return new LegacyTrackReconcileResult(matched);
    }

    private static Dictionary<string, PlaylistTrackDto?> BuildSnapshotLookup(IReadOnlyList<PlaylistTrackDto> tracks)
    {
        var map = new Dictionary<string, PlaylistTrackDto?>(StringComparer.Ordinal);
        foreach (var track in tracks)
        {
            if (track is null || string.IsNullOrWhiteSpace(track.TrackId) || string.IsNullOrWhiteSpace(track.Title))
            {
                continue;
            }

            foreach (var key in BuildSnapshotKeys(track))
            {
                if (!map.TryGetValue(key, out var existing))
                {
                    map[key] = track;
                }
                else if (existing is not null &&
                         !string.Equals(existing.TrackId, track.TrackId, StringComparison.Ordinal))
                {
                    // Niejednoznaczna para wykonawca + tytuł nie może zgadywać ID.
                    map[key] = null;
                }
            }
        }

        return map;
    }

    private static IEnumerable<string> BuildSnapshotKeys(PlaylistTrackDto track)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (track.Artists.Count > 0)
        {
            var firstArtist = track.Artists[0];
            foreach (var normalized in NormalizeBothStyles($"{firstArtist} - {track.Title}"))
            {
                if (seen.Add(normalized))
                {
                    yield return normalized;
                }
            }

            if (track.Artists.Count > 1)
            {
                var joined = string.Join(", ", track.Artists);
                foreach (var normalized in NormalizeBothStyles($"{joined} - {track.Title}"))
                {
                    if (seen.Add(normalized))
                    {
                        yield return normalized;
                    }
                }
            }
        }
    }

    private static IEnumerable<string> BuildLegacyLookupKeys(LibraryTrackEntry legacy)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);

        if (legacy.Artists.Count > 0 && !string.IsNullOrWhiteSpace(legacy.Title))
        {
            foreach (var normalized in NormalizeBothStyles($"{legacy.Artists[0]} - {legacy.Title}"))
            {
                if (seen.Add(normalized))
                {
                    yield return normalized;
                }
            }

            if (legacy.Artists.Count > 1)
            {
                foreach (var normalized in NormalizeBothStyles($"{string.Join(", ", legacy.Artists)} - {legacy.Title}"))
                {
                    if (seen.Add(normalized))
                    {
                        yield return normalized;
                    }
                }
            }
        }

        var fileStem = Path.GetFileNameWithoutExtension(legacy.FileName);
        if (!string.IsNullOrWhiteSpace(fileStem))
        {
            foreach (var normalized in NormalizeBothStyles(fileStem))
            {
                if (seen.Add(normalized))
                {
                    yield return normalized;
                }
            }
        }
    }

    private static IEnumerable<string> NormalizeBothStyles(string raw)
    {
        var a = NormalizeMatchText(raw, treatUnderscoreAsSpace: true);
        if (!string.IsNullOrEmpty(a))
        {
            yield return a;
        }

        var b = NormalizeMatchText(raw, treatUnderscoreAsSpace: false);
        if (!string.IsNullOrEmpty(b) && !string.Equals(b, a, StringComparison.Ordinal))
        {
            yield return b;
        }
    }

    private static string NormalizeMatchText(string text, bool treatUnderscoreAsSpace)
    {
        var builder = new StringBuilder(text.Length);
        var previousSpace = false;

        foreach (var rawCh in text.Trim())
        {
            var ch = rawCh switch
            {
                '"' => '\'',
                ':' => '-',
                _ => rawCh
            };

            if (ch is '/' or '?' or '\\' or '*' or '|' or '<' or '>')
            {
                continue;
            }

            if (ch == '_')
            {
                if (treatUnderscoreAsSpace && !previousSpace)
                {
                    builder.Append(' ');
                    previousSpace = true;
                }

                continue;
            }

            if (char.IsWhiteSpace(ch))
            {
                if (!previousSpace)
                {
                    builder.Append(' ');
                    previousSpace = true;
                }

                continue;
            }

            builder.Append(char.ToLowerInvariant(ch));
            previousSpace = false;
        }

        return builder.ToString().Trim();
    }

    private static void ReplaceTrackIdInAllPlaylists(LibraryIndex index, string oldTrackId, string newTrackId)
    {
        foreach (var playlist in index.Playlists.ToList())
        {
            var changed = false;
            var updatedIds = new List<string>(playlist.TrackIds.Count);
            foreach (var id in playlist.TrackIds)
            {
                if (string.Equals(id, oldTrackId, StringComparison.Ordinal))
                {
                    updatedIds.Add(newTrackId);
                    changed = true;
                }
                else
                {
                    updatedIds.Add(id);
                }
            }

            if (changed)
            {
                index.UpsertPlaylist(playlist with { TrackIds = updatedIds });
            }
        }
    }
}
