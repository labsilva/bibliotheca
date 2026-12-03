# Restore a database backup

Run the script on the Docker host from the integrated Compose project directory.
It requires Bash, Docker Compose, a running and health-checked `bibliotheca`
API container and the standard `/app/data/Bibliotheca.db` database. Docker
runs Node 24 in a temporary container. Only the API data bind mount is shared
with that container.

```sh
curl -fSLo restore-database.sh https://raw.githubusercontent.com/labsilva/bibliotheca/development/tools/restore-database/restore-database.sh
bash restore-database.sh --list
bash restore-database.sh --backup BACKUP_FILENAME
```

Type `RESTORE` when prompted. Use `--yes` with an explicit backup filename
for automation. Use `--compose FILE` for a Compose file other than
`docker-compose.app.yml`, or `--backup-dir NAME` for a backup subdirectory
other than `backups`. The script reads the data mount and API user from the
existing container, so an alternate `DATA_PATH` is supported automatically.

The script validates that the snapshot is an intact Bibliotheca SQLite
database. It stops the API, preserves the previous database and any SQLite
sidecars under `data/restore-before-*`, installs the snapshot and waits for
the API health check. If replacement or startup fails, it attempts to restore
the previous database and bring the API back. Exit status 0 means success, 1
indicates an operational failure and 2 indicates invalid arguments or
confirmation declined. A force-kill or a failed recovery can leave
`data/.restore-lock` in place. Inspect the reported recovery directory with
the API stopped before resuming manually.

Keep the preserved files until you have verified the restored catalogue.
Database backups contain user data and should be treated like the active database.


A successful restore revokes all OIDC sessions and tokens in the replacement database
before starting the API. Users must sign in again. Account records, passwords and
invitations revert to the snapshot date. Review accounts and invitations and reset
any passwords changed or compromised since that date before allowing normal access.
