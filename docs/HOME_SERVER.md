# Home Server in Docker

**English** | [Polski](HOME_SERVER.pl.md)

This guide runs the MusicSync server as a Docker container on an always-on home computer (for example a
small x86 Linux box or a NAS), so the phones of the whole family can sync without a Windows PC switched on.
Everything is set up in a web browser: the owner password, the paired phones and the server settings.

The container is an **extra option**. The Windows installer and the tray app from the
[README](../README.md#5-minute-install) keep working as before; use one or the other for a family, not both
at once on the same port.

## 1. What You Need

- A 64-bit x86 computer (`linux/amd64`) that stays on, with Docker Engine and the Docker Compose plugin
  (`docker compose version` prints a version). Docker Desktop on Windows or macOS works too, with the
  limits in [section 3.2](#32-docker-desktop-or-a-published-port).
- About 2 GB of free disk space for the image, plus room for the downloads in progress.
- The computer and the phones in the **same home network** (or in the same Tailscale network, see
  [Away from Home](#8-away-from-home-and-security)).
- Ports **5222/TCP** (phone connection and web configuration) and **5223/UDP** (phones finding the server) free
  on that computer, and open in its firewall for the local network.
- The MusicSync app on every phone (`MusicSync.apk` from GitHub Releases, see
  [SETUP_XIAOMI.md](SETUP_XIAOMI.md#1-installation-and-permissions-on-the-phone)).

Everything the server keeps lives in one Docker volume mounted at `/data`:

| Path in `/data` | What it is |
|-----------------|------------|
| `appsettings.Local.json` | Server settings and the server key, created on the first start |
| `devices.json` | Paired phones and their keys |
| `admin.json` | The owner password for the web configuration (a salted hash) |
| `downloads/` | Downloads in progress; the phones fetch the files from here |

Other folders there (`tools`, `.aspnet`, `.config`) are created by the server and need no backup.

yt-dlp, spotDL and FFmpeg are part of the image. The container does not update them by itself: a newer
image brings newer tools (see [Updating](#6-updating-the-server)).

## 2. Get the Files

The Compose files are in the repository, in `deploy/docker`. On the home computer:

```sh
git clone https://github.com/DawidJankowski00/MusicSync.git
cd MusicSync
```

Without `git`, download **Source code (zip)** of the latest release from GitHub Releases and unpack it.
All commands below are run from this `MusicSync` folder.

## 3. Start the Server

### 3.1. Linux Host (Recommended)

```sh
docker compose -f deploy/docker/docker-compose.yml up -d --build
```

The first build takes a few minutes. This file uses the host network, so the phones find the server with
**Find computer on the network** and connect to port 5222. Check that it runs:

```sh
docker compose -f deploy/docker/docker-compose.yml ps
```

The `STATUS` column shows `healthy` after about half a minute.

### 3.2. Docker Desktop or a Published Port

Docker Desktop (Windows, macOS) cannot share the host network with the phones. Use the second file, which
publishes port 5222:

```sh
docker compose -f deploy/docker/docker-compose.ports.yml up -d --build
```

When port 5222 is already taken on that computer (for example by the MusicSync Windows app), pick another
one with `MUSICSYNC_HOST_PORT`, here 5232:

```sh
MUSICSYNC_HOST_PORT=5232 docker compose -f deploy/docker/docker-compose.ports.yml up -d --build
```

In PowerShell, set the variable first: `$env:MUSICSYNC_HOST_PORT = "5232"`, then run the command without
the prefix.

With a published port, **Find computer on the network** does not see the server. That is not a problem:
the QR code from the web configuration carries the address (see [section 5](#5-pair-the-phones)). Use the
same file name (`docker-compose.ports.yml`) instead of `docker-compose.yml` in every command below, and the
chosen port instead of 5222.

## 4. First Sign-in with the Setup Code

1. Read the one-time setup code from the server log:

   ```sh
   docker compose -f deploy/docker/docker-compose.yml logs musicsync
   ```

   Look for the line `The web configuration has no owner password yet. One-time setup code: …`. If there
   are several, the last one counts.
2. In a browser on any device in the home network, open `http://<computer address>:5222/admin`, for example
   `http://192.168.1.20:5222/admin`. The computer address is its LAN address (`hostname -I` on Linux,
   `ipconfig` on Windows), not the address of the container.
3. On **Set the owner password**, enter the **Setup code** and a password of at least 10 characters twice,
   then **Set password**. You are signed in.

The page has three parts: **Paired phones**, **Server status** and **Settings**. Five wrong passwords from
one device lock the sign-in for 15 minutes. The password protects only this page; the phones use their own
keys.

## 5. Pair the Phones

Every phone gets its own key, so one phone can be removed without touching the others.

1. Open **Paired phones** → **Add a phone**.
2. Type a **Phone name** (for example `Mum's phone`) and check **Server address for the phone**. When you
   opened the page with the computer's LAN address, it is already filled in; otherwise type it. It must be
   the computer's LAN address (or its Tailscale address) with the port, for example `http://192.168.1.20:5222`.
3. **Add and show the QR code**.
4. On the phone: MusicSync → **Settings** → **Scan QR code**, point the camera at the code. The address and
   the key fill in by themselves; **Save** → **Test connection**. Without a camera, type the address and the
   key shown under the code.
5. **Done**. Repeat for the next phone.

The QR code and the key are shown only once. If you close the page before a phone has scanned it, remove
that phone and add it again. The phone accepts only addresses of a private home network or of Tailscale.

The list shows when each phone was paired and last seen. **Remove** disconnects a phone at once (a lost
phone, or a phone that changes owner); the other phones keep working.

The first entry in the list (`First phone`) stands for the server key from `appsettings.Local.json`. You do
not need it when every phone is paired with a QR code. It can be renamed but not removed on this page.

## 6. Updating the Server

A new MusicSync version, or newer yt-dlp and spotDL, comes with a new image. Get the new files and rebuild:

```sh
git pull
docker compose -f deploy/docker/docker-compose.yml up -d --build
```

(With the ZIP, unpack the new release over the old folder instead of `git pull`.) The container is replaced,
the `/data` volume stays: the password, the phones and the settings are kept. **Server status** shows the tool
versions; an image built from the source shows server version `0.0.0`, a released image its release number. Remove old images from time to time with `docker image prune`.

Releases also publish a ready image, `ghcr.io/dawidjankowski00/musicsync-server` (the release notes give the
exact `docker pull` line). To use it instead of building, in your copy of the Compose file delete the
`build:` block (the `build:` line and the `context:` line under it) and change the existing
`image: musicsync-server` line to `image: ghcr.io/dawidjankowski00/musicsync-server:latest`. Then update with
`docker compose -f <file> pull` and `docker compose -f <file> up -d`.

## 7. Backup and Restore

Back up `/data` before an update you are unsure of and from time to time. The commands copy the files out
of the container into a `musicsync-backup` folder:

```sh
docker compose -f deploy/docker/docker-compose.yml cp musicsync:/data/appsettings.Local.json musicsync-backup/
docker compose -f deploy/docker/docker-compose.yml cp musicsync:/data/devices.json musicsync-backup/
docker compose -f deploy/docker/docker-compose.yml cp musicsync:/data/admin.json musicsync-backup/
```

Create the `musicsync-backup` folder first. `downloads/` is not needed: it holds only downloads in progress.
`devices.json` exists after the first phone is paired, `admin.json` after the password is set.

To restore, for example on a new computer: start the server once (section 3), copy the files back, give them
to the server's user and restart:

```sh
docker compose -f deploy/docker/docker-compose.yml cp musicsync-backup/. musicsync:/data/
docker compose -f deploy/docker/docker-compose.yml exec -u root musicsync sh -c 'chown -R app:app /data && chmod 600 /data/*.json'
docker compose -f deploy/docker/docker-compose.yml restart
```

The phones connect again without pairing. Browsers are signed out; sign in with the old password. If the computer's address changed,
change the address on each phone in **Settings**.

## 8. Away from Home and Security

The server speaks plain HTTP and is meant for the home network. **Do not forward port 5222 on the router to
the internet.** For access away from home, install Tailscale on the home computer and on the phones and use
the computer's Tailscale address (`http://100.x.y.z:5222`) as the server address when adding a phone; see
[SETUP_XIAOMI.md](SETUP_XIAOMI.md#3-network-connection-tailscale-and-api-key-security).

Keep the backup folder private: `appsettings.Local.json` contains the server key and `devices.json` the key of
every paired phone. Anyone with these files can sync with the server.

## 9. Forgotten Password

Create the reset file in `/data` and restart:

```sh
docker compose -f deploy/docker/docker-compose.yml exec musicsync touch /data/reset-admin-password
docker compose -f deploy/docker/docker-compose.yml restart
docker compose -f deploy/docker/docker-compose.yml logs musicsync
```

The server removes the file, signs out every browser and prints a new setup code (the last one in the
log); continue with
[section 4](#4-first-sign-in-with-the-setup-code). The phones are not affected.

## 10. Troubleshooting

- **The container restarts or is `unhealthy`:** `docker compose -f <file> logs musicsync` shows why. A port
  taken by another program is the most common cause; pick another port (section 3.2).
- **The browser does not open `/admin`:** check the address and port, and that the computer's firewall allows
  TCP 5222 from the local network (on Ubuntu: `sudo ufw allow from 192.168.0.0/16 to any port 5222 proto tcp`).
- **The phone cannot find the server:** with the host network, also allow UDP 5223; with a published port,
  scan the QR code instead. The router must not isolate devices ("AP isolation", guest Wi-Fi).
- **No setup code in the log:** a password is already set. Use [Forgotten Password](#9-forgotten-password).
- **Settings changed on the page are not applied:** the page says when a restart is needed;
  `docker compose -f <file> restart`. The port set in the Compose file cannot be changed on the page.
