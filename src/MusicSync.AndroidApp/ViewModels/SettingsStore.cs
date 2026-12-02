#if ANDROID
using Microsoft.Maui.Storage;
#endif

namespace MusicSync.AndroidApp.ViewModels;

/// <summary>
/// Ustawienia połączenia z serwerem PC zapisane na telefonie.
/// </summary>
/// <param name="ServerUrl">Adres bazowy serwera, np. <c>http://192.168.1.10:5000</c> (bez końcowego ukośnika).</param>
/// <param name="ApiKey">Klucz wysyłany w nagłówku <c>X-Api-Key</c>.</param>
public sealed record SettingsValues(string ServerUrl, string ApiKey);

/// <summary>
/// Miejsce trwałego przechowywania ustawień połączenia. Abstrakcja pozwala testować view-model
/// bez Androida i bez dotykania prawdziwych danych użytkownika.
/// </summary>
public interface ISettingsStore
{
    Task<SettingsValues> LoadAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(SettingsValues values, CancellationToken cancellationToken = default);
}

#if ANDROID
/// <summary>
/// Zapis ustawień na Androidzie: adres serwera w <see cref="Preferences"/> (jawny, potrzebny do
/// wyświetlenia), klucz <c>X-Api-Key</c> wyłącznie w <see cref="SecureStorage"/> (szyfrowany przez
/// keystore Androida).
/// </summary>
public sealed class MauiSettingsStore : ISettingsStore
{
    private const string ServerUrlKey = "musicsync.server_url";
    private const string ApiKeyKey = "musicsync.api_key";

    public async Task<SettingsValues> LoadAsync(CancellationToken cancellationToken = default)
    {
        var serverUrl = Preferences.Default.Get(ServerUrlKey, string.Empty);

        string apiKey;
        try
        {
            apiKey = await SecureStorage.Default.GetAsync(ApiKeyKey).ConfigureAwait(false) ?? string.Empty;
        }
        catch (Exception)
        {
            // Uszkodzony keystore (np. po zmianie odcisku aplikacji) nie może zablokować ekranu ustawień.
            // Użytkownik po prostu wpisze klucz ponownie i zapisze ustawienia.
            apiKey = string.Empty;
        }

        return new SettingsValues(serverUrl, apiKey);
    }

    public async Task SaveAsync(SettingsValues values, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(values);

        Preferences.Default.Set(ServerUrlKey, values.ServerUrl);
        if (string.IsNullOrEmpty(values.ApiKey))
        {
            SecureStorage.Default.Remove(ApiKeyKey);
            return;
        }

        await SecureStorage.Default.SetAsync(ApiKeyKey, values.ApiKey).ConfigureAwait(false);
    }
}
#endif
