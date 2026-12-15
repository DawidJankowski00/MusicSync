#!/bin/sh
# Smoke test of the MusicSync server image: starts it with a fresh volume, waits for /api/health,
# checks the first-start key, the non-root user and the tools, then recreates the container on the
# same volume and checks that the key and the owner password setup survive. Removes what it created.
#
#   deploy/docker/smoke-test.sh [image] [host port]      (defaults: musicsync-server, 5299)
set -eu

image="${1:-musicsync-server}"
port="${2:-5299}"
name="musicsync-smoke-$$"
volume="musicsync-smoke-$$"

fail() { echo "FAIL: $*" >&2; docker logs "$name" 2>&1 | tail -n 30 >&2 || true; exit 1; }
cleanup() { docker rm -f "$name" >/dev/null 2>&1 || true; docker volume rm -f "$volume" >/dev/null 2>&1 || true; }
trap cleanup EXIT INT TERM

start() {
    docker run -d --name "$name" -p "127.0.0.1:$port:5222" -v "$volume:/data" "$image" >/dev/null
    i=0
    until [ "$(docker inspect --format '{{.State.Health.Status}}' "$name")" = "healthy" ]; do
        i=$((i + 1))
        [ "$i" -le 60 ] || fail "not healthy after 120 s"
        [ "$(docker inspect --format '{{.State.Running}}' "$name")" = "true" ] || fail "the container stopped"
        sleep 2
    done
}

key() { docker exec "$name" python3 -c "import json; print(json.load(open('/data/appsettings.Local.json'))['Server']['ApiKey'])"; }

start
docker logs "$name" 2>&1 | grep -q "created the first phone's key" || fail "no key created on the first start"
first_key="$(key)"
[ "${#first_key}" -eq 24 ] || fail "unexpected key length: ${#first_key}"
docker logs "$name" 2>&1 | grep -q "One-time setup code" || fail "no setup code for the web configuration"
[ "$(docker exec "$name" id -u)" != "0" ] || fail "the server runs as root"
docker exec "$name" sh -c 'spotdl --version && yt-dlp --version && ffmpeg -version' >/dev/null || fail "a tool is missing"
docker logs "$name" 2>&1 | grep -q "Automatic tools update is off" || fail "tools self-update is not off"
health="$(docker exec "$name" python3 -c "import urllib.request; print(urllib.request.urlopen('http://127.0.0.1:5222/api/health').read().decode())")"
echo "$health" | grep -q '"spotDlAvailable":true' || fail "health does not report spotDL: $health"
code="$(docker exec "$name" python3 -c "
import urllib.request, urllib.error
try: urllib.request.urlopen('http://127.0.0.1:5222/api/jobs/00000000-0000-0000-0000-000000000000')
except urllib.error.HTTPError as e: print(e.code)")"
[ "$code" = "401" ] || fail "the API answered $code without a key"

# Recreate the container on the same volume: same key, no new key, admin setup state kept.
docker exec "$name" sh -c 'echo "{}" > /data/admin.json.smoke'
docker rm -f "$name" >/dev/null
start
[ "$(key)" = "$first_key" ] || fail "the key changed after the container was recreated"
docker logs "$name" 2>&1 | grep -q "created the first phone's key" && fail "a new key was created on restart"
docker exec "$name" sh -c 'test -f /data/admin.json.smoke' || fail "/data did not survive the restart"

echo "OK: $image healthy, key kept across restarts, tools present, non-root"
