#!/bin/sh
# FuseCP Portal package provisioning.
#
# Idempotent: safe to re-run during install, upgrade, or repair. Creates the
# service account and runtime directory, provisions a self-signed TLS
# certificate when none is configured, applies the configured Enterprise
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
CERT_FILE=/etc/fusecp/portal.pfx
HARDENED_OVERLAY=$BASE_DIR/bin_dotnet/appsettings.hardened.json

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

# Provisions a self-signed certificate (and the hardened-overlay entry that
# points Kestrel at it) when no certificate is configured, so fresh installs
# can serve HTTPS out of the box. Browsers will show a trust warning until an
# administrator replaces /etc/fusecp/portal.pfx with a trusted certificate -
# that replacement is the documented production path (README). Idempotent: an
# existing certificate file or an overlay that already configures
# ServerCertificate is never touched. Requires openssl; without it the step
# logs a warning and provisioning continues over HTTP (the plain-HTTP binding
# warning then reports the exposure). The overlay carries the PFX password, so
# certificate file and overlay are restricted to root + the portal service
# account (640); Kestrel fails at startup with an opaque file-open error when
# it cannot read them.
ensure_tls_certificate() {
    if [ -f "$CERT_FILE" ]; then
        log "TLS certificate already present at $CERT_FILE; leaving it as-is"
        return 0
    fi
    if grep -q "ServerCertificate" "$HARDENED_OVERLAY" 2>/dev/null; then
        log "TLS certificate already configured in $HARDENED_OVERLAY; leaving it as-is"
        return 0
    fi
    if ! command -v openssl >/dev/null 2>&1; then
        log "warning: openssl not found; skipping self-signed certificate provisioning (the portal will serve HTTP only)"
        return 0
    fi

    cert_password=$(tr -dc 'A-Za-z0-9' < /dev/urandom 2>/dev/null | head -c 24)
    if [ -z "$cert_password" ]; then
        log "warning: could not generate a certificate password; skipping self-signed certificate provisioning"
        return 0
    fi

    cert_cn=$(hostname 2>/dev/null || echo localhost)
    san_list="DNS:localhost,IP:127.0.0.1"
    if [ -n "$cert_cn" ] && [ "$cert_cn" != "localhost" ]; then
        san_list="$san_list,DNS:$cert_cn"
        cert_fqdn=$(hostname -f 2>/dev/null || true)
        if [ -n "$cert_fqdn" ] && [ "$cert_fqdn" != "$cert_cn" ]; then
            san_list="$san_list,DNS:$cert_fqdn"
        fi
    fi
    cert_ip=$(hostname -I 2>/dev/null | awk '{print $1}')
    if [ -z "$cert_ip" ]; then
        cert_ip=$(ip -4 -o addr show scope global 2>/dev/null | awk '{print $4}' | cut -d/ -f1 | head -1)
    fi
    if [ -n "$cert_ip" ]; then
        san_list="$san_list,IP:$cert_ip"
    fi

    mkdir -p /etc/fusecp
    (
        tmpdir=
        trap 'if [ -n "${tmpdir:-}" ]; then rm -rf "$tmpdir"; fi' EXIT
        tmpdir=$(mktemp -d) || exit 1
        cat > "$tmpdir/openssl.cnf" <<EOF
[req]
distinguished_name = dn
x509_extensions = v3_req
prompt = no
[dn]
CN = $cert_cn
[v3_req]
basicConstraints = CA:FALSE
keyUsage = digitalSignature, keyEncipherment
extendedKeyUsage = serverAuth
subjectAltName = $san_list
EOF
        openssl req -x509 -newkey rsa:2048 -nodes \
            -keyout "$tmpdir/key.pem" -out "$tmpdir/cert.pem" \
            -days 730 -config "$tmpdir/openssl.cnf" >/dev/null 2>&1 || exit 1
        openssl pkcs12 -export -out "$tmpdir/portal.pfx" \
            -inkey "$tmpdir/key.pem" -in "$tmpdir/cert.pem" \
            -passout "pass:$cert_password" >/dev/null 2>&1 || exit 1
        install -m 640 -o root -g "$ACCOUNT" "$tmpdir/portal.pfx" "$CERT_FILE" || exit 1
    ) || {
        log "warning: self-signed certificate generation failed; the portal will serve HTTP only"
        return 0
    }

    if [ ! -f "$HARDENED_OVERLAY" ]; then
        cat > "$HARDENED_OVERLAY" <<EOF
{
    "ServerCertificate": {
        "File": "$CERT_FILE",
        "Password": "$cert_password"
    }
}
EOF
        chown root:"$ACCOUNT" "$HARDENED_OVERLAY"
        chmod 640 "$HARDENED_OVERLAY"
        log "wrote TLS overlay $HARDENED_OVERLAY (ServerCertificate -> $CERT_FILE, mode 640)"
    else
        log "warning: $HARDENED_OVERLAY exists without a ServerCertificate entry; point it at $CERT_FILE with its password to enable HTTPS"
    fi

    # -nokeys (not -clcerts -noout): OpenSSL 3.x prints nothing for the latter.
    cert_expiry=$(openssl pkcs12 -in "$CERT_FILE" -passin "pass:$cert_password" -nokeys 2>/dev/null | openssl x509 -noout -enddate 2>/dev/null | sed 's/^notAfter=//')
    log "generated a self-signed certificate at $CERT_FILE${cert_expiry:+ (valid until $cert_expiry)}; browsers will warn until it is replaced with a trusted certificate"
    return 0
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

# Reports (never fails) when the portal listens on plain HTTP on a non-loopback
# address: credentials and session cookies then travel unencrypted, and older
# payloads whose Forms Authentication still requires SSL would loop remote
# sign-ins back to the login page. Effective listen URLs follow systemd
# precedence: drop-ins and the unit override the packaged appsettings.json
# applicationUrls. See README "Portal deployment and certificates".
warn_if_plain_http_binding() {
    urls=
    for f in /etc/systemd/system/$SERVICE.service.d/*.conf /etc/systemd/system/$SERVICE.service /lib/systemd/system/$SERVICE.service; do
        [ -f "$f" ] || continue
        val=$(sed -n 's/^[[:space:]]*Environment=ASPNETCORE_URLS=//p' "$f" 2>/dev/null | tail -1)
        if [ -n "$val" ]; then
            urls=$val
        fi
    done
    if [ -z "$urls" ] && [ -f "$BASE_DIR/bin_dotnet/appsettings.json" ]; then
        urls=$(sed -n 's/.*"applicationUrls"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p' "$BASE_DIR/bin_dotnet/appsettings.json" 2>/dev/null | head -1)
    fi
    [ -n "$urls" ] || return 0

    exposed=0
    for url in $urls; do
        case "$url" in
            http://*) ;;
            *) continue ;;
        esac
        rest=${url#*://}
        hostport=${rest%%/*}
        case "$hostport" in
            \[*) host=${hostport#\[}; host=${host%%\]*} ;;
            *:*) host=${hostport%%:*} ;;
            *)   host=$hostport ;;
        esac
        case "$host" in
            localhost|127.*|::1) ;;
            *) exposed=1 ;;
        esac
    done

    if [ "$exposed" = 1 ]; then
        log "warning: the portal listens on plain HTTP on a non-loopback address; credentials and session cookies travel unencrypted."
        log "hint: serve HTTPS instead - set ASPNETCORE_URLS=https://0.0.0.0:<port> in a systemd drop-in"
        log "hint: (a self-signed certificate is provisioned at /etc/fusecp/portal.pfx; replace it with a"
        log "hint: trusted certificate for production - see README, Portal deployment and certificates)."
    fi
    return 0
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

    # WebFormsForCore falls back to /tmp/Temporary_ASP.NET_Files-<user> for its
    # codegen tree. A tree left by a previous install whose UID was reassigned
    # makes every request fail with UnauthorizedAccessException (F-050). Remove
    # this package's stale tree when the service is not running; WebFormsForCore
    # recreates it owned by the service account on first request.
    if command -v systemctl >/dev/null 2>&1 && ! systemctl is-active --quiet "$SERVICE"; then
        CODEGEN_DIR=/tmp/Temporary_ASP.NET_Files-$ACCOUNT
        if [ -e "$CODEGEN_DIR" ]; then
            rm -rf "$CODEGEN_DIR"
            log "removed stale WebForms codegen tree $CODEGEN_DIR"
        fi
    fi

    # 3. Enterprise server location (re-applied on every configure).
    apply_enterprise_url

    # 4. Transport security: provision the self-signed certificate and the TLS
    # overlay when none is configured, so a fresh install can serve HTTPS.
    ensure_tls_certificate

    # 5. Listen address: bind all interfaces by default so the panel is
    # reachable from other hosts, matching the Enterprise package. Uses HTTPS
    # when a certificate is available (browsers warn until the self-signed
    # certificate is replaced); falls back to HTTP otherwise. Written only on
    # a fresh install; an administrator who edits or removes it keeps their
    # choice (later configures never re-create it).
    BIND_DIR=/etc/systemd/system/$SERVICE.service.d
    if [ "$mode" = fresh ] && [ ! -f "$BIND_DIR/49-listen.conf" ]; then
        mkdir -p "$BIND_DIR"
        if [ -f "$CERT_FILE" ]; then
            printf '[Service]\nEnvironment=ASPNETCORE_URLS=https://0.0.0.0:9001\n' > "$BIND_DIR/49-listen.conf"
            log "portal will listen on all interfaces (https://0.0.0.0:9001)"
        else
            printf '[Service]\nEnvironment=ASPNETCORE_URLS=http://0.0.0.0:9001\n' > "$BIND_DIR/49-listen.conf"
            log "portal will listen on all interfaces (http://0.0.0.0:9001)"
        fi
    fi

    # Runtime pre-check: report a missing ASP.NET Core Runtime 10 explicitly
    # before enabling/starting, so the failure has an explanation in the install
    # output. Non-fatal: provisioning stays idempotent and re-runnable.
    warn_if_runtime_missing

    # Report a plain-HTTP non-loopback bind before starting: credentials and
    # session cookies would travel unencrypted (and legacy payloads whose
    # Forms Authentication still requires SSL would loop remote sign-ins back
    # to the login page).
    warn_if_plain_http_binding

    # 6. Enable and (on a fresh install) start the service.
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
            # "started". Let a fast crash fail before the first probe and
            # treat a failed unit as not started. Reporting only; never stops
            # or restarts anything.
            started=0
            sleep 2
            i=0
            while [ "$i" -lt 10 ]; do
                if systemctl is-failed --quiet "$SERVICE"; then break; fi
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