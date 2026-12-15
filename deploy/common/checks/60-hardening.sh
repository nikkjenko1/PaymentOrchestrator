#!/usr/bin/env bash
# Checks SSH, fail2ban, automatic updates and the sandbox. A false [[ ]] test fails the check.
set -euo pipefail

# sshd -T prints the settings that sshd really uses, not only the ones in the files.
echo "sshd allows no password, no keyboard-interactive and no root login"
settings="$(sshd -T)"
grep -qx 'passwordauthentication no' <<<"$settings"
grep -qx 'kbdinteractiveauthentication no' <<<"$settings"
grep -qx 'permitrootlogin no' <<<"$settings"

# The status of the sshd jail must say that it reads the systemd journal.
echo "fail2ban is active, and its sshd jail reads the journal"
systemctl is-active --quiet fail2ban.service
fail2ban-client status sshd | grep -q 'Journal matches:'

# apt-config dump shows the apt settings that are in force.
echo "unattended-upgrades is installed and enabled in the apt settings"
[[ -x /usr/bin/unattended-upgrade ]]
apt_settings="$(apt-config dump)"
grep -qx 'APT::Periodic::Update-Package-Lists "1";' <<<"$apt_settings"
grep -qx 'APT::Periodic::Unattended-Upgrade "1";' <<<"$apt_settings"

# For each unit: systemd lists the drop-in file, no daemon reload is waiting, and the service runs.
echo "payment-api and payment-web load the sandbox drop-in and are active"
for unit in payment-api payment-web; do
    [[ "$(systemctl show -p DropInPaths --value "$unit.service")" == *"/etc/systemd/system/$unit.service.d/hardening.conf"* ]]
    [[ "$(systemctl show -p NeedDaemonReload --value "$unit.service")" == no ]]
    systemctl is-active --quiet "$unit.service"
done
