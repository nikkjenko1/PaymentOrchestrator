#!/usr/bin/env bash
# Installs nginx with a local CA and a certificate for it, and turns on HTTPS.
set -euo pipefail

files_dir="$(dirname "$(readlink -f "$0")")/../files/nginx"
ca_dir=/etc/payment-orchestrator/ca
tls_dir=/etc/payment-orchestrator/tls

# mkcert makes a local CA and certificates. The mkcert package version goes into the log.
apt-get install -y nginx mkcert
apt-cache policy mkcert

# Users reach the VM by its IP address, so the cert lists each one. A new address needs a new run.
# On a Windows host, the Hyper-V Default Switch also resolves <hostname>.mshome.net, so that name
# keeps working when the address changes.
names=("$(hostname)" "$(hostname).mshome.net" localhost 127.0.0.1)
# Add each IPv4 address of the VM. IPv6 addresses contain a colon, so skip them.
for ip in $(hostname -I); do
    [[ $ip == *:* ]] || names+=("$ip")
done

# Temporary folder for the new cert. The trap deletes it when the script ends.
work_dir="$(mktemp -d)"
trap 'rm -rf "$work_dir"' EXIT

# Folders for the CA, and for the server cert and key.
install -d -m 0755 "$ca_dir" "$tls_dir"
# mkcert makes the CA only once, when $CAROOT has none. So the CA key never changes, and a
# browser that trusts rootCA.pem once also trusts each new server cert.
# The cert covers all names. CAROOT=... sets the CA folder for this one command.
CAROOT="$ca_dir" mkcert -cert-file "$work_dir/server.pem" -key-file "$work_dir/server-key.pem" "${names[@]}"
install -m 0644 "$work_dir/server.pem" "$tls_dir/server.pem"
install -m 0600 "$work_dir/server-key.pem" "$tls_dir/server-key.pem"

# With the CA in the system store, curl and other tools verify the cert as they do a public one.
install -m 0644 "$ca_dir/rootCA.pem" /usr/local/share/ca-certificates/payment-orchestrator-ca.crt
update-ca-certificates

# Enable the site with a link (-f replaces an old one), and remove the default site.
# The .d folder holds extra config files that the site includes.
install -d -m 0755 /etc/nginx/payment-orchestrator.d
install -m 0644 "$files_dir/payment-orchestrator.conf" /etc/nginx/sites-available/payment-orchestrator.conf
ln -sfn /etc/nginx/sites-available/payment-orchestrator.conf /etc/nginx/sites-enabled/payment-orchestrator.conf
rm -f /etc/nginx/sites-enabled/default

# Test the config first, so a mistake stops the step before nginx loads it.
nginx -t
systemctl enable nginx.service
systemctl reload-or-restart nginx.service
