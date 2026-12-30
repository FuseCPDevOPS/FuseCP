#!/usr/bin/env bash
set -euo pipefail

echo "=== build-agent-packages.sh STARTED ==="
echo "Arguments: $# ($*)"

if [ "$#" -ne 2 ]; then
    echo "Usage: build-agent-packages.sh VERSION PACKAGES_DIR" >&2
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

dotnet publish "$repository_root/FuseCP/Sources/FuseCP.Agent/FuseCP.Agent.csproj" \
    --configuration Release --runtime linux-x64 --self-contained true --output "$server"

python3 "$source_root/LinuxServer/test-package-versions.py"
echo "DEBUG: test-package-versions.py completed"
echo "DEBUG: Starting test-package-version-builds.sh"
bash "$source_root/LinuxServer/test-package-version-builds.sh" "$work/package-version-tests"
echo "DEBUG: test-package-version-builds.sh completed"

echo "DEBUG: About to run test-live-certificate.sh"
echo "DEBUG:   server path: $server/FuseCP.Agent"
sudo bash "$source_root/LinuxServer/test-live-certificate.sh" "$server/FuseCP.Agent"
echo "DEBUG: test-live-certificate.sh completed successfully"

# Debug logging to help diagnose argument passing issues
echo "DEBUG: Calling build-packages.sh with arguments:"
echo "DEBUG:   version: [$version]"
echo "DEBUG:   server: [$server]"
echo "DEBUG:   work: [$work/package-build]"
echo "DEBUG:   packages: [$packages]"
echo "DEBUG:   arg count: $#"

bash "$source_root/LinuxServer/build-packages.sh" \
    "$version" "$server" "$work/package-build" "$packages"
bash "$source_root/LinuxServer/test-package-service.sh" "$work/package-lifecycle"

deb="$packages/fusecp-agent_${version}_amd64.deb"
rpm="$packages/fusecp-agent_${version}_x86_64.rpm"
expected_native_version=$(bash "$source_root/LinuxServer/package-version.sh" "$version")
test "$(dpkg-deb --field "$deb" Version)" = "$expected_native_version"
test "$(rpm -qp --qf '%{VERSION}-%{RELEASE}' "$rpm")" = "$expected_native_version-1"
dpkg-deb --contents "$deb" > "$work/deb-contents"
rpm -qpl "$rpm" > "$work/rpm-contents"
for contents in "$work/deb-contents" "$work/rpm-contents"; do
    grep -q 'usr/bin/fusecp-agent-setup' "$contents"
    grep -q 'usr/lib/systemd/system/fusecp-agent.service' "$contents"
    grep -q 'usr/lib/systemd/system/fusecp-agent-certificate-activator.service' "$contents"
    if grep -Eq 'certificate-signer|usr/lib/fusecp/enterprise|etc/fusecp/(server|certificate-authority)' "$contents"; then
        echo "Agent package unexpectedly contains Core signer payload or local configuration." >&2
        exit 1
    fi
done
dpkg-deb -e "$deb" "$work/deb-ctrl"
grep -q 'fusecp_post_install_hint' "$work/deb-ctrl/postinst"
rpm -qp --scripts "$rpm" | grep -q 'fusecp_post_install_hint'

printf '%s\n' \
    'EXPERIMENTAL: For disposable testing only; not a production release.' \
    'The Linux CA signer is installed by Enterprise setup and remains disabled until an administrator enables it.' \
    'Validate only on disposable systems.' > "$packages/WARNING.txt"
(cd "$packages" && sha256sum ./*.deb ./*.rpm > SHA256SUMS)

echo "Built and verified Linux Server packages in $packages."
