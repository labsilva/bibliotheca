---
name: bibliotheca-deliver
description: Develop and test a Bibliotheca change, preferably with a GitHub issue, and publish completed development on its work branch.
---

# Develop and deliver Bibliotheca changes

1. Read [AGENTS.md](../../../AGENTS.md) and follow the [development workflow](../../../docs/agent-guide.md#development-workflow). Check the remote and working tree and use the matching `feature/<name>`, `fix/<name>`, or `hotfix/<name>` branch before editing. Use the PR target from the development workflow. If an issue is associated, use [bibliotheca-issues](../bibliotheca-issues/SKILL.md) to verify it is open and retrieve its comments, dependencies and acceptance criteria. For an epic with independent children, confirm the first child unless the user already specified the scope. Without an issue, work from the user's request and skip the issue and project updates below.
2. Choose and explain the model and reasoning effort based on risk. Use a fast model with low or medium effort for isolated changes, a general coding model with medium or high effort for broader changes, and the strongest available model with high effort for architecture, authentication, migrations or concurrency. Respect the user's model choice and disclose material availability constraints. Delegate only when available and authorized.
3. When there is an issue and GitHub updates are authorized, inspect the issue's GitHub Projects memberships and configured Status options. Set the appropriate existing in-progress status if the issue belongs to an applicable project. Use the project and item IDs and the existing field and option IDs with `gh project item-edit`. Where no applicable status field exists, track progress through the issue report and its Open or Closed state.
4. Before implementing, read the repository skills for each affected layer and apply their guidance to the implementation and review.
   - For ASP.NET Core API changes, start with [dotnet-webapi](../dotnet-webapi/SKILL.md). Add focused .NET skills where relevant, such as [optimizing-ef-core-queries](../optimizing-ef-core-queries/SKILL.md) for EF Core queries or [run-tests](../run-tests/SKILL.md) for backend validation.
   - For Vue PWA changes, start with [vue-best-practices](../vue-best-practices/SKILL.md). Use [Vue Router](../vue-router-best-practices/SKILL.md), [Pinia](../vue-pinia-best-practices/SKILL.md) and [Vue testing](../vue-testing-best-practices/SKILL.md) when the change touches routing, stores or frontend tests, respectively.
   - When an issue spans both layers, apply both sets of guidance and verify the API contract through the affected frontend flow.
   Implement through normal entry points. Cover acceptance criteria with appropriate unit and integration tests, and add regression coverage where existing tests leave a gap. Include browser or end-to-end checks when the change affects the PWA or a browser flow. Run the applicable commands from the agent guide, record results and distinguish fixture-based checks from live external validation.
   When adding, removing or changing configuration, update the root
   [`.env.example`](../../../.env.example) and
   [`appsettings.example.json`](../../../appsettings.example.json) in the same
   change. Document the applicable keys, defaults, example values and required
   secrets. Reflect environment-only settings in `.env.example` and keep the
   applicable setup templates synchronized.
   Follow the [tool documentation update guide](../../../tools/README.md#updating-tool-documentation)
   for user-facing tool changes. Check the repository guide and the matching
   wiki page before reporting completion.
5. Review the diff and verify tests and staged changes. Before reporting completed development on a branch other than `development` or `master`, commit the task changes, push the work branch to the established repository remote, and verify that the remote branch points to the published commit. This is the default even when the request omits commit and push. Follow an explicit request to keep the work local. If publishing fails, report what was completed and the specific blocker.
6. When updates to the associated issue are authorized, post a report on it with `gh issue comment NUMBER --repo labsilva/bibliotheca --body-file PATH`. Include what changed, tests and results, links to published work and any outstanding criteria or validation. Once all acceptance criteria are met and the work is published, set the applicable existing completed project status, close the issue using `gh issue close NUMBER --repo labsilva/bibliotheca --reason completed`, and verify the issue state and any project status remotely. On retry, check existing comments and state before repeating updates. If delivery is blocked, report the blocker and leave the issue open.
7. Summarize implementation, validation, publication and any verified issue state to the user. Opening or merging a pull request, deleting a branch, updating issues or projects, and pushing to an integration branch require separate authorization.
