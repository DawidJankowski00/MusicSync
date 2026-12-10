using System.ComponentModel;
using System.Globalization;
using MusicSync.AndroidApp.Localization;
using MusicSync.AndroidApp.Resources.Strings;
using MusicSync.AndroidApp.Services;

namespace MusicSync.AndroidApp.ViewModels;

/// <summary>Synced playlist row on the main screen.</summary>
public sealed class MainPlaylistItem : INotifyPropertyChanged
{
    private SyncedPlaylistEntry _entry;
    private PlaylistUpdateResult? _lastResult;

    public MainPlaylistItem(SyncedPlaylistEntry entry, PlaylistUpdateResult? lastResult = null)
    {
        _entry = entry ?? throw new ArgumentNullException(nameof(entry));
        _lastResult = lastResult;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Url => _entry.Url;

    public string Name => string.IsNullOrWhiteSpace(_entry.Name) ? _entry.Url : _entry.Name;

    /// <summary>E.g. "Updated: 04.12.2026 18:05 · added +3 / removed −1 · tracks 42".</summary>
    public string Details
    {
        get
        {
            var when = _entry.LastSyncedAtUtc is { } at
                ? at.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture)
                : Sync.PlaylistNotSyncedYet;
            return Text.Format(Sync.PlaylistDetails, when, _entry.LastAddedCount, _entry.LastRemovedCount, _entry.TrackIds.Count);
        }
    }

    /// <summary>Error or partial download note from the last update; empty when everything succeeded.</summary>
    public string Problem => _lastResult is { Outcome: PlaylistUpdateOutcome.Failed or PlaylistUpdateOutcome.PartiallyUpdated } result
        ? result.Error ?? string.Empty
        : string.Empty;

    public bool HasProblem => Problem.Length > 0;

    public void Update(SyncedPlaylistEntry entry, PlaylistUpdateResult? lastResult)
    {
        if (Equals(entry, _entry) && Equals(lastResult, _lastResult))
        {
            return;
        }

        _entry = entry;
        _lastResult = lastResult;
        foreach (var name in new[] { nameof(Name), nameof(Details), nameof(Problem), nameof(HasProblem) })
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }
}
