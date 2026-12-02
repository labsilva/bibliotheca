# Create OIDC certificates

Generate separate PFX certificates for OIDC token signing and encryption.
Use a POSIX shell, OpenSSL and GNU coreutils on the Docker host. This tool
can run outside the checkout.

```sh
sh tools/create-oidc-certificates/create-oidc-certificates.sh --help
sh tools/create-oidc-certificates/create-oidc-certificates.sh ./cert
```

The optional argument is the certificate directory and defaults to `cert`.
The script writes `oidc-signing.pfx` and `oidc-encryption.pfx` and prompts
for an export password for each new file. Existing certificates are left in
place. The script has no unattended password option. Guided setup can
generate the certificates and password files as part of a new deployment.

If a file already exists, confirm that you are using the intended directory.
Configure the backend paths and password files to match the generated PFX
files. For permissions and deployment examples, see the
[certificate guide](https://github.com/labsilva/bibliotheca/blob/development/docs/certificates.md).
