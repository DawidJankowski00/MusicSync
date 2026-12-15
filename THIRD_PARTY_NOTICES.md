# THIRD_PARTY_NOTICES

**English** | [Polski](THIRD_PARTY_NOTICES.pl.md)

A list of the external tools, runtimes and libraries used by MusicSync, with their licenses and
links to the official sources. The project's own code is under the MIT license
(see [LICENSE](LICENSE)).

As of 2026-12-02. The NuGet package versions match the references in the `.csproj` files.

## 1. Frameworks and Runtimes

| Resource | Role in the project | License | Official source |
| :--- | :--- | :--- | :--- |
| **.NET 10 / ASP.NET Core** | API server framework on the PC | MIT | https://github.com/dotnet/aspnetcore |
| **.NET 10 / .NET Runtime** | Shared runtime and base libraries | MIT | https://github.com/dotnet/runtime |
| **.NET MAUI** | Android mobile app framework | MIT | https://github.com/dotnet/maui |
| **Python 3** | Runtime of the CLI tools (spotDL, Zotify) | PSF License (PSF-2.0) | https://www.python.org/ · https://docs.python.org/3/license.html |

## 2. CLI Tools Used by the PC Server

The server does not ship binaries in the repository — it downloads them or uses the ones installed on the PC
(`ToolBootstrapper`, `appsettings.Local.json`).

| Resource | Role in the project | License | Official source |
| :--- | :--- | :--- | :--- |
| **spotDL** | Engine 1: Spotify metadata, matching and ID3 tagging | MIT | https://github.com/spotDL/spotify-downloader |
| **yt-dlp** | Engine 1 dependency: downloading audio streams | Unlicense | https://github.com/yt-dlp/yt-dlp |
| **FFmpeg** | Audio conversion (MP3/M4A) and embedding covers — details and requirements in section 5 | **GPL v3+** (BtbN "gpl" build: `--enable-gpl --enable-version3`, the archive contains `COPYING.GPLv3`); the BtbN "lgpl" variant is LGPL v3 | https://ffmpeg.org/ · Windows builds: https://github.com/FFmpeg-Builds/FFmpeg-Builds |
| **librespot** | Open source base protocol used by the Engine 2 tools | MIT | https://github.com/librespot-org/librespot |
| **Zotify** | Engine 2: downloading from a Spotify account through a CLI | Zlib | https://github.com/zotify-dev/zotify (original) · https://github.com/Googolplexed0/zotify (active fork) |

Zotify runs as an external CLI (the default Engine 2 tool); it is not included in the
repository or in the Release package. The original `zotify-dev/zotify` repository has been inactive for years,
and the actively developed fork is `Googolplexed0/zotify` — both are under the **Zlib** license
(the `LICENSE` file in each repository). Confirmed on 2026-12-02.

## 3. Optional Apps and Services

They are not part of the repository or the Release packages; the user installs them.

| Resource | Role in the project | License | Official source |
| :--- | :--- | :--- | :--- |
| **Tailscale** *(optional)* | Secure VPN tunnel between the phone and the home PC outside Wi-Fi | BSD-3-Clause (client) / freemium service | https://tailscale.com/ |
| **VLC for Android** *(OSS player)* | Offline playback of downloaded files + Android Auto | GPL v2+ | https://code.videolan.org/videolan/vlc-android |
| **Auxio** *(alternative OSS player)* | Minimalist offline player + Android Auto | GPL v3 | https://github.com/OxygenCobalt/Auxio |

## 4. NuGet Packages

The table covers the direct references (`PackageReference`) in the `.csproj` files. Transitive
dependencies have their own licenses compatible with the parent packages; the full list can be rebuilt
with `dotnet list package --include-transitive` in the solution folder.

| Package | Version | Projects | License | Official source |
| :--- | :--- | :--- | :--- | :--- |
| **Microsoft.Maui.Controls** | `$(MauiVersion)` (.NET 10 workload) | `MusicSync.AndroidApp` | MIT | https://github.com/dotnet/maui |
| **Microsoft.Extensions.Logging.Debug** | 10.0.0 | `MusicSync.AndroidApp` | MIT | https://github.com/dotnet/runtime |
| **Microsoft.AspNetCore.Mvc.Testing** | 10.0.0 | `MusicSync.PcServer.Tests` | MIT | https://github.com/dotnet/aspnetcore |
| **Microsoft.NET.Test.Sdk** | 17.14.1 | all test projects | MIT | https://github.com/microsoft/vstest |
| **coverlet.collector** | 6.0.4 | all test projects | MIT | https://github.com/coverlet-coverage/coverlet |
| **QRCoder** | 1.6.0 | `MusicSync.PcServer`, `MusicSync.PcTray` | MIT | https://github.com/codebude/QRCoder |
| **xunit** | 2.9.3 | all test projects | Apache-2.0 | https://github.com/xunit/xunit |
| **xunit.runner.visualstudio** | 3.1.4 | all test projects | Apache-2.0 | https://github.com/xunit/visualstudio.xunit |

Test projects: `MusicSync.AndroidApp.Tests`, `MusicSync.PcServer.Tests`,
`MusicSync.Repository.Tests`, `MusicSync.Shared.Tests`.

**QRCoder** (1.6.0) is shipped with the PC server and the tray app (it draws the pairing QR code). Its MIT license text:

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

## 5. FFmpeg — License Requirements

- `ToolBootstrapper` downloads the **`ffmpeg-master-latest-win64-gpl.zip`** build from
  [FFmpeg-Builds/FFmpeg-Builds](https://github.com/FFmpeg-Builds/FFmpeg-Builds) (formerly
  `BtbN/FFmpeg-Builds`, which now redirects to the new address). The "gpl" variant is built with
  `--enable-gpl --enable-version3` and contains `COPYING.GPLv3`, so it is under the **GPL v3+** license,
  not LGPL. The "lgpl" variant from the same repository (`--enable-version3`, `COPYING.LGPLv3`)
  is **LGPL v3**, not LGPL v2.1. Variant configuration:
  https://github.com/FFmpeg-Builds/FFmpeg-Builds/blob/master/variants/defaults-gpl.sh
- FFmpeg **is not stored in the repository** and is not included in the server package
  (`PcServer-win-x64.zip` contains only the project's code); the server downloads it at the first
  start on the user's computer.
- If an FFmpeg binary is ever included in a Release package, it is mandatory to include
  **the full text of the GPL v3 license**, the `COPYING.GPLv3` file from the downloaded archive and
  **a link to the FFmpeg sources** (https://ffmpeg.org/download.html, https://git.ffmpeg.org/ffmpeg.git)
  and the build sources (https://github.com/FFmpeg-Builds/FFmpeg-Builds), as the GPL requires.
- GPL v3 license text: https://www.gnu.org/licenses/gpl-3.0.html

## 6. Notes

- This is a self-hosted personal tool; external tools that download streams from streaming services may break
  their terms of service — use them lawfully, at your own risk, and only with music you have the right to download (see [README.md](README.md#music-sourcing-and-legal-notice)).
- The Zotify links (original and active fork) and the Zlib license were confirmed on 2026-12-02 from
  the `LICENSE` files of both repositories; if either project changes its address or license,
  update the entry in section 2.
- The download addresses in `ToolBootstrapperOptions` use the old
  `BtbN/FFmpeg-Builds` address, which now redirects to `FFmpeg-Builds/FFmpeg-Builds`. It works, but
  updating those addresses in the server code is a separate change outside this document's scope.
