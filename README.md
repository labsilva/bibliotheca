# Bibliotheca

Bibliotheca catalogues a household's physical books, with shared catalogue entries
and private shelves, ratings, and reading status. The integrated Docker image
includes the web app, API, SQLite support, and Chromium.

## Why I built Bibliotheca

I have a fairly large library of physical books.
There are a bunch of (great) apps to manage a library of digital books, but when
I searched for one to manage a physical library, the ones I found lacked something,
either the metadata fetching didn't quite work for my books, or it was way overkill
for my use-case, or some other thing that actually kept me from using it.

The application I wanted:

* Should manage an household library of physical books
* Every user should have a private library with as many shelves as needed
* Books could be added to the application but not necessarily to the user libraries
* Book metadata should be scoped to the user
* Books could be tagged and tags should be public
* Books that belong to a collection should be archived together somehow, and users
should be able to control the collections

So I've built this app with these requirements in mind. It has come together quite
nicely, and works quite well for collections of under 1000 books.
I plan on adding more features in the future, but keep in mind that this is a personal
app and you might be better off just forking the project and hacking any feature you
actually need.

There's a ton of tech debt to be cleared, and I plan to do so in the future, but as it
stands today it works fine for my use-case, so I'm sharing it publicly for anyone who
might have the same use-case as myself and actually wants to use it.

## Quick start

On Linux, use a non-root account with Git, Node.js, OpenSSL, Docker and
Docker Compose. Have your public HTTPS URL and
[reverse proxy or direct TLS configuration](docs/deployment.md) ready.

Run this from the parent directory where you want to install Bibliotheca:

```sh
git clone --branch development --single-branch https://github.com/labsilva/bibliotheca.git bibliotheca && \
  cd bibliotheca && node tools/setup/setup.mjs --bootstrap-user
```

Follow the terminal prompts. Accept **Build from this checkout** to use the
same version for setup and the backend. Setup generates the configuration,
builds the image, starts Compose, waits for the API, and prompts you to create
the first account. When it finishes, open your public HTTPS URL and sign in
with the account you just created.

If you need to grant that account administrator permissions, follow
[Account roles](docs/deployment.md#account-roles). For a stable image or
additional installation options, see the
[Setup guide](https://github.com/labsilva/bibliotheca/wiki/Setup).
The published `2.0.0` image uses the earlier browser registration flow.

## Documentation

Start with the [Bibliotheca Wiki](https://github.com/labsilva/bibliotheca/wiki)
and its [Tools index](https://github.com/labsilva/bibliotheca/wiki/Tools) for
setup and command-line guides.

- [Tools and command-line reference in the repository](tools/README.md)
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
