#!/bin/sh
# FuseCP Enterprise Server package provisioning.
#
# Idempotent: safe to re-run during install, upgrade, or repair. Creates the
# service account and runtime directories, provisions the configured database
# (bootstrapping the local PostgreSQL role/database, or wiring an externally
# managed database of any supported engine), loads the schema into an empty
# database when the client tooling is present, generates and stores the
# serveradmin password on a fresh install, writes default configuration
# drop-ins when absent, and enables (and on a fresh install, starts) the
# systemd service.
#
# The database engine and connection details are read from
# /etc/fusecp/enterprise-db.conf, written by the package postinst from the
# administrator's answers. With no configuration file the historical behaviour
# is preserved: a local PostgreSQL database reached over the peer-auth socket.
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
DB_CONFIG=/etc/fusecp/enterprise-db.conf
DROPIN_DIR=/etc/systemd/system/$SERVICE.service.d

log() {
    printf 'fusecp-enterprise: %s\n' "$*"
}

# Reads the database configuration produced by the postinst. Keys are parsed
# manually (never sourced) so a value containing '=' is preserved verbatim.
read_db_config() {
    DB_TYPE=postgresql-local
    DB_HOST=
    DB_PORT=
    DB_NAME=FuseCP
    DB_USER=
    DB_PASSWORD=
    if [ -f "$DB_CONFIG" ]; then
        while IFS= read -r line; do
            case "$line" in
                *=*) ;;
                *) continue ;;
            esac
            key=${line%%=*}
            value=${line#*=}
            case "$key" in
                FUSECP_DB_TYPE) DB_TYPE=$value ;;
                FUSECP_DB_HOST) DB_HOST=$value ;;
                FUSECP_DB_PORT) DB_PORT=$value ;;
                FUSECP_DB_NAME) DB_NAME=$value ;;
                FUSECP_DB_USER) DB_USER=$value ;;
                FUSECP_DB_PASSWORD) DB_PASSWORD=$value ;;
            esac
        done < "$DB_CONFIG"
    fi
}

# Emits the FUSECP_CONNECTIONSTRING value for the configured engine. The
# provider-specific keywords mirror DatabaseUtils.BuildConnectionString so the
# Enterprise service parses the string identically to the interactive installer.
build_connection_string() {
    case "$DB_TYPE" in
        postgresql-local)
            # Peer authentication over the local socket; no embedded secret.
            printf 'DbType=PostgreSql;Host=/var/run/postgresql;Database=%s' "$DB_NAME"
            ;;
        postgresql-remote)
            printf 'DbType=PostgreSql;Host=%s;Port=%s;Database=%s;Username=%s;Password=%s' \
                "$DB_HOST" "$DB_PORT" "$DB_NAME" "$DB_USER" "$DB_PASSWORD"
            ;;
        mysql)
            printf 'DbType=MySql;Server=%s;Port=%s;User=%s;Password=%s;Database=%s' \
                "$DB_HOST" "$DB_PORT" "$DB_USER" "$DB_PASSWORD" "$DB_NAME"
            ;;
        mariadb)
            printf 'DbType=MariaDb;Server=%s;Port=%s;User=%s;Password=%s;Database=%s' \
                "$DB_HOST" "$DB_PORT" "$DB_USER" "$DB_PASSWORD" "$DB_NAME"
            ;;
        sqlserver)
            if [ -n "$DB_USER" ] || [ -n "$DB_PASSWORD" ]; then
                printf 'DbType=SqlServer;Server=%s;Initial Catalog=%s;User id=%s;Password=%s;TrustServerCertificate=true;' \
                    "$DB_HOST" "$DB_NAME" "$DB_USER" "$DB_PASSWORD"
            else
                printf 'DbType=SqlServer;Server=%s;Initial Catalog=%s;Integrated Security=SSPI;TrustServerCertificate=true;' \
                    "$DB_HOST" "$DB_NAME"
            fi
            ;;
        sqlite)
            printf 'DbType=Sqlite;Data Source=%s' "$DB_NAME"
            ;;
        *)
            log "error: unknown database type '$DB_TYPE'; expected one of postgresql-local, postgresql-remote, mysql, mariadb, sqlserver, sqlite."
            exit 1
            ;;
    esac
}

# Returns 0 when the configured engine already carries a schema, so the
# bundled (idempotent) install script is only replayed into an empty database.
# The function is always invoked in an if-condition, so a failing probe is
# reported as "schema not present" rather than aborting provisioning;
# load_schema's own attempt then produces the explicit warning.
schema_present() {
    case "$DB_TYPE" in
        postgresql-local)
            su postgres -c "psql -tAq -d '$DB_NAME' -c \"SELECT 'yes' FROM information_schema.tables WHERE table_schema = 'public' LIMIT 1\"" 2>/dev/null | grep -qx yes
            ;;
        postgresql-remote)
            PGPASSWORD="$DB_PASSWORD" psql -h "$DB_HOST" -p "$DB_PORT" -U "$DB_USER" -d "$DB_NAME" -tAq -c "SELECT 'yes' FROM information_schema.tables WHERE table_schema = 'public' LIMIT 1" 2>/dev/null | grep -qx yes
            ;;
        mysql|mariadb)
            MYSQL_PWD="$DB_PASSWORD" mysql -h "$DB_HOST" -P "$DB_PORT" -u "$DB_USER" -NBe "SELECT 'yes' FROM information_schema.tables WHERE table_schema = '$DB_NAME' LIMIT 1" 2>/dev/null | grep -qx yes
            ;;
        sqlserver)
            sqlcmd -S "$DB_HOST" -U "$DB_USER" -P "$DB_PASSWORD" -d "$DB_NAME" -h -1 -W -Q "SET NOCOUNT ON; SELECT CASE WHEN EXISTS (SELECT 1 FROM information_schema.tables) THEN 'yes' ELSE 'no' END" 2>/dev/null | grep -qx yes
            ;;
        sqlite)
            # SQLite is only safe to bootstrap into a database that does not
            # exist yet; the install script uses bare CREATE TABLE.
            [ -f "$DB_NAME" ] && sqlite3 "$DB_NAME" "SELECT name FROM sqlite_master WHERE type='table' AND name='__EFMigrationsHistory' LIMIT 1" 2>/dev/null | grep -qx __EFMigrationsHistory
            ;;
        *)
            return 1
            ;;
    esac
}

# Best-effort schema bootstrap. The bundled install script is idempotent, but it
# is only applied when the database carries no schema yet. A missing client tool
# or unreachable database is logged and skipped rather than failing provisioning,
# because the administrator may load the schema through the installer or manually.
load_schema() {
    script=
    case "$DB_TYPE" in
        postgresql-local|postgresql-remote) script="$BASE_DIR/install.postgresql.sql" ;;
        mysql|mariadb) script="$BASE_DIR/install.mysql.sql" ;;
        sqlserver) script="$BASE_DIR/install.sqlserver.sql" ;;
        sqlite) script="$BASE_DIR/install.sqlite.sql" ;;
        *) return 0 ;;
    esac

    if [ ! -f "$script" ]; then
        log "warning: $script is missing; skipping schema load"
        return 0
    fi

    if schema_present; then
        log "database schema already present; skipping schema load"
        log "to apply pending migrations run the installer upgrade flow"
        return 0
    fi

    # Capture the load result explicitly: a failure must not abort provisioning
    # under set -e, it is reported and the caller decides how fatal it is.
    failed=0
    case "$DB_TYPE" in
        postgresql-local)
            su -s /bin/sh "$ACCOUNT" -c "psql -v ON_ERROR_STOP=1 -q -d '$DB_NAME' -f '$script'" || failed=1
            ;;
        postgresql-remote)
            PGPASSWORD="$DB_PASSWORD" psql -h "$DB_HOST" -p "$DB_PORT" -U "$DB_USER" -d "$DB_NAME" -v ON_ERROR_STOP=1 -q -f "$script" || failed=1
            ;;
        mysql|mariadb)
            MYSQL_PWD="$DB_PASSWORD" mysql -h "$DB_HOST" -P "$DB_PORT" -u "$DB_USER" "$DB_NAME" < "$script" || failed=1
            ;;
        sqlserver)
            sqlcmd -S "$DB_HOST" -U "$DB_USER" -P "$DB_PASSWORD" -d "$DB_NAME" -i "$script" || failed=1
            ;;
        sqlite)
            if [ -f "$DB_NAME" ]; then
                log "warning: $DB_NAME already exists; not overwriting an existing SQLite database"
                return 0
            fi
            sqlite3 "$DB_NAME" < "$script" || failed=1
            ;;
        *)
            return 0
            ;;
    esac
    if [ "$failed" = 1 ]; then
        log "warning: schema load failed for $DB_TYPE; load it manually or run the installer upgrade flow"
        return 1
    fi
    log "loaded the database schema (this can take a minute)"
    return 0
}

# Generates a random password for the built-in serveradmin account on a fresh
# install. The schema seed leaves the password empty and the portal accepts an
# empty password while the stored one is empty, so a password must be set
# before the service is reachable. The generated password is stored in the
# database (plaintext, consistent with EncryptionEnabled=false), written to a
# root-only file, and echoed to the install console. It is never stored in
# debconf. The update is guarded on the stored password being empty, so a
# re-run or an administrator-set password is never overwritten.
bootstrap_serveradmin_password() {
    [ "$mode" = fresh ] || return 0

    case "$DB_TYPE" in
        postgresql-local|postgresql-remote) client=psql ;;
        mysql|mariadb) client=mysql ;;
        sqlserver) client=sqlcmd ;;
        sqlite) client=sqlite3 ;;
        *) return 0 ;;
    esac
    if ! command -v "$client" >/dev/null 2>&1; then
        log "warning: $client not found; skipping serveradmin password bootstrap"
        return 0
    fi

    # Probe first: only bootstrap while the account still carries the empty
    # seed password, so a re-run never replaces an administrator-set password
    # (and never writes a file entry that no longer matches the database).
    empty_probe=
    case "$DB_TYPE" in
        postgresql-local|postgresql-remote)
            empty_probe="SELECT 'yes' FROM \"Users\" WHERE \"UserID\" = 1 AND (\"Password\" IS NULL OR \"Password\" = '') LIMIT 1"
            ;;
        mysql|mariadb|sqlite)
            empty_probe="SELECT 'yes' FROM Users WHERE UserID = 1 AND (Password IS NULL OR Password = '') LIMIT 1"
            ;;
        sqlserver)
            empty_probe="SET NOCOUNT ON; SELECT CASE WHEN EXISTS (SELECT 1 FROM [dbo].[Users] WHERE [UserID] = 1 AND ([Password] IS NULL OR [Password] = '')) THEN 'yes' ELSE 'no' END"
            ;;
    esac

    probe_out=
    case "$DB_TYPE" in
        postgresql-local)
            probe_out=$(printf '%s\n' "$empty_probe" | su -s /bin/sh "$ACCOUNT" -c "psql -tAq -d '$DB_NAME'" 2>/dev/null) || probe_out=
            ;;
        postgresql-remote)
            probe_out=$(printf '%s\n' "$empty_probe" | PGPASSWORD="$DB_PASSWORD" psql -h "$DB_HOST" -p "$DB_PORT" -U "$DB_USER" -d "$DB_NAME" -tAq 2>/dev/null) || probe_out=
            ;;
        mysql|mariadb)
            probe_out=$(MYSQL_PWD="$DB_PASSWORD" mysql -h "$DB_HOST" -P "$DB_PORT" -u "$DB_USER" -NBe "$empty_probe" "$DB_NAME" 2>/dev/null) || probe_out=
            ;;
        sqlserver)
            probe_out=$(sqlcmd -S "$DB_HOST" -U "$DB_USER" -P "$DB_PASSWORD" -d "$DB_NAME" -h -1 -W -Q "$empty_probe" 2>/dev/null) || probe_out=
            ;;
        sqlite)
            if [ -f "$DB_NAME" ]; then
                probe_out=$(printf '%s\n' "$empty_probe" | sqlite3 "$DB_NAME" 2>/dev/null) || probe_out=
            fi
            ;;
    esac
    case "$probe_out" in
        *yes*) ;;
        *)
            log "serveradmin password already set; leaving it as-is"
            return 0
            ;;
    esac

    # Alphanumeric only, so the value is safe to embed in single-quoted SQL.
    password=$(tr -dc 'A-Za-z0-9' < /dev/urandom 2>/dev/null | head -c 20)
    if [ -z "$password" ]; then
        log "warning: could not generate a serveradmin password; set it manually"
        return 0
    fi

    case "$DB_TYPE" in
        postgresql-local|postgresql-remote)
            sql="UPDATE \"Users\" SET \"Password\" = '$password' WHERE \"UserID\" = 1 AND (\"Password\" IS NULL OR \"Password\" = '');"
            ;;
        mysql|mariadb|sqlite)
            sql="UPDATE Users SET Password = '$password' WHERE UserID = 1 AND (Password IS NULL OR Password = '');"
            ;;
        sqlserver)
            sql="UPDATE [dbo].[Users] SET [Password] = '$password' WHERE [UserID] = 1 AND ([Password] IS NULL OR [Password] = '');"
            ;;
    esac

    ok=1
    case "$DB_TYPE" in
        postgresql-local)
            printf '%s\n' "$sql" | su -s /bin/sh "$ACCOUNT" -c "psql -v ON_ERROR_STOP=1 -q -d '$DB_NAME'" || ok=0
            ;;
        postgresql-remote)
            printf '%s\n' "$sql" | PGPASSWORD="$DB_PASSWORD" psql -h "$DB_HOST" -p "$DB_PORT" -U "$DB_USER" -d "$DB_NAME" -v ON_ERROR_STOP=1 -q || ok=0
            ;;
        mysql|mariadb)
            printf '%s\n' "$sql" | MYSQL_PWD="$DB_PASSWORD" mysql -h "$DB_HOST" -P "$DB_PORT" -u "$DB_USER" "$DB_NAME" || ok=0
            ;;
        sqlserver)
            # sqlcmd requires an input file; keep it owner-only and remove it.
            sql_file=$(mktemp) || { log "warning: could not create a temporary file; skipping serveradmin password bootstrap"; return 0; }
            chmod 600 "$sql_file"
            printf '%s\n' "$sql" > "$sql_file"
            sqlcmd -S "$DB_HOST" -U "$DB_USER" -P "$DB_PASSWORD" -d "$DB_NAME" -i "$sql_file" || ok=0
            rm -f "$sql_file"
            ;;
        sqlite)
            if [ -f "$DB_NAME" ]; then
                printf '%s\n' "$sql" | sqlite3 "$DB_NAME" || ok=0
            else
                ok=0
            fi
            ;;
    esac

    if [ "$ok" != 1 ]; then
        log "warning: could not set the serveradmin password; the account keeps its empty password until one is set manually"
        return 0
    fi

    mkdir -p /etc/fusecp
    printf '%s\n' "$password" > /etc/fusecp/serveradmin-password
    chmod 600 /etc/fusecp/serveradmin-password
    log "serveradmin password written to /etc/fusecp/serveradmin-password"
    log "serveradmin password: $password"
}

configure() {
    mode=${1:-}

    read_db_config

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

    # 3. Database provisioning. The local PostgreSQL engine is bootstrapped in
    #    place (role + database + schema); every other engine is assumed to be
    #    managed by the administrator, so only the schema is bootstrapped.
    if [ "$DB_TYPE" = postgresql-local ]; then
        if ! su postgres -c "psql -tAqc 'SELECT 1'" >/dev/null 2>&1; then
            log "error: cannot connect to PostgreSQL as the postgres system account."
            log "Start PostgreSQL (for example: systemctl start postgresql), then re-run:"
            log "  dpkg --configure fusecp-enterprise"
            exit 1
        fi

        role_exists=0
        if su postgres -c "psql -tAqc \"SELECT 'yes' FROM pg_roles WHERE rolname = '$ACCOUNT' LIMIT 1\"" 2>/dev/null | grep -qx yes; then
            role_exists=1
        fi
        if [ "$role_exists" != 1 ]; then
            su postgres -c "psql -v ON_ERROR_STOP=1 -q -c 'CREATE ROLE \"$ACCOUNT\" LOGIN;'"
            log "created database role $ACCOUNT"
        fi

        db_exists=0
        if su postgres -c "psql -tAqc \"SELECT 'yes' FROM pg_database WHERE datname = '$DB_NAME' LIMIT 1\"" 2>/dev/null | grep -qx yes; then
            db_exists=1
        fi
        if [ "$db_exists" != 1 ]; then
            su postgres -c "psql -v ON_ERROR_STOP=1 -q -c 'CREATE DATABASE \"$DB_NAME\" OWNER \"$ACCOUNT\";'"
            log "created database $DB_NAME"
        fi
    fi

    # A schema-load failure is fatal only for the locally bootstrapped engine;
    # for externally managed databases it is reported and provisioning continues
    # so the administrator can load the schema through the installer upgrade flow.
    if ! load_schema; then
        if [ "$DB_TYPE" = postgresql-local ]; then
            log "error: the database schema could not be loaded for $DB_NAME"
            exit 1
        fi
        log "warning: continuing despite the failed schema load"
    fi

    # 4. serveradmin password (fresh installs only; never overwrites a set one).
    bootstrap_serveradmin_password

    # 5. Default configuration drop-ins. Only written when absent, so existing
    #    administrator configuration is never overwritten. The connection string
    #    may embed a password, so the drop-in is restricted to root.
    conn_string=$(build_connection_string)
    if [ ! -f "$DROPIN_DIR/50-connectionstring.conf" ]; then
        mkdir -p "$DROPIN_DIR"
        printf '[Service]\nEnvironment=FUSECP_CONNECTIONSTRING=%s\n' "$conn_string" > "$DROPIN_DIR/50-connectionstring.conf"
        chmod 600 "$DROPIN_DIR/50-connectionstring.conf"
        log "wrote connection-string drop-in 50-connectionstring.conf"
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
        if systemctl is-active --quiet "$SERVICE"; then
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