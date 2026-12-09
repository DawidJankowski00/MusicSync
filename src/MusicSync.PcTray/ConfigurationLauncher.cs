using System.Diagnostics;
using MusicSync.PcServer.Configuration;

namespace MusicSync.PcTray;

/// <summary>
/// Otwiera konfigurację serwera. Okno konfiguracji (klucz, port, adres dla telefonu) powstaje w osobnym zadaniu
/// (MS-59) i podmieni tę implementację; do tego czasu jest tu prosta instrukcja z przyciskiem otwarcia folderu.
/// </summary>
public interface IConfigurationLauncher
{
    /// <summary>Pokazuje konfigurację. Zwraca true, gdy użytkownik zapisał zmiany i serwer trzeba uruchomić ponownie.</summary>
    bool Show(IWin32Window? owner);
}

internal sealed class PlaceholderConfigurationLauncher : IConfigurationLauncher
{
    public bool Show(IWin32Window? owner)
    {
        var settingsFile = ServerPaths.GetUserSettingsFilePath();
        var answer = MessageBox.Show(
            owner,
            "Okno konfiguracji pojawi się w kolejnej wersji programu.\n\n" +
            "Na razie klucz dostępu i port ustawisz w pliku:\n" + settingsFile + "\n\n" +
            "Przykład zawartości:\n{ \"Server\": { \"ApiKey\": \"twój-klucz\", \"Port\": 5222 } }\n\n" +
            "Otworzyć folder z tym plikiem? Po zapisaniu pliku wybierz „Uruchom ponownie serwer”.",
            "MusicSync Server — konfiguracja",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Information);

        if (answer == DialogResult.Yes)
        {
            var directory = Path.GetDirectoryName(settingsFile)!;
            Directory.CreateDirectory(directory);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{directory}\"") { UseShellExecute = true })?.Dispose();
        }

        return false;
    }
}
