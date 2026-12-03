# Docker deployment

Bibliotheca supports two deployment models. `docker-compose.yml` keeps API, web
and Playwright in separate images. `docker-compose.app.yml` runs all three in
one `bibliotheca-app` image: nginx serves the frontend, Kestrel serves the API,
and Chromium runs through Playwright under Xvfb. The release workflow targets Linux amd64 and arm64. The host does not need a
desktop environment.

## Guided setup for a new combined installation

The [quick start](../README.md#quick-start) uses the integrated image to run
setup against a bind-mounted deployment directory. Use a tag that includes
setup. With a setup image that supports release selection, the reference that
starts setup is also the fallback when the release lookup is unavailable.
The menu selects the runtime image, which can differ from the setup image.
Pass `--deployment-image IMAGE` after the setup image reference to select it
explicitly without the release menu.
The generated Compose file refers to the published image and needs no source
checkout, host Node.js, or host OpenSSL. The setup process runs with the
non-root UID and GID supplied by `docker run --user` and records them in
`APP_UID` and `APP_GID`. The API and web services run with those IDs.
With Docker user namespaces, provision the bind mount for the corresponding
host-mapped IDs.

Setup writes `docker-compose.app.yml`, `.env`, `appsettings.json`,
`seccomp.json`, `cert/{signing,encryption}.pfx` and the two password files
under `secrets/`. It also prepares `data/` and `temp/`. Setup restricts file permissions. The generated Compose file mounts API data,
OIDC credentials and settings only in the API container. Verify equivalent
ownership and permissions on hosts with different bind-mount semantics.
The OIDC certificate passwords are mounted as files. Compose's environment
contains paths and public deployment settings. Keep `appsettings.json`,
`cert/`, `secrets/`, and `data/` private and back them up.

Setup refuses existing output files and nonempty `data/`, `temp/`, `cert/`,
or `secrets/` directories. An ordinary failure rolls back files and directories
created by that run. If a forced termination leaves `.bibliotheca-setup.lock`,
first confirm the setup container has stopped. Check for protected staging
directories named `.bibliotheca-setup-*` and partial outputs. Move the
interrupted files to a private location or start again in a new empty
directory. Preserve any data or credentials from a working installation.

## Restore a SQLite backup

For a new deployment with an existing database, run setup in an empty
directory and install a consistent SQLite snapshot before starting Compose.
Use SQLite's `.backup` command to create the snapshot from a running database.
For a filesystem copy, stop the previous API and ensure changes in the WAL
are checkpointed before copying the database file.

```sh
install -m 600 /path/to/backup.db data/Bibliotheca.db
```

Run the copy as the deployment owner and ensure the database is writable by
the configured API UID and GID. The restored database retains its existing
accounts and passwords. Remove the generated bootstrap code and configure
the administrator and catalogue manager IDs from the restored database.
New OIDC certificates and Data Protection keys require users to sign in again.
See [account roles](#account-roles).

For an existing integrated deployment, use the
[host-side restore tool](../tools/restore-database/README.md), available from
**Settings → Backup & restore → Restore** in versions that include database backups.

## Account roles

On builds that include the users CLI, you can create the first account or
reset a password from the deployment terminal. See
[Manage users](../tools/users/README.md). The web bootstrap remains available.

Read `Authentication.BootstrapCode` as the deployment owner and enter it
in the first user's registration invite field. Remove it from `appsettings.json`
as soon as registration succeeds, or before starting with a restored database.
With the API stopped, look up the numeric IDs in the SQLite database,
for example with `sqlite3 data/Bibliotheca.db 'SELECT Id, Name FROM Users;'`
using a user with access to the file. Set both role lists as needed.

```json
"Authorization": {
  "AdministratorUserIds": [1],
  "CatalogueManagerUserIds": [1]
}
```

Use your actual account IDs. Administrators manage invitations. Catalogue
managers can edit or delete shared catalogue entries. Either list may be
empty. Restart with `docker compose -f docker-compose.app.yml restart bibliotheca`
after editing settings. Keep the file readable by the configured API UID and mode 600.

## External TLS proxy

Use `TLS_MODE=proxy`. Configure the proxy to preserve the public `Host`,
set `X-Forwarded-Proto: https`, set `X-Forwarded-For` from trusted connection
information, and enable WebSockets. Configure every proxy to omit query
strings and authorization headers from logs. SignalR and invitation URLs can
carry credentials.

`TRUSTED_PROXIES` accepts exact IPs and narrowly scoped CIDRs for connecting
peers. nginx checks the original socket peer before rewriting the client IP.
Trusting a network grants forwarding authority to every member. Reserve a
trusted network for Bibliotheca and its reverse proxy, and keep unrelated
containers off it. Kestrel and Playwright use private loopback ports inside
the integrated container.

### Cloudflare Tunnel on a shared network

Create a dedicated bridge and inspect its actual subnet. Docker can choose an
unused subnet, or you can create it using an explicit unused CIDR.

```sh
docker network create bibliotheca-proxy
docker network inspect --format '{{range .IPAM.Config}}{{println .Subnet}}{{end}}' bibliotheca-proxy
```

In setup select `proxy`, then `shared`, enter `bibliotheca-proxy`, and enter
its CIDR as the trust range. Compose joins the external network and publishes
zero host ports. A recreated cloudflared connector can change IP within the
trusted CIDR. If the network is replaced with a different subnet, update
`TRUSTED_PROXIES` in `.env` and recreate Bibliotheca.

In cloudflared's existing Compose file, add the following to that service and
the top-level network definitions. Keep any networks it already uses. If it
previously used Compose's implicit default network, include `default` to keep it.

```yaml
services:
  cloudflared:
    networks: [default, bibliotheca-proxy]
networks:
  bibliotheca-proxy:
    external: true
```

Apply that change in the connector's project with `docker compose up -d cloudflared`.
In the tunnel's public hostname route, set the origin to
`http://bibliotheca:8900` and preserve the public HTTP Host. Public HTTPS
terminates at Cloudflare on port 443.

### Published host ports

Proxy mode defaults to `127.0.0.1:8900:8900`. For a connector running on the
Docker host, use `http://127.0.0.1:8900`. Set `TRUSTED_PROXIES` to the actual
connecting peer. On a native Docker bridge the published-port path may appear
as the bridge gateway. To discover it, use `127.0.0.1` as the initial trust
entry, make a test request through the proxy, and read `peer=` in the
validation log if the request is rejected. Trust the observed gateway only
when it represents the intended path. A gateway cannot distinguish multiple
clients that reach nginx through the same translated address, so restrict
access to the host binding. For containerized proxies, prefer the dedicated
shared network. Bind address and host ports are editable via
`APP_BIND_ADDRESS`, `APP_HTTP_PORT`, and, for direct mode, `APP_HTTPS_PORT`.

For Nginx Proxy Manager and other proxies, choose HTTP upstream with the
reachable address and port, and enable TLS and WebSockets at the proxy.

## Troubleshooting

- **DNS**. Compare A and AAAA answers for the public hostname from your local
  resolver and a public resolver, for example
  `dig books.example.org A` and `dig @1.1.1.1 books.example.org A`. Repeat with
  `AAAA`. If a local resolver such as Pi-hole returns different results, check
  its overrides, filtering, and cache.
- **Tunnel 502**. Check the status with
  `docker compose -f docker-compose.app.yml ps` and follow startup
  with `docker compose -f docker-compose.app.yml logs -f bibliotheca web playwright`.
  Check that the connector can reach `http://bibliotheca:8900` on the shared
  network or `http://127.0.0.1:8900` when running on the Docker host.
- **Proxy validation 400**. Check the Bibliotheca logs for
  `Proxy validation failed`. The entry shows nginx's original `peer`, whether
  it matched `TRUSTED_PROXIES`, and whether HTTPS forwarding was accepted.
  Verify the peer and the proxy's `X-Forwarded-Proto: https` setting.
  Edit `.env` and run `docker compose -f docker-compose.app.yml up -d` to
  recreate the service after changing trust.

## Direct HTTPS without an external proxy

Select direct mode during setup or set `TLS_MODE=direct` and mount the PEM
directory only in the `web` service. Supply a valid PEM certificate chain and unencrypted PEM
private key using `TLS_CERTIFICATE` and `TLS_CERTIFICATE_KEY` paths inside the
container, mounted read-only (setup mounts `TLS_DIRECTORY`, which defaults to
`./cert/tls`). Set
`APP_BIND_ADDRESS` and published HTTPS port as needed, and include a nonstandard
public port in `PUBLIC_URL` if applicable. HTTP redirects to that configured
HTTPS origin. `TRUSTED_PROXIES` is unnecessary; forwarded metadata from clients
is ignored. Use a certificate trusted by browsers and arrange issuance and renewal outside
the container. Restart/recreate the container
after replacing certificates.

## Build and lifecycle

From a source checkout, run `node tools/setup/setup.mjs` with Node.js and OpenSSL.
It generates `docker-compose.app.local.yml` alongside the versioned
`docker-compose.app.yml` example. Run
`docker compose -f docker-compose.app.local.yml build bibliotheca` to build the
shared image and `docker compose -f docker-compose.app.local.yml up -d --no-build --wait`
to start the services. With a published image, skip the build.

The versioned Compose example publishes proxy-mode HTTP on loopback. For
manual direct TLS add an HTTPS port mapping to target `8901` and the PEM mount
to `web`. For a shared-network deployment remove the ports and attach the external network as
setup does. See `docker/app/env.example` for supported variables and
`docker/app/appsettings.example.json` for backend settings.


`./tools/build-images/build.ps1 -Registry your-registry/ -App` builds and pushes a multi-platform
manifest for linux/amd64 and linux/arm64. Add `-RegistryHttp` only for an
explicitly HTTP registry. `-Api`, `-Web` and `-Playwright` continue building the
separate images. Playwright client, server and browser image versions must be
updated together.

The build runs package updates in the target image. Use a Buildx builder with
native nodes for both target architectures or configured ARM64 emulation when
building on amd64. For a security rebuild, refresh the base images and bypass
cached package-install layers so the build applies current repository updates.

Compose starts Chromium and its network relays, waits for API and database
readiness, and then starts nginx. Each service runs without root and restarts
independently. The API and web services share a network namespace so Kestrel keeps
its loopback listener. They use different containers and mount privileges. Logs
go to Docker stdout/stderr. Chromium needs shared memory; the example reserves
512 MB (`APP_SHM_SIZE`). Measure host RAM with your workload.

## Upgrade from the old integrated service

Back up the deployment and keep a copy of the previous Compose file. In the
same Compose project, stop and remove only the old `app` service before
bringing up the renamed service. Use the original project name if it was
set explicitly.

```sh
docker compose -f docker-compose.app.previous.yml stop app
docker compose -f docker-compose.app.previous.yml rm -f app
```

Check that the old API is stopped before starting `bibliotheca` against the
same SQLite data. Keep the existing mounts, OIDC certificates and Data
Protection keys. Use the new Compose file and set `APP_UID` and `APP_GID` to the
existing API files' non-root owner and group. The previous image used 1654
for both. Mount HTTPS PEMs only in the web service if applicable. Update the image, container-side targets to `8900` and
`8901`, and any shared-network proxy destination to
`http://bibliotheca:8900` together. For image `1.0.0`, mappings such as
`8900:80` and `8901:443` remain correct. Host port overrides can remain
the same when the upgraded target ports change. Recheck proxy trust if the
connecting peer changes.

## Existing data and separate mode

Back up SQLite and retain certificates and Data Protection keys. Reuse the
existing data/cert mounts, point `PUBLIC_URL` at the combined HTTPS origin, and
update the outer proxy. Changing the OIDC issuer may require users to sign in
again. Do not run two API instances against the same SQLite file concurrently.
The separate Compose file remains independent and retains external Playwright.

The separate API's production settings use the normal ASP.NET Core configuration
keys. Set `Authentication:Issuer` to the API's public HTTPS URL and
`Authentication:FrontendOrigin` to the browser-facing origin. Persist
`Authentication:DataProtectionKeyPath` on private storage. See the
[OIDC certificates guide](certificates.md#oidc-certificates) to generate the
separate signing and encryption certificates, and the
[browser session guide](browser-sessions.md) for session lifetimes and checks.

The web image accepts runtime `OIDC_AUTHORITY`, `OIDC_CLIENT_ID`,
`OIDC_REDIRECT_URI`, `OIDC_POST_LOGOUT_REDIRECT_URI`, `OIDC_SCOPE` and `API_URL`.
Legacy `VUE_APP_VITE_OIDC_*` aliases remain accepted. Runtime values are public,
never secrets. Vite environment settings remain development/build fallbacks.
The combined image derives those values from `PUBLIC_URL` and uses the existing
`bibliotheca-web` public client. Subpath hosting is not supported by this model.

## Verification before distributing a release

Run backend and frontend suites, then build and run both Compose variants.
Check SPA deep links; OIDC discovery/JWKS with public HTTPS URLs; initial
registration, login/logout and refresh; protected API 401/403; SignalR
WebSocket upgrade; covers; author/book extraction through Playwright; SQLite
and login-key persistence after recreation; API/browser failure health and
SIGTERM shutdown. In proxy mode verify untrusted/spoofed forwarding is rejected.
In direct mode verify HTTPS and HTTP redirects with the supplied certificate.
Repeat the smoke checks on native ARM64 as well as amd64. A successful manifest
build alone does not demonstrate runtime behaviour on ARM64.

## Process identities and Chromium isolation

For the single-image Compose deployment, keep `data/` and `temp/` writable
only by `APP_UID:APP_GID`. Keep configuration, OIDC PFX files and certificate
password files readable by the API owner only. Guided setup creates files
with these permissions. The standalone API image defaults to UID/GID 1654.

For direct TLS, mount the HTTPS certificate directory read-only in the web
service. Give its configured UID permission to read the PEM files. Keep the
private HTTPS key restricted to that UID and separate from the OIDC files. The
browser has no access to either certificate mount, API configuration or SQLite.
Use a Linux filesystem or provision protected volumes when bind-mount
permissions differ.

Production rejects a SQLite database or fixed file log configured inside the
backend web root. Point the connection string at the existing private database
outside that root; the application does not move data automatically. SQLite
`file:` URI connection strings are not supported in production. Path validation
is lexical and does not resolve symlinks: do not use a symlink that makes a
private storage path reachable from the web root. Keep dynamic log destinations
in a dedicated private directory.

Chromium runs with its sandbox enabled. Compose uses the upstream Playwright
seccomp profile in `docker/playwright/seccomp.json`, covering amd64 and arm64 and
allowing the user namespace operations needed for the sandbox. It is sourced from
[Microsoft Playwright](https://github.com/microsoft/playwright/blob/main/utils/docker/seccomp_profile.json).
The profile additionally permits `chroot` unconditionally at the syscall layer:
Chromium needs it inside its user namespace when container capabilities are
dropped. Kernel capability checks still apply; no host `SYS_CHROOT` capability
is granted to the browser.
Keep the profile reviewed with browser updates. The host must permit unprivileged
user namespaces (including its AppArmor policy); a denied namespace causes startup
failure. Do not fix it by enabling privileged mode or disabling Chromium's sandbox.
All services in the single-image deployment drop Linux capabilities. Setup and
the runtime entrypoint reject UID or GID zero.

Browser traffic uses an HTTPS CONNECT proxy which denies IP literals, non-443
ports, private/loopback/link-local/metadata destinations and IPv6. DNS is resolved
and validated before connecting to the exact IPv4 address, preventing rebinding
between validation and connection. HTTP-only and IPv6-only sources will fail.
Chromium's implicit loopback proxy bypass, QUIC and non-proxied WebRTC UDP are
disabled. This deliberately narrows browsing functionality and must be checked
with Wook after browser/provider changes.

In both Compose topologies the browser has only an internal Docker network; the egress
service is the public-network bridge and enforces this proxy policy. No browser
ports are published. The API is on a different internal control network. The
`browser-control` service relays only TCP ports 8080 and 8081 to the browser;
it accepts no destination supplied by its peer. It and the egress service have
kernel IPv4 forwarding disabled and no network administration capabilities.
The browser therefore has no direct API network attachment. This reduces lateral
reach after browser process compromise, but does not protect against a container
or kernel escape, exploitation of the relay/proxy, or malicious replies over the
existing API control connection. Keep Docker's inter-network isolation enabled.
The browser filesystem is read-only with bounded disposable home and temporary
directories; executable scripts are root-owned. The CONNECT proxy permits at
most 32 active or resolving tunnels and times out pending/idle connections.
For hostile browsing, use a dedicated browser host or VM with independently
verified ingress and egress controls. Do not attach unrelated services to the
browser network.

On 2026-11-23 the separate topology passed Docker Desktop Linux/amd64 checks:
the API-side probe reached discovery and the Playwright WebSocket through the
fixed relay; a raw process in the browser container could not connect to the
API-side probe by hostname or IP, or directly to the public Internet. Chromium
reported namespace/PID/seccomp sandboxing, two independent fixture sessions
rendered successfully, and three Wook searches plus product pages returned
HTTP 200 through egress. These checks do not simulate a kernel/container escape.
Native ARM64 runtime validation has not been performed.

## Separate-mode public proxy and operations

Copy `docker/separate/appsettings.example.json` to the mounted `appsettings.json`;
replace example origins, exact API `AllowedHosts`, proxy IPs and certificate
passwords. Configure a random `Authentication:BootstrapCode` only for the first
registration, and remove it afterwards. Set `API_PUBLIC_URL` and `WEB_PUBLIC_URL`
in Compose's `.env`; these values are public frontend configuration. The example
backend configuration replaces the local development HTTP/HTTPS listeners with
one container HTTP listener. The API and web host port mappings bind loopback
by default. An external proxy must terminate HTTPS for both public origins,
normalize Host/forwarded headers and trust only its actual connecting address
in `Authentication:KnownProxies`. Use firewall rules when publishing beyond
loopback. Nginx Proxy Manager may create one Proxy Host for each origin, enable
Force SSL and Websockets, and forward to the respective host port. Keep its
administration port private.

Use same-site HTTPS origins for the frontend and API (for example,
`books.example.org` and `api.example.org`). Manual backups and wishlist additions
require the API's antiforgery cookie and request token.


The combined public nginx rejects health/OpenAPI/Scalar paths and exposes database
readiness on its private loopback listener only. It sets HSTS, nosniff, no-referrer
and frame denial on public HTTPS responses. In separate mode set those same
headers at each external TLS virtual host, and deny `/api/health`, `/openapi`
and `/scalar` publicly. HSTS belongs on browser-facing HTTPS responses; enable
subdomains/preload only if every affected service supports permanent HTTPS.
Never forward untrusted client-supplied forwarding headers unchanged.

Before upgrades, stop the API and back up the complete data directory (SQLite,
including any WAL/SHM companions, and Data Protection keys), both OIDC certificates,
configuration and secrets to encrypted offline storage. Record the previous image
digest and schema version. Never copy a live SQLite database without a consistent
SQLite backup procedure. Pin release image digests and keep browser client/server
versions aligned. Restore into a separate private installation, with the original
certificate keys and issuer, and verify login and catalogue data before switching
traffic. Migration rollback may require restoring the matching database backup;
keep the production instance stopped while restoring.

Automated configuration/proxy checks: `node --test docker/app/configure.test.mjs
docker/playwright/egress.test.mjs docker/playwright/control.test.mjs`. Container smoke checks remain release gates:
clean startup with restrictive mount permissions, `id` for API and browser,
sandbox-enabled renderer, rejection of private IP/DNS/redirect destinations,
no public discovery/browser/readiness/docs access, Wook extraction, account
bootstrap/login/authorization, TLS trust/host spoofing, persistence and shutdown.
Run both topologies on native amd64 and arm64. These runtime checks require a
working Docker daemon and real certificates; passing Node tests alone does not
validate them.

## JavaScript extractors

See [JavaScript extractors](javascript-extractors.md) for the Bertrand pilot,
including the bind mount, approved origins, and update and rollback steps.

## Mounted certificate passwords

The combined Compose example uses file-backed Compose secrets, keeping password
values out of container environment configuration and `docker compose config`.
Create `secrets/` outside published folders; give the two password files owner
`APP_UID:APP_GID` and mode `600` on Linux, with their host directory mode `700`.
Compose file secrets use bind mounts locally: `uid`, `gid` and `mode` declarations
would not repair host permissions. Compose mounts the files only in the API container. Docker Desktop needs
equivalent protected Linux storage; verify permissions in-container.
Use `Authentication:SigningCertificate:PasswordFile` and the matching encryption
setting for separate-mode secret mounts. Do not configure `Password` alongside
`PasswordFile`. When upgrading an existing installation, first copy the existing
password values into the protected files, then remove both certificate `Password`
properties from the mounted `appsettings.json` and any environment overrides.
Remove the old `OIDC_SIGNING_PASSWORD`/`OIDC_ENCRYPTION_PASSWORD` entries from
`.env` after setting the new file paths. Keep the existing certificates and their
passwords unchanged during this configuration migration. An existing `Password`
combined with `PasswordFile` deliberately fails startup instead of silently
choosing one source. One trailing LF or CRLF is removed; other whitespace is preserved.
These local mounts are not an encrypted secret store. Restrict host access and
include secret files in encrypted offline backups. Never put provider credentials,
bootstrap codes or certificate passwords in frontend environment variables.

## Images from GitHub Releases

CI runs on pull requests and pushes to master. Build and tests are blocking,
as are high and critical advisories in npm and NuGet. Semgrep reports matches
in the CI job without failing it for findings. The public repository uses GitHub CodeQL default setup.

Publishing a GitHub Release starts a separate workflow. After CI validates the
release commit, it publishes the app, API, web and Playwright images for
linux/amd64 and linux/arm64 under ghcr.io/labsilva/bibliotheca. Each image uses
the release tag. Check the Actions run before installing the release. Use an
explicit release tag when pulling images.

For the separate Compose topology, set these values in the deployment .env,
substituting the release tag you want to install.

```dotenv
BIBLIOTHECA_IMAGE_TAG=v1.2.3
BIBLIOTHECA_PLAYWRIGHT_IMAGE=ghcr.io/labsilva/bibliotheca/bibliotheca-playwright:v1.2.3
```

Authenticate Docker to ghcr.io if the images are private, then run
`docker compose pull` and `docker compose up -d --no-build`. For the combined
topology, use the exact app image tag from the [quick start](../README.md#quick-start).
