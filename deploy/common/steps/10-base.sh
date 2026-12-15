#!/usr/bin/env bash
# Installs the base tools and makes the system users for the API and the web app.
set -euo pipefail

# On the first boot, unattended-upgrades often holds the dpkg lock for some minutes. This makes
# each apt-get wait for the lock, and not fail at once.
printf 'DPkg::Lock::Timeout "300";\n' > /etc/apt/apt.conf.d/90dpkg-lock-timeout
# The other steps and the checks use curl and jq.
apt-get update
apt-get install -y curl jq

# Make a system user for the API and one for the web app. Neither can log in.
# id fails if the user doesn't exist, so a second run skips the block.
for user in payment-api payment-web; do
    if ! id -u "$user" >/dev/null 2>&1; then
        # No -m, because StateDirectory= in the unit makes /var/lib/<user> with the right owner.
        useradd --system --user-group --home-dir "/var/lib/$user" --shell /usr/sbin/nologin "$user"
    fi
done
