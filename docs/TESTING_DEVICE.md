# Test na telefonie i w Android Auto

Ten dokument opisuje jednorazową konfigurację sieci (Windows Firewall, opcjonalnie Tailscale)
oraz checklistę testu na fizycznym telefonie Xiaomi i w samochodzie z Android Auto. Checklistę
wykonuje właściciel; wyniki wpisuje do tabeli na końcu.

Cel: telefon w domowym Wi-Fi (lub przez Tailscale poza domem) łączy się z serwerem MusicSync na
PC, pobiera playlistę do `Music/MusicSync`, a pliki grają offline w VLC / Auxio / Musicolet —
także na ekranie Android Auto.

## 1. Wymagania

- Windows 10/11 z uruchomionym serwerem `MusicSync.PcServer` i ustawionym `Server:Port`
  w `src/MusicSync.PcServer/appsettings.Local.json` (przykład w README serwera: `5222`).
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
- [ ] Folder: np. `Test AA` (puste = `Music/MusicSync`).
- [ ] Telefon pokazuje fazy: „PC pobiera”, potem „Przesyłanie na telefon”, „Gotowe”.
- [ ] PC: w logu serwera widać postęp spotDL; `spotDlAvailable` było `true`.
- [ ] Telefon: pliki są w `Music/MusicSync/Test AA` (menedżer plików lub biblioteka odtwarzacza),
      z tytułem i wykonawcą.
- [ ] Ekran nie gaśnie w trakcie transferu (KeepScreenOn; aplikacja musi być otwarta — MVP).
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

## 6. Wyniki testu

Wypełnij po teście; nie usuwaj wierszy — dopisuj nowe. W `Uwagi` wpisz numer punktu, który
nie zadziałał, i treść błędu.

| Data | Telefon / HyperOS | Sieć | Auto / Android Auto | Odtwarzacz | Wynik | Uwagi |
|------|-------------------|------|---------------------|------------|-------|-------|
|      |                   | LAN  |                     | VLC        |       |       |
|      |                   | Tailscale |                | VLC        |       |       |
|      |                   | LAN  |                     | Auxio      |       |       |

## 7. Rozwiązywanie problemów

| Objaw | Sprawdź |
|-------|---------|
| „Brak połączenia z serwerem PC” w LAN | `Server:Port` ustawione; IP z `ipconfig`; firewall (część 2); Wi-Fi w profilu Prywatnym; telefon w tej samej sieci. |
| Działa LAN, nie działa Tailscale | Tailscale aktywny na obu urządzeniach, to samo konto; profil adaptera Tailscale (część 2); `tailscale ip -4` zgodne z adresem w Ustawieniach. |
| 401 / „klucz nieprawidłowy” | Klucz z `Server:ApiKey` w `appsettings.Local.json` (bez spacji); zapisany w Ustawieniach. |
| `spotDlAvailable: false` | Brak `spotdl`, `yt-dlp` lub FFmpeg na PC; „Aktualizuj narzędzia na PC” w Ustawieniach albo README serwera. |
| Telefon przerywa transfer w tle | Autostart i bateria „Bez ograniczeń” (część 4); na razie trzymaj aplikację otwartą (brak ForegroundService — MS-16). |
| Android Auto nie pokazuje odtwarzacza | Odtwarzacz musi wspierać AA (VLC/Auxio/Musicolet); zainstaluj i uruchom go raz na telefonie; w AA wybierz ikonę odtwarzacza. |
| Odtwarzacz nie widzi plików | Dodaj folder `Music/MusicSync` do biblioteki odtwarzacza i odśwież skan. |

## 8. Znane ograniczenia (MVP)

- Aplikacja musi być otwarta w trakcie transferu — brak ForegroundService (MS-16); ekran nie
  gaśnie tylko wtedy, gdy są aktywne zadania.
- Brak automatycznego ponawiania nieudanych plików (MS-15).
- HTTP bez TLS: klucz jawnie w LAN; Tailscale szyfruje. Nie przekierowuj portu `5222` na routerze.
- Android Auto pokazuje to, co odtwarzacz zgłosi jako swoją bibliotekę — folder trzeba dodać
  w odtwarzaczu.
