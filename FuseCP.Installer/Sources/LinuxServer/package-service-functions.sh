fusecp_prepare_upgrade() {
    for fusecp_pending in \
        "$2/fusecp-agent-package-restart" \
        "$2/fusecp-agent-activator-package-restart" \
        "$2/fusecp-certificate-signer-package-move"; do
        if [ -e "$fusecp_pending" ] || [ -L "$fusecp_pending" ]; then
            echo "A previous FuseCP package operation is pending; inspect $fusecp_pending before retrying." >&2
            return 1
        fi
    done
    fusecp_prepare_service "$1" "$2" "$3" fusecp-agent.service fusecp-agent-package-restart || return 1
    fusecp_prepare_service "$1" "$2" "$3" fusecp-agent-certificate-activator.service fusecp-agent-activator-package-restart || return 1
    fusecp_prepare_legacy_signer_migration "$1" "$2" "$3"
}

fusecp_prepare_service() {
    fusecp_systemd_dir=$1
    fusecp_run_dir=$2
    fusecp_systemctl=$3
    fusecp_service=$4
    fusecp_marker=$fusecp_run_dir/$5
    if [ ! -d "$fusecp_systemd_dir" ]; then
        echo "systemd is not running; no FuseCP service was stopped."
        return 0
    fi
    if [ -e "$fusecp_marker" ] || [ -L "$fusecp_marker" ]; then
        echo "A previous FuseCP service restart is pending; inspect $fusecp_marker before retrying." >&2
        return 1
    fi
    fusecp_load_state=$("$fusecp_systemctl" show --property=LoadState --value "$fusecp_service") || {
        echo "Could not determine whether $fusecp_service is installed." >&2
        return 1
    }
    case "$fusecp_load_state" in
        loaded) ;;
        not-found) return 0 ;;
        *) echo "Unexpected LoadState for $fusecp_service: $fusecp_load_state" >&2; return 1 ;;
    esac
    fusecp_state=$("$fusecp_systemctl" show --property=ActiveState --value "$fusecp_service") || {
        echo "Could not determine $fusecp_service state." >&2
        return 1
    }
    case "$fusecp_state" in
        active|activating|reloading)
            (umask 077; set -C; : > "$fusecp_marker") || return 1
            "$fusecp_systemctl" stop "$fusecp_service" ;;
        deactivating) "$fusecp_systemctl" stop "$fusecp_service" ;;
        inactive|failed) return 0 ;;
        *) echo "Unexpected FuseCP service state for $fusecp_service: $fusecp_state" >&2; return 1 ;;
    esac
}

fusecp_prepare_legacy_signer_migration() {
    fusecp_systemd_dir=$1
    fusecp_run_dir=$2
    fusecp_systemctl=$3
    fusecp_service=fusecp-certificate-signer.service
    fusecp_marker=$fusecp_run_dir/fusecp-certificate-signer-package-move
    if [ ! -d "$fusecp_systemd_dir" ]; then
        return 0
    fi
    if [ -e "$fusecp_marker" ] || [ -L "$fusecp_marker" ]; then
        echo "A previous signer package migration is pending; inspect $fusecp_marker before retrying." >&2
        return 1
    fi

    fusecp_load_state=$("$fusecp_systemctl" show --property=LoadState --value "$fusecp_service") || {
        echo "Could not determine whether the legacy signer is installed." >&2
        return 1
    }
    case "$fusecp_load_state" in
        not-found) return 0 ;;
        loaded) ;;
        *) echo "Unexpected LoadState for $fusecp_service: $fusecp_load_state" >&2; return 1 ;;
    esac
    fusecp_fragment=$("$fusecp_systemctl" show --property=FragmentPath --value "$fusecp_service") || {
        echo "Could not determine ownership of $fusecp_service." >&2
        return 1
    }
    case "$fusecp_fragment" in
        /usr/lib/systemd/system/fusecp-certificate-signer.service|/lib/systemd/system/fusecp-certificate-signer.service) ;;
        *) echo "Leaving non-package-owned signer unit unchanged: $fusecp_fragment" >&2; return 0 ;;
    esac

    fusecp_active_state=$("$fusecp_systemctl" show --property=ActiveState --value "$fusecp_service") || {
        echo "Could not determine legacy signer state." >&2
        return 1
    }
    case "$fusecp_active_state" in
        active|activating|reloading|deactivating|inactive|failed) ;;
        *) echo "Unexpected signer state: $fusecp_active_state" >&2; return 1 ;;
    esac
    fusecp_unit_file_state=$("$fusecp_systemctl" show --property=UnitFileState --value "$fusecp_service") || {
        echo "Could not determine whether the legacy signer was enabled." >&2
        return 1
    }
    case "$fusecp_unit_file_state" in
        enabled|enabled-runtime|linked|linked-runtime|disabled|static|indirect|masked|masked-runtime|generated|transient) ;;
        *) echo "Unexpected signer unit file state: $fusecp_unit_file_state" >&2; return 1 ;;
    esac

    (umask 077; set -C; printf '%s\n%s\n' "$fusecp_active_state" "$fusecp_unit_file_state" > "$fusecp_marker") || return 1
    case "$fusecp_active_state" in
        active|activating|reloading|deactivating)
            "$fusecp_systemctl" stop "$fusecp_service" || return 1 ;;
    esac
    case "$fusecp_unit_file_state" in
        enabled|enabled-runtime|linked|linked-runtime)
            "$fusecp_systemctl" disable "$fusecp_service" || return 1 ;;
    esac
}

fusecp_finish_package() {
    fusecp_systemd_dir=$1
    fusecp_run_dir=$2
    fusecp_systemctl=$3
    fusecp_resume_pending=$4
    fusecp_marker=$fusecp_run_dir/fusecp-agent-package-restart
    fusecp_activator_marker=$fusecp_run_dir/fusecp-agent-activator-package-restart
    fusecp_signer_move_marker=$fusecp_run_dir/fusecp-certificate-signer-package-move
    if [ ! -d "$fusecp_systemd_dir" ]; then
        if [ -e "$fusecp_marker" ] || [ -L "$fusecp_marker" ] ||
           [ -e "$fusecp_activator_marker" ] || [ -L "$fusecp_activator_marker" ] ||
           [ -e "$fusecp_signer_move_marker" ] || [ -L "$fusecp_signer_move_marker" ]; then
            echo "systemd is unavailable and a FuseCP package operation is pending." >&2
            return 1
        fi
        echo "systemd is not running; reload units before starting FuseCP Server."
        return 0
    fi
    if [ "$fusecp_resume_pending" != "yes" ] && {
        [ -e "$fusecp_marker" ] || [ -L "$fusecp_marker" ] ||
        [ -e "$fusecp_activator_marker" ] || [ -L "$fusecp_activator_marker" ] ||
        [ -e "$fusecp_signer_move_marker" ] || [ -L "$fusecp_signer_move_marker" ];
    }; then
        echo "A previous FuseCP package operation is pending; inspect the operation markers before installing." >&2
        return 1
    fi
    "$fusecp_systemctl" daemon-reload || return 1
    if [ -e "$fusecp_marker" ] || [ -L "$fusecp_marker" ]; then
        "$fusecp_systemctl" start fusecp-agent.service || return 1
        rm "$fusecp_marker"
    fi
    if [ -e "$fusecp_activator_marker" ] || [ -L "$fusecp_activator_marker" ]; then
        "$fusecp_systemctl" start fusecp-agent-certificate-activator.service || return 1
        rm "$fusecp_activator_marker"
    fi
    if [ -e "$fusecp_signer_move_marker" ] || [ -L "$fusecp_signer_move_marker" ]; then
        rm "$fusecp_signer_move_marker"
    fi
}

fusecp_post_install_hint() {
    if [ "${1-}" != no ]; then
        return 0
    fi
    fusecp_server_config=${FUSECP_TEST_SERVER_CONFIG:-/etc/fusecp/server/appsettings.json}
    if [ -e "$fusecp_server_config" ]; then
        return 0
    fi
    echo "FuseCP Server is installed but not configured yet."
    echo "Run 'sudo fusecp-agent-setup' from an interactive root terminal to generate the one-time password and start fusecp-agent.service."
}

# Best-effort host firewall configuration for freshly installed Servers: open the
# Agent control port through an ACTIVE firewalld or ufw so Enterprise can reach the
# machine without manual steps (parity with the Windows installer, which opens the
# same port during setup). Never fails packaging over firewall tooling problems;
# override the port with FUSECP_AGENT_FIREWALL_PORT when a deployment customizes it.
fusecp_configure_firewall() {
    fusecp_fw_port=${FUSECP_AGENT_FIREWALL_PORT:-9003}
    if command -v firewall-cmd >/dev/null 2>&1 && firewall-cmd --state >/dev/null 2>&1; then
        if firewall-cmd --query-port="${fusecp_fw_port}/tcp" --permanent >/dev/null 2>&1; then
            echo "firewalld already allows TCP ${fusecp_fw_port}; left unchanged."
            return 0
        fi
        if firewall-cmd --permanent --add-port="${fusecp_fw_port}/tcp" >/dev/null 2>&1 && firewall-cmd --reload >/dev/null 2>&1; then
            echo "Opened TCP ${fusecp_fw_port} in firewalld for FuseCP Server."
        else
            echo "WARNING: could not open TCP ${fusecp_fw_port} in firewalld; configure the firewall manually." >&2
        fi
        return 0
    fi
    if command -v ufw >/dev/null 2>&1 && ufw status 2>/dev/null | grep -qx 'Status: active'; then
        if ufw status 2>/dev/null | grep -q "${fusecp_fw_port}/tcp"; then
            echo "ufw already allows TCP ${fusecp_fw_port}; left unchanged."
        elif ufw allow "${fusecp_fw_port}/tcp" >/dev/null 2>&1; then
            echo "Opened TCP ${fusecp_fw_port} in ufw for FuseCP Server."
        else
            echo "WARNING: could not open TCP ${fusecp_fw_port} in ufw; configure the firewall manually." >&2
        fi
    fi
    return 0
}

fusecp_restore_legacy_signer() {
    fusecp_systemd_dir=$1
    fusecp_run_dir=$2
    fusecp_systemctl=$3
    fusecp_marker=$fusecp_run_dir/fusecp-certificate-signer-package-move
    if [ ! -e "$fusecp_marker" ] && [ ! -L "$fusecp_marker" ]; then
        return 0
    fi
    if [ ! -d "$fusecp_systemd_dir" ]; then
        echo "systemd is unavailable; the legacy signer cannot be restored." >&2
        return 1
    fi
    fusecp_was_active=$(sed -n '1p' "$fusecp_marker")
    fusecp_was_enabled=$(sed -n '2p' "$fusecp_marker")
    case "$fusecp_was_active" in
        active|activating|reloading|deactivating|inactive|failed) ;;
        *) echo "The legacy signer migration marker has an invalid service state; inspect $fusecp_marker." >&2; return 1 ;;
    esac
    case "$fusecp_was_enabled" in
        enabled|enabled-runtime|linked|linked-runtime|disabled|static|indirect|masked|masked-runtime|generated|transient) ;;
        *) echo "The legacy signer migration marker has an invalid unit state; inspect $fusecp_marker." >&2; return 1 ;;
    esac
    "$fusecp_systemctl" daemon-reload || return 1
    fusecp_load_state=$("$fusecp_systemctl" show --property=LoadState --value fusecp-certificate-signer.service) || return 1
    if [ "$fusecp_load_state" != loaded ]; then
        echo "The legacy signer unit is not available after the aborted upgrade." >&2
        return 1
    fi
    case "$fusecp_was_enabled" in
        enabled|enabled-runtime|linked|linked-runtime)
            "$fusecp_systemctl" enable fusecp-certificate-signer.service || return 1 ;;
    esac
    case "$fusecp_was_active" in
        active|activating|reloading|deactivating)
            "$fusecp_systemctl" start fusecp-certificate-signer.service || return 1 ;;
    esac
    rm "$fusecp_marker"
}

fusecp_remove_service() {
    fusecp_systemd_dir=$1
    fusecp_systemctl=$2
    if [ ! -d "$fusecp_systemd_dir" ]; then
        echo "systemd is not running; no FuseCP service was stopped."
        return 0
    fi
    "$fusecp_systemctl" stop fusecp-agent.service || return 1
    "$fusecp_systemctl" stop fusecp-agent-certificate-activator.service || return 1
    "$fusecp_systemctl" disable fusecp-agent.service || return 1
    "$fusecp_systemctl" disable fusecp-agent-certificate-activator.service
}
