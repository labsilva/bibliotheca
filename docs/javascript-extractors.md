# JavaScript extractors

Bibliotheca loads enabled extractor packages when the API starts. Packages can
supply book metadata and covers, search and resolve editions, and enrich
author profiles. Each package declares its capabilities and HTTPS origins.

## Package discovery

Install each extractor as an immediate subdirectory with a `manifest.json`
and its `extract.js` entry. The directory name must match the manifest ID.
The API build and both Docker images already include the repository packages.
Set `Extractors__Directory` only to use a different package directory.

The installation directory controls which packages load. At startup the API
logs the source, extractor ID, transport and capability readiness. An invalid
installed package fails startup unless explicitly disabled. Review packages
before installing them and keep the installation directory read-only to the
application.

## Use the package registry

The package's manifest declares operations, approved HTTPS origins, priority,
edition lookup limits and any API credential binding. Restart the API after
installing or updating a package. Metadata, covers, edition lookup and author
enrichment each use the packages that declare that capability.

Backend policy is optional. Set `Extractors__Providers__<id>__Enabled=false`
to disable an entire package. Set an `EnabledOperations` array to retain
specific capabilities. Exact-origin lists can restrict which manifest origins
are permitted. If a required origin is excluded, startup rejects the
configuration. If an optional cover origin is excluded, its capability can be
filtered out. The shared HTTPS transport and operation limits apply to every
package.

To disable only the edition lookup adapter, set
`Extractors__Providers__<id>__EditionSearch__Enabled=false`. The same section
can lower `TimeoutSeconds` and `ResultLimit`, override `Priority` and
reference a separate server-side secret with `CredentialKey`. The older
`ExternalEditionSearch:Providers:<id>` keys are accepted as fallback
overrides.

## Configure authenticated API packages

An authenticated package declares `api.requiresCredential` and its scoped
`api.credential` binding. The binding includes `secretName`, which identifies
the value under `ExternalEditionSecrets:<secretName>`. The name is independent
of the package ID. For example, the Google Books manifest declares
`"secretName": "GoogleBooks"` and the operator supplies
`ExternalEditionSecrets__GoogleBooks`. The operator can rotate the value
independently of the manifest and script. The host injects the key or bearer
token only within the manifest's HTTPS origin and path scope. Existing explicit
`CredentialKey` mappings remain supported as deployment overrides.

The optional Open Library contact email is
`Extractors__Providers__openlibrary__EditionSearch__ContactEmail`.
The manifest declares the provider's request pacing with and without a contact.
`host.http(url, options)` accepts GET and JSON POST. It returns `{status, body}`.
`host.isbn(value)` normalizes an ISBN and `host.fail(status)` reports an
upstream failure.

## Covers from external edition imports

When importing a new book from an external edition, the importer tries the
selected edition's cover URL using the provider's approved resource origins.
If that download fails and the edition has a valid ISBN, the normal ISBN
cover providers are tried. An edition can still be imported if no cover is
available.

The image hosts in the bundled manifests are available by default. When
setting an explicit resource-origin override, include the image host for
the provider if covers from that host should be downloaded.

## Author biographies

The `authorBiography` operation receives a name and up to three known editions.
It follows a matching credit from a verified edition to its profile and returns
the name, biography and edition evidence. The backend validates the evidence,
takes the source URL from the observed navigation and records plain text.
Multiple distinct profiles for the same name produce an ambiguous result.
The package declares its credit selectors and URL identity patterns in
`authorEvidence`. The engine still requires observed evidence. The optional
`authorRefresh` settings define source priority, fallback and when a
biography can replace an existing one.
Goodreads fills a missing biography after the other sources have been tried.
Goodreads, Wook and Bertrand can supply a photo URL from an approved
resource origin. For Goodreads, allow `https://images.gr-assets.com` in any
explicit resource-origin override to accept portraits hosted there.

## Goodreads metadata and author profiles

Goodreads verifies an edition's ISBN before returning book metadata, its cover
or evidence for an author lookup. Book details can come from the edition panel
or an ISBN-matched structured book record. Author profiles can return a
biography and portrait after the writer's credit is verified on that edition.
If you override Goodreads resource origins, include
`https://dryofg8nmyqjw.cloudfront.net` to allow covers served by that CDN.

For a custom installation, copy the complete `extractors/goodreads` package
and restart the API. To roll back, restore the previous package and restart.
Run these commands with the deployment's browser settings:

```sh
dotnet Bibliotheca.Backend.dll extractors check goodreads metadata --isbn 9780439708180
dotnet Bibliotheca.Backend.dll extractors check goodreads authorBiography --name "J.K. Rowling" --isbn 9780439708180
```

## Compatibility with existing data

Existing provider and edition IDs are preserved. The backend still recognizes
historical Wook author credits when repairing saved catalogue records and can
import previously captured Wook product HTML. These paths read local data.

## Update or roll back on the Raspberry Pi

Keep a copy of the currently installed script. Replace only
`extractors/bertrand/extract.js` and restart the API service using
`docker compose restart api` with the split deployment's Compose files. For the
integrated image deployment, run `docker compose -f docker-compose.app.yml restart bibliotheca`. Compare the container image
ID before and after the restart and verify an ISBN lookup and cover import.
Restore the previous script and restart to roll back. To return to the
previous configuration, set `Extractors__Providers__bertrand__Enabled=false` and restart the API.

## Sítio do Livro

The bundled `sitiodolivro` package checks the ISBN-13 in the technical details
on `old.sitiodolivro.pt` before returning metadata or downloading a cover.
It can also follow verified author credits to biographies and portraits.
It requires no credentials. For custom installations, copy the complete
`extractors/sitiodolivro` package and restart the API. To disable it, set
`Extractors__Providers__sitiodolivro__Enabled=false` and restart the API.

```sh
dotnet Bibliotheca.Backend.dll extractors check sitiodolivro metadata --isbn 9789896370923
dotnet Bibliotheca.Backend.dll extractors check sitiodolivro cover --isbn 9789896370923
dotnet Bibliotheca.Backend.dll extractors check sitiodolivro authorBiography --name "Margaret Doody" --isbn 9789896370923
```

## Biblio.pt

The bundled `biblio` package submits the ISBN-13 through the Biblio.pt homepage
search form and verifies the returned edition before extracting metadata or a
cover. It also follows verified author credits from matching listings to biographies
when available. It requires no credentials. Cover images may be stock photos.
If you restrict resource origins, allow `https://d3525k1ryd2155.cloudfront.net`
in addition to `https://biblio.pt`.

Use an API build that supports the manifest’s `allowInvertedCredit` option.
For a custom installation, copy the complete `extractors/biblio` package and
restart the API. To roll back, restore the previous package or set
`Extractors__Providers__biblio__Enabled=false` and restart the API.

```sh
dotnet Bibliotheca.Backend.dll extractors check biblio metadata --isbn 9780708860731
dotnet Bibliotheca.Backend.dll extractors check biblio cover --isbn 9780708860731
dotnet Bibliotheca.Backend.dll extractors check biblio authorBiography --name "Anne Rice" --isbn 9780708860731
```

## AbeBooks

The bundled `abebooks` package looks up metadata and covers by ISBN-13.
It requires no credentials. It verifies the ISBN against the edition's
structured data before returning metadata or downloading its cover.

To install or update it in a custom package directory, copy the complete
`extractors/abebooks` directory and restart the API. To roll back, restore
the previous package or set `Extractors__Providers__abebooks__Enabled=false`
and restart the API.

### Install a package without cloning the repository

From the directory containing `docker-compose.app.yml`, download and run the
installer with Node.js 22 or later. It writes the named package to
`./extractors/<name>/`. Pass `--ref` with a branch, tag or commit to select
a version, including when restoring an earlier release. Without `--ref`, an
interactive run prompts for `master` (stable), `development` (testing) or
another Git reference. Press Enter to accept `master`, which is also the
default for non-interactive runs.

```sh
curl -fsSLo install-extractor.mjs https://raw.githubusercontent.com/labsilva/bibliotheca/development/tools/install-extractor/install-extractor.mjs
node install-extractor.mjs abebooks
```

On a host without Node.js, run the downloaded script with Docker and keep
`-it` enabled for the prompts.

```sh
docker run --rm -it --user "$(id -u):$(id -g)" -v "$PWD:/work" -w /work node:22-alpine node install-extractor.mjs abebooks
```

When the installer asks to update `docker-compose.app.yml`, answer yes to add
the read-only mount under `services.bibliotheca.volumes`. Pass `--compose` to
approve the update in a non-interactive shell. If you decline, the installer
prints the mount for you to add manually. For a customized Compose file
that the installer cannot edit, add the mount to that list manually.

```yaml
      - ./extractors/abebooks:/app/bundled-extractors/abebooks:ro
```

The other packages bundled in the image remain available. This mount uses the default
package directory. If you have set `Extractors__Directory`, mount the package
as an immediate child of that directory.

Recreate the API and web containers after adding the mount or reinstalling
the package so Docker binds the current package directory.

```sh
docker compose -f docker-compose.app.yml up -d --no-build --no-deps --force-recreate bibliotheca web
```

Run these checks from the application content directory to verify the
provider with the deployment's browser settings.

```sh
dotnet Bibliotheca.Backend.dll extractors check abebooks metadata --isbn 9789896600495
dotnet Bibliotheca.Backend.dll extractors check abebooks cover --isbn 9789896600495
```

## Version 1 contract

Each enabled provider directory contains `manifest.json` and `extract.js`.
The manifest declares `id`, `contractVersion`, `entry`, `operations`,
`navigationOrigins` and `resourceOrigins`. Version 1 supports the browser
capabilities described under [Use the package registry](#use-the-package-registry)
and API packages can also implement `authorProfile`.
Invalid enabled manifests prevent startup so configuration errors can be
corrected before serving traffic.

The script defines `async function extract(host, operation, input)`.
For `metadata` and `cover`, the input is a canonical ISBN-13. Return `null`
when there is no match. A matching result contains `isbn` and `title`. Optional fields include
`authors` (an array of names), `publisher`, `publishedOn` (YYYY-MM-DD),
`synopsis`, `language`, `pages` (a positive integer), `subtitle`,
`collection`, `genres` (an array of strings) and `hasStructuredAuthors`. For a cover,
call `host.downloadImage` before returning the matching metadata. The
backend tracks the source URL and the downloaded bytes.

- `await host.goto(url)` fetches an HTML document and returns its final URL
  or `null` for HTTP 404. Relative URLs resolve against the current document.
- `await host.fill(selector, value)` fills a form field.
- `await host.click(selector)` clicks an element.
- `await host.waitForSelector(selector)` waits for an element to become visible.
- `await host.text(selector)` returns an array of matching text values.
- `await host.attribute(selector, name)` returns an array of matching
  attribute values in document order.
- `await host.downloadImage(url)` downloads an approved raster image.
  It uses the current Playwright page and its cookies. It returns a boolean
  and is available during cover lookups. Pass `"navigate"` as the second
  argument to open the image in a separate page in the same context, with
  the product URL as the referrer. Both modes use resource origins and
  reject redirects.

Use scripts you trust and review before installation. Each browser execution
gets a Jint engine and an isolated Chromium context. Chromium makes the HTTPS
requests and manages TLS, cookies and redirects. The backend checks document
requests, including forms and iframes, against the approved navigation origins.
Other requests use the approved resource origins. The backend checks redirect
destinations before Chromium follows them, including the redirects triggered
by a click. `host.goto` returns the final verified document URL. Service
workers and WebSockets are blocked.

The browser context uses a scoped CONNECT proxy that rejects hosts outside the
approved set before DNS and rejects non-public DNS answers. Local launches use
Node.js on PATH to start the loopback proxy. The bundled browser service
advertises its scoped proxy through endpoint discovery. When using a direct
WebSocket endpoint, set `Playwright__ExtractorProxy` to the scoped proxy
address as seen by Chromium. Keep the proxy on a private network.
When upgrading a remote browser, rebuild and recreate the browser and egress
services with the matching image. `/health` reports Chromium readiness.
Check `extractorProxy` in the `/endpoint` response to verify proxy discovery.

API-only packages continue to use the backend's bounded HTTP transport for
JSON requests, with credential handling and origin policy managed by the
backend. The backend owns the execution deadline, result validation, priority,
fallback and persistence for both types of package.

The examples below show the value passed as `input`.

| Operation | Example input |
| --- | --- |
| `metadata`, `cover` | `"9780140328721"` |
| `editionSearch` | `{"title":"Matilda","author":"Roald Dahl","limit":5}` |
| `editionResolve` | `{"externalId":"provider-specific-id","limit":1}` |
| `authorBiography` | `{"name":"Roald Dahl","editions":[{"isbn":"9780140328721"}]}` |
| `authorProfile` by key | `{"sourceAuthorKey":"/authors/OL34184A","name":"Roald Dahl"}` |
| `authorProfile` by edition | `{"isbn":"9780140328721","title":"Matilda","authors":["Roald Dahl"],"includeBiography":true}` |

## Check a package without writing to the catalogue

Run the check with the deployment configuration and package approvals, from
the application content directory. The command loads the normal extractor
registry in package-only mode, runs one capability, and exits before the
web server or database initialization starts.

```sh
dotnet Bibliotheca.Backend.dll extractors check bertrand cover --isbn 9789897417931
dotnet Bibliotheca.Backend.dll extractors check wook editionSearch --title Matilda --author "Roald Dahl"
dotnet Bibliotheca.Backend.dll extractors check wook authorBiography --name "Roald Dahl" --isbn 9789897417931
```

On the Raspberry Pi, run the check inside the already running application
container so it can reach the deployed Playwright service. For the split
Compose deployment, use:

```sh
docker compose exec -T -w /app api dotnet Bibliotheca.Backend.dll extractors check bertrand cover --isbn 9789897417931
```

For the integrated image deployment, use
`docker compose -f docker-compose.app.yml exec -T -w /app bibliotheca` with the
same command.

Use `extractors help` for the other operations. The command writes a JSON
summary to stdout and diagnostics to stderr. Exit status 0 means a match, 1
means a failed check, 2 means invalid input or missing configuration, and 3
means no match or an ambiguous author. Edition searches use the existing
provider settings and secrets. Use the check before and after replacing a
script, then verify persistence by running the normal application flow.

## Diagnose an extraction

Browser and API packages emit the same structured completion event in the backend
logs with the provider, operation, runtime, outcome, duration and a classified
failure reason when available. The completion event contains no search input,
credentials or upstream URLs.

The .NET meter `Bibliotheca.Extractors` exposes
`bibliotheca.extractors.executions` and `bibliotheca.extractors.duration` (ms)
with the same provider, operation, runtime and outcome dimensions. Attach a
.NET metrics listener to the backend process to collect these instruments.
The backend logs retain the completion events according to the existing log
rotation configuration.


The Compose browser services emit JSON logs for readiness, unexpected Chromium
exits, control relay failures and outbound proxy failures. Follow the logs
with timestamps while retrying an extraction:

```sh
docker compose -f docker-compose.app.yml logs -f --timestamps browser-control playwright browser-egress
```

`relay_idle_timeout` reports that the API-to-browser connection had no traffic.
`proxy_connect_timeout` identifies where the outbound connection stalled
(`dns` or `tcp`). Set `PLAYWRIGHT_NETWORK_DEBUG=1` in the Compose environment
and recreate the browser control and egress services to also log successful
connections and normal relay disconnects. A refused HTTPS tunnel reports
`targetOrigin` with its host and any non-default port. Chromium policy
rejections include the destination origin and path at Debug level for
`Bibliotheca.Backend.Extractors.ExtractorRuntime`. Destination diagnostics
omit query strings, fragments, request headers and credentials.

In Development, set `Playwright__CaptureScreenshotsOnFailure=true` to save a
PNG of the current browser viewport when an extraction throws. The default
directory is `data/playwright-diagnostics` under the backend content root.
Set `Playwright__DiagnosticsDirectory` to change it. The backend saves the
image on its own filesystem, including when Chromium runs remotely. The API
logs the path or a capture failure and reports the original extraction error.
A failed browser connection has no page to capture. API-only extractors and
normal no-match results do not create screenshots. Keep diagnostic images
private because the viewport can contain query text or upstream page content.

The metadata and cover services log attempts and the provider that supplied
each result. Set the `Bibliotheca.Backend.Extractors.ExtractorRuntime`
logger to Debug to see evaluation timing and policy decisions, or Trace to
include host operation names and response lengths. The logs omit page
contents and credentials.

For a search form that navigates the main frame, use `host.fill(selector, value)`
and `host.submit(selector)`. Submission presses Enter and waits for the
destination document under the same navigation policy as `host.goto`. For optional content,
`host.waitForSelector(selector, timeoutMs)` returns false if the element
does not become visible within the requested wait (1–10,000 ms).

Browser packages may call `await host.report?.(code)` before returning no
result. Supported codes are `page_unavailable`, `no_candidates`,
`edition_not_verified`, `metadata_missing`, `title_missing`, and
`cover_missing`. The backend translates these codes into readable messages,
adds the latest navigation status when available, and lists each failed
provider under **Settings → Imports → Failed ISBNs**. Provide a reason code
only and keep upstream content out of the report.

Goodreads logs its homepage, ISBN form submission, edition navigation, and edition
details at Information level. Each completed step
includes elapsed time and, for navigation, the HTTP status when available.
The CLI sends these lines to stderr and writes its JSON summary to stdout.

The VM runs on a dedicated thread, while asynchronous browser operations
run separately. This keeps the Jint allocation budget independent of
HTML and network processing on the host. Up to four evaluations can run
at once. Waiting for a slot counts toward the execution deadline.

The backend test suite exercises the manifest, redirect policy and result
contract. Install the Chromium version that matches the backend Playwright
package and set `BIBLIOTHECA_EXTRACTOR_BROWSER_TESTS=1` to also run the
browser extractor tests with local network fixtures.

## Deployment limits

The manifest declares what a package can request. Deployment policy can
restrict operations and origins. The API shares
the following limits across browser and API extractors. Configure these limits
under `Extractors:Limits` using settings such as
`Extractors__Limits__ConcurrentExecutions=2`.

| Setting | Default (and maximum unless specified) |
| --- | ---: |
| `ConcurrentExecutions` | 4 |
| `ConcurrentRequests` | 8 |
| `ApiRequests` per execution | 48 |
| `BrowserRequests` per execution | 128, maximum 512 |
| `ResponseBytes` per non-image response | 2,097,152 |
| `CoverBytes` per image response | 5,242,880 |
| `ApiTimeoutSeconds` | 60 |
| `BrowserTimeoutSeconds` | 15 seconds, maximum 120 seconds |

The per-package request interval defaults to 25 ms. Set
`Extractors__Limits__MinimumRequestIntervalMs` between 25 and 60,000 ms
to slow all packages. A package can declare a longer interval. Redirect
hops count against the request budget.

## Validate package changes

Use the [version 1 JSON Schema](../extractors/contracts/manifest-v1.schema.json)
to validate a manifest. The [Wook manifest](../extractors/wook/manifest.json)
shows the browser contract. The
[Open Library manifest](../extractors/openlibrary/manifest.json) shows the API
contract, including author profile lookup. Persisted author references pair the
provider ID with the key. The database upgrade assigns Open Library to
recognizable historical keys and preserves unrecognized keys for lookup when
exactly one enabled package claims the key.

CI validates all bundled manifests against the schema and checks
that credential bindings use declared resource origins. The Docker smoke test builds and starts the combined image and
the split API with its Playwright services. It checks the packaged inventory
and runs Google Books edition search, Wook metadata, and Amazon and ISBNdb
cover extraction with deterministic upstream fixtures.

```sh
python3 -m pip install jsonschema==4.25.1
python3 scripts/validate-extractor-manifests.py
bash scripts/smoke-extractor-images.sh
```
