#!/bin/sh
# FuseCP Enterprise Server package provisioning.
#
# Idempotent: safe to re-run during install, upgrade, or repair. Creates the
# service account, runtime directories, the PostgreSQL role/database, loads the
# schema on a fresh database (only), writes default configuration drop-ins when
# absent, and enables (and on a fresh install, starts) the systemd service.
#
# Usage:
#   provision-enterprise.sh configure [fresh|upgrade]
#   provision-enterprise.sh remove
#
# "fresh"   - first install: enable and start the service.
# "upgrade" - package update: a running service is left untouched so an active
#             panel session is not interrupted; restart it manually (or through
#             the installer) to apply the new binaries.

set -eu

SERVICE=fusecp-enterpriseserver
ACCOUNT=fusecp-enterprise
BASE_DIR=/usr/lib/fusecp/enterprise
DATA_DIR=/var/lib/fusecp/enterprise
CA_DIR=/var/lib/fusecp/certificate-authority
WEBAPPS_DIR=$BASE_DIR/WebApplications
SQL_FILE=$BASE_DIR/install.postgresql.sql
DROPIN_DIR=/etc/systemd/system/$SERVICE.service.d

log() {
    printf 'fusecp-enterprise: %s\n' "$*"
}

configure() {
    mode=${1:-}

    # The database must be reachable before anything else can be provisioned.
    if ! su postgres -c "psql -tAqc 'SELECT 1'" >/dev/null 2>&1; then
        log "error: cannot connect to PostgreSQL as the postgres system account."
        log "Start PostgreSQL (for example: systemctl start postgresql), then re-run:"
        log "  dpkg --configure fusecp-enterprise"
        exit 1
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

    # 2. Runtime directories owned by the service account.
    mkdir -p "$DATA_DIR" "$CA_DIR" "$WEBAPPS_DIR"
    chown "$ACCOUNT:$ACCOUNT" "$DATA_DIR" "$WEBAPPS_DIR"

    # 3. Database role and database. Peer authentication requires the role name
    #    to match the service account name, so no password is created.
    role_exists=0
    if su postgres -c "psql -tAqc \"SELECT 'yes' FROM pg_roles WHERE rolname = '$ACCOUNT' LIMIT 1\"" 2>/dev/null | grep -qx yes; then
        role_exists=1
    fi
    if [ "$role_exists" != 1 ]; then
        su postgres -c "psql -v ON_ERROR_STOP=1 -q -c 'CREATE ROLE \"$ACCOUNT\" LOGIN;'"
        log "created database role $ACCOUNT"
    fi

    db_exists=0
    if su postgres -c "psql -tAqc \"SELECT 'yes' FROM pg_database WHERE datname = 'FuseCP' LIMIT 1\"" 2>/dev/null | grep -qx yes; then
        db_exists=1
    fi
    if [ "$db_exists" != 1 ]; then
        su postgres -c "psql -v ON_ERROR_STOP=1 -q -c 'CREATE DATABASE \"FuseCP\" OWNER \"$ACCOUNT\";'"
        log "created database FuseCP"
    fi

    # 4. Schema: loaded as the service account so that account owns every
    #    object. The bundled script is an idempotent EF migration script, but
    #    it is only applied when the database does not carry a schema yet; on
    #    an existing database pending migrations are applied by the installer
    #    upgrade flow, never implicitly here.
    schema_exists=0
    if [ "$db_exists" = 1 ] && su postgres -c "psql -tAq -d FuseCP -c \"SELECT 'yes' FROM information_schema.tables WHERE table_schema = 'public' LIMIT 1\"" 2>/dev/null | grep -qx yes; then
        schema_exists=1
    fi
    if [ "$schema_exists" != 1 ]; then
        if [ ! -f "$SQL_FILE" ]; then
            log "error: $SQL_FILE is missing; cannot provision the database schema."
            exit 1
        fi
        su -s /bin/sh "$ACCOUNT" -c "psql -v ON_ERROR_STOP=1 -q -d FuseCP -f '$SQL_FILE'"
        log "loaded the database schema (this can take a minute)"
    else
        log "database schema already present; skipping schema load"
        log "to apply pending migrations run the installer upgrade flow"
    fi

    # 5. Default configuration drop-ins. Only written when absent, so existing
    #    administrator configuration is never overwritten.
    if [ ! -f "$DROPIN_DIR/50-connectionstring.conf" ]; then
        mkdir -p "$DROPIN_DIR"
        cat > "$DROPIN_DIR/50-connectionstring.conf" <<'CONF'
[Service]
Environment=FUSECP_CONNECTIONSTRING=DbType=PostgreSql;Host=/var/run/postgresql;Database=FuseCP
CONF
        log "wrote default connection-string drop-in 50-connectionstring.conf"
    fi
    if [ ! -f "$DROPIN_DIR/50-configuration.conf" ]; then
        mkdir -p "$DROPIN_DIR"
        cat > "$DROPIN_DIR/50-configuration.conf" <<'CONF'
[Service]
Environment=EnterpriseServer__EncryptionEnabled=false
Environment=EnterpriseServer__WebApplicationPath=/usr/lib/fusecp/enterprise/WebApplications
Environment=EnterpriseServer__ServerRequestTimeout=3600
CONF
        log "wrote default configuration drop-in 50-configuration.conf"
    fi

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
            log "started $SERVICE"
        else
            log "warning: $SERVICE failed to start; inspect with: journalctl -u $SERVICE -n 50"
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
        if systemctl is-active --quiet "$SERVICE" 2>/dev/null; then
            systemctl stop "$SERVICE" >/dev/null 2>&1 || log "warning: could not stop $SERVICE"
            log "stopped $SERVICE"
        fi
    fi
    log "the database, database role, service account, and configuration drop-ins are kept; remove them manually if intended"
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