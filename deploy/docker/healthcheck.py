"""Docker HEALTHCHECK: GET /api/health on the port the server listens on (no key needed for this path)."""
import os
import sys
import urllib.request

port = os.environ.get("MUSICSYNC_PORT") or "5222"
try:
    with urllib.request.urlopen(f"http://127.0.0.1:{port}/api/health", timeout=4) as response:
        sys.exit(0 if response.status == 200 else 1)
except Exception as error:  # noqa: BLE001 - any failure means unhealthy
    print(f"unhealthy: {error}", file=sys.stderr)
    sys.exit(1)
