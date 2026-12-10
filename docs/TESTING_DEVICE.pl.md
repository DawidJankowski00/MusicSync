# Test na telefonie i w Android Auto

[English](TESTING_DEVICE.md) | **Polski**

Ten dokument opisuje jednorazową konfigurację sieci (Windows Firewall, opcjonalnie Tailscale)
oraz checklistę testu na fizycznym telefonie Xiaomi i w samochodzie z Android Auto. Checklistę
wykonuje właściciel; wyniki wpisuje do tabeli na końcu.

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

- [ ] Zainstalowana aplikacja MusicSync (APK) i odtwarzacz: VLC / Auxio / Musicolet.
      APK do testu zbudujesz w repo: `dotnet build src/MusicSync.AndroidApp -f net10.0-android -c Debug -p:EmbedAssembliesIntoApk=true`
      (plik `*-Signed.apk` w `src/MusicSync.AndroidApp/bin/Debug/net10.0-android/`).
- [ ] Autostart: Ustawienia → Aplikacje → MusicSync → Autostart (HyperOS/MIUI).
- [ ] Bateria: Ustawienia → Aplikacje → MusicSync → Oszczędzanie baterii → **Bez ograniczeń**.
- [ ] Android Auto zainstalowane i skonfigurowane (telefon + auto).
- [ ] Telefon i PC w tym samym Wi-Fi (test LAN) albo oba w tailnecie (test poza domem).

## 5. Checklista testu (wykonuje właściciel)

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

### C. Pobranie playlisty

- [ ] Telefon: udostępnij playlistę ze Spotify do MusicSync (Share) albo wklej link i wybierz
      **Pobierz na telefon**.
- [ ] Folder: np. `Test AA` (puste = `Music/MusicSync/Playlista`).
- [ ] Telefon pokazuje fazy: „PC pobiera”, potem „Przesyłanie na telefon”, „Gotowe”.
- [ ] PC: w logu serwera widać postęp spotDL; `spotDlAvailable` było `true`.
- [ ] Telefon: pliki są w `Music/MusicSync/Test AA` (menedżer plików lub biblioteka odtwarzacza),
      z tytułem i wykonawcą.
- [ ] Przy aktywnych zadaniach widać powiadomienie o postępie (ForegroundService, MS-16); po
      zgaszeniu ekranu lub przejściu do innej aplikacji transfer trwa dalej.
- [ ] Drugie zlecenie tej samej playlisty: „Zapisano 0, już było N (z N)” (deduplikacja).

### D. Odtwarzacz offline (bez sieci)

- [ ] Tryb samolotowy (albo Wi-Fi i dane wyłączone).
- [ ] VLC: Biblioteka → dodaj folder `Music/MusicSync` (lub `Music`), znajdź playlistę, odtwórz.
- [ ] Auxio / Musicolet: przeskanuj bibliotekę, wybierz `Music/MusicSync/Test AA`, odtwórz.
- [ ] Działa: tytuł, wykonawca, okładka (jeśli jest), następny/poprzedni utwór.

### E. Android Auto (w samochodzie)

- [ ] Podłącz telefon do auta (USB lub bezprzewodowo); Android Auto startuje.
- [ ] W Android Auto otwórz VLC / Auxio / Musicolet (ikona odtwarzacza w launcherze AA).
- [ ] Wybierz playlistę z `Music/MusicSync/Test AA` i odtwórz.
- [ ] Działa: dźwięk, pauza, następny/poprzedni, tytuł na ekranie auta.
- [ ] Działa bez zasięgu (jeśli auto/AA wymaga internetu do nawigacji, opisz to w uwagach).
- [ ] Jeśli odtwarzacz nie widzi folderu: dodaj go do biblioteki **przed** podłączeniem do auta.

### F. Aktualizacja playlist (biblioteka `All` + `.m3u8`)

Potrzebne: dwie **Twoje** playlisty w Spotify (do edycji), np. `Test A` (3–4 utwory) i `Test B`
(2–3 utwory), gdzie **jeden utwór jest na obu** (np. utwór X). Playlisty publiczne albo
„udostępnione linkiem” — prywatnej PC nie odczyta (`502`). Wyniki zapisz w tabeli F
w części 6 (numery F1–F11).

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
      com.musicsync.app <id>` — id zadania z `adb shell dumpsys jobscheduler | findstr musicsync`;
      jeśli zadanie jeszcze nie jest należne, WorkManager je pominie — wtedy zostaje czekanie.
- [ ] **F11. Wyłączenie.** Wyłącz włącznik: komunikat „Automatyczna aktualizacja wyłączona…”;
      po zmianie w Spotify przez dobę nie ma powiadomienia. Włącz z powrotem.
- [ ] Sprzątanie (opcjonalnie): aplikacja nie ma jeszcze przycisku usunięcia playlisty z listy.
      Żeby zacząć od zera: Ustawienia telefonu → Aplikacje → MusicSync → Pamięć → **Wyczyść dane**
      (kasuje też adres PC i klucz), potem usuń `Test A.m3u8`, `Test B.m3u8` i pliki testowe z `All`
      menedżerem plików. Bez tego playlisty testowe po prostu zostają na liście.

### G. Wbudowany odtwarzacz, wyjście dźwięku i Android Auto

Potrzebne: na telefonie co najmniej dwie playlisty MusicSync (np. z części F), słuchawki
przewodowe lub USB‑C (jeśli są), słuchawki Bluetooth i auto z Android Auto. Instalacja nowej wersji
**z zachowaniem danych** (z PC, telefon w trybie debugowania USB):
`adb install -r <ścieżka>\com.musicsync.app-Signed.apk` (APK zbudowany jak w części 4; ten sam klucz
co poprzednia wersja). Wyniki zapisz w tabeli G w części 6 (numery G1–G12).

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

## 6. Wyniki testu

Wypełnij po teście; nie usuwaj wierszy — dopisuj nowe. W `Uwagi` wpisz numer punktu, który
nie zadziałał, i treść błędu.

| Data | Telefon / HyperOS | Sieć | Auto / Android Auto | Odtwarzacz | Wynik | Uwagi |
|------|-------------------|------|---------------------|------------|-------|-------|
| 2026-12-02 | POCO X8 Pro Max, HyperOS 3 (Android 16) | LAN (Wi-Fi 192.168.1.x) | nie testowano | `musicplayer.playmusic.audioplayer` | OK: A, C, D | A: „Testuj połączenie” OK; `/api/health` z telefonu (nc przez adb) → 200, `spotDlAvailable: true`. Ruch przeszedł przez regułę „Zezwól” utworzoną przez Windows dla ścieżki exe (Wi-Fi PC w profilu **Publicznym**), nie przez regułę skryptu (profil Prywatny) — patrz część 2. C: playlista 3 utworów → `Music/MusicSync/tmp1`, w MediaStore poprawne tytuł/wykonawca/album/długość; katalog zadania na PC usunięty po przesłaniu; drugie zlecenie bez duplikatów (nadal 3 pliki). D: odtwarzanie w trybie samolotowym OK, okładka widoczna. |
|      |                   | LAN  |                     | VLC        |       |       |
|      |                   | Tailscale |                | VLC        |       |       |
|      |                   | LAN  |                     | Auxio      |       |       |

### Wyniki F — aktualizacja playlist

Jeden wiersz na punkt i odtwarzacz. `Wynik`: OK / błąd / nie testowano. W `Po aktualizacji`
(F8) wpisz: sam / po odświeżeniu / po ponownym imporcie.

| Data | Telefon / HyperOS | Odtwarzacz (wersja) | Punkt | Wynik | Po aktualizacji | Android Auto | Uwagi |
|------|-------------------|---------------------|-------|-------|-----------------|--------------|-------|
| 2026-12-05 | POCO X8 Pro Max, HyperOS 3 (Android 16), LAN | — | migracja | OK | — | — | Pierwsze uruchomienie nowej wersji: 3 pliki z `tmp1` przeniesione do `All` (te same rozmiary), `tmp1.m3u8` ze ścieżkami `All/…`, komunikat „Przeniesiono … 3 utworów, playlist .m3u8: 1, usuniętych duplikatów: 0”. Pusty folder `tmp1` zostaje. |
| 2026-12-05 | POCO X8 Pro Max, HyperOS 3 (Android 16), LAN | — | F1 nowa playlista | OK | — | — | „Moja playlista nr 1” (3 utwory, te same co `tmp1`) udostępniona do MusicSync: zastąpiła wpis `tmp1` (`tmp1.m3u8` usunięty), 0 pobrań (pliki w `All` z datą 02.12), `.m3u8` w kolejności Spotify, `#EXTM3U` + `All/…`. Ekran pokazuje „nowe +3”, choć nic nie pobrano (liczy dodane do playlisty). |
| 2026-12-05 | POCO X8 Pro Max, HyperOS 3 (Android 16), LAN | — | F2 utwór w dwóch playlistach | OK | — | — | „Moja playlista nr 2” (5 utworów, wspólny „Call Me Baby”): 4 nowe pliki, wspólny utwór bez drugiej kopii; oba `.m3u8` wskazują `All/pinkinthecup - Call Me Baby - Luxons Remix.mp3`. „Zaktualizowano 1/1 playlist: nowych plików 4, usuniętych z playlist 0.” |
| 2026-12-05 | POCO X8 Pro Max | Poweramp | F3 odtwarzanie | nie testowano | — | — | Poweramp nie jest zainstalowany. |
| 2026-12-05 | POCO X8 Pro Max | VLC | F3 odtwarzanie | nie testowano | — | — | VLC nie jest zainstalowany. |
| 2026-12-05 | POCO X8 Pro Max | Musicolet 6.14.1 | F3 odtwarzanie | OK | — | nie testowano | Playlisty → **Zewnętrzne listy odtwarzania** → systemowy wybór pliku w `Music/MusicSync` → `Moja playlista nr 1.m3u8`: „znaleziono zbiór 3 … utworów z Twojej fonoteki”, **Odtwarzaj** → kolejka 1/3 w kolejności Spotify, okładki i tagi OK. Bez importu. Nie sprawdzono offline (Wi-Fi włączone) ani `nr 2` w Musicolet. |
| 2026-12-05 | POCO X8 Pro Max, HyperOS 3 (Android 16), LAN | — | F4 dodanie w Spotify | OK | — | — | Dodany „ORZ3U – Leele” do nr 1, **Aktualizuj playlisty**: 1 nowy plik w `All`, dopisany na końcu `Moja playlista nr 1.m3u8`; `nr 2.m3u8` bez zmian (data 12:59). Bez awarii (build z MS-34). |
| 2026-12-05 | POCO X8 Pro Max | — | F5 usunięcie w Spotify | nie testowano | — | — | Właściciel zakończył test po F4 (decyzja 2026-12-05). Pokryte testami jednostkowymi `PlaylistDiff` / `PlaylistUpdateService`. |
| 2026-12-05 | POCO X8 Pro Max | — | F6 usunięcie utworu wspólnego | nie testowano | — | — | Jak F5. |
| 2026-12-05 | POCO X8 Pro Max | — | F7 bez zmian | nie testowano | — | — | Jak F5; ścieżka „bez zmian” sprawdzona na emulatorze w przeglądzie MS-34 (10× przycisk, bez awarii). |
| 2026-12-05 | POCO X8 Pro Max | Musicolet 6.14.1 | F8 / F9 po aktualizacji | nie testowano | nie testowano | nie testowano | Jak F5; Android Auto wymaga samochodu. |
| 2026-12-05 | POCO X8 Pro Max | — | F10 automatyczna aktualizacja | nie testowano | — | — | Jak F5; zadanie WorkManager sprawdzone na emulatorze (MS-29, MS-34). |
| 2026-12-05 | POCO X8 Pro Max | — | F11 wyłączenie | nie testowano | — | — | Jak F5; sprawdzone na emulatorze (MS-29, scenariusz D). |

### Wyniki G — wbudowany odtwarzacz i Android Auto

Jeden wiersz na punkt. `Wynik`: OK / błąd / nie testowano (z powodem). Błąd zgłoś jako osobne
zadanie i wpisz jego numer w `Uwagi`.

| Data | Telefon / HyperOS | Wersja aplikacji | Punkt | Wynik | Wyjście / auto | Uwagi |
|------|-------------------|------------------|-------|-------|----------------|-------|
| 2026-12-07 | POCO X8 Pro Max, HyperOS 4.0 (Android 17) | 6 (main `05d045e`, `adb install -r`) | instalacja | OK | — | Instalacja z zachowaniem danych: wersja 1 → 6, `library-index.json` przed i po identyczny (SHA-256 `8353c323…`). |
| 2026-12-07 | POCO X8 Pro Max, HyperOS 4.0 (Android 17) | 6 | G1 start na Odtwarzaczu | OK | głośnik | Start na zakładce **Odtwarzacz**: kafelki „Wszystkie utwory”, nr 1, nr 2 z okładkami; „Twoje playlisty”: nr 1 — 4 utwory, nr 2 — 5 utworów. Bez banera zgody (dostęp do muzyki już przyznany). logcat: 0 × FATAL. Błąd: kafelki obcinają nazwy do jednej linii bez wielokropka („Moja playlista” ×2, „Wszystkie”) → **MS-53**. |
| 2026-12-07 | POCO X8 Pro Max | 6 | G2–G5 playlista, ostatnio odtwarzane, wyszukiwanie, pełny ekran i kolejka | nie testowano | — | Właściciel zakończył test po G1 (decyzja 2026-12-07). Logika pokryta testami jednostkowymi (`PlayerHomeViewModel`, `LibrarySearch`, `NowPlayingViewModel`, `QueueViewModel`); ekrany sprawdzone na emulatorze w przeglądach MS-43 i MS-44. |
| 2026-12-07 | POCO X8 Pro Max | 6 | G6–G7 wygaszony ekran, przerwy | nie testowano | — | Jak G2. Na emulatorze odtwarzanie z powiadomieniem multimedialnym sprawdzone w MS-42. |
| 2026-12-07 | POCO X8 Pro Max | 6 | G8–G10 słuchawki, Bluetooth, wybór wyjścia | nie testowano | — | Jak G2. Na emulatorze (MS-46) tylko głośnik: ikona, nazwa i systemowe okno wyboru wyjścia z paska i pełnego ekranu; przełączenie na słuchawki niesprawdzone na urządzeniu. |
| 2026-12-07 | POCO X8 Pro Max | 6 | G11–G12 Android Auto | nie testowano | nie testowano | Jak G2; wymaga samochodu i włączenia „Nieznanych źródeł”. Drzewo przeglądania sprawdzone tylko testami jednostkowymi `BrowseTree` (MS-45; Desktop Head Unit nie był użyty). |

## 7. Rozwiązywanie problemów

| Objaw | Sprawdź |
|-------|---------|
| „Brak połączenia z serwerem PC” w LAN | `Server:Port` ustawione; IP z `ipconfig`; firewall (część 2); Wi-Fi w profilu Prywatnym; telefon w tej samej sieci. |
| Działa LAN, nie działa Tailscale | Tailscale aktywny na obu urządzeniach, to samo konto; profil adaptera Tailscale (część 2); `tailscale ip -4` zgodne z adresem w Ustawieniach. |
| 401 / „klucz nieprawidłowy” | Klucz z `Server:ApiKey` w `appsettings.Local.json` (bez spacji); zapisany w Ustawieniach. |
| `spotDlAvailable: false` | Brak `spotdl`, `yt-dlp` lub FFmpeg na PC; „Aktualizuj narzędzia na PC” w Ustawieniach albo README serwera. |
| Telefon przerywa transfer w tle | Autostart i bateria „Bez ograniczeń” (część 4); zgoda na powiadomienia (bez niej Android 13+ ukrywa powiadomienie usługi). Przerwane pobieranie jest ponawiane od miejsca przerwania (MS-15). |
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

- Transfer w tle trzyma usługa pierwszoplanowa (MS-16), ale HyperOS może ją mimo to ubić bez
  Autostartu i baterii „Bez ograniczeń” (część 4).
- Plik jest ponawiany do 5 razy (wznowienie przez `Range`, MS-15); plik, który mimo to się nie
  pobierze, zostaje na PC, a serwer sprząta go sam po 24 h (`JobCleanup`).
- HTTP bez TLS: klucz jawnie w LAN; Tailscale szyfruje. Nie przekierowuj portu `5222` na routerze.
- Zewnętrzny odtwarzacz w Android Auto pokazuje to, co sam zgłosi jako swoją bibliotekę — folder
  trzeba dodać w odtwarzaczu. Wbudowany odtwarzacz MusicSync widzi bibliotekę od razu, ale w aucie
  pojawia się dopiero po włączeniu „Nieznanych źródeł” w Android Auto (aplikacja spoza Sklepu Play).
