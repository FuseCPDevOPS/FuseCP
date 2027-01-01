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

dotnet publish "$repository_root/FuseCP/Sources/FuseCP.WebPortal/FuseCP.WebPortal.csproj" \
    --configuration Release --runtime linux-x64 --self-contained false --output "$portal" \
    -p:FuseCPEmbeddedPortalPublish=true -p:ErrorOnDuplicatePublishOutputFiles=false
dotnet publish "$repository_root/FuseCP/Sources/FuseCP.WebPortal/DesktopModules/FuseCP/FuseCP.Portal.Modules.csproj" \
    --configuration Release --runtime linux-x64 --self-contained false --output "$modules" \
    -p:FuseCPEmbeddedPortalPublish=true -p:BuildProjectReferences=false
cp "$modules/FuseCP.Portal.Modules.dll" "$portal/"
mkdir -p "$portal/DesktopModules"
cp -a "$modules/DesktopModules/." "$portal/DesktopModules/"
cp "$repository_root/FuseCP/Sources/FuseCP.WebPortal/Core.Web.config" "$portal/Web.config"
# Forms Authentication must not require SSL in the Linux payload: WebFormsForCore
# cannot report IsSecureConnection on Kestrel (no IsHttps handling anywhere in
# the library; the base WorkerRequest.IsSecure() is false), so its "valid ticket
# over non-SSL" rejection would fail every login even behind real TLS. The
# package therefore ships requireSSL="false" and gets transport secrecy from the
# provisioned HTTPS binding (self-signed by default, replaceable - see README).
# Windows/IIS keeps requireSSL="true": IIS reports the secure connection natively.
sed -i 's/requireSSL="true"/requireSSL="false"/' "$portal/Web.config"

# Secret hygiene: the portal project publishes its development appsettings.json,
# which carries a development CryptoKey and a connection string containing a
# password. The package must not ship those values; replace the published file
# with a secret-free version. Production configuration (Enterprise location,
# listen URL, crypto) is provisioned separately, not through this file. The
# fallback port matches the Windows installer's Portal WebSitePort default
# (9001); provisioning overrides it via the 49-listen.conf drop-in.
cat > "$portal/appsettings.json" <<'APPSETTINGS'
{
    "applicationUrls": "http://localhost:9001",
    "exposeWebServices": "all",
    "TraceLevel": "Off",
    "EnterpriseServer": {
        "CryptoKey": "",
        "EncryptionEnabled": false,
        "ServerRequestTimeout": 3600,
        "ConnectionString": "",
        "WebApplicationsPath": "~/WebApplications"
    },
    "Scheduler": {
        "Enabled": true
    }
}
APPSETTINGS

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

# Declare the .NET shared framework packages this framework-dependent payload needs.
# The version comes from the published runtimeconfig.json so the declared dependencies
# can never drift from the target framework; the hint lines in provision-portal.sh mirror
# these package names. dpkg/rpm then pull (or refuse) the runtimes at install time.
runtime_tfm=$(python3 - "$portal/FuseCP.WebPortal.runtimeconfig.json" <<'PY'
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
install -m 755 "$script_dir/provision-portal.sh" "$payload/usr/lib/fusecp/portal/provision-portal.sh"

cat > "$payload/usr/lib/systemd/system/fusecp-portal.service" <<'EOF'
[Unit]
Description=FuseCP Portal
After=network.target

[Service]
# Type=simple: the Portal binary does not send an sd_notify READY
# message, so Type=notify would time out every start.
Type=simple
User=fusecp-portal
Group=fusecp-portal
WorkingDirectory=/usr/lib/fusecp/portal/bin_dotnet
ExecStart=/usr/lib/fusecp/portal/bin_dotnet/FuseCP.WebPortal
Restart=on-failure
# .NET named mutexes on Linux need a writable XDG runtime directory; service
# accounts have no /run/user/<uid>, so WebForms page compilation fails with
# "The system cannot open the device or file specified" without this.
RuntimeDirectory=fusecp-portal
RuntimeDirectoryMode=0700
Environment=XDG_RUNTIME_DIR=/run/fusecp-portal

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
Depends: libc6, libgcc-s1, libstdc++6, libicu70 | libicu72 | libicu74 | libicu76 | libicu78, systemd, ${runtime_depends}
Description: FuseCP Portal
 Web-based control panel for FuseCP hosting control panel.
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
# sourced confmodule inside configure_enterprise_url below, "$@" there would be
# the function's own empty argument list and the re-exec would lose the action.
if [ -r /usr/share/debconf/confmodule ]; then
    # shellcheck disable=SC1091
    . /usr/share/debconf/confmodule
fi

action=${1:-}
previous=${2:-}

# On a first install, ask the administrator where the Enterprise server lives.
# The answer is stored in /etc/fusecp/portal.conf and consumed by
# provision-portal.sh. Non-interactive installs (or systems without debconf)
# fall back to the installer's default, http://localhost:9002.
configure_enterprise_url() {
    conf=/etc/fusecp/portal.conf
    [ -f "$conf" ] && return 0

    enterprise_url=http://localhost:9002

    if command -v db_input >/dev/null 2>&1; then
        db_input high fusecp-portal/enterprise-server-url || true
        db_go || true

        RET=
        db_get fusecp-portal/enterprise-server-url || true
        enterprise_url=${RET:-$enterprise_url}
    fi

    mkdir -p /etc/fusecp
    cat > "$conf" <<CONF
FUSECP_ENTERPRISE_SERVER_URL=$enterprise_url
CONF
    chmod 600 "$conf"
}

case "$action" in
    configure)
        # $previous is the previously installed version; empty on a first install.
        if [ -z "$previous" ]; then
            configure_enterprise_url
            /usr/lib/fusecp/portal/provision-portal.sh configure fresh
        else
            /usr/lib/fusecp/portal/provision-portal.sh configure upgrade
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
        # kept in use. The account, runtime directory, and configuration are
        # kept.
        /usr/lib/fusecp/portal/provision-portal.sh remove || true
        ;;
    *)
        ;;
esac
exit 0
EOF

cat > "$deb/DEBIAN/postrm" <<'EOF'
#!/bin/sh
set -eu
# Data (service account, runtime directory, configuration) is intentionally
# kept after removal or purge so nothing is lost; removing it is an explicit
# administrative decision.
exit 0
EOF

# debconf question asked on a first install. The answer is written to
# /etc/fusecp/portal.conf by the postinst.
cat > "$deb/DEBIAN/templates" <<'EOF'
Template: fusecp-portal/enterprise-server-url
Type: string
Default: http://localhost:9002
Description: Enterprise server location.
 The base URL of the FuseCP Core this Portal connects to, for
 example http://enterprise.example.com:9002. The Portal reads this location
 from App_Data/SiteSettings.config.
EOF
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
Requires: glibc, libgcc, libstdc++, libicu, systemd, ${runtime_depends}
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
/usr/lib/fusecp/portal/provision-portal.sh
/usr/lib/systemd/system/fusecp-portal.service
%dir /var/lib/fusecp
%dir /var/lib/fusecp/portal

%post
if [ "\$1" = "1" ]; then
    /usr/lib/fusecp/portal/provision-portal.sh configure fresh
else
    /usr/lib/fusecp/portal/provision-portal.sh configure upgrade
fi

%preun
if [ "\$1" = "0" ]; then
    /usr/lib/fusecp/portal/provision-portal.sh remove
fi
EOF

rpmbuild --define "_topdir $top" --define "_fusecp_payload $payload" \
    --define "_tmppath $top/tmp" \
    --define "_build_name_fmt %{ARCH}/%{NAME}.%{ARCH}.rpm" \
    --define "_binary_payload w6.zstdio" --buildroot "$top/BUILDROOT/package" --target x86_64 -bb "$spec"
rpm_built="$top/RPMS/x86_64/fusecp-portal.x86_64.rpm"
[ -f "$rpm_built" ] || { echo "RPM build did not produce the expected package." >&2; exit 1; }
cp "$rpm_built" "$rpm_file"

echo "Built $deb_file and $rpm_file."
