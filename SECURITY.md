# Security Policy

## Reporting a Vulnerability

Please report security vulnerabilities privately using GitHub **Private Vulnerability Reporting** (**Security → Advisories → Report a vulnerability** in this repository).

Do not open a public issue for unpatched security bugs. Include as much detail as possible (affected component, steps to reproduce, and potential impact) so the issue can be reproduced and fixed before disclosure.

## Threat Model and Deployment Scope

MusicSync is designed as a self-hosted personal tool running on hardware you control:

- **Network exposure:** `MusicSync.PcServer` / `MusicSync.PcTray` listens over HTTP strictly on your private local network (LAN) or an encrypted Tailscale tailnet. **Never expose the server port (`5222` by default) to the public internet** or forward it on your router.
- **Authentication:** All control and transfer endpoints (except `GET /api/health`) require a shared secret in the `X-Api-Key` HTTP header (`Server:ApiKey` in `appsettings.Local.json`). Keep this key long, random, and private.
- **Transport:** Plain HTTP over LAN does not encrypt traffic in transit (`X-Api-Key` and track metadata travel in cleartext on the local Wi-Fi network); use Tailscale when connecting from untrusted networks or outside your home.
- **Secrets hygiene:** Never commit `appsettings.Local.json`, `secrets.json`, `*.keystore`, `*.jks`, or personal credentials into git or include them in release packages.
