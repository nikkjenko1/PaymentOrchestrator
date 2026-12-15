#!/usr/bin/env bash
# Usage: provision.sh <source dir>
# A second run is the redeploy, because every step is safe to repeat.
set -euo pipefail

if [[ $EUID -ne 0 ]]; then
    echo "provision.sh must run as root." >&2
    exit 1
fi
if [[ $# -ne 1 || ! -d $1 ]]; then
    echo "Usage: provision.sh <source dir>" >&2
    exit 1
fi

# Use absolute paths, because the script changes folder below.
# Below, DEBIAN_FRONTEND=noninteractive stops apt from asking questions.
src_dir="$(cd "$1" && pwd)"
common_dir="$(dirname "$(readlink -f "$0")")"
export DEBIAN_FRONTEND=noninteractive
# The postgres and system users can't read the home folder of the caller, so leave it.
cd /

# Run the steps in file name order (10, 15, 20, ...). Each one gets the source folder.
for step in "$common_dir"/steps/*.sh; do
    echo "==> $(basename "$step")"
    bash "$step" "$src_dir"
done

# The smoke test runs only when every step passed.
bash "$common_dir/smoke-test.sh"
