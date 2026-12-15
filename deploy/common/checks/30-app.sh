#!/usr/bin/env bash
# Checks the API and the web app. A false [[ ]] test stops the script, so the check fails.
set -euo pipefail

api=http://127.0.0.1:5000
# Load the shared admin login helper. It gives us admin_token.
source "$(dirname "$(readlink -f "$0")")/lib/admin-login.sh"

# The API runs its migrations before it listens, so early requests can fail. curl retries.
# -f makes curl fail on an HTTP error.
echo "API /health and /ready return 200"
curl -fs -o /dev/null --retry 30 --retry-delay 2 --retry-connrefused "$api/health"
curl -fsS -o /dev/null --retry 10 --retry-delay 2 "$api/ready"

echo "payment-api and payment-web are active"
systemctl is-active --quiet payment-api.service
systemctl is-active --quiet payment-web.service

# The password and the token never show in the process list. They go through env and stdin.
echo "The bootstrap admin logs in and has the Admin role"
token="$(admin_token "$api/api/identity/login")"
# jq -e fails unless the Admin role is in the list.
printf 'Authorization: Bearer %s\n' "$token" \
    | curl -fsS -H @- "$api/api/me" \
    | jq -e '.roles | any(. == "Admin")' >/dev/null

echo "/api/me without a token returns 401"
[[ "$(curl -s -o /dev/null -w '%{http_code}' "$api/api/me")" == 401 ]]

echo "Web UI /login returns 200"
curl -fs -o /dev/null --retry 30 --retry-delay 2 --retry-connrefused http://127.0.0.1:5001/login

# This runs after the login, because the login makes sure that a key exists.
echo "Each Data Protection key in the database is encrypted with the certificate"
[[ "$(runuser -u postgres -- psql -X -d payment_orchestrator -tAc \
    "SELECT count(*) > 0 AND bool_and(coalesce(xml, '') LIKE '%<encryptedSecret%') FROM data_protection_keys")" == t ]]
