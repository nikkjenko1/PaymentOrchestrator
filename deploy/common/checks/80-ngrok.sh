#!/usr/bin/env bash
# Checks the ngrok tunnel, or checks that ngrok is off. A false [[ ]] test fails the check.
set -euo pipefail

# access_log is the nginx access log.
token_file=/etc/payment-orchestrator/ngrok.env
real_ip_file=/etc/nginx/payment-orchestrator.d/ngrok-real-ip.conf
access_log=/var/log/nginx/access.log

# Without a token file, ngrok must be off: the service isn't active or enabled, and the apt
# source and the real-IP file are gone.
# || true lets a command fail here, because a failure is the expected result.
if [[ ! -f $token_file ]]; then
    echo "No token file: the ngrok agent is not active or enabled, apt has no ngrok source, and nginx takes no client address from X-Forwarded-For"
    [[ "$(systemctl is-active ngrok.service || true)" != active ]]
    [[ "$(systemctl is-enabled ngrok.service 2>/dev/null || true)" != enabled ]]
    [[ ! -e /etc/apt/sources.list.d/ngrok.sources ]]
    [[ ! -e $real_ip_file ]]
    exit 0
fi

echo "The token file has mode 0600 and belongs to root"
[[ "$(stat -c '%a %U' "$token_file")" == '600 root' ]]

# apt-cache policy lists the sources with their priorities. The ngrok source has -1 (no package)
# by default, and the pin file gives the package ngrok the priority 500.
echo "apt takes the ngrok package from the ngrok source, and no other package"
policy="$(apt-cache policy)"
[[ $policy == *'-1 https://ngrok-agent.s3.amazonaws.com bookworm/main'* ]]
[[ $policy == *'ngrok -> '*' with priority 500'* ]]

echo "The ngrok agent is enabled and active, and it runs as its dynamic user"
systemctl is-enabled --quiet ngrok.service
systemctl is-active --quiet ngrok.service
[[ "$(ps -o user= -p "$(systemctl show -p MainPID --value ngrok.service)")" == ngrok ]]

echo "Nothing listens on 4040, the port of the agent web interface"
[[ -z "$(ss -Hltn 'sport = :4040')" ]]

# Wait up to 30 seconds for a url=https://... entry in the journal of this run of the service.
echo "The agent has a public URL"
invocation="$(systemctl show -p InvocationID --value ngrok.service)"
url=""
for _ in $(seq 30); do
    url="$(journalctl -o cat _SYSTEMD_INVOCATION_ID="$invocation" | grep -oP '\burl=\Khttps://[^ "]+' | tail -n 1 || true)"
    [[ -n $url ]] && break
    sleep 1
done
[[ $url == https://* ]]
echo "Public URL: $url"

# Read NGROK_URL from the token file, without quotes and spaces, in lower case.
# The check passes if no URL is set, or if it matches the URL of the agent.
echo "If the token file has NGROK_URL, the public URL is that URL"
wanted_url="$(sed -n 's/^NGROK_URL=//p' "$token_file" | tail -n 1 | tr -d "\"' \t\r")"
wanted_url="${wanted_url,,}"
[[ -z $wanted_url || ${url,,} == "https://${wanted_url#https://}" ]]

# The random marker makes the request easy to find in the nginx log.
echo "Through the public URL, /api/coffee returns 418, and /login returns the login form"
marker="ngrok-check-$RANDOM$RANDOM"
[[ "$(curl -s -o /dev/null -w '%{http_code}' "$url/api/coffee?$marker")" == 418 ]]
login_page="$(curl -fsS "$url/login")"
[[ $login_page == *__RequestVerificationToken* ]]

# The first field of the log line is the client address.
echo "nginx logs the public address of the client, not the address of the agent"
client="$(grep -F "$marker" "$access_log" | cut -d ' ' -f 1)"
[[ -n $client && $client != 127.0.0.1 ]]

# grep -Ff reads its search text from the token. The count of matching lines must be 0.
echo "The log of the agent does not contain the token"
grep -q '^NGROK_AUTHTOKEN=.' "$token_file"
[[ "$(journalctl -u ngrok.service -o cat | grep -cFf <(sed -n 's/^NGROK_AUTHTOKEN=//p' "$token_file") || true)" == 0 ]]
