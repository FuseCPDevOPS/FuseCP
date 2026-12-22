#!/bin/sh
# FuseCP Core package provisioning.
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
#   provision-core.sh configure [fresh|upgrade]
#   provision-core.sh remove
#
# "fresh"   - first install: enable and start the service.
# "upgrade" - package update: a running service is left untouched so an active
#             panel session is not interrupted; restart it manually (or through
#             the installer) to apply the new binaries.

set -eu

SERVICE=fusecp-core
ACCOUNT=fusecp-core
BASE_DIR=/usr/lib/fusecp/core
DATA_DIR=/var/lib/fusecp/enterprise
WEBAPPS_DIR=$BASE_DIR/WebApplications
DB_CONFIG=/etc/fusecp/enterprise-db.conf
DROPIN_DIR=/etc/systemd/system/$SERVICE.service.d
SIGNER_SETUP_COMMAND=/usr/local/sbin/fusecp-certificate-signer-setup
CA_DIR=/etc/fusecp/certificate-authority
SIGNER_CONF=/etc/fusecp/certificate-signer.conf

log() {
    printf 'fusecp-core: %s\n' "$*"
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

# Generates a CryptoKey with the length and alphabet the Windows installer
# uses (Cryptor.GetRandomString(20)).
generate_crypto_key() {
    tr -dc 'abcdefghjklmnpqrstwxyz0123456789' < /dev/urandom 2>/dev/null | head -c 20
}

# Derives the AES-256 key and IV the way Cryptor.Encryptor() does.
# PasswordDeriveBytes is not PBKDF2; it is the legacy PKCS#5-style derivation:
#   base = SHA1^99(password || salt)          (salt = ASCII decimal length)
#   b0   = SHA1(base)                         (block prefix 0 writes no digits)
#   b1   = SHA1("1" || base)
#   b2   = SHA1("2" || base)
#   key  = b0[0:20] || b1[0:12]
#   iv   = b0[8:16] || b2[0:8]                (historical GetBytes quirk)
# Emits 96 hex characters (64 key + 32 IV). Requires OpenSSL; always call in
# an if-condition so a failing derivation is reported, not fatal.
derive_aes_key_iv() {
    command -v openssl >/dev/null 2>&1 || return 1
    (
        tmpdir=
        trap 'if [ -n "${tmpdir:-}" ]; then rm -rf "$tmpdir"; fi' EXIT
        tmpdir=$(mktemp -d) || exit 1

        key=$1
        # salt is the ASCII decimal length of the key, e.g. "20".
        printf '%s%s' "$key" "${#key}" > "$tmpdir/in"
        openssl dgst -sha1 -binary "$tmpdir/in" > "$tmpdir/base" || exit 1
        # ComputeBaseValue then applies SHA1 98 more times (iterations=100).
        i=1
        while [ "$i" -lt 99 ]; do
            openssl dgst -sha1 -binary "$tmpdir/base" > "$tmpdir/new" || exit 1
            mv "$tmpdir/new" "$tmpdir/base"
            i=$((i + 1))
        done

        openssl dgst -sha1 -binary "$tmpdir/base" > "$tmpdir/b0" || exit 1
        printf '1' > "$tmpdir/in"
        cat "$tmpdir/base" >> "$tmpdir/in"
        openssl dgst -sha1 -binary "$tmpdir/in" > "$tmpdir/b1" || exit 1
        printf '2' > "$tmpdir/in"
        cat "$tmpdir/base" >> "$tmpdir/in"
        openssl dgst -sha1 -binary "$tmpdir/in" > "$tmpdir/b2" || exit 1

        { head -c 20 "$tmpdir/b0"; head -c 12 "$tmpdir/b1"; } > "$tmpdir/key"
        { tail -c +9 "$tmpdir/b0" | head -c 8; head -c 8 "$tmpdir/b2"; } > "$tmpdir/iv"

        key_hex=$(od -An -tx1 -v "$tmpdir/key" | tr -d ' \n')
        iv_hex=$(od -An -tx1 -v "$tmpdir/iv" | tr -d ' \n')
        printf '%s%s' "$key_hex" "$iv_hex"
    )
}

# Reproduces Cryptor.Encrypt(): AES-256-CBC/PKCS7 over the UTF-8 value with
# the derived key/IV, emitted as "!" + Base64. Sets encrypt_out on success;
# returns non-zero when the tooling is unavailable or derivation fails.
encrypt_password() {
    key=$1
    value=$2
    derived=$(derive_aes_key_iv "$key") || return 1
    [ ${#derived} -eq 96 ] || return 1
    key_hex=$(printf '%s' "$derived" | cut -c1-64)
    iv_hex=$(printf '%s' "$derived" | cut -c65-96)
    cipher=$(printf '%s' "$value" | openssl enc -aes-256-cbc \
        -K "$key_hex" -iv "$iv_hex" -base64 -A 2>/dev/null)
    [ -n "$cipher" ] || return 1
    encrypt_out="!$cipher"
}

# Generates a random password for the built-in serveradmin account on a fresh
# install. The schema seed leaves the password empty and the portal accepts an
# empty password while the stored one is empty, so a password must be set
# before the service is reachable. A CryptoKey is generated and the password
# is encrypted the same way Cryptor.Encrypt does, so the portal decrypts it at
# login; the key is written to the configuration drop-in by the caller and to
# /etc/fusecp/crypto-key for backup. When the encryption tooling is unavailable
# the password is stored unencrypted and crypto_key is left empty, which keeps
# EncryptionEnabled=false. The password itself is written to a root-only file
# and echoed to the install console; it is never stored in debconf. The update
# is guarded on the stored password being empty, so a re-run or an
# administrator-set password is never overwritten.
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

    # Encrypt the password with a generated CryptoKey the same way
    # Cryptor.Encrypt does. crypto_key is consumed by the configuration
    # drop-in writer below; an empty value keeps EncryptionEnabled=false.
    crypto_key=$(generate_crypto_key)
    stored_password=
    if [ -n "$crypto_key" ] && command -v openssl >/dev/null 2>&1; then
        if encrypt_password "$crypto_key" "$password"; then
            stored_password=$encrypt_out
        fi
    fi
    if [ -z "$stored_password" ]; then
        crypto_key=
        stored_password=$password
        log "warning: encryption tooling unavailable; storing the serveradmin password unencrypted"
    fi

    case "$DB_TYPE" in
        postgresql-local|postgresql-remote)
            sql="UPDATE \"Users\" SET \"Password\" = '$stored_password' WHERE \"UserID\" = 1 AND (\"Password\" IS NULL OR \"Password\" = '');"
            ;;
        mysql|mariadb|sqlite)
            sql="UPDATE Users SET Password = '$stored_password' WHERE UserID = 1 AND (Password IS NULL OR Password = '');"
            ;;
        sqlserver)
            sql="UPDATE [dbo].[Users] SET [Password] = '$stored_password' WHERE [UserID] = 1 AND ([Password] IS NULL OR [Password] = '');"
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
    if [ -n "$crypto_key" ]; then
        printf '%s\n' "$crypto_key" > /etc/fusecp/crypto-key
        chmod 600 /etc/fusecp/crypto-key
        log "CryptoKey stored in the configuration drop-in and /etc/fusecp/crypto-key; back it up, encrypted data is unrecoverable without it"
    fi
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

    read_db_config

    case "$DB_TYPE" in
        sqlite)
            log "warning: SQLite was selected; it is intended for development and testing only and does not support concurrent multi-administrator workloads."
            ;;
    esac

    # 1. Service account: system user, no home directory, no login shell.
    if ! getent group "$ACCOUNT" >/dev/null 2>&1; then
        groupadd --system "$ACCOUNT"
        log "created system group $ACCOUNT"
    fi
    if ! getent passwd "$ACCOUNT" >/dev/null 2>&1; then
        useradd --system --no-create-home --gid "$ACCOUNT" --shell /bin/false "$ACCOUNT"
        log "created system user $ACCOUNT"
    fi

    # 2. Runtime directories owned by the service account. DATA_DIR holds
    #    DataProtection keys and other secret state: 750 keeps it private to
    #    the service account and root (the portal and other accounts must not
    #    traverse it).
    mkdir -p "$DATA_DIR" "$WEBAPPS_DIR"
    chown "$ACCOUNT:$ACCOUNT" "$DATA_DIR" "$WEBAPPS_DIR"
    chmod 750 "$DATA_DIR"

    # The standalone CA entry point is NOT package-owned: the installer replaces
    # this file with its marker-managed command on first setup, and package
    # upgrades must never clobber that managed content. Create it only when no
    # file exists at the path (stub or managed); never modify an existing one.
    # The stub text is byte-identical to LinuxEnterpriseCertificateSignerService.
    # PackageSetupCommandStub in the installer source (drift-guarded by a test).
    if [ ! -e "$SIGNER_SETUP_COMMAND" ] && [ ! -L "$SIGNER_SETUP_COMMAND" ]; then
        mkdir -p /usr/local/sbin
        cat > "$SIGNER_SETUP_COMMAND" <<'EOF'
#!/bin/sh
set -eu
exec /usr/lib/fusecp/installer/FuseCP.Installer --certificate-signer-setup
EOF
        chmod 755 "$SIGNER_SETUP_COMMAND"
        log "created the Enterprise certificate signer entry point $SIGNER_SETUP_COMMAND"
    fi

    # 3. Database provisioning. The local PostgreSQL engine is bootstrapped in
    #    place (role + database + schema); every other engine is assumed to be
    #    managed by the administrator, so only the schema is bootstrapped.
    if [ "$DB_TYPE" = postgresql-local ]; then
        if ! su postgres -c "psql -tAqc 'SELECT 1'" >/dev/null 2>&1; then
            log "error: cannot connect to PostgreSQL as the postgres system account."
            log "Start PostgreSQL (for example: systemctl start postgresql), then re-run:"
            log "  dpkg --configure fusecp-core"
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

    # 4. serveradmin password (fresh installs only; never overwrites a set
    #    one). Encryption is only used when this run also writes the
    #    configuration drop-in, so the CryptoKey and the stored password
    #    always agree.
    crypto_key=
    if [ "$mode" = fresh ]; then
        if [ -f "$DROPIN_DIR/50-configuration.conf" ]; then
            log "warning: configuration drop-in already exists; serveradmin password bootstrap skipped (set the password manually if the account is still empty)"
        else
            bootstrap_serveradmin_password
        fi
    fi

    # 5. Default configuration drop-ins. Only written when absent, so existing
    #    administrator configuration is never overwritten. The connection string
    #    and the CryptoKey may embed secrets, so the drop-ins are root-only.
    conn_string=$(build_connection_string)
    if [ ! -f "$DROPIN_DIR/50-connectionstring.conf" ]; then
        mkdir -p "$DROPIN_DIR"
        printf '[Service]\nEnvironment=FUSECP_CONNECTIONSTRING=%s\n' "$conn_string" > "$DROPIN_DIR/50-connectionstring.conf"
        chmod 600 "$DROPIN_DIR/50-connectionstring.conf"
        log "wrote connection-string drop-in 50-connectionstring.conf"
    fi
    if [ ! -f "$DROPIN_DIR/50-configuration.conf" ]; then
        mkdir -p "$DROPIN_DIR"
        if [ -n "$crypto_key" ]; then
            cat > "$DROPIN_DIR/50-configuration.conf" <<CONF
[Service]
Environment=Core__EncryptionEnabled=true
Environment=Core__CryptoKey=$crypto_key
Environment=Core__WebApplicationPath=/usr/lib/fusecp/core/WebApplications
Environment=Core__ServerRequestTimeout=3600
Environment=ASPNETCORE_URLS=http://localhost:9002
CONF
        else
            cat > "$DROPIN_DIR/50-configuration.conf" <<'CONF'
[Service]
Environment=Core__EncryptionEnabled=false
Environment=Core__WebApplicationPath=/usr/lib/fusecp/core/WebApplications
Environment=Core__ServerRequestTimeout=3600
Environment=ASPNETCORE_URLS=http://localhost:9002
CONF
        fi
        chmod 600 "$DROPIN_DIR/50-configuration.conf"
        log "wrote default configuration drop-in 50-configuration.conf"
    fi

    # Runtime pre-check: report a missing ASP.NET Core Runtime 10 explicitly
    # before enabling/starting, so the failure has an explanation in the install
    # output. Non-fatal: provisioning stays idempotent and re-runnable.
    warn_if_runtime_missing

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

    # CA provisioning is a separate explicit step that package hooks never run.
    # On a fresh install without CA state yet, report the entry point so the
    # administrator knows what to do next. Informational only — never fails.
    if [ "$mode" = fresh ] && [ ! -d "$CA_DIR" ] && [ ! -f "$SIGNER_CONF" ]; then
        log "the Enterprise certificate authority is not provisioned yet"
        log "run: sudo $SIGNER_SETUP_COMMAND   (or re-run the installer with -linux-ca-provision=<absolute-backup-path>)"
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