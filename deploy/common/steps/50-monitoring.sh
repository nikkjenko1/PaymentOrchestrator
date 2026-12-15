#!/usr/bin/env bash
# Installs Prometheus and its exporters, and puts them behind nginx with a password.
set -euo pipefail

# services lists the packages. Each package has a systemd service with the same name.
files_dir="$(dirname "$(readlink -f "$0")")/../files/monitoring"
password_file=/root/prometheus-credentials
htpasswd=/etc/nginx/prometheus.htpasswd
journald_dropin=/etc/systemd/journald.conf.d/payment-orchestrator.conf
services=(prometheus prometheus-node-exporter prometheus-postgres-exporter prometheus-blackbox-exporter)

# Install without the recommended extras. The package versions go into the log.
apt-get install -y --no-install-recommends "${services[@]}"
apt-cache policy "${services[@]}"

# Check the config files before the services use them, so a bad file stops the step.
promtool check config "$files_dir/prometheus.yml"
promtool check rules "$files_dir/alerts.yml"
prometheus-blackbox-exporter --config.check --config.file "$files_dir/blackbox.yml"

# The database role for the postgres exporter. pg_monitor lets it read statistics and nothing else.
if [[ -z "$(runuser -u postgres -- psql -X -tA -c "SELECT 1 FROM pg_roles WHERE rolname = 'prometheus'")" ]]; then
    runuser -u postgres -- psql -X -q -v ON_ERROR_STOP=1 -c 'CREATE ROLE prometheus LOGIN IN ROLE pg_monitor'
fi

# Make a random password for the Prometheus page, once. umask 077 keeps the file private to root.
# Deleting the old nginx password file makes the step below write a new one.
if [[ ! -f $password_file ]]; then
    (
        umask 077
        printf 'Prometheus at https://<VM address>/prometheus/\nUser name: prometheus\nPassword: %s\n' \
            "$(openssl rand -hex 16)" > "$password_file"
    )
    rm -f "$htpasswd"
    echo "Created the Prometheus password in $password_file."
fi
# Make the nginx password file from the same password. <<< gives it to openssl as input,
# so it stays out of the process list. Mode 640 and the group www-data let nginx read it.
if [[ ! -f $htpasswd ]]; then
    password="$(sed -n 's/^Password: //p' "$password_file")"
    (
        umask 027
        printf 'prometheus:%s\n' "$(openssl passwd -6 -stdin <<<"$password")" > "$htpasswd"
    )
    chgrp www-data "$htpasswd"
fi

# The /etc/default files set the options of each service: listen on 127.0.0.1 only, the
# /prometheus/ path, the blackbox config, and the database login of the postgres exporter.
install -m 0644 "$files_dir/prometheus.yml" "$files_dir/alerts.yml" "$files_dir/blackbox.yml" /etc/prometheus/
install -m 0644 "$files_dir"/default/* /etc/default/

# Add the nginx config for the Prometheus page, test it, and reload nginx.
install -m 0644 "$files_dir/nginx-prometheus.conf" /etc/nginx/payment-orchestrator.d/prometheus.conf
nginx -t
systemctl reload nginx.service

# Keep the journal on disk (500 MB at most). cmp -s is quiet, so the restart runs only on a change.
if ! cmp -s "$files_dir/journald.conf" "$journald_dropin"; then
    install -D -m 0644 "$files_dir/journald.conf" "$journald_dropin"
    systemctl restart systemd-journald.service
fi

# Restart the services, so they load the new config.
systemctl restart "${services[@]}"
