#!/bin/sh
# Prepares /data on the first start, then runs the server.
# The server refuses to start without the first phone's key (Server:ApiKey), which the Windows tray app
# normally creates; here it is created once in $MUSICSYNC_DATA_DIR/appsettings.Local.json and kept on restarts.
set -eu

data="${MUSICSYNC_DATA_DIR:-/data}"
settings="$data/appsettings.Local.json"

if [ ! -w "$data" ]; then
    echo "MusicSync: the data folder $data is not writable by user $(id -u). Give it to that user (e.g. chown $(id -u) <folder>)." >&2
    exit 1
fi

python3 - "$settings" <<'PY'
import json, os, secrets, sys, tempfile

path = sys.argv[1]
# Same alphabet and length as ApiKeyGenerator in the server.
alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"

root = {}
if os.path.exists(path):
    with open(path, encoding="utf-8-sig") as f:
        root = json.load(f)
    if not isinstance(root, dict):
        sys.exit(f"MusicSync: {path} is not a JSON object; fix or remove it.")

server = next((v for k, v in root.items() if k.lower() == "server" and isinstance(v, dict)), None)
if server is None:
    server = root.setdefault("Server", {})
key = next((v for k, v in server.items() if k.lower() == "apikey"), None)
if isinstance(key, str) and key.strip():
    sys.exit(0)

server["ApiKey"] = "".join(secrets.choice(alphabet) for _ in range(24))
directory = os.path.dirname(path)
fd, tmp = tempfile.mkstemp(dir=directory, prefix=".appsettings.", suffix=".tmp")
with os.fdopen(fd, "w", encoding="utf-8") as f:
    json.dump(root, f, indent=2)
    f.write("\n")
os.chmod(tmp, 0o600)
os.replace(tmp, path)
print(f"MusicSync: created the first phone's key in {path}. Pair phones in the web configuration (/admin).")
PY

exec "$@"
