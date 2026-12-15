#!/usr/bin/env bash
# Checks the backup timer, the dump and a restore. A false [[ ]] test fails the check.
set -euo pipefail

# The old and recent files are fake dumps, and the marker file is a time stamp.
timer=payment-orchestrator-backup.timer
service=payment-orchestrator-backup.service
backup_dir=/var/backups/payment-orchestrator
old_file="$backup_dir/payment_orchestrator-check-old.dump"
recent_file="$backup_dir/payment_orchestrator-check-recent.dump"
scratch_db=payment_orchestrator_restore_drill
# Two row counts, to compare the live database with the restored one.
count_query='SELECT (SELECT count(*) FROM "__EFMigrationsHistory"), (SELECT count(*) FROM data_protection_keys)'
marker="$(mktemp)"

# psql_postgres runs psql as the postgres system user.
# drop_scratch drops the scratch database, with no error if it's missing.
# cleanup removes the test files and the scratch database.
psql_postgres() {
    runuser -u postgres -- psql -X -q -v ON_ERROR_STOP=1 -tA "$@"
}
drop_scratch() {
    PGOPTIONS='-c client_min_messages=warning' runuser -u postgres -- dropdb --if-exists "$scratch_db"
}
cleanup() {
    rm -f "$marker" "$old_file" "$recent_file"
    drop_scratch
}
# cleanup runs when the script ends, also after an error.
trap cleanup EXIT

echo "The backup timer is enabled and active, and it has a next run"
systemctl is-enabled --quiet "$timer"
systemctl is-active --quiet "$timer"
[[ -n "$(systemctl show -p NextElapseUSecRealtime --value "$timer")" ]]

echo "The backup directory has mode 0700 and belongs to payment-backup"
[[ "$(stat -c '%a %U' "$backup_dir")" == '700 payment-backup' ]]

echo "One run makes one new dump with mode 0600, and pg_restore can read it"
# Make two fake dumps, one 8 days old and one 1 day old, and a marker file with the time now.
# Start the backup service. Exactly one dump must be newer than the marker (mapfile fills the
# array new_dumps). pg_restore --list fails if the dump isn't valid.
touch -d '8 days ago' "$old_file"
touch -d '1 day ago' "$recent_file"
touch "$marker"
systemctl start "$service"
mapfile -t new_dumps < <(find "$backup_dir" -maxdepth 1 -name 'payment_orchestrator-*.dump' -newer "$marker")
[[ ${#new_dumps[@]} -eq 1 ]]
dump="${new_dumps[0]}"
[[ "$(stat -c '%a %U' "$dump")" == '600 payment-backup' ]]
pg_restore --list "$dump" >/dev/null

echo "The run deletes a dump older than 7 days and keeps a newer one"
[[ ! -e $old_file ]]
[[ -e $recent_file ]]

# Restore the dump into a scratch database and compare the row counts with the live database.
# The live counts must be above 0, so an empty table fails. The restored counts must be the same.
echo "The new dump restores into a scratch database with the same row counts"
drop_scratch
runuser -u postgres -- createdb --owner=payment-api "$scratch_db"
runuser -u postgres -- pg_restore --exit-on-error -d "$scratch_db" <"$dump"
live="$(psql_postgres -d payment_orchestrator -c "$count_query")"
restored="$(psql_postgres -d "$scratch_db" -c "$count_query")"
[[ $live =~ ^[1-9][0-9]*\|[1-9][0-9]*$ ]]
[[ $restored == "$live" ]]

echo "The scratch database is dropped"
drop_scratch
[[ -z "$(psql_postgres -c "SELECT 1 FROM pg_database WHERE datname = '$scratch_db'")" ]]
