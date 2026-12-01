using System.Text.Json.Serialization;

namespace MusicSync.Shared;

/// <summary>Silnik pobierania obsługiwany przez serwer PC.</summary>
[JsonConverter(typeof(CamelCaseEnumConverter<DownloadEngine>))]
public enum DownloadEngine
{
    /// <summary>Silnik 1: metadane Spotify, dopasowanie i pobranie z YouTube przez spotDL.</summary>
    SpotDl,

    /// <summary>Silnik 2: bezpośrednie pobieranie klientem opartym na librespot.</summary>
    SpotifyDirect,
}
