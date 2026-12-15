#!/usr/bin/env bash
# Sets up the optional public ngrok tunnel, or switches it off when there is no token file.
set -euo pipefail

files_dir="$(dirname "$(readlink -f "$0")")/../files/ngrok"
token_file=/etc/payment-orchestrator/ngrok.env
unit_file=/etc/systemd/system/ngrok.service
real_ip_file=/etc/nginx/payment-orchestrator.d/ngrok-real-ip.conf

# The public URL is optional. Without the token file this step switches ngrok off and stops: it
# stops the service, removes the apt source and the nginx real-IP file, but keeps the package.
if [[ ! -f $token_file ]]; then
    echo "$token_file does not exist, so the VM gets no public URL."
    if [[ -f $unit_file ]]; then
        systemctl disable --now ngrok.service
    fi
    rm -f /etc/apt/sources.list.d/ngrok.sources /etc/apt/preferences.d/ngrok.pref /etc/apt/keyrings/ngrok.asc
    if [[ -f $real_ip_file ]]; then
        rm "$real_ip_file"
        nginx -t
        systemctl reload nginx.service
    fi
    exit 0
fi

# Only root can read the token file. Stop if it has no token value.
chown root:root "$token_file"
chmod 0600 "$token_file"
if ! grep -q '^NGROK_AUTHTOKEN=.' "$token_file"; then
    echo "$token_file has no value after NGROK_AUTHTOKEN=." >&2
    exit 1
fi

# Add the ngrok apt source with its key and a pin file, then install ngrok.
# The pin file lets apt take only the ngrok package from that source.
install -m 0644 "$files_dir/ngrok.asc" /etc/apt/keyrings/ngrok.asc
install -m 0644 "$files_dir/ngrok.sources" /etc/apt/sources.list.d/ngrok.sources
install -m 0644 "$files_dir/ngrok.pref" /etc/apt/preferences.d/ngrok.pref
apt-get update
apt-get install -y ngrok
apt-cache policy ngrok

# Let nginx take the visitor address from X-Forwarded-For,
# when the request comes from ngrok on 127.0.0.1.
install -m 0644 "$files_dir/nginx-real-ip.conf" "$real_ip_file"
nginx -t
systemctl reload nginx.service

# Install the ngrok config and the unit, then start the tunnel.
install -m 0644 "$files_dir/ngrok.yml" /etc/payment-orchestrator/ngrok.yml
install -m 0644 "$files_dir/ngrok.service" "$unit_file"
systemctl daemon-reload
systemctl enable ngrok.service
systemctl restart ngrok.service
