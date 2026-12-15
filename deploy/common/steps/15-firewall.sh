#!/usr/bin/env bash
# Closes every incoming port except SSH, HTTP and HTTPS.
set -euo pipefail

apt-get install -y ufw

# Deny incoming traffic by default, then open only SSH (22), HTTP (80) and HTTPS (443).
ufw default deny incoming
ufw default allow outgoing
ufw allow 22/tcp
ufw allow 80/tcp
ufw allow 443/tcp
# --force skips the yes/no question, which could cut the SSH session.
ufw --force enable
