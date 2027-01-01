#!/usr/bin/env bash
set -euo pipefail

if [ "$#" -ne 2 ]; then
    echo "Usage: build-core-package.sh VERSION OUTPUT_DIR" >&2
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

# Stamp component identity before publishing: these projects suppress
# SDK-generated assembly attributes (GenerateAssemblyInfo=false) and
# FuseCP/Sources/VersionInfo.cs carries checked-in placeholders, so /p:Version
# alone never reaches the binaries. The CI checkout is disposable; the Windows
# orchestrated build rewrites this file the same way during release builds.
version_info="$repository_root/FuseCP/Sources/VersionInfo.cs"
core_version="${version%%-*}"
sed -i -E \
    -e "s/AssemblyFileVersion\(\"[^\"]*\"\)/AssemblyFileVersion(\"${core_version}.0\")/" \
    -e "s/AssemblyInformationalVersion\(\"[^\"]*\"\)/AssemblyInformationalVersion(\"${version}\")/" \
    -e "s/AssemblyVersion\(\"[^\"]*\"\)/AssemblyVersion(\"${core_version}.0\")/" \
    "$version_info"

dotnet publish "$repository_root/FuseCP/Sources/FuseCP.Core/FuseCP.Core.csproj" \
    --configuration Release --runtime linux-x64 --self-contained false --output "$enterprise" \
    -p:FuseCPEnterprisePublish=true

for file in FuseCP.Core.dll FuseCP.Core.runtimeconfig.json; do
    [ -f "$enterprise/$file" ] || { echo "Enterprise publish is missing $file." >&2; exit 1; }
done

if find "$enterprise" -type l -print -quit | grep -q .; then
    echo "Enterprise publish contains symbolic links." >&2
    exit 1
fi

python3 - "$enterprise/FuseCP.Core.runtimeconfig.json" <<'PY'
import json
import sys

with open(sys.argv[1], encoding="utf-8") as runtime_config:
    tfm = json.load(runtime_config).get("runtimeOptions", {}).get("tfm")
if tfm != "net10.0":
    raise SystemExit(f"{sys.argv[1]} does not target net10.0.")
PY

# Declare the .NET shared framework packages this framework-dependent payload needs.
# The version comes from the published runtimeconfig.json so the declared dependencies
# can never drift from the target framework; the hint lines in provision-core.sh mirror
# these package names. dpkg/rpm then pull (or refuse) the runtimes at install time.
runtime_tfm=$(python3 - "$enterprise/FuseCP.Core.runtimeconfig.json" <<'PY'
import json
import re
import sys

with open(sys.argv[1], encoding="utf-8") as runtime_config:
    tfm = json.load(runtime_config).get("runtimeOptions", {}).get("tfm", "")
match = re.match(r"net(\d+)\.(\d+)", tfm)
if not match:
    raise SystemExit(f"{sys.argv[1]} does not declare a netX.Y target framework: {tfm}")
print(match.group(1) + "." + match.group(2))
PY
)
runtime_depends="dotnet-runtime-${runtime_tfm}.0, aspnetcore-runtime-${runtime_tfm}.0"

deb_file="$output/fusecp-core_${version}_amd64.deb"
rpm_file="$output/fusecp-core_${version}_x86_64.rpm"
if [ "${#version}" -gt 200 ]; then
    version_digest=$(printf '%s' "$version" | sha256sum)
    version_digest=${version_digest%% *}
    deb_file="$output/fusecp-core_${version_digest}_amd64.deb"
    rpm_file="$output/fusecp-core_${version_digest}_x86_64.rpm"
fi
if [ -e "$deb_file" ] || [ -e "$rpm_file" ]; then
    echo "Package output already exists; refusing to overwrite it." >&2
    exit 1
fi

# Secret-hygiene guard. A fresh-checkout project graph can pull referenced
# projects' config content files into the publish output (appsettings.json
# with dev credentials, Web.Net6.config, WsePolicyCache.Config). The Linux
# Enterprise service is configured through root-only environment drop-ins and
# runs without config files, so strip them before packaging and re-assert.
strip_publish_configs() {
    dir=$1
    found=$(find "$dir" -maxdepth 1 -type f \( -name 'appsettings*.json' -o -name Web.config -o -name Web.Net6.config -o -name WsePolicyCache.Config \) -print)
    [ -z "$found" ] && return 0
    echo "Removing config file(s) from the publish output (the service is configured via environment drop-ins):"
    printf '%s\n' "$found"
    printf '%s\n' "$found" | while IFS= read -r f; do rm -f "$f"; done
}
strip_publish_configs "$enterprise"
leaked_configs=$(find "$enterprise" -maxdepth 1 -type f \( -name 'appsettings*.json' -o -name Web.config -o -name Web.Net6.config -o -name WsePolicyCache.Config \) -print)
if [ -n "$leaked_configs" ]; then
    echo "Enterprise publish still contains config file(s) after sanitization:" >&2
    printf '%s\n' "$leaked_configs" >&2
    exit 1
fi

payload="$work/payload"
deb="$work/deb"
top="$work/rpmbuild"
mkdir -p "$payload/usr/lib/fusecp/core/bin_dotnet" \
    "$payload/usr/lib/systemd/system" \
    "$payload/usr/local/sbin" \
    "$payload/var/lib/fusecp/enterprise" \
    "$deb/DEBIAN" \
    "$top/BUILD" "$top/BUILDROOT" "$top/RPMS" "$top/SOURCES" "$top/SPECS" "$top/SRPMS" "$top/tmp"

cp -a "$enterprise/." "$payload/usr/lib/fusecp/core/bin_dotnet/"
find "$payload" -type d -exec chmod 755 {} +
find "$payload" -type f -exec chmod 644 {} +
for executable in \
    "$payload/usr/lib/fusecp/core/bin_dotnet/FuseCP.Core" \
    "$payload/usr/lib/fusecp/core/bin_dotnet/FuseCP.Core.Data.NetCore" \
    "$payload/usr/lib/fusecp/core/bin_dotnet/FuseCP.Agent"; do
    if [ -f "$executable" ]; then chmod 755 "$executable"; fi
done

# Secret-hygiene guard: no shipped text file may contain credential-looking
# values (the config-file strip above runs before the payload copy).
if grep -rIlE 'pwd=[^ ;]|Password=[^ ;]|"CryptoKey"[[:space:]]*:[[:space:]]*"[^"]' "$payload/usr/lib/fusecp/core" 2>/dev/null | grep -q .; then
    echo "Enterprise payload contains secret-bearing configuration; refusing to build." >&2
    grep -rIlE 'pwd=[^ ;]|Password=[^ ;]|"CryptoKey"[[:space:]]*:[[:space:]]*"[^"]' "$payload/usr/lib/fusecp/core" 2>/dev/null >&2
    exit 1
fi

# Bundle the provisioning script and the idempotent schema scripts for every
# supported database engine so the maintainer scripts can fully provision a
# fresh host. Each schema script is the canonical generated copy; fail the build
# if it drifted from the copy that the EF migrations tooling regenerates.
for sql_type in postgresql mysql sqlserver sqlite; do
    case "$sql_type" in
        postgresql) sql_mig_dir=PostgreSql ;;
        mysql) sql_mig_dir=MySql ;;
        sqlserver) sql_mig_dir=SqlServer ;;
        sqlite) sql_mig_dir=Sqlite ;;
    esac
    sql_src="$repository_root/FuseCP/Database/install.$sql_type.sql"
    sql_mig="$repository_root/FuseCP/Sources/FuseCP.Core.Data/Migrations/$sql_mig_dir/install.$sql_type.sql"
    [ -f "$sql_src" ] || { echo "Missing $sql_src." >&2; exit 1; }
    [ -f "$sql_mig" ] || { echo "Missing $sql_mig." >&2; exit 1; }
    cmp -s "$sql_src" "$sql_mig" || { echo "install.$sql_type.sql copies differ; regenerate the migration script." >&2; exit 1; }
    install -m 644 "$sql_src" "$payload/usr/lib/fusecp/core/install.$sql_type.sql"
done
install -m 755 "$script_dir/provision-core.sh" "$payload/usr/lib/fusecp/core/provision-core.sh"

cat > "$payload/usr/lib/systemd/system/fusecp-core.service" <<'EOF'
[Unit]
Description=FuseCP Core
After=network.target postgresql.service

[Service]
# Type=simple: the Enterprise binary does not send an sd_notify READY
# message, so Type=notify would time out every start.
Type=simple
User=fusecp-core
Group=fusecp-core
WorkingDirectory=/usr/lib/fusecp/core/bin_dotnet
ExecStart=/usr/lib/fusecp/core/bin_dotnet/FuseCP.Core
Restart=on-failure

[Install]
WantedBy=multi-user.target
EOF

cp -a "$payload/." "$deb/"

cat > "$deb/DEBIAN/control" <<EOF
Package: fusecp-core
Conflicts: fusecp-enterprise
Replaces: fusecp-enterprise
Version: $(bash "$source_root/LinuxServer/package-version.sh" "$version")
Section: web
Priority: optional
Architecture: amd64
Maintainer: Simon Egli <simon.jakob.egli@gmail.com>
Homepage: https://www.fusecp.com
Depends: libc6, libgcc-s1, libstdc++6, libicu70 | libicu72 | libicu74 | libicu76 | libicu78, systemd, postgresql, ${runtime_depends}
Description: FuseCP Core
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

# Source confmodule at the top level, before any function or case statement.
# When no debconf frontend is running yet, sourcing confmodule re-execs this
# script through the frontend; that re-exec must see this script's real
# positional parameters ($1 = action, $2 = previously installed version). If we
# sourced confmodule inside configure_database below, "$@" there would be the
# function's own empty argument list and the re-exec would lose the action.
if [ -r /usr/share/debconf/confmodule ]; then
    # shellcheck disable=SC1091
    . /usr/share/debconf/confmodule
fi

action=${1:-}
previous=${2:-}

# On a first install, ask the administrator which database engine to use and
# how to reach it. The answers are stored in /etc/fusecp/enterprise-db.conf and
# consumed by provision-core.sh. Non-interactive installs (or systems
# without debconf) fall back to the local PostgreSQL defaults.
configure_database() {
    conf=/etc/fusecp/enterprise-db.conf
    [ -f "$conf" ] && return 0

    db_type=postgresql-local
    db_host=
    db_port=
    db_name=FuseCP
    db_user=
    db_password=

    if command -v db_input >/dev/null 2>&1; then
        db_input high fusecp-core/database-type || true
        db_input high fusecp-core/database-host || true
        db_input medium fusecp-core/database-port || true
        db_input medium fusecp-core/database-name || true
        db_input medium fusecp-core/database-user || true
        db_input medium fusecp-core/database-password || true
        db_go || true

        RET=
        db_get fusecp-core/database-type || true
        db_type=${RET:-$db_type}
        RET=
        db_get fusecp-core/database-host || true
        db_host=${RET:-}
        RET=
        db_get fusecp-core/database-port || true
        db_port=${RET:-}
        RET=
        db_get fusecp-core/database-name || true
        db_name=${RET:-$db_name}
        RET=
        db_get fusecp-core/database-user || true
        db_user=${RET:-}
        RET=
        db_get fusecp-core/database-password || true
        db_password=${RET:-}
    fi

    mkdir -p /etc/fusecp
    cat > "$conf" <<CONF
FUSECP_DB_TYPE=$db_type
FUSECP_DB_HOST=$db_host
FUSECP_DB_PORT=$db_port
FUSECP_DB_NAME=$db_name
FUSECP_DB_USER=$db_user
FUSECP_DB_PASSWORD=$db_password
CONF
    chmod 600 "$conf"
}

case "$action" in
    configure)
        # $previous is the previously installed version; empty on a first install.
        if [ -z "$previous" ]; then
            configure_database
            /usr/lib/fusecp/core/provision-core.sh configure fresh
        else
            /usr/lib/fusecp/core/provision-core.sh configure upgrade
        fi
        ;;
    abort-upgrade|abort-install|disappear)
        # Provisioning is additive and idempotent; nothing to roll back.
        ;;
    *)
        echo "postinst: unknown action '$action'" >&2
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
        /usr/lib/fusecp/core/provision-core.sh remove || true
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

# debconf questions asked on a first install. They let the administrator choose
# the database engine and, for remote engines, the connection details. The
# answers are written to /etc/fusecp/enterprise-db.conf by the postinst.
cat > "$deb/DEBIAN/templates" <<'EOF'
Template: fusecp-core/database-type
Type: select
Choices: postgresql-local, postgresql-remote, mysql, mariadb, sqlserver, sqlite
Default: postgresql-local
Description: Database engine for the FuseCP Core.
 Select the database that will store the FuseCP configuration and hosting
 data. "postgresql-local" provisions a local PostgreSQL server; the other
 options connect to a database you manage. The "sqlite" choice is intended
 for development and testing only; it does not support concurrent writes
 from multiple administrators and must not be used on production servers.

Template: fusecp-core/database-host
Type: string
Default:
Description: Database server host.
 Hostname or IP address of the database server. Leave empty for a local
 PostgreSQL server or a SQLite file.

Template: fusecp-core/database-port
Type: string
Default:
Description: Database server port.
 Port of the database server. Leave empty to use the engine default.

Template: fusecp-core/database-name
Type: string
Default: FuseCP
Description: Database name.
 Name of the database, or the SQLite database file path, used by FuseCP.

Template: fusecp-core/database-user
Type: string
Default:
Description: Database user.
 Account used to connect to the database. Leave empty for local PostgreSQL
 peer authentication.

Template: fusecp-core/database-password
Type: password
Description: Database password.
 Password for the database user. Leave empty for local PostgreSQL peer
 authentication or when no password is required.
EOF
chmod 755 "$deb/DEBIAN/"{preinst,postinst,prerm,postrm}
dpkg-deb --root-owner-group -Zzstd -z6 --build "$deb" "$deb_file"

spec="$top/SPECS/fusecp-core.spec"
cat > "$spec" <<EOF
Name: fusecp-core
Obsoletes: fusecp-enterprise
Provides: fusecp-enterprise
Version: $(bash "$source_root/LinuxServer/package-version.sh" "$version")
Release: 1
Summary: FuseCP Core
License: GPL-3.0-or-later
URL: https://www.fusecp.com
BuildArch: x86_64
AutoReqProv: no
Requires: glibc, libgcc, libstdc++, libicu, systemd, postgresql, ${runtime_depends}
%global __os_install_post %{nil}

%description
Core business logic and management server for FuseCP hosting control panel.

%install
mkdir -p "%{buildroot}"
cp -a "%{_fusecp_payload}/." "%{buildroot}/"

%files
%dir /usr/lib/fusecp
%dir /usr/lib/fusecp/core
/usr/lib/fusecp/core/bin_dotnet
/usr/lib/fusecp/core/provision-core.sh
/usr/lib/fusecp/core/install.postgresql.sql
/usr/lib/fusecp/core/install.mysql.sql
/usr/lib/fusecp/core/install.sqlserver.sql
/usr/lib/fusecp/core/install.sqlite.sql
/usr/lib/systemd/system/fusecp-core.service
%dir /var/lib/fusecp
%dir /var/lib/fusecp/enterprise

%post
if [ "\$1" = "1" ]; then
    /usr/lib/fusecp/core/provision-core.sh configure fresh
else
    /usr/lib/fusecp/core/provision-core.sh configure upgrade
fi

%preun
if [ "\$1" = "0" ]; then
    /usr/lib/fusecp/core/provision-core.sh remove
fi
EOF

rpmbuild --define "_topdir $top" --define "_fusecp_payload $payload" \
    --define "_tmppath $top/tmp" \
    --define "_build_name_fmt %{ARCH}/%{NAME}.%{ARCH}.rpm" \
    --define "_binary_payload w6.zstdio" --buildroot "$top/BUILDROOT/package" --target x86_64 -bb "$spec"
rpm_built="$top/RPMS/x86_64/fusecp-core.x86_64.rpm"
[ -f "$rpm_built" ] || { echo "RPM build did not produce the expected package." >&2; exit 1; }
cp "$rpm_built" "$rpm_file"

echo "Built $deb_file and $rpm_file."
