# Setup

Generate Compose configuration and credentials for a new integrated deployment.

## Prerequisites and arguments

Use Node.js and OpenSSL from a source checkout, or run the published image
with Docker. The source command takes no arguments. The image entry point
accepts the image reference after `setup` and writes into `/deployment`.

```sh
node tools/setup/setup.mjs --help
node tools/setup/setup.mjs
docker compose -f docker-compose.app.local.yml build bibliotheca
docker compose -f docker-compose.app.local.yml up -d --wait
```

With a published image, follow the
[guided Docker setup](https://github.com/labsilva/bibliotheca/blob/development/docs/deployment.md#guided-setup-for-a-new-combined-installation).
The source command writes `docker-compose.app.local.yml` at the repository root.
Image mode writes `docker-compose.app.yml` in the mounted deployment directory.
Both produce `.env`, `appsettings.json`, `seccomp.json`, OIDC certificates
and password files. Keep those credentials private.

## Prompts and troubleshooting

Provide the public HTTPS URL and choose reverse-proxy or direct TLS. Source
setup defaults to proxy mode, host networking, HTTP port 8900 and
`bibliotheca-app:latest`. Direct TLS defaults to HTTPS port 8901.
Run setup in a terminal for the prompts. The tool has no unattended mode
with named configuration flags. Use an existing Compose configuration for
automation. Setup refuses to overwrite an existing deployment. If OpenSSL
is missing, install it or use the published image.
