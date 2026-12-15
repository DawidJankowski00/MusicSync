# Serwer domowy w Dockerze

[English](HOME_SERVER.md) | **Polski**

Ten przewodnik uruchamia serwer MusicSync jako kontener Dockera na stale włączonym komputerze w domu (np.
małym komputerze x86 z Linuksem albo serwerze NAS), dzięki czemu telefony całej rodziny synchronizują się bez
włączonego komputera z Windows. Wszystko ustawia się w przeglądarce: hasło właściciela, sparowane telefony
i ustawienia serwera.

Kontener to **dodatkowa możliwość**. Instalator Windows i aplikacja w zasobniku z
[README](../README.pl.md#instalacja-w-5-minut) działają jak dotąd; dla jednej rodziny używaj jednego albo
drugiego, nie obu naraz na tym samym porcie.

## 1. Co jest potrzebne

- 64-bitowy komputer x86 (`linux/amd64`), który stale pracuje, z Docker Engine i wtyczką Docker Compose
  (`docker compose version` wypisuje wersję). Działa też Docker Desktop na Windows lub macOS, z ograniczeniami
  opisanymi w [części 3.2](#32-docker-desktop-albo-opublikowany-port).
- Około 2 GB wolnego miejsca na obraz oraz miejsce na pobierane pliki.
- Komputer i telefony w **tej samej sieci domowej** (albo w tej samej sieci Tailscale, zob.
  [Poza domem](#8-poza-domem-i-bezpieczeństwo)).
- Wolne porty **5222/TCP** (połączenie telefonów i konfiguracja w przeglądarce) i **5223/UDP** (wyszukiwanie
  serwera przez telefony) na tym komputerze, otwarte w jego zaporze dla sieci lokalnej.
- Aplikacja MusicSync na każdym telefonie (`MusicSync.apk` z GitHub Releases, zob.
  [SETUP_XIAOMI.pl.md](SETUP_XIAOMI.pl.md#1-instalacja-i-uprawnienia-na-telefonie)).

Wszystko, co serwer przechowuje, leży w jednym wolumenie Dockera zamontowanym jako `/data`:

| Ścieżka w `/data` | Co to jest |
|-------------------|------------|
| `appsettings.Local.json` | Ustawienia serwera i klucz serwera, tworzone przy pierwszym starcie |
| `devices.json` | Sparowane telefony i ich klucze |
| `admin.json` | Hasło właściciela do konfiguracji w przeglądarce (skrót z solą) |
| `downloads/` | Pobierania w toku; telefony pobierają pliki stąd |

Pozostałe foldery (`tools`, `.aspnet`, `.config`) tworzy serwer i nie trzeba ich kopiować.

yt-dlp, spotDL i FFmpeg są częścią obrazu. Kontener nie aktualizuje ich sam: nowszy obraz przynosi nowsze
narzędzia (zob. [Aktualizacja](#6-aktualizacja-serwera)).

## 2. Pobranie plików

Pliki Compose są w repozytorium, w `deploy/docker`. Na komputerze domowym:

```sh
git clone https://github.com/DawidJankowski00/MusicSync.git
cd MusicSync
```

Bez `git` pobierz **Source code (zip)** najnowszego wydania z GitHub Releases i rozpakuj go. Wszystkie
polecenia poniżej uruchamiasz w tym folderze `MusicSync`.

## 3. Uruchomienie serwera

### 3.1. Komputer z Linuksem (zalecane)

```sh
docker compose -f deploy/docker/docker-compose.yml up -d --build
```

Pierwsze budowanie trwa kilka minut. Ten plik używa sieci hosta, więc telefony znajdują serwer przyciskiem
**Znajdź komputer w sieci** i łączą się z portem 5222. Sprawdź, czy działa:

```sh
docker compose -f deploy/docker/docker-compose.yml ps
```

Kolumna `STATUS` po około pół minuty pokazuje `healthy`.

### 3.2. Docker Desktop albo opublikowany port

Docker Desktop (Windows, macOS) nie udostępnia telefonom sieci hosta. Użyj drugiego pliku, który publikuje
port 5222:

```sh
docker compose -f deploy/docker/docker-compose.ports.yml up -d --build
```

Gdy port 5222 jest na tym komputerze zajęty (np. przez aplikację MusicSync dla Windows), wybierz inny przez
`MUSICSYNC_HOST_PORT`, tu 5232:

```sh
MUSICSYNC_HOST_PORT=5232 docker compose -f deploy/docker/docker-compose.ports.yml up -d --build
```

W PowerShell najpierw ustaw zmienną: `$env:MUSICSYNC_HOST_PORT = "5232"`, potem uruchom polecenie bez
przedrostka.

Przy opublikowanym porcie **Znajdź komputer w sieci** nie widzi serwera. To nie przeszkadza: kod QR
z konfiguracji w przeglądarce zawiera adres (zob. [część 5](#5-parowanie-telefonów)). We wszystkich
poleceniach poniżej użyj tej samej nazwy pliku (`docker-compose.ports.yml`) zamiast `docker-compose.yml`
i wybranego portu zamiast 5222.

## 4. Pierwsze logowanie z kodem konfiguracji

1. Odczytaj jednorazowy kod konfiguracji z dziennika serwera:

   ```sh
   docker compose -f deploy/docker/docker-compose.yml logs musicsync
   ```

   Szukaj wiersza `The web configuration has no owner password yet. One-time setup code: …`. Jeśli jest ich
   kilka, liczy się ostatni.
2. W przeglądarce na dowolnym urządzeniu w sieci domowej otwórz `http://<adres komputera>:5222/admin`, np.
   `http://192.168.1.20:5222/admin`. Adres komputera to jego adres w sieci lokalnej (`hostname -I` na Linuksie,
   `ipconfig` na Windows), a nie adres kontenera.
3. Na stronie **Ustaw hasło właściciela** wpisz **Kod konfiguracji** i dwa razy hasło o długości co najmniej
   10 znaków, potem **Ustaw hasło**. Jesteś zalogowany.

Strona ma trzy części: **Sparowane telefony**, **Stan serwera** i **Ustawienia**. Pięć błędnych haseł z jednego
urządzenia blokuje logowanie na 15 minut. Hasło chroni tylko tę stronę; telefony mają własne klucze.

## 5. Parowanie telefonów

Każdy telefon dostaje własny klucz, więc jeden telefon można usunąć bez ruszania pozostałych.

1. Otwórz **Sparowane telefony** → **Dodaj telefon**.
2. Wpisz **Nazwę telefonu** (np. `Telefon mamy`) i sprawdź **Adres serwera dla telefonu**. Gdy stronę
   otwarto adresem komputera w sieci lokalnej, jest już wpisany; w przeciwnym razie wpisz go. Musi to być
   adres komputera w sieci lokalnej (albo jego adres Tailscale) z portem, np. `http://192.168.1.20:5222`.
3. **Dodaj i pokaż kod QR**.
4. Na telefonie: MusicSync → **Ustawienia** → **Skanuj kod QR**, skieruj aparat na kod. Adres i klucz wpiszą
   się same; **Zapisz** → **Testuj połączenie**. Bez aparatu wpisz adres i klucz pokazane pod kodem.
5. **Gotowe**. Powtórz dla kolejnego telefonu.

Kod QR i klucz są pokazywane tylko raz. Jeśli zamkniesz stronę, zanim telefon zeskanuje kod, usuń ten telefon
i dodaj go ponownie. Telefon przyjmuje tylko adresy prywatnej sieci domowej albo Tailscale.

Lista pokazuje, kiedy każdy telefon sparowano i kiedy ostatnio się łączył. **Usuń** od razu odłącza telefon
(zgubiony albo przekazany komuś innemu); pozostałe telefony działają dalej.

Pierwsza pozycja na liście (`First phone`) to klucz serwera z `appsettings.Local.json`. Nie jest potrzebny,
gdy każdy telefon parujesz kodem QR. Można zmienić jej nazwę, ale nie można jej usunąć na tej stronie.

## 6. Aktualizacja serwera

Nowa wersja MusicSync albo nowsze yt-dlp i spotDL przychodzą z nowym obrazem. Pobierz nowe pliki i zbuduj
obraz ponownie:

```sh
git pull
docker compose -f deploy/docker/docker-compose.yml up -d --build
```

(Z paczką ZIP zamiast `git pull` rozpakuj nowe wydanie na stary folder.) Kontener jest wymieniany, wolumen
`/data` zostaje: hasło, telefony i ustawienia się nie zmieniają. **Stan serwera** pokazuje wersje narzędzi;
obraz zbudowany ze źródeł pokazuje wersję serwera `0.0.0`, obraz z wydania jego numer. Stare obrazy usuwaj
co jakiś czas poleceniem `docker image prune`.

Wydania publikują też gotowy obraz `ghcr.io/dawidjankowski00/musicsync-server` (dokładne polecenie
`docker pull` jest w opisie wydania). Żeby go użyć zamiast budowania, w swojej kopii pliku Compose usuń blok
`build:` (wiersz `build:` i wiersz `context:` pod nim) i zmień istniejący wiersz `image: musicsync-server` na
`image: ghcr.io/dawidjankowski00/musicsync-server:latest`. Potem aktualizuj poleceniami
`docker compose -f <plik> pull` i `docker compose -f <plik> up -d`.

## 7. Kopia zapasowa i przywracanie

Rób kopię `/data` przed aktualizacją, której nie jesteś pewien, i co jakiś czas. Polecenia kopiują pliki
z kontenera do folderu `musicsync-backup`:

```sh
docker compose -f deploy/docker/docker-compose.yml cp musicsync:/data/appsettings.Local.json musicsync-backup/
docker compose -f deploy/docker/docker-compose.yml cp musicsync:/data/devices.json musicsync-backup/
docker compose -f deploy/docker/docker-compose.yml cp musicsync:/data/admin.json musicsync-backup/
```

Najpierw utwórz folder `musicsync-backup`. `downloads/` nie jest potrzebny: są tam tylko pobierania w toku.
`devices.json` istnieje po sparowaniu pierwszego telefonu, `admin.json` po ustawieniu hasła.

Żeby przywrócić kopię, np. na nowym komputerze: uruchom serwer raz (część 3), skopiuj pliki z powrotem, oddaj
je użytkownikowi serwera i uruchom go ponownie:

```sh
docker compose -f deploy/docker/docker-compose.yml cp musicsync-backup/. musicsync:/data/
docker compose -f deploy/docker/docker-compose.yml exec -u root musicsync sh -c 'chown -R app:app /data && chmod 600 /data/*.json'
docker compose -f deploy/docker/docker-compose.yml restart
```

Telefony łączą się znowu bez parowania. Przeglądarki są wylogowane; zaloguj się starym hasłem. Jeśli adres
komputera się zmienił, zmień adres na każdym telefonie w **Ustawieniach**.

## 8. Poza domem i bezpieczeństwo

Serwer działa przez zwykłe HTTP i jest przeznaczony do sieci domowej. **Nie przekierowuj portu 5222 na
routerze do internetu.** Do dostępu spoza domu zainstaluj Tailscale na komputerze domowym i na telefonach,
a przy dodawaniu telefonu podaj adres Tailscale komputera (`http://100.x.y.z:5222`); zob.
[SETUP_XIAOMI.pl.md](SETUP_XIAOMI.pl.md#3-połączenie-sieciowe-tailscale-i-bezpieczeństwo-klucza-api).

Folder z kopią trzymaj w prywatnym miejscu: `appsettings.Local.json` zawiera klucz serwera, a `devices.json`
klucz każdego sparowanego telefonu. Kto ma te pliki, może synchronizować się z serwerem.

## 9. Zapomniane hasło

Utwórz plik resetu w `/data` i uruchom serwer ponownie:

```sh
docker compose -f deploy/docker/docker-compose.yml exec musicsync touch /data/reset-admin-password
docker compose -f deploy/docker/docker-compose.yml restart
docker compose -f deploy/docker/docker-compose.yml logs musicsync
```

Serwer usuwa plik, wylogowuje wszystkie przeglądarki i wypisuje nowy kod konfiguracji (ostatni w dzienniku);
dalej postępuj jak w [części 4](#4-pierwsze-logowanie-z-kodem-konfiguracji). Telefonów to nie dotyczy.

## 10. Rozwiązywanie problemów

- **Kontener się restartuje albo jest `unhealthy`:** `docker compose -f <plik> logs musicsync` pokazuje
  przyczynę. Najczęściej port jest zajęty przez inny program; wybierz inny port (część 3.2).
- **Przeglądarka nie otwiera `/admin`:** sprawdź adres i port oraz to, czy zapora komputera przepuszcza TCP
  5222 z sieci lokalnej (na Ubuntu: `sudo ufw allow from 192.168.0.0/16 to any port 5222 proto tcp`).
- **Telefon nie znajduje serwera:** przy sieci hosta przepuść też UDP 5223; przy opublikowanym porcie zeskanuj
  kod QR. Router nie może izolować urządzeń („AP isolation”, sieć dla gości).
- **W dzienniku nie ma kodu konfiguracji:** hasło jest już ustawione. Zob. [Zapomniane hasło](#9-zapomniane-hasło).
- **Zmienione na stronie ustawienia nie działają:** strona mówi, kiedy potrzebny jest restart;
  `docker compose -f <plik> restart`. Portu ustawionego w pliku Compose nie można zmienić na stronie.
