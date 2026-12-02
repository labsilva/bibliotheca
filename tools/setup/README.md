# Setup

Generate Compose configuration and credentials for a new integrated deployment.

## Prerequisites and arguments

Use Node.js and OpenSSL from a source checkout, or run the published image
with Docker. The image entry point accepts the bootstrap image reference after `setup`
and writes into `/deployment`. Both entry points accept
`--deployment-image IMAGE` to skip the release menu and use an explicit image.

```sh
node tools/setup/setup.mjs --help
node tools/setup/setup.mjs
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
setup defaults to proxy mode, host networking and HTTP port 8900.
Direct TLS defaults to HTTPS port 8901.

In a terminal, setup lists recent GitHub releases with verified images in
GHCR. Prereleases are labelled, and the newest stable image is the default.
You can enter an image manually or keep the bootstrap image. From a checkout,
you can also build locally as `bibliotheca-app:latest`. If lookup fails, the
bootstrap image or local build is the default. The selected image is saved
as `APP_IMAGE`. If you choose a published image, Compose skips the local build.
The menu requires a setup image built with this feature or a source checkout
that includes it. Non-interactive image setup retains the bootstrap image
unless `--deployment-image` is set. Other setup questions still require input. Setup refuses to overwrite an existing deployment. If OpenSSL
is missing, install it or use the published image.

## Optional first-user setup

From a checkout, run `node tools/setup/setup.mjs --bootstrap-user` to start
Compose, wait for the API, and invoke `users create --first-only` in the
selected deployment image. The menu defaults to a local build in this mode.
Use an image with the users CLI or choose a local
build, and have HTTPS or the reverse proxy configuration ready before running.
The password is entered in the backend terminal. The Compose files remain
available if startup or account creation needs to be retried.

For setup running inside a container, follow the printed host command after
starting Compose. You can also register from the browser using the generated
bootstrap code. See [Manage users](../users/README.md) for role assignment
and password recovery.
