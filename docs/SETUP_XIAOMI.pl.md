# Konfiguracja telefonu Xiaomi (HyperOS / MIUI), sieci i Android Auto

[English](SETUP_XIAOMI.md) | **Polski**

Przewodnik opisuje konfigurację aplikacji `MusicSync` na telefonach Xiaomi (HyperOS / MIUI) oraz w sieci lokalnej lub przez Tailscale, tak aby transfery działały stabilnie i pobrane utwory były widoczne w Android Auto.

## 1. Instalacja i uprawnienia na telefonie

1. Zainstaluj plik `MusicSync.apk` z wydania GitHub Releases (lub wdróż lokalnie z Visual Studio / `dotnet build`).
2. **Brak szerokich uprawnień do pamięci:** MusicSync zapisuje utwory przez Android `MediaStore` bezpośrednio do publicznego katalogu `Music/MusicSync/{folder}`, dlatego **nie wymaga** i nie prosi o uprawnienia `MANAGE_EXTERNAL_STORAGE` ani `WRITE_EXTERNAL_STORAGE`.
3. Na Androidzie 13+ przy pierwszym uruchomieniu zaakceptuj prośbę o **Powiadomienia** (`POST_NOTIFICATIONS`), aby widzieć powiadomienia o postępie pracy w tle.

### 1.1. Aktualizacja aplikacji z GitHub Releases

Nową wersję instaluje się z samej aplikacji: zakładka **Ustawienia** (na dole ekranu) → sekcja **Aktualizacja aplikacji**.

1. Sekcja pokazuje zainstalowaną wersję. **Sprawdź aktualizacje** pyta GitHub o najnowsze wydanie (`releases/latest`, bez logowania). Wydania testowe (tag z sufiksem, np. `v1.3.0-rc1`, albo oznaczone jako pre-release) są pomijane.
2. Gdy jest nowsza wersja, pojawia się przycisk **Pobierz i zainstaluj X.Y.Z**. Aplikacja pobiera `MusicSync.apk` i `SHA256SUMS.txt`, sprawdza rozmiar i sumę SHA-256, i dopiero wtedy otwiera systemowy instalator. Plik z błędną sumą jest od razu usuwany i nic nie jest instalowane.
3. Za pierwszym razem Android poprosi o zgodę **Instalowanie nieznanych aplikacji** dla MusicSync (na Xiaomi: **Ustawienia → Aplikacje → Uprawnienia specjalne → Instaluj nieznane aplikacje → MusicSync**). Włącz ją, wróć do MusicSync i naciśnij przycisk jeszcze raz — pobrany i sprawdzony plik nie jest pobierany ponownie. HyperOS może przed instalacją dodatkowo przeskanować plik; to zwykłe okno systemu.
4. Instalację zawsze potwierdzasz w oknie systemu — aplikacja nie może zainstalować niczego po cichu (ma tylko uprawnienie `REQUEST_INSTALL_PACKAGES`).
5. Włącznik **Sprawdzaj przy starcie (najwyżej raz dziennie)** (domyślnie włączony) sprawdza GitHub w tle przy otwarciu aplikacji, najwyżej raz na dobę, i pokazuje powiadomienie o nowej wersji — tylko raz dla danej wersji. Start bez sieci nie liczy się jako sprawdzenie.
6. Komunikat „GitHub chwilowo ogranicza zapytania” oznacza limit anonimowego API GitHub (60 zapytań na godzinę z jednego adresu IP); spróbuj później.

**Co zostaje po aktualizacji.** Aktualizacja do wersji podpisanej **tym samym kluczem** zachowuje wszystkie dane aplikacji: adres serwera PC, klucz `X-Api-Key`, ustawienia, indeks biblioteki i pobrane utwory w `Music/MusicSync`.

**Wyjątek — przejście z wersji zbudowanej lokalnie.** Wersja wdrożona z Visual Studio / `dotnet build` jest podpisana kluczem debug, a wydanie z GitHub Releases kluczem wydania. Android nie pozwoli zainstalować jednej na drugiej („Aplikacja nie została zainstalowana” / konflikt pakietu). Wtedy jeden raz odinstaluj MusicSync, zainstaluj `MusicSync.apk` z Releases i wpisz ponownie adres serwera i klucz `X-Api-Key` w **Ustawieniach**. Pliki muzyki w `Music/MusicSync` zostają na telefonie. Kolejne aktualizacje z Releases działają już bez odinstalowania.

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

Te same ustawienia dotyczą **odtwarzania w tle** wbudowanym odtwarzaczem (zakładka **Odtwarzacz**). Usługa odtwarzania trzyma się na pierwszym planie z powiadomieniem multimedialnym, ale HyperOS bez Autostartu i baterii **Bez ograniczeń** potrafi ją zatrzymać po kilku minutach przy wygaszonym ekranie — muzyka cichnie, a powiadomienie znika. Jeśli tak się dzieje, sprawdź też:

4. **Powiadomienia:** **Ustawienia → Aplikacje → MusicSync → Powiadomienia** włączone (bez nich Android 13+ ukrywa sterowanie na ekranie blokady).
5. **Dostęp do muzyki:** przy pierwszym uruchomieniu nowej instalacji odtwarzacz pyta o dostęp do plików audio. Bez zgody widzi tylko utwory pobrane w tej instalacji; utwory z poprzedniej (`Music/MusicSync/All`) pojawią się po przyciśnięciu **Zezwól na dostęp do muzyki** na banerze albo po włączeniu **Muzyka i dźwięk** w **Ustawienia → Aplikacje → MusicSync → Uprawnienia**.

## 3. Połączenie sieciowe, Tailscale i bezpieczeństwo klucza API

### 3.1. Znajdź komputer w sieci (zalecane)

Gdy komputer ma zainstalowany MusicSync Server (`MusicSync-Server-Setup.exe`, [README](../README.pl.md#instalacja-w-5-minut)), a telefon jest w tej samej sieci Wi-Fi:

1. Na komputerze otwórz okno konfiguracji (ikona **MusicSync Server** w zasobniku → **Konfiguracja…**). Zobaczysz **Klucz dostępu** i adresy w części **Adres dla telefonu**.
2. Na telefonie: zakładka **Ustawienia** → **Znajdź komputer w sieci**. Telefon przez ok. 3 sekundy szuka komputerów z MusicSync i pokazuje listę „NAZWA — http://adres:port”.
3. Dotknij swojego komputera. Adres wpisze się w pole **Adres serwera**, a kursor przejdzie do pola klucza.
4. Przepisz klucz z okna na komputerze (pole podpowiada „Klucz z okna MusicSync na komputerze”) i dotknij **Zapisz**, potem **Testuj połączenie**.

**Szybciej kodem QR:** dotknij **Skanuj kod QR** i skieruj aparat na kod w oknie konfiguracji. Telefon sprawdzi adres i klucz, a gdy serwer je przyjmie, sam je zapisze. W przeciwnym razie zapisane ustawienia zostają bez zmian, a komunikat mówi, co zrobić.

![Ustawienia telefonu: Znajdź komputer w sieci](images/phone-settings-find-computer-pl.png)

Wyszukiwanie nie wysyła klucza. Komputer odpowiada tylko swoją nazwą, portem i wersją, a klucz wpisujesz Ty.

### 3.2. Telefon nie znajduje komputera

Gdy po dotknięciu **Znajdź komputer w sieci** pojawia się „Nie znaleziono komputera z MusicSync”, sprawdź po kolei:

![Komunikat, gdy telefon nie znajduje komputera](images/phone-settings-not-found-pl.png)

1. **Ta sama sieć Wi-Fi.** Telefon i komputer muszą być w tej samej sieci domowej. Sieć dla gości, drugi router albo dane komórkowe na telefonie nie zadziałają. Komputer może być podłączony kablem do tego samego routera.
2. **Komputer włączony i program działa.** W zasobniku Windows (obok zegara, czasem pod strzałką „^”) musi być ikona **MusicSync Server**. Jeśli jej nie ma, uruchom **MusicSync Server** z menu Start.
3. **Wyszukiwanie włączone na komputerze.** W oknie konfiguracji zaznaczone jest **„Pozwól telefonowi znaleźć ten komputer w sieci lokalnej”**.
4. **Zapora Windows.** Instalator dodaje reguły „MusicSync Server (TCP)” dla portu serwera i „MusicSync Server (UDP 5223)” dla sieci prywatnych i publicznych. Gdy zmienisz port w oknie konfiguracji, program zaproponuje aktualizację reguły; zgódź się i potwierdź okno administratora Windows. Jeśli odmówisz, wybierz w tym oknie ponownie **Zapisz**. Jeśli używasz antywirusa z własną zaporą, zezwól w nim programowi `MusicSyncServer.exe` na połączenia w sieci lokalnej.
5. **Router blokuje komunikację między urządzeniami** („izolacja klientów” / „AP isolation”, częsta w sieciach dla gości i w niektórych routerach operatorów). Wtedy wyszukiwanie nie działa, a połączenie zwykle też nie: wyłącz izolację w ustawieniach routera albo użyj Tailscale.

Jeśli wyszukiwanie dalej nie działa, wpisz adres ręcznie (część 3.3). Adresy do wpisania pokazuje okno konfiguracji na komputerze w części **Adres dla telefonu** (przycisk **Kopiuj adres**).

### Uwagi bezpieczeństwa (zgodne z `AndroidManifest.xml`)
- **HTTP bez TLS (`usesCleartextTraffic="true"`):** aplikacja łączy się z serwerem PC po zwykłym HTTP (MVP bez certyfikatu TLS). W domowej sieci Wi-Fi nagłówek `X-Api-Key` przesyłany jest jawnie w obrębie sieci lokalnej.
- **Zalecane użycie przez Tailscale:** jeśli chcesz mieć ruch szyfrowany (tunel WireGuard) albo pobierać utwory spoza domu bez przekierowywania portów na routerze, zainstaluj **Tailscale** zarówno na PC, jak i na telefonie — cały ruch HTTP idzie wtedy przez zaszyfrowaną sieć Tailscale.
- **Brak kopii zapasowej klucza (`allowBackup="false"`):** w aplikacji klucz `X-Api-Key` jest zapisywany w Android `SecureStorage` i szyfrowany kluczem sprzętowego keystore'a danego urządzenia. Po przeniesieniu aplikacji na nowy telefon kopia i tak nie odszyfruje klucza, więc Auto Backup jest celowo wyłączony — na nowym urządzeniu wpisz adres serwera i `X-Api-Key` ponownie.

### 3.3. Adres wpisany ręcznie (sieć lokalna lub Tailscale)

Ręcznie wpisujesz adres, gdy wyszukiwanie nie działa albo łączysz się spoza domu przez Tailscale (wyszukiwanie działa tylko w sieci lokalnej).

1. **Na komputerze PC:**
   - **Wersja z instalatora:** okno konfiguracji (ikona w zasobniku → **Konfiguracja…**) pokazuje **Klucz dostępu**, **Port serwera** (domyślnie `5222`) i listę adresów w części **Adres dla telefonu**: adres w domowej sieci (np. `http://192.168.1.10:5222`) i, jeśli działa Tailscale, adres `http://100.x.y.z:5222`. Instalator sam dodaje reguły zapory, a okno proponuje ich aktualizację, gdy zapiszesz inny port. Po zmianie portu wpisz w telefonie nowy adres albo zeskanuj kod QR jeszcze raz.
   - **Wersja przenośna (ZIP) lub ze źródeł:** ustaw w `appsettings.Local.json` np. `"Port": 5222` oraz swój `"ApiKey"`, otwórz port TCP `5222` w Zaporze systemu Windows dla profilu **Prywatny** (lub dla interfejsu Tailscale) i sprawdź adres IP komputera (`ipconfig` w LAN, np. `192.168.1.10`, albo adres `100.x.y.z` w aplikacji Tailscale na Windows).
   - Reguły zapory z instalatora wpuszczają tylko urządzenia z sieci lokalnej (`LocalSubnet`). Jeśli telefon łączy się w domu, a przez Tailscale już nie, dodaj w Zaporze Windows regułę dla `MusicSyncServer.exe` i portu TCP `5222` z zakresem adresów Tailscale (`100.64.0.0/10`).
2. **Przez Tailscale (zalecane):**
   - Zainstaluj [Tailscale](https://tailscale.com/download) na Windows i w Google Play na telefonie Xiaomi.
   - Zaloguj się na obu urządzeniach tym samym kontem.
   - Skopiuj adres IPv4 lub nazwę MagicDNS komputera z panelu Tailscale (np. `http://100.64.0.12:5222`).
3. **W aplikacji MusicSync na telefonie:**
   - Otwórz zakładka **Ustawienia** (na dole ekranu).
   - Wpisz **Adres serwera** (np. `http://192.168.1.10:5222` w LAN albo `http://100.64.0.12:5222` w Tailscale).
   - Wpisz **Klucz X-Api-Key** dokładnie taki sam jak **Klucz dostępu** w oknie konfiguracji (w wersji przenośnej: `Server:ApiKey` na PC).
   - Kliknij **Zapisz**, a następnie **Testuj połączenie** — komunikat powinien potwierdzić, że połączenie działa, i pokazać wersję serwera oraz dostępność silnika `spotDL` (i opcjonalnie `Spotify Direct`). Test sprawdza też klucz: błędny albo brakujący klucz ma osobny komunikat, inny niż brak połączenia.

## 4. Biblioteka, playlisty `.m3u8`, odtwarzacz offline i Android Auto

### 4.1. Gdzie leżą pliki

```text
Music/MusicSync/
├── All/              ← każdy utwór z playlist jeden raz (wspólna biblioteka)
├── Road Trip.m3u8    ← playlista ze Spotify: lista ścieżek „All/<plik>”
├── Chill.m3u8
└── First Album.m3u8  ← album albo pojedynczy utwór: też lista ścieżek „All/<plik>”
```

- **Playlista Spotify** (link `open.spotify.com/playlist/…`): utwory trafiają do **`Music/MusicSync/All`**, a playlista to plik **`Music/MusicSync/<Nazwa playlisty>.m3u8`**. Utwór, który jest w dwóch playlistach, leży w `All` raz; obie playlisty na niego wskazują.
- **Dwa różne utwory o tym samym wykonawcy i tytule** (np. wersja z albumu i remaster) mają osobne pliki; drugi ma w nazwie swoje ID ze Spotify (`Wykonawca - Tytuł [id].mp3`) albo numer, gdy pochodzi z albumu (`Wykonawca - Tytuł (2).mp3`).
- **Album lub pojedynczy utwór**: pliki pobierają się do folderu w `Music/MusicSync`, a zaraz po zakończeniu pobierania aplikacja przenosi je do `All` i tworzy plik `.m3u8`, więc od razu są w odtwarzaczu MusicSync. Jeśli wpiszesz nazwę folderu, plik `.m3u8` ma tę nazwę. Bez niej każdy album ma własną pozycję o nazwie albumu, a pojedynczy utwór „Wykonawca - Tytuł”. Opróżniony folder (`spotify-album-…` albo `spotify-track-…`, gdy nie wpiszesz nazwy) może zostać; możesz go usunąć.
- **Ten sam album pobrany jeszcze raz** bez nazwy folderu nie dodaje drugich kopii.
- **Stare foldery playlist** (sprzed aktualizacji playlist): przy pierwszym uruchomieniu nowej wersji aplikacja przenosi ich pliki do `All` i tworzy dla każdego folderu plik `.m3u8` o tej samej nazwie. Gdy potem udostępnisz tę samą playlistę ze Spotify, jej `.m3u8` zastąpi plik starego folderu, bez ponownego pobierania utworów.

### 4.2. Aktualizacja playlist

1. Na zakładce **Dodaj playlistę** dotknij **Aktualizuj playlisty** (PC musi być włączony i osiągalny, jak w części 3).
2. Dla każdej zapamiętanej playlisty PC odczytuje aktualny skład ze Spotify (od kilkudziesięciu sekund do kilku minut na playlistę), telefon pobiera tylko utwory, których brakuje w `All`, i przepisuje plik `.m3u8`. Jeśli aktualizacja zostanie przerwana, następna ją dokończy i nie pobierze ponownie zapisanych już utworów.
3. **Utwór usunięty z playlisty w Spotify** znika z jej `.m3u8`, ale plik **zostaje** w `Music/MusicSync/All`: aktualizacja nigdy nie usuwa utworów. Liczbę takich utworów (nienależących do żadnej playlisty) widać na zakładce **Dodaj playlistę**: „Utwory spoza playlist: N”. Jeśli ich nie chcesz, usuń je ręcznie menedżerem plików.
4. **Zmiana nazwy playlisty w Spotify** — po aktualizacji jest plik `.m3u8` z nową nazwą, a stary znika.
5. Jeśli nic się nie zmieniło (ten sam skład i kolejność, żadnych brakujących plików), aplikacja nie przepisuje pliku `.m3u8`.
6. **Plik utworu usunięty ręcznie** pobierze się ponownie przy następnej aktualizacji, dopóki utwór jest na playliście w Spotify. Żeby pozbyć się go na stałe, najpierw usuń utwór z playlisty w Spotify i zaktualizuj playlisty, a potem usuń plik. Albumy i pojedyncze utwory nie są aktualizowane, więc ich usunięte pliki same nie wrócą; udostępnij album jeszcze raz. Aplikacja szuka brakujących plików tylko wtedy, gdy ma dostęp do muzyki (część 1).

**Usuwanie playlisty z telefonu.** Na zakładce **Dodaj playlistę** dotknij **Usuń** przy playliście (albo u góry jej widoku na zakładce **Odtwarzacz**) i wybierz:

- **Usuń playlistę, utwory zostają w All** — znika tylko playlista i jej plik `.m3u8`;
- **Usuń też utwory, których nie ma na innych playlistach** — z `All` znikają też pliki tych utworów. Utwory z innych playlist i te w kolejce odtwarzania zostają. Przy plikach zapisanych przez wcześniejszą instalację Android najpierw zapyta o zgodę.

Playlista w Spotify się nie zmienia. Ten sam przycisk usuwa album albo pojedynczy utwór.

**Automatycznie raz dziennie.** Bez dotykania przycisku aplikacja aktualizuje playlisty sama raz na dobę, w tle (także gdy jest zamknięta), jeśli telefon ma jakąkolwiek sieć:

- Włącznik: zakładka **Ustawienia** (na dole ekranu) → sekcja **Playlisty** → „Aktualizuj playlisty automatycznie raz dziennie” (domyślnie włączony). Pod nim data i wynik ostatniej automatycznej aktualizacji.
- Gdy PC jest wyłączony albo telefon jest poza domem (bez Tailscale), aplikacja nic nie pokazuje i próbuje ponownie później (najpierw po ok. 30 min).
- Gdy coś się zmieniło, przychodzi powiadomienie „MusicSync — playlisty zaktualizowane”, np. `Road Trip: +3, −1`. Bez zmian — bez powiadomienia. Na Androidzie 13+ potrzebna jest zgoda na powiadomienia (część 1).
- Na Xiaomi zadanie w tle działa pewnie tylko z **Autostartem** i baterią **Bez ograniczeń** (część 2); bez tego HyperOS potrafi je odkładać o wiele godzin.
- Po automatycznej aktualizacji odśwież bibliotekę odtwarzacza (część 4.3), tak jak po przycisku.

### 4.3. Które odtwarzacze czytają playlisty `.m3u8`

Plik `.m3u8` jest zwykłym plikiem tekstowym (UTF-8) ze ścieżkami **względnymi** do `All/`, więc odtwarzacz musi umieć czytać playlisty z plików, a nie tylko własne playlisty. Najważniejsze jest, czy po aktualizacji odtwarzacz sam wczyta nową wersję pliku, czy trzyma swoją kopię z importu.

| Odtwarzacz | Jak dodać playlisty MusicSync | Po aktualizacji playlisty | Android Auto |
|------------|-------------------------------|---------------------------|--------------|
| **Poweramp** | Ustawienia → Biblioteka → Foldery muzyki: zaznacz `Music/MusicSync` (z podfolderami). Pliki `.m3u8` z tych folderów są widoczne w **Playlisty**. | Ponowne skanowanie (automatyczne przy zmianie plików albo ręczne: Biblioteka → Skanuj ponownie) wczytuje nowy skład. | Tak — Playlisty w menu odtwarzacza w samochodzie. |
| **VLC** | Biblioteka → dodaj folder `Music/MusicSync` (lub cały `Music`). Pliki `.m3u8` widać w zakładce **Playlisty**; można też otworzyć plik `.m3u8` z przeglądarki folderów VLC. | Odświeżenie biblioteki (pociągnij w dół albo menu → Odśwież) wczytuje nowy skład. | Tak — playlisty i foldery w menu VLC w Android Auto. |
| **Musicolet** (sprawdzone: 6.14.1, 2026-12-05) | Zakładka **Playlisty** → **Zewnętrzne listy odtwarzania** → w systemowym wyborze plików otwórz `Music/MusicSync/<Nazwa>.m3u8` → **Odtwarzaj**. Musicolet czyta ścieżki `All/…` z pliku (bez importu). Nie wybieraj „Dodaj do listy odtwarzania Musicoleta”, jeśli lista ma się aktualizować — to kopia. | Plik jest czytany przy każdym otwarciu, więc po aktualizacji wystarczy otworzyć go ponownie (zachowanie po aktualizacji niesprawdzone na telefonie). | Prawdopodobnie przez kolejkę / listy Musicolet — niesprawdzone w samochodzie. |

Zachowanie odtwarzaczy zależy od ich wersji; checklista testu oraz tabela wyników dla zewnętrznych odtwarzaczy znajdują się w [TESTING_DEVICE.pl.md](TESTING_DEVICE.pl.md) (część F i tabele wyników). Jeśli przetestujesz inny odtwarzacz, możesz zapisać wynik w tabeli.

### 4.4. Android Auto

**MusicSync jako odtwarzacz w aucie.** Wbudowany odtwarzacz jest aplikacją multimedialną Android Auto: w aucie widać **Ostatnio odtwarzane**, **Playlisty** (każda z utworami) i **Wszystkie utwory**, działa wyszukiwanie, a wybór gra przez tę samą kolejkę co na telefonie. Odświeżanie biblioteki nie jest potrzebne — po **Aktualizuj playlisty** auto widzi nowy skład przy następnym otwarciu listy.

Android Auto pokazuje tylko aplikacje ze Sklepu Play, chyba że włączysz **Nieznane źródła** (MusicSync instaluje się z pliku APK):

1. Na telefonie otwórz ustawienia Android Auto (**Ustawienia → Połączone urządzenia → Preferencje połączenia → Android Auto**; na HyperOS możesz też wpisać „Android Auto” w wyszukiwarce ustawień).
2. Przewiń na dół i dotknij **Wersja** kilka razy (około 10), aż pojawi się pytanie o włączenie ustawień programisty → **OK**.
3. Menu (trzy kropki u góry) → **Ustawienia programisty** → zaznacz **Nieznane źródła**.
4. Wróć do ustawień Android Auto → **Dostosuj menu aplikacji** (albo **Launcher**) i upewnij się, że **MusicSync** jest zaznaczony.
5. Odłącz i podłącz auto ponownie; MusicSync jest w launcherze Android Auto obok innych odtwarzaczy.

Ustawienie **Nieznane źródła** dotyczy tylko Android Auto i zostaje po aktualizacji aplikacji. Jeśli po włączeniu MusicSync nadal nie ma w aucie, wymuś zatrzymanie Android Auto (Ustawienia → Aplikacje → Android Auto → Wymuś zatrzymanie) i podłącz auto jeszcze raz.

**Zewnętrzny odtwarzacz w aucie** (Poweramp, VLC, Musicolet z plikami `.m3u8`):

1. Odtwarzacz musi być na liście aplikacji **Android Auto** w ustawieniach telefonu (**Ustawienia → Połączone urządzenia → Preferencje połączenia → Android Auto → Dostosuj menu aplikacji**) i musi mieć dostęp do plików audio.
2. Android Auto pokazuje to, co odtwarzacz zgłosi jako swoją bibliotekę — playlisty `.m3u8` widać w samochodzie tylko wtedy, gdy są widoczne w odtwarzaczu na telefonie. Najpierw dodaj folder / zaimportuj playlisty **na telefonie**, potem podłącz auto.
3. Po **Aktualizuj playlisty** odśwież bibliotekę odtwarzacza na telefonie (w Musicolet otwórz plik `.m3u8` ponownie), zanim ruszysz — w samochodzie zwykle nie ma opcji ponownego skanowania.
4. Jeśli nowy utwór jest już w `Music/MusicSync/All`, ale nie widać go w samochodzie, uruchom ponowne skanowanie biblioteki w odtwarzaczu (większość aplikacji wykrywa zmiany z `MediaStore` sama po zakończeniu zapisu).

## 5. Szybkie rozwiązywanie problemów

- **„Nie udało się połączyć z serwerem PC”** — sprawdź, czy na PC działa MusicSync Server (ikona w zasobniku; wersja przenośna: `MusicSync.PcServer`), czy adres i port zgadzają się z oknem konfiguracji (wersja przenośna: `"Port": 5222` w `appsettings.Local.json`, serwer nasłuchuje wtedy na `0.0.0.0`), czy Zapora Windows nie blokuje portu oraz czy oba urządzenia są w tej samej sieci Wi-Fi lub zalogowane do tego samego Tailnetu. Najprościej: **Znajdź komputer w sieci** (część 3.1).
- **„Odmowa dostępu (401)”** — klucz w ekranie **Ustawienia** nie zgadza się z **Kluczem dostępu** w oknie konfiguracji na PC (wersja przenośna: `Server:ApiKey` w `appsettings.Local.json`). Po **Generuj nowy** na komputerze trzeba wpisać nowy klucz na telefonie.
- **Playlista w odtwarzaczu ma stary skład po „Aktualizuj playlisty”** — odśwież bibliotekę odtwarzacza; w Musicolet otwórz plik `.m3u8` ponownie przez Zewnętrzne listy odtwarzania (część 4.3).
- **Playlista jest pusta albo utwory się nie odtwarzają** — odtwarzacz nie widzi folderu `Music/MusicSync/All` (dodaj go do biblioteki) albo nie obsługuje ścieżek względnych w `.m3u8`; sprawdź, czy pliki są w `All` (menedżer plików).
- **Utwór nadal jest na telefonie, choć usunąłem go z playlisty w Spotify** — tak ma być: utwór znika z `.m3u8`, plik zostaje w `All` (część 4.2).
- **Utwór usunięty w menedżerze plików wrócił** — nadal jest na playliście w Spotify, więc aktualizacja pobrała go ponownie (część 4.2, punkt 6).
- **„spotDL: niedostępny” przy teście połączenia** — na PC brakuje jednego z programów (`spotdl`, `yt-dlp`, `ffmpeg`). Serwer pobiera je sam przy starcie; zaraz po instalacji odczekaj kilka minut i sprawdź ponownie. Stan narzędzi widać w oknie konfiguracji w części **Stan serwera i narzędzi** (przycisk **Aktualizuj narzędzia**). Wersja z instalatora trzyma je w `%LOCALAPPDATA%\MusicSync\tools`, wersja przenośna w `tools/` obok serwera albo w `PATH`.
