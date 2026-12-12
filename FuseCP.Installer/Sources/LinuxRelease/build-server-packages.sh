#!/usr/bin/env bash
set -euo pipefail

if [ "$#" -ne 2 ]; then
    echo "Usage: build-server-packages.sh VERSION PACKAGES_DIR" >&2
    exit 2
fi

version=$1
packages=$2
script_dir=$(cd "$(dirname "$0")" && pwd -P)
source_root=$(cd "$script_dir/.." && pwd -P)
repository_root=$(cd "$source_root/../.." && pwd -P)

bash "$source_root/LinuxServer/package-version.sh" "$version" >/dev/null

mkdir -p "$packages"
packages=$(cd "$packages" && pwd -P)
if find "$packages" -mindepth 1 -print -quit | grep -q .; then
    echo "Packages directory must be empty: $packages" >&2
    exit 1
fi

work=$(mktemp -d "${RUNNER_TEMP:-${TMPDIR:-/tmp}}/fusecp-linux-server-build.XXXXXX")
trap 'rm -rf "$work"' EXIT

server="$work/server"
installer="$work/installer"

dotnet publish "$repository_root/FuseCP/Sources/FuseCP.Server/FuseCP.Server.csproj" \
    --configuration Release --runtime linux-x64 --self-contained true --output "$server"
dotnet publish "$repository_root/FuseCP.Installer/Sources/FuseCP.UniversalInstaller/FuseCP.UniversalInstaller.csproj" \
    --configuration Release --runtime linux-x64 --self-contained true --output "$installer" \
    -p:InstallerTargetFramework=net10.0 -p:InstallerConsoleOnly=true -p:EmbedReferences=false
dotnet publish "$repository_root/FuseCP/Sources/FuseCP.Providers.OS.Unix/FuseCP.Providers.OS.Unix.csproj" \
    --configuration Release --runtime linux-x64 --self-contained false --output "$installer/Providers/OS"

python3 "$source_root/LinuxServer/test-package-versions.py"
bash "$source_root/LinuxServer/test-package-version-builds.sh" "$work/package-version-tests"
sudo bash "$source_root/LinuxServer/test-live-certificate.sh" "$server/FuseCP.Server"
bash "$source_root/LinuxServer/build-packages.sh" \
    "$version" "$server" "$installer" "$work/package-build" "$packages"
bash "$source_root/LinuxServer/test-package-service.sh" "$work/package-lifecycle"

deb="$packages/fusecp-server_${version}_amd64.deb"
rpm="$packages/fusecp-server_${version}_x86_64.rpm"
expected_native_version=$(bash "$source_root/LinuxServer/package-version.sh" "$version")
test "$(dpkg-deb --field "$deb" Version)" = "$expected_native_version"
test "$(rpm -qp --qf '%{VERSION}-%{RELEASE}' "$rpm")" = "$expected_native_version-1"
dpkg-deb --contents "$deb" > "$work/deb-contents"
rpm -qpl "$rpm" > "$work/rpm-contents"
for contents in "$work/deb-contents" "$work/rpm-contents"; do
    grep -q 'usr/bin/fusecp-server-setup' "$contents"
    grep -q 'usr/lib/systemd/system/fusecp-server.service' "$contents"
    grep -q 'usr/lib/systemd/system/fusecp-server-certificate-activator.service' "$contents"
    if grep -Eq 'certificate-signer|usr/lib/fusecp/enterprise|etc/fusecp/(server|certificate-authority)' "$contents"; then
        echo "Server package unexpectedly contains Enterprise signer payload or local configuration." >&2
        exit 1
    fi
done

printf '%s\n' \
    'EXPERIMENTAL: For disposable testing only; not a production release.' \
    'The Linux CA signer is installed by Enterprise setup and remains disabled until an administrator enables it.' \
    'Validate only on disposable systems.' > "$packages/WARNING.txt"
(cd "$packages" && sha256sum ./*.deb ./*.rpm > SHA256SUMS)

echo "Built and verified Linux Server packages in $packages."