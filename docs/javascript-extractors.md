# JavaScript extractors

Bibliotheca loads enabled extractor packages when the API starts. Packages can
supply book metadata and covers, search and resolve editions, and enrich
author profiles. Each package declares its capabilities and HTTPS origins.

## Package discovery

Install each provider in an immediate subdirectory of the configured
extractor directory. The directory name matches the manifest ID. The
manifest and entry script live at the package root. A package may also
include a README for provider-specific setup and validation.

The API build and both Docker images include the repository packages. The API
enables the bundled packages with curated origin approvals. No volume mount is
needed. Set `Extractors__Providers__<id>__Enabled=false` to disable a bundled
package. External edition search still uses its existing provider settings and
credentials.

Set `Extractors__Directory` to use a custom directory. In that mode, configure
the packages and approved origins explicitly using the examples below.

The backend inventories installed manifests at startup and loads only
enabled packages. A missing or invalid enabled package fails startup
with a configuration error. Capabilities and deployment priorities
determine which adapters are registered for the package. Packages
with an authenticated API require a deployment-approved credential binding.

## Use the package registry

The registry assembles the ISBN, edition-search and author providers.
Install or modify a package in the extractor directory, approve its origins
in deployment settings and restart the API. ISBN metadata and cover lookups
use only enabled JavaScript packages. Enable at least one package for each
operation you want available. When one package fails, Bibliotheca can try
the next enabled package for that capability.

Edition search, edition resolution and author lookups also use the enabled
packages. API-backed packages use the shared HTTP transport.

For authoring and validation, use the [extractor authoring skill](../.agents/skills/bibliotheca-create-extractor/SKILL.md).

Capabilities are declared in `manifest.json`. Browser packages can implement
`metadata`, `cover`, `editionSearch`, `editionResolve` and `authorBiography`.
Edition operations receive a search or resolution request and return an
array of edition records. Edition IDs stay stable even when a product
slug changes. Author packages use `host.authorEvidence(profileUrl, name)`
on the edition page before opening the profile. The host records the
observed credit and the backend associates it with the final result.

## Install the Bertrand extractor

Mount the repository's `extractors` directory read-only at `/app/extractors`.
Add the following settings to the API service in a Compose override. For the
single-container topology, use the `app` service name.

```yaml
services:
  api:
    volumes:
      - ./extractors:/app/extractors:ro
    environment:
      Extractors__Directory: /app/extractors
      Extractors__Providers__bertrand__Enabled: "true"
      Extractors__Providers__bertrand__Priority: "6"
      Extractors__Providers__bertrand__NavigationOrigins__0: https://www.bertrand.pt
      Extractors__Providers__bertrand__ResourceOrigins__0: https://www.bertrand.pt
      Extractors__Providers__bertrand__ResourceOrigins__1: https://img.bertrand.pt
```

Apply the override using the same Compose files and project name as the
deployment. The API must be able to read the manifest and script and resolve
and reach the approved hosts over HTTPS. The API's existing Playwright
settings determine where the browser runs. Approval is by exact HTTPS origin
and by request type. Add each required origin to both the appropriate manifest
list and the deployment settings. Lower priorities run first.

## Enable the Wook pilot

Use the same read-only extractor mount and add these settings to the API service.

```yaml
environment:
  Extractors__Providers__wook__Enabled: "true"
  Extractors__Providers__wook__NavigationOrigins__0: https://www.wook.pt
  Extractors__Providers__wook__ResourceOrigins__0: https://www.wook.pt
  Extractors__Providers__wook__ResourceOrigins__1: https://img.wook.pt
```

The Wook package looks up metadata and covers by ISBN, searches by title
and author, and resolves existing Wook edition identifiers. It checks the product
ISBN before downloading a cover. The metadata and cover priorities default
to 5 and 0 respectively. Set `Priority` and `CoverPriority` under the
provider settings to override them. The author profile operation can be
enabled separately.

Replace `extractors/wook/extract.js` and restart the API to update the pilot.
Restore the previous script and restart to roll back, or remove the Wook
enable setting and recreate the service to stop using that package for ISBN lookups.

## Enable the Goodreads pilot

Mount the same extractor directory and enable the Goodreads package.

```yaml
environment:
  Extractors__Providers__goodreads__Enabled: "true"
  Extractors__Providers__goodreads__NavigationOrigins__0: https://www.goodreads.com
  Extractors__Providers__goodreads__ResourceOrigins__0: https://www.goodreads.com
  Extractors__Providers__goodreads__ResourceOrigins__1: https://images-na.ssl-images-amazon.com
  Extractors__Providers__goodreads__ResourceOrigins__2: https://i.gr-assets.com
```

The package opens the edition details and verifies the returned ISBN before
fetching the cover. It uses structured contributor credits when available.
CDN approvals are optional for metadata-only deployments. The cover operation
is activated by default when at least one cover origin is approved. Deployments
can select a different subset with `EnabledOperations`, for example
`Extractors__Providers__goodreads__EnabledOperations__0=metadata`. Goodreads
responses that require an access challenge still need live validation.

## Enable the Amazon and ISBNdb cover pilots

Enable either pilot with the following origin approvals. The Amazon pilot
requires a search-result ASIN matching the requested ISBN or its equivalent
ISBN-10. ISBNdb requires a matching ISBN on the product page. Both open the
image through Playwright and preserve their existing fallback priorities.

```yaml
environment:
  Extractors__Providers__amazon__Enabled: "true"
  Extractors__Providers__amazon__NavigationOrigins__0: https://www.amazon.com
  Extractors__Providers__amazon__ResourceOrigins__0: https://m.media-amazon.com
  Extractors__Providers__amazon__ResourceOrigins__1: https://images-na.ssl-images-amazon.com
  Extractors__Providers__isbndb__Enabled: "true"
  Extractors__Providers__isbndb__NavigationOrigins__0: https://isbndb.com
  Extractors__Providers__isbndb__ResourceOrigins__0: https://isbndb.com
  Extractors__Providers__isbndb__ResourceOrigins__1: https://images.isbndb.com
```

## Configure API packages

The Open Library, Google Books and Hardcover packages build their requests
and map responses in JavaScript. Existing external edition provider settings
and credential keys still apply. With the bundled packages, enable the
desired providers under `ExternalEditionSearch:Providers` and supply the
required secrets.

For a custom package directory, approve the API origins and explicitly bind
the credential in your deployment. For example:

```yaml
environment:
  Extractors__Providers__googlebooks__Enabled: "true"
  Extractors__Providers__googlebooks__ResourceOrigins__0: https://www.googleapis.com
  Extractors__Providers__googlebooks__Credential__Origin: https://www.googleapis.com
  Extractors__Providers__googlebooks__Credential__PathPrefix: /books/v1/volumes
  Extractors__Providers__googlebooks__Credential__Mode: query
  Extractors__Providers__googlebooks__Credential__Parameter: key
```

A binding uses either `query` with a parameter name or `bearer`. Use the
existing `ExternalEditionSearch:Providers:<providerId>:CredentialKey` to
reference the deployment's secret. Keep the secret out of the manifest and
script. For a custom Hardcover package, bind `bearer` to
`https://api.hardcover.app` and `/v1/graphql`. A custom Open Library package
needs approvals for `https://openlibrary.org` and `https://en.wikipedia.org`
and uses the existing optional contact email.

`api` in the manifest declares the provider ID, display name, credential
requirement and minimum request interval. The provider ID preserves the
identity stored by previous deployments. `host.http(url, options)` accepts
GET requests and POST requests with a JSON object body. It returns
`{status, body}`. `host.isbn(value)` normalizes an ISBN and `host.fail(status)`
reports an upstream failure. The transport caps requests and response sizes,
rejects redirects, checks public HTTPS destinations and adds credentials only
within the approved binding. The browser host operations are available only
to browser packages.

## Enable author biographies

Once a provider is enabled, opt in to biography extraction independently by
setting `Extractors__Providers__wook__AuthorBiographyEnabled`,
`Extractors__Providers__bertrand__AuthorBiographyEnabled` or
`Extractors__Providers__goodreads__AuthorBiographyEnabled` to `true`.
Run an author refresh to exercise the pilot.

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
Wook and Bertrand can also supply a photo URL from an approved resource origin.

## Compatibility with existing data

Existing provider and edition IDs are preserved. The backend still recognizes
historical Wook author credits when repairing saved catalogue records and can
import previously captured Wook product HTML. These paths read local data.

## Update or roll back on the Raspberry Pi

Keep a copy of the currently installed script. Replace only
`extractors/bertrand/extract.js` and restart the API service using
`docker compose restart api` with the deployment's Compose files. For the
single-container topology, restart `app`. Compare the container image
ID before and after the restart and verify an ISBN lookup and cover import.
Restore the previous script and restart to roll back. To return to the
previous configuration, remove the provider's enable setting and recreate
the service with the updated Compose configuration.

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

Use scripts you trust and review before installation. Each execution gets a
Jint engine and an offline Playwright context with page JavaScript enabled.
Playwright routes document requests, including forms and iframes, through the
manifest's navigation origins. Other requests use the resource origins.
The backend performs the HTTPS requests, bounds the responses, and checks each
redirect destination before sending a request. Browser redirects can stay on
the initiating origin. Explicit `host.goto` commits the permitted final HTML URL. Page-initiated and
resource redirects can still retain the initiating URL in Chromium. Intermediate
redirect cookies are not replayed. Service workers and WebSockets are blocked.
The backend owns the execution deadline, result validation, priority,
fallback and persistence.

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

For the single-container deployment, use the `app` service and execute the
command as the application user with `docker compose exec -T -u app -w /app app`.

Use `extractors help` for the other operations. The command writes a JSON
summary to stdout and diagnostics to stderr. Exit status 0 means a match, 1
means a failed check, 2 means invalid input or missing configuration, and 3
means no match or an ambiguous author. Edition searches use the existing
provider settings and secrets. Use the check before and after replacing a
script, then verify persistence by running the normal application flow.

## Diagnose an extraction

The metadata and cover services log attempts and the provider that supplied
each result. Set the `Bibliotheca.Backend.Extractors.ExtractorRuntime`
logger to Debug to see evaluation timing and policy decisions, or Trace to
include host operation names and response lengths. The logs omit page
contents and credentials.

The VM runs on a dedicated thread, while asynchronous browser operations
run separately. This keeps the Jint allocation budget independent of
HTML and network processing on the host. Up to four evaluations can run
at once. Waiting for a slot counts toward the execution deadline.

The backend test suite exercises the manifest, redirect policy and result
contract. Install the Chromium version that matches the backend Playwright
package and set `BIBLIOTHECA_EXTRACTOR_BROWSER_TESTS=1` to also run the
browser extractor tests with local HTTP response fixtures.

## Deployment limits

The manifest declares what a package can request. Deployment configuration
approves enabled operations, origins and credential bindings. The API shares
the following limits across browser and API extractors. Set lower ceilings
under `Extractors:Limits` using settings such as
`Extractors__Limits__ConcurrentExecutions=2`.

| Setting | Default and maximum |
| --- | ---: |
| `ConcurrentExecutions` | 4 |
| `ConcurrentRequests` | 8 |
| `ApiRequests` per execution | 48 |
| `BrowserRequests` per execution | 128 |
| `ResponseBytes` per non-image response | 2,097,152 |
| `CoverBytes` per image response | 5,242,880 |
| `ApiTimeoutSeconds` | 60 |
| `BrowserTimeoutSeconds` | 15 |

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

CI validates all eight bundled manifests against the schema and deployment
approvals. The Docker smoke test builds and starts the combined image and
the split API with its Playwright services. It checks the packaged inventory
and runs Google Books edition search, Wook metadata, and Amazon and ISBNdb
cover extraction with deterministic upstream fixtures.

```sh
python3 -m pip install jsonschema==4.25.1
python3 scripts/validate-extractor-manifests.py
bash scripts/smoke-extractor-images.sh
```
