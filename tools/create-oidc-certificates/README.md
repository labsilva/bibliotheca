# Create OIDC certificates

Generate separate PKCS#12 certificates for token signing and encryption. The
guided command asks for the certificate directory, password-file directory,
which certificates to generate and their validity. It shows a summary and
asks for confirmation before writing anything.

## Run on the Docker host

Use Node.js 22+ and OpenSSL, or run the standalone script in Docker. Run it
from the deployment directory as the user whose UID and GID the API uses.

```sh
curl -fSLo create-oidc-certificates.mjs https://raw.githubusercontent.com/labsilva/bibliotheca/development/tools/create-oidc-certificates/create-oidc-certificates.mjs
node create-oidc-certificates.mjs
```

On a Raspberry Pi without Node.js on the host:

```sh
docker run --rm -it --user "$(id -u):$(id -g)" -v "$PWD:/work" -w /work \
  node:24-bookworm node create-oidc-certificates.mjs
```

## Options

| Option | Default | Purpose |
| --- | --- | --- |
| `--cert-dir DIR` | `cert` | Directory for PFX files |
| `--secrets-dir DIR` | `secrets` | Directory for generated password files |
| `--purpose both\|signing\|encryption` | `both` | Certificates to generate |
| `--days DAYS` | `730` | Validity from 1 to 3,650 days |
| `--yes` | Off | Skip prompts and use flags and defaults |
| `--help` | | Show usage |

For automation, run `node create-oidc-certificates.mjs --purpose signing --days 365 --yes`.
Exit status 0 means success or a declined confirmation. Status 1 indicates an
operational failure and 2 indicates invalid arguments or a missing terminal.

## Files and troubleshooting

The default outputs are `cert/signing.pfx`, `cert/encryption.pfx`,
`secrets/oidc-signing-password`, and `secrets/oidc-encryption-password`.
These match the integrated Compose configuration. Passwords are generated
independently, stored in private files and omitted from terminal output.
If any selected output already exists, choose another directory or purpose.
Keep the PFX and matching password file together when deploying certificates.
See the [certificate guide](https://github.com/labsilva/bibliotheca/blob/development/docs/certificates.md)
for backend configuration. The original shell entry point remains available
for existing automation and keeps its original filenames and password prompts.
