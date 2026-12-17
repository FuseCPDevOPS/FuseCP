#!/usr/bin/env bash
set -euo pipefail

if [ "$#" -ne 2 ]; then
    echo "Usage: build-release-assets.sh VERSION OUTPUT_DIR" >&2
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

work=$(mktemp -d "${RUNNER_TEMP:-${TMPDIR:-/tmp}}/fusecp-linux-release-build.XXXXXX")
trap 'rm -rf "$work"' EXIT

packages="$work/server-packages"
bundle="$work/embedded-bundle"
offline_archive="$work/FuseCP-Linux-x64-Embedded-Portal-Offline.zip"
mkdir -p "$packages"

bash "$script_dir/build-server-packages.sh" "$version" "$packages"
deb="$packages/fusecp-server_${version}_amd64.deb"
rpm="$packages/fusecp-server_${version}_x86_64.rpm"

bash "$script_dir/build-embedded-portal.sh" "$version" "$bundle"

cp "$deb" "$bundle/"
cp "$rpm" "$bundle/"

bash "$script_dir/build-installer-package.sh" "$version" "$work/installer-packages"
bash "$script_dir/build-enterprise-package.sh" "$version" "$work/enterprise-packages"
bash "$script_dir/build-portal-package.sh" "$version" "$work/portal-packages"

python3 - "$bundle" "$version" "$offline_archive" "$output/linux-release.json" \
    "$work/installer-packages" "$work/enterprise-packages" "$work/portal-packages" <<'PY'
import glob
import hashlib
import json
import os
import sys
import zipfile

bundle, version, offline_archive, release_manifest = sys.argv[1:5]
installer_packages, enterprise_packages, portal_packages = sys.argv[5:]
manifest_path = os.path.join(bundle, "release.json")
with open(manifest_path, encoding="utf-8") as manifest_file:
    components = json.load(manifest_file)

def sha256(path):
    digest = hashlib.sha256()
    with open(path, "rb") as package:
        for chunk in iter(lambda: package.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()

for code, name, filename, description in (
    ("server-deb", "Linux Server Debian package", f"fusecp-server_{version}_amd64.deb",
     "Experimental Linux Server package for Debian and Ubuntu (amd64)."),
    ("server-rpm", "Linux Server RPM package", f"fusecp-server_{version}_x86_64.rpm",
     "Experimental Linux Server package for Fedora and compatible distributions (x86_64)."),
):
    path = os.path.join(bundle, filename)
    if not os.path.isfile(path) or os.path.getsize(path) == 0:
        raise SystemExit(f"Required Linux Server package is missing: {filename}")
    components.append({
        "application": "FuseCP",
        "name": name,
        "code": code,
        "platforms": "unix",
        "description": description,
        "fullFile": filename,
        "fullSha256": sha256(path),
        "version": "v" + version,
        "beta": True,
        "assetOnly": True,
    })

with open(manifest_path, "w", encoding="utf-8") as manifest_file:
    json.dump(components, manifest_file, indent=2)
    manifest_file.write("\n")

with open(os.path.join(bundle, "SHA256SUMS"), "w", encoding="utf-8") as checksums:
    for root, directories, files in os.walk(bundle):
        directories.sort()
        for filename in sorted(files):
            path = os.path.join(root, filename)
            if os.path.abspath(path) == os.path.abspath(os.path.join(bundle, "SHA256SUMS")):
                continue
            relative = os.path.relpath(path, bundle).replace(os.sep, "/")
            checksums.write(f"{sha256(path)}  {relative}\n")

with zipfile.ZipFile(offline_archive, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=9) as package:
    for root, directories, files in os.walk(bundle):
        directories.sort()
        for filename in sorted(files):
            path = os.path.join(root, filename)
            relative = os.path.relpath(path, bundle).replace(os.sep, "/")
            package.write(path, relative)
with zipfile.ZipFile(offline_archive) as package:
    if package.testzip() is not None:
        raise SystemExit("The Linux offline bundle failed ZIP integrity verification.")

components.append({
    "application": "FuseCP",
    "name": "Linux embedded Portal and Enterprise offline bundle",
    "code": "linux-offline-bundle",
    "platforms": "unix",
    "description": "Experimental offline bundle for fresh Linux installation and package-based Server setup.",
    "fullFile": os.path.basename(offline_archive),
    "fullSha256": sha256(offline_archive),
    "version": "v" + version,
    "beta": True,
    "assetOnly": True,
})

package_dirs = {}
for code, name, directory, pattern, description in (
    ("installer-deb", "Linux Installer Debian package", installer_packages, "*.deb",
     "Experimental Linux Installer package for Debian and Ubuntu (amd64)."),
    ("installer-rpm", "Linux Installer RPM package", installer_packages, "*.rpm",
     "Experimental Linux Installer package for Fedora and compatible distributions (x86_64)."),
    ("enterprise-deb", "Linux Enterprise Server Debian package", enterprise_packages, "*.deb",
     "Experimental Linux Enterprise Server package for Debian and Ubuntu (amd64)."),
    ("enterprise-rpm", "Linux Enterprise Server RPM package", enterprise_packages, "*.rpm",
     "Experimental Linux Enterprise Server package for Fedora and compatible distributions (x86_64)."),
    ("portal-deb", "Linux Portal Debian package", portal_packages, "*.deb",
     "Experimental Linux Portal package for Debian and Ubuntu (amd64)."),
    ("portal-rpm", "Linux Portal RPM package", portal_packages, "*.rpm",
     "Experimental Linux Portal package for Fedora and compatible distributions (x86_64)."),
):
    matches = glob.glob(os.path.join(directory, pattern))
    if len(matches) != 1:
        raise SystemExit(f"Expected exactly one Linux release package matching {pattern} in {directory}.")
    path = matches[0]
    package_dirs[code] = directory
    components.append({
        "application": "FuseCP",
        "name": name,
        "code": code,
        "platforms": "unix",
        "description": description,
        "fullFile": os.path.basename(path),
        "fullSha256": sha256(path),
        "version": "v" + version,
        "beta": True,
        "assetOnly": True,
    })

with open(release_manifest, "w", encoding="utf-8") as manifest_file:
    json.dump(components, manifest_file, indent=2)
    manifest_file.write("\n")

for component in components:
    filename = component.get("fullFile")
    if not filename or os.path.basename(filename) != filename:
        raise SystemExit(f"Linux release manifest contains an invalid filename: {filename}")
    if component["fullSha256"] != sha256(
        offline_archive if filename == os.path.basename(offline_archive)
        else os.path.join(package_dirs.get(component["code"], bundle), filename)
    ):
        raise SystemExit(f"Linux release package checksum mismatch: {filename}")
PY

while IFS= read -r filename; do
    case "$filename" in
        FuseCP-Linux-x64-Embedded-Portal-Offline.zip)
            cp "$offline_archive" "$output/$filename"
            ;;
        fusecp-installer_*)
            cp "$work/installer-packages/$filename" "$output/$filename"
            ;;
        fusecp-enterprise_*)
            cp "$work/enterprise-packages/$filename" "$output/$filename"
            ;;
        fusecp-portal_*)
            cp "$work/portal-packages/$filename" "$output/$filename"
            ;;
        *)
            cp "$bundle/$filename" "$output/$filename"
            ;;
    esac
done < <(python3 - "$output/linux-release.json" <<'PY'
import json
import sys
with open(sys.argv[1], encoding="utf-8") as manifest_file:
    for component in json.load(manifest_file):
        print(component["fullFile"])
PY
)

python3 - "$output/linux-release.json" "$output" <<'PY'
import hashlib
import json
import os
import sys

manifest_path, output = sys.argv[1:]
with open(manifest_path, encoding="utf-8") as manifest_file:
    components = json.load(manifest_file)
seen = {}
for component in components:
    code = component["code"].lower()
    platforms = set(value.strip().lower() for value in component["platforms"].split(","))
    if not platforms or not platforms.issubset({"unix"}):
        raise SystemExit(f"Unexpected Linux release platform for {component['code']}.")
    if code in seen and seen[code] & platforms:
        raise SystemExit(f"Duplicate Linux release component: {component['code']}.")
    seen.setdefault(code, set()).update(platforms)
    filename = component["fullFile"]
    if os.path.basename(filename) != filename:
        raise SystemExit(f"Invalid Linux release asset filename: {filename}")
    digest = hashlib.sha256()
    with open(os.path.join(output, filename), "rb") as package:
        for chunk in iter(lambda: package.read(1024 * 1024), b""):
            digest.update(chunk)
    if digest.hexdigest() != component["fullSha256"]:
        raise SystemExit(f"Published Linux asset checksum mismatch: {filename}")
PY

echo "Built and validated Linux prerelease assets in $output."
