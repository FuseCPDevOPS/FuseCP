#!/usr/bin/env bash
set -euo pipefail

if [ "$#" -ne 2 ]; then
    echo "Usage: build-portal-package.sh VERSION OUTPUT_DIR" >&2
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

work=$(mktemp -d "${RUNNER_TEMP:-${TMPDIR:-/tmp}}/fusecp-linux-portal-build.XXXXXX")
trap 'rm -rf "$work"' EXIT

portal="$work/portal"
modules="$work/portal-modules"

dotnet publish "$repository_root/FuseCP/Sources/FuseCP.WebPortal/FuseCP.WebPortal.csproj" \
    --configuration Release --runtime linux-x64 --self-contained false --output "$portal" \
    -p:FuseCPEmbeddedPortalPublish=true -p:ErrorOnDuplicatePublishOutputFiles=false
mkdir -p "$repository_root/FuseCP/Sources/FuseCP.WebPortal/bin/wwwroot/img"
cp "$repository_root/FuseCP/Sources/FuseCP.WebPortal/App_Themes/Default/Images/logo.png" \
    "$repository_root/FuseCP/Sources/FuseCP.WebPortal/bin/wwwroot/img/logo.png"
dotnet publish "$repository_root/FuseCP/Sources/FuseCP.WebPortal/DesktopModules/FuseCP/FuseCP.Portal.Modules.csproj" \
    --configuration Release --runtime linux-x64 --self-contained false --output "$modules" \
    -p:FuseCPEmbeddedPortalPublish=true -p:BuildProjectReferences=false
cp "$modules/FuseCP.Portal.Modules.dll" "$portal/"
mkdir -p "$portal/DesktopModules"
cp -a "$modules/DesktopModules/." "$portal/DesktopModules/"
cp "$repository_root/FuseCP/Sources/FuseCP.WebPortal/Core.Web.config" "$portal/Web.config"

for file in FuseCP.WebPortal.dll FuseCP.WebPortal.runtimeconfig.json FuseCP.Portal.Modules.dll Web.config; do
    [ -f "$portal/$file" ] || { echo "Portal publish is missing $file." >&2; exit 1; }
done
for file in App_Data/SiteSettings.config Default.aspx DesktopModules/FuseCP/Login.ascx DesktopModules/FuseCP/App_LocalResources/Login.ascx.resx DesktopModules/FuseCP/SkinControls/ThemeScripts.ascx; do
    [ -f "$portal/$file" ] || { echo "Portal publish is missing required web content: $file." >&2; exit 1; }
done

if find "$portal" -type l -print -quit | grep -q .; then
    echo "Portal publish contains symbolic links." >&2
    exit 1
fi

python3 - "$portal/FuseCP.WebPortal.runtimeconfig.json" <<'PY'
import json
import sys

with open(sys.argv[1], encoding="utf-8") as runtime_config:
    tfm = json.load(runtime_config).get("runtimeOptions", {}).get("tfm")
if tfm != "net10.0":
    raise SystemExit(f"{sys.argv[1]} does not target net10.0.")
PY

deb_file="$output/fusecp-portal_${version}_amd64.deb"
rpm_file="$output/fusecp-portal_${version}_x86_64.rpm"
if [ "${#version}" -gt 200 ]; then
    version_digest=$(printf '%s' "$version" | sha256sum)
    version_digest=${version_digest%% *}
    deb_file="$output/fusecp-portal_${version_digest}_amd64.deb"
    rpm_file="$output/fusecp-portal_${version_digest}_x86_64.rpm"
fi
if [ -e "$deb_file" ] || [ -e "$rpm_file" ]; then
    echo "Package output already exists; refusing to overwrite it." >&2
    exit 1
fi

payload="$work/payload"
deb="$work/deb"
top="$work/rpmbuild"
mkdir -p "$payload/usr/lib/fusecp/portal/bin_dotnet" \
    "$payload/usr/lib/systemd/system" \
    "$payload/var/lib/fusecp/portal" \
    "$deb/DEBIAN" \
    "$top/BUILD" "$top/BUILDROOT" "$top/RPMS" "$top/SOURCES" "$top/SPECS" "$top/SRPMS" "$top/tmp"

cp -a "$portal/." "$payload/usr/lib/fusecp/portal/bin_dotnet/"
find "$payload" -type d -exec chmod 755 {} +
find "$payload" -type f -exec chmod 644 {} +
chmod 755 "$payload/usr/lib/fusecp/portal/bin_dotnet/FuseCP.WebPortal"

cat > "$payload/usr/lib/systemd/system/fusecp-portal.service" <<'EOF'
[Unit]
Description=FuseCP Portal
After=network.target

[Service]
Type=notify
User=fusecp-portal
Group=fusecp-portal
WorkingDirectory=/usr/lib/fusecp/portal/bin_dotnet
ExecStart=/usr/lib/fusecp/portal/bin_dotnet/FuseCP.WebPortal
Restart=on-failure

[Install]
WantedBy=multi-user.target
EOF

cp -a "$payload/." "$deb/"

cat > "$deb/DEBIAN/control" <<EOF
Package: fusecp-portal
Version: $(bash "$source_root/LinuxServer/package-version.sh" "$version")
Section: web
Priority: optional
Architecture: amd64
Maintainer: Simon Egli <simon.jakob.egli@gmail.com>
Homepage: https://www.fusecp.com
Depends: fusecp-installer (>= $(bash "$source_root/LinuxServer/package-version.sh" "$version")), libc6, libgcc-s1, libstdc++6, libicu70 | libicu72 | libicu74 | libicu76 | libicu78, systemd
Description: FuseCP Portal
 Web-based control panel for FuseCP hosting control panel.
EOF

for hook in preinst postinst prerm postrm; do
    printf '#!/bin/sh\nset -eu\n' > "$deb/DEBIAN/$hook"
done
chmod 755 "$deb/DEBIAN/"{preinst,postinst,prerm,postrm}
dpkg-deb --root-owner-group -Zzstd -z6 --build "$deb" "$deb_file"

spec="$top/SPECS/fusecp-portal.spec"
cat > "$spec" <<EOF
Name: fusecp-portal
Version: $(bash "$source_root/LinuxServer/package-version.sh" "$version")
Release: 1
Summary: FuseCP Portal
License: GPL-3.0-or-later
URL: https://www.fusecp.com
BuildArch: x86_64
AutoReqProv: no
Requires: fusecp-installer >= $(bash "$source_root/LinuxServer/package-version.sh" "$version"), glibc, libgcc, libstdc++, libicu, systemd
%global __os_install_post %{nil}

%description
Web-based control panel for FuseCP hosting control panel.

%install
mkdir -p "%{buildroot}"
cp -a "%{_fusecp_payload}/." "%{buildroot}/"

%files
%dir /usr/lib/fusecp
%dir /usr/lib/fusecp/portal
/usr/lib/fusecp/portal/bin_dotnet
/usr/lib/systemd/system/fusecp-portal.service
%dir /var/lib/fusecp
%dir /var/lib/fusecp/portal
EOF

rpmbuild --define "_topdir $top" --define "_fusecp_payload $payload" \
    --define "_tmppath $top/tmp" \
    --define "_build_name_fmt %{ARCH}/%{NAME}.%{ARCH}.rpm" \
    --define "_binary_payload w6.zstdio" --buildroot "$top/BUILDROOT/package" --target x86_64 -bb "$spec"
rpm_built="$top/RPMS/x86_64/fusecp-portal.x86_64.rpm"
[ -f "$rpm_built" ] || { echo "RPM build did not produce the expected package." >&2; exit 1; }
cp "$rpm_built" "$rpm_file"

echo "Built $deb_file and $rpm_file."