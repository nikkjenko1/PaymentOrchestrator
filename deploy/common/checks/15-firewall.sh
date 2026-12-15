#!/usr/bin/env bash
# Checks the firewall rules. A false [[ ]] test stops the script, so the check fails.
set -euo pipefail

# The exact rules that step 15 must make, IPv4 first, then IPv6.
expected_rules='22/tcp ALLOW Anywhere
80/tcp ALLOW Anywhere
443/tcp ALLOW Anywhere
22/tcp (v6) ALLOW Anywhere (v6)
80/tcp (v6) ALLOW Anywhere (v6)
443/tcp (v6) ALLOW Anywhere (v6)'

echo "ufw is active, denies incoming and allows outgoing by default"
status="$(ufw status verbose)"
grep -qx 'Status: active' <<<"$status"
grep -q '^Default: deny (incoming), allow (outgoing),' <<<"$status"

echo "ufw allows only 22, 80 and 443 over TCP, on IPv4 and IPv6"
# Take the rules from ufw status (drop the header and extra spaces). Sort both lists, so the
# order doesn't matter.
[[ "$(ufw status | sed '1,/^--/d' | awk 'NF {$1 = $1; print}' | sort)" == "$(sort <<<"$expected_rules")" ]]
