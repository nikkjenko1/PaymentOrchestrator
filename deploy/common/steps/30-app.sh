#!/usr/bin/env bash
# Builds the app on the VM and starts the API and the web app as services.
set -euo pipefail

# $1 is the source folder that provision.sh passes in.
src_dir="$1"
files_dir="$(dirname "$(readlink -f "$0")")/../files/app"
app_dir=/opt/payment-orchestrator
config_dir=/etc/payment-orchestrator
api_env="$config_dir/api.env"
pfx="$config_dir/dataprotection.pfx"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

# The SDK builds the app and rsync copies the source. The package version goes into the log.
apt-get install -y dotnet-sdk-10.0 rsync
apt-cache policy dotnet-sdk-10.0

# Build in a temporary folder. The trap deletes it when the script ends, also after an error.
work_dir="$(mktemp -d)"
trap 'rm -rf "$work_dir"' EXIT

# The secrets and the certificate are made only once. A new certificate can't read the keys
# that the old one encrypted, so this step never replaces the PFX.
if [[ ! -f $api_env ]]; then
    if [[ -e $pfx ]]; then
        echo "$pfx exists, but $api_env with its password does not." >&2
        echo "Count the keys: sudo -u postgres psql -d payment_orchestrator -c 'SELECT count(*) FROM data_protection_keys'" >&2
        echo "If the count is 0 or the table does not exist, no key uses this PFX: delete it and run again." >&2
        echo "Otherwise restore $api_env from the backup." >&2
        exit 1
    fi
    install -d -m 0755 "$config_dir"

    # Identity in Production wants an upper case letter, a lower case letter, a digit and a symbol.
    # The random hex is the real secret. The -Aa1 suffix only meets that rule.
    admin_password="$(openssl rand -hex 16)-Aa1"
    pfx_password="$(openssl rand -hex 32)"

    # Data Protection wraps each key with RSA, so the certificate must have an RSA key.
    openssl req -x509 -newkey rsa:3072 -noenc -days 3650 -subj "/CN=payment-orchestrator-data-protection" \
        -keyout "$work_dir/key.pem" -out "$work_dir/cert.pem"
    # Pack the key and the certificate into a PFX with a password. The password goes through the
    # environment, so it doesn't show in the process list.
    PFX_PASSWORD="$pfx_password" openssl pkcs12 -export -passout env:PFX_PASSWORD \
        -inkey "$work_dir/key.pem" -in "$work_dir/cert.pem" -out "$work_dir/dataprotection.pfx"
    # Delete the plain key. Only root and the group payment-api can read the PFX.
    rm -f "$work_dir/key.pem"
    install -m 0640 -o root -g payment-api "$work_dir/dataprotection.pfx" "$pfx"

    # Write the admin login for the operator and the secrets for the API. umask 077 keeps the files
    # private to root, and the subshell keeps that umask to these lines.
    # printf is a shell builtin, so no secret shows in the process list or in the log.
    (
        umask 077
        printf 'Payment Orchestrator bootstrap admin\nUser name: admin\nPassword: %s\n' "$admin_password" \
            > /root/payment-orchestrator-credentials
        printf 'BootstrapAdmin__UserName=admin\nBootstrapAdmin__Password=%s\nDataProtection__CertificatePassword=%s\n' \
            "$admin_password" "$pfx_password" > "$api_env"
    )
    echo "Created the secrets. The admin login is in /root/payment-orchestrator-credentials."
fi

# VirtualBox shared folders show every file as 0777. Fixed modes stop other users from changing
# the code that root builds. The VM takes its settings only from the units and api.env.
install -d -m 0755 "$app_dir" "$app_dir/src"
# Copy the source to the VM. rsync skips build output (bin, obj), git data, .vagrant and the
# settings files (appsettings*.json, launchSettings.json).
# --delete removes files that are gone from the source.
rsync -rlpt --chmod=D755,F644 --delete \
    --exclude=bin/ --exclude=obj/ --exclude=.git/ --exclude=.vagrant/ \
    --exclude='appsettings*.json' --exclude=launchSettings.json \
    "$src_dir/" "$app_dir/src/"

# Build the API and the web app in the temporary folder.
dotnet publish "$app_dir/src/PaymentOrchestrator/PaymentOrchestrator.csproj" -c Release -o "$work_dir/api"
dotnet publish "$app_dir/src/PaymentOrchestrator.Web/PaymentOrchestrator.Web.csproj" -c Release -o "$work_dir/web"

# rsync replaces each file with a rename, so the running services keep their old files until
# the restart. --delete clears out the files of an old build.
rsync -a --delete "$work_dir/api/" "$app_dir/api/"
rsync -a --delete "$work_dir/web/" "$app_dir/web/"

# Install the two units. enable only makes the services start at boot. restart starts them
# now, on the new build.
install -m 0644 "$files_dir/payment-api.service" "$files_dir/payment-web.service" /etc/systemd/system/
systemctl daemon-reload
systemctl enable payment-api.service payment-web.service
systemctl restart payment-api.service payment-web.service
