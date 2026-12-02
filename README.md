# Bibliotheca

Bibliotheca catalogues a household's physical books, with shared catalogue entries
and private shelves, ratings, and reading status. The integrated Docker image
includes the web app, API, SQLite support, and Chromium.

## Quick start

Use Docker and Docker Compose on Linux. Choose a tag from
[GitHub Releases](https://github.com/labsilva/bibliotheca/releases) whose release
notes include image-based setup, and check that its
[image build](https://github.com/labsilva/bibliotheca/actions/workflows/release.yml)
succeeded. This quick start becomes available on GHCR when a release containing
these changes is published. The published `1.0.0` image predates it.

1. **Generate the configuration** in an empty deployment directory. Replace
   `SETUP_RELEASE_TAG` with the published tag selected above.

   ```sh
   mkdir bibliotheca && cd bibliotheca
   image=ghcr.io/labsilva/bibliotheca/bibliotheca-app:SETUP_RELEASE_TAG
   docker run --rm -it --user "$(id -u):$(id -g)" \
     --mount "type=bind,source=$PWD,target=/deployment" "$image" setup "$image"
   ```

   Run these commands as a non-root Linux user. Compose starts separate
   non-root services from the same image.

   For a Cloudflare Tunnel running in Docker, choose `proxy` and `shared`. Use a
   dedicated external network shared with cloudflared and set the tunnel origin
   to `http://bibliotheca:8900`. The public URL can use normal HTTPS on port 443.
   See [shared network setup](docs/deployment.md#cloudflare-tunnel-on-a-shared-network)
   for creating the network and attaching an existing connector. For cloudflared
   on the host, choose `host` and use `http://127.0.0.1:8900` with the default
   binding. See [published host ports](docs/deployment.md#published-host-ports)
   for trusted proxy configuration. With [direct TLS](docs/deployment.md#direct-https-without-an-external-proxy),
   install your HTTPS PEM files before starting Compose and include the public
   port in the URL if it differs from 443.

2. **Start Compose.** If restoring SQLite, follow the recipe below before this step.

   ```sh
   docker compose -f docker-compose.app.yml up -d --no-build --wait
   ```

3. **Open the public HTTPS URL.** For a new database, open `appsettings.json`
   as the setup user, and use
   `Authentication.BootstrapCode` in the registration page's invite field.
   Then remove the bootstrap code, [assign account roles](docs/deployment.md#account-roles),
   and restart `bibliotheca` so the settings take effect.

## Restore a SQLite backup

Create a consistent snapshot with SQLite's `.backup` command or another SQLite
backup tool. For a filesystem copy, stop the previous API and ensure changes in
the WAL are checkpointed before copying the database file. Run setup in an empty
directory, then install the snapshot **before** starting Compose.

```sh
install -m 600 /path/to/backup.db data/Bibliotheca.db
```

The restored database keeps existing accounts and passwords. Remove the generated
bootstrap code and set `Authorization.AdministratorUserIds` and
`Authorization.CatalogueManagerUserIds` to the appropriate numeric IDs from its
`Users` table. New OIDC certificates and Data Protection keys require everyone
to sign in again. See [account roles](docs/deployment.md#account-roles).

## Documentation
- [Tools and command-line guides](tools/README.md)

- [Deployment, troubleshooting, upgrades, and source builds](docs/deployment.md)
- [Certificates](docs/certificates.md)
- [Browser and PWA sessions](docs/browser-sessions.md)
- [JavaScript extractors and provider diagnostics](docs/javascript-extractors.md)
- [Search providers, automated tests, and project operations](docs/project-reference.md)
- [Personal Use License](LICENSE.md)

See [`.env.example`](.env.example) and [`appsettings.example.json`](appsettings.example.json)
for configuration examples.

### Database backups

Administrators can open **Settings → Backup & restore** to configure automatic
SQLite backups, run a manual backup and see completed copies. Scheduling and
rotation start disabled. The suggested interval is 1,440 minutes and the
suggested retention is seven copies. A successful manual backup restarts the
automatic interval. The backend checks the schedule once a minute.

Snapshots and backup settings are stored in `data/backups` by default. Both
Compose deployments already mount `/app/data` on the host. For the integrated
deployment, the host location is `./data/backups` or `$DATA_PATH/backups` when
`DATA_PATH` is set. Keep the data mount writable by the backend container user.
To choose a different folder inside `data`, set `DatabaseBackups:Subdirectory`
in appsettings or pass `DatabaseBackups__Subdirectory` to the backend container.
Use a single directory name containing letters, digits, hyphens or underscores.

Rotation removes the oldest completed copies after a successful backup and
can be enabled independently of scheduling.

To restore a copy on an integrated Compose deployment, follow the instructions
under **Settings → Backup & restore → Restore** or see the
[host-side restore tool](tools/restore-database/README.md).

### Backend logs

The API writes redacted logs to the console and to UTF-8 text files (one JSON
entry per line). Administrators can open **Settings → Logs** to filter by level,
search messages and categories, load older entries, and copy selected entries. Live mode polls for new entries
every three seconds and pauses when the tab is hidden.

The default location is `data/logs` relative to the backend content root.
In either Docker Compose deployment this is `/app/data/logs`, on the
existing API data mount, so replacing the container preserves the logs.
For a dedicated mount, create a directory writable by the API container user,
add `- ./logs:/app/logs` to the API service's `volumes` list, and set
`BackendLogs__Directory: /app/logs` in that service's `environment`. Keep the
log directory outside the web root and give each backend instance its own
directory.

Files rotate at UTC midnight or before exceeding 10 MiB. On writes, the
backend removes the oldest rotated files beyond seven UTC days or 100 MiB
total. Override these defaults using `BackendLogs__MaxFileBytes`,
`BackendLogs__RetentionDays`, and `BackendLogs__MaxTotalBytes` or the matching
`BackendLogs` keys in appsettings.json. File write failures are reported to
the console and the API continues running.
