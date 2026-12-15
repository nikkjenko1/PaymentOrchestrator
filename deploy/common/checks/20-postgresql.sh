#!/usr/bin/env bash
# Checks that PostgreSQL works over the Unix socket only. A false [[ ]] test fails the check.
set -euo pipefail

echo "PostgreSQL accepts connections on the Unix socket"
pg_isready -q -h /var/run/postgresql

# The answer must be payment-api. That proves the peer login with no password.
echo "The OS user payment-api logs in with peer auth and no password"
[[ "$(runuser -u payment-api -- psql -X -h /var/run/postgresql -d payment_orchestrator -tAc 'SELECT current_user')" == payment-api ]]

# Nothing may listen on TCP port 5432.
echo "PostgreSQL does not listen on TCP port 5432"
[[ -z "$(ss -Htln 'sport = :5432')" ]]
