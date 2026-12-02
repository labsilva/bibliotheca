# Bibliotheca

Bibliotheca is a household book catalogue with an ASP.NET Core API and a Vue PWA. Read [the agent guide](docs/agent-guide.md) for the architecture, local validation commands and GitHub workflow.

Use `feature/<name>` or `fix/<name>` branches based on `development`. Use `hotfix/<name>` for urgent stable-line fixes. Prefer an associated GitHub issue. Follow the [development and release workflow](docs/agent-guide.md#development-workflow) before editing.

Before reporting completed development on a branch other than `development` or
`master`, commit the task changes, push the branch to the repository remote, and
verify the remote commit. Follow an explicit request to keep the work local.

Use `$bibliotheca-issues` to read the GitHub backlog or an issue with gh. Use `$bibliotheca-deliver` to develop and validate a selected issue and carry out authorized GitHub delivery. For .NET work, consult the relevant official skills under `.agents/skills`. The [agent guide](docs/agent-guide.md) lists when to use them.

Use `$bibliotheca-prototype` to build a runnable experiment and test feasibility. Use `$bibliotheca-engineer` to turn a prototype into a maintained feature that fits the existing architecture.

Follow the [tool authoring guide](tools/README.md#authoring-tools) when adding or changing distributed tools.
