#!/usr/bin/env bash
set -euo pipefail

if [ "$(id -u)" -ne 0 ] || [ "$#" -ne 1 ] || [ ! -x "$1" ]; then
    echo "Run as root with the published FuseCP.Server executable as the only argument." >&2
    exit 2
fi
case "$1" in
    /*) ;;
    *) echo "The Server executable path must be absolute." >&2; exit 2 ;;
esac
server=$1
fixture=$(mktemp -d /root/fusecp-live-certificate.XXXXXXXX)
cleanup() {
    rm -f "$fixture/first.key" "$fixture/second.key" "$fixture/first.crt" "$fixture/second.crt" \
        "$fixture/server.log" "$fixture/server/server.pfx" "$fixture/server/server.pfx.new" \
        "$fixture/server/first.pfx" "$fixture/server/second.pfx" \
        "$fixture/server/appsettings.json" "$fixture/server/appsettings.hardened.json"
    if [ -d "$fixture/server" ]; then rmdir "$fixture/server"; fi
    rmdir "$fixture"
}
trap cleanup EXIT
umask 077
mkdir -m 700 "$fixture/server"
for name in first second; do
    openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:secp384r1 -sha384 -nodes -days 1 \
        -subj '/CN=localhost' -addext 'subjectAltName=DNS:localhost' \
        -keyout "$fixture/$name.key" -out "$fixture/$name.crt" >/dev/null 2>&1
    openssl pkcs12 -export -inkey "$fixture/$name.key" -in "$fixture/$name.crt" \
        -out "$fixture/server/$name.pfx" -passout pass:test-password >/dev/null 2>&1
done
mv "$fixture/server/first.pfx" "$fixture/server/server.pfx"
python3 - "$fixture" <<'PY'
import json, os, sys
directory = os.path.join(sys.argv[1], "server")
config = {
    "applicationUrls": "https://localhost:19171/",
    "Server": {"Password": "test-hash"},
    "LinuxServer": {"LiveCertificateReload": True},
    "ServerCertificate": {"File": os.path.join(directory, "server.pfx"), "Password": "test-password"},
}
with open(os.path.join(directory, "appsettings.json"), "w", encoding="utf-8") as file:
    json.dump(config, file)
with open(os.path.join(directory, "appsettings.hardened.json"), "w", encoding="utf-8") as file:
    file.write("{}\n")
PY

unshare --net bash -s -- "$server" "$fixture" <<'SH'
set -euo pipefail
server=$1
fixture=$2
ip link set lo up
cd "$fixture/server"
ASPNETCORE_ENVIRONMENT=Production DOTNET_ENVIRONMENT=Production \
    ASPNETCORE_WEBROOT="$(dirname "$server")/wwwroot" \
    "$server" --fusecp-linux-service > "$fixture/server.log" 2>&1 &
pid=$!
stop_server() {
    kill "$pid" 2>/dev/null || true
    wait "$pid" 2>/dev/null || true
}
trap stop_server EXIT
ready=no
for attempt in $(seq 1 60); do
    if curl --silent --cacert "$fixture/first.crt" https://localhost:19171/ >/dev/null 2>&1; then
        ready=yes
        break
    fi
    if ! kill -0 "$pid" 2>/dev/null; then break; fi
    sleep 1
done
if [ "$ready" != yes ]; then
    tail -n 40 "$fixture/server.log" >&2
    exit 1
fi
python3 - "$fixture" <<'PY'
import http.client, os, ssl, sys
root = sys.argv[1]
path = os.path.join(root, "server", "server.pfx")
with open(path, "rb") as file:
    original_pfx = file.read()
first = ssl.create_default_context(cafile=os.path.join(root, "first.crt"))
old = http.client.HTTPSConnection("localhost", 19171, context=first, timeout=10)
old.request("GET", "/")
old.getresponse().read()
connection = old.sock
if connection is None:
    raise RuntimeError("The initial TLS connection did not remain open")
os.replace(os.path.join(root, "server", "second.pfx"), path)
second = ssl.create_default_context(cafile=os.path.join(root, "second.crt"))
new = http.client.HTTPSConnection("localhost", 19171, context=second, timeout=10)
new.request("GET", "/")
new.getresponse().read()
old.request("GET", "/")
old.getresponse().read()
if old.sock is not connection:
    raise RuntimeError("The original TLS connection did not survive certificate replacement")

def replace(data):
    replacement = path + ".new"
    fd = os.open(replacement, os.O_CREAT | os.O_EXCL | os.O_WRONLY, 0o600)
    with os.fdopen(fd, "wb") as file:
        file.write(data)
    os.replace(replacement, path)

replace(b"invalid-pfx")
invalid = http.client.HTTPSConnection("localhost", 19171, context=second, timeout=10)
try:
    invalid.request("GET", "/")
    invalid.getresponse().read()
except (ssl.SSLError, ConnectionError):
    pass
else:
    raise RuntimeError("An invalid replacement unexpectedly allowed a new TLS connection")
finally:
    invalid.close()
replace(original_pfx)
restored = http.client.HTTPSConnection("localhost", 19171, context=first, timeout=10)
restored.request("GET", "/")
restored.getresponse().read()
restored.close()
old.close()
new.close()
print("Live TLS reload, invalid replacement, file restoration and existing connection checks passed.")
PY
SH
