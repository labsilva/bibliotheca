# Bibliotheca project reference

## External edition search

Authenticated clients can call `GET /api/external-editions/search?title=Matilda&author=Roald%20Dahl`.
The response contains `items` and `failedProviders`. A provider error or timeout leaves
the other providers' results available. Editions with the same valid ISBN are merged,
including equivalent ISBN-10 and ISBN-13 values. Each result includes all of its
provider references and a `bookId` when the ISBN already exists in the catalogue.
Editions without a valid ISBN are identified by provider and external edition ID.
Submit the chosen source to `POST /api/external-editions/import` with its
`providerId`, `externalId`, and an optional `shelfId` owned by the caller. The
response is either `200` with the existing `bookId` or `202` with the private
import status URL in `Location`. The completed status includes the new `bookId`.
Retrying the same edition can return its existing catalogue entry or pending
import even during a provider outage.

`GET /api/external-editions/providers` lists registered providers with their ID, name,
state (`active`, `disabled`, or `requiresConfiguration`), and `available` flag.
Availability indicates configuration readiness. Search failures are reported per request.
ISBN imports try Wook first for covers, then Goodreads, Amazon and ISBNdb. Wook
search results are checked against the product page's ISBN before downloading a
cover; up to five candidates are inspected. The product and image are opened in
the same Playwright browser context. Image URLs must initially use HTTPS
on a Wook domain. Wook can block automated browsers, change its pages or omit a
cover; in these cases the remaining providers are tried. Other providers do not
necessarily verify that the returned cover is for the exact edition.

The backend discovers installed JavaScript packages and enables the capabilities
declared in their manifests. Open Library and Wook offer edition search with
the bundled configuration. Google Books and Hardcover require deployment
secrets. Use `Extractors:Providers:<id>:EditionSearch` to override a package's
availability, priority, timeout or result limit.
`ExternalEditionSearch:MaxConcurrentRequests` caps simultaneous provider calls
across searches in a backend instance.

See [JavaScript extractor configuration](javascript-extractors.md#use-the-package-registry)
for manifests, credentials and compatibility settings. Review Open Library
usage in the [API usage guidelines](https://openlibrary.org/developers/api).
See [Google's API terms](https://developers.google.com/terms#e-prohibitions-on-content),
[Books branding rules](https://developers.google.com/books/branding), and
[Hardcover's API guide](https://docs.hardcover.app/api/getting-started/) for
service-specific requirements.

The provider status endpoint exposes neither the credential nor its configuration key.
See [the HTTP examples](../src/Bibliotheca.Backend/ExternalEditionSearch.http).
The [provider assessment](external-edition-provider-assessment.md) records
the comparison and each provider's integration status.

## Author photos

Book imports and catalogue refreshes look up missing author photos in Open Library.
Bibliotheca uses an Open Library edition link when the import supplies one. For
other sources, it uses a valid ISBN and verifies that the returned edition
contains the same ISBN and has a matching title. Each author must match exactly
one person linked to that edition by name or a recorded alternate name. An
ambiguous name, missing edition or missing photo leaves the portrait blank in
the database. See the [Editions API](https://openlibrary.org/dev/docs/api/books)
and [Authors API](https://openlibrary.org/dev/docs/api/authors).

Bibliotheca stores the Open Library portrait URL on the author for reuse.
The author page loads that URL from the [Covers API](https://openlibrary.org/dev/docs/api/covers)
and shows a placeholder if the image is unavailable. Photo lookup runs
independently of external edition search settings, shares Open Library's
request limiter, and has a five-second budget per book. A timeout or provider
error leaves the book and its author associations available.

## Tests

Run the backend suite from the repository root with the .NET 11 SDK:

```sh
dotnet test Bibliotheca.slnx
```

Run the frontend suite with a Node.js version supported by `package.json`:

```sh
cd src/Bibliotheca.Frontend
npm ci
npm test
```

The frontend tests run in jsdom with mocked HTTP calls. The backend suite includes
unit tests, controller tests using in-memory SQLite, and HTTP integration tests
using ASP.NET Core TestServer with a temporary database and stub metadata providers.

For line and branch coverage, run `dotnet test Bibliotheca.slnx --collect "XPlat Code Coverage"`
from the repository root, and `npm run test:coverage` from `src/Bibliotheca.Frontend`.
The backend report excludes the EF Core migration classes and model snapshot.

Run the browser tests from `src/Bibliotheca.Frontend`:

```sh
npx playwright install chromium
npm run test:e2e
```

Playwright serves a production build with local API fixtures and synthetic
sessions. The tests exercise service worker updates and offline account changes,
keyboard search, and recovery from a failed ISBN import.

## Monitoring refresh jobs

Use `docker compose logs -f api` to follow catalogue and author refreshes. At Information
level, worker messages identify the batch and item IDs, outcome and duration, including
recovery of an expired worker lease and batch completion. Warnings indicate individual
failures and errors indicate worker-level failures. Configure the corresponding
`Logging:LogLevel` settings to reduce or increase the output. The Settings page retains
the summary and item errors when the log is no longer available.

Book covers are public and cached for one day by default. Set `CoverCache__MaxAgeSeconds` (0 to 31536000) on the API to change the cache duration. Updated covers can remain cached until that duration expires.
