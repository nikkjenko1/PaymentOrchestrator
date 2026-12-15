# Sourced by the checks that log in as the bootstrap admin. Being in lib/, the smoke test skips it.

# Read the admin user name and password from the secrets file.
api_env=/etc/payment-orchestrator/api.env
admin_user="$(sed -n 's/^BootstrapAdmin__UserName=//p' "$api_env")"
admin_password="$(sed -n 's/^BootstrapAdmin__Password=//p' "$api_env")"

# Prints the access token. The arguments go to curl: extra options, then the login URL.
# The password and the token never show in the process list. They go through env and stdin.
admin_token() {
    # jq builds the JSON body, and curl reads it from stdin. The last jq prints the access token.
    ADMIN_USER="$admin_user" ADMIN_PASSWORD="$admin_password" \
        jq -n '{userName: env.ADMIN_USER, password: env.ADMIN_PASSWORD}' \
        | curl -fsS -H 'Content-Type: application/json' --data @- "$@" \
        | jq -er .accessToken
}
