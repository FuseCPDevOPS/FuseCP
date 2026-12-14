#!/usr/bin/env bash
set -euo pipefail

if [ "$#" -ne 2 ]; then
    echo "Usage: build-installer-package.sh VERSION OUTPUT_DIR" >&2
    exit 2
fi

version=$1
output=$2
script_dir=$(cd "$(dirname "$0")" && pwd -P)
source_root=$(cd "$script_dir/.." && pwd -P)
repository_root=$(cd "$source_root/../.." && pwd -P)

bash "$source_root/LinuxServer/package-version.sh" "$version" >/dev/null

mkdir -p "$output"
output=$(cd "$output" && pwd -P)
if find "$output" -mindepth 1 -print -quit | grep -q .; then
    echo "Output directory must be empty: $output" >&2
    exit 1
fi

work=$(mktemp -d "${RUNNER_TEMP:-${TMPDIR:-/tmp}}/fusecp-linux-installer-build.XXXXXX")
trap 'rm -rf "$work"' EXIT

installer="$work/installer"

dotnet publish "$repository_root/FuseCP.Installer/Sources/FuseCP.UniversalInstaller/FuseCP.UniversalInstaller.csproj" \
    --configuration Release --runtime linux-x64 --self-contained true --output "$installer" \
    -p:InstallerTargetFramework=net10.0 -p:InstallerConsoleOnly=true -p:EmbedReferences=false
dotnet publish "$repository_root/FuseCP/Sources/FuseCP.Providers.OS.Unix/FuseCP.Providers.OS.Unix.csproj" \
    --configuration Release --runtime linux-x64 --self-contained false --output "$installer/Providers/OS"

for file in FuseCP.Installer FuseCP.Installer.dll libcoreclr.so libhostfxr.so; do
    [ -f "$installer/$file" ] || { echo "Installer payload is missing $file." >&2; exit 1; }
done
for file in Providers/OS/FuseCP.Providers.OS.Unix.dll Providers/OS/FuseCP.Providers.OS.Unix.deps.json; do
    [ -f "$installer/$file" ] || { echo "Installer payload is missing $file." >&2; exit 1; }
done

if find "$installer" -type l -print -quit | grep -q .; then
    echo "Installer publish contains symbolic links." >&2
    exit 1
fi

if find "$installer" -maxdepth 1 -type f -iname '*avalonia*' -print -quit | grep -q .; then
    echo "The console installer payload contains graphical dependencies." >&2
    exit 1
fi

python3 - "$installer/FuseCP.Installer.deps.json" <<'PY'
import json
import sys

with open(sys.argv[1], encoding="utf-8") as deps_file:
    libraries = json.load(deps_file).get("libraries", {})
if any(name.lower().startswith("avalonia") or "universalinstaller.ui.avalonia" in name.lower()
       for name in libraries):
    raise SystemExit("The Linux installer publish contains graphical installer dependencies.")
PY

deb_file="$output/fusecp-installer_${version}_amd64.deb"
rpm_file="$output/fusecp-installer_${version}_x86_64.rpm"
if [ "${#version}" -gt 200 ]; then
    version_digest=$(printf '%s' "$version" | sha256sum)
    version_digest=${version_digest%% *}
    deb_file="$output/fusecp-installer_${version_digest}_amd64.deb"
    rpm_file="$output/fusecp-installer_${version_digest}_x86_64.rpm"
fi
if [ -e "$deb_file" ] || [ -e "$rpm_file" ]; then
    echo "Package output already exists; refusing to overwrite it." >&2
    exit 1
fi

payload="$work/payload"
deb="$work/deb"
top="$work/rpmbuild"
mkdir -p "$payload/usr/lib/fusecp/installer" \
    "$payload/usr/bin" "$deb/DEBIAN" \
    "$top/BUILD" "$top/BUILDROOT" "$top/RPMS" "$top/SOURCES" "$top/SPECS" "$top/SRPMS" "$top/tmp"

cp -a "$installer/." "$payload/usr/lib/fusecp/installer/"
find "$payload" -type d -exec chmod 755 {} +
find "$payload" -type f -exec chmod 644 {} +
chmod 755 "$payload/usr/lib/fusecp/installer/FuseCP.Installer"
for executable in "$payload/usr/lib/fusecp/installer/createdump"; do
    if [ -f "$executable" ]; then chmod 755 "$executable"; fi
done

cp -a "$payload/." "$deb/"

cat > "$deb/DEBIAN/control" <<EOF
Package: fusecp-installer
Version: $(bash "$source_root/LinuxServer/package-version.sh" "$version")
Section: admin
Priority: optional
Architecture: amd64
Maintainer: Simon Egli <simon.jakob.egli@gmail.com>
Homepage: https://www.fusecp.com
Depends: libc6, libgcc-s1, libstdc++6, zlib1g, libssl3 | libssl3t64, libicu70 | libicu72 | libicu74 | libicu76 | libicu78
Description: FuseCP installer engine
 Console installer engine for FuseCP hosting control panel components.
EOF

for hook in preinst postinst prerm postrm; do
    printf '#!/bin/sh\nset -eu\n' > "$deb/DEBIAN/$hook"
done
chmod 755 "$deb/DEBIAN/"{preinst,postinst,prerm,postrm}
dpkg-deb --root-owner-group -Zzstd -z6 --build "$deb" "$deb_file"

spec="$top/SPECS/fusecp-installer.spec"
cat > "$spec" <<EOF
Name: fusecp-installer
Version: $(bash "$source_root/LinuxServer/package-version.sh" "$version")
Release: 1
Summary: FuseCP installer engine
License: GPL-3.0-or-later
URL: https://www.fusecp.com
BuildArch: x86_64
AutoReqProv: no
Requires: glibc, libgcc, libstdc++, openssl-libs, zlib, libicu
%global __os_install_post %{nil}

%description
Console installer engine for FuseCP hosting control panel components.

%install
mkdir -p "%{buildroot}"
cp -a "%{_fusecp_payload}/." "%{buildroot}/"

%files
%dir /usr/lib/fusecp
/usr/lib/fusecp/installer
EOF

rpmbuild --define "_topdir $top" --define "_fusecp_payload $payload" \
    --define "_tmppath $top/tmp" \
    --define "_build_name_fmt %{ARCH}/%{NAME}.%{ARCH}.rpm" \
    --define "_binary_payload w6.zstdio" --buildroot "$top/BUILDROOT/package" --target x86_64 -bb "$spec"
rpm_built="$top/RPMS/x86_64/fusecp-installer.x86_64.rpm"
[ -f "$rpm_built" ] || { echo "RPM build did not produce the expected package." >&2; exit 1; }
cp "$rpm_built" "$rpm_file"

echo "Built $deb_file and $rpm_file."