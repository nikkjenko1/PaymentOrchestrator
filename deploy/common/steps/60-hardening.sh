#!/usr/bin/env bash
# Hardens SSH, and adds fail2ban, automatic updates and a sandbox for the two app services.
set -euo pipefail

files_dir="$(dirname "$(readlink -f "$0")")/../files/hardening"

# fail2ban blocks hosts with many failed logins. unattended-upgrades installs security updates.
# The package versions go into the log.
apt-get install -y fail2ban nftables unattended-upgrades
apt-cache policy ufw fail2ban unattended-upgrades

# SSH settings: no password login and no root login. sshd -t tests the config first (it needs
# the folder /run/sshd), and the step stops if the test fails.
# The reload happens only if the SSH service runs.
install -m 0644 "$files_dir/sshd.conf" /etc/ssh/sshd_config.d/10-hardening.conf
install -d -m 0755 /run/sshd
sshd -t
systemctl try-reload-or-restart ssh.service

# Give both app services the same sandbox settings, in a systemd drop-in file.
# cmp -s is quiet, so the restart runs only when the file changed.
for unit in payment-api payment-web; do
    dropin="/etc/systemd/system/$unit.service.d/hardening.conf"
    if ! cmp -s "$files_dir/sandbox.conf" "$dropin"; then
        install -D -m 0644 "$files_dir/sandbox.conf" "$dropin"
        systemctl daemon-reload
        systemctl restart "$unit.service"
    fi
done
