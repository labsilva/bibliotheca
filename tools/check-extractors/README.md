# Check extractors

Run an extractor operation with the backend's configured extractor runtime.
The command prints the diagnostic JSON result on stdout and stage logs on
stderr. It does not import the result into the catalogue.

## Prerequisites and examples

Use a running integrated Docker deployment with the provider configured,
including its browser service or API credentials where applicable.

```sh
docker compose -f docker-compose.app.yml exec -T -w /app bibliotheca \
  dotnet Bibliotheca.Backend.dll extractors --help

docker compose -f docker-compose.app.yml exec -T -w /app bibliotheca \
  dotnet Bibliotheca.Backend.dll extractors check goodreads cover --isbn 9789727594290
```

## Arguments

Pass the provider ID and an operation it supports.

| Operation | Arguments |
| --- | --- |
| `metadata`, `cover` | `--isbn ISBN` |
| `editionSearch` | `--title TITLE`, optional `--author AUTHOR` |
| `editionResolve` | `--id EDITION_ID` |
| `authorBiography` | `--name NAME`, one or more `--isbn ISBN` |
| `authorProfile` | `--name NAME --id AUTHOR_ID` |

The command is non-interactive. For the split deployment, use the `api`
service. If a provider is unavailable, check the installed manifest and
backend configuration. For a failed request, inspect `status`, `reason`
and the stderr stage logs. See the
[extractor guide](https://github.com/labsilva/bibliotheca/blob/development/docs/javascript-extractors.md).
