#!/usr/bin/env bash
# Installs PostgreSQL with a role and a database for the API. It listens on no TCP port.
set -euo pipefail

apt-get install -y postgresql

# Run psql as the postgres system user. -tA prints plain rows with no header.
# ON_ERROR_STOP makes an SQL error fail the step.
psql_postgres() {
    runuser -u postgres -- psql -X -q -v ON_ERROR_STOP=1 -tA "$@"
}

# The default pg_hba.conf has a peer rule. So the system user payment-api logs in as the role
# payment-api over the Unix socket, and the role needs no password.
# Create the role and the database only if they're missing, so a second run skips them.
if [[ -z "$(psql_postgres -c "SELECT 1 FROM pg_roles WHERE rolname = 'payment-api'")" ]]; then
    runuser -u postgres -- createuser payment-api
fi
if [[ -z "$(psql_postgres -c "SELECT 1 FROM pg_database WHERE datname = 'payment_orchestrator'")" ]]; then
    runuser -u postgres -- createdb --owner=payment-api payment_orchestrator
fi

# Peer login works over the Unix socket only, so PostgreSQL needs no TCP port.
# If it still listens on one, switch that off and restart it.
if [[ -n "$(psql_postgres -c 'SHOW listen_addresses')" ]]; then
    psql_postgres -c "ALTER SYSTEM SET listen_addresses = ''"
    systemctl restart postgresql.service
fi
