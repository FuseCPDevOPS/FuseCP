#!/usr/bin/env bash
set -euo pipefail

if [ "$#" -ne 2 ]; then
    echo "Usage: build-embedded-portal.sh VERSION BUNDLE_DIR" >&2
    exit 2
fi

version=$1
bundle=$2
script_dir=$(cd "$(dirname "$0")" && pwd -P)
source_root=$(cd "$script_dir/.." && pwd -P)
repository_root=$(cd "$source_root/../.." && pwd -P)

bash "$source_root/LinuxServer/package-version.sh" "$version" >/dev/null

mkdir -p "$(dirname "$bundle")"

work=$(mktemp -d "${RUNNER_TEMP:-${TMPDIR:-/tmp}}/fusecp-linux-portal-build.XXXXXX")
trap 'rm -rf "$work"' EXIT

portal="$work/portal"
modules="$work/portal-modules"
enterprise="$work/enterprise"
installer="$work/installer"
recovery="$work/recovery"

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
# Same Linux constraint as build-portal-package.sh: WebFormsForCore cannot report
# IsSecureConnection on Kestrel, so requireSSL="true" would reject every login
# even behind TLS. Ship requireSSL="false"; transport secrecy comes from the
# HTTPS binding. See README "Portal deployment and certificates".
sed -i 's/requireSSL="true"/requireSSL="false"/' "$portal/Web.config"
# Secret hygiene: replace the published development appsettings.json (dev
# CryptoKey, connection string with a password) with a secret-free version.
cat > "$portal/appsettings.json" <<'APPSETTINGS'
{
    "applicationUrls": "http://localhost:9005",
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
dotnet publish "$repository_root/FuseCP/Sources/FuseCP.EnterpriseServer/FuseCP.EnterpriseServer.csproj" \
    --configuration Release --runtime linux-x64 --self-contained false --output "$enterprise" \
    -p:FuseCPEnterprisePublish=true
# Secret-hygiene guard: a fresh-checkout project graph can pull referenced
# projects' config content files into the publish output. The embedded
# Enterprise is configured by the installer, so strip them and re-assert.
strip_publish_configs() {
    dir=$1
    found=$(find "$dir" -maxdepth 1 -type f \( -name 'appsettings*.json' -o -name Web.config -o -name Web.Net6.config -o -name WsePolicyCache.Config \) -print)
    [ -z "$found" ] && return 0
    echo "Removing config file(s) from the publish output (configured by the installer):"
    printf '%s\n' "$found"
    printf '%s\n' "$found" | while IFS= read -r f; do rm -f "$f"; done
}
strip_publish_configs "$enterprise"
leaked_configs=$(find "$enterprise" -maxdepth 1 -type f \( -name 'appsettings*.json' -o -name Web.config -o -name Web.Net6.config -o -name WsePolicyCache.Config \) -print)
if [ -n "$leaked_configs" ]; then
    echo "Embedded Enterprise publish still contains config file(s) after sanitization:" >&2
    printf '%s\n' "$leaked_configs" >&2
    exit 1
fi
dotnet publish "$repository_root/FuseCP.Installer/Sources/FuseCP.UniversalInstaller/FuseCP.UniversalInstaller.csproj" \
    --configuration Release --runtime linux-x64 --self-contained true --output "$installer" \
    -p:InstallerTargetFramework=net10.0 -p:InstallerConsoleOnly=true -p:EmbedReferences=false
dotnet publish "$repository_root/FuseCP/Sources/FuseCP.Providers.OS.Unix/FuseCP.Providers.OS.Unix.csproj" \
    --configuration Release --runtime linux-x64 --self-contained false --output "$installer/Providers/OS"
dotnet publish "$repository_root/FuseCP.Installer/Sources/FuseCP.UniversalInstaller/FuseCP.UniversalInstaller.csproj" \
    --configuration Release --runtime linux-x64 --self-contained false --output "$recovery" \
    -p:InstallerTargetFramework=net10.0 -p:InstallerConsoleOnly=true -p:EmbedReferences=false
dotnet build "$repository_root/FuseCP.Installer/Sources/FuseCP.Setup/FuseCP.Setup.csproj" \
    --configuration Release -p:InstallerTargetFramework=net10.0 -p:InstallerConsoleOnly=true -p:EmbedReferences=true
setup="$repository_root/FuseCP.Installer/Sources/FuseCP.Setup/bin/Release/net10.0/Setup2.dll"
bash "$source_root/LinuxPortal/build-embedded-portal-bundle.sh" \
    "$version" "$portal" "$enterprise" "$installer" "$recovery" "$setup" "$bundle"