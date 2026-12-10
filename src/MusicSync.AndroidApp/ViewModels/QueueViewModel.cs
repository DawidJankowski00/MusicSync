using System.Collections.ObjectModel;
using MusicSync.AndroidApp.Services.Player;

using MusicSync.AndroidApp.Localization;
using MusicSync.AndroidApp.Resources.Strings;

namespace MusicSync.AndroidApp.ViewModels;

/// <summary>Pozycja kolejki odtwarzania zachowująca swój oryginalny indeks w <see cref="PlaybackStatus.Queue"/>.</summary>
public sealed class QueueTrackItem
{
    public QueueTrackItem(int queueIndex, PlayerTrack track, CoverArtViewModel cover, bool isCurrent)
    {
        QueueIndex = queueIndex;
        Track = track;
        Cover = cover;
        IsCurrent = isCurrent;
    }

    public int QueueIndex { get; }

    public PlayerTrack Track { get; }

    public CoverArtViewModel Cover { get; }

    public bool IsCurrent { get; }

    public string Title => Track.Title;

    public string Artists => Track.ArtistsDisplay;

    public string DurationText => PlayerFormat.Duration(Track.Duration);
}

/// <summary>
/// View-model ekranu „Kolejka”: bieżący utwór oraz lista następnych utworów w kolejności grania
/// (z uwzględnieniem trybu losowego) z możliwością przeskoku do wybranego utworu.
/// </summary>
public sealed class QueueViewModel : PlayerObservable
{
    private readonly IPlaybackController _controller;
    private readonly PlayerCovers _covers;
    private readonly Action<Action> _dispatch;
    private readonly Dictionary<string, CoverArtViewModel> _coverCache = new(StringComparer.Ordinal);

    private QueueTrackItem? _currentItem;
    private string _subtitle = string.Empty;

    public QueueViewModel(
        IPlaybackController controller,
        PlayerCovers covers,
        Action<Action>? dispatch = null)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _covers = covers ?? throw new ArgumentNullException(nameof(covers));
        _dispatch = dispatch ?? (action => action());
    }

    public QueueTrackItem? CurrentItem
    {
        get => _currentItem;
        private set
        {
            if (!ReferenceEquals(_currentItem, value))
            {
                _currentItem = value;
                Raise();
                Raise(nameof(HasCurrent));
                Raise(nameof(IsEmpty));
                Raise(nameof(HasNoUpcoming));
            }
        }
    }

    public bool HasCurrent => _currentItem is not null;

    public ObservableCollection<QueueTrackItem> Upcoming { get; } = [];

    public bool HasUpcoming => Upcoming.Count > 0;

    public bool IsEmpty => _currentItem is null;

    public bool HasNoUpcoming => _currentItem is not null && Upcoming.Count == 0;

    public string Subtitle
    {
        get => _subtitle;
        private set => SetProperty(ref _subtitle, value);
    }

    public void Attach()
    {
        _controller.StatusChanged -= OnStatusChanged;
        _controller.StatusChanged += OnStatusChanged;
        Apply(_controller.Status);
    }

    public void Detach() => _controller.StatusChanged -= OnStatusChanged;

    public Task SkipToAsync(QueueTrackItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.QueueIndex < 0 || item.QueueIndex >= _controller.Status.Queue.Count)
        {
            return Task.CompletedTask;
        }

        return _controller.SkipToQueueItemAsync(item.QueueIndex);
    }

    private void OnStatusChanged(object? sender, PlaybackStatus status) => _dispatch(() => Apply(status));

    private void Apply(PlaybackStatus status)
    {
        var hadUpcoming = HasUpcoming;
        var hadNoUpcoming = HasNoUpcoming;

        if (!status.HasQueue || status.CurrentTrack is not { } currentTrack)
        {
            _coverCache.Clear();
            if (Upcoming.Count > 0)
            {
                Upcoming.Clear();
            }

            CurrentItem = null;
            Subtitle = Player.QueueEmpty;
            RaiseUpcomingFlagsIfChanged(hadUpcoming, hadNoUpcoming);
            return;
        }

        var currentIndex = status.CurrentIndex;
        if (!MatchesCurrent(currentIndex, currentTrack))
        {
            CurrentItem = new QueueTrackItem(currentIndex, currentTrack, GetCover(currentTrack), isCurrent: true);
        }

        var order = status.PlayOrder.Count == status.Queue.Count
            ? status.PlayOrder
            : Enumerable.Range(0, status.Queue.Count).ToArray();

        var positionInOrder = -1;
        for (var i = 0; i < order.Count; i++)
        {
            if (order[i] == currentIndex)
            {
                positionInOrder = i;
                break;
            }
        }

        if (!UpcomingMatches(status.Queue, order, positionInOrder))
        {
            Upcoming.Clear();
            if (positionInOrder >= 0)
            {
                for (var i = positionInOrder + 1; i < order.Count; i++)
                {
                    var queueIdx = order[i];
                    if (queueIdx >= 0 && queueIdx < status.Queue.Count)
                    {
                        var track = status.Queue[queueIdx];
                        Upcoming.Add(new QueueTrackItem(queueIdx, track, GetCover(track), isCurrent: false));
                    }
                }
            }
        }

        Subtitle = Upcoming.Count == 0
            ? status.Repeat == PlaybackRepeatMode.Playlist
                ? Player.QueueRepeatPlaylist
                : Player.QueueEnd
            : status.Shuffle
                ? Text.Format(Player.QueueShufflePrefix, FormatRemaining(Upcoming.Count))
                : FormatRemaining(Upcoming.Count);

        RaiseUpcomingFlagsIfChanged(hadUpcoming, hadNoUpcoming);
    }

    private bool MatchesCurrent(int currentIndex, PlayerTrack currentTrack) =>
        _currentItem is not null
        && _currentItem.QueueIndex == currentIndex
        && string.Equals(_currentItem.Track.TrackId, currentTrack.TrackId, StringComparison.Ordinal)
        && string.Equals(_currentItem.Track.Title, currentTrack.Title, StringComparison.Ordinal);

    private bool UpcomingMatches(
        IReadOnlyList<PlayerTrack> queue,
        IReadOnlyList<int> order,
        int positionInOrder)
    {
        if (positionInOrder < 0)
        {
            return Upcoming.Count == 0;
        }

        var expectedIndex = 0;
        for (var i = positionInOrder + 1; i < order.Count; i++)
        {
            var queueIdx = order[i];
            if (queueIdx < 0 || queueIdx >= queue.Count)
            {
                continue;
            }

            if (expectedIndex >= Upcoming.Count)
            {
                return false;
            }

            var existing = Upcoming[expectedIndex];
            var track = queue[queueIdx];
            if (existing.QueueIndex != queueIdx
                || !string.Equals(existing.Track.TrackId, track.TrackId, StringComparison.Ordinal)
                || !string.Equals(existing.Track.Title, track.Title, StringComparison.Ordinal))
            {
                return false;
            }

            expectedIndex++;
        }

        return expectedIndex == Upcoming.Count;
    }

    private void RaiseUpcomingFlagsIfChanged(bool hadUpcoming, bool hadNoUpcoming)
    {
        if (HasUpcoming != hadUpcoming)
        {
            Raise(nameof(HasUpcoming));
        }

        if (HasNoUpcoming != hadNoUpcoming)
        {
            Raise(nameof(HasNoUpcoming));
        }
    }

    private CoverArtViewModel GetCover(PlayerTrack track)
    {
        if (!_coverCache.TryGetValue(track.TrackId, out var cover))
        {
            cover = _covers.ForTrack(track);
            _coverCache[track.TrackId] = cover;
        }

        return cover;
    }

    private static string FormatRemaining(int count) => count switch
    {
        1 => Text.Format(Player.QueueRemainingOne, count),
        _ when count % 10 is >= 2 and <= 4 && count % 100 is not (>= 12 and <= 14) => Text.Format(Player.QueueRemainingFew, count),
        _ => Text.Format(Player.QueueRemainingMany, count)
    };
}
