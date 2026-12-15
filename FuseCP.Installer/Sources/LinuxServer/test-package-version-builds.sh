#!/usr/bin/env bash
set -euo pipefail

if [ "$#" -ne 1 ] || [ -e "$1" ]; then
    echo "Provide a new test fixture path." >&2
    exit 2
fi

fixture=$1
source_dir=$(cd "$(dirname "$0")" && pwd)
mkdir -p "$fixture/server" "$fixture/installer" "$fixture/packages"
for file in FuseCP.Server FuseCP.Server.dll libcoreclr.so libhostfxr.so Mono.Unix.dll libMono.Unix.so; do
    : > "$fixture/server/$file"
done
for provider in OS.Unix Web.Apache FTP.VsFtp DNS.Bind DNS.PowerDNS Database.MySQL Database.MariaDB Statistics.AWStats; do
    : > "$fixture/server/FuseCP.Providers.$provider.dll"
done
for file in FuseCP.Installer FuseCP.Installer.dll libcoreclr.so libhostfxr.so; do
    : > "$fixture/installer/$file"
done
for case_name in hyphen boundary long; do
    case "$case_name" in
        hyphen) version=2.0.0-beta-1.10 ;;
        boundary) version="2.0.0-$(printf 'a%.0s' {1..194})" ;;
        long) version="2.0.0-$(printf 'a%.0s' {1..195})" ;;
    esac
    filename_version=$version
    if [ "$case_name" = long ]; then
        filename_version=$(printf '%s' "$version" | sha256sum)
        filename_version=${filename_version%% *}
    fi
    bash "$source_dir/build-packages.sh" "$version" "$fixture/server" \
        "$fixture/build-$case_name" "$fixture/packages"
    deb="$fixture/packages/fusecp-server_${filename_version}_amd64.deb"
    rpm="$fixture/packages/fusecp-server_${filename_version}_x86_64.rpm"
    expected=$(bash "$source_dir/package-version.sh" "$version")
    
    echo "DEBUG: Checking version fields..."
    test "$(dpkg-deb --field "$deb" Version)" = "$expected"
    test "$(rpm -qp --qf '%{VERSION}-%{RELEASE}' "$rpm")" = "$expected-1"
    echo "DEBUG: Version fields OK"
    
    echo "DEBUG: Checking file paths exist..."
    for path in usr/lib/systemd/system/fusecp-server.service \
        usr/lib/systemd/system/fusecp-server-certificate-activator.service \
        usr/lib/fusecp/server/FuseCP.Server usr/lib/fusecp/installer/FuseCP.Installer; do
        echo "DEBUG: Checking path: $path"
        dpkg-deb --contents "$deb" | grep -F "./$path" >/dev/null
        rpm -qpl "$rpm" | grep -Fx "/$path" >/dev/null
    done
    echo "DEBUG: File paths OK"
    
    echo "DEBUG: Checking no Enterprise files present..."
    if dpkg-deb --contents "$deb" | grep -Eq 'certificate-signer|usr/lib/fusecp/enterprise|etc/fusecp'; then
        echo "Server package contains Enterprise signer or configuration files." >&2
        exit 1
    fi
    if rpm -qpl "$rpm" | grep -Eq 'certificate-signer|usr/lib/fusecp/enterprise|etc/fusecp'; then
        echo "Server RPM contains Enterprise signer or configuration files." >&2
        exit 1
    fi
    echo "DEBUG: No Enterprise files OK"
    
    echo "DEBUG: Checking file permissions..."
    dpkg-deb --fsys-tarfile "$deb" | tar -tvf - | grep -E '^[-]rw-r--r-- .* ./usr/lib/systemd/system/fusecp-server-certificate-activator.service$'
    dpkg-deb --fsys-tarfile "$deb" | tar -tvf - | grep -E '^[-]rwxr-xr-x .* ./usr/lib/fusecp/server/FuseCP.Server$'
    rpm -qp --qf '[%{FILEMODES:perms} %{FILENAMES}\n]' "$rpm" | grep -Fx -- '-rw-r--r-- /usr/lib/systemd/system/fusecp-server-certificate-activator.service' >/dev/null
    rpm -qp --qf '[%{FILEMODES:perms} %{FILENAMES}\n]' "$rpm" | grep -Fx -- '-rwxr-xr-x /usr/lib/fusecp/server/FuseCP.Server' >/dev/null
    echo "DEBUG: File permissions OK"
done

echo "Verified native package metadata, Enterprise signer exclusion, and prerelease filename boundaries."
