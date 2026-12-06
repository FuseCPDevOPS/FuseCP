#!/usr/bin/env bash
set -eu

if [ "$(id -u)" -ne 0 ] || [ "$#" -ne 1 ] || [ ! -x "$1" ]; then
    echo "Run as root with the published FuseCP.Server executable as the only argument." >&2
    exit 2
fi

server=$1
case "$server" in
    /*) ;;
    *) echo "The Server executable path must be absolute." >&2; exit 2 ;;
esac

fixture=$(mktemp -d /root/fusecp-service-security.XXXXXXXX)
cleanup() {
    rm -f "$fixture/output" "$fixture/appsettings.json" "$fixture/appsettings.hardened.json" \
        "$fixture/appsettings.Production.json" "$fixture/duplicate" "$fixture/certificate.pfx" "$fixture/target.pfx" \
        "$fixture/parent/config/appsettings.json" "$fixture/parent/config/appsettings.hardened.json"
    if [ -d "$fixture/parent/config" ]; then rmdir "$fixture/parent/config"; fi
    if [ -d "$fixture/parent" ]; then rmdir "$fixture/parent"; fi
    rmdir "$fixture"
}
trap cleanup EXIT
ulimit -c 0
printf '{}\n' > "$fixture/appsettings.json"
printf '{}\n' > "$fixture/appsettings.hardened.json"
chmod 600 "$fixture/appsettings.json" "$fixture/appsettings.hardened.json"

expect_failure() {
    directory=$1
    expected=$2
    shift 2
    set +e
    (cd "$directory" && env -i HOME="$fixture" PATH=/usr/bin:/bin "$@" \
        "$server" --fusecp-linux-service) > "$fixture/output" 2>&1
    status=$?
    set -e
    if [ "$status" -eq 0 ] || ! grep -Fq "$expected" "$fixture/output"; then
        echo "Expected failure containing: $expected" >&2
        tail -n 25 "$fixture/output" >&2
        exit 1
    fi
}

expect_failure "$fixture" "Linux Server requires a configured Server password"

chmod 755 "$fixture"
expect_failure "$fixture" "has unsafe permissions or hard links"
chmod 700 "$fixture"

chmod 644 "$fixture/appsettings.json"
expect_failure "$fixture" "has unsafe permissions or hard links"
chmod 600 "$fixture/appsettings.json"

chown 65534:65534 "$fixture/appsettings.json"
expect_failure "$fixture" "must be a root-owned regular file"
chown 0:0 "$fixture/appsettings.json"

ln "$fixture/appsettings.json" "$fixture/duplicate"
expect_failure "$fixture" "has unsafe permissions or hard links"
rm "$fixture/duplicate"

rm "$fixture/appsettings.hardened.json"
ln -s "$fixture/appsettings.json" "$fixture/appsettings.hardened.json"
expect_failure "$fixture" "not a symbolic link"
rm "$fixture/appsettings.hardened.json"
printf '{}\n' > "$fixture/appsettings.hardened.json"
chmod 600 "$fixture/appsettings.hardened.json"

ln -s "$fixture/appsettings.json" "$fixture/appsettings.Production.json"
expect_failure "$fixture" "not a symbolic link"
rm "$fixture/appsettings.Production.json"

mkdir -p "$fixture/parent/config"
chmod 777 "$fixture/parent"
chmod 700 "$fixture/parent/config"
printf '{}\n' > "$fixture/parent/config/appsettings.json"
printf '{}\n' > "$fixture/parent/config/appsettings.hardened.json"
chmod 600 "$fixture/parent/config/appsettings.json" "$fixture/parent/config/appsettings.hardened.json"
expect_failure "$fixture/parent/config" "has unsafe permissions or hard links"

printf 'fixture\n' > "$fixture/target.pfx"
chmod 600 "$fixture/target.pfx"
ln -s "$fixture/target.pfx" "$fixture/certificate.pfx"
expect_failure "$fixture" "not a symbolic link" \
    Server__Password=fixture ASPNETCORE_URLS=https://example.test:39093 \
    ServerCertificate__File="$fixture/certificate.pfx" ServerCertificate__Password=fixture

rm "$fixture/certificate.pfx"
chmod 644 "$fixture/target.pfx"
expect_failure "$fixture" "has unsafe permissions or hard links" \
    Server__Password=fixture ASPNETCORE_URLS=https://example.test:39093 \
    ServerCertificate__File="$fixture/target.pfx" ServerCertificate__Password=fixture

echo "Linux Server file security checks passed."
