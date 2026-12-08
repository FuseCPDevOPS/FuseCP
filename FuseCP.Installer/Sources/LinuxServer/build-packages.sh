#!/usr/bin/env bash
set -euo pipefail

if [ "$#" -ne 5 ]; then
    echo "Usage: build-packages.sh VERSION SERVER_PUBLISH INSTALLER_PUBLISH NEW_WORK_DIR OUTPUT_DIR" >&2
    exit 2
fi

version=$1
server=$2
installer=$3
work=$4
output=$5
source_dir=$(cd "$(dirname "$0")" && pwd)

native_version=$(bash "$source_dir/package-version.sh" "$version")

for command in dpkg-deb rpmbuild install find sha256sum; do
    command -v "$command" >/dev/null || { echo "Required tool is missing: $command" >&2; exit 1; }
done
for directory in "$server" "$installer" "$output"; do
    [ -d "$directory" ] || { echo "Required directory is missing: $directory" >&2; exit 1; }
done
server=$(cd "$server" && pwd -P)
installer=$(cd "$installer" && pwd -P)
output=$(cd "$output" && pwd -P)
work="$(cd "$(dirname "$work")" && pwd -P)/$(basename "$work")"
for file in FuseCP.Server FuseCP.Server.dll libcoreclr.so libhostfxr.so Mono.Unix.dll libMono.Unix.so; do
    [ -f "$server/$file" ] || { echo "Server payload is missing $file." >&2; exit 1; }
done
for provider in OS.Unix Web.Apache FTP.VsFtp DNS.Bind DNS.PowerDNS Database.MySQL Database.MariaDB Statistics.AWStats; do
    [ -f "$server/FuseCP.Providers.$provider.dll" ] || { echo "Server payload is missing provider $provider." >&2; exit 1; }
done
for file in FuseCP.Installer FuseCP.Installer.dll libcoreclr.so libhostfxr.so; do
    [ -f "$installer/$file" ] || { echo "Installer payload is missing $file." >&2; exit 1; }
done
if find "$server" -maxdepth 1 -type f \( -name 'appsettings*.json' -o -name Web.config -o -name Web.Net6.config -o -name WsePolicyCache.Config \) -print -quit | grep -q .; then
    echo "The Server payload contains local configuration." >&2
    exit 1
fi
if find "$server" "$installer" -type l -print -quit | grep -q .; then
    echo "Publish payloads must not contain symbolic links." >&2
    exit 1
fi
if find "$installer" -maxdepth 1 -type f -iname '*avalonia*' -print -quit | grep -q .; then
    echo "The console installer payload contains graphical dependencies." >&2
    exit 1
fi

deb_file="$output/fusecp-server_${version}_amd64.deb"
rpm_file="$output/fusecp-server_${version}_x86_64.rpm"
if [ "${#version}" -gt 200 ]; then
    version_digest=$(printf '%s' "$version" | sha256sum)
    version_digest=${version_digest%% *}
    deb_file="$output/fusecp-server_${version_digest}_amd64.deb"
    rpm_file="$output/fusecp-server_${version_digest}_x86_64.rpm"
fi
if [ -e "$deb_file" ] || [ -e "$rpm_file" ]; then
    echo "Package output already exists; refusing to overwrite it." >&2
    exit 1
fi
mkdir "$work"
payload="$work/payload"
deb="$work/deb"
top="$work/rpmbuild"
mkdir -p "$payload/usr/lib/fusecp/server" "$payload/usr/lib/fusecp/installer" \
    "$payload/usr/lib/systemd/system" "$payload/usr/bin" "$deb/DEBIAN" \
    "$top/BUILD" "$top/BUILDROOT" "$top/RPMS" "$top/SOURCES" "$top/SPECS" "$top/SRPMS" "$top/tmp"
cp -a "$server/." "$payload/usr/lib/fusecp/server/"
cp -a "$installer/." "$payload/usr/lib/fusecp/installer/"
find "$payload" -type d -exec chmod 755 {} +
find "$payload" -type f -exec chmod 644 {} +
chmod 755 "$payload/usr/lib/fusecp/server/FuseCP.Server" \
    "$payload/usr/lib/fusecp/installer/FuseCP.Installer"
for executable in "$payload/usr/lib/fusecp/server/createdump" \
    "$payload/usr/lib/fusecp/installer/createdump"; do
    if [ -f "$executable" ]; then chmod 755 "$executable"; fi
done
install -m 644 "$source_dir/fusecp-server.service" "$payload/usr/lib/systemd/system/fusecp-server.service"
install -m 644 "$source_dir/fusecp-server-certificate-activator.service" "$payload/usr/lib/systemd/system/fusecp-server-certificate-activator.service"
install -m 755 "$source_dir/fusecp-server-setup" "$payload/usr/bin/fusecp-server-setup"
cp -a "$payload/." "$deb/"

cat > "$deb/DEBIAN/control" <<EOF
Package: fusecp-server
Version: $native_version
Section: admin
Priority: optional
Architecture: amd64
Maintainer: Simon Egli <simon.jakob.egli@gmail.com>
Homepage: https://www.fusecp.com
Depends: libc6, libgcc-s1, libstdc++6, zlib1g, libssl3 | libssl3t64, libicu70 | libicu72 | libicu74 | libicu76 | libicu78, systemd
Description: FuseCP Server and console setup
 Privileged host execution service for the FuseCP hosting control panel.
EOF

for hook in preinst postinst prerm postrm; do
    printf '#!/bin/sh\nset -eu\n' > "$deb/DEBIAN/$hook"
    cat "$source_dir/package-service-functions.sh" >> "$deb/DEBIAN/$hook"
done
cat >> "$deb/DEBIAN/preinst" <<'EOF'
if [ "$1" = upgrade ]; then fusecp_prepare_upgrade /run/systemd/system /run systemctl; fi
EOF
cat >> "$deb/DEBIAN/postinst" <<'EOF'
case "$1" in
    configure)
        if [ -n "${2-}" ]; then resume=yes; else resume=no; fi
        fusecp_finish_package /run/systemd/system /run systemctl "$resume" ;;
    abort-upgrade)
        fusecp_finish_package /run/systemd/system /run systemctl yes
        fusecp_restore_legacy_signer /run/systemd/system /run systemctl ;;
esac
EOF
cat >> "$deb/DEBIAN/prerm" <<'EOF'
if [ "$1" = remove ]; then fusecp_remove_service /run/systemd/system systemctl; fi
EOF
cat >> "$deb/DEBIAN/postrm" <<'EOF'
case "$1" in
    remove|purge) fusecp_finish_package /run/systemd/system /run systemctl no ;;
esac
EOF
chmod 755 "$deb/DEBIAN/"{preinst,postinst,prerm,postrm}
dpkg-deb --root-owner-group -Zzstd -z6 --build "$deb" "$deb_file"

spec="$top/SPECS/fusecp-server.spec"
cat > "$spec" <<EOF
Name: fusecp-server
Version: $native_version
Release: 1
Summary: FuseCP Server and console setup
License: GPL-3.0-or-later
URL: https://www.fusecp.com
BuildArch: x86_64
AutoReqProv: no
Requires: glibc, libgcc, libstdc++, openssl-libs, zlib, libicu, systemd
%global __os_install_post %{nil}

%description
Privileged host execution service for the FuseCP hosting control panel.

%install
mkdir -p "%{buildroot}"
cp -a "%{_fusecp_payload}/." "%{buildroot}/"

%files
%dir /usr/lib/fusecp
/usr/lib/fusecp/server
/usr/lib/fusecp/installer
/usr/lib/systemd/system/fusecp-server.service
/usr/lib/systemd/system/fusecp-server-certificate-activator.service
/usr/bin/fusecp-server-setup
EOF
for section in pre post preun postun; do
    printf '\n%%%s\nset -eu\n' "$section" >> "$spec"
    cat "$source_dir/package-service-functions.sh" >> "$spec"
    case "$section" in
        pre) cat >> "$spec" <<'EOF'
if [ "$1" -gt 1 ]; then fusecp_prepare_upgrade /run/systemd/system /run systemctl; fi
EOF
            ;;
        post) cat >> "$spec" <<'EOF'
if [ "$1" -gt 1 ]; then resume=yes; else resume=no; fi
fusecp_finish_package /run/systemd/system /run systemctl "$resume"
EOF
            ;;
        preun) cat >> "$spec" <<'EOF'
if [ "$1" -eq 0 ]; then fusecp_remove_service /run/systemd/system systemctl; fi
EOF
            ;;
        postun) cat >> "$spec" <<'EOF'
if [ "$1" -eq 0 ]; then fusecp_finish_package /run/systemd/system /run systemctl no; fi
EOF
            ;;
    esac
done
rpmbuild --define "_topdir $top" --define "_fusecp_payload $payload" \
    --define "_tmppath $top/tmp" \
    --define "_build_name_fmt %{ARCH}/%{NAME}.%{ARCH}.rpm" \
    --define "_binary_payload w6.zstdio" --buildroot "$top/BUILDROOT/package" --target x86_64 -bb "$spec"
rpm_built="$top/RPMS/x86_64/fusecp-server.x86_64.rpm"
[ -f "$rpm_built" ] || { echo "RPM build did not produce the expected package." >&2; exit 1; }
cp "$rpm_built" "$rpm_file"
echo "Built $deb_file and $rpm_file."
