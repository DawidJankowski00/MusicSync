# Test na telefonie i w Android Auto

[English](TESTING_DEVICE.md) | **Polski**

Ten dokument opisuje jednorazową konfigurację sieci (Windows Firewall, opcjonalnie Tailscale)
oraz checklistę testu na fizycznym telefonie Xiaomi i w samochodzie z Android Auto. Wykonaj
checklistę i wpisz wyniki do tabel na końcu.

Cel: telefon w domowym Wi-Fi (lub przez Tailscale poza domem) łączy się z serwerem MusicSync na
PC, pobiera playlistę do `Music/MusicSync`, a pliki grają offline w VLC / Auxio / Musicolet —
także na ekranie Android Auto. Część F sprawdza aktualizację playlist: zmiana playlisty w Spotify
po **Aktualizuj playlisty** jest widoczna w pliku `.m3u8`, w odtwarzaczu i w Android Auto.

## 1. Wymagania

- Windows 10/11 z uruchomionym serwerem `MusicSync.PcServer` i ustawionym `Server:Port`
  w `src/MusicSync.PcServer/appsettings.Local.json` (przykład w [README](../README.pl.md): `5222`).
  Bez `Server:Port` serwer słucha tylko `localhost` i telefon się nie połączy.
- Telefon z Androidem 10+ (aplikacja MusicSync zainstalowana z APK).
- Telefon i PC w tej samej sieci Wi-Fi. Do testu poza domem: Tailscale na obu urządzeniach.
- Odtwarzacz z obsługą Android Auto: VLC, Auxio albo Musicolet (wystarczy jeden, warto dwa).

Port w całym dokumencie to `5222`; jeśli w `appsettings.Local.json` masz inny, używaj swojego.

## 2. Windows Firewall — reguła dla portu API

Telefon łączy się z portem API, więc Windows musi go przepuścić w sieci prywatnej. Skrypt
[`scripts/firewall.ps1`](../scripts/firewall.ps1) dodaje regułę TCP tylko dla profilu Prywatnego
(domowa sieć); w sieci publicznej port pozostaje zamknięty.

```powershell
# Podgląd bez zmiany systemu (nie wymaga administratora):
powershell -ExecutionPolicy Bypass -File scripts/firewall.ps1 -Port 5222 -WhatIf

# Dodanie reguły — PowerShell jako administrator (Win+X → Terminal (Administrator)):
powershell -ExecutionPolicy Bypass -File scripts/firewall.ps1 -Port 5222

# Usunięcie reguły:
powershell -ExecutionPolicy Bypass -File scripts/firewall.ps1 -Remove
```

- `-Port` musi być równy `Server:Port` z `appsettings.Local.json`.
- Skrypt jest idempotentny: przed dodaniem usuwa starą regułę o tej samej nazwie.
- Skrypt (także z `-WhatIf`) wypisuje profil każdej aktywnej sieci i ostrzega, gdy któraś jest
  **Publiczna** — Windows często tak oznacza domowe Wi-Fi i wtedy reguła nie działa.
- Przy pierwszym uruchomieniu serwera Windows może zapytać o dostęp do sieci dla
  `MusicSync.PcServer.exe`. „Zezwól” tworzy osobną regułę dla **tej jednej ścieżki** exe (zwykle
  w profilu Publicznym, dla wszystkich portów) — każdy nowy folder buildu dostaje kolejną. Lepiej
  wybrać „Anuluj” i korzystać z reguły skryptu w sieci Prywatnej. Stare reguły tego typu widać w
  `Get-NetFirewallRule -DisplayName "*MusicSync.PcServer*"`.
- Sprawdzenie: `Get-NetFirewallRule -DisplayName "MusicSync PC API (TCP)"`.
- Reguła działa tylko w sieci **Prywatnej**. Sprawdź profil domowego Wi-Fi:

  ```powershell
  Get-NetConnectionProfile
  ```

  Jeśli `NetworkCategory` to `Public`, ustaw sieć jako prywatną (nazwę interfejsu weź z wyniku):

  ```powershell
  Set-NetConnectionProfile -InterfaceAlias "Wi-Fi" -NetworkCategory Private
  ```

- **Tailscale:** adapter Tailscale bywa widziany przez Windows jako sieć Publiczna i wtedy reguła
  z profilu Prywatnego go nie obejmuje. Jeśli telefon po tailnecie nie łączy się, sprawdź
  `Get-NetConnectionProfile`; ustaw adapter Tailscale jako Prywatny (jak wyżej) albo dodaj osobną
  regułę tylko dla tego interfejsu:

  ```powershell
  New-NetFirewallRule -DisplayName "MusicSync PC API (Tailscale)" -Direction Inbound -Action Allow `
    -Protocol TCP -LocalPort 5222 -Profile Public -InterfaceAlias "Tailscale"
  ```

  Skrypt celowo nie otwiera profilu Publicznego dla całego komputera.

## 3. Tailscale (opcjonalnie — dostęp poza domowym Wi-Fi)

Po co: telefon na LTE ma dostęp do serwera bez przekierowywania portów na routerze, a ruch jest
szyfrowany. Nie wystawiaj portu `5222` bezpośrednio na internet.

**PC:**

1. Zainstaluj Tailscale dla Windows (https://tailscale.com/download) i zaloguj się.
2. Odczytaj adres PC: `tailscale ip -4` (np. `100.101.102.103`) albo nazwę MagicDNS z panelu.
3. Upewnij się, że serwer ma ustawione `Server:Port` (nasłuch na wszystkich interfejsach).
4. Przepuść port w firewallu (część 2, z uwagą o profilu adaptera Tailscale).

**Telefon Xiaomi:**

1. Zainstaluj Tailscale z Google Play i zaloguj się **tym samym kontem** co na PC.
2. Włącz VPN Tailscale; zaakceptuj systemowe pytanie o połączenie VPN.
3. W HyperOS dodaj Tailscale do autostartu i ustaw baterię „Bez ograniczeń” (inaczej tunel
   zrywa się w tle).
4. W MusicSync → Ustawienia wpisz `http://100.x.y.z:5222` i klucz `X-Api-Key`, zapisz i wybierz
   „Testuj połączenie”.

**Bezpieczeństwo:** MVP działa po HTTP (bez TLS). W domowym Wi-Fi klucz `X-Api-Key` idzie
jawnie — ufaj tylko własnej sieci. Tailscale szyfruje ruch między telefonem a PC.

## 4. Telefon Xiaomi / HyperOS — przed testem

- [ ] Zainstalowana aplikacja MusicSync (`MusicSync.apk`) i odtwarzacz: VLC / Auxio / Musicolet.
      Na telefonie, który ma dostawać aktualizacje w aplikacji, zainstaluj podpisany release `MusicSync.apk` z GitHub Releases
      (nie instaluj lokalnej kompilacji `Debug`: ma inny klucz podpisu, więc Android odrzuci aktualizację z aplikacji; przejście z lokalnego `Debug` wymaga wcześniejszego odinstalowania, muzyka w `Music/MusicSync` zostaje).
      Gdy budujesz APK lokalnie bez testu aktualizacji w aplikacji: `dotnet build src/MusicSync.AndroidApp -f net10.0-android -c Release -p:AndroidPackageFormat=apk`.
- [ ] Autostart: Ustawienia → Aplikacje → MusicSync → Autostart (HyperOS/MIUI).
- [ ] Bateria: Ustawienia → Aplikacje → MusicSync → Oszczędzanie baterii → **Bez ograniczeń**.
- [ ] Android Auto zainstalowane i skonfigurowane (telefon + auto).
- [ ] Telefon i PC w tym samym Wi-Fi (test LAN) albo oba w tailnecie (test poza domem).

## 5. Checklista testu

Każdy punkt zapisz jako OK albo błąd z krótkim opisem. Numeracja przyda się w tabeli wyników.

### A. Połączenie w LAN

- [ ] PC: serwer uruchomiony (`dotnet run --project src/MusicSync.PcServer`).
- [ ] PC: `http://localhost:5222/api/health` zwraca 200 i `spotDlAvailable: true`.
- [ ] PC: reguła zapory z części 2 istnieje, a domowe Wi-Fi jest w profilu Prywatnym.
- [ ] Telefon: wyłącz Tailscale (test czystego LAN).
- [ ] Telefon → Ustawienia: adres `http://<IP-PC-w-LAN>:5222`, klucz, **Zapisz**, **Testuj połączenie** → OK.

### B. Połączenie przez Tailscale (poza domem)

- [ ] Telefon: Wi-Fi wyłączone, dane mobilne włączone, Tailscale aktywny.
- [ ] Ustawienia: adres `http://100.x.y.z:5222`, **Zapisz**, **Testuj połączenie** → OK.
- [ ] Powrót na Wi-Fi: adres LAN nadal działa (albo wróć do niego w Ustawieniach).

### C. Pobranie albumu

Playlisty idą inną drogą i pomijają nazwę folderu; ich test jest w części F.

- [ ] Telefon: udostępnij album ze Spotify do MusicSync (Share) albo wklej link i wybierz
      **Pobierz na telefon**.
- [ ] Folder: `Test AA`.
- [ ] Telefon pokazuje fazy: „PC pobiera”, potem „Przesyłanie na telefon”, „Gotowe”.
- [ ] PC: w logu serwera widać postęp spotDL; `spotDlAvailable` było `true`.
- [ ] Telefon: zaraz po „Gotowe”, bez ponownego uruchamiania aplikacji, `Test AA` jest na zakładkach
      **Dodaj playlistę** i **Odtwarzacz** ze wszystkimi utworami, z tytułem i wykonawcą. W menedżerze
      plików pliki są w `Music/MusicSync/All` i jest plik `Music/MusicSync/Test AA.m3u8`.
- [ ] Przy aktywnych zadaniach widać powiadomienie o postępie (ForegroundService); po
      zgaszeniu ekranu lub przejściu do innej aplikacji transfer trwa dalej.
- [ ] Dwa inne albumy z **pustym polem folderu**: każdy ma własną pozycję o nazwie albumu.
- [ ] Jeden z tych dwóch albumów jeszcze raz, folder pusty: nadal jedna pozycja z tą samą liczbą utworów
      i żadnych drugich kopii (`… (2).mp3`) w `All`.

### D. Odtwarzacz offline (bez sieci)

- [ ] Tryb samolotowy (albo Wi-Fi i dane wyłączone).
- [ ] VLC: Biblioteka → dodaj folder `Music/MusicSync` (lub `Music`), znajdź playlistę, odtwórz.
- [ ] Auxio / Musicolet: przeskanuj bibliotekę, otwórz `Music/MusicSync/Test AA.m3u8`, odtwórz.
- [ ] Działa: tytuł, wykonawca, okładka (jeśli jest), następny/poprzedni utwór.

### E. Android Auto (w samochodzie)

- [ ] Podłącz telefon do auta (USB lub bezprzewodowo); Android Auto startuje.
- [ ] W Android Auto otwórz VLC / Auxio / Musicolet (ikona odtwarzacza w launcherze AA).
- [ ] Wybierz playlistę `Test AA` i odtwórz.
- [ ] Działa: dźwięk, pauza, następny/poprzedni, tytuł na ekranie auta.
- [ ] Działa bez zasięgu (jeśli auto/AA wymaga internetu do nawigacji, opisz to w uwagach).
- [ ] Jeśli odtwarzacz nie widzi playlisty: dodaj folder `Music/MusicSync` do biblioteki **przed** podłączeniem do auta.

### F. Aktualizacja playlist (biblioteka `All` + `.m3u8`)

Potrzebne: dwie **Twoje** playlisty w Spotify (do edycji), np. `Test A` (3–4 utwory) i `Test B`
(2–3 utwory), gdzie **jeden utwór jest na obu** (np. utwór X). Playlisty publiczne albo
„udostępnione linkiem” — prywatnej PC nie odczyta (`502`). Wyniki zapisz w tabeli F
w części 6 (numery F1–F12).

- [ ] **F1. Nowa playlista.** Udostępnij `Test A` do MusicSync. Na telefonie: pliki w
      `Music/MusicSync/All`, plik `Music/MusicSync/Test A.m3u8`; na zakładce **Dodaj playlistę** `Test A`
      z liczbą utworów. W menedżerze plików `.m3u8` zaczyna się od `#EXTM3U`, a ścieżki to `All/…`.
- [ ] **F2. Utwór w dwóch playlistach.** Udostępnij `Test B`. W `All` przybyły tylko utwory,
      których nie było (utwór X **nie** ma kopii `… (1).mp3`); `Test B.m3u8` wskazuje ten sam plik X
      co `Test A.m3u8`.
- [ ] **F3. Odtwarzacz.** W odtwarzaczu (część 4.3 w [SETUP_XIAOMI](SETUP_XIAOMI.pl.md): Poweramp /
      VLC — dodany folder; Musicolet — Playlisty → Zewnętrzne listy odtwarzania → plik `.m3u8`) obie playlisty mają właściwe utwory w kolejności
      ze Spotify i grają offline.
- [ ] **F4. Dodanie utworu w Spotify.** Dodaj do `Test A` nowy utwór Y (nieobecny w `All`).
      Telefon: **Aktualizuj playlisty**. Komunikat „Zaktualizowano 2/2 playlist: nowych plików 1,
      usuniętych z playlist 0.”; Y jest w `All` i w `Test A.m3u8`; `Test B.m3u8` bez zmian.
- [ ] **F5. Usunięcie utworu w Spotify.** Usuń z `Test A` utwór Z, który nie jest na `Test B`.
      **Aktualizuj playlisty**. Z znika z `Test A.m3u8`, ale plik Z **zostaje** w `All`; ekran
      główny pokazuje „Utwory spoza playlist: 1 (zostają w Music/MusicSync/All).”
- [ ] **F6. Usunięcie utworu wspólnego.** Usuń X z `Test B` (zostaje na `Test A`).
      **Aktualizuj playlisty**. X znika z `Test B.m3u8`, jest nadal w `Test A.m3u8`, plik X
      w `All` (licznik „spoza playlist” się **nie** zwiększa).
- [ ] **F7. Bez zmian.** Jeszcze raz **Aktualizuj playlisty** bez zmian w Spotify: nic się nie
      pobiera, „nowych plików 0”, pliki `.m3u8` mają tę samą datę modyfikacji co przed chwilą.
- [ ] **F8. Odtwarzacz po aktualizacji.** Odśwież bibliotekę (Poweramp / VLC) albo otwórz plik ponownie
      w Musicolet (Zewnętrzne listy odtwarzania). Wpisz w uwagach, czy nowy skład pojawił się
      **sam**, po odświeżeniu, czy dopiero po ponownym otwarciu pliku.
- [ ] **F9. Android Auto po aktualizacji.** Podłącz auto, otwórz odtwarzacz, wybierz `Test A`:
      jest Y, nie ma Z, gra offline; `Test B` bez X.
- [ ] **F10. Automatyczna aktualizacja.** Ustawienia → **Playlisty**: włącznik „Aktualizuj
      playlisty automatycznie raz dziennie” jest włączony. Zmień coś w `Test A` w Spotify (dodaj
      utwór), zostaw PC włączony i telefon w Wi-Fi, nie otwieraj MusicSync. W ciągu doby przychodzi
      powiadomienie „MusicSync — playlisty zaktualizowane” z `Test A: +1, −0`, a w Ustawieniach jest
      data „Ostatnia automatyczna aktualizacja”. Bez zmian w Spotify — bez powiadomienia.
      Szybciej (z PC, telefon w trybie debugowania USB): `adb shell cmd jobscheduler run -f
      -n androidx.work.systemjobscheduler com.musicsync.app <id>` — id zadania z `adb shell dumpsys jobscheduler | findstr musicsync`;
      jeśli zadanie jeszcze nie jest należne, WorkManager je pominie — wtedy zostaje czekanie.
- [ ] **F11. Wyłączenie.** Wyłącz włącznik: komunikat „Automatyczna aktualizacja wyłączona…”;
      po zmianie w Spotify przez dobę nie ma powiadomienia. Włącz z powrotem.
- [ ] **F12. Usuwanie playlisty.** Na karcie **Dodaj playlistę** stuknij **Usuń** przy `Test B` i wybierz
      „Usuń playlistę, utwory zostają w All”: `Test B` znika z listy i z karty Odtwarzacz, nie ma
      `Test B.m3u8`, jej utwory zostają w `All`, `Test A` nadal gra, a **Aktualizuj playlisty** już nie
      aktualizuje `Test B`. Udostępnij `Test B` ponownie, potem usuń ją z jej widoku na karcie **Odtwarzacz**
      (**Usuń** u góry) opcją „Usuń też utwory, których nie ma na innych playlistach (N)”: komunikat podaje,
      ile utworów usunięto; utwór X (jest też na `Test A`) zostaje w `All`, a `Test A` nadal go gra. Utwór,
      który właśnie gra, zostaje, a komunikat o tym mówi.
- [ ] Sprzątanie (opcjonalnie): usuń playlisty testowe przyciskiem **Usuń** (F12), wybierając usunięcie także ich utworów.

### G. Wbudowany odtwarzacz, wyjście dźwięku i Android Auto

Potrzebne: na telefonie co najmniej dwie playlisty MusicSync (np. z części F), słuchawki
przewodowe lub USB‑C (jeśli są), słuchawki Bluetooth i auto z Android Auto. Zainstaluj podpisany release
`MusicSync.apk` z GitHub Releases (albo zaktualizuj z Ustawienia → **Aktualizacja aplikacji**, z zachowaniem danych;
tylko przy przejściu ze starszej lokalnej kompilacji Debug najpierw ją odinstaluj). Wyniki zapisz w tabeli G w części 6 (numery G1–G12).

- [ ] **G1. Start na Odtwarzaczu.** Uruchom MusicSync: otwiera się zakładka **Odtwarzacz** (nie
      „Dodaj playlistę”), widać kafelki playlist i „Wszystkie utwory”, okładki. Jeśli pojawi się
      baner „Zezwól na dostęp do muzyki” — dotknij i zezwól; utwory z poprzedniej instalacji się pojawiają.
- [ ] **G2. Playlista.** Otwórz playlistę: utwory w kolejności ze Spotify, liczba utworów zgodna
      z `.m3u8`. Dotknij trzeciego utworu — gra on, a pasek bieżącego utworu pokazuje tytuł, wykonawcę i okładkę.
      **Losowo** gra w innej kolejności.
- [ ] **G3. Ostatnio odtwarzane.** Zagraj coś z drugiej playlisty; na ekranie Odtwarzacza w
      „Ostatnio odtwarzane” obie playlisty są na początku (najnowsza pierwsza). Po zamknięciu aplikacji
      (usuń ją z ostatnich) i ponownym otwarciu lista jest ta sama, a pasek pokazuje ostatni utwór
      w miejscu, w którym przerwano.
- [ ] **G4. Wyszukiwanie.** Lupa → wpisz fragment tytułu bez polskich znaków (np. `zolw` dla
      „Żółw”) i fragment nazwy wykonawcy: wyniki się pojawiają, dotknięcie gra utwór.
- [ ] **G5. Pełny ekran i kolejka.** Dotknij paska bieżącego utworu: pełny ekran (źródło „Odtwarzanie
      z playlisty …”, przewijanie suwakiem, poprzedni / następny, losowo, powtarzanie). **Kolejka**:
      bieżący utwór i następne; lista nie przeskakuje podczas grania; dotknięcie utworu przeskakuje do niego.
- [ ] **G6. Wygaszony ekran.** Graj, zablokuj telefon na co najmniej 10 minut (bez ładowarki).
      Muzyka gra cały czas; na ekranie blokady jest sterowanie (pauza, następny) z okładką; w
      powiadomieniu też. Jeśli muzyka cichnie — zapisz po ilu minutach i sprawdź ustawienia baterii
      ([SETUP_XIAOMI](SETUP_XIAOMI.pl.md), część 2).
- [ ] **G7. Przerwy.** Podczas grania zadzwoń na telefon (albo włącz nawigację z komunikatem
      głosowym): muzyka pauzuje / przycisza się i wraca po rozmowie.
- [ ] **G8. Słuchawki.** Podłącz słuchawki przewodowe / USB‑C (jeśli są): dźwięk w słuchawkach; ikona
      wyjścia na pasku robi się pomarańczowa, na pełnym ekranie nazwa słuchawek. Wyjmij słuchawki:
      muzyka **pauzuje** (nie gra nagle z głośnika), ikona wraca do „Głośnik”. Przycisk play/pauza
      na słuchawkach (jeśli jest) działa.
- [ ] **G9. Bluetooth.** Połącz słuchawki BT podczas grania: dźwięk w słuchawkach, ikona pomarańczowa,
      na pełnym ekranie nazwa słuchawek. Rozłącz BT: muzyka pauzuje, ikona wraca do „Głośnik”.
- [ ] **G10. Wybór wyjścia.** Ze słuchawkami BT połączonymi dotknij ikony wyjścia na pasku: otwiera
      się systemowe okno wyboru wyjścia (nie pełny ekran). Wybierz **ten telefon** — dźwięk z głośnika,
      ikona szara „Głośnik”; wybierz słuchawki — dźwięk wraca do nich. To samo z pełnego ekranu.
- [ ] **G11. Android Auto — widoczność.** Po włączeniu „Nieznanych źródeł” ([SETUP_XIAOMI](SETUP_XIAOMI.pl.md),
      część 4.4) podłącz auto: **MusicSync** jest w launcherze Android Auto z ikoną aplikacji.
- [ ] **G12. Android Auto — odtwarzanie.** W aucie: „Ostatnio odtwarzane”, „Playlisty” → playlista
      → utwór gra od wybranego; poprzedni / następny i pauza z kierownicy lub ekranu auta; tytuł,
      wykonawca i okładka na ekranie auta; wyszukiwanie (głosem albo z klawiatury na postoju) znajduje utwór.
      Działa bez zasięgu (tryb samolotowy wyłącza też Bluetooth/Wi-Fi auta — wtedy wystarczy, że
      utwory grają bez danych mobilnych). Po odłączeniu auta telefon nie gra dalej z głośnika.

### H. Aktualizacje aplikacji (z GitHub Releases)

Potrzebne: telefon i PC na poprzednim wydaniu oraz nowsze wydanie opublikowane na GitHubie
(tag `vX.Y.Z` uruchamia workflow wydania, który publikuje instalator, APK i `SHA256SUMS.txt`).
Aplikacja na PC sprawdza aktualizacje od wersji 1.3.0; żeby przetestować aktualizację PC, zainstaluj
najpierw instalator 1.3.0 i poczekaj na kolejne wydanie. Aplikacja na telefonie sprawdza od wersji 1.2.0.
Wyniki wpisz w tabelę H w części 6 (punkty H1–H5).

- [ ] **H1. Aktualizacja telefonu.** Telefon na starszej wersji: Ustawienia → **Aktualizacja aplikacji** →
      **Sprawdź aktualizacje**: pojawia się „Pobierz i zainstaluj X.Y.Z”. Dotknij: widać postęp pobierania,
      potem systemowe okno instalacji Androida (jeśli prosi, zezwól raz na instalowanie z MusicSync).
      Po instalacji: Ustawienia pokazują „Zainstalowana wersja: X.Y.Z”; adres PC, klucz, playlisty
      i biblioteka bez zmian.
- [ ] **H2. Aktualizacja PC — oferta.** Aplikacja na PC na starszej wersji (zaraz po starcie albo zasobnik →
      **Konfiguracja…** → **Aktualizacje** → **Sprawdź aktualizacje**): dymek „Dostępny MusicSync
      Server X.Y.Z”, pozycja menu **Aktualizuj do X.Y.Z** i przycisk **Zainstaluj aktualizację X.Y.Z** w oknie
      konfiguracji.
- [ ] **H3. Aktualizacja PC — instalacja.** Kliknij **Aktualizuj do X.Y.Z** (albo dymek): Windows prosi
      o uprawnienia administratora (UAC) — potwierdź. Ikona w zasobniku znika, instalator działa bez okien,
      a po chwili aplikacja startuje ponownie z dymkiem „Działa teraz wersja X.Y.Z”. Okno konfiguracji
      pokazuje ten sam port i klucz; telefon nadal się łączy (Ustawienia → **Testuj połączenie**). Wybór
      autostartu w menu zasobnika bez zmian.
- [ ] **H4. Odrzucony UAC.** Powtórz H3 przy otwartej ofercie (albo na innym PC) i wybierz **Nie** w oknie
      UAC: nic się nie instaluje, aplikacja działa dalej i pokazuje „Aktualizację anulowano w oknie uprawnień administratora.”.
- [ ] **H5. Brak sieci.** Wyłącz Wi-Fi / odłącz kabel sieciowy i sprawdź aktualizacje na obu urządzeniach:
      telefon pokazuje „Nie udało się sprawdzić aktualizacji: brak połączenia z GitHub.”, PC pokazuje
      „Brak połączenia z GitHubem: …”, oba w języku systemu. Bez awarii; po włączeniu sieci sprawdzanie
      znowu działa.

### I. Instalacja od zera na PC i połączenie telefonu bez konsoli

Ten test przechodzi ścieżkę „Instalacja w 5 minut” z README tak, jak zrobiłaby to osoba
nietechniczna: bez konsoli i bez skryptów. Wyniki wpisz w tabelę I w części 6 (punkty I1–I7).

- [ ] **I1. Pobranie.** Z GitHub Releases pobierz `MusicSync-Server-Setup.exe` na PC
      i `MusicSync.apk` na telefon.
- [ ] **I2. Instalacja na PC i SmartScreen.** Uruchom instalator. Jeśli pojawi się SmartScreen („System
      Windows ochronił ten komputer”), wystarczy **Więcej informacji** → sprawdzenie nazwy pliku →
      **Uruchom mimo to**; potwierdź UAC; autostart jest domyślnie zaznaczony, instalacja kończy się bez błędu.
- [ ] **I3. Okno konfiguracji i narzędzia bez konsoli.** Po instalacji otwiera się okno konfiguracji (bez
      czarnego okna konsoli), w zasobniku jest ikona **MusicSync Server**, klucz dostępu jest wygenerowany,
      lista adresów dla telefonu pokazuje adres w sieci lokalnej, a spotDL, yt-dlp i FFmpeg pobierają się
      same do `%LOCALAPPDATA%\MusicSync\tools` (na końcu stan „gotowy”).
- [ ] **I4. Restart PC.** Uruchom komputer ponownie. Po zalogowaniu do Windows serwer startuje sam
      w zasobniku (bez okna konsoli) i odpowiada telefonowi.
- [ ] **I5. APK i Znajdź komputer.** Zainstaluj APK na telefonie w tej samej sieci Wi-Fi, Ustawienia →
      **Znajdź komputer w sieci**, dotknij znalezionego komputera: adres wpisuje się sam.
- [ ] **I6. Klucz i Testuj połączenie.** Zeskanuj kod QR z okna konfiguracji (albo przepisz klucz),
      **Zapisz** → **Testuj połączenie**: połączenie z serwerem działa, spotDL jest dostępny.
- [ ] **I7. Playlista bez konsoli.** W Spotify udostępnij krótką playlistę → **MusicSync**. Utwory
      pobierają się do `Music/MusicSync/All` z plikiem `.m3u8`, a wbudowany odtwarzacz je odtwarza.

### J. Serwer domowy w Dockerze i dwa telefony

Ten test przechodzi [HOME_SERVER.pl.md](HOME_SERVER.pl.md) na stale włączonym komputerze z Dockerem i dwóch
telefonach (J1–J8). Wyniki wpisz w tabelę J w części 6.

- [ ] **J1. Start.** `docker compose -f deploy/docker/docker-compose.yml up -d --build` kończy się bez
      błędu, a `docker compose -f deploy/docker/docker-compose.yml ps` pokazuje `healthy`.
- [ ] **J2. Hasło właściciela.** Kod konfiguracji z dziennika otwiera **Ustaw hasło właściciela** pod
      `http://<adres komputera>:5222/admin`; po **Ustaw hasło** strona pokazuje **Sparowane telefony**,
      **Stan serwera** i **Ustawienia**. **Stan serwera** wymienia spotDL, yt-dlp i FFmpeg.
- [ ] **J3. Dwa telefony.** Dodaj telefon 1 i telefon 2 w **Sparowane telefony**; każdy skanuje swój kod QR
      (**Ustawienia** → **Skanuj kod QR**), a **Testuj połączenie** przechodzi na obu.
- [ ] **J4. Pobieranie na obu.** Każdy telefon udostępnia krótką playlistę → **MusicSync**; utwory trafiają
      na oba telefony i grają we wbudowanym odtwarzaczu.
- [ ] **J5. Usunięcie jednego.** **Usuń** telefon 2: jego **Testuj połączenie** od razu kończy się błędem,
      telefon 1 działa dalej. Dodaj telefon 2 ponownie z nowym kodem QR: znowu działa.
- [ ] **J6. Restart i aktualizacja.** Ponownie `docker compose -f deploy/docker/docker-compose.yml up -d --build`
      (albo restart komputera): oba telefony działają bez parowania, hasło dalej loguje.
- [ ] **J7. Kopia i przywrócenie.** Zrób kopię z części 7 przewodnika, usuń wolumen
      (`docker compose -f deploy/docker/docker-compose.yml down -v`), uruchom ponownie i przywróć kopię: oba
      telefony i hasło działają.
- [ ] **J8. Zapomniane hasło.** Reset z części 9 przewodnika wypisuje nowy kod konfiguracji; można ustawić
      nowe hasło, a oba telefony działają dalej.

## 6. Wyniki testu

Wypełnij po teście; zachowaj nagłówek i dopisuj własne wiersze poniżej przykładowego. W `Uwagi` wpisz numer punktu, który nie zadziałał, i treść błędu.

| Data | Telefon / system | Sieć | Auto / Android Auto | Odtwarzacz | Wynik | Uwagi |
|------|------------------|------|---------------------|------------|-------|-------|
| *(przykład)* 2026-01-15 | Przykładowy telefon, Android 14 | LAN (`192.0.2.x`) | przewodowo | VLC | OK | Wszystkie punkty A–E przeszły offline i online |
|      |                  | LAN  |                     | VLC        |       |       |
|      |                  | Tailscale |                | VLC        |       |       |
|      |                  | LAN  |                     | Auxio      |       |       |

### Wyniki F — aktualizacja playlist

Jeden wiersz na punkt i odtwarzacz. `Wynik`: OK / błąd / nie testowano. W `Po aktualizacji` (F8) wpisz: sam / po odświeżeniu.

| Data | Telefon / system | Odtwarzacz (wersja) | Punkt | Wynik | Po aktualizacji | Android Auto | Uwagi |
|------|------------------|---------------------|-------|-------|-----------------|--------------|-------|
| *(przykład)* 2026-01-15 | Przykładowy telefon, Android 14 | VLC 3.5 | F1 nowa playlista | OK | — | — | Przykładowa playlista (3 utwory) zapisana do `All/` i `Przykładowa playlista.m3u8` |
| 2026-12-14 | Telefon, HyperOS | wbudowany odtwarzacz 1.3.1 | F10 automatyczna aktualizacja | OK | sam | — | Właściciel potwierdza, że automatyczna aktualizacja działa |
| 2026-12-14 | Telefon, HyperOS | wbudowany odtwarzacz 1.3.1 | F11 wyłączenie | OK | — | — | Właściciel potwierdza, że działa |
|      |                  |                     |       |       |                 |              |       |

### Wyniki G — wbudowany odtwarzacz i Android Auto

Jeden wiersz na punkt. `Wynik`: OK / błąd / nie testowano (z powodem). Błąd zgłoś jako GitHub issue i wpisz link w `Uwagi`.

| Data | Telefon / system | Wersja aplikacji | Punkt | Wynik | Wyjście / auto | Uwagi |
|------|------------------|------------------|-------|-------|----------------|-------|
| *(przykład)* 2026-01-15 | Przykładowy telefon, Android 14 | 1.0.0 | G1 start na Odtwarzaczu | OK | głośnik | Wyświetla Przykładową playlistę z okładką |
|      |                  |                  |       |       |                |       |

### Wyniki H — aktualizacje aplikacji

Jeden wiersz na punkt i urządzenie. `Wynik`: OK / błąd / nie testowano (z powodem).

| Data | Urządzenie / system | Z wersji | Do wersji | Punkt | Wynik | Uwagi |
|------|---------------------|----------|-----------|-------|-------|-------|
| *(przykład)* 2026-01-15 | Przykładowy telefon, Android 14 | 1.2.0 | 1.3.0 | H1 aktualizacja telefonu | OK | Ustawienia i playlisty bez zmian |
| 2026-12-14 | Telefon, HyperOS | 1.1.0 | 1.3.1 | H1 aktualizacja telefonu | błąd | Pobrano i sprawdzono, potem Android „Nie zainstalowano aplikacji”. Prawdopodobna przyczyna: zainstalowana aplikacja podpisana innym kluczem (kompilacja lokalna). |
| 2026-12-14 | Telefon, HyperOS | 1.3.x (APK z GitHuba) | 1.3.1 | H1 aktualizacja telefonu | OK | Po ponownej instalacji z APK z GitHuba aktualizacja z aplikacji się instaluje |
| 2026-12-14 | PC, Windows 11 | 1.3.0 | 1.3.1 | H2 oferta na PC | OK | |
| 2026-12-14 | PC, Windows 11 | 1.3.0 | 1.3.1 | H3 instalacja na PC | OK | Zaktualizowano, działa 1.3.1 |
| 2026-12-14 | PC, Windows 11 | — | — | H4 odrzucony UAC | nie testowano | PC ma już najnowszą wersję; pokryte testami automatycznymi i próbą ręczną z lokalnym serwerem wydań |
| 2026-12-14 | Telefon + PC | 1.3.1 | — | H5 brak sieci | OK | Czytelny komunikat po polsku na obu, po włączeniu sieci działa |

### Wyniki języków — angielski i polski

Telefon z przełączonym językiem systemu, aplikacja w zasobniku i instalator (`/LANG=english` dla angielskiego). `Wynik`: OK / błąd / nie testowano.

| Data | Urządzenie / system | Wersja aplikacji | Język | Wynik | Uwagi |
|------|---------------------|------------------|-------|-------|-------|
| 2026-12-14 | Telefon, HyperOS | 1.3.1 | angielski i polski | OK | Zakładki, powiadomienia i Android Auto; brak nieprzetłumaczonych lub uciętych tekstów |
| 2026-12-14 | PC, Windows 11 | 1.3.1 | angielski i polski | OK | Aplikacja w zasobniku i instalator; brak nieprzetłumaczonych lub uciętych tekstów |

### Wyniki I — instalacja od zera i połączenie telefonu

Jeden wiersz na punkt. `Wynik`: OK / błąd / nie testowano (z powodem).

| Data | PC / telefon | Wydanie | Punkt | Wynik | Uwagi |
|------|--------------|---------|-------|-------|-------|
| 2026-12-14 | PC, Windows 11 / telefon, HyperOS | 1.3.0–1.3.1 | I1–I3 pobranie, instalacja, konfiguracja i narzędzia | OK | Czysta konfiguracja: serwer czekał na klucz, po zapisaniu klucza w oknie narzędzia pobrały się same |
| 2026-12-14 | PC, Windows 11 | 1.3.1 | I4 restart i autostart | nie testowano | Właściciel tego nie zgłosił |
| 2026-12-14 | telefon, HyperOS | 1.3.1 | I5–I7 APK, połączenie, playlista | OK | Telefon się połączył, pobrała się playlista z 49 utworami |

### Wyniki J — serwer domowy i dwa telefony

Jeden wiersz na punkt. `Wynik`: OK / błąd / nie testowano (z powodem).

| Data | Komputer / telefony | Wydanie | Punkt | Wynik | Uwagi |
|------|---------------------|---------|-------|-------|-------|
|      |                     |         | J1–J2 start i hasło właściciela | | |
|      |                     |         | J3–J5 dwa telefony, pobieranie, usunięcie | | |
|      |                     |         | J6–J8 aktualizacja, kopia, reset hasła | | |

## 7. Rozwiązywanie problemów

| Objaw | Sprawdź |
|-------|---------|
| „Brak połączenia z serwerem PC” w LAN | `Server:Port` ustawione; IP z `ipconfig`; firewall (część 2); Wi-Fi w profilu Prywatnym; telefon w tej samej sieci. |
| Działa LAN, nie działa Tailscale | Tailscale aktywny na obu urządzeniach, to samo konto; profil adaptera Tailscale (część 2); `tailscale ip -4` zgodne z adresem w Ustawieniach. |
| 401 / „klucz nieprawidłowy” | Klucz z `Server:ApiKey` w `appsettings.Local.json` (bez spacji); zapisany w Ustawieniach. |
| `spotDlAvailable: false` | Brak `spotdl`, `yt-dlp` lub FFmpeg na PC; „Aktualizuj narzędzia na PC” w Ustawieniach albo README serwera. |
| Telefon przerywa transfer w tle | Autostart i bateria „Bez ograniczeń” (część 4); zgoda na powiadomienia (bez niej Android 13+ ukrywa powiadomienie usługi). Przerwane pobieranie jest ponawiane od miejsca przerwania. |
| Telefon nie łączy się, choć reguła istnieje | `Get-NetConnectionProfile`: Wi-Fi w profilu `Public` — ustaw `Private` (część 2). |
| Android Auto nie pokazuje MusicSync | „Nieznane źródła” w ustawieniach programisty Android Auto i MusicSync zaznaczony w „Dostosuj menu aplikacji” ([SETUP_XIAOMI](SETUP_XIAOMI.pl.md), część 4.4); potem wymuś zatrzymanie Android Auto i podłącz auto ponownie. |
| Wbudowany odtwarzacz cichnie przy wygaszonym ekranie | Autostart i bateria „Bez ograniczeń”, powiadomienia włączone ([SETUP_XIAOMI](SETUP_XIAOMI.pl.md), część 2). |
| Odtwarzacz nie pokazuje utworów z poprzedniej instalacji | Zgoda na dostęp do muzyki (baner na zakładce **Odtwarzacz** albo uprawnienie „Muzyka i dźwięk”). |
| Android Auto nie pokazuje zewnętrznego odtwarzacza | Odtwarzacz musi wspierać AA (VLC/Auxio/Musicolet); zainstaluj i uruchom go raz na telefonie; w AA wybierz ikonę odtwarzacza. |
| Odtwarzacz nie widzi plików | Dodaj folder `Music/MusicSync` do biblioteki odtwarzacza i odśwież skan. |
| „Aktualizuj playlisty” kończy się błędem jednej playlisty | Playlista prywatna albo generowana dla konta (Daily Mix) — PC jej nie odczyta (`502`); ustaw ją jako publiczną. Pozostałe playlisty aktualizują się mimo to. |
| Playlista w odtwarzaczu ma stary skład | Odśwież bibliotekę odtwarzacza; w Musicolet otwórz plik ponownie przez Playlisty → Zewnętrzne listy odtwarzania (kopia z „Dodaj do listy odtwarzania Musicoleta” nie śledzi zmian) ([SETUP_XIAOMI](SETUP_XIAOMI.pl.md), część 4.3). |
| W `All` jest utwór, którego nie ma na żadnej playliście | Zamierzone: usunięte w Spotify utwory zostają na telefonie; licznik „Utwory spoza playlist” na zakładce **Dodaj playlistę**. |

## 8. Znane ograniczenia (MVP)

- Transfer w tle trzyma usługa pierwszoplanowa, ale HyperOS może ją mimo to ubić bez
  Autostartu i baterii „Bez ograniczeń” (część 4).
- Plik jest ponawiany do 5 razy (wznowienie przez `Range`); plik, który mimo to się nie
  pobierze, zostaje na PC, a serwer sprząta go sam po 24 h (`JobCleanup`).
- HTTP bez TLS: klucz jawnie w LAN; Tailscale szyfruje. Nie przekierowuj portu `5222` na routerze.
- Zewnętrzny odtwarzacz w Android Auto pokazuje to, co sam zgłosi jako swoją bibliotekę — folder
  trzeba dodać w odtwarzaczu. Wbudowany odtwarzacz MusicSync widzi bibliotekę od razu, ale w aucie
  pojawia się dopiero po włączeniu „Nieznanych źródeł” w Android Auto (aplikacja spoza Sklepu Play).
