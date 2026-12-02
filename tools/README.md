# Bibliotheca tools

| Tool | Purpose | Requirements |
| --- | --- | --- |
| [Setup](setup/README.md) | Generate a new integrated Docker deployment | Node.js and OpenSSL, or the published image |
| [Install extractor](install-extractor/README.md) | Install or update one extractor | Node.js 22+ or Docker |
| [Create OIDC certificates](create-oidc-certificates/README.md) | Generate signing and encryption certificates | Shell, OpenSSL and GNU coreutils |
| [Check extractors](check-extractors/README.md) | Diagnose individual extractor operations | Backend runtime and configured extractors |
| [Restore database](restore-database/README.md) | Restore a completed SQLite snapshot | Bash and Docker Compose |
| [Build images](build-images/README.md) | Build and publish multi-platform Docker images | PowerShell and Docker Buildx |

## Authoring tools

- Put each distributed entry point, usage guide and focused tests in its own
  `tools/<kebab-case-name>/` directory. Keep code that belongs to a runtime
  with that runtime and document the invocation here.
- Use Node.js ESM for standalone JavaScript scripts. Keep a single-file
  download self-contained. Document a Docker invocation when host Node.js
  is optional, including mounts, working directory and user identity.
- Provide `--help` or the runtime's equivalent. Document prerequisites,
  argument defaults, interactive and automated invocations, examples, files
  written, deployment impact and troubleshooting. Document exit statuses and
  keep machine-readable output on stdout when promised.
- Make non-interactive behaviour explicit. Require a deliberate opt-in to
  replace important data or configuration. Validate inputs before writing,
  preserve recoverable state and report failures with actionable messages.
  Never print credentials or embed secrets in arguments or examples.
- Test success and relevant failure paths with temporary or fixture data.
  When moving a distributed tool, preserve existing invocation paths and
  raw download URLs. The extractor installer and certificate script have
  standalone compatibility copies. Update both copies together and run the
  CI parity checks before publishing.
