#!/usr/bin/env bash
# Checks Prometheus, its exporters and the journal. A false [[ ]] test stops the script.
set -euo pipefail

# Where Prometheus and the API listen.
prometheus=http://127.0.0.1:9090/prometheus
api=http://127.0.0.1:5000
# Load the shared admin login helper. It gives us admin_token.
source "$(dirname "$(readlink -f "$0")")/lib/admin-login.sh"
password_file=/root/prometheus-credentials
# The services to check, and the sorted job names that Prometheus must report.
services=(prometheus prometheus-node-exporter prometheus-postgres-exporter prometheus-blackbox-exporter)
jobs='["blackbox", "blackbox", "blackbox", "node", "postgres", "prometheus"]'

# For each service, find its process ID and list its listening sockets. There must be some,
# and each local address (column 4) must start with 127.0.0.1.
echo "The monitoring services are active, and each one listens only on 127.0.0.1"
for service in "${services[@]}"; do
    systemctl is-active --quiet "$service.service"
    pid="$(systemctl show -p MainPID --value "$service.service")"
    listeners="$(ss -Hltnp | grep "pid=$pid," || true)"
    [[ -n $listeners ]]
    [[ -z "$(awk '$4 !~ /^127\.0\.0\.1:/' <<<"$listeners")" ]]
done

# True when each expected target is up and each blackbox probe has the value 1.
monitoring_ready() {
    local targets probes
    targets="$(curl -fsS "$prometheus/api/v1/targets?state=active")"
    probes="$(curl -fsS -G "$prometheus/api/v1/query" --data-urlencode query=probe_success)"
    jq -e --argjson jobs "$jobs" '.data.activeTargets
        | (map(.labels.job) | sort) == $jobs
          and all(.health == "up")' <<<"$targets" >/dev/null &&
        jq -e '[.data.result[].value[1]] == ["1", "1", "1"]' <<<"$probes" >/dev/null
}

# Prometheus needs time to scrape, so try up to 20 times, 3 seconds apart. The last call
# outside the loop fails the check if it is still not ready.
echo "Each Prometheus target is up, and each blackbox probe succeeds"
for _ in $(seq 20); do
    monitoring_ready && break
    sleep 3
done
monitoring_ready

echo "The API route /api/admin/monitoring returns 401 with no token"
[[ "$(curl -s -o /dev/null -w '%{http_code}' "$api/api/admin/monitoring")" == 401 ]]

# The password and the token never show in the process list. They go through env and stdin.
echo "For the admin, the route shows Prometheus as available, each target up and each probe OK"
token="$(admin_token "$api/api/identity/login")"
printf 'Authorization: Bearer %s\n' "$token" \
    | curl -fsS -H @- "$api/api/admin/monitoring" \
    | jq -e --argjson jobs "$jobs" '.available
        and (.targets | map(.job) | sort) == $jobs
        and all(.targets[]; .health == "up")
        and all(.targets[] | select(.job == "blackbox"); .probeSuccess)' >/dev/null

# Count the alert rules in the file. Prometheus must report that many, none with an error.
echo "Prometheus loaded each alert rule of alerts.yml"
rule_count="$(grep -c '^ *- alert:' /etc/prometheus/alerts.yml)"
curl -fsS "$prometheus/api/v1/rules?type=alert" \
    | jq -e --argjson count "$rule_count" '[.data.groups[].rules[]] | length == $count and all(.health != "err")' >/dev/null

# The security headers in the first argument must each appear exactly once.
security_headers_once() {
    for name in strict-transport-security x-frame-options x-content-type-options referrer-policy; do
        [[ "$(grep -ci "^$name:" <<<"$1")" == 1 ]]
    done
    grep -qi "^content-security-policy: frame-ancestors 'none'" <<<"$1"
}

# First request: no password. Second request: curl -K - reads the user and password from stdin,
# so the password stays out of the process list.
echo "Through nginx, /prometheus/ returns 401 with no password and 200 with the password, with the security headers"
headers="$(curl -sS -o /dev/null -D - https://127.0.0.1/prometheus/classic/graph)"
grep -q '^HTTP/[0-9.]* 401' <<<"$headers"
security_headers_once "$headers"
password="$(sed -n 's/^Password: //p' "$password_file")"
headers="$(printf 'user = "prometheus:%s"\n' "$password" | curl -sS -o /dev/null -D - -K - https://127.0.0.1/prometheus/classic/graph)"
grep -q '^HTTP/[0-9.]* 200' <<<"$headers"
security_headers_once "$headers"

# A folder named after the machine ID in /var/log/journal means the journal is on disk.
# systemd-analyze shows the merged config. The last SystemMaxUse line is the one that counts.
echo "journald keeps the journal on disk, and its settings limit the journal to 500M"
[[ -d /var/log/journal/$(cat /etc/machine-id) ]]
systemd-analyze cat-config systemd/journald.conf | grep '^SystemMaxUse=' | tail -n 1 | grep -qx 'SystemMaxUse=500M'
