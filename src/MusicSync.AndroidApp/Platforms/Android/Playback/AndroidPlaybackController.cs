using Android.Content;
using Android.OS;
using AndroidX.Media3.Common;
using AndroidX.Media3.ExoPlayer;
using AndroidX.Media3.ExoPlayer.Source;
using MusicSync.AndroidApp.Services.Player;
using AndroidLog = Android.Util.Log;
using Media3AudioAttributes = AndroidX.Media3.Common.AudioAttributes;
using Media3MediaMetadata = AndroidX.Media3.Common.MediaMetadata;

namespace MusicSync.AndroidApp.Playback;

/// <summary>
/// Jeden ExoPlayer na proces. Widoki sterują nim przez <see cref="IPlaybackController"/>, a
/// <see cref="PlaybackService"/> wystawia go w sesji multimedialnej (powiadomienie, ekran blokady,
/// słuchawki BT, Android Auto). Odtwarzacz wolno dotykać tylko z wątku głównego.
/// </summary>
public sealed class AndroidPlaybackController : IPlaybackController
{
    private const string LogTag = "MusicSyncPlayback";

    // Stałe Player.STATE_* i Player.REPEAT_MODE_* z Media3.
    private const int StateIdle = 1;
    private const int StateBuffering = 2;
    private const int SuppressionNone = 0;
    private const int StateEnded = 4;
    private const int RepeatModeOff = 0;
    private const int RepeatModeOne = 1;
    private const int RepeatModeAll = 2;
    private const int IndexUnset = -1;

    private static readonly TimeSpan PositionTick = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan SnapshotEvery = TimeSpan.FromSeconds(10);

    private readonly Context _context;
    private readonly IPlaybackQueueStore _queueStore;
    private readonly IPlaybackHistoryStore _history;
    private readonly Func<CancellationToken, Task<PlayerLibrary>> _loadLibrary;
    private readonly Handler _mainHandler = new(Looper.MainLooper!);

    private IExoPlayer? _player;
    private PlaybackQueue _queue = PlaybackQueue.Empty;
    private PlaybackStatus _status = PlaybackStatus.Empty;
    private Task _saveChain = Task.CompletedTask;
    private DateTime _lastSnapshotUtc = DateTime.MinValue;
    private bool _tickerRunning;
    private int _consecutiveErrors;
    private int _restoreAttempted;

    // Ostatni błąd odtwarzania. ExoPlayer po onPlayerError zawsze woła jeszcze onEvents, więc komunikat musi
    // przetrwać kolejne publikacje stanu — do następnej akcji użytkownika (nowa kolejka albo wznowienie).
    private string? _lastError;
    private bool _serviceBound;
    private Android.Media.AudioDeviceInfo? _preferredAudioDevice;

    public AndroidPlaybackController(
        Context context,
        IPlaybackQueueStore queueStore,
        IPlaybackHistoryStore history,
        Func<CancellationToken, Task<PlayerLibrary>> loadLibrary)
    {
        _context = context?.ApplicationContext ?? throw new ArgumentNullException(nameof(context));
        _queueStore = queueStore ?? throw new ArgumentNullException(nameof(queueStore));
        _history = history ?? throw new ArgumentNullException(nameof(history));
        _loadLibrary = loadLibrary ?? throw new ArgumentNullException(nameof(loadLibrary));
    }

    public PlaybackStatus Status => _status;

    public event EventHandler<PlaybackStatus>? StatusChanged;

    /// <summary>
    /// Kieruje dźwięk na wskazane urządzenie wyjściowe (MS-46) albo wraca do domyślnego (<c>null</c>).
    /// Zapamiętuje wybór na wypadek leniwego utworzenia instancji ExoPlayera.
    /// </summary>
    public Task<bool> SetPreferredAudioDeviceAsync(Android.Media.AudioDeviceInfo? device) =>
        OnMainThreadAsync(() =>
        {
            _preferredAudioDevice = device;
            _player?.SetPreferredAudioDevice(device);
            return true;
        });

    /// <summary>
    /// Odtwarzacz współdzielony z usługą. Fokus audio (pauza przy rozmowie, ściszenie przy nawigacji)
    /// i pauza po odłączeniu słuchawek („audio becoming noisy”) obsługuje ExoPlayer.
    /// </summary>
    public IExoPlayer GetOrCreatePlayer()
    {
        EnsureMainThread();
        if (_player is not null)
        {
            return _player;
        }

        var attributes = new Media3AudioAttributes.Builder()
            .SetUsage(C.UsageMedia)!
            .SetContentType(C.AudioContentTypeMusic)!
            .Build()!;
        _player = new ExoPlayerBuilder(_context)
            .SetAudioAttributes(attributes, handleAudioFocus: true)!
            .SetHandleAudioBecomingNoisy(true)!
            .SetWakeMode(C.WakeModeLocal)!
            .Build()!;
        _player.AddListener(new PlayerListener(this));
        if (_preferredAudioDevice is not null)
        {
            _player.SetPreferredAudioDevice(_preferredAudioDevice);
        }

        return _player;
    }

    public async Task PlayPlaylistAsync(PlayerPlaylist playlist, string? startTrackId = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(playlist);
        var started = await OnMainThreadAsync(() =>
        {
            var queue = PlaybackQueue.FromPlaylist(playlist, startTrackId, _queue.Shuffle, _queue.Repeat);
            return LoadQueue(queue, TimeSpan.Zero, play: true);
        }).ConfigureAwait(false);

        if (started)
        {
            await RecordHistoryAsync(() => _history.RecordPlaylistAsync(playlist, cancellationToken)).ConfigureAwait(false);
        }
    }

    public async Task PlayTrackAsync(PlayerTrack track, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(track);
        var started = await OnMainThreadAsync(() => LoadQueue(PlaybackQueue.FromTrack(track, _queue.Repeat), TimeSpan.Zero, play: true))
            .ConfigureAwait(false);

        if (started)
        {
            await RecordHistoryAsync(() => _history.RecordTrackAsync(track, cancellationToken)).ConfigureAwait(false);
        }
    }

    public Task PauseAsync() => WithPlayer(p => p.Pause());

    public Task ResumeAsync() => WithPlayer(ResumeCore);

    // Cały odczyt stanu na wątku głównym (ExoPlayer rzuca przy dostępie z innego wątku).
    public Task TogglePlayPauseAsync() => WithPlayer(p =>
    {
        var idleOrEnded = p.PlaybackState is StateIdle or StateEnded;
        if (PlaybackToggle.ShouldResume(p.PlayWhenReady, idleOrEnded, p.PlaybackSuppressionReason != SuppressionNone))
        {
            ResumeCore(p);
        }
        else
        {
            p.Pause();
        }
    });

    private void ResumeCore(IExoPlayer p)
    {
        if (p.MediaItemCount == 0)
        {
            return;
        }

        _lastError = null;
        EnsureServiceRunning();
        if (p.PlaybackState == StateEnded)
        {
            p.SeekToDefaultPosition(_queue.PlayOrder.FirstOrDefault());
        }

        p.Prepare();
        p.Play();
    }

    public Task NextAsync() => WithPlayer(p => p.SeekToNext());

    public Task PreviousAsync() => WithPlayer(p => p.SeekToPrevious());

    public Task SeekAsync(TimeSpan position) => WithPlayer(p => p.SeekTo((long)Math.Max(0, position.TotalMilliseconds)));

    public Task SkipToQueueItemAsync(int queueIndex) => WithPlayer(p =>
    {
        if (queueIndex >= 0 && queueIndex < p.MediaItemCount)
        {
            p.SeekTo(queueIndex, 0);
        }
    });

    public Task SetShuffleAsync(bool enabled) => WithPlayer(p =>
    {
        _queue = _queue.WithShuffle(enabled);
        if (enabled && !_queue.IsEmpty)
        {
            // Nowa kolejność losowa od bieżącego utworu (ten gra dalej).
            p.ShuffleOrder = CreateExoShuffleOrder(_queue.ShuffleOrder);
        }

        p.ShuffleModeEnabled = enabled;
    });

    public Task SetRepeatAsync(PlaybackRepeatMode mode) => WithPlayer(p =>
    {
        // Także przy pustej kolejce: tryb przechodzi na następną włączoną playlistę albo utwór.
        _queue = _queue.WithRepeat(mode);
        p.RepeatMode = ToExoRepeatMode(mode);
    });

    public async Task RestoreAsync(CancellationToken cancellationToken = default)
    {
        // Atomowo: inicjalizator woła to z wątku w tle, a Android Auto może równocześnie z innego.
        if (Interlocked.Exchange(ref _restoreAttempted, 1) != 0)
        {
            return;
        }

        try
        {
            var snapshot = await _queueStore.LoadAsync(cancellationToken).ConfigureAwait(false);
            if (snapshot is null)
            {
                return;
            }

            var library = await _loadLibrary(cancellationToken).ConfigureAwait(false);
            var restored = PlaybackQueue.Restore(snapshot, library);
            if (restored is null)
            {
                return;
            }

            await OnMainThreadAsync(() =>
            {
                // Użytkownik albo Android Auto mógł już coś włączyć — wtedy nie nadpisujemy kolejki.
                if (GetOrCreatePlayer().MediaItemCount == 0)
                {
                    LoadQueue(restored.Queue, restored.Position, play: false);
                }

                return true;
            }).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not System.OperationCanceledException)
        {
            // Wznowienie to wygoda: błąd (np. biblioteka niedostępna) nie może zablokować startu aplikacji.
            AndroidLog.Warn(LogTag, $"Wznowienie kolejki nie powiodło się: {ex}");
        }
    }

    /// <summary>Biblioteka z dysku (drzewo przeglądania Android Auto).</summary>
    public Task<PlayerLibrary> LoadLibraryAsync(CancellationToken cancellationToken = default) =>
        _loadLibrary(cancellationToken);

    /// <summary>
    /// Kolejka wybrana w Android Auto (albo poleceniem głosowym). Media3 sama ustawi zwrócone elementy
    /// w odtwarzaczu, więc kontroler tylko przejmuje kolejkę i zwraca elementy z adresami plików.
    /// <c>null</c>, gdy nie ma czego grać.
    /// </summary>
    public BrowserQueue? AdoptBrowserPlay(BrowsePlayRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureMainThread();

        // Tryby losowania i powtarzania jak przy wyborze w aplikacji.
        var queue = request.Playlist is { } playlist
            ? PlaybackQueue.FromPlaylist(playlist, request.StartTrackId, _queue.Shuffle, _queue.Repeat)
            : request.Track is { } track
                ? PlaybackQueue.FromTrack(track, _queue.Repeat)
                : PlaybackQueue.Empty;
        if (queue.IsEmpty)
        {
            return null;
        }

        GetOrCreatePlayer();
        _consecutiveErrors = 0;
        _lastError = null;
        _queue = queue;
        EnsureServiceRunning();
        return new BrowserQueue(queue.Tracks.Select(ToMediaItem).ToList(), queue.CurrentIndex);
    }

    /// <summary>Wpis w „Ostatnio odtwarzanych” po wyborze w aucie (błąd historii nie zatrzymuje muzyki).</summary>
    public Task RecordBrowserPlayAsync(BrowsePlayRequest request, CancellationToken cancellationToken = default) =>
        RecordHistoryAsync(() => request.Playlist is { } playlist
            ? _history.RecordPlaylistAsync(playlist, cancellationToken)
            : _history.RecordTrackAsync(request.Track!, cancellationToken));

    /// <summary>Zapis kolejki od razu (zamknięcie usługi, usunięcie zadania z listy ostatnich).</summary>
    public Task SaveSnapshotNowAsync()
    {
        if (Looper.MyLooper() != Looper.MainLooper)
        {
            return OnMainThreadAsync(() => { SaveSnapshot(); return true; });
        }

        SaveSnapshot();
        return _saveChain;
    }

    private bool LoadQueue(PlaybackQueue queue, TimeSpan position, bool play)
    {
        var player = GetOrCreatePlayer();
        if (queue.IsEmpty)
        {
            _lastError = "Brak plików do odtworzenia na tym telefonie.";
            Publish(BuildStatus(player));
            return false;
        }

        _consecutiveErrors = 0;
        _lastError = null;
        SetMediaItems(player, queue.Tracks.Select(ToMediaItem).ToList(), queue.CurrentIndex, (long)position.TotalMilliseconds);
        if (player.MediaItemCount != queue.Tracks.Count)
        {
            throw new InvalidOperationException(
                $"Odtwarzacz przyjął {player.MediaItemCount} z {queue.Tracks.Count} utworów kolejki.");
        }

        // Kolejność losowa po SetMediaItems — ExoPlayer przy nowej liście losuje własną.
        player.ShuffleOrder = CreateExoShuffleOrder(queue.ShuffleOrder);
        player.ShuffleModeEnabled = queue.Shuffle;
        player.RepeatMode = ToExoRepeatMode(queue.Repeat);
        _queue = queue;

        // Usługa trzyma sesję (powiadomienie, ekran blokady, przyciski BT); przy odtwarzaniu Media3 sama
        // przenosi ją na pierwszy plan.
        EnsureServiceRunning();
        player.Prepare();
        player.PlayWhenReady = play;

        Publish(BuildStatus(player));
        SaveSnapshot();
        return true;
    }

    private void OnPlayerEvents(IPlayer player)
    {
        if (_queue.IsEmpty || player.MediaItemCount != _queue.Tracks.Count)
        {
            Publish(BuildStatus(player));
            return;
        }

        _queue = _queue.WithPlayerState(
            player.CurrentMediaItemIndex,
            player.ShuffleModeEnabled,
            ReadShuffleOrder(),
            FromExoRepeatMode(player.RepeatMode));

        if (player.IsPlaying)
        {
            // Gra (także po „Odtwórz” z powiadomienia, które omija kontroler) — błąd już nieaktualny.
            _consecutiveErrors = 0;
            _lastError = null;
        }

        Publish(BuildStatus(player));
        SaveSnapshot();
        StartTickerIfNeeded();
    }

    private void OnPlayerError(PlaybackException error)
    {
        AndroidLog.Warn(LogTag, $"Błąd odtwarzania: {error.ErrorCodeName} {error.Message}");
        var player = _player;
        if (player is null)
        {
            return;
        }

        // Plik zniknął albo jest uszkodzony: przejście do następnego, ale bez pętli przez całą kolejkę.
        _consecutiveErrors++;
        if (_consecutiveErrors < player.MediaItemCount && player.HasNextMediaItem)
        {
            player.SeekToNextMediaItem();
            player.Prepare();
            player.Play();
            return;
        }

        _lastError = "Nie udało się odtworzyć utworu.";
        Publish(BuildStatus(player));
    }

    private void StartTickerIfNeeded()
    {
        if (_tickerRunning || _player?.IsPlaying != true)
        {
            return;
        }

        _tickerRunning = true;
        _mainHandler.PostDelayed(Tick, (long)PositionTick.TotalMilliseconds);
    }

    private void Tick()
    {
        var player = _player;
        if (player is null || !player.IsPlaying)
        {
            _tickerRunning = false;
            return;
        }

        Publish(BuildStatus(player));
        if (DateTime.UtcNow - _lastSnapshotUtc >= SnapshotEvery)
        {
            SaveSnapshot();
        }

        _mainHandler.PostDelayed(Tick, (long)PositionTick.TotalMilliseconds);
    }

    private PlaybackStatus BuildStatus(IPlayer player)
    {
        var hasQueue = !_queue.IsEmpty && player.MediaItemCount == _queue.Tracks.Count;
        var duration = player.Duration;
        return new PlaybackStatus(
            hasQueue ? _queue.Tracks : [],
            hasQueue ? _queue.CurrentIndex : -1,
            hasQueue ? _queue.PlayOrder : [],
            TimeSpan.FromMilliseconds(Math.Max(0, player.CurrentPosition)),
            duration > 0 ? TimeSpan.FromMilliseconds(duration) : _queue.CurrentTrack?.Duration,
            player.IsPlaying,
            player.PlaybackState == StateBuffering,
            player.ShuffleModeEnabled,
            FromExoRepeatMode(player.RepeatMode),
            _queue.SourcePlaylistId,
            _lastError);
    }

    private void Publish(PlaybackStatus status)
    {
        if (status.ErrorMessage != _status.ErrorMessage)
        {
            AndroidLog.Info(LogTag, $"Komunikat błędu: {status.ErrorMessage ?? "(brak)"}");
        }

        _status = status;
        StatusChanged?.Invoke(this, status);
    }

    private void SaveSnapshot()
    {
        var player = _player;
        if (player is null || _queue.IsEmpty || player.MediaItemCount != _queue.Tracks.Count)
        {
            return;
        }

        _lastSnapshotUtc = DateTime.UtcNow;
        var snapshot = _queue.ToSnapshot(TimeSpan.FromMilliseconds(Math.Max(0, player.CurrentPosition)));
        // Łańcuch zachowuje kolejność zapisów: starsza migawka nie nadpisze nowszej.
        _saveChain = _saveChain.ContinueWith(
            async _ =>
            {
                try
                {
                    await _queueStore.SaveAsync(snapshot).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    AndroidLog.Warn(LogTag, $"Zapis kolejki nie powiódł się: {ex.Message}");
                }
            },
            TaskScheduler.Default).Unwrap();
    }

    private List<int>? ReadShuffleOrder()
    {
        var order = _player?.ShuffleOrder;
        if (order is null || order.Length != _queue.Tracks.Count)
        {
            return null;
        }

        var result = new List<int>(order.Length);
        for (var index = order.FirstIndex; index != IndexUnset && result.Count <= order.Length; index = order.GetNextIndex(index))
        {
            result.Add(index);
        }

        return result;
    }

    /// <summary>
    /// Tworzy usługę przez powiązanie (bindService), a nie startService: wznowienie kolejki działa przy starcie
    /// procesu, gdy aplikacja jest jeszcze „w tle”, a Android 8+ blokuje wtedy startService. Na czas grania
    /// Media3 sama uruchamia usługę jako pierwszoplanową (startForegroundService z sesji).
    /// </summary>
    private void EnsureServiceRunning()
    {
        if (_serviceBound)
        {
            return;
        }

        var intent = new Intent(_context, typeof(PlaybackService))
            .SetAction("androidx.media3.session.MediaSessionService");
        _serviceBound = _context.BindService(intent, new KeepAliveConnection(), Bind.AutoCreate);
        if (!_serviceBound)
        {
            AndroidLog.Warn(LogTag, "Nie można powiązać usługi odtwarzania.");
        }
    }

    /// <summary>Powiązanie trzymane przez cały proces — usługa żyje razem z odtwarzaczem.</summary>
    private sealed class KeepAliveConnection : Java.Lang.Object, IServiceConnection
    {
        public void OnServiceConnected(ComponentName? name, IBinder? service)
        {
        }

        public void OnServiceDisconnected(ComponentName? name)
        {
        }
    }

    private async Task RecordHistoryAsync(Func<Task> record)
    {
        try
        {
            await record().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not System.OperationCanceledException)
        {
            // Historia to dodatek — jej błąd nie zatrzymuje muzyki.
            AndroidLog.Warn(LogTag, $"Zapis historii nie powiódł się: {ex.Message}");
        }
    }

    private Task WithPlayer(Action<IExoPlayer> action) =>
        OnMainThreadAsync(() =>
        {
            action(GetOrCreatePlayer());
            return true;
        });

    private static Task<T> OnMainThreadAsync<T>(Func<T> action) =>
        Looper.MyLooper() == Looper.MainLooper
            ? Task.FromResult(action())
            : MainThread.InvokeOnMainThreadAsync(action);

    private static void EnsureMainThread()
    {
        if (Looper.MyLooper() != Looper.MainLooper)
        {
            throw new InvalidOperationException("ExoPlayer jest dostępny tylko z wątku głównego.");
        }
    }

    /// <summary>
    /// <c>setMediaItems(List, int, long)</c> wywołane bezpośrednio przez JNI z <c>java.util.ArrayList</c>.
    /// Wygenerowane w bindingu Media3 1.11.1 przeciążenia z <c>IList&lt;MediaItem&gt;</c> (SetMediaItems,
    /// AddMediaItems) przekazują do Javy pustą listę — odtwarzacz zostawał bez utworów (sprawdzone na emulatorze).
    /// </summary>
    private static void SetMediaItems(IExoPlayer player, IReadOnlyList<MediaItem> items, int startIndex, long startPositionMs)
    {
        using var list = new Java.Util.ArrayList(items.Count);
        foreach (var item in items)
        {
            list.Add(item);
        }

        var target = (Java.Lang.Object)player;
        var playerClass = Android.Runtime.JNIEnv.GetObjectClass(target.Handle);
        try
        {
            var method = Android.Runtime.JNIEnv.GetMethodID(playerClass, "setMediaItems", "(Ljava/util/List;IJ)V");
            Android.Runtime.JNIEnv.CallVoidMethod(
                target.Handle,
                method,
                new Android.Runtime.JValue(list),
                new Android.Runtime.JValue(startIndex),
                new Android.Runtime.JValue(startPositionMs));
        }
        finally
        {
            Android.Runtime.JNIEnv.DeleteLocalRef(playerClass);
        }
    }

    private static MediaItem ToMediaItem(PlayerTrack track)
    {
        var metadata = new Media3MediaMetadata.Builder()
            .SetTitle(track.Title)!
            .SetArtist(track.ArtistsDisplay)!
            .SetAlbumTitle(track.Album ?? string.Empty)!;
        if (track.Duration is { } duration)
        {
            metadata.SetDurationMs(Java.Lang.Long.ValueOf((long)duration.TotalMilliseconds));
        }

        return new MediaItem.Builder()
            .SetMediaId(track.TrackId)!
            .SetUri(Android.Net.Uri.Parse(track.FilePath))!
            .SetMediaMetadata(metadata.Build()!)!
            .Build()!;
    }

    private static ShuffleOrderDefaultShuffleOrder CreateExoShuffleOrder(IReadOnlyList<int> order) =>
        new(order.ToArray(), Random.Shared.NextInt64());

    private static int ToExoRepeatMode(PlaybackRepeatMode mode) => mode switch
    {
        PlaybackRepeatMode.Playlist => RepeatModeAll,
        PlaybackRepeatMode.Track => RepeatModeOne,
        _ => RepeatModeOff
    };

    private static PlaybackRepeatMode FromExoRepeatMode(int mode) => mode switch
    {
        RepeatModeAll => PlaybackRepeatMode.Playlist,
        RepeatModeOne => PlaybackRepeatMode.Track,
        _ => PlaybackRepeatMode.Off
    };

    private sealed class PlayerListener(AndroidPlaybackController owner) : Java.Lang.Object, IPlayerListener
    {
        public void OnEvents(IPlayer? player, PlayerEvents? events)
        {
            if (player is not null)
            {
                owner.OnPlayerEvents(player);
            }
        }

        public void OnPlayerError(PlaybackException? error)
        {
            if (error is not null)
            {
                owner.OnPlayerError(error);
            }
        }
    }
}

/// <summary>Elementy kolejki dla Media3 (Android Auto) i indeks utworu, od którego grać.</summary>
public sealed record BrowserQueue(IReadOnlyList<MediaItem> Items, int StartIndex);
