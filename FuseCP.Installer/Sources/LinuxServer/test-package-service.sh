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
export FUSECP_TEST_ACTIVATOR_STATE=
export FUSECP_TEST_SIGNER_STATE=inactive
export FUSECP_TEST_SIGNER_LOAD_STATE=loaded
export FUSECP_TEST_SIGNER_FRAGMENT_PATH=/etc/systemd/system/fusecp-certificate-signer.service
export FUSECP_TEST_SIGNER_FILE_STATE=disabled
export FUSECP_TEST_FAIL=
export FUSECP_TEST_FAIL_SERVICE=
cat > "$fixture/systemctl" <<'EOF'
#!/bin/sh
printf '%s\n' "$*" >> "$FUSECP_TEST_LOG"
if [ "$1" = "$FUSECP_TEST_FAIL" ] && {
    [ -z "$FUSECP_TEST_FAIL_SERVICE" ] || [ "$2" = "$FUSECP_TEST_FAIL_SERVICE" ];
}; then exit 1; fi
if [ "$1" = show ]; then
    case "$*" in
        *--property=LoadState*certificate-signer.service)
            printf '%s\n' "$FUSECP_TEST_SIGNER_LOAD_STATE" ;;
        *--property=FragmentPath*)
            printf '%s\n' "$FUSECP_TEST_SIGNER_FRAGMENT_PATH" ;;
        *--property=UnitFileState*certificate-signer.service)
            printf '%s\n' "$FUSECP_TEST_SIGNER_FILE_STATE" ;;
        *--property=ActiveState*certificate-signer.service)
            printf '%s\n' "$FUSECP_TEST_SIGNER_STATE" ;;
        *--property=ActiveState*fusecp-server-certificate-activator.service)
            printf '%s\n' "${FUSECP_TEST_ACTIVATOR_STATE:-$FUSECP_TEST_STATE}" ;;
        *--property=ActiveState*fusecp-server.service)
            printf '%s\n' "$FUSECP_TEST_STATE" ;;
        *--property=LoadState*)
            printf '%s\n' loaded ;;
    esac
fi
EOF
chmod 700 "$fixture/systemctl"
. "$(dirname "$0")/package-service-functions.sh"

for state in active activating reloading; do
    : > "$fixture/log"
    export FUSECP_TEST_STATE=$state FUSECP_TEST_ACTIVATOR_STATE=$state
    fusecp_prepare_upgrade "$fixture/systemd" "$fixture/run" "$fixture/systemctl"
    test -f "$fixture/run/fusecp-server-package-restart"
    test -f "$fixture/run/fusecp-server-activator-package-restart"
    fusecp_finish_package "$fixture/systemd" "$fixture/run" "$fixture/systemctl" yes
    grep -q '^stop fusecp-server.service$' "$fixture/log"
    grep -q '^start fusecp-server.service$' "$fixture/log"
    grep -q '^stop fusecp-server-certificate-activator.service$' "$fixture/log"
    grep -q '^start fusecp-server-certificate-activator.service$' "$fixture/log"
    if grep -Eq '^(stop|start|disable|enable) fusecp-certificate-signer.service$' "$fixture/log"; then
        echo "An Enterprise-owned signer was changed during Server package upgrade." >&2
        exit 1
    fi
done

for state in inactive failed; do
    : > "$fixture/log"
    export FUSECP_TEST_STATE=$state FUSECP_TEST_ACTIVATOR_STATE=$state
    fusecp_prepare_upgrade "$fixture/systemd" "$fixture/run" "$fixture/systemctl"
    fusecp_finish_package "$fixture/systemd" "$fixture/run" "$fixture/systemctl" yes
    if grep -q '^start fusecp-server' "$fixture/log"; then
        echo "An inactive $state Server or activator was unexpectedly started." >&2
        exit 1
    fi
done

: > "$fixture/log"
fusecp_finish_package "$fixture/systemd" "$fixture/run" "$fixture/systemctl" no
if grep -q '^start fusecp-' "$fixture/log" ||
   grep -q '^enable fusecp-' "$fixture/log"; then
    echo "A fresh installation unexpectedly started or enabled a FuseCP service." >&2
    exit 1
fi

export FUSECP_TEST_SIGNER_FRAGMENT_PATH=/usr/lib/systemd/system/fusecp-certificate-signer.service
export FUSECP_TEST_SIGNER_FILE_STATE=enabled
export FUSECP_TEST_SIGNER_STATE=active
: > "$fixture/log"
fusecp_prepare_upgrade "$fixture/systemd" "$fixture/run" "$fixture/systemctl"
test "$(sed -n '1p' "$fixture/run/fusecp-certificate-signer-package-move")" = active
test "$(sed -n '2p' "$fixture/run/fusecp-certificate-signer-package-move")" = enabled
grep -q '^stop fusecp-certificate-signer.service$' "$fixture/log"
grep -q '^disable fusecp-certificate-signer.service$' "$fixture/log"
fusecp_finish_package "$fixture/systemd" "$fixture/run" "$fixture/systemctl" yes
test ! -e "$fixture/run/fusecp-certificate-signer-package-move"
if grep -q '^start fusecp-certificate-signer.service$' "$fixture/log"; then
    echo "A migrated legacy signer was unexpectedly restarted." >&2
    exit 1
fi

export FUSECP_TEST_SIGNER_STATE=inactive
: > "$fixture/log"
fusecp_prepare_upgrade "$fixture/systemd" "$fixture/run" "$fixture/systemctl"
test -f "$fixture/run/fusecp-certificate-signer-package-move"
if grep -q '^stop fusecp-certificate-signer.service$' "$fixture/log"; then
    echo "An inactive legacy signer was unexpectedly stopped." >&2
    exit 1
fi
grep -q '^disable fusecp-certificate-signer.service$' "$fixture/log"
fusecp_finish_package "$fixture/systemd" "$fixture/run" "$fixture/systemctl" yes

export FUSECP_TEST_SIGNER_FRAGMENT_PATH=/etc/systemd/system/fusecp-certificate-signer.service
export FUSECP_TEST_SIGNER_STATE=active
: > "$fixture/log"
fusecp_prepare_upgrade "$fixture/systemd" "$fixture/run" "$fixture/systemctl"
if grep -Eq '^(stop|start|disable|enable) fusecp-certificate-signer.service$' "$fixture/log"; then
    echo "A non-package-owned signer unit was changed during Server package upgrade." >&2
    exit 1
fi

export FUSECP_TEST_SIGNER_FRAGMENT_PATH=/usr/lib/systemd/system/fusecp-certificate-signer.service
export FUSECP_TEST_SIGNER_FILE_STATE=enabled
export FUSECP_TEST_SIGNER_STATE=active
export FUSECP_TEST_FAIL=stop FUSECP_TEST_FAIL_SERVICE=fusecp-certificate-signer.service
if fusecp_prepare_upgrade "$fixture/systemd" "$fixture/run" "$fixture/systemctl"; then
    echo "A failed legacy signer stop was ignored." >&2
    exit 1
fi
test -f "$fixture/run/fusecp-certificate-signer-package-move"
export FUSECP_TEST_FAIL= FUSECP_TEST_FAIL_SERVICE=
fusecp_restore_legacy_signer "$fixture/systemd" "$fixture/run" "$fixture/systemctl"
test ! -e "$fixture/run/fusecp-certificate-signer-package-move"
grep -q '^enable fusecp-certificate-signer.service$' "$fixture/log"
grep -q '^start fusecp-certificate-signer.service$' "$fixture/log"

: > "$fixture/log"
fusecp_remove_service "$fixture/systemd" "$fixture/systemctl"
grep -q '^stop fusecp-server.service$' "$fixture/log"
grep -q '^stop fusecp-server-certificate-activator.service$' "$fixture/log"
if grep -Eq '^(stop|start|disable|enable) fusecp-certificate-signer.service$' "$fixture/log"; then
    echo "Server package removal unexpectedly changed the Enterprise-owned signer." >&2
    exit 1
fi

export FUSECP_TEST_SERVER_CONFIG="$fixture/appsettings.json"
if ! fusecp_post_install_hint no | grep -q 'fusecp-server-setup'; then
    echo "A fresh Server installation did not print the setup hint." >&2
    exit 1
fi
if fusecp_post_install_hint yes | grep -q 'fusecp-server-setup'; then
    echo "A Server package upgrade unexpectedly printed the setup hint." >&2
    exit 1
fi
: > "$fixture/appsettings.json"
if fusecp_post_install_hint no | grep -q 'fusecp-server-setup'; then
    echo "The setup hint was printed although Server configuration exists." >&2
    exit 1
fi
echo "Linux package service lifecycle checks passed."
