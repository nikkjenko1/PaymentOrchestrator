#!/usr/bin/env bash
# Checks nginx and TLS. A false [[ ]] test stops the script, so the check fails.
set -euo pipefail

# ca is the local CA file.
ca=/etc/payment-orchestrator/ca/rootCA.pem
# Load the shared admin login helper. It gives us admin_token and the admin login.
source "$(dirname "$(readlink -f "$0")")/lib/admin-login.sh"

# The addresses to test: the loopback address, then each IPv4 address of the VM.
ips=(127.0.0.1)
for ip in $(hostname -I); do
    [[ $ip == *:* ]] || ips+=("$ip")
done
# The Web UI sends no HSTS header for a loopback host, so the duplicate check needs a real address.
vm_ip="${ips[1]}"

echo "nginx is active, and its configuration is valid"
systemctl is-active --quiet nginx.service
nginx -t -q

# The page is not followed, so the check sees the redirect itself.
echo "HTTP returns 301 to the same path on HTTPS"
[[ "$(curl -s -o /dev/null -w '%{http_code} %{redirect_url}' http://127.0.0.1/login)" == "301 https://127.0.0.1/login" ]]

# --cacert makes curl trust our CA. curl fails if the cert doesn't match the address.
echo "The cert verifies for each address, and /login returns 200"
for ip in "${ips[@]}"; do
    curl -fsS -o /dev/null --cacert "$ca" "https://$ip/login"
done

# --resolve sends this name to 127.0.0.1, so no DNS lookup is needed.
echo "The cert verifies for the Hyper-V name $(hostname).mshome.net"
curl -fsS -o /dev/null --cacert "$ca" --resolve "$(hostname).mshome.net:443:127.0.0.1" \
    "https://$(hostname).mshome.net/login"

echo "The VM trusts its own CA, so curl verifies the cert with no CA option"
curl -fsS -o /dev/null https://127.0.0.1/login

# The Ubuntu client won't even offer TLS 1.1 by default, so the test lowers its security level
# (SECLEVEL=0). nginx must still refuse TLS 1.1, and the protocol version alert shows that it did.
# </dev/null ends the connection, and || true lets the script go on after the expected failure.
echo "nginx accepts TLS 1.2 and refuses TLS 1.1"
openssl s_client -connect 127.0.0.1:443 -tls1_2 -cipher 'DEFAULT:@SECLEVEL=0' </dev/null >/dev/null 2>&1
tls11="$(openssl s_client -connect 127.0.0.1:443 -tls1_1 -cipher 'DEFAULT:@SECLEVEL=0' </dev/null 2>&1 || true)"
[[ $tls11 == *'alert protocol version'* ]]

echo "A Web UI and an API response each have HSTS, X-Frame-Options, X-Content-Type-Options and Referrer-Policy once, and frame-ancestors 'none'"
# The count of each header must be exactly 1, so none is missing or doubled.
for path in /login /api/me; do
    headers="$(curl -sS -o /dev/null -D - --cacert "$ca" "https://$vm_ip$path")"
    for name in strict-transport-security x-frame-options x-content-type-options referrer-policy; do
        [[ "$(grep -ci "^$name:" <<<"$headers")" == 1 ]]
    done
    grep -qi "^content-security-policy: frame-ancestors 'none'" <<<"$headers"
done

# The password and the token never show in the process list. They go through env and stdin.
echo "Through nginx, the admin logs in, and /api/me needs the token"
token="$(admin_token --cacert "$ca" "https://$vm_ip/api/identity/login")"
printf 'Authorization: Bearer %s\n' "$token" | curl -fsS -o /dev/null --cacert "$ca" -H @- "https://$vm_ip/api/me"
[[ "$(curl -s -o /dev/null -w '%{http_code}' --cacert "$ca" "https://$vm_ip/api/me")" == 401 ]]

# A good login through the Web UI proves that it knows the API address (PaymentApi__BaseUrl).
# A Secure auth cookie proves that nginx tells the Web UI the visitor used HTTPS.
echo "Through nginx, the admin logs in to the Web UI form and gets a Secure auth cookie"
# jar is a temporary cookie file. The trap deletes it when the script ends.
# Step 1: load the login page and take the anti-forgery token out of the form.
jar="$(mktemp)"
trap 'rm -f "$jar"' EXIT
form_token="$(curl -fsS -c "$jar" --cacert "$ca" "https://$vm_ip/login" \
    | grep -oP 'name="__RequestVerificationToken" value="\K[^"]+')"
# Step 2: post the login form. jq builds the body, and @uri encodes each value.
login_result="$(FORM_TOKEN="$form_token" ADMIN_USER="$admin_user" ADMIN_PASSWORD="$admin_password" jq -rn \
    '"_handler=login&__RequestVerificationToken=\(env.FORM_TOKEN|@uri)&Input.UserName=\(env.ADMIN_USER|@uri)&Input.Password=\(env.ADMIN_PASSWORD|@uri)"' \
    | curl -sS -o /dev/null -w '%{http_code} %{redirect_url}' -b "$jar" -c "$jar" --cacert "$ca" --data @- "https://$vm_ip/login")"
# Step 3: the login must redirect to the home page, and the cookie file must hold a Secure
# .AspNetCore.Cookies cookie (column 4 is the Secure flag, column 6 is the name).
# With that cookie, the home page must return 200.
[[ $login_result == "302 https://$vm_ip/" ]]
[[ -n "$(awk -F'\t' '$4 == "TRUE" && $6 == ".AspNetCore.Cookies"' "$jar")" ]]
[[ "$(curl -sS -o /dev/null -w '%{http_code}' -b "$jar" --cacert "$ca" "https://$vm_ip/")" == 200 ]]

# curl doesn't speak WebSocket, so after the 101 it waits until --max-time ends it.
# Get a connection token first, then ask for the upgrade. || true ignores the timeout error.
echo "/_blazor upgrades to a WebSocket"
connection_token="$(curl -fsS --cacert "$ca" -X POST "https://$vm_ip/_blazor/negotiate?negotiateVersion=1" \
    | jq -er .connectionToken)"
status="$(curl -s -o /dev/null -w '%{http_code}' --max-time 3 --http1.1 --cacert "$ca" \
    -H 'Connection: Upgrade' -H 'Upgrade: websocket' -H 'Sec-WebSocket-Version: 13' \
    -H 'Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==' \
    "https://$vm_ip/_blazor?id=$connection_token" || true)"
[[ $status == 101 ]]

# The API routing ignores case and a trailing slash, so the limit must too. The user name doesn't
# exist, so no account gets locked. These requests come from 127.0.0.1, so the admin logins above
# (from the VM address) use another bucket.
# Send 7 quick login requests to each path. At least one answer must be 429 (too many requests).
echo "nginx limits the API login, also for a case variant and a trailing slash"
for path in /api/identity/login /api/identity/Login /api/identity/login/; do
    codes="$(for _ in 1 2 3 4 5 6 7; do
        curl -s -o /dev/null -w '%{http_code} ' --cacert "$ca" -H 'Content-Type: application/json' \
            -d '{"userName":"rate-limit-check","password":"x"}' "https://127.0.0.1$path"
    done)"
    [[ $codes == *429* ]]
done
