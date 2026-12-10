#!/usr/bin/env bash
set -euo pipefail

if [ "$#" -ne 7 ]; then
    echo "Usage: build-embedded-portal-bundle.sh VERSION PORTAL_PUBLISH ENTERPRISE_PUBLISH INSTALLER_PUBLISH RECOVERY_PUBLISH SETUP_DLL NEW_BUNDLE_DIR" >&2
    exit 2
fi

version=$1
portal=$2
enterprise=$3
installer=$4
recovery=$5
setup_dll=$6
bundle=$7
package_name="FuseCP-Portal-Embedded-Linux-x64.zip"
enterprise_package_name="FuseCP-EnterpriseServer-Linux-x64.zip"

if ! [[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z]+([.-][0-9A-Za-z]+)*)?$ ]]; then
    echo "Version must be a numeric release version without build metadata." >&2
    exit 2
fi

for directory in "$portal" "$enterprise" "$installer" "$recovery"; do
    [ -d "$directory" ] || { echo "Required publish directory is missing: $directory" >&2; exit 1; }
done
for file in FuseCP.Installer.dll FuseCP.Installer.deps.json FuseCP.Installer.runtimeconfig.json \
    FuseCP.UniversalInstaller.Core.dll Mono.Posix.dll Mono.Unix.dll libMono.Unix.so; do
    [ -f "$recovery/$file" ] || { echo "Recovery publish is missing $file." >&2; exit 1; }
done
[ -f "$setup_dll" ] || { echo "Setup assembly is missing: $setup_dll" >&2; exit 1; }
[ ! -L "$setup_dll" ] || { echo "Setup assembly must not be a symbolic link." >&2; exit 1; }
[ ! -e "$bundle" ] || { echo "Bundle output already exists; refusing to overwrite it: $bundle" >&2; exit 1; }

for file in FuseCP.WebPortal.dll FuseCP.WebPortal.runtimeconfig.json FuseCP.Portal.Modules.dll Web.config; do
    [ -f "$portal/$file" ] || { echo "Portal publish is missing $file." >&2; exit 1; }
done
for file in App_Data/SiteSettings.config Default.aspx DesktopModules/FuseCP/Login.ascx DesktopModules/FuseCP/App_LocalResources/Login.ascx.resx DesktopModules/FuseCP/SkinControls/ThemeScripts.ascx; do
    [ -f "$portal/$file" ] || { echo "Portal publish is missing required web content: $file." >&2; exit 1; }
done
for file in FuseCP.EnterpriseServer.dll FuseCP.EnterpriseServer.runtimeconfig.json; do
    [ -f "$enterprise/$file" ] || { echo "Enterprise publish is missing $file." >&2; exit 1; }
done
for file in FuseCP.Installer FuseCP.Installer.dll FuseCP.Installer.deps.json FuseCP.Installer.runtimeconfig.json; do
    [ -f "$installer/$file" ] || { echo "Installer publish is missing $file." >&2; exit 1; }
done
for file in Providers/OS/FuseCP.Providers.OS.Unix.dll Providers/OS/FuseCP.Providers.OS.Unix.deps.json; do
    [ -f "$installer/$file" ] || { echo "Installer publish is missing $file." >&2; exit 1; }
done

python3 - "$portal/FuseCP.WebPortal.runtimeconfig.json" \
    "$enterprise/FuseCP.EnterpriseServer.runtimeconfig.json" "$recovery/FuseCP.Installer.runtimeconfig.json" \
    "$installer/FuseCP.Installer.deps.json" <<'PY'
import json
import sys

for path in sys.argv[1:4]:
    with open(path, encoding="utf-8") as runtime_config:
        tfm = json.load(runtime_config).get("runtimeOptions", {}).get("tfm")
    if tfm != "net10.0":
        raise SystemExit(f"{path} does not target net10.0.")

with open(sys.argv[4], encoding="utf-8") as deps_file:
    libraries = json.load(deps_file).get("libraries", {})
if any(name.lower().startswith("avalonia") or "universalinstaller.ui.avalonia" in name.lower()
       for name in libraries):
    raise SystemExit("The Linux installer publish contains graphical installer dependencies.")
PY

if find "$portal" "$enterprise" "$installer" "$recovery" -type l -print -quit | grep -q .; then
    echo "Publish payloads must not contain symbolic links." >&2
    exit 1
fi

mkdir "$bundle"
cp -a "$installer/." "$bundle/"

python3 - "$portal" "$enterprise" "$recovery" "$setup_dll" "$bundle/$package_name" \
    "$bundle/$enterprise_package_name" "$bundle/Setup2.dll-Linux-x64.zip" "$version" <<'PY'
import hashlib
import json
import os
import re
import sys
import zipfile

portal, enterprise, recovery, setup_path, archive, enterprise_archive, setup_archive, version = sys.argv[1:]
recovery_files = (
    "FuseCP.Installer.dll",
    "FuseCP.Installer.deps.json",
    "FuseCP.Installer.runtimeconfig.json",
    "FuseCP.UniversalInstaller.Core.dll",
    "Mono.Posix.dll",
    "Mono.Unix.dll",
    "libMono.Unix.so",
)

def add_recovery_payload(package):
    for root, _, files in os.walk(recovery):
        for filename in files:
            path = os.path.join(root, filename)
            relative = os.path.relpath(path, recovery).replace(os.sep, "/")
            if (filename.lower().endswith(".dll") or filename.endswith(".so") or
                re.fullmatch(r".+\.so\.[0-9][0-9.]*", filename) or
                relative in ("FuseCP.Installer.deps.json", "FuseCP.Installer.runtimeconfig.json")):
                package.write(path, "SignerRecovery/" + relative)

def assert_recovery_payload(package):
    names = set(package.namelist())
    missing = [f"SignerRecovery/{name}" for name in recovery_files if f"SignerRecovery/{name}" not in names]
    if missing:
        raise SystemExit(f"Signer recovery payload is incomplete: {', '.join(missing)}")
    if package.testzip() is not None:
        raise SystemExit("Generated package failed ZIP integrity verification.")

with zipfile.ZipFile(archive, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=9) as package:
    for root, _, files in os.walk(portal):
        for filename in files:
            path = os.path.join(root, filename)
            relative = os.path.relpath(path, portal).replace(os.sep, "/")
            package.write(path, "bin_dotnet/" + relative)
    for root, _, files in os.walk(enterprise):
        for filename in files:
            path = os.path.join(root, filename)
            relative = os.path.relpath(path, enterprise).replace(os.sep, "/")
            package.write(path, "EmbeddedEnterprise/bin_dotnet/" + relative)
    add_recovery_payload(package)
    assert_recovery_payload(package)

with zipfile.ZipFile(enterprise_archive, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=9) as package:
    for root, _, files in os.walk(enterprise):
        for filename in files:
            path = os.path.join(root, filename)
            relative = os.path.relpath(path, enterprise).replace(os.sep, "/")
            package.write(path, "bin_dotnet/" + relative)
    add_recovery_payload(package)
    assert_recovery_payload(package)
    names = set(package.namelist())
    required = {
        "bin_dotnet/FuseCP.EnterpriseServer.dll",
        "bin_dotnet/FuseCP.EnterpriseServer.runtimeconfig.json",
    }
    if not required.issubset(names):
        raise SystemExit(f"Standalone Enterprise package is missing required files: {', '.join(sorted(required - names))}")

with zipfile.ZipFile(setup_archive, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=9) as setup_package:
    setup_package.write(setup_path, "Setup2.dll")

digest = hashlib.sha256()
with open(archive, "rb") as package_file:
    for chunk in iter(lambda: package_file.read(1024 * 1024), b""):
        digest.update(chunk)
enterprise_digest = hashlib.sha256()
with open(enterprise_archive, "rb") as package_file:
    for chunk in iter(lambda: package_file.read(1024 * 1024), b""):
        enterprise_digest.update(chunk)
setup_digest = hashlib.sha256()
with open(setup_archive, "rb") as setup_file:
    for chunk in iter(lambda: setup_file.read(1024 * 1024), b""):
        setup_digest.update(chunk)
manifest = [
    {
        "application": "FuseCP",
        "name": "Portal with embedded Enterprise (Experimental)",
        "code": "portal-embedded",
        "platforms": "unix",
        "description": "Experimental fresh interactive Linux systemd installation. Reconfiguration, upgrade, and uninstall are not supported.",
        "fullFile": os.path.basename(archive),
        "fullSha256": digest.hexdigest(),
        "installerPath": "Setup2.dll",
        "installerType": "FuseCP.Setup.PortalEmbedded200",
        "version": "v" + version,
        "beta": True
    },
    {
        "application": "FuseCP",
        "name": "Enterprise Server (Experimental)",
        "code": "enterprise server",
        "platforms": "unix",
        "description": "Experimental standalone Linux systemd Enterprise package with an isolated certificate signer runtime. For disposable hosts only.",
        "fullFile": os.path.basename(enterprise_archive),
        "fullSha256": enterprise_digest.hexdigest(),
        "installerPath": "Setup2.dll",
        "installerType": "FuseCP.Setup.EnterpriseServer200",
        "version": "v" + version,
        "beta": True
    },
    {
        "code": "setup2",
        "platforms": "unix",
        "fullFile": os.path.basename(setup_archive),
        "fullSha256": setup_digest.hexdigest(),
        "version": "v" + version,
        "beta": True
    }
]
with open(os.path.join(os.path.dirname(archive), "release.json"), "w", encoding="utf-8") as manifest_file:
    json.dump(manifest, manifest_file, indent=2)
    manifest_file.write("\n")
PY

cat > "$bundle/WARNING.txt" <<'EOF'
EXPERIMENTAL LINUX PORTAL AND ENTERPRISE BUNDLE
For disposable systemd Linux test machines only. This is not a production release.
The embedded Portal component supports only fresh interactive installation; its setup, update, and uninstall are not supported.
Portal and embedded Enterprise run together as an unprivileged service. The Linux Server remains a separate privileged service.
The Enterprise certificate signer is a separate service identity and requires administrator provisioning.
The standalone Enterprise package is included to validate lifecycle integration; its install, setup, upgrade, removal, and interrupted-upgrade recovery are not production-certified.
Distribution compatibility, database-provider behavior, upgrades, and production deployment are not certified.
EOF

(cd "$bundle" && find . -type f ! -name SHA256SUMS -print0 | sort -z | xargs -0 sha256sum > SHA256SUMS)
echo "Built experimental Linux embedded Portal offline bundle at $bundle."
