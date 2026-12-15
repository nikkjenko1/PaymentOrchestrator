#!/usr/bin/env bash
# Runs every check, so that one run shows all failures.
# set -e stops the script on its own errors only. The loop below catches a failed check,
# so one failed check doesn't stop the others.
set -euo pipefail

checks_dir="$(dirname "$(readlink -f "$0")")/checks"
cd /

# The if catches a failed check, so the loop goes on with the next one.
failed=0
for check in "$checks_dir"/*.sh; do
    echo "--> $(basename "$check")"
    if ! bash "$check"; then
        echo "FAIL: $(basename "$check")" >&2
        failed=1
    fi
done

if [[ $failed -ne 0 ]]; then
    echo "Smoke test failed." >&2
    exit 1
fi
echo "Smoke test passed."
