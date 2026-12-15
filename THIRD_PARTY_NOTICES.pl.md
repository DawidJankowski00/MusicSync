# THIRD_PARTY_NOTICES

[English](THIRD_PARTY_NOTICES.md) | **Polski**

Wykaz zewnętrznych narzędzi, środowisk uruchomieniowych i bibliotek używanych przez MusicSync,
wraz z licencjami i linkami do oficjalnych źródeł. Własny kod projektu jest objęty licencją MIT
(patrz [LICENSE](LICENSE)).

Stan na 2026-12-02. Wersje pakietów NuGet odpowiadają odwołaniom w plikach `.csproj`.

## 1. Frameworki i środowiska uruchomieniowe

| Zasób | Rola w projekcie | Licencja | Oficjalne źródło |
| :--- | :--- | :--- | :--- |
| **.NET 10 / ASP.NET Core** | Framework serwera API na PC | MIT | https://github.com/dotnet/aspnetcore |
| **.NET 10 / .NET Runtime** | Wspólny runtime i biblioteki bazowe | MIT | https://github.com/dotnet/runtime |
| **.NET MAUI** | Framework aplikacji mobilnej na Androida | MIT | https://github.com/dotnet/maui |
| **Python 3** | Środowisko uruchomieniowe narzędzi CLI (spotDL, Zotify) | PSF License (PSF-2.0) | https://www.python.org/ · https://docs.python.org/3/license.html |

## 2. Narzędzia CLI używane przez serwer PC

Serwer nie dołącza binariów do repozytorium — pobiera je lub korzysta z instalacji na PC
(`ToolBootstrapper`, `appsettings.Local.json`).

| Zasób | Rola w projekcie | Licencja | Oficjalne źródło |
| :--- | :--- | :--- | :--- |
| **spotDL** | Silnik 1: metadane Spotify, dopasowanie i tagowanie ID3 | MIT | https://github.com/spotDL/spotify-downloader |
| **yt-dlp** | Zależność Silnika 1: pobieranie strumieni audio | Unlicense | https://github.com/yt-dlp/yt-dlp |
| **FFmpeg** | Konwersja audio (MP3/M4A) i osadzanie okładek — szczegóły i wymagania w sekcji 5 | **GPL v3+** (kompilacja „gpl” z BtbN: `--enable-gpl --enable-version3`, archiwum zawiera `COPYING.GPLv3`); wariant „lgpl” z BtbN to LGPL v3 | https://ffmpeg.org/ · kompilacje Windows: https://github.com/FFmpeg-Builds/FFmpeg-Builds |
| **librespot** | Bazowy protokół open source używany przez narzędzia Silnika 2 | MIT | https://github.com/librespot-org/librespot |
| **Zotify** | Silnik 2: pobieranie z konta Spotify przez CLI | Zlib | https://github.com/zotify-dev/zotify (oryginał) · https://github.com/Googolplexed0/zotify (aktywny fork) |

Zotify jest uruchamiane jako zewnętrzne CLI (domyślne narzędzie Silnika 2); nie jest dołączane do
repozytorium ani paczki Release. Oryginalne repozytorium `zotify-dev/zotify` jest nieaktywne od lat,
a aktywnie rozwijanym forkiem jest `Googolplexed0/zotify` — oba są objęte licencją **Zlib**
(plik `LICENSE` w każdym z repozytoriów). Stan potwierdzony 2026-12-02.

## 3. Aplikacje i usługi opcjonalne

Nie są częścią repozytorium ani paczek Release; użytkownik instaluje je samodzielnie.

| Zasób | Rola w projekcie | Licencja | Oficjalne źródło |
| :--- | :--- | :--- | :--- |
| **Tailscale** *(opcjonalnie)* | Bezpieczny tunel VPN między telefonem a domowym PC poza Wi-Fi | BSD-3-Clause (klient) / usługa freemium | https://tailscale.com/ |
| **VLC for Android** *(odtwarzacz OSS)* | Odtwarzanie pobranych plików offline + Android Auto | GPL v2+ | https://code.videolan.org/videolan/vlc-android |
| **Auxio** *(alternatywny odtwarzacz OSS)* | Minimalistyczny odtwarzacz offline + Android Auto | GPL v3 | https://github.com/OxygenCobalt/Auxio |

## 4. Pakiety NuGet

Tabela obejmuje bezpośrednie odwołania (`PackageReference`) z plików `.csproj`. Zależności
przechodnie mają własne licencje zgodne z pakietami nadrzędnymi; pełną listę można odtworzyć
poleceniem `dotnet list package --include-transitive` w katalogu rozwiązania.

| Pakiet | Wersja | Projekty | Licencja | Oficjalne źródło |
| :--- | :--- | :--- | :--- | :--- |
| **Microsoft.Maui.Controls** | `$(MauiVersion)` (workload .NET 10) | `MusicSync.AndroidApp` | MIT | https://github.com/dotnet/maui |
| **Microsoft.Extensions.Logging.Debug** | 10.0.0 | `MusicSync.AndroidApp` | MIT | https://github.com/dotnet/runtime |
| **Microsoft.AspNetCore.Mvc.Testing** | 10.0.0 | `MusicSync.PcServer.Tests` | MIT | https://github.com/dotnet/aspnetcore |
| **Microsoft.NET.Test.Sdk** | 17.14.1 | wszystkie projekty testowe | MIT | https://github.com/microsoft/vstest |
| **coverlet.collector** | 6.0.4 | wszystkie projekty testowe | MIT | https://github.com/coverlet-coverage/coverlet |
| **QRCoder** | 1.6.0 | `MusicSync.PcServer`, `MusicSync.PcTray` | MIT | https://github.com/codebude/QRCoder |
| **xunit** | 2.9.3 | wszystkie projekty testowe | Apache-2.0 | https://github.com/xunit/xunit |
| **xunit.runner.visualstudio** | 3.1.4 | wszystkie projekty testowe | Apache-2.0 | https://github.com/xunit/visualstudio.xunit |

Projekty testowe: `MusicSync.AndroidApp.Tests`, `MusicSync.PcServer.Tests`,
`MusicSync.Repository.Tests`, `MusicSync.Shared.Tests`.

**QRCoder** (1.6.0) jest dostarczany z serwerem PC i aplikacją w zasobniku (rysuje kod QR do parowania). Tekst jego licencji MIT (oryginał po angielsku):

```text
The MIT License (MIT)

Copyright (c) Raffael Herrmann and QRCoder contributors

Permission is hereby granted, free of charge, to any person obtaining a copy of
this software and associated documentation files (the "Software"), to deal in
the Software without restriction, including without limitation the rights to
use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of
the Software, and to permit persons to whom the Software is furnished to do so,
subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## 5. FFmpeg — wymagania licencyjne

- `ToolBootstrapper` pobiera kompilację **`ffmpeg-master-latest-win64-gpl.zip`** z
  [FFmpeg-Builds/FFmpeg-Builds](https://github.com/FFmpeg-Builds/FFmpeg-Builds) (dawne
  `BtbN/FFmpeg-Builds`, które dziś przekierowuje na nowy adres). Wariant „gpl” jest budowany z
  `--enable-gpl --enable-version3` i zawiera `COPYING.GPLv3`, więc jest objęty licencją **GPL v3+**,
  a nie LGPL. Wariant „lgpl” z tego samego repozytorium (`--enable-version3`, `COPYING.LGPLv3`)
  to **LGPL v3**, nie LGPL v2.1. Konfiguracja wariantów:
  https://github.com/FFmpeg-Builds/FFmpeg-Builds/blob/master/variants/defaults-gpl.sh
- FFmpeg **nie jest przechowywany w repozytorium** i nie jest dołączany do paczki serwera
  (`PcServer-win-x64.zip` zawiera wyłącznie kod projektu); serwer pobiera go przy pierwszym
  uruchomieniu na komputerze użytkownika.
- Jeżeli w przyszłości binarium FFmpeg zostanie dołączone do paczki Release, obowiązkowo trzeba
  dołączyć **pełny tekst licencji GPL v3**, plik `COPYING.GPLv3` z pobranego archiwum oraz
  **link do źródeł FFmpeg** (https://ffmpeg.org/download.html, https://git.ffmpeg.org/ffmpeg.git)
  i źródeł kompilacji (https://github.com/FFmpeg-Builds/FFmpeg-Builds), zgodnie z wymaganiami GPL.
- Tekst licencji GPL v3: https://www.gnu.org/licenses/gpl-3.0.html

## 6. Uwagi

- Narzędzie służy do użytku osobistego (self-hosted); narzędzia pobierające strumienie z serwisów streamingowych mogą naruszać
  ich regulaminy — używaj ich zgodnie z prawem, na własną odpowiedzialność i wyłącznie do muzyki, do której masz prawo (patrz [README.pl.md](README.pl.md#źródła-muzyki-i-nota-prawna)).
- Linki do Zotify (oryginał i aktywny fork) oraz licencja Zlib zostały potwierdzone 2026-12-02 na
  podstawie plików `LICENSE` obu repozytoriów; jeśli któryś projekt zmieni adres lub licencję,
  zaktualizuj wpis w sekcji 2.
- Adresy pobierania w `ToolBootstrapperOptions` używają starego adresu
  `BtbN/FFmpeg-Builds`, który dziś przekierowuje na `FFmpeg-Builds/FFmpeg-Builds`. Działa, ale
  aktualizacja tych adresów w kodzie serwera to osobna zmiana poza zakresem tego dokumentu.
