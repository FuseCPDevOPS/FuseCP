#!/usr/bin/env bash
set -euo pipefail

if [ "$#" -ne 2 ]; then
    echo "Usage: build-enterprise-package.sh VERSION OUTPUT_DIR" >&2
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

work=$(mktemp -d "${RUNNER_TEMP:-${TMPDIR:-/tmp}}/fusecp-linux-enterprise-build.XXXXXX")
trap 'rm -rf "$work"' EXIT

enterprise="$work/enterprise"

dotnet publish "$repository_root/FuseCP/Sources/FuseCP.EnterpriseServer/FuseCP.EnterpriseServer.csproj" \
    --configuration Release --runtime linux-x64 --self-contained false --output "$enterprise" \
    -p:FuseCPEnterprisePublish=true

for file in FuseCP.EnterpriseServer.dll FuseCP.EnterpriseServer.runtimeconfig.json; do
    [ -f "$enterprise/$file" ] || { echo "Enterprise publish is missing $file." >&2; exit 1; }
done

if find "$enterprise" -type l -print -quit | grep -q .; then
    echo "Enterprise publish contains symbolic links." >&2
    exit 1
fi

python3 - "$enterprise/FuseCP.EnterpriseServer.runtimeconfig.json" <<'PY'
import json
import sys

with open(sys.argv[1], encoding="utf-8") as runtime_config:
    tfm = json.load(runtime_config).get("runtimeOptions", {}).get("tfm")
if tfm != "net10.0":
    raise SystemExit(f"{sys.argv[1]} does not target net10.0.")
PY

deb_file="$output/fusecp-enterprise_${version}_amd64.deb"
rpm_file="$output/fusecp-enterprise_${version}_x86_64.rpm"
if [ "${#version}" -gt 200 ]; then
    version_digest=$(printf '%s' "$version" | sha256sum)
    version_digest=${version_digest%% *}
    deb_file="$output/fusecp-enterprise_${version_digest}_amd64.deb"
    rpm_file="$output/fusecp-enterprise_${version_digest}_x86_64.rpm"
fi
if [ -e "$deb_file" ] || [ -e "$rpm_file" ]; then
    echo "Package output already exists; refusing to overwrite it." >&2
    exit 1
fi

payload="$work/payload"
deb="$work/deb"
top="$work/rpmbuild"
mkdir -p "$payload/usr/lib/fusecp/enterprise/bin_dotnet" \
    "$payload/usr/lib/systemd/system" \
    "$payload/usr/local/sbin" \
    "$payload/var/lib/fusecp/enterprise" \
    "$payload/var/lib/fusecp/certificate-authority" \
    "$deb/DEBIAN" \
    "$top/BUILD" "$top/BUILDROOT" "$top/RPMS" "$top/SOURCES" "$top/SPECS" "$top/SRPMS" "$top/tmp"

cp -a "$enterprise/." "$payload/usr/lib/fusecp/enterprise/bin_dotnet/"
find "$payload" -type d -exec chmod 755 {} +
find "$payload" -type f -exec chmod 644 {} +
for executable in \
    "$payload/usr/lib/fusecp/enterprise/bin_dotnet/FuseCP.EnterpriseServer" \
    "$payload/usr/lib/fusecp/enterprise/bin_dotnet/FuseCP.EnterpriseServer.Data.NetCore" \
    "$payload/usr/lib/fusecp/enterprise/bin_dotnet/FuseCP.Server"; do
    if [ -f "$executable" ]; then chmod 755 "$executable"; fi
done

# Bundle the provisioning script and the idempotent PostgreSQL schema script so
# the maintainer scripts can fully provision a fresh host. The schema script is
# the canonical generated copy; fail the build if it drifted from the copy that
# the EF migrations tooling regenerates.
sql_src="$repository_root/FuseCP/Database/install.postgresql.sql"
sql_mig="$repository_root/FuseCP/Sources/FuseCP.EnterpriseServer.Data/Migrations/PostgreSql/install.postgresql.sql"
[ -f "$sql_src" ] || { echo "Missing $sql_src." >&2; exit 1; }
[ -f "$sql_mig" ] || { echo "Missing $sql_mig." >&2; exit 1; }
cmp -s "$sql_src" "$sql_mig" || { echo "install.postgresql.sql copies differ; regenerate the migration script." >&2; exit 1; }
install -m 644 "$sql_src" "$payload/usr/lib/fusecp/enterprise/install.postgresql.sql"
install -m 755 "$script_dir/provision-enterprise.sh" "$payload/usr/lib/fusecp/enterprise/provision-enterprise.sh"

cat > "$payload/usr/lib/systemd/system/fusecp-enterpriseserver.service" <<'EOF'
[Unit]
Description=FuseCP Enterprise Server
After=network.target postgresql.service

[Service]
Type=notify
User=fusecp-enterprise
Group=fusecp-enterprise
WorkingDirectory=/usr/lib/fusecp/enterprise/bin_dotnet
ExecStart=/usr/lib/fusecp/enterprise/bin_dotnet/FuseCP.EnterpriseServer
Restart=on-failure

[Install]
WantedBy=multi-user.target
EOF

cat > "$payload/usr/local/sbin/fusecp-certificate-signer-setup" <<'EOF'
#!/bin/sh
set -eu
exec /usr/lib/fusecp/installer/FuseCP.Installer --certificate-signer-setup
EOF
chmod 755 "$payload/usr/local/sbin/fusecp-certificate-signer-setup"

cp -a "$payload/." "$deb/"

cat > "$deb/DEBIAN/control" <<EOF
Package: fusecp-enterprise
Version: $(bash "$source_root/LinuxServer/package-version.sh" "$version")
Section: web
Priority: optional
Architecture: amd64
Maintainer: Simon Egli <simon.jakob.egli@gmail.com>
Homepage: https://www.fusecp.com
Depends: fusecp-installer (>= $(bash "$source_root/LinuxServer/package-version.sh" "$version")), libc6, libgcc-s1, libstdc++6, libicu70 | libicu72 | libicu74 | libicu76 | libicu78, systemd, postgresql
Description: FuseCP Enterprise Server
 Core business logic and management server for FuseCP hosting control panel.
EOF

cat > "$deb/DEBIAN/preinst" <<'EOF'
#!/bin/sh
set -eu
# Provisioning happens in postinst, after the new payload is unpacked in place.
exit 0
EOF

cat > "$deb/DEBIAN/postinst" <<'EOF'
#!/bin/sh
set -eu
case "$1" in
    configure)
        # $2 is the previously installed version; empty on a first install.
        if [ -z "${2:-}" ]; then
            /usr/lib/fusecp/enterprise/provision-enterprise.sh configure fresh
        else
            /usr/lib/fusecp/enterprise/provision-enterprise.sh configure upgrade
        fi
        ;;
    abort-upgrade|abort-install|disappear)
        # Provisioning is additive and idempotent; nothing to roll back.
        ;;
    *)
        echo "postinst: unknown action '$1'" >&2
        exit 1
        ;;
esac
exit 0
EOF

cat > "$deb/DEBIAN/prerm" <<'EOF'
#!/bin/sh
set -eu
case "$1" in
    remove)
        # Best effort: stop and disable the service so removed files are not
        # kept in use. The database, role, account, and drop-ins are kept.
        /usr/lib/fusecp/enterprise/provision-enterprise.sh remove || true
        ;;
    *)
        ;;
esac
exit 0
EOF

cat > "$deb/DEBIAN/postrm" <<'EOF'
#!/bin/sh
set -eu
# Data (database, role, service account, configuration drop-ins) is intentionally
# kept after removal or purge so nothing is lost; removing it is an explicit
# administrative decision.
exit 0
EOF
chmod 755 "$deb/DEBIAN/"{preinst,postinst,prerm,postrm}
dpkg-deb --root-owner-group -Zzstd -z6 --build "$deb" "$deb_file"

spec="$top/SPECS/fusecp-enterprise.spec"
cat > "$spec" <<EOF
Name: fusecp-enterprise
Version: $(bash "$source_root/LinuxServer/package-version.sh" "$version")
Release: 1
Summary: FuseCP Enterprise Server
License: GPL-3.0-or-later
URL: https://www.fusecp.com
BuildArch: x86_64
AutoReqProv: no
Requires: fusecp-installer >= $(bash "$source_root/LinuxServer/package-version.sh" "$version"), glibc, libgcc, libstdc++, libicu, systemd, postgresql
%global __os_install_post %{nil}

%description
Core business logic and management server for FuseCP hosting control panel.

%install
mkdir -p "%{buildroot}"
cp -a "%{_fusecp_payload}/." "%{buildroot}/"

%files
%dir /usr/lib/fusecp
%dir /usr/lib/fusecp/enterprise
/usr/lib/fusecp/enterprise/bin_dotnet
/usr/lib/fusecp/enterprise/provision-enterprise.sh
/usr/lib/fusecp/enterprise/install.postgresql.sql
/usr/lib/systemd/system/fusecp-enterpriseserver.service
/usr/local/sbin/fusecp-certificate-signer-setup
%dir /var/lib/fusecp
%dir /var/lib/fusecp/enterprise
%dir /var/lib/fusecp/certificate-authority

%post
if [ "\$1" = "1" ]; then
    /usr/lib/fusecp/enterprise/provision-enterprise.sh configure fresh
else
    /usr/lib/fusecp/enterprise/provision-enterprise.sh configure upgrade
fi

%preun
if [ "\$1" = "0" ]; then
    /usr/lib/fusecp/enterprise/provision-enterprise.sh remove
fi
EOF

rpmbuild --define "_topdir $top" --define "_fusecp_payload $payload" \
    --define "_tmppath $top/tmp" \
    --define "_build_name_fmt %{ARCH}/%{NAME}.%{ARCH}.rpm" \
    --define "_binary_payload w6.zstdio" --buildroot "$top/BUILDROOT/package" --target x86_64 -bb "$spec"
rpm_built="$top/RPMS/x86_64/fusecp-enterprise.x86_64.rpm"
[ -f "$rpm_built" ] || { echo "RPM build did not produce the expected package." >&2; exit 1; }
cp "$rpm_built" "$rpm_file"

echo "Built $deb_file and $rpm_file."