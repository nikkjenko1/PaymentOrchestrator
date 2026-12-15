#!/usr/bin/env bash
# Sets up the daily database backup, with its own system user and a read-only database role.
set -euo pipefail

files_dir="$(dirname "$(readlink -f "$0")")/../files/backups"

# The backup runs as a system user that can't log in. id fails if the user doesn't exist yet.
if ! id -u payment-backup >/dev/null 2>&1; then
    useradd --system --user-group --home-dir /nonexistent --shell /usr/sbin/nologin payment-backup
fi
# The backup role can only read data. Create it if it's missing.
if [[ -z "$(runuser -u postgres -- psql -X -tA -c "SELECT 1 FROM pg_roles WHERE rolname = 'payment-backup'")" ]]; then
    runuser -u postgres -- psql -X -q -v ON_ERROR_STOP=1 -c 'CREATE ROLE "payment-backup" LOGIN IN ROLE pg_read_all_data'
fi

# The backup folder is only for payment-backup. Install the backup script, the service and the
# timer, and enable the timer. It runs the backup every day at 02:00.
install -d -m 0700 -o payment-backup -g payment-backup /var/backups/payment-orchestrator
install -m 0755 "$files_dir/payment-orchestrator-backup.sh" /usr/local/sbin/payment-orchestrator-backup
install -m 0644 "$files_dir/payment-orchestrator-backup.service" "$files_dir/payment-orchestrator-backup.timer" \
    /etc/systemd/system/
systemctl daemon-reload
systemctl enable payment-orchestrator-backup.timer
systemctl restart payment-orchestrator-backup.timer
