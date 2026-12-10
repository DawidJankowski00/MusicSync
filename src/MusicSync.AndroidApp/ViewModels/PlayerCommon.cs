using System.ComponentModel;
using System.Runtime.CompilerServices;
using MusicSync.AndroidApp.Services.Player;

using MusicSync.AndroidApp.Localization;
using MusicSync.AndroidApp.Resources.Strings;

namespace MusicSync.AndroidApp.ViewModels;

/// <summary>Wspólna podstawa view-modeli odtwarzacza (INotifyPropertyChanged bez MAUI).</summary>
public abstract class PlayerObservable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        return true;
    }

    protected void Raise([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

/// <summary>Nawigacja z widoków odtwarzacza (na Androidzie: Shell, w testach: atrapa).</summary>
public interface IPlayerNavigator
{
    Task OpenPlaylistAsync(string playlistId);

    Task OpenSearchAsync();

    /// <summary>Otwiera pełny ekran odtwarzanego utworu.</summary>
    Task OpenNowPlayingAsync();
}

/// <summary>Formatowanie tekstów widoków odtwarzacza (polska odmiana, czasy, powitanie).</summary>
public static class PlayerFormat
{
    public static string TrackCount(int count)
    {
        if (count == 1)
        {
            return Text.Format(Player.TrackCountOne, count);
        }

        var last = count % 10;
        var lastTwo = count % 100;
        var few = last is >= 2 and <= 4 && lastTwo is not (>= 12 and <= 14);
        return few ? Text.Format(Player.TrackCountFew, count) : Text.Format(Player.TrackCountMany, count);
    }

    /// <summary>Czas utworu jako <c>m:ss</c> albo pusty tekst, gdy nieznany.</summary>
    public static string Duration(TimeSpan? duration)
    {
        if (duration is not { } value || value <= TimeSpan.Zero)
        {
            return string.Empty;
        }

        return $"{(int)value.TotalMinutes}:{value.Seconds:00}";
    }

    /// <summary>Łączny czas playlisty: „1 godz. 5 min” albo „12 min”; pusty tekst dla zera.</summary>
    public static string TotalDuration(TimeSpan total)
    {
        if (total <= TimeSpan.Zero)
        {
            return string.Empty;
        }

        var hours = (int)total.TotalHours;
        return hours > 0
            ? Text.Format(Player.DurationHoursMinutes, hours, total.Minutes)
            : Text.Format(Player.DurationMinutes, Math.Max(1, total.Minutes));
    }

    public static string Greeting(int hour) => hour switch
    {
        >= 5 and < 10 => Player.GreetingMorning,
        >= 10 and < 18 => Player.GreetingDay,
        _ => Player.GreetingEvening
    };
}

/// <summary>
/// Okładka z natychmiastowym wariantem zastępczym (kolor i monogram); obraz z pliku dociągany leniwie,
/// dopiero gdy widok go pokaże (listy są wirtualizowane).
/// </summary>
public sealed class CoverArtViewModel : PlayerObservable
{
    private readonly Func<CancellationToken, Task<CoverArtResult>>? _loader;
    private int _loadStarted;
    private string _colorHex;
    private string _monogram;
    private byte[]? _imageBytes;

    public CoverArtViewModel(string colorHex, string monogram, Func<CancellationToken, Task<CoverArtResult>>? loader = null)
    {
        _colorHex = colorHex;
        _monogram = monogram;
        _loader = loader;
    }

    public string ColorHex
    {
        get => _colorHex;
        private set => SetProperty(ref _colorHex, value);
    }

    public string Monogram
    {
        get => _monogram;
        private set => SetProperty(ref _monogram, value);
    }

    public byte[]? ImageBytes
    {
        get => _imageBytes;
        private set => SetProperty(ref _imageBytes, value);
    }

    public bool IsLoadRequested => Volatile.Read(ref _loadStarted) != 0;

    /// <summary>Wczytuje okładkę najwyżej raz; błąd odczytu zostawia wariant zastępczy.</summary>
    public async Task EnsureLoadedAsync(CancellationToken cancellationToken = default)
    {
        if (_loader is null || Interlocked.Exchange(ref _loadStarted, 1) != 0)
        {
            return;
        }

        try
        {
            var result = await _loader(cancellationToken).ConfigureAwait(false);
            ColorHex = result.FallbackColorHex;
            Monogram = result.FallbackMonogram;
            if (result.HasImage)
            {
                ImageBytes = result.ImageBytes;
            }
        }
        catch (OperationCanceledException)
        {
            Interlocked.Exchange(ref _loadStarted, 0);
        }
        catch (Exception)
        {
            // Brak okładki nie może psuć listy: zostaje kolor i monogram.
        }
    }
}

/// <summary>Fabryka okładek utworów i playlist na podstawie <see cref="ICoverArtSource"/>.</summary>
public sealed class PlayerCovers
{
    private readonly ICoverArtSource _source;

    public PlayerCovers(ICoverArtSource source)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
    }

    public CoverArtViewModel ForTrack(PlayerTrack track) => new(
        CoverArtFallback.GetFallbackColorHex(!string.IsNullOrWhiteSpace(track.Album) ? track.Album : track.Title),
        CoverArtFallback.GetMonogram(track.Title),
        ct => _source.GetTrackCoverAsync(track, ct));

    public CoverArtViewModel ForPlaylist(PlayerPlaylist playlist) => new(
        CoverArtFallback.GetFallbackColorHex(playlist.Name),
        CoverArtFallback.GetMonogram(playlist.Name),
        ct => _source.GetPlaylistCoverAsync(playlist, ct));
}

/// <summary>Pozycja listy/kafelka playlisty.</summary>
public sealed class PlayerPlaylistItem
{
    public PlayerPlaylistItem(PlayerPlaylist playlist, CoverArtViewModel cover)
    {
        Playlist = playlist;
        Cover = cover;
    }

    public PlayerPlaylist Playlist { get; }

    public CoverArtViewModel Cover { get; }

    public string Name => Playlist.Name;

    public string CountText => PlayerFormat.TrackCount(Playlist.PlayableTrackCount);
}

/// <summary>Pozycja listy utworów (playlista, wyszukiwarka, wszystkie utwory).</summary>
public sealed class PlayerTrackItem : PlayerObservable
{
    private bool _isCurrent;

    public PlayerTrackItem(PlayerTrack track, CoverArtViewModel cover)
    {
        Track = track;
        Cover = cover;
    }

    public PlayerTrack Track { get; }

    public CoverArtViewModel Cover { get; }

    public string Title => Track.Title;

    public string Artists => Track.ArtistsDisplay;

    public string DurationText => PlayerFormat.Duration(Track.Duration);

    public bool IsPlayable => Track.IsPlayable;

    /// <summary>Utwór jest właśnie grany (wyróżniony akcentem).</summary>
    public bool IsCurrent
    {
        get => _isCurrent;
        set => SetProperty(ref _isCurrent, value);
    }
}

/// <summary>Pozycja paska „Ostatnio odtwarzane”: playlista albo pojedynczy utwór.</summary>
public sealed class PlayerRecentItem
{
    public PlayerRecentItem(PlayerPlaylist? playlist, PlayerTrack? track, CoverArtViewModel cover)
    {
        Playlist = playlist;
        Track = track;
        Cover = cover;
    }

    public PlayerPlaylist? Playlist { get; }

    public PlayerTrack? Track { get; }

    public CoverArtViewModel Cover { get; }

    public string Title => Playlist?.Name ?? Track?.Title ?? string.Empty;

    public string Subtitle => Playlist is not null ? PlayerFormat.TrackCount(Playlist.PlayableTrackCount) : Track?.ArtistsDisplay ?? string.Empty;
}
