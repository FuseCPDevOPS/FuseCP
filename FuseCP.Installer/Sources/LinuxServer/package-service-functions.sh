fusecp_prepare_upgrade() {
    for fusecp_pending in "$2/fusecp-server-package-restart" "$2/fusecp-server-activator-package-restart"; do
        if [ -e "$fusecp_pending" ] || [ -L "$fusecp_pending" ]; then
            echo "A previous FuseCP package restart is pending; inspect $fusecp_pending before retrying." >&2
            return 1
        fi
    done
    fusecp_prepare_service "$1" "$2" "$3" fusecp-server.service fusecp-server-package-restart || return 1
    fusecp_prepare_service "$1" "$2" "$3" fusecp-server-certificate-activator.service fusecp-server-activator-package-restart
}

fusecp_prepare_service() {
    fusecp_systemd_dir=$1
    fusecp_run_dir=$2
    fusecp_systemctl=$3
    fusecp_service=$4
    fusecp_marker=$fusecp_run_dir/$5
    if [ ! -d "$fusecp_systemd_dir" ]; then
        echo "systemd is not running; no FuseCP Server service was stopped."
        return 0
    fi
    if [ -e "$fusecp_marker" ] || [ -L "$fusecp_marker" ]; then
        echo "A previous FuseCP Server package restart is pending; inspect $fusecp_marker before retrying." >&2
        return 1
    fi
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
        *) echo "Unexpected FuseCP Server service state: $fusecp_state" >&2; return 1 ;;
    esac
}

fusecp_finish_package() {
    fusecp_systemd_dir=$1
    fusecp_run_dir=$2
    fusecp_systemctl=$3
    fusecp_resume_pending=$4
    fusecp_marker=$fusecp_run_dir/fusecp-server-package-restart
    fusecp_activator_marker=$fusecp_run_dir/fusecp-server-activator-package-restart
    if [ ! -d "$fusecp_systemd_dir" ]; then
        if [ -e "$fusecp_marker" ] || [ -L "$fusecp_marker" ] ||
           [ -e "$fusecp_activator_marker" ] || [ -L "$fusecp_activator_marker" ]; then
            echo "systemd is unavailable and a FuseCP service restart is pending." >&2
            return 1
        fi
        echo "systemd is not running; reload units before starting FuseCP Server."
        return 0
    fi
    if [ "$fusecp_resume_pending" != "yes" ] && {
        [ -e "$fusecp_marker" ] || [ -L "$fusecp_marker" ] ||
        [ -e "$fusecp_activator_marker" ] || [ -L "$fusecp_activator_marker" ];
    }; then
        echo "A previous FuseCP package restart is pending; inspect the restart markers before installing." >&2
        return 1
    fi
    "$fusecp_systemctl" daemon-reload || return 1
    if [ -e "$fusecp_marker" ] || [ -L "$fusecp_marker" ]; then
        "$fusecp_systemctl" start fusecp-server.service || return 1
        rm "$fusecp_marker"
    fi
    if [ -e "$fusecp_activator_marker" ] || [ -L "$fusecp_activator_marker" ]; then
        "$fusecp_systemctl" start fusecp-server-certificate-activator.service || return 1
        rm "$fusecp_activator_marker"
    fi
}

fusecp_remove_service() {
    fusecp_systemd_dir=$1
    fusecp_systemctl=$2
    if [ ! -d "$fusecp_systemd_dir" ]; then
        echo "systemd is not running; no FuseCP Server service was stopped."
        return 0
    fi
    "$fusecp_systemctl" stop fusecp-server.service || return 1
    "$fusecp_systemctl" stop fusecp-server-certificate-activator.service || return 1
    "$fusecp_systemctl" disable fusecp-server.service
}
