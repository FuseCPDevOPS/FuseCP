#!/bin/sh
# FuseCP Portal package provisioning.
#
# Idempotent: safe to re-run during install, upgrade, or repair. Creates the
# service account and runtime directory, applies the configured Enterprise
# server location to the deployed SiteSettings.config, and enables (and on a
# fresh install, starts) the systemd service.
#
# The Enterprise server location is read from /etc/fusecp/portal.conf, written
# by the package postinst from the administrator's debconf answer. With no
# configuration file the installer's fallback default (http://localhost:9002)
# is used. The location is re-applied on every configure because dpkg replaces
# SiteSettings.config on upgrade.
#
# Usage:
#   provision-portal.sh configure [fresh|upgrade]
#   provision-portal.sh remove
#
# "fresh"   - first install: enable and start the service.
# "upgrade" - package update: a running service is left untouched so an active
#             panel session is not interrupted; restart it manually (or through
#             the installer) to apply the new binaries.

set -eu

SERVICE=fusecp-portal
ACCOUNT=fusecp-portal
BASE_DIR=/usr/lib/fusecp/portal
DATA_DIR=/var/lib/fusecp/portal
SETTINGS_FILE=$BASE_DIR/bin_dotnet/App_Data/SiteSettings.config
PORTAL_CONFIG=/etc/fusecp/portal.conf

log() {
    printf 'fusecp-portal: %s\n' "$*"
}

# Reads the portal configuration produced by the postinst. Keys are parsed
# manually (never sourced) so a value containing '=' is preserved verbatim.
read_portal_config() {
    ENTERPRISE_URL=http://localhost:9002
    if [ -f "$PORTAL_CONFIG" ]; then
        while IFS= read -r line; do
            case "$line" in
                *=*) ;;
                *) continue ;;
            esac
            key=${line%%=*}
            value=${line#*=}
            case "$key" in
                FUSECP_ENTERPRISE_SERVER_URL) ENTERPRISE_URL=$value ;;
            esac
        done < "$PORTAL_CONFIG"
    fi
    [ -n "$ENTERPRISE_URL" ] || ENTERPRISE_URL=http://localhost:9002
}

# Rewrites the active <EnterpriseServer> element of the deployed
# SiteSettings.config. Commented example lines (which begin with <!--) are
# never matched. SiteSettings.config may hold SMTP credentials set by the
# administrator after install, so it is made readable by the portal service
# only.
apply_enterprise_url() {
    if [ ! -f "$SETTINGS_FILE" ]; then
        log "warning: $SETTINGS_FILE not found; skipping EnterpriseServer configuration"
        return 0
    fi
    url=$(printf '%s' "$ENTERPRISE_URL" | sed 's/[&|]/\\&/g')
    sed -i "s|^\([[:space:]]*\)<EnterpriseServer>.*</EnterpriseServer>|\1<EnterpriseServer>$url</EnterpriseServer>|" "$SETTINGS_FILE"
    chown "$ACCOUNT:$ACCOUNT" "$SETTINGS_FILE"
    chmod 640 "$SETTINGS_FILE"
    log "EnterpriseServer location set to $ENTERPRISE_URL"
}

# Warns (never fails) when the ASP.NET Core Runtime 10 is missing, so a
# service that cannot start does not log a false "started". Detection uses the
# dotnet CLI when present, otherwise scans the standard install roots for the
# shared framework (the apphost needs the runtime files even without a CLI).
# Sets runtime_missing=1 when absent so the start reporting can repeat the hint.
warn_if_runtime_missing() {
    runtime_missing=0
    if command -v dotnet >/dev/null 2>&1; then
        if dotnet --list-runtimes 2>/dev/null | grep -q '^Microsoft\.AspNetCore\.App 10\.'; then
            return 0
        fi
    else
        for root in "${DOTNET_ROOT:-}" /usr/share/dotnet /usr/lib/dotnet /usr/local/share/dotnet; do
            [ -n "$root" ] || continue
            for dir in "$root"/shared/Microsoft.AspNetCore.App/10.*/; do
                if [ -d "$dir" ]; then
                    return 0
                fi
            done
        done
    fi
    runtime_missing=1
    log "error: ASP.NET Core Runtime 10 (Microsoft.AspNetCore.App) was not found; the service cannot start."
    log "hint: Debian/Ubuntu: apt-get install -y aspnetcore-runtime-10.0"
    log "hint: RHEL/Fedora: dnf install -y aspnetcore-runtime-10.0"
    log "hint: or anywhere: curl -sSL https://dot.net/v1/dotnet-install.sh | bash -s -- --runtime aspnetcore --channel 10.0"
}

configure() {
    mode=${1:-}

    read_portal_config

    # 0. dotnet CLI lookup: the Portal page-compilation launcher requires a
    # "dotnet" executable on the service PATH. Distribution runtime packages
    # provide /usr/bin/dotnet; a dotnet-install.sh install into
    # /usr/share/dotnet needs this symlink or every .aspx request fails with
    # an unhelpful NullReferenceException during compilation.
    if ! command -v dotnet >/dev/null 2>&1; then
        for candidate in /usr/share/dotnet/dotnet /usr/lib/dotnet/dotnet /usr/local/bin/dotnet; do
            if [ -x "$candidate" ]; then
                ln -sf "$candidate" /usr/local/bin/dotnet
                log "linked /usr/local/bin/dotnet -> $candidate for the page-compilation PATH lookup"
                break
            fi
        done
    fi

    # 1. Service account: system user, no home directory, no login shell.
    if ! getent group "$ACCOUNT" >/dev/null 2>&1; then
        groupadd --system "$ACCOUNT"
        log "created system group $ACCOUNT"
    fi
    if ! getent passwd "$ACCOUNT" >/dev/null 2>&1; then
        useradd --system --no-create-home --gid "$ACCOUNT" --shell /bin/false "$ACCOUNT"
        log "created system user $ACCOUNT"
    fi

    # 2. Runtime directory: private to the service account and root.
    mkdir -p "$DATA_DIR"
    chown "$ACCOUNT:$ACCOUNT" "$DATA_DIR"
    chmod 750 "$DATA_DIR"

    # 3. Enterprise server location (re-applied on every configure).
    apply_enterprise_url

    # 4. Listen address: bind all interfaces by default so the panel is
    # reachable from other hosts, matching the Enterprise package. Written
    # only on a fresh install; an administrator who edits or removes it keeps
    # their choice (later configures never re-create it).
    BIND_DIR=/etc/systemd/system/$SERVICE.service.d
    if [ "$mode" = fresh ] && [ ! -f "$BIND_DIR/49-listen.conf" ]; then
        mkdir -p "$BIND_DIR"
        printf '[Service]\nEnvironment=ASPNETCORE_URLS=http://0.0.0.0:9005\n' > "$BIND_DIR/49-listen.conf"
        log "portal will listen on all interfaces (http://0.0.0.0:9005)"
    fi

    # Runtime pre-check: report a missing ASP.NET Core Runtime 10 explicitly
    # before enabling/starting, so the failure has an explanation in the install
    # output. Non-fatal: provisioning stays idempotent and re-runnable.
    warn_if_runtime_missing

    # 5. Enable and (on a fresh install) start the service.
    if ! command -v systemctl >/dev/null 2>&1; then
        log "warning: systemctl not found; skipping service enable/start"
        return 0
    fi
    systemctl daemon-reload
    if systemctl enable "$SERVICE" >/dev/null 2>&1; then
        log "enabled $SERVICE"
    else
        log "warning: could not enable $SERVICE"
    fi
    if [ "$mode" = fresh ]; then
        if systemctl is-active --quiet "$SERVICE"; then
            log "service is already running"
        elif systemctl start "$SERVICE"; then
            # The unit is Type=simple, so start returns success at fork time.
            # Poll briefly so a process that dies right after start (missing
            # runtime, bad configuration) is reported honestly instead of as
            # "started". Reporting only; never stops or restarts anything.
            started=0
            i=0
            while [ "$i" -lt 10 ]; do
                if systemctl is-active --quiet "$SERVICE"; then started=1; break; fi
                sleep 1
                i=$((i + 1))
            done
            if [ "$started" = 1 ]; then
                log "started $SERVICE"
            else
                log "warning: $SERVICE did not stay running after start; inspect with: journalctl -u $SERVICE -n 50"
                if [ "$runtime_missing" = 1 ]; then
                    log "hint: the ASP.NET Core Runtime 10 was reported missing above; install it, then restart $SERVICE"
                fi
            fi
        else
            log "warning: $SERVICE failed to start; inspect with: journalctl -u $SERVICE -n 50"
            log "if the unit is blocked after repeated crashes ('start request repeated too quickly'), clear it with: sudo systemctl reset-failed $SERVICE"
        fi
    else
        log "upgrade mode: service left as-is; restart it to apply the new binaries"
    fi
}

remove() {
    if command -v systemctl >/dev/null 2>&1; then
        if systemctl is-enabled --quiet "$SERVICE" 2>/dev/null; then
            systemctl disable "$SERVICE" >/dev/null 2>&1 || true
            log "disabled $SERVICE"
        fi
        if systemctl is-active --quiet "$SERVICE"; then
            systemctl stop "$SERVICE" >/dev/null 2>&1 || log "warning: could not stop $SERVICE"
            log "stopped $SERVICE"
        fi
    fi
    log "the service account, runtime directory, and configuration are kept; remove them manually if intended"
}

case ${1:-} in
    configure)
        configure "${2:-}"
        ;;
    remove)
        remove
        ;;
    *)
        printf 'usage: %s {configure [fresh|upgrade] | remove}\n' "$0" >&2
        exit 2
        ;;
esac