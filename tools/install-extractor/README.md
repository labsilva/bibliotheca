# Install extractor

Install or update an extractor package in an existing deployment. Run this
from the directory containing `docker-compose.app.yml`. A Git checkout is
optional.

```sh
curl -fSLo install-extractor.mjs https://raw.githubusercontent.com/labsilva/bibliotheca/development/tools/install-extractor/install-extractor.mjs
node install-extractor.mjs --help
node install-extractor.mjs wook --ref development
```

Use Node.js 22 or later. On a host without Node.js, run the downloaded script
in Docker. Keep `-it` when you want the prompts.

```sh
docker run --rm -it --user "$(id -u):$(id -g)" -v "$PWD:/work" -w /work \
  node:22-alpine node install-extractor.mjs wook --ref development
```

## Arguments and effects

- `<name>` is the extractor ID, for example `wook` or `goodreads`.
- `--ref REF` selects a branch, tag or commit. Interactive runs prompt when
  omitted. Press Enter for `master`, which is also the non-interactive default.
- `--compose` explicitly permits the Compose edit, including in an automated
  run. Use it with `--ref` for predictable unattended installs.

The installer writes the package into `./extractors/<name>/`. If you decline
the Compose edit, add the printed read-only mount under
`services.bibliotheca.volumes`. If the file uses an unsupported custom layout,
add the mount manually. Recreate the service to load the new package. A 404
while downloading the package usually means that extractor is unavailable
at the selected reference.

See the [extractor guide](https://github.com/labsilva/bibliotheca/blob/development/docs/javascript-extractors.md).
