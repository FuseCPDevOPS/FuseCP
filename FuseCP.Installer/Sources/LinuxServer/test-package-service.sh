#!/bin/sh
set -eu

if [ "$#" -ne 1 ] || [ -e "$1" ]; then
    echo "Provide a new, empty test fixture path." >&2
    exit 2
fi

fixture=$1
mkdir -p "$fixture/systemd" "$fixture/run"
export FUSECP_TEST_LOG="$fixture/log"
export FUSECP_TEST_STATE=inactive
export FUSECP_TEST_FAIL=
export FUSECP_TEST_ACTIVATOR_STATE=
export FUSECP_TEST_FAIL_SERVICE=
cat > "$fixture/systemctl" <<'EOF'
#!/bin/sh
printf '%s\n' "$*" >> "$FUSECP_TEST_LOG"
if [ "$1" = "$FUSECP_TEST_FAIL" ] && {
    [ -z "$FUSECP_TEST_FAIL_SERVICE" ] || [ "$2" = "$FUSECP_TEST_FAIL_SERVICE" ];
}; then exit 1; fi
if [ "$1" = show ]; then
    case "$*" in
        *fusecp-server-certificate-activator.service)
            printf '%s\n' "${FUSECP_TEST_ACTIVATOR_STATE:-$FUSECP_TEST_STATE}" ;;
        *) printf '%s\n' "$FUSECP_TEST_STATE" ;;
    esac
fi
EOF
chmod 700 "$fixture/systemctl"
. "$(dirname "$0")/package-service-functions.sh"

for state in active activating reloading; do
    : > "$fixture/log"
    export FUSECP_TEST_STATE=$state
    fusecp_prepare_upgrade "$fixture/systemd" "$fixture/run" "$fixture/systemctl"
    test -f "$fixture/run/fusecp-server-package-restart"
    test -f "$fixture/run/fusecp-server-activator-package-restart"
    fusecp_finish_package "$fixture/systemd" "$fixture/run" "$fixture/systemctl" yes
    test ! -e "$fixture/run/fusecp-server-package-restart"
    test ! -e "$fixture/run/fusecp-server-activator-package-restart"
    grep -q '^stop fusecp-server.service$' "$fixture/log"
    grep -q '^start fusecp-server.service$' "$fixture/log"
    grep -q '^stop fusecp-server-certificate-activator.service$' "$fixture/log"
    grep -q '^start fusecp-server-certificate-activator.service$' "$fixture/log"
done

for state in inactive failed deactivating; do
    : > "$fixture/log"
    export FUSECP_TEST_STATE=$state
    fusecp_prepare_upgrade "$fixture/systemd" "$fixture/run" "$fixture/systemctl"
    test ! -e "$fixture/run/fusecp-server-package-restart"
    fusecp_finish_package "$fixture/systemd" "$fixture/run" "$fixture/systemctl" yes
    if grep -q '^start fusecp-server.service$' "$fixture/log"; then
        echo "A $state Server was unexpectedly started." >&2
        exit 1
    fi
    if grep -q '^start fusecp-server-certificate-activator.service$' "$fixture/log"; then
        echo "A $state activator was unexpectedly started." >&2
        exit 1
    fi
    if [ "$state" = deactivating ]; then
        grep -q '^stop fusecp-server.service$' "$fixture/log"
    fi
done

: > "$fixture/log"
fusecp_finish_package "$fixture/systemd" "$fixture/run" "$fixture/systemctl" no
if grep -q '^start fusecp-server' "$fixture/log"; then
    echo "A fresh install unexpectedly started a FuseCP service." >&2
    exit 1
fi

export FUSECP_TEST_STATE=inactive FUSECP_TEST_ACTIVATOR_STATE=active
: > "$fixture/log"
fusecp_prepare_upgrade "$fixture/systemd" "$fixture/run" "$fixture/systemctl"
test ! -e "$fixture/run/fusecp-server-package-restart"
test -f "$fixture/run/fusecp-server-activator-package-restart"
export FUSECP_TEST_FAIL=start FUSECP_TEST_FAIL_SERVICE=fusecp-server-certificate-activator.service
if fusecp_finish_package "$fixture/systemd" "$fixture/run" "$fixture/systemctl" yes; then
    echo "A failed activator restart was ignored." >&2
    exit 1
fi
test -f "$fixture/run/fusecp-server-activator-package-restart"
export FUSECP_TEST_FAIL= FUSECP_TEST_FAIL_SERVICE=
fusecp_finish_package "$fixture/systemd" "$fixture/run" "$fixture/systemctl" yes
test ! -e "$fixture/run/fusecp-server-activator-package-restart"
if grep -q '^start fusecp-server.service$' "$fixture/log"; then
    echo "An inactive Server was unexpectedly started." >&2
    exit 1
fi
export FUSECP_TEST_ACTIVATOR_STATE=

export FUSECP_TEST_STATE=active
export FUSECP_TEST_FAIL=stop FUSECP_TEST_FAIL_SERVICE=fusecp-server-certificate-activator.service
if fusecp_prepare_upgrade "$fixture/systemd" "$fixture/run" "$fixture/systemctl"; then
    echo "A failed activator stop was ignored." >&2
    exit 1
fi
test -f "$fixture/run/fusecp-server-package-restart"
test -f "$fixture/run/fusecp-server-activator-package-restart"
export FUSECP_TEST_FAIL= FUSECP_TEST_FAIL_SERVICE=
fusecp_finish_package "$fixture/systemd" "$fixture/run" "$fixture/systemctl" yes
test ! -e "$fixture/run/fusecp-server-package-restart"
test ! -e "$fixture/run/fusecp-server-activator-package-restart"

: > "$fixture/run/fusecp-server-activator-package-restart"
: > "$fixture/log"
if fusecp_prepare_upgrade "$fixture/systemd" "$fixture/run" "$fixture/systemctl"; then
    echo "An upgrade accepted a pending activator restart." >&2
    exit 1
fi
if grep -q '^stop ' "$fixture/log"; then
    echo "A pending activator restart stopped another service." >&2
    exit 1
fi
rm "$fixture/run/fusecp-server-activator-package-restart"

export FUSECP_TEST_FAIL=show
if fusecp_prepare_upgrade "$fixture/systemd" "$fixture/run" "$fixture/systemctl"; then
    echo "A failed service state query was ignored." >&2
    exit 1
fi
test ! -e "$fixture/run/fusecp-server-package-restart"

export FUSECP_TEST_STATE=active
export FUSECP_TEST_FAIL=stop
if fusecp_prepare_upgrade "$fixture/systemd" "$fixture/run" "$fixture/systemctl"; then
    echo "A failed service stop was ignored." >&2
    exit 1
fi
test -f "$fixture/run/fusecp-server-package-restart"
export FUSECP_TEST_FAIL=
if fusecp_prepare_upgrade "$fixture/systemd" "$fixture/run" "$fixture/systemctl"; then
    echo "An upgrade accepted a pending restart." >&2
    exit 1
fi
export FUSECP_TEST_FAIL=daemon-reload
if fusecp_finish_package "$fixture/systemd" "$fixture/run" "$fixture/systemctl" yes; then
    echo "A failed systemd reload was ignored." >&2
    exit 1
fi
test -f "$fixture/run/fusecp-server-package-restart"
export FUSECP_TEST_FAIL=start
if fusecp_finish_package "$fixture/systemd" "$fixture/run" "$fixture/systemctl" yes; then
    echo "A failed service restart was ignored." >&2
    exit 1
fi
test -f "$fixture/run/fusecp-server-package-restart"
export FUSECP_TEST_FAIL=
if fusecp_finish_package "$fixture/systemd" "$fixture/run" "$fixture/systemctl" no; then
    echo "Fresh installation accepted a pending restart." >&2
    exit 1
fi
if fusecp_finish_package "$fixture/no-systemd" "$fixture/run" "$fixture/systemctl" yes; then
    echo "An unavailable systemd accepted a pending restart." >&2
    exit 1
fi
fusecp_finish_package "$fixture/systemd" "$fixture/run" "$fixture/systemctl" yes
test ! -e "$fixture/run/fusecp-server-package-restart"

: > "$fixture/log"
fusecp_remove_service "$fixture/systemd" "$fixture/systemctl"
grep -q '^stop fusecp-server.service$' "$fixture/log"
grep -q '^stop fusecp-server-certificate-activator.service$' "$fixture/log"
grep -q '^disable fusecp-server.service$' "$fixture/log"
echo "Linux package service lifecycle checks passed."
