namespace MusicSync.PcServer.Tests.Playlists;

/// <summary>
/// Pliki <c>.spotdl</c> w kształcie z prawdziwego <c>spotdl save</c> 4.6.0 (sprawdzone 2026-12-04):
/// tablica utworów z <c>song_id</c>, <c>artists</c>, <c>album_name</c>, <c>duration</c>, <c>list_name</c>,
/// <c>list_position</c>; kolejność w pliku NIE jest kolejnością playlisty (wątki kończą w dowolnej kolejności).
/// Pola nieużywane przez serwer są skrócone.
/// </summary>
internal static class SpotdlSaveFixtures
{
    public const string PlaylistId = "6XrnWzz8pX8GdbAyceGoQC";

    public const string PlaylistUrl = "https://open.spotify.com/playlist/" + PlaylistId;

    public const string FirstId = "748InvlEYQiWTVFQN1okdX";
    public const string SecondId = "0gpptdXKVTjZITyUmNUQuZ";
    public const string ThirdId = "25KN2zaIdBfIChUaDADZqF";

    /// <summary>Trzy utwory zapisane w kolejności 3, 1, 2 (pozycje na playliście).</summary>
    public const string ThreeTracksOutOfOrder = """
        [
            {
                "name": "Utwór Trzeci (Łąka Mix)",
                "artists": ["Artysta Trzeci"],
                "artist": "Artysta Trzeci",
                "album_name": "Album Trzeci",
                "duration": 178,
                "song_id": "25KN2zaIdBfIChUaDADZqF",
                "url": "https://open.spotify.com/track/25KN2zaIdBfIChUaDADZqF",
                "download_url": null,
                "lyrics": null,
                "list_name": "Moja playlista nr 1",
                "list_url": "https://open.spotify.com/playlist/6XrnWzz8pX8GdbAyceGoQC",
                "list_position": 3,
                "list_length": 3
            },
            {
                "name": "Utwór Pierwszy - Remix",
                "artists": ["Artysta Pierwszy", "Gość"],
                "artist": "Artysta Pierwszy",
                "album_name": "Album Pierwszy",
                "duration": 98,
                "song_id": "748InvlEYQiWTVFQN1okdX",
                "url": "https://open.spotify.com/track/748InvlEYQiWTVFQN1okdX",
                "download_url": null,
                "lyrics": null,
                "list_name": "Moja playlista nr 1",
                "list_url": "https://open.spotify.com/playlist/6XrnWzz8pX8GdbAyceGoQC",
                "list_position": 1,
                "list_length": 3
            },
            {
                "name": "Utwór Drugi",
                "artists": ["Artysta Drugi"],
                "artist": "Artysta Drugi",
                "album_name": "Album Drugi",
                "duration": 136,
                "song_id": "0gpptdXKVTjZITyUmNUQuZ",
                "url": "https://open.spotify.com/track/0gpptdXKVTjZITyUmNUQuZ",
                "download_url": null,
                "lyrics": null,
                "list_name": "Moja playlista nr 1",
                "list_url": "https://open.spotify.com/playlist/6XrnWzz8pX8GdbAyceGoQC",
                "list_position": 2,
                "list_length": 3
            }
        ]
        """;

    /// <summary>
    /// Koniec wyjścia prawdziwego <c>spotdl save</c> dla niedostępnej playlisty (kod wyjścia 1): rich zawija
    /// komunikat wyjątku na dwie linie.
    /// </summary>
    public static readonly string[] UnavailablePlaylistOutput =
    [
        "|   145             raise SpotifyException(\"Playlist not available or not acc |",
        "+-----------------------------------------------------------------------------+",
        "SpotifyException: Playlist not available or not accessible, make sure it is    ",
        "public.                                                                        "
    ];
}
