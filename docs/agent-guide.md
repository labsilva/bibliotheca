# Bibliotheca agent guide

## Repository map

| Path | Responsibility |
|---|---|
| `src/Bibliotheca.Backend/Program.cs` | ASP.NET Core composition, OpenIddict, policies, SignalR and service registration |
| `src/Bibliotheca.Backend/Controllers`, `Services`, `Fetchers` | HTTP contracts, domain operations and integrations for book metadata and covers |
| `src/Bibliotheca.Backend/Data`, `Migrations` | EF Core entities and SQLite schema. Keep new migrations and the model snapshot excluded from coverage, following existing attributes. |
| `src/Bibliotheca.Backend/Jobs`, `Hubs` | Persistent ISBN queue, background processing and import progress sent only to the initiating account |
| `src/Bibliotheca.Frontend/src` | Vue PWA. Pages and components use composables and stores for feature state, with OIDC session handling under `auth`. |
| `tests/Bibliotheca.Backend.Tests` | xUnit tests, temporary SQLite databases and ASP.NET Core TestServer integration tests |
| `src/Bibliotheca.Frontend/tests`, `e2e` | Vitest suites and Playwright browser tests with local fixtures |
| `docker-compose.yml`, `docker/api/Dockerfile`, `docker/web/Dockerfile` | Separate web and API images and supporting services. The root README explains deployment configuration. |

The catalogue is shared. Shelves, reading status, ratings and import history belong to an account. ISBN submissions return a status URL. The persistent worker resumes unfinished imports after a restart. The PWA caches public covers and keeps account-specific data isolated.

## Validate changes

Use the .NET target in the project files and the Node version in `.node-version`. At the time this guide was written, the backend targets .NET 11. See the [README](../README.md) for running the application and setting up local authentication.

| Scope | Command |
|---|---|
| Backend from the root | `dotnet test Bibliotheca.slnx` |
| Backend coverage | `dotnet test Bibliotheca.slnx --collect "XPlat Code Coverage"` |
| Frontend from `src/Bibliotheca.Frontend` | `npm ci` if dependencies are missing, then `npm test` |
| Frontend coverage | `npm run test:coverage` |
| PWA and browser behaviour | `npx playwright install chromium` if needed, then `npm run test:e2e` |

Choose checks based on the affected layers and the issue's acceptance criteria. For external providers, use fixtures in automated tests and report separately what was verified with a live credential. Keep provider credentials in local or deployment secret configuration.

## Development workflow

Before editing, inspect the branch and working tree and preserve existing
edits. Reuse the matching work branch when it exists. For new work, use a short,
descriptive name and start from the current integration branch shown below.

| Branch | Start from | Pull request target |
| --- | --- | --- |
| `feature/<name>` | `origin/development` | `development` |
| `fix/<name>` | `origin/development` | `development` |
| `hotfix/<name>` | `origin/master` | `master` |
| `development` | Long-lived integration branch | `master` when ready to promote |

`master` is the stable line. Use merge commits for promotions from
`development` to `master` and for synchronizing `master` back into
`development` so both long-lived branches retain shared ancestry. After
merging a hotfix into `master`, open a synchronization PR into
`development`. If production needs only the fix and `master` already includes
unreleased changes, base the hotfix on the deployed tag. Publish the patch
from that hotfix commit and bring the fix into both long-lived branches.

Prefer an associated GitHub issue. Use the issue supplied by the user or look
for a matching open issue. Continue if none is available, and create one only
when authorized. Reference the associated issue in the pull request.

After validating completed development on a branch other than `development` or
`master`, commit the changes for the task and push the branch to the repository
remote. Verify the commit is available remotely before reporting delivery.
Follow explicit instructions to keep changes local. Opening or merging a pull
request, deleting a branch, and updating an issue require separate authorization.

### Releases

1. Promote `development` to `master` through a PR.
2. Tag the selected commit `vX.Y.Z-rc.1` and publish a GitHub pre-release.
   Test the resulting image on the target deployment.
3. If a correction is needed, integrate it and publish the next release
   candidate, such as `vX.Y.Z-rc.2`. When a candidate passes, publish
   `vX.Y.Z` from the exact commit tested.

The [release workflow](../.github/workflows/release.yml) validates the tagged
commit and builds the images on publication. Pre-releases and stable releases
use separate tags. The current workflow rebuilds images for each tag. To
deploy the exact image tested, promote the tested registry digest.

## Working from GitHub

Use `$bibliotheca-issues` to list open issues or retrieve an issue by number. The skill reads the live backlog with authenticated GitHub CLI (`gh`) against `labsilva/bibliotheca`, including comments and sub-issues where relevant.

Use `$bibliotheca-deliver` to implement and validate the change. Pass the selected issue number when available. An authorized delivery also updates the applicable GitHub Projects status, posts a report and closes the issue once the work is published and the acceptance criteria are met. Specify any additional GitHub updates in the request.

## Official .NET skills

The portable skill directories in `.agents/skills` come from [dotnet/skills at revision c227688](https://github.com/dotnet/skills/tree/c227688ed14de4467e3e45f95dc69a94e905e219). Each folder retains the upstream files. The upstream [MIT licence](dotnet-skills-LICENSE.txt) applies to those skills.

The import covers core .NET and C#, advanced .NET, ASP.NET Core Web API, data access, diagnostics, MSBuild, NuGet, testing, test migration, framework upgrades and .NET 11 APIs. Use only the skills relevant to the issue. For example, start with `dotnet-webapi` for a new API, `optimizing-ef-core-queries` for query performance, or `run-tests` and `coverage-analysis` for validation. Inspect and resolve any upstream cross-skill references as needed. This import covers portable skills, with no additional host agents or workflow integrations.
