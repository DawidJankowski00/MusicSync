# Konfiguracja telefonu Xiaomi (HyperOS / MIUI), sieci i Android Auto

Przewodnik opisuje konfigurację aplikacji `MusicSync` na telefonach Xiaomi (HyperOS / MIUI) oraz w sieci lokalnej lub przez Tailscale, tak aby transfery działały stabilnie i pobrane utwory były widoczne w Android Auto.

## 1. Instalacja i uprawnienia na telefonie

1. Zainstaluj plik `MusicSync.apk` z wydania GitHub Releases (lub wdróż lokalnie z Visual Studio / `dotnet build`).
2. **Brak szerokich uprawnień do pamięci:** MusicSync zapisuje utwory przez Android `MediaStore` bezpośrednio do publicznego katalogu `Music/MusicSync/{folder}`, dlatego **nie wymaga** i nie prosi o uprawnienia `MANAGE_EXTERNAL_STORAGE` ani `WRITE_EXTERNAL_STORAGE`.
3. Na Androidzie 13+ przy pierwszym uruchomieniu zaakceptuj prośbę o **Powiadomienia** (`POST_NOTIFICATIONS`), aby widzieć powiadomienia o postępie pracy w tle.

## 2. Ustawienia Xiaomi (HyperOS / MIUI) — praca w tle

Systemy HyperOS i MIUI agresywnie zatrzymują procesy w tle i przycinają transfery przy zablokowanym ekranie. Przed dłuższym pobieraniem ustaw dla aplikacji **MusicSync**:

1. **Autostart w tle:**
   - Otwórz **Ustawienia → Aplikacje → Zarządzaj aplikacjami → MusicSync**.
   - Włącz **Autostart** / **Autostart w tle**.
2. **Oszczędzanie baterii — „Bez ograniczeń”:**
   - Na tym samym ekranie wejdź w **Oszczędzanie baterii** (lub **Bateria**).
   - Wybierz tryb **Bez ograniczeń** (zamiast domyślnego *Oszczędzanie baterii (zalecane)*).
3. **Blokada w widoku ostatnich aplikacji (opcjonalnie, zalecane na HyperOS):**
   - Otwórz widok ostatnich aplikacji, przytrzymaj kartę **MusicSync** i dotknij ikony **kłódki**, żeby system nie zamykał aplikacji przy czyszczeniu pamięci.

## 3. Połączenie sieciowe, Tailscale i bezpieczeństwo klucza API

### Uwagi bezpieczeństwa (zgodne z `AndroidManifest.xml`)
- **HTTP bez TLS (`usesCleartextTraffic="true"`):** aplikacja łączy się z serwerem PC po zwykłym HTTP (MVP bez certyfikatu TLS). W domowej sieci Wi-Fi nagłówek `X-Api-Key` przesyłany jest jawnie w obrębie sieci lokalnej.
- **Zalecane użycie przez Tailscale:** jeśli chcesz mieć ruch szyfrowany (tunel WireGuard) albo pobierać utwory spoza domu bez przekierowywania portów na routerze, zainstaluj **Tailscale** zarówno na PC, jak i na telefonie — cały ruch HTTP idzie wtedy przez zaszyfrowaną sieć Tailscale.
- **Brak kopii zapasowej klucza (`allowBackup="false"`):** w aplikacji klucz `X-Api-Key` jest zapisywany w Android `SecureStorage` i szyfrowany kluczem sprzętowego keystore'a danego urządzenia. Po przeniesieniu aplikacji na nowy telefon kopia i tak nie odszyfruje klucza, więc Auto Backup jest celowo wyłączony — na nowym urządzeniu wpisz adres serwera i `X-Api-Key` ponownie.

### Konfiguracja w sieci lokalnej (Wi-Fi) lub przez Tailscale

1. **Na komputerze PC:**
   - Ustaw w `appsettings.Local.json` np. `"Port": 5222` oraz swój `"ApiKey"`.
   - Otwórz wybrany port TCP (domyślnie `5222`) w Zaporze systemu Windows dla profilu **Prywatny** (lub dla interfejsu Tailscale).
   - Sprawdź adres IP komputera (`ipconfig` w LAN, np. `192.168.1.10`, albo adres `100.x.y.z` w aplikacji Tailscale na Windows).
2. **Przez Tailscale (zalecane):**
   - Zainstaluj [Tailscale](https://tailscale.com/download) na Windows i w Google Play na telefonie Xiaomi.
   - Zaloguj się na obu urządzeniach tym samym kontem.
   - Skopiuj adres IPv4 lub nazwę MagicDNS komputera z panelu Tailscale (np. `http://100.64.0.12:5222`).
3. **W aplikacji MusicSync na telefonie:**
   - Otwórz menu boczne → **Ustawienia**.
   - Wpisz **Adres serwera** (np. `http://192.168.1.10:5222` w LAN albo `http://100.64.0.12:5222` w Tailscale).
   - Wpisz **Klucz X-Api-Key** dokładnie taki sam jak w `Server:ApiKey` na PC.
   - Kliknij **Zapisz**, a następnie **Testuj połączenie** — komunikat powinien potwierdzić wersję serwera i dostępność silnika `spotDL` (oraz opcjonalnie `Spotify Direct`).

## 4. Odtwarzacz offline i Android Auto

1. Pobrane utwory trafiają do pamięci telefonu pod ścieżką **`Music/MusicSync/{NazwaFolderu}`** (domyślnie `Music/MusicSync/Playlista`, jeśli nie wpiszesz własnej nazwy folderu).
2. W swoim odtwarzaczu muzyki obsługującym Android Auto (np. **Musicolet**, **Poweramp**, **AIMP**, **Pulsar**):
   - Wskaż w bibliotece odtwarzacza folder **`Music/MusicSync`** (lub włącz skanowanie katalogu `Music`), aby każda zsynchronizowana playlista była od razu widoczna jako osobny folder.
   - W aplikacji odtwarzacza upewnij się, że ma dostęp do plików audio oraz jest włączony na liście aplikacji **Android Auto** w ustawieniach telefonu (**Ustawienia → Połączone urządzenia → Preferencje połączenia → Android Auto → Dostosuj menu aplikacji**).
3. Jeśli nowy utwór pojawił się w katalogu telefonu, ale nie widać go jeszcze w samochodzie, uruchom ręcznie ponowne skanowanie biblioteki w odtwarzaczu (większość aplikacji wykrywa zmiany z `MediaStore` automatycznie po zakończeniu zapisu).

## 5. Szybkie rozwiązywanie problemów

- **„Nie udało się połączyć z serwerem PC”** — sprawdź, czy na PC uruchomiono `MusicSync.PcServer`, czy w `appsettings.Local.json` podano `"Port": 5222` (serwer nasłuchuje wtedy na `0.0.0.0`), czy Zapora Windows nie blokuje portu oraz czy oba urządzenia są w tej samej sieci Wi-Fi lub zalogowane do tego samego Tailnetu.
- **„Odmowa dostępu (401)”** — klucz w ekranie **Ustawienia** nie zgadza się z `Server:ApiKey` w `appsettings.Local.json` na PC.
- **„spotDL: niedostępny” przy teście połączenia** — na PC brakuje jednego z programów (`spotdl`, `yt-dlp`, `ffmpeg`) w `PATH` lub w katalogu `tools/` obok serwera.
